//! Ring-buffer writer with a 2-second equal-power crossfade between tracks.
//!
//! The writer keeps the last 2 seconds of the current track and mixes them with
//! the first 2 seconds of the next track. `new_direct` bypasses the crossfade for
//! continuous captures (Spotify WebView2 loopback).

use std::collections::VecDeque;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;

use ringbuf::HeapProd;
use ringbuf::traits::Producer;

/// 2 секунды кроссфейда: 44100 Гц * 2 канала * 2 сек = 176400 сэмплов.
pub const CROSSFADE_SECONDS: usize = 2;
const SAMPLE_RATE: usize = 44100;
const CHANNELS: usize = 2;
const XFADE_SAMPLES: usize = SAMPLE_RATE * CHANNELS * CROSSFADE_SECONDS;

/// Писатель PCM в кольцевой буфер с плавным кроссфейдом между треками.
///
/// Держит у себя «хвост» последних 2 секунд текущего трека. Когда начинается
/// следующий трек, первые 2 секунды нового трека микшируются с этим хвостом
/// (equal-power кроссфейд), и только потом в буфер идут обычные сэмплы.
pub struct AudioWriter {
    producer: HeapProd<f32>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
    tail: VecDeque<f32>,
    mixing: bool,
    mix_pos: usize,
    direct: bool,
    scratch: Vec<f32>,
}

impl AudioWriter {
    pub fn new(producer: HeapProd<f32>, stop: Arc<AtomicBool>, skip: Arc<AtomicBool>) -> Self {
        Self {
            producer,
            stop,
            skip,
            tail: VecDeque::with_capacity(XFADE_SAMPLES),
            mixing: false,
            mix_pos: 0,
            direct: false,
            scratch: Vec::with_capacity(8192),
        }
    }

    /// Прямой писатель без кроссфейда и удержания хвоста — для непрерывного
    /// захвата звука (WASAPI loopback).
    pub fn new_direct(
        producer: HeapProd<f32>,
        stop: Arc<AtomicBool>,
        skip: Arc<AtomicBool>,
    ) -> Self {
        Self {
            producer,
            stop,
            skip,
            tail: VecDeque::new(),
            mixing: false,
            mix_pos: 0,
            direct: true,
            scratch: Vec::with_capacity(8192),
        }
    }

    pub fn should_abort(&self) -> bool {
        self.stop.load(Ordering::SeqCst) || self.skip.load(Ordering::SeqCst)
    }

    pub fn skip_flag(&self) -> bool {
        self.skip.load(Ordering::SeqCst)
    }

    fn push_slice_to_ring(&mut self, samples: &[f32]) -> bool {
        let mut offset = 0usize;
        while offset < samples.len() {
            if self.should_abort() {
                return false;
            }
            let pushed = self.producer.push_slice(&samples[offset..]);
            if pushed > 0 {
                offset += pushed;
                continue;
            }
            // The consumer pulls large PCM chunks in its audio callback, so
            // one millisecond is enough to avoid busy-spinning while full.
            std::thread::sleep(Duration::from_millis(1));
        }
        true
    }

    /// Вызывается перед началом каждого нового трека.
    /// Если остался хвост предыдущего трека — включаем кроссфейд.
    pub fn begin_track(&mut self) {
        self.mix_pos = 0;
        self.mixing = !self.tail.is_empty();
    }

    /// Добавляет пачку сэмплов текущего трека.
    /// Возвращает false, если воспроизведение остановлено/пропущено.
    pub fn push_samples(&mut self, samples: &[f32]) -> bool {
        if samples.is_empty() {
            return true;
        }
        if self.direct {
            return self.push_slice_to_ring(samples);
        }

        let mut out = std::mem::take(&mut self.scratch);
        out.clear();
        let mut ok = true;

        for &sample in samples {
            if self.mixing {
                let total = self.tail.len();
                if self.mix_pos < total {
                    let old = self.tail[self.mix_pos];
                    let t = if total > 1 {
                        self.mix_pos as f32 / (total - 1) as f32
                    } else {
                        1.0
                    };
                    let angle = t * std::f32::consts::FRAC_PI_2;
                    out.push(old * angle.cos() + sample * angle.sin());
                    self.mix_pos += 1;
                    if self.mix_pos >= total {
                        self.tail.clear();
                        self.mixing = false;
                        self.mix_pos = 0;
                    }
                } else {
                    self.mixing = false;
                    self.mix_pos = 0;
                    self.tail.push_back(sample);
                    if self.tail.len() > XFADE_SAMPLES
                        && let Some(old) = self.tail.pop_front()
                    {
                        out.push(old);
                    }
                }
            } else {
                self.tail.push_back(sample);
                if self.tail.len() > XFADE_SAMPLES
                    && let Some(old) = self.tail.pop_front()
                {
                    out.push(old);
                }
            }

            if out.len() >= 8192 {
                if !self.push_slice_to_ring(&out) {
                    ok = false;
                    break;
                }
                out.clear();
            }
        }

        if ok && !out.is_empty() && !self.push_slice_to_ring(&out) {
            ok = false;
        }
        self.scratch = out;
        ok
    }

    /// Добавляет один сэмпл текущего трека.
    /// Возвращает false, если воспроизведение остановлено/пропущено.
    pub fn push_sample(&mut self, sample: f32) -> bool {
        self.push_samples(std::slice::from_ref(&sample))
    }

    /// После ручного пропуска/остановки хвост не нужен.
    pub fn reset_after_skip(&mut self) {
        self.tail.clear();
        self.mixing = false;
        self.mix_pos = 0;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use ringbuf::HeapRb;
    use ringbuf::traits::{Consumer, Split};

    #[test]
    fn crossfade_overlaps_tail_and_next_head() {
        let rb = HeapRb::<f32>::new(XFADE_SAMPLES * 2 + 64);
        let (producer, mut consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new(producer, stop, skip);

        writer.begin_track();
        for _ in 0..(XFADE_SAMPLES + 10) {
            assert!(writer.push_sample(1.0));
        }
        // First 10 samples are already in the ring, the tail is still held.
        for _ in 0..10 {
            assert_eq!(consumer.try_pop(), Some(1.0));
        }
        assert_eq!(consumer.try_pop(), None);

        writer.begin_track();
        for _ in 0..XFADE_SAMPLES {
            assert!(writer.push_sample(0.0));
        }
        let mut count = 0;
        while consumer.try_pop().is_some() {
            count += 1;
        }
        assert_eq!(count, XFADE_SAMPLES);
    }

    #[test]
    fn direct_writer_passes_samples_without_delay() {
        let rb = HeapRb::<f32>::new(16);
        let (producer, mut consumer) = rb.split();
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));
        let mut writer = AudioWriter::new_direct(producer, stop, skip);

        assert!(writer.push_sample(0.25));
        assert!(writer.push_sample(0.5));
        assert_eq!(consumer.try_pop(), Some(0.25));
        assert_eq!(consumer.try_pop(), Some(0.5));
        assert_eq!(consumer.try_pop(), None);
    }
}
