//! Prometheus-compatible server observability metrics.

use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Mutex;

const TICK_HISTORY_LEN: usize = 128;

#[derive(Debug)]
pub struct ServerMetrics {
    pub connected_riders: AtomicU64,
    pub total_ticks: AtomicU64,
    pub packets_received: AtomicU64,
    pub packets_rejected: AtomicU64,
    pub snapshots_sent: AtomicU64,
    pub bandwidth_down_bytes: AtomicU64,
    pub bandwidth_up_bytes: AtomicU64,
    tick_durations_us: Mutex<TickDurationRing>,
}

#[derive(Debug)]
struct TickDurationRing {
    samples_us: [u64; TICK_HISTORY_LEN],
    cursor: usize,
    filled: usize,
}

impl Default for TickDurationRing {
    fn default() -> Self {
        Self {
            samples_us: [0; TICK_HISTORY_LEN],
            cursor: 0,
            filled: 0,
        }
    }
}

impl Default for ServerMetrics {
    fn default() -> Self {
        Self {
            connected_riders: AtomicU64::new(0),
            total_ticks: AtomicU64::new(0),
            packets_received: AtomicU64::new(0),
            packets_rejected: AtomicU64::new(0),
            snapshots_sent: AtomicU64::new(0),
            bandwidth_down_bytes: AtomicU64::new(0),
            bandwidth_up_bytes: AtomicU64::new(0),
            tick_durations_us: Mutex::new(TickDurationRing::default()),
        }
    }
}

impl ServerMetrics {
    pub fn record_tick_duration_us(&self, duration_us: u64) {
        self.total_ticks.fetch_add(1, Ordering::Relaxed);
        if let Ok(mut ring) = self.tick_durations_us.lock() {
            let idx = ring.cursor;
            ring.samples_us[idx] = duration_us;
            ring.cursor = (idx + 1) % TICK_HISTORY_LEN;
            if ring.filled < TICK_HISTORY_LEN {
                ring.filled += 1;
            }
        }
    }

    pub fn tick_percentiles_ms(&self) -> (f64, f64) {
        let Ok(ring) = self.tick_durations_us.lock() else {
            return (0.0, 0.0);
        };
        if ring.filled == 0 {
            return (0.0, 0.0);
        }

        let mut sorted = [0u64; TICK_HISTORY_LEN];
        sorted[..ring.filled].copy_from_slice(&ring.samples_us[..ring.filled]);
        sorted[..ring.filled].sort_unstable();

        let p50_idx = (ring.filled - 1) / 2;
        let p99_idx = ((ring.filled - 1) * 99) / 100;
        (
            (sorted[p50_idx] as f64) / 1000.0,
            (sorted[p99_idx] as f64) / 1000.0,
        )
    }

    pub fn render_prometheus(&self) -> String {
        let (p50_ms, p99_ms) = self.tick_percentiles_ms();
        format!(
            "# HELP velo_connected_riders Active cyclists connected to the authoritative server\n\
             # TYPE velo_connected_riders gauge\n\
             velo_connected_riders {}\n\
             # HELP velo_total_ticks Total authoritative server ticks executed\n\
             # TYPE velo_total_ticks counter\n\
             velo_total_ticks {}\n\
             # HELP velo_tick_duration_p50_ms Median authoritative tick duration in milliseconds\n\
             # TYPE velo_tick_duration_p50_ms gauge\n\
             velo_tick_duration_p50_ms {:.3}\n\
             # HELP velo_tick_duration_p99_ms 99th percentile authoritative tick duration in milliseconds\n\
             # TYPE velo_tick_duration_p99_ms gauge\n\
             velo_tick_duration_p99_ms {:.3}\n\
             # HELP velo_packets_received_total Total input packets received\n\
             # TYPE velo_packets_received_total counter\n\
             velo_packets_received_total {}\n\
             # HELP velo_packets_rejected_total Total packets rejected by protocol or anti-cheat\n\
             # TYPE velo_packets_rejected_total counter\n\
             velo_packets_rejected_total {}\n\
             # HELP velo_snapshots_sent_total Total WorldSnapshot datagrams serialized/sent\n\
             # TYPE velo_snapshots_sent_total counter\n\
             velo_snapshots_sent_total {}\n\
             # HELP velo_bandwidth_down_bytes_total Total bytes emitted server -> clients\n\
             # TYPE velo_bandwidth_down_bytes_total counter\n\
             velo_bandwidth_down_bytes_total {}\n\
             # HELP velo_bandwidth_up_bytes_total Total bytes received clients -> server\n\
             # TYPE velo_bandwidth_up_bytes_total counter\n\
             velo_bandwidth_up_bytes_total {}\n",
            self.connected_riders.load(Ordering::Relaxed),
            self.total_ticks.load(Ordering::Relaxed),
            p50_ms,
            p99_ms,
            self.packets_received.load(Ordering::Relaxed),
            self.packets_rejected.load(Ordering::Relaxed),
            self.snapshots_sent.load(Ordering::Relaxed),
            self.bandwidth_down_bytes.load(Ordering::Relaxed),
            self.bandwidth_up_bytes.load(Ordering::Relaxed),
        )
    }
}
