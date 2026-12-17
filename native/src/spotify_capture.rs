//! WASAPI process-loopback capture for the WebView2 process tree.
//!
//! Uses the Windows 10 2004+ ActivateAudioInterfaceAsync process-loopback API
//! (VAD\\Process_Loopback) to capture only the audio rendered by the official
//! Spotify web player process (and its child processes) into our ring buffer.
//! The game audio and other applications are not captured.

use std::collections::HashMap;
use std::fs;
use std::mem::{ManuallyDrop, size_of};
use std::path::PathBuf;
use std::ptr;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::time::{Duration, Instant};

use windows::Win32::Foundation::CloseHandle;
use windows::Win32::Media::Audio::{
    AUDCLNT_BUFFERFLAGS_SILENT, AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
    AUDCLNT_STREAMFLAGS_LOOPBACK, AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
    AUDIOCLIENT_ACTIVATION_PARAMS, AUDIOCLIENT_ACTIVATION_PARAMS_0,
    AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS,
    ActivateAudioInterfaceAsync, DEVICE_STATE_ACTIVE, IActivateAudioInterfaceAsyncOperation,
    IActivateAudioInterfaceCompletionHandler, IActivateAudioInterfaceCompletionHandler_Impl,
    IAudioCaptureClient, IAudioClient, IAudioSessionControl2, IAudioSessionManager2,
    IMMDeviceEnumerator, ISimpleAudioVolume, PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
    VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, WAVEFORMATEX, eRender,
};
use windows::Win32::System::Com::StructuredStorage::{
    PROPVARIANT, PROPVARIANT_0, PROPVARIANT_0_0, PROPVARIANT_0_0_0,
};
use windows::Win32::System::Com::{
    BLOB, CLSCTX_ALL, COINIT_MULTITHREADED, CoCreateInstance, CoInitializeEx, CoUninitialize,
    IAgileObject, IAgileObject_Impl,
};
use windows::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use windows::Win32::System::Variant::VT_BLOB;
use windows::core::{GUID, HRESULT, Interface, Ref};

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

#[derive(Clone, Copy)]
enum CaptureFormat {
    F32,
    I16,
}

const SPOTIFY_LOW_VOLUME: f32 = 0.0001; // -80 dB: inaudible but still present in float capture
const SPOTIFY_CAPTURE_GAIN: f32 = 1.0 / SPOTIFY_LOW_VOLUME;
const VOLUME_RAMP_HOLD: Duration = Duration::from_millis(700);
const VOLUME_RESTORE_DELAY: Duration = Duration::from_millis(250);
const VOLUME_RESCAN_INTERVAL: Duration = Duration::from_millis(300);

fn volume_state_path() -> PathBuf {
    std::env::temp_dir()
        .join("BetterRadio")
        .join("spotify_volume.txt")
}

fn format_saved_volume(volume: f32, muted: bool) -> String {
    format!(
        "volume={}\nmute={}\n",
        volume,
        if muted { "1" } else { "0" }
    )
}

fn parse_saved_volume(text: &str) -> Option<(f32, bool)> {
    let mut volume = None;
    let mut muted = None;
    for line in text.lines() {
        let line = line.trim();
        if let Some(value) = line.strip_prefix("volume=") {
            let parsed = value.trim().parse::<f32>().ok()?;
            if parsed.is_finite() {
                volume = Some(parsed.clamp(0.0, 1.0));
            }
        } else if let Some(value) = line.strip_prefix("mute=") {
            match value.trim() {
                "1" | "true" | "True" => muted = Some(true),
                "0" | "false" | "False" => muted = Some(false),
                _ => {}
            }
        }
    }
    Some((volume?, muted?))
}

fn read_saved_volume() -> Option<(f32, bool)> {
    fs::read_to_string(volume_state_path())
        .ok()
        .and_then(|text| parse_saved_volume(&text))
}

fn write_saved_volume(volume: f32, muted: bool) -> bool {
    let path = volume_state_path();
    if let Some(dir) = path.parent()
        && fs::create_dir_all(dir).is_err()
    {
        return false;
    }
    fs::write(path, format_saved_volume(volume, muted)).is_ok()
}

fn clear_saved_volume() {
    let _ = fs::remove_file(volume_state_path());
}

fn process_parent_map() -> HashMap<u32, u32> {
    let mut map = HashMap::new();
    unsafe {
        let Ok(snapshot) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else {
            return map;
        };
        let mut entry: PROCESSENTRY32W = std::mem::zeroed();
        entry.dwSize = size_of::<PROCESSENTRY32W>() as u32;
        if Process32FirstW(snapshot, &mut entry).is_ok() {
            loop {
                if entry.th32ProcessID != 0 {
                    map.insert(entry.th32ProcessID, entry.th32ParentProcessID);
                }
                if Process32NextW(snapshot, &mut entry).is_err() {
                    break;
                }
            }
        }
        let _ = CloseHandle(snapshot);
    }
    map
}

fn is_in_process_tree(pid: u32, root: u32, parents: &HashMap<u32, u32>) -> bool {
    let mut current = pid;
    for _ in 0..128 {
        if current == root {
            return true;
        }
        if current == 0 {
            break;
        }
        match parents.get(&current) {
            Some(&parent) => current = parent,
            None => break,
        }
    }
    false
}

/// Finds audio sessions belonging to the WebView2 process tree on all active
/// render endpoints.
fn render_sessions_for_tree(root_pid: u32) -> Vec<ISimpleAudioVolume> {
    let mut out = Vec::new();
    let parents = process_parent_map();
    unsafe {
        let clsid = GUID::from_u128(0xbcde0395_e52f_467c_8e3d_c4579291692e);
        let enumerator: IMMDeviceEnumerator = match CoCreateInstance(&clsid, None, CLSCTX_ALL) {
            Ok(value) => value,
            Err(_) => return out,
        };
        let Ok(collection) = enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE) else {
            return out;
        };
        let devices = collection.GetCount().unwrap_or(0);
        for i in 0..devices {
            let Ok(device) = collection.Item(i) else {
                continue;
            };
            let manager: IAudioSessionManager2 = match device.Activate(CLSCTX_ALL, None) {
                Ok(value) => value,
                Err(_) => continue,
            };
            let Ok(sessions) = manager.GetSessionEnumerator() else {
                continue;
            };
            let count = sessions.GetCount().unwrap_or(0);
            for j in 0..count {
                let Ok(control) = sessions.GetSession(j) else {
                    continue;
                };
                let Ok(control2) = control.cast::<IAudioSessionControl2>() else {
                    continue;
                };
                let pid = control2.GetProcessId().unwrap_or(0);
                if pid == 0 || !is_in_process_tree(pid, root_pid, &parents) {
                    continue;
                }
                if let Ok(volume) = control.cast::<ISimpleAudioVolume>() {
                    out.push(volume);
                }
            }
        }
    }
    out
}

/// Lowers the WebView2 session volume to -80 dB so the web player is inaudible
/// while WASAPI process loopback still receives the signal (process loopback
/// taps after per-app volume, so muting or setting volume to zero kills capture).
/// The captured samples are amplified back by 1 / SPOTIFY_LOW_VOLUME.
struct CaptureVolume {
    root_pid: u32,
    saved: Option<(f32, bool)>,
    lowered: bool,
    last_scan: Instant,
    hold_until: Instant,
}

impl CaptureVolume {
    fn new(root_pid: u32) -> Self {
        let saved = read_saved_volume();
        Self {
            root_pid,
            saved,
            lowered: false,
            last_scan: Instant::now() - VOLUME_RESCAN_INTERVAL,
            hold_until: Instant::now(),
        }
    }

    fn tick(&mut self) {
        if self.last_scan.elapsed() < VOLUME_RESCAN_INTERVAL {
            return;
        }
        self.last_scan = Instant::now();
        let sessions = render_sessions_for_tree(self.root_pid);
        if sessions.is_empty() {
            self.lowered = false;
            return;
        }

        if self.saved.is_none() {
            let first = &sessions[0];
            let volume = unsafe { first.GetMasterVolume() }
                .unwrap_or(1.0)
                .clamp(0.0, 1.0);
            let muted = unsafe { first.GetMute() }
                .map(|value| value.as_bool())
                .unwrap_or(false);
            if !write_saved_volume(volume, muted) {
                self.lowered = false;
                return;
            }
            self.saved = Some((volume, muted));
        }

        let mut changed = false;
        let mut all_lowered = true;
        for session in &sessions {
            let current = unsafe { session.GetMasterVolume() }.unwrap_or(1.0);
            let muted = unsafe { session.GetMute() }
                .map(|value| value.as_bool())
                .unwrap_or(false);
            if muted && unsafe { session.SetMute(false, ptr::null()) }.is_ok() {
                changed = true;
            }
            if current > SPOTIFY_LOW_VOLUME * 1.5
                && unsafe { session.SetMasterVolume(SPOTIFY_LOW_VOLUME, ptr::null()) }.is_ok()
            {
                changed = true;
            }
            let now_volume = unsafe { session.GetMasterVolume() }.unwrap_or(current);
            let now_muted = unsafe { session.GetMute() }
                .map(|value| value.as_bool())
                .unwrap_or(muted);
            if now_muted || now_volume > SPOTIFY_LOW_VOLUME * 1.5 {
                all_lowered = false;
            }
        }

        if changed {
            self.hold_until = Instant::now() + VOLUME_RAMP_HOLD;
        }
        self.lowered = all_lowered;
    }

    /// Returns 1 / LOW_VOLUME once the volume ramp has settled, 0 while the
    /// WebView2 output is still audible or not yet lowered (drop those samples).
    fn capture_gain(&self) -> f32 {
        if self.lowered && Instant::now() >= self.hold_until {
            SPOTIFY_CAPTURE_GAIN
        } else {
            0.0
        }
    }

    fn restore(&mut self) {
        let Some((volume, muted)) = self.saved.take() else {
            return;
        };
        // Give the webview a moment to process the pause command before raising volume.
        std::thread::sleep(VOLUME_RESTORE_DELAY);
        let sessions = render_sessions_for_tree(self.root_pid);
        if sessions.is_empty() {
            self.saved = Some((volume, muted));
            return;
        }
        for session in &sessions {
            let _ = unsafe { session.SetMute(false, ptr::null()) };
            let _ = unsafe { session.SetMasterVolume(volume, ptr::null()) };
            if muted {
                let _ = unsafe { session.SetMute(true, ptr::null()) };
            }
        }
        clear_saved_volume();
    }
}

impl Drop for CaptureVolume {
    fn drop(&mut self) {
        self.restore();
    }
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

fn push_scaled_samples(writer: &mut AudioWriter, samples: &[f32], gain: f32) -> bool {
    if gain <= 0.0 {
        return true;
    }
    let mut chunk = [0.0f32; 1024];
    let mut len = 0usize;
    for &s in samples {
        chunk[len] = (s * gain).clamp(-1.0, 1.0);
        len += 1;
        if len == chunk.len() {
            if !writer.push_samples(&chunk) {
                return false;
            }
            len = 0;
        }
    }
    if len > 0 {
        return writer.push_samples(&chunk[..len]);
    }
    true
}

#[cfg(test)]
fn push_samples(writer: &mut AudioWriter, samples: &[f32]) -> bool {
    push_scaled_samples(writer, samples, 1.0)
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
    let mut volume = match format {
        CaptureFormat::F32 => Some(CaptureVolume::new(pid)),
        CaptureFormat::I16 => None,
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
        if let Some(control) = volume.as_mut() {
            control.tick();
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
                            let gain = volume.as_ref().map_or(1.0, |v| v.capture_gain());
                            let slice = unsafe {
                                std::slice::from_raw_parts(data as *const f32, frames as usize * 2)
                            };
                            push_scaled_samples(writer, slice, gain)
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
    drop(volume);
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
                Some("WebView2 failed to start within 30 seconds".to_string()),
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
    fn formats_and_parses_saved_volume_state() {
        let text = format_saved_volume(0.42, true);
        assert_eq!(parse_saved_volume(&text), Some((0.42, true)));
        assert_eq!(
            parse_saved_volume("volume=2.0\nmute=0\n").map(|(v, _)| v),
            Some(1.0)
        );
        assert!(parse_saved_volume("garbage").is_none());
        assert!(parse_saved_volume("volume=0.5").is_none());
    }

    #[test]
    fn scales_and_clamps_captured_samples() {
        let rb = HeapRb::<f32>::new(8);
        let (producer, mut consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop, skip);

        assert!(push_scaled_samples(
            &mut writer,
            &[0.0001, -0.0001],
            10_000.0
        ));
        assert!((consumer.try_pop().unwrap() - 1.0).abs() < 1e-4);
        assert!((consumer.try_pop().unwrap() + 1.0).abs() < 1e-4);
        assert!(push_scaled_samples(&mut writer, &[0.5], 0.0));
        assert_eq!(consumer.try_pop(), None);
    }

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
