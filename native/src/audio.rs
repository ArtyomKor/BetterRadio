//! Shared audio pipeline: ring buffer, playback state and HTTP-to-PCM decoding.
//!
//! Yandex tracks are streamed over HTTP, decoded with Symphonia and pushed
//! through the crossfade writer into a bounded ring buffer. The C# layer pulls
//! interleaved stereo f32 samples from it inside a Unity PCMReaderCallback.

use std::collections::VecDeque;
use std::io::Read;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};

use ringbuf::HeapCons;
use ringbuf::traits::Consumer;
use symphonia::core::audio::SampleBuffer;
use symphonia::core::codecs::DecoderOptions;
use symphonia::core::errors::Error as SymphoniaError;
use symphonia::core::formats::FormatOptions;
use symphonia::core::io::{MediaSourceStream, ReadOnlySource};
use symphonia::core::meta::MetadataOptions;
use symphonia::core::probe::Hint;

use crate::crossfade::AudioWriter;
use crate::status::clear_playback_info;

pub const RING_CAPACITY: usize = 44100 * 2 * 10;

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum StreamSource {
    Yandex,
    SpotifyWeb,
}

pub struct AudioState {
    consumer: HeapCons<f32>,
    playing: Arc<AtomicBool>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
    source: StreamSource,
}

static AUDIO_STATE: Mutex<Option<AudioState>> = Mutex::new(None);

#[derive(Debug, PartialEq, Eq)]
pub enum DecodeOutcome {
    Finished,
    Stopped,
    Skipped,
}

/// Ставит новое состояние активного потока (используется станциями Яндекс/Spotify).
pub fn install_audio_state(
    consumer: HeapCons<f32>,
    playing: Arc<AtomicBool>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
    source: StreamSource,
) {
    let mut state = match AUDIO_STATE.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    *state = Some(AudioState {
        consumer,
        playing,
        stop,
        skip,
        source,
    });
}

pub fn is_spotify_web_active() -> bool {
    let state = match AUDIO_STATE.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    match state.as_ref() {
        Some(s) => s.source == StreamSource::SpotifyWeb && s.playing.load(Ordering::SeqCst),
        None => false,
    }
}

struct HttpBufferState {
    buf: VecDeque<u8>,
    eof: bool,
    error: Option<String>,
}

struct HttpShared {
    state: Mutex<HttpBufferState>,
    cond: Condvar,
    cancel: AtomicBool,
}

/// Отдельный поток непрерывно вычитывает HTTP-ответ в память, чтобы соединение
/// не простаивало, пока декодер ждёт места в кольцевом буфере (иначе CDN рвёт
/// соединение и трек обрывается с "request or response body error").
struct HttpReadSource {
    shared: Arc<HttpShared>,
}

impl Drop for HttpReadSource {
    fn drop(&mut self) {
        self.shared.cancel.store(true, Ordering::SeqCst);
        let _guard = self.shared.state.lock();
        self.shared.cond.notify_all();
    }
}

impl HttpReadSource {
    fn spawn(mut response: reqwest::blocking::Response) -> Self {
        let shared = Arc::new(HttpShared {
            state: Mutex::new(HttpBufferState {
                buf: VecDeque::with_capacity(65536),
                eof: false,
                error: None,
            }),
            cond: Condvar::new(),
            cancel: AtomicBool::new(false),
        });

        let reader_shared = shared.clone();
        std::thread::spawn(move || {
            let mut chunk = [0u8; 16384];
            loop {
                if reader_shared.cancel.load(Ordering::SeqCst) {
                    break;
                }
                match response.read(&mut chunk) {
                    Ok(0) => {
                        let mut st = match reader_shared.state.lock() {
                            Ok(g) => g,
                            Err(e) => e.into_inner(),
                        };
                        st.eof = true;
                        reader_shared.cond.notify_all();
                        break;
                    }
                    Ok(n) => {
                        let mut st = match reader_shared.state.lock() {
                            Ok(g) => g,
                            Err(e) => e.into_inner(),
                        };
                        st.buf.extend(&chunk[..n]);
                        reader_shared.cond.notify_all();
                    }
                    Err(e) => {
                        let mut st = match reader_shared.state.lock() {
                            Ok(g) => g,
                            Err(e) => e.into_inner(),
                        };
                        st.error = Some(e.to_string());
                        reader_shared.cond.notify_all();
                        break;
                    }
                }
            }
        });

        Self { shared }
    }
}

impl Read for HttpReadSource {
    fn read(&mut self, buf: &mut [u8]) -> std::io::Result<usize> {
        if buf.is_empty() {
            return Ok(0);
        }
        let mut st = match self.shared.state.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        loop {
            if !st.buf.is_empty() {
                let n = buf.len().min(st.buf.len());
                for item in buf.iter_mut().take(n) {
                    *item = st.buf.pop_front().unwrap();
                }
                return Ok(n);
            }
            if let Some(err) = st.error.take() {
                return Err(std::io::Error::other(err));
            }
            if st.eof {
                return Ok(0);
            }
            st = match self.shared.cond.wait(st) {
                Ok(g) => g,
                Err(e) => e.into_inner(),
            };
        }
    }
}

/// Стримово скачивает и декодирует один трек, отправляя PCM в AudioWriter (с кроссфейдом).
pub fn decode_url_to_writer(
    client: &reqwest::blocking::Client,
    url: &str,
    extension: &str,
    writer: &mut AudioWriter,
) -> Result<DecodeOutcome, String> {
    if writer.should_abort() {
        return Ok(DecodeOutcome::Stopped);
    }

    let response = client
        .get(url)
        .header("User-Agent", "Yandex-Music-Client/24023621")
        .send()
        .map_err(|e| format!("HTTP request failed: {}", e))?;

    if !response.status().is_success() {
        return Err(format!("HTTP status {}", response.status().as_u16()));
    }

    let source = ReadOnlySource::new(HttpReadSource::spawn(response));
    let mss = MediaSourceStream::new(Box::new(source), Default::default());

    let mut hint = Hint::new();
    if !extension.is_empty() {
        hint.with_extension(extension);
    }

    let probed = symphonia::default::get_probe()
        .format(
            &hint,
            mss,
            &FormatOptions::default(),
            &MetadataOptions::default(),
        )
        .map_err(|e| format!("Probe failed: {}", e))?;

    let mut format = probed.format;

    let track = format
        .default_track()
        .ok_or_else(|| "No default track".to_string())?;

    let track_id = track.id;
    let mut decoder = symphonia::default::get_codecs()
        .make(&track.codec_params, &DecoderOptions::default())
        .map_err(|e| format!("Decoder creation failed: {}", e))?;

    loop {
        if writer.should_abort() {
            return Ok(if writer.skip_flag() {
                DecodeOutcome::Skipped
            } else {
                DecodeOutcome::Stopped
            });
        }

        let packet = match format.next_packet() {
            Ok(p) => p,
            Err(SymphoniaError::IoError(e)) if e.kind() == std::io::ErrorKind::UnexpectedEof => {
                break;
            }
            Err(SymphoniaError::ResetRequired) => {
                break;
            }
            Err(e) => {
                return Err(format!("Format read error: {}", e));
            }
        };

        if packet.track_id() != track_id {
            continue;
        }

        let decoded = match decoder.decode(&packet) {
            Ok(d) => d,
            Err(SymphoniaError::DecodeError(e)) => {
                eprintln!("[radio_core] Decode error (skipping packet): {}", e);
                continue;
            }
            Err(e) => {
                return Err(format!("Decoder error: {}", e));
            }
        };

        let spec = *decoded.spec();
        let duration = decoded.capacity() as u64;
        let mut sample_buf = SampleBuffer::<f32>::new(duration, spec);
        sample_buf.copy_interleaved_ref(decoded);

        let samples = sample_buf.samples();
        for &sample in samples {
            if !writer.push_sample(sample) {
                return Ok(if writer.skip_flag() {
                    DecodeOutcome::Skipped
                } else {
                    DecodeOutcome::Stopped
                });
            }
        }
    }

    Ok(DecodeOutcome::Finished)
}

#[unsafe(no_mangle)]
pub extern "C" fn read_audio_buffer(out_data: *mut f32, frames: i32) -> i32 {
    if out_data.is_null() || frames <= 0 {
        return 0;
    }

    let total_samples = (frames as usize) * 2;
    let mut written = 0usize;

    let mut state_guard = match AUDIO_STATE.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };

    if let Some(state) = state_guard.as_mut() {
        let skip = state.skip.load(Ordering::SeqCst);
        if skip {
            // Пропуск трека: выбрасываем остатки старого трека из кольца
            while state.consumer.try_pop().is_some() {}
        } else if state.playing.load(Ordering::SeqCst) {
            while written < total_samples {
                match state.consumer.try_pop() {
                    Some(sample) => {
                        unsafe {
                            *out_data.add(written) = sample;
                        }
                        written += 1;
                    }
                    None => break,
                }
            }
        }
    }

    while written < total_samples {
        unsafe {
            *out_data.add(written) = 0.0;
        }
        written += 1;
    }

    if state_guard.is_some() { frames } else { 0 }
}

#[unsafe(no_mangle)]
pub extern "C" fn stop_playback() {
    let _ = catch_unwind(AssertUnwindSafe(stop_playback_internal));
}

pub fn stop_playback_internal() {
    let was_web;
    {
        let mut state = match AUDIO_STATE.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        was_web = match state.as_ref() {
            Some(s) => s.source == StreamSource::SpotifyWeb,
            None => false,
        };
        if let Some(s) = state.as_ref() {
            s.stop.store(true, Ordering::SeqCst);
            s.playing.store(false, Ordering::SeqCst);
        }
        *state = None;
    }
    clear_playback_info();
    if was_web {
        crate::spotify_web::notify_pause();
    }
}

/// Пропускает текущий трек активной станции (Яндекс или Spotify).
#[unsafe(no_mangle)]
pub extern "C" fn skip_current_track() -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let mut state = match AUDIO_STATE.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        let is_web = match state.as_ref() {
            Some(s) => s.source == StreamSource::SpotifyWeb,
            None => return false,
        };
        if is_web {
            drop(state);
            return crate::spotify_web::skip_next();
        }
        if let Some(s) = state.as_mut() {
            s.skip.store(true, Ordering::SeqCst);
            while s.consumer.try_pop().is_some() {}
            true
        } else {
            false
        }
    }));
    result.unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;
    use ringbuf::HeapRb;
    use ringbuf::traits::Split;

    #[test]
    fn reads_pcm_and_zero_fills_underrun() {
        let rb = HeapRb::<f32>::new(16);
        let (producer, consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop.clone(), skip.clone());
        assert!(writer.push_sample(0.25));
        assert!(writer.push_sample(0.5));

        install_audio_state(
            consumer,
            Arc::new(AtomicBool::new(true)),
            stop,
            skip,
            StreamSource::Yandex,
        );

        let mut out = [9.0f32; 4];
        let frames = read_audio_buffer(out.as_mut_ptr(), 2);
        assert_eq!(frames, 2);
        assert_eq!(out, [0.25, 0.5, 0.0, 0.0]);

        // Cleanup without touching playback status used by other tests.
        *AUDIO_STATE.lock().unwrap() = None;
    }

    #[test]
    fn handles_invalid_arguments_safely() {
        let mut out = [1.0f32; 4];
        assert_eq!(read_audio_buffer(std::ptr::null_mut(), 2), 0);
        assert_eq!(read_audio_buffer(out.as_mut_ptr(), 0), 0);
        assert_eq!(read_audio_buffer(out.as_mut_ptr(), -1), 0);
    }
}
