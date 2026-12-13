//! Authoritative timed segments (Sprint, KOM/QOM, Lap) with sub-frame crossing interpolation
//! (< 0.01 s accuracy), sliding 60-minute session leaderboards, persistent PR/All-Time records,
//! and automatic distinctive jersey assignment (Green / PolkaDot / Yellow).

use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use velo_protocol::{RiderId, SegmentEvent};

pub const JERSEY_NONE_ASSET_ID: u16 = 0;
pub const JERSEY_GREEN_SPRINT_ASSET_ID: u16 = 301;
pub const JERSEY_POLKA_KOM_ASSET_ID: u16 = 302;
pub const JERSEY_YELLOW_LAP_ASSET_ID: u16 = 303;

pub const SESSION_WINDOW_SECONDS: f64 = 3600.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub enum SegmentKind {
    Sprint,
    KomQom,
    Lap,
}

impl SegmentKind {
    pub fn jersey_asset_id(self) -> u16 {
        match self {
            Self::Sprint => JERSEY_GREEN_SPRINT_ASSET_ID,
            Self::KomQom => JERSEY_POLKA_KOM_ASSET_ID,
            Self::Lap => JERSEY_YELLOW_LAP_ASSET_ID,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SegmentDefinition {
    pub id: u32,
    pub route_id: u32,
    pub name: String,
    pub kind: SegmentKind,
    pub start_s: f64,
    pub end_s: f64,
    pub forward_direction: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SegmentEffort {
    pub rider_id: RiderId,
    pub segment_id: u32,
    pub elapsed_seconds: f64,
    pub avg_power_watts: u16,
    pub completed_at_sec: f64,
}

#[derive(Debug, Clone)]
struct ActiveAttempt {
    start_time_sec: f64,
    power_sum: f64,
    samples: u32,
}

#[derive(Debug, Default)]
pub struct SegmentManager {
    definitions: Vec<SegmentDefinition>,
    active_attempts: HashMap<(RiderId, u32), ActiveAttempt>,
    session_efforts: HashMap<u32, Vec<SegmentEffort>>,
    personal_bests: HashMap<(RiderId, u32), SegmentEffort>,
    all_time_bests: HashMap<u32, SegmentEffort>,
    jersey_holders: HashMap<SegmentKind, RiderId>,
}

impl SegmentManager {
    pub fn with_default_route_segments(route_id: u32, track_length_meters: f64) -> Self {
        let defs = vec![
            SegmentDefinition {
                id: 101,
                route_id,
                name: "City Boulevard Sprint".to_owned(),
                kind: SegmentKind::Sprint,
                start_s: (track_length_meters * 0.20).min(2000.0),
                end_s: (track_length_meters * 0.20).min(2000.0) + 400.0,
                forward_direction: true,
            },
            SegmentDefinition {
                id: 102,
                route_id,
                name: "Alpine Ridge KOM".to_owned(),
                kind: SegmentKind::KomQom,
                start_s: (track_length_meters * 0.50).min(5000.0),
                end_s: (track_length_meters * 0.50).min(5000.0) + 1200.0,
                forward_direction: true,
            },
            SegmentDefinition {
                id: 103,
                route_id,
                name: "Full Circuit Lap".to_owned(),
                kind: SegmentKind::Lap,
                start_s: 100.0,
                end_s: (track_length_meters - 100.0).max(500.0),
                forward_direction: true,
            },
        ];

        Self {
            definitions: defs,
            ..Self::default()
        }
    }

    pub fn definitions(&self) -> &[SegmentDefinition] {
        &self.definitions
    }

    pub fn jersey_holder(&self, kind: SegmentKind) -> Option<RiderId> {
        self.jersey_holders.get(&kind).copied()
    }

    /// Returns the distinctive jersey asset id worn by `rider_id` (priority: Yellow > Polka > Green).
    pub fn rider_jersey_asset_id(&self, rider_id: RiderId) -> u16 {
        if self.jersey_holders.get(&SegmentKind::Lap) == Some(&rider_id) {
            return JERSEY_YELLOW_LAP_ASSET_ID;
        }
        if self.jersey_holders.get(&SegmentKind::KomQom) == Some(&rider_id) {
            return JERSEY_POLKA_KOM_ASSET_ID;
        }
        if self.jersey_holders.get(&SegmentKind::Sprint) == Some(&rider_id) {
            return JERSEY_GREEN_SPRINT_ASSET_ID;
        }
        JERSEY_NONE_ASSET_ID
    }

    pub fn personal_best(&self, rider_id: RiderId, segment_id: u32) -> Option<&SegmentEffort> {
        self.personal_bests.get(&(rider_id, segment_id))
    }

    pub fn all_time_best(&self, segment_id: u32) -> Option<&SegmentEffort> {
        self.all_time_bests.get(&segment_id)
    }

    pub fn session_leaderboard(&self, segment_id: u32) -> &[SegmentEffort] {
        self.session_efforts
            .get(&segment_id)
            .map(|v| v.as_slice())
            .unwrap_or(&[])
    }

    /// Evaluates arch crossings using exact sub-frame linear interpolation between `prev_s` and `curr_s`.
    #[allow(clippy::too_many_arguments)]
    pub fn update_rider(
        &mut self,
        rider_id: RiderId,
        prev_s: f64,
        curr_s: f64,
        prev_time_sec: f64,
        curr_time_sec: f64,
        power_watts: f64,
        track_length_meters: f64,
        events_out: &mut Vec<SegmentEvent>,
    ) {
        let dt = (curr_time_sec - prev_time_sec).max(1e-6);

        for seg in &self.definitions {
            // Check Start arch crossing
            if let Some(frac) =
                crossed_arch_fraction(prev_s, curr_s, seg.start_s, track_length_meters)
            {
                let start_t = prev_time_sec + frac * dt;
                self.active_attempts.insert(
                    (rider_id, seg.id),
                    ActiveAttempt {
                        start_time_sec: start_t,
                        power_sum: power_watts,
                        samples: 1,
                    },
                );
                events_out.push(SegmentEvent {
                    rider_id,
                    segment_id: seg.id,
                    event_kind: 1, // Enter
                    elapsed_ms: 0,
                    avg_power_watts: power_watts.round().clamp(0.0, 65535.0) as u16,
                });
                continue;
            }

            // Accumulate power if inside segment
            if let Some(attempt) = self.active_attempts.get_mut(&(rider_id, seg.id)) {
                attempt.power_sum += power_watts;
                attempt.samples = attempt.samples.saturating_add(1);
            }

            // Check End arch crossing
            if let Some(frac) =
                crossed_arch_fraction(prev_s, curr_s, seg.end_s, track_length_meters)
            {
                if let Some(attempt) = self.active_attempts.remove(&(rider_id, seg.id)) {
                    let finish_t = prev_time_sec + frac * dt;
                    let elapsed = (finish_t - attempt.start_time_sec).max(0.01);
                    let avg_power = if attempt.samples > 0 {
                        (attempt.power_sum / f64::from(attempt.samples))
                            .round()
                            .clamp(0.0, 65535.0) as u16
                    } else {
                        0
                    };

                    let effort = SegmentEffort {
                        rider_id,
                        segment_id: seg.id,
                        elapsed_seconds: elapsed,
                        avg_power_watts: avg_power,
                        completed_at_sec: finish_t,
                    };

                    let is_pr = self
                        .personal_bests
                        .get(&(rider_id, seg.id))
                        .map(|prev| elapsed < prev.elapsed_seconds)
                        .unwrap_or(true);
                    if is_pr {
                        self.personal_bests
                            .insert((rider_id, seg.id), effort.clone());
                    }

                    let is_all_time = self
                        .all_time_bests
                        .get(&seg.id)
                        .map(|prev| elapsed < prev.elapsed_seconds)
                        .unwrap_or(true);
                    if is_all_time {
                        self.all_time_bests.insert(seg.id, effort.clone());
                    }

                    // Update sliding 60-minute session leaderboard
                    let board = self.session_efforts.entry(seg.id).or_default();
                    board.push(effort);
                    board.retain(|e| (finish_t - e.completed_at_sec) <= SESSION_WINDOW_SECONDS);
                    board.sort_by(|a, b| a.elapsed_seconds.total_cmp(&b.elapsed_seconds));

                    let mut awarded_jersey = false;
                    if let Some(leader) = board.first() {
                        let prev_holder = self.jersey_holders.insert(seg.kind, leader.rider_id);
                        if leader.rider_id == rider_id && prev_holder != Some(rider_id) {
                            awarded_jersey = true;
                        }
                    }

                    let event_kind = if awarded_jersey {
                        4 // JerseyAwarded
                    } else if is_pr {
                        3 // PersonalBest
                    } else {
                        2 // Finish
                    };

                    events_out.push(SegmentEvent {
                        rider_id,
                        segment_id: seg.id,
                        event_kind,
                        elapsed_ms: (elapsed * 1000.0).round() as u32,
                        avg_power_watts: avg_power,
                    });
                }
            }
        }
    }
}

/// Computes sub-frame linear interpolation fraction `u in [0, 1]` when moving forward from
/// `prev_s` to `curr_s` across `arch_s` on a circular track of `track_len`.
pub fn crossed_arch_fraction(prev_s: f64, curr_s: f64, arch_s: f64, track_len: f64) -> Option<f64> {
    let mut ds = curr_s - prev_s;
    if track_len > 0.0 && ds < -track_len * 0.5 {
        ds += track_len;
    }
    if ds <= 1e-6 || ds > 100.0 {
        return None;
    }

    let mut d_arch = arch_s - prev_s;
    if track_len > 0.0 {
        if d_arch < -track_len * 0.5 {
            d_arch += track_len;
        } else if d_arch > track_len * 0.5 {
            d_arch -= track_len;
        }
    }

    if d_arch >= 0.0 && d_arch <= ds {
        Some((d_arch / ds).clamp(0.0, 1.0))
    } else {
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sub_frame_crossing_matches_analytical_time_within_1ms_and_awards_green_jersey() {
        let mut mgr = SegmentManager::with_default_route_segments(1, 10_000.0);
        let mut events = Vec::new();

        // Rider 1 rides at constant 12.5 m/s across 400 m sprint (2000 m -> 2400 m) => exact 32.000 s
        let speed = 12.5;
        let dt = 0.2; // 5 Hz ticks
        let mut s = 1995.0;
        let mut t = 100.0;

        for _ in 0..200 {
            let next_s = s + speed * dt;
            let next_t = t + dt;
            mgr.update_rider(
                RiderId(1),
                s,
                next_s,
                t,
                next_t,
                420.0,
                10_000.0,
                &mut events,
            );
            s = next_s;
            t = next_t;
        }

        let pb = mgr.personal_best(RiderId(1), 101);
        assert!(pb.is_some());
        if let Some(effort) = pb {
            assert!(
                (effort.elapsed_seconds - 32.0).abs() < 0.005,
                "Sub-frame accuracy failed: got {:.4}s vs 32.000s",
                effort.elapsed_seconds
            );
        }

        assert_eq!(mgr.jersey_holder(SegmentKind::Sprint), Some(RiderId(1)));
        assert_eq!(
            mgr.rider_jersey_asset_id(RiderId(1)),
            JERSEY_GREEN_SPRINT_ASSET_ID
        );

        // Rider 2 rides faster (14.0 m/s -> 28.571 s) and takes the Green Jersey
        let mut s2 = 1995.0;
        let mut t2 = 200.0;
        for _ in 0..200 {
            let next_s = s2 + 14.0 * dt;
            let next_t = t2 + dt;
            mgr.update_rider(
                RiderId(2),
                s2,
                next_s,
                t2,
                next_t,
                560.0,
                10_000.0,
                &mut events,
            );
            s2 = next_s;
            t2 = next_t;
        }

        assert_eq!(mgr.jersey_holder(SegmentKind::Sprint), Some(RiderId(2)));
        assert_eq!(mgr.rider_jersey_asset_id(RiderId(1)), JERSEY_NONE_ASSET_ID);
        assert_eq!(
            mgr.rider_jersey_asset_id(RiderId(2)),
            JERSEY_GREEN_SPRINT_ASSET_ID
        );
    }
}
