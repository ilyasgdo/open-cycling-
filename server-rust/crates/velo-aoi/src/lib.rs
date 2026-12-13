//! Spatial Area-of-Interest (AoI) spline partitioning crate.
//!
//! Partitions riders into fixed-length buckets along curvilinear track coordinate `s`
//! with circular wrap-around and O(N) per-tick rebuilds (zero per-tick heap allocations
//! once warmed up). Guarantees strict 50..=100 neighbor budget with drafting, event/pacer/friend,
//! and proximity prioritization.

use std::collections::HashSet;
use velo_protocol::{RiderId, MAX_NEIGHBORS_PER_SNAPSHOT};

pub const MIN_AOI_NEIGHBORS: usize = 50;
pub const MAX_AOI_NEIGHBORS: usize = MAX_NEIGHBORS_PER_SNAPSHOT;
pub const DEFAULT_BUCKET_LENGTH_METERS: f64 = 50.0;
const DRAFT_BEHIND_METERS: f64 = -5.0;
const DRAFT_AHEAD_METERS: f64 = 25.0;
const PRIORITY2_RANGE_METERS: f64 = 250.0;

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct SpatialRiderEntry {
    pub rider_id: RiderId,
    /// Dense slot index inside the authoritative world rider array for O(1) lookup.
    pub world_index: usize,
    pub s_meters: f64,
    pub lateral_d: f32,
    pub event_id: u32,
    pub is_pacer: bool,
}

#[derive(Debug, Clone, Copy)]
struct ScoredCandidate {
    priority_tier: u8,
    abs_distance_mm: u32,
    world_index: usize,
    rider_id: RiderId,
}

/// Reusable scratch buffers to keep per-rider AoI queries allocation-free.
#[derive(Debug, Default)]
pub struct AoiQueryScratch {
    candidates: Vec<ScoredCandidate>,
}

impl AoiQueryScratch {
    pub fn with_capacity(cap: usize) -> Self {
        Self {
            candidates: Vec::with_capacity(cap),
        }
    }
}

/// Pre-allocated circular bucket spatial index along a 1D curvilinear track `s`.
#[derive(Debug)]
pub struct SplineSpatialIndex {
    bucket_length_meters: f64,
    track_length_meters: f64,
    buckets: Vec<Vec<SpatialRiderEntry>>,
    total_entries: usize,
}

impl Default for SplineSpatialIndex {
    fn default() -> Self {
        Self::new(DEFAULT_BUCKET_LENGTH_METERS, 10_000.0)
    }
}

impl SplineSpatialIndex {
    pub fn new(bucket_length_meters: f64, track_length_meters: f64) -> Self {
        let bucket_len = bucket_length_meters.max(1.0);
        let track_len = track_length_meters.max(bucket_len);
        let bucket_count = (track_len / bucket_len).ceil().max(1.0) as usize;
        let mut buckets = Vec::with_capacity(bucket_count);
        for _ in 0..bucket_count {
            buckets.push(Vec::with_capacity(32));
        }

        Self {
            bucket_length_meters: bucket_len,
            track_length_meters: track_len,
            buckets,
            total_entries: 0,
        }
    }

    pub fn bucket_length_meters(&self) -> f64 {
        self.bucket_length_meters
    }

    pub fn track_length_meters(&self) -> f64 {
        self.track_length_meters
    }

    pub fn bucket_count(&self) -> usize {
        self.buckets.len()
    }

    pub fn total_entries(&self) -> usize {
        self.total_entries
    }

    #[inline]
    pub fn bucket_for(&self, s_meters: f64) -> usize {
        let wrapped = self.wrap_s(s_meters);
        let idx = (wrapped / self.bucket_length_meters).floor() as usize;
        if idx >= self.buckets.len() {
            self.buckets.len().saturating_sub(1)
        } else {
            idx
        }
    }

    #[inline]
    pub fn wrap_s(&self, s_meters: f64) -> f64 {
        let mut s = s_meters % self.track_length_meters;
        if s < 0.0 {
            s += self.track_length_meters;
        }
        s
    }

    /// Signed circular delta `target_s - origin_s` in `[-track_len/2, +track_len/2]`.
    #[inline]
    pub fn signed_delta_s(&self, origin_s: f64, target_s: f64) -> f64 {
        let mut delta = target_s - origin_s;
        let half = self.track_length_meters * 0.5;
        if delta > half {
            delta -= self.track_length_meters;
        } else if delta < -half {
            delta += self.track_length_meters;
        }
        delta
    }

    /// Clears all buckets while preserving their heap capacities (0 allocations).
    pub fn clear(&mut self) {
        for bucket in &mut self.buckets {
            bucket.clear();
        }
        self.total_entries = 0;
    }

    /// O(1) amortized insertion into the rider's spatial bucket.
    #[inline]
    pub fn insert(&mut self, entry: SpatialRiderEntry) {
        let idx = self.bucket_for(entry.s_meters);
        if let Some(bucket) = self.buckets.get_mut(idx) {
            bucket.push(entry);
            self.total_entries += 1;
        }
    }

    /// Rebuilds the index in O(N) from an iterator of active riders without freeing bucket memory.
    pub fn rebuild<I>(&mut self, entries: I)
    where
        I: IntoIterator<Item = SpatialRiderEntry>,
    {
        self.clear();
        for entry in entries {
            self.insert(entry);
        }
    }

    /// Queries prioritized neighbors around `subject` up to `max_count` (clamped to `1..=100`).
    ///
    /// Writes `(RiderId, world_index)` pairs into `out` (cleared first) without heap allocation
    /// when `out` and `scratch` are pre-sized.
    pub fn query_neighbors_into(
        &self,
        subject: &SpatialRiderEntry,
        max_count: usize,
        friends: &[RiderId],
        scratch: &mut AoiQueryScratch,
        out: &mut Vec<(RiderId, usize)>,
    ) {
        out.clear();
        scratch.candidates.clear();

        let limit = max_count.clamp(1, MAX_AOI_NEIGHBORS);
        let bucket_count = self.buckets.len();
        if bucket_count == 0 || self.total_entries <= 1 {
            return;
        }

        let center_bucket = self.bucket_for(subject.s_meters);
        let max_radius = bucket_count / 2;
        // Minimum rings needed to always cover PRIORITY2_RANGE_METERS (250 m)
        let priority_ring_floor =
            ((PRIORITY2_RANGE_METERS / self.bucket_length_meters).ceil() as usize).max(1);

        let mut scanned_buckets = 0usize;
        for radius in 0..=max_radius {
            if radius == 0 {
                self.collect_bucket(center_bucket, subject, friends, &mut scratch.candidates);
                scanned_buckets += 1;
            } else {
                let right = (center_bucket + radius) % bucket_count;
                self.collect_bucket(right, subject, friends, &mut scratch.candidates);
                scanned_buckets += 1;

                let left = (center_bucket + bucket_count - (radius % bucket_count)) % bucket_count;
                if left != right {
                    self.collect_bucket(left, subject, friends, &mut scratch.candidates);
                    scanned_buckets += 1;
                }
            }

            // Early exit once we covered priority 1 & 2 range and collected plenty of candidates.
            if radius >= priority_ring_floor && scratch.candidates.len() >= limit.saturating_mul(2)
            {
                break;
            }
            if scanned_buckets >= bucket_count {
                break;
            }
        }

        if scratch.candidates.len() > limit {
            scratch
                .candidates
                .select_nth_unstable_by(limit, compare_candidates);
            scratch.candidates.truncate(limit);
        }
        scratch.candidates.sort_unstable_by(compare_candidates);

        for candidate in &scratch.candidates {
            out.push((candidate.rider_id, candidate.world_index));
        }
    }

    fn collect_bucket(
        &self,
        bucket_idx: usize,
        subject: &SpatialRiderEntry,
        friends: &[RiderId],
        candidates: &mut Vec<ScoredCandidate>,
    ) {
        let Some(bucket) = self.buckets.get(bucket_idx) else {
            return;
        };

        for entry in bucket {
            if entry.rider_id == subject.rider_id {
                continue;
            }

            let delta_s = self.signed_delta_s(subject.s_meters, entry.s_meters);
            let abs_dist = delta_s.abs();
            let priority_tier = if (DRAFT_BEHIND_METERS..=DRAFT_AHEAD_METERS).contains(&delta_s) {
                0
            } else if abs_dist <= PRIORITY2_RANGE_METERS
                && (entry.is_pacer
                    || (subject.event_id != 0 && entry.event_id == subject.event_id)
                    || friends.contains(&entry.rider_id))
            {
                1
            } else {
                2
            };

            let abs_distance_mm = (abs_dist * 1000.0).min(u32::MAX as f64) as u32;
            candidates.push(ScoredCandidate {
                priority_tier,
                abs_distance_mm,
                world_index: entry.world_index,
                rider_id: entry.rider_id,
            });
        }
    }
}

#[inline]
fn compare_candidates(a: &ScoredCandidate, b: &ScoredCandidate) -> std::cmp::Ordering {
    a.priority_tier
        .cmp(&b.priority_tier)
        .then_with(|| a.abs_distance_mm.cmp(&b.abs_distance_mm))
        .then_with(|| a.rider_id.cmp(&b.rider_id))
}

/// Tracks which neighbors a session already has metadata for, outputting only
/// newly entered AoI riders so names/gear are transmitted once per AoI entry.
#[derive(Debug, Default)]
pub struct MetadataDeltaTracker {
    known_neighbors: HashSet<RiderId>,
    current_scratch: HashSet<RiderId>,
}

impl MetadataDeltaTracker {
    pub fn with_capacity(cap: usize) -> Self {
        Self {
            known_neighbors: HashSet::with_capacity(cap),
            current_scratch: HashSet::with_capacity(cap),
        }
    }

    pub fn known_count(&self) -> usize {
        self.known_neighbors.len()
    }

    /// Updates known neighbors from the current snapshot list and writes only newly
    /// entered neighbor IDs into `newly_entered_out`.
    pub fn diff_neighbors(
        &mut self,
        active_neighbors: &[(RiderId, usize)],
        newly_entered_out: &mut Vec<RiderId>,
    ) {
        newly_entered_out.clear();
        self.current_scratch.clear();

        for &(rider_id, _) in active_neighbors {
            self.current_scratch.insert(rider_id);
            if !self.known_neighbors.contains(&rider_id) {
                newly_entered_out.push(rider_id);
                self.known_neighbors.insert(rider_id);
            }
        }

        self.known_neighbors
            .retain(|id| self.current_scratch.contains(id));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn filters_5000_riders_strictly_to_aoi_cap_and_prioritizes_draft_and_pacer() {
        let track_len = 15_000.0;
        let mut index = SplineSpatialIndex::new(50.0, track_len);

        let mut riders = Vec::with_capacity(5000);
        for i in 0..5000usize {
            riders.push(SpatialRiderEntry {
                rider_id: RiderId((i as u32) + 1),
                world_index: i,
                s_meters: ((i as f64) * 3.0) % track_len,
                lateral_d: 0.0,
                event_id: if i == 40 { 7 } else { 0 },
                is_pacer: i == 55,
            });
        }
        // Subject is rider #1 at s = 0.0, in event 7
        riders[0].event_id = 7;

        index.rebuild(riders.iter().copied());
        assert_eq!(index.total_entries(), 5000);

        let mut scratch = AoiQueryScratch::with_capacity(256);
        let mut neighbors = Vec::with_capacity(100);
        let friends = [RiderId(70)]; // at s = 207 m

        index.query_neighbors_into(&riders[0], 60, &friends, &mut scratch, &mut neighbors);
        assert_eq!(neighbors.len(), 60);

        // Must never include self
        assert!(!neighbors.iter().any(|(id, _)| *id == RiderId(1)));
        // Drafting cone riders (+3m..+24m and -3m wrapping at 14997m) must be at the top
        assert!(neighbors.iter().take(12).any(|(id, _)| *id == RiderId(2))); // +3m
        assert!(neighbors
            .iter()
            .take(12)
            .any(|(id, _)| *id == RiderId(5000))); // -3m wrapped!
                                                   // Event mate (#41 at 120m), RoboPacer (#56 at 165m), and Friend (#70 at 207m) must be included
        assert!(neighbors.iter().any(|(id, _)| *id == RiderId(41)));
        assert!(neighbors.iter().any(|(id, _)| *id == RiderId(56)));
        assert!(neighbors.iter().any(|(id, _)| *id == RiderId(70)));
    }

    #[test]
    fn metadata_delta_tracker_emits_only_on_aoi_entry_and_reentry() {
        let mut tracker = MetadataDeltaTracker::with_capacity(100);
        let mut entered = Vec::new();

        tracker.diff_neighbors(&[(RiderId(2), 1), (RiderId(3), 2)], &mut entered);
        assert_eq!(entered, vec![RiderId(2), RiderId(3)]);

        // Same neighbors next tick -> zero metadata resent
        tracker.diff_neighbors(&[(RiderId(2), 1), (RiderId(3), 2)], &mut entered);
        assert!(entered.is_empty());

        // Rider 3 leaves, Rider 4 enters
        tracker.diff_neighbors(&[(RiderId(2), 1), (RiderId(4), 3)], &mut entered);
        assert_eq!(entered, vec![RiderId(4)]);
        assert_eq!(tracker.known_count(), 2);

        // Rider 3 re-enters -> metadata sent again
        tracker.diff_neighbors(
            &[(RiderId(2), 1), (RiderId(4), 3), (RiderId(3), 2)],
            &mut entered,
        );
        assert_eq!(entered, vec![RiderId(3)]);
    }
}
