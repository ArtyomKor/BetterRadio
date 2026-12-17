//! Shared audio pipeline: ring buffer, playback state and HTTP-to-PCM decoding.
//!
//! Station URL tracks are streamed over HTTP with per-track request headers,
//! decoded with Symphonia and pushed through the crossfade writer into a
//! bounded ring buffer. The C# layer pulls interleaved stereo f32 samples from
//! it inside a Unity PCMReaderCallback.

use std::collections::VecDeque;
use std::io::Read;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Condvar, Mutex};

use reqwest::header::HeaderMap;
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
use crate::http::content_range_total;
use crate::prefetch::take_prefetch;
use crate::status::clear_playback_info;

pub const RING_CAPACITY: usize = 44100 * 2 * 10;

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum StreamSource {
    SpotifyWeb,
    UrlQueue,
    PcmSink,
}

const OUTPUT_SAMPLE_RATE: u32 = 44100;
const OUTPUT_FADE_FRAMES: u32 = 64;

pub struct AudioState {
    consumer: HeapCons<f32>,
    playing: Arc<AtomicBool>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
    source: StreamSource,
    last_left: f32,
    last_right: f32,
    fade_in_left: u32,
    fade_out_left: u32,
}

static AUDIO_STATE: Mutex<Option<AudioState>> = Mutex::new(None);

#[derive(Debug, PartialEq, Eq)]
pub enum DecodeOutcome {
    Finished,
    Stopped,
    Skipped,
}

/// Installs the active stream state (URL queue, PCM sink or Spotify capture).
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
        last_left: 0.0,
        last_right: 0.0,
        fade_in_left: OUTPUT_FADE_FRAMES,
        fade_out_left: 0,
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

const HTTP_RANGE_CHUNK: u64 = 1024 * 1024;
const HTTP_RANGE_MIN_CHUNK: u64 = 1024;

impl HttpReadSource {
    fn spawn_range(
        client: reqwest::blocking::Client,
        url: String,
        start_offset: u64,
        headers: HeaderMap,
    ) -> Self {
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
        let spawn_result = std::thread::Builder::new()
            .name("BetterRadioAudioHttp".to_string())
            .spawn(move || {
                let run = || -> Result<(), String> {
                    let mut offset = start_offset;
                    let mut chunk_len = HTTP_RANGE_CHUNK;
                    let mut total: Option<u64> = None;
                    let mut tried_no_range = false;

                    loop {
                        if reader_shared.cancel.load(Ordering::SeqCst) {
                            return Ok(());
                        }

                        let use_range = !tried_no_range;
                        let requested_end = if use_range {
                            let end = offset.saturating_add(chunk_len.saturating_sub(1));
                            let end = match total {
                                Some(t) if t > 0 => end.min(t.saturating_sub(1)),
                                _ => end,
                            };
                            if offset > end {
                                return Ok(());
                            }
                            Some(end)
                        } else {
                            None
                        };

                        let mut request = client.get(&url).headers(headers.clone());
                        if let Some(end) = requested_end {
                            request = request.header("Range", format!("bytes={offset}-{end}"));
                        }
                        let response = request
                            .send()
                            .map_err(|e| format!("HTTP request failed: {}", e))?;
                        let status = response.status().as_u16();

                        if status == 200 {
                            // Server ignored Range (or we deliberately retried
                            // without it): stream the full body, skipping any
                            // already-consumed prefix.
                            let mut response = response;
                            let mut skip = if offset > 0 { offset } else { 0 };
                            let mut buf = [0u8; 16384];
                            loop {
                                if reader_shared.cancel.load(Ordering::SeqCst) {
                                    return Ok(());
                                }
                                match response.read(&mut buf) {
                                    Ok(0) => return Ok(()),
                                    Ok(n) => {
                                        let mut slice = &buf[..n];
                                        if skip > 0 {
                                            let skip_now = skip.min(slice.len() as u64) as usize;
                                            skip -= skip_now as u64;
                                            slice = &slice[skip_now..];
                                        }
                                        if !slice.is_empty() {
                                            let mut st = match reader_shared.state.lock() {
                                                Ok(g) => g,
                                                Err(e) => e.into_inner(),
                                            };
                                            st.buf.extend(slice);
                                            reader_shared.cond.notify_all();
                                        }
                                    }
                                    Err(e) => {
                                        return Err(format!("HTTP read failed: {}", e));
                                    }
                                }
                            }
                        }

                        if status == 206 {
                            if let Some(t) = response
                                .headers()
                                .get("content-range")
                                .and_then(|v| v.to_str().ok())
                                .and_then(content_range_total)
                            {
                                total = Some(t);
                            }
                            let expected = requested_end
                                .map(|end| end.saturating_sub(offset) + 1)
                                .unwrap_or(0);
                            let mut response = response;
                            let mut bytes_read = 0u64;
                            let mut buf = [0u8; 16384];
                            loop {
                                if reader_shared.cancel.load(Ordering::SeqCst) {
                                    return Ok(());
                                }
                                match response.read(&mut buf) {
                                    Ok(0) => break,
                                    Ok(n) => {
                                        bytes_read += n as u64;
                                        let mut st = match reader_shared.state.lock() {
                                            Ok(g) => g,
                                            Err(e) => e.into_inner(),
                                        };
                                        st.buf.extend(&buf[..n]);
                                        reader_shared.cond.notify_all();
                                    }
                                    Err(e) => {
                                        return Err(format!("HTTP read failed: {}", e));
                                    }
                                }
                            }

                            if bytes_read == 0 {
                                return Ok(());
                            }
                            offset = offset.saturating_add(bytes_read);
                            if let Some(t) = total
                                && offset >= t
                            {
                                return Ok(());
                            }
                            if expected > 0 && bytes_read < expected {
                                return Ok(());
                            }
                            continue;
                        }

                        if status == 416 {
                            return Ok(());
                        }

                        if status == 403 || status == 400 {
                            // Googlevideo rqh=1 rejects ranges whose end is past
                            // EOF (and sometimes any range). Try a smaller span,
                            // then fall back to a plain full GET.
                            if use_range && chunk_len > HTTP_RANGE_MIN_CHUNK {
                                chunk_len = (chunk_len / 2).max(HTTP_RANGE_MIN_CHUNK);
                                continue;
                            }
                            if !tried_no_range {
                                tried_no_range = true;
                                continue;
                            }
                        }

                        return Err(format!("HTTP status {status}"));
                    }
                };

                if let Err(error) = run() {
                    let mut st = match reader_shared.state.lock() {
                        Ok(g) => g,
                        Err(e) => e.into_inner(),
                    };
                    st.error = Some(error);
                    reader_shared.cond.notify_all();
                } else {
                    let mut st = match reader_shared.state.lock() {
                        Ok(g) => g,
                        Err(e) => e.into_inner(),
                    };
                    st.eof = true;
                    reader_shared.cond.notify_all();
                }
            });

        if spawn_result.is_err() {
            let mut st = match shared.state.lock() {
                Ok(g) => g,
                Err(e) => e.into_inner(),
            };
            st.error = Some("failed to spawn audio HTTP thread".to_string());
            st.eof = true;
        }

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
                let (front, back) = st.buf.as_slices();
                let from_front = buf.len().min(front.len());
                buf[..from_front].copy_from_slice(&front[..from_front]);
                let mut n = from_front;
                if n < buf.len() && !back.is_empty() {
                    let from_back = (buf.len() - n).min(back.len());
                    buf[n..n + from_back].copy_from_slice(&back[..from_back]);
                    n += from_back;
                }
                st.buf.drain(..n);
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
struct DeferredSuffix {
    state: Mutex<DeferredSuffixState>,
    cond: Condvar,
}

struct DeferredSuffixState {
    source: Option<HttpReadSource>,
    error: Option<String>,
    ready: bool,
}

enum AudioReadSource {
    Http(HttpReadSource),
    Prefixed {
        prefix: Vec<u8>,
        offset: usize,
        suffix: Option<Arc<DeferredSuffix>>,
    },
}

impl Read for AudioReadSource {
    fn read(&mut self, buf: &mut [u8]) -> std::io::Result<usize> {
        if buf.is_empty() {
            return Ok(0);
        }
        match self {
            AudioReadSource::Http(source) => source.read(buf),
            AudioReadSource::Prefixed {
                prefix,
                offset,
                suffix,
            } => {
                if *offset < prefix.len() {
                    let n = buf.len().min(prefix.len() - *offset);
                    buf[..n].copy_from_slice(&prefix[*offset..*offset + n]);
                    *offset += n;
                    return Ok(n);
                }
                let suffix = match suffix {
                    Some(s) => s,
                    None => return Ok(0),
                };
                let mut state = match suffix.state.lock() {
                    Ok(g) => g,
                    Err(e) => e.into_inner(),
                };
                while !state.ready {
                    state = match suffix.cond.wait(state) {
                        Ok(g) => g,
                        Err(e) => e.into_inner(),
                    };
                }
                if let Some(error) = state.error.take() {
                    return Err(std::io::Error::other(error));
                }
                match state.source.as_mut() {
                    Some(source) => source.read(buf),
                    None => Ok(0),
                }
            }
        }
    }
}

fn open_prefixed_source(
    client: &reqwest::blocking::Client,
    url: &str,
    prefix: Vec<u8>,
    headers: &HeaderMap,
) -> AudioReadSource {
    let offset = prefix.len() as u64;
    let suffix = Arc::new(DeferredSuffix {
        state: Mutex::new(DeferredSuffixState {
            source: Some(HttpReadSource::spawn_range(
                client.clone(),
                url.to_string(),
                offset,
                headers.clone(),
            )),
            error: None,
            ready: true,
        }),
        cond: Condvar::new(),
    });
    AudioReadSource::Prefixed {
        prefix,
        offset: 0,
        suffix: Some(suffix),
    }
}

fn open_audio_source(
    client: &reqwest::blocking::Client,
    url: &str,
    headers: &HeaderMap,
) -> Result<AudioReadSource, String> {
    let prefetched = take_prefetch(url);
    if let Some(prefix) = prefetched.as_ref()
        && prefix.complete
    {
        return Ok(AudioReadSource::Prefixed {
            prefix: prefix.data.clone(),
            offset: 0,
            suffix: None,
        });
    }
    if let Some(prefix) = prefetched.filter(|p| !p.complete && !p.data.is_empty()) {
        // Start playing the cached prefix immediately; the remaining Range
        // request runs in the background.
        return Ok(open_prefixed_source(client, url, prefix.data, headers));
    }

    Ok(AudioReadSource::Http(HttpReadSource::spawn_range(
        client.clone(),
        url.to_string(),
        0,
        headers.clone(),
    )))
}

fn skip_sample_count(start_ms: u64, sample_rate: u32, channels: usize) -> u64 {
    start_ms
        .saturating_mul(sample_rate as u64)
        .saturating_mul(channels.max(1) as u64)
        / 1000
}

/// Converts decoded packets to interleaved 44.1 kHz stereo PCM for the shared
/// ring buffer. Handles mono/stereo layouts and resamples 48 kHz (and other
/// rates) with linear interpolation; the output clip has a fixed 44.1 kHz rate.
struct PcmResampler {
    source_rate: u32,
    source_channels: usize,
    step: f64,
    next_output_pos: f64,
    frame_index: u64,
    prev: Option<[f32; 2]>,
    scratch: Vec<f32>,
}

impl PcmResampler {
    fn new(source_rate: u32, source_channels: usize) -> Self {
        Self {
            source_rate,
            source_channels: source_channels.max(1),
            step: source_rate as f64 / OUTPUT_SAMPLE_RATE as f64,
            next_output_pos: 0.0,
            frame_index: 0,
            prev: None,
            scratch: Vec::with_capacity(8192),
        }
    }

    fn matches(&self, source_rate: u32, source_channels: usize) -> bool {
        self.source_rate == source_rate && self.source_channels == source_channels.max(1)
    }

    fn push_interleaved(&mut self, samples: &[f32], writer: &mut AudioWriter) -> bool {
        let channels = self.source_channels;
        let frames = samples.len() / channels;
        if frames == 0 {
            return true;
        }
        self.scratch.clear();

        if self.source_rate == OUTPUT_SAMPLE_RATE {
            for f in 0..frames {
                let base = f * channels;
                let left = samples[base];
                let right = if channels >= 2 {
                    samples[base + 1]
                } else {
                    left
                };
                self.scratch.push(left);
                self.scratch.push(right);
            }
            return writer.push_samples(&self.scratch);
        }

        for f in 0..frames {
            let base = f * channels;
            let left = samples[base];
            let right = if channels >= 2 {
                samples[base + 1]
            } else {
                left
            };
            let frame = [left, right];
            let idx = self.frame_index;

            if let Some(prev) = self.prev {
                while self.next_output_pos <= idx as f64 {
                    let out = if self.next_output_pos == idx as f64 {
                        frame
                    } else {
                        let frac =
                            (self.next_output_pos - (idx as f64 - 1.0)).clamp(0.0, 1.0) as f32;
                        [
                            prev[0] + (frame[0] - prev[0]) * frac,
                            prev[1] + (frame[1] - prev[1]) * frac,
                        ]
                    };
                    self.scratch.push(out[0]);
                    self.scratch.push(out[1]);
                    self.next_output_pos += self.step;
                }
            } else if self.next_output_pos <= idx as f64 {
                self.scratch.push(frame[0]);
                self.scratch.push(frame[1]);
                self.next_output_pos += self.step;
            }

            self.prev = Some(frame);
            self.frame_index += 1;

            if self.scratch.len() >= 8192 {
                if !writer.push_samples(&self.scratch) {
                    return false;
                }
                self.scratch.clear();
            }
        }

        if !self.scratch.is_empty() {
            if !writer.push_samples(&self.scratch) {
                return false;
            }
            self.scratch.clear();
        }
        true
    }
}

pub fn decode_url_to_writer(
    client: &reqwest::blocking::Client,
    url: &str,
    extension: &str,
    start_ms: u64,
    headers: &HeaderMap,
    writer: &mut AudioWriter,
) -> Result<DecodeOutcome, String> {
    if writer.should_abort() {
        return Ok(DecodeOutcome::Stopped);
    }

    let source = open_audio_source(client, url, headers)?;
    let source = ReadOnlySource::new(source);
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
    let mut skip_samples: Option<u64> = None;
    let mut resampler: Option<PcmResampler> = None;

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
            Err(SymphoniaError::DecodeError(_)) => {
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

        let channels = spec.channels.count();
        if spec.rate == 0 || channels == 0 {
            continue;
        }
        let skip =
            *skip_samples.get_or_insert_with(|| skip_sample_count(start_ms, spec.rate, channels));
        let samples = sample_buf.samples();
        let remaining = if skip > 0 {
            let count = (skip as usize).min(samples.len());
            skip_samples = Some(skip - count as u64);
            if count >= samples.len() {
                continue;
            }
            &samples[count..]
        } else {
            samples
        };
        if remaining.is_empty() {
            continue;
        }

        let need_resampler = match resampler.as_ref() {
            Some(existing) => !existing.matches(spec.rate, channels),
            None => true,
        };
        if need_resampler {
            resampler = Some(PcmResampler::new(spec.rate, channels));
        }
        let pushed = resampler
            .as_mut()
            .map(|r| r.push_interleaved(remaining, writer))
            .unwrap_or(true);
        if !pushed {
            return Ok(if writer.skip_flag() {
                DecodeOutcome::Skipped
            } else {
                DecodeOutcome::Stopped
            });
        }
    }

    Ok(DecodeOutcome::Finished)
}

// Streams are already loudness-normalized by their services. Keep the default
// path transparent; only peaks above the knee are gently soft-limited so the
// final signal never exceeds full scale. Remote gain is applied before this
// limiter.
const OUTPUT_GAIN: f32 = 1.0;
const OUTPUT_KNEE: f32 = 0.98;

// Remote-control state: pause and remote gain multiplier [0..2].
static PAUSED: AtomicBool = AtomicBool::new(false);
static REMOTE_GAIN_BITS: AtomicU32 = AtomicU32::new(0x3f80_0000);

pub fn set_playback_paused(paused: bool) {
    PAUSED.store(paused, Ordering::SeqCst);
}

pub fn set_remote_gain(gain: f32) {
    let value = if gain.is_finite() {
        gain.clamp(0.0, 2.0)
    } else {
        1.0
    };
    REMOTE_GAIN_BITS.store(value.to_bits(), Ordering::SeqCst);
}

pub(crate) fn is_playback_paused() -> bool {
    PAUSED.load(Ordering::SeqCst)
}

pub(crate) fn remote_gain() -> f32 {
    f32::from_bits(REMOTE_GAIN_BITS.load(Ordering::SeqCst))
}

fn apply_output_gain(sample: f32) -> f32 {
    let x = sample * OUTPUT_GAIN;
    let ax = x.abs();
    let y = if ax <= OUTPUT_KNEE {
        ax
    } else {
        let range = 1.0 - OUTPUT_KNEE;
        OUTPUT_KNEE + range * ((ax - OUTPUT_KNEE) / range).tanh()
    };
    if x.is_sign_negative() { -y } else { y }
}

fn write_fade_out(
    state: &mut AudioState,
    out_data: *mut f32,
    total_frames: usize,
    written_frames: &mut usize,
) {
    while *written_frames < total_frames && state.fade_out_left > 0 {
        state.fade_out_left -= 1;
        let factor = state.fade_out_left as f32 / OUTPUT_FADE_FRAMES as f32;
        let left = state.last_left * factor;
        let right = state.last_right * factor;
        unsafe {
            let base = *written_frames * 2;
            *out_data.add(base) = left;
            *out_data.add(base + 1) = right;
        }
        *written_frames += 1;
        if state.fade_out_left == 0 {
            state.last_left = 0.0;
            state.last_right = 0.0;
        }
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn read_audio_buffer(out_data: *mut f32, frames: i32) -> i32 {
    if out_data.is_null() || frames <= 0 {
        return 0;
    }

    let total_frames = frames as usize;
    let mut written_frames = 0usize;

    let mut state_guard = match AUDIO_STATE.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };

    if let Some(state) = state_guard.as_mut() {
        let skip = state.skip.load(Ordering::SeqCst);
        let active = state.playing.load(Ordering::SeqCst) && !PAUSED.load(Ordering::SeqCst);
        if skip {
            // Пропуск трека: выбрасываем остатки старого трека из кольца
            while state.consumer.try_pop().is_some() {}
            state.last_left = 0.0;
            state.last_right = 0.0;
            state.fade_in_left = OUTPUT_FADE_FRAMES;
            state.fade_out_left = 0;
        } else if active {
            let gain = remote_gain();
            while written_frames < total_frames {
                let left = match state.consumer.try_pop() {
                    Some(sample) => sample,
                    None => break,
                };
                let right = match state.consumer.try_pop() {
                    Some(sample) => sample,
                    None => break,
                };
                let mut left = apply_output_gain(left * gain);
                let mut right = apply_output_gain(right * gain);
                if state.fade_in_left > 0 {
                    let remaining = state.fade_in_left;
                    state.fade_in_left -= 1;
                    let factor =
                        (OUTPUT_FADE_FRAMES - remaining + 1) as f32 / OUTPUT_FADE_FRAMES as f32;
                    left *= factor;
                    right *= factor;
                }
                state.last_left = left;
                state.last_right = right;
                state.fade_out_left = OUTPUT_FADE_FRAMES;
                unsafe {
                    let base = written_frames * 2;
                    *out_data.add(base) = left;
                    *out_data.add(base + 1) = right;
                }
                written_frames += 1;
            }
            if written_frames < total_frames {
                // Start the next stream/track with a short fade-in and fade
                // the last real sample out instead of jumping to zero.
                state.fade_in_left = OUTPUT_FADE_FRAMES;
                write_fade_out(state, out_data, total_frames, &mut written_frames);
            }
        } else {
            state.fade_in_left = OUTPUT_FADE_FRAMES;
            write_fade_out(state, out_data, total_frames, &mut written_frames);
        }
    }

    while written_frames < total_frames {
        unsafe {
            let base = written_frames * 2;
            *out_data.add(base) = 0.0;
            *out_data.add(base + 1) = 0.0;
        }
        written_frames += 1;
    }

    if state_guard.is_some() { frames } else { 0 }
}

#[unsafe(no_mangle)]
pub extern "C" fn stop_playback() {
    let _ = catch_unwind(AssertUnwindSafe(stop_playback_internal));
}

pub fn stop_playback_internal() {
    {
        let mut state = match AUDIO_STATE.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        if let Some(s) = state.as_ref() {
            s.stop.store(true, Ordering::SeqCst);
            s.playing.store(false, Ordering::SeqCst);
        }
        *state = None;
    }
    PAUSED.store(false, Ordering::SeqCst);
    REMOTE_GAIN_BITS.store(0x3f80_0000, Ordering::SeqCst);
    clear_playback_info();
    crate::station::clear_backend_state();
}

/// Skips the current URL/PCM track (Spotify stations handle skip themselves).
#[unsafe(no_mangle)]
pub extern "C" fn skip_current_track() -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let mut state = match AUDIO_STATE.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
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
    use ringbuf::traits::{Consumer, Split};

    #[test]
    fn reads_pcm_at_unity_gain_and_fades_underrun() {
        let frames = OUTPUT_FADE_FRAMES as usize + 8;
        let rb = HeapRb::<f32>::new(frames * 2 + 16);
        let (producer, consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop.clone(), skip.clone());
        for _ in 0..frames {
            assert!(writer.push_sample(0.05));
            assert!(writer.push_sample(-0.1));
        }

        install_audio_state(
            consumer,
            Arc::new(AtomicBool::new(true)),
            stop,
            skip,
            StreamSource::UrlQueue,
        );

        let expected_left = 0.05 * OUTPUT_GAIN;
        let expected_right = -0.1 * OUTPUT_GAIN;
        let mut out = vec![9.0f32; frames * 2];
        let read = read_audio_buffer(out.as_mut_ptr(), frames as i32);
        assert_eq!(read, frames as i32);
        let first_factor = 1.0 / OUTPUT_FADE_FRAMES as f32;
        assert!((out[0] - expected_left * first_factor).abs() < 1e-6);
        assert!((out[1] - expected_right * first_factor).abs() < 1e-6);
        // Once the short fade-in finishes normal samples are untouched.
        assert!((out[out.len() - 2] - expected_left).abs() < 1e-6);
        assert!((out[out.len() - 1] - expected_right).abs() < 1e-6);

        let empty_frames = OUTPUT_FADE_FRAMES as usize + 2;
        let mut empty = vec![9.0f32; empty_frames * 2];
        let read = read_audio_buffer(empty.as_mut_ptr(), empty_frames as i32);
        assert_eq!(read, empty_frames as i32);
        assert!(
            (empty[0]
                - expected_left * (OUTPUT_FADE_FRAMES as f32 - 1.0) / OUTPUT_FADE_FRAMES as f32)
                .abs()
                < 1e-5
        );
        assert_eq!(empty[empty.len() - 2], 0.0);
        assert_eq!(empty[empty.len() - 1], 0.0);

        // Cleanup without touching playback status used by other tests.
        *AUDIO_STATE.lock().unwrap() = None;
    }

    #[test]
    fn output_limiter_keeps_unity_gain_for_normal_samples() {
        assert!((apply_output_gain(0.1) - 0.1).abs() < 1e-6);
        assert!((apply_output_gain(-0.5) + 0.5).abs() < 1e-6);
        assert!(apply_output_gain(2.0) <= 1.0 && apply_output_gain(2.0) > 0.98);
        assert!(apply_output_gain(-2.0) >= -1.0 && apply_output_gain(-2.0) < -0.98);
    }

    #[test]
    fn resamples_to_44100_stereo_and_expands_mono() {
        let rb = HeapRb::<f32>::new(4096);
        let (producer, mut consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop, skip);

        let mut resampler = PcmResampler::new(48000, 2);
        let mut input = Vec::new();
        for _ in 0..480 {
            input.push(0.4);
            input.push(-0.2);
        }
        assert!(resampler.push_interleaved(&input, &mut writer));
        let mut produced = 0usize;
        while let Some(left) = consumer.try_pop() {
            let right = consumer.try_pop().unwrap();
            assert!((left - 0.4).abs() < 1e-5);
            assert!((right + 0.2).abs() < 1e-5);
            produced += 1;
        }
        assert_eq!(produced, 441);

        let mut mono = PcmResampler::new(44100, 1);
        let mono_input = [0.3f32; 16];
        assert!(mono.push_interleaved(&mono_input, &mut writer));
        for _ in 0..16 {
            let left = consumer.try_pop().unwrap();
            let right = consumer.try_pop().unwrap();
            assert!((left - 0.3).abs() < 1e-6);
            assert!((right - 0.3).abs() < 1e-6);
        }
    }

    #[test]
    fn handles_invalid_arguments_safely() {
        let mut out = [1.0f32; 4];
        assert_eq!(read_audio_buffer(std::ptr::null_mut(), 2), 0);
        assert_eq!(read_audio_buffer(out.as_mut_ptr(), 0), 0);
        assert_eq!(read_audio_buffer(out.as_mut_ptr(), -1), 0);
    }

    #[test]
    fn computes_skip_sample_count_for_seek() {
        assert_eq!(skip_sample_count(0, 44100, 2), 0);
        assert_eq!(skip_sample_count(1000, 44100, 2), 88200);
        assert_eq!(skip_sample_count(500, 48000, 2), 48000);
    }

    #[test]
    fn prefixed_source_serves_prefix_in_chunks_and_eof() {
        let mut source = AudioReadSource::Prefixed {
            prefix: vec![1, 2, 3, 4, 5],
            offset: 0,
            suffix: None,
        };
        let mut out = [0u8; 2];
        assert_eq!(source.read(&mut out).unwrap(), 2);
        assert_eq!(out, [1, 2]);
        let mut out = [0u8; 8];
        assert_eq!(source.read(&mut out).unwrap(), 3);
        assert_eq!(&out[..3], &[3, 4, 5]);
        assert_eq!(source.read(&mut out).unwrap(), 0);
        assert_eq!(source.read(&mut []).unwrap(), 0);
    }
}
