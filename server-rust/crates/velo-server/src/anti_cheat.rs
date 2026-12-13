//! Authoritative input sanitization, BLE spike filtering, rate-limiting,
//! teleport rejection, and statistical CP/W' anomaly soft-flagging.

pub const MAX_ABSOLUTE_WATTS: f64 = 2200.0;
pub const MAX_WATTS_PER_KG: f64 = 25.0;
pub const MAX_SINGLE_TICK_SPIKE_JUMP_WATTS: f64 = 950.0;
pub const MAX_PACKETS_PER_SECOND: u32 = 20;
pub const TELEPORT_DETECTION_METERS: f64 = 25.0;

// Physiological sustained W/kg envelopes for statistical CP/W' soft-flagging (V1)
const MAX_SUSTAINED_15S_WPKG: f64 = 22.0;
const MAX_SUSTAINED_60S_WPKG: f64 = 13.0;
const MAX_SUSTAINED_300S_WPKG: f64 = 8.5;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum InputDecision {
    Accepted,
    ClampedSpike,
    RejectedRateLimit,
    RejectedDuplicateSeq,
}

#[derive(Debug, Clone)]
pub struct AntiCheatState {
    last_seq: u32,
    has_seq: bool,
    window_start_ms: u64,
    packets_in_window: u32,
    ema_power_watts: f64,
    // Sliding EWMA proxies for 15s, 60s, and 300s sustained power windows
    ewma_15s_watts: f64,
    ewma_60s_watts: f64,
    ewma_300s_watts: f64,
    sustained_samples: u32,
    pub spike_count: u32,
    pub teleport_warnings: u32,
    pub rate_limit_rejects: u32,
    pub soft_flagged: bool,
}

impl Default for AntiCheatState {
    fn default() -> Self {
        Self {
            last_seq: 0,
            has_seq: false,
            window_start_ms: 0,
            packets_in_window: 0,
            ema_power_watts: 150.0,
            ewma_15s_watts: 0.0,
            ewma_60s_watts: 0.0,
            ewma_300s_watts: 0.0,
            sustained_samples: 0,
            spike_count: 0,
            teleport_warnings: 0,
            rate_limit_rejects: 0,
            soft_flagged: false,
        }
    }
}

impl AntiCheatState {
    /// Validates packet sequence, rate limit, power spikes, predicted teleportation,
    /// and updates the sustained CP/W' statistical envelope.
    ///
    /// Returns `(decision, sanitized_power_watts, sanitized_cadence_rpm)`.
    #[allow(clippy::too_many_arguments)]
    pub fn sanitize_input(
        &mut self,
        seq: u32,
        now_ms: u64,
        raw_power_watts: u16,
        raw_cadence_rpm: u8,
        rider_mass_kg: f64,
        predicted_s_meters: f64,
        authoritative_s_meters: f64,
        track_length_meters: f64,
    ) -> (InputDecision, f64, f64) {
        if self.has_seq && seq <= self.last_seq {
            return (
                InputDecision::RejectedDuplicateSeq,
                self.ema_power_watts,
                raw_cadence_rpm as f64,
            );
        }

        // Sliding 1-second rate limiter to block packet flooding / speed-hacks
        if self.window_start_ms == 0 || now_ms.saturating_sub(self.window_start_ms) >= 1000 {
            self.window_start_ms = now_ms;
            self.packets_in_window = 1;
        } else {
            self.packets_in_window = self.packets_in_window.saturating_add(1);
            if self.packets_in_window > MAX_PACKETS_PER_SECOND {
                self.rate_limit_rejects = self.rate_limit_rejects.saturating_add(1);
                return (
                    InputDecision::RejectedRateLimit,
                    self.ema_power_watts,
                    raw_cadence_rpm as f64,
                );
            }
        }

        self.has_seq = true;
        self.last_seq = seq;

        // Teleport check (server authoritative S always wins; we flag suspicious clients)
        let mut delta_s = (predicted_s_meters - authoritative_s_meters).abs();
        if track_length_meters > 0.0 && delta_s > track_length_meters * 0.5 {
            delta_s = track_length_meters - delta_s;
        }
        if delta_s > TELEPORT_DETECTION_METERS {
            self.teleport_warnings = self.teleport_warnings.saturating_add(1);
            if self.teleport_warnings >= 5 {
                self.soft_flagged = true;
            }
        }

        // Sanitize power against BLE spikes & hard physiological ceiling
        let mass = rider_mass_kg.max(35.0);
        let hard_cap = (mass * MAX_WATTS_PER_KG).min(MAX_ABSOLUTE_WATTS);
        let mut power = f64::from(raw_power_watts);
        let mut decision = InputDecision::Accepted;

        if power > hard_cap {
            power = self.ema_power_watts.min(hard_cap);
            self.spike_count = self.spike_count.saturating_add(1);
            decision = InputDecision::ClampedSpike;
        } else if power - self.ema_power_watts > MAX_SINGLE_TICK_SPIKE_JUMP_WATTS && power > 1400.0
        {
            // Isolated single-tick BLE spike -> smooth instead of injecting absurd energy
            power = self.ema_power_watts + 350.0;
            self.spike_count = self.spike_count.saturating_add(1);
            decision = InputDecision::ClampedSpike;
        }

        // Update exponential moving averages (assuming ~5 Hz = 0.2 s cadence)
        self.ema_power_watts = self.ema_power_watts * 0.75 + power * 0.25;
        self.ewma_15s_watts += (power - self.ewma_15s_watts) * (0.2 / 15.0);
        self.ewma_60s_watts += (power - self.ewma_60s_watts) * (0.2 / 60.0);
        self.ewma_300s_watts += (power - self.ewma_300s_watts) * (0.2 / 300.0);
        self.sustained_samples = self.sustained_samples.saturating_add(1);

        // Statistical CP/W' sustained power anomaly check (after warmup)
        if (self.sustained_samples >= 75 && (self.ewma_15s_watts / mass) > MAX_SUSTAINED_15S_WPKG)
            || (self.sustained_samples >= 300
                && (self.ewma_60s_watts / mass) > MAX_SUSTAINED_60S_WPKG)
            || (self.sustained_samples >= 1500
                && (self.ewma_300s_watts / mass) > MAX_SUSTAINED_300S_WPKG)
        {
            self.soft_flagged = true;
        }

        let cadence = f64::from(raw_cadence_rpm.min(200));
        (decision, power, cadence)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clamps_isolated_5000w_ble_spike_without_crashing() {
        let mut ac = AntiCheatState::default();
        let (d1, p1, _) = ac.sanitize_input(1, 200, 260, 90, 75.0, 10.0, 10.0, 10_000.0);
        assert_eq!(d1, InputDecision::Accepted);
        assert!((p1 - 260.0).abs() < 1e-6);

        let (d2, p2, _) = ac.sanitize_input(2, 400, 5000, 90, 75.0, 12.0, 12.0, 10_000.0);
        assert_eq!(d2, InputDecision::ClampedSpike);
        assert!(p2 <= 75.0 * MAX_WATTS_PER_KG);
        assert_eq!(ac.spike_count, 1);
    }

    #[test]
    fn flags_repeated_teleport_attempts_and_rate_limits_floods() {
        let mut ac = AntiCheatState::default();
        for i in 1..=6u32 {
            let _ = ac.sanitize_input(
                i,
                u64::from(i) * 200,
                250,
                90,
                75.0,
                5000.0, // teleported 5 km ahead
                100.0,
                10_000.0,
            );
        }
        assert!(ac.teleport_warnings >= 5);
        assert!(ac.soft_flagged);

        // Flood 30 packets inside the same 1000ms window
        let mut rejected = 0;
        for i in 10..40u32 {
            let (dec, _, _) = ac.sanitize_input(i, 5000, 250, 90, 75.0, 100.0, 100.0, 10_000.0);
            if dec == InputDecision::RejectedRateLimit {
                rejected += 1;
            }
        }
        assert!(rejected > 0);
    }
}
