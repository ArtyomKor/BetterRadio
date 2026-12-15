//! WASAPI process-loopback capture for the WebView2 process tree.
//!
//! Uses the Windows 10 2004+ ActivateAudioInterfaceAsync process-loopback API
//! (VAD\\Process_Loopback) to capture only the audio rendered by the official
//! Spotify web player process (and its child processes) into our ring buffer.
//! The game audio and other applications are not captured.

use std::mem::{ManuallyDrop, size_of};
use std::ptr;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::time::{Duration, Instant};

use windows::Win32::Media::Audio::{
    AUDCLNT_BUFFERFLAGS_SILENT, AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
    AUDCLNT_STREAMFLAGS_LOOPBACK, AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
    AUDIOCLIENT_ACTIVATION_PARAMS, AUDIOCLIENT_ACTIVATION_PARAMS_0,
    AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS,
    ActivateAudioInterfaceAsync, IActivateAudioInterfaceAsyncOperation,
    IActivateAudioInterfaceCompletionHandler, IActivateAudioInterfaceCompletionHandler_Impl,
    IAudioCaptureClient, IAudioClient, PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
    VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, WAVEFORMATEX,
};
use windows::Win32::System::Com::StructuredStorage::{
    PROPVARIANT, PROPVARIANT_0, PROPVARIANT_0_0, PROPVARIANT_0_0_0,
};
use windows::Win32::System::Com::{
    BLOB, COINIT_MULTITHREADED, CoInitializeEx, CoUninitialize, IAgileObject, IAgileObject_Impl,
};
use windows::Win32::System::Variant::VT_BLOB;
use windows::core::{HRESULT, Interface, Ref};

use crate::crossfade::AudioWriter;
use crate::status::set_playback_info;

#[windows::core::implement(IActivateAudioInterfaceCompletionHandler, IAgileObject)]
struct ActivationHandler {
    tx: Mutex<Option<mpsc::Sender<Result<IAudioClient, String>>>>,
}

impl IAgileObject_Impl for ActivationHandler_Impl {}

impl IActivateAudioInterfaceCompletionHandler_Impl for ActivationHandler_Impl {
    fn ActivateCompleted(
        &self,
        activateoperation: Ref<'_, IActivateAudioInterfaceAsyncOperation>,
    ) -> windows::core::Result<()> {
        let result = (|| -> Result<IAudioClient, String> {
            let op = activateoperation.ok().map_err(|e| e.to_string())?;
            let mut hr = HRESULT(0);
            let mut iface: Option<windows::core::IUnknown> = None;
            unsafe {
                op.GetActivateResult(&mut hr, &mut iface)
                    .map_err(|e| format!("GetActivateResult: {e}"))?;
            }
            if hr.is_err() {
                return Err(format!(
                    "ActivateAudioInterface HRESULT 0x{:08x}",
                    hr.0 as u32
                ));
            }
            let unk = iface.ok_or_else(|| "activated interface is null".to_string())?;
            unk.cast::<IAudioClient>()
                .map_err(|e| format!("cast IAudioClient: {e}"))
        })();

        let tx = match self.tx.lock() {
            Ok(mut g) => g.take(),
            Err(e) => e.into_inner().take(),
        };
        if let Some(tx) = tx {
            let _ = tx.send(result);
        }
        Ok(())
    }
}

unsafe fn activate_process_loopback(pid: u32) -> Result<IAudioClient, String> {
    let params = Box::new(AUDIOCLIENT_ACTIVATION_PARAMS {
        ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
        Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 {
            ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: pid,
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            },
        },
    });

    // PROPVARIANT в windows-rs имеет Drop -> PropVariantClear, который освобождает
    // blob.pBlobData через CoTaskMemFree. Наш pBlobData указывает на Box (Rust heap),
    // поэтому оборачиваем PROPVARIANT в ManuallyDrop, чтобы не было double/free чужой памяти.
    let mut pv = ManuallyDrop::new(PROPVARIANT::default());
    pv.Anonymous = PROPVARIANT_0 {
        Anonymous: ManuallyDrop::new(PROPVARIANT_0_0 {
            vt: VT_BLOB,
            wReserved1: 0,
            wReserved2: 0,
            wReserved3: 0,
            Anonymous: PROPVARIANT_0_0_0 {
                blob: BLOB {
                    cbSize: size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>() as u32,
                    pBlobData: params.as_ref() as *const _ as *mut u8,
                },
            },
        }),
    };

    let (tx, rx) = mpsc::channel();
    let handler = ActivationHandler {
        tx: Mutex::new(Some(tx)),
    };
    let handler_iface: IActivateAudioInterfaceCompletionHandler = handler.into();

    let op = unsafe {
        ActivateAudioInterfaceAsync(
            VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            &IAudioClient::IID,
            Some(&*pv as *const PROPVARIANT),
            &handler_iface,
        )
    }
    .map_err(|e| format!("ActivateAudioInterfaceAsync: {e}"))?;

    let client = match rx.recv_timeout(Duration::from_secs(10)) {
        Ok(Ok(c)) => Ok(c),
        Ok(Err(e)) => Err(e),
        Err(_) => Err("timeout waiting for audio interface activation".to_string()),
    };
    drop(op);
    drop(params);
    drop(handler_iface);
    client
}

enum CaptureFormat {
    F32,
    I16,
}

fn try_init_client(client: &IAudioClient) -> Result<(CaptureFormat, i64), String> {
    let flags = AUDCLNT_STREAMFLAGS_LOOPBACK
        | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
        | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    // 500ms buffer
    let buffer_duration: i64 = 5_000_000;

    let f32_format = WAVEFORMATEX {
        wFormatTag: 3, // WAVE_FORMAT_IEEE_FLOAT
        nChannels: 2,
        nSamplesPerSec: 44100,
        nAvgBytesPerSec: 44100 * 2 * 4,
        nBlockAlign: 8,
        wBitsPerSample: 32,
        cbSize: 0,
    };
    let r32 = unsafe {
        client.Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            flags,
            buffer_duration,
            0,
            &f32_format,
            None,
        )
    };
    if r32.is_ok() {
        return Ok((CaptureFormat::F32, buffer_duration));
    }

    let i16_format = WAVEFORMATEX {
        wFormatTag: 1, // WAVE_FORMAT_PCM
        nChannels: 2,
        nSamplesPerSec: 44100,
        nAvgBytesPerSec: 44100 * 2 * 2,
        nBlockAlign: 4,
        wBitsPerSample: 16,
        cbSize: 0,
    };
    let r16 = unsafe {
        client.Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            flags,
            buffer_duration,
            0,
            &i16_format,
            None,
        )
    };
    if r16.is_ok() {
        return Ok((CaptureFormat::I16, buffer_duration));
    }

    Err(format!(
        "IAudioClient::Initialize failed (f32: {:?}, i16: {:?})",
        r32, r16
    ))
}

fn push_samples(writer: &mut AudioWriter, samples: &[f32]) -> bool {
    for &s in samples {
        if !writer.push_sample(s) {
            return false;
        }
    }
    true
}

fn run_loopback_capture(
    pid: u32,
    writer: &mut AudioWriter,
    stop: &AtomicBool,
) -> Result<(), String> {
    let client = unsafe { activate_process_loopback(pid)? };
    let (format, _dur) = try_init_client(&client)?;
    let capture: IAudioCaptureClient = unsafe {
        client
            .GetService()
            .map_err(|e| format!("GetService IAudioCaptureClient: {e}"))?
    };
    unsafe {
        client
            .Start()
            .map_err(|e| format!("IAudioClient::Start: {e}"))?
    };

    let result = loop {
        if stop.load(Ordering::SeqCst) || writer.should_abort() {
            break Ok(());
        }

        let mut packet_frames = match unsafe { capture.GetNextPacketSize() } {
            Ok(n) => n,
            Err(e) => break Err(format!("GetNextPacketSize: {e}")),
        };

        if packet_frames == 0 {
            std::thread::sleep(Duration::from_millis(5));
            continue;
        }

        let mut failed: Option<String> = None;
        while packet_frames > 0 {
            let mut data: *mut u8 = ptr::null_mut();
            let mut frames: u32 = 0;
            let mut flags: u32 = 0;

            if let Err(e) =
                unsafe { capture.GetBuffer(&mut data, &mut frames, &mut flags, None, None) }
            {
                failed = Some(format!("GetBuffer: {e}"));
                break;
            }

            if frames > 0 {
                let silent = (flags & (AUDCLNT_BUFFERFLAGS_SILENT.0 as u32)) != 0;
                if !silent && !data.is_null() {
                    let ok = match format {
                        CaptureFormat::F32 => {
                            let slice = unsafe {
                                std::slice::from_raw_parts(data as *const f32, frames as usize * 2)
                            };
                            push_samples(writer, slice)
                        }
                        CaptureFormat::I16 => {
                            let slice = unsafe {
                                std::slice::from_raw_parts(data as *const i16, frames as usize * 2)
                            };
                            let mut ok = true;
                            for &v in slice {
                                let s = v as f32 / 32768.0f32;
                                if !writer.push_sample(s) {
                                    ok = false;
                                    break;
                                }
                            }
                            ok
                        }
                    };
                    if !ok {
                        break;
                    }
                }
            }

            if let Err(e) = unsafe { capture.ReleaseBuffer(frames) } {
                failed = Some(format!("ReleaseBuffer: {e}"));
                break;
            }

            if stop.load(Ordering::SeqCst) || writer.should_abort() {
                break;
            }
            packet_frames = match unsafe { capture.GetNextPacketSize() } {
                Ok(n) => n,
                Err(e) => {
                    failed = Some(format!("GetNextPacketSize: {e}"));
                    break;
                }
            };
        }

        if let Some(e) = failed {
            if stop.load(Ordering::SeqCst) || writer.should_abort() {
                break Ok(());
            }
            break Err(e);
        }
    };

    let _ = unsafe { client.Stop() };
    result
}

pub(crate) fn start_capture_worker(
    producer: ringbuf::HeapProd<f32>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
) {
    let com_ok = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).is_ok() };

    let start = Instant::now();
    let pid = loop {
        if let Some(e) = crate::spotify_web::web_error() {
            set_playback_info("error", Some(format!("WebView2: {e}")), None);
            if com_ok {
                unsafe { CoUninitialize() };
            }
            return;
        }
        let p = crate::spotify_web::web_process_id();
        if p != 0 {
            break p;
        }
        if stop.load(Ordering::SeqCst) {
            if com_ok {
                unsafe { CoUninitialize() };
            }
            return;
        }
        if start.elapsed() > Duration::from_secs(30) {
            set_playback_info(
                "error",
                Some("WebView2 не запустился за 30 секунд".to_string()),
                None,
            );
            if com_ok {
                unsafe { CoUninitialize() };
            }
            return;
        }
        std::thread::sleep(Duration::from_millis(100));
    };

    let mut writer = AudioWriter::new_direct(producer, stop.clone(), skip);
    if let Err(e) = run_loopback_capture(pid, &mut writer, &stop)
        && !stop.load(Ordering::SeqCst)
    {
        set_playback_info("error", Some(format!("Spotify capture: {e}")), None);
    }

    if com_ok {
        unsafe { CoUninitialize() };
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use ringbuf::HeapRb;
    use ringbuf::traits::{Consumer, Split};

    #[test]
    fn pushes_captured_samples_into_writer() {
        let rb = HeapRb::<f32>::new(8);
        let (producer, mut consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop, skip);

        assert!(push_samples(&mut writer, &[0.1, 0.2, 0.3]));
        assert_eq!(consumer.try_pop(), Some(0.1));
        assert_eq!(consumer.try_pop(), Some(0.2));
        assert_eq!(consumer.try_pop(), Some(0.3));
    }
}
