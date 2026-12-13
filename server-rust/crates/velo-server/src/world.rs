//! Authoritative multiplayer world engine combining 60 Hz deterministic physics,
//! anti-cheat validation, O(N) spatial AoI partitioning, and compact binary snapshots.

use std::collections::HashMap;
use std::net::SocketAddr;
use std::sync::Arc;

use velo_aoi::{
    AoiQueryScratch, MetadataDeltaTracker, SpatialRiderEntry, SplineSpatialIndex,
    DEFAULT_BUCKET_LENGTH_METERS, MAX_AOI_NEIGHBORS, MIN_AOI_NEIGHBORS,
};
use velo_bots::{
    create_default_robopacers, create_tactical_race_bots, BotAgent, BotPerception, BotProfile,
    RaceCategory,
};
use velo_physics::solver::{
    step_rider_physics, EnvironmentSample, RiderInput, RiderParams, RiderPhysicsState,
};
use velo_physics::PhysicsConstants;
use velo_protocol::{
    ClientHello, ClientInputTick, CompactRiderState, RiderId, RiderMetadata, RiderMetadataBatch,
    SegmentEvent, WorldSnapshot, MAX_SNAPSHOT_PACKET_LEN, RIDER_FLAG_SOFT_FLAGGED,
};

use crate::anti_cheat::{AntiCheatState, InputDecision};
use crate::events::EventManager;
use crate::metrics::ServerMetrics;
use crate::route_profile::RouteProfile;
use crate::segments::SegmentManager;

pub const SERVER_TICK_HZ: u8 = 5;
pub const PHYSICS_SUBSTEPS_PER_TICK: usize = 12; // 12 * (1/60s) = 0.2s = 5 Hz

#[derive(Debug)]
pub struct AuthoritativeRider {
    pub rider_id: RiderId,
    pub physics_state: RiderPhysicsState,
    pub params: RiderParams,
    pub latest_input: RiderInput,
    pub lateral_d: f32,
    pub aoi_limit: usize,
    pub event_id: u32,
    pub is_pacer: bool,
    pub last_ack_seq: u32,
    pub snapshot_seq: u32,
    pub metadata: RiderMetadata,
    pub anti_cheat: AntiCheatState,
    pub metadata_tracker: MetadataDeltaTracker,
    pub udp_addr: Option<SocketAddr>,
    pub cached_compact: CompactRiderState,
    pub bot_agent: Option<BotAgent>,
}

#[derive(Debug, Default)]
pub struct TickBroadcastStats {
    pub riders_stepped: usize,
    pub snapshots_built: usize,
    pub total_snapshot_bytes: usize,
    pub metadata_entries_emitted: usize,
}

pub struct AuthoritativeWorld {
    constants: PhysicsConstants,
    route: RouteProfile,
    spatial_index: SplineSpatialIndex,
    riders: Vec<AuthoritativeRider>,
    id_to_index: HashMap<RiderId, usize>,
    next_rider_id: u32,
    server_tick: u32,
    server_time_ms: u64,
    environment: EnvironmentSample,
    metrics: Arc<ServerMetrics>,
    segments: SegmentManager,
    events: EventManager,
    recent_segment_events: Vec<SegmentEvent>,
}

impl AuthoritativeWorld {
    pub fn new(
        constants: PhysicsConstants,
        route: RouteProfile,
        metrics: Arc<ServerMetrics>,
    ) -> Self {
        let spatial_index =
            SplineSpatialIndex::new(DEFAULT_BUCKET_LENGTH_METERS, route.track_length_meters);
        let segments =
            SegmentManager::with_default_route_segments(route.route_id, route.track_length_meters);
        Self {
            constants,
            route,
            spatial_index,
            riders: Vec::with_capacity(1024),
            id_to_index: HashMap::with_capacity(1024),
            next_rider_id: 1,
            server_tick: 0,
            server_time_ms: 0,
            environment: EnvironmentSample::default(),
            metrics,
            segments,
            events: EventManager::default(),
            recent_segment_events: Vec::with_capacity(32),
        }
    }

    pub fn segments(&self) -> &SegmentManager {
        &self.segments
    }

    pub fn events_mut(&mut self) -> &mut EventManager {
        &mut self.events
    }

    pub fn recent_segment_events(&self) -> &[SegmentEvent] {
        &self.recent_segment_events
    }

    /// Spawns permanent 24/7 RoboPacers (1.5 -> 4.5 W/kg) spread around the active loop.
    pub fn spawn_default_robopacers(&mut self) -> Vec<RiderId> {
        let pacers = create_default_robopacers(self.next_rider_id);
        self.register_bots(pacers, 0)
    }

    /// Spawns balanced tactical race bots (Rouleur / Climber / Sprinter) for a given category.
    pub fn spawn_tactical_bots(
        &mut self,
        category: RaceCategory,
        count: usize,
        event_id: u32,
    ) -> Vec<RiderId> {
        let bots = create_tactical_race_bots(category, count, self.next_rider_id);
        self.register_bots(bots, event_id)
    }

    fn register_bots(&mut self, bots: Vec<BotAgent>, event_id: u32) -> Vec<RiderId> {
        let mut ids = Vec::with_capacity(bots.len());
        let spacing = if bots.is_empty() {
            0.0
        } else if event_id == 0 {
            self.route.track_length_meters / (bots.len() as f64)
        } else {
            2.5
        };

        for (i, bot) in bots.into_iter().enumerate() {
            let rider_id = RiderId(self.next_rider_id);
            self.next_rider_id = self.next_rider_id.saturating_add(1);
            let initial_s = self.spatial_index.wrap_s((i as f64) * spacing);
            let lateral_d = ((i % 4) as f32 - 1.5) * 0.7;
            let params = bot.rider_params();
            let is_pacer = bot.config.profile == BotProfile::RoboPacer;
            let metadata = RiderMetadata {
                rider_id,
                country_code: *b"AI",
                bike_asset_id: 13,
                jersey_asset_id: if is_pacer { 300 } else { 0 },
                display_name: bot.config.display_name.clone(),
            };
            let compact =
                CompactRiderState::from_metric(rider_id, initial_s, lateral_d, 8.0, 200, 90, 0);

            let idx = self.riders.len();
            self.riders.push(AuthoritativeRider {
                rider_id,
                physics_state: RiderPhysicsState {
                    s_meters: initial_s,
                    speed_mps: 8.0,
                    draft_factor: 0.0,
                    lean_angle_rad: 0.0,
                    posture_flags: 0,
                },
                params,
                latest_input: RiderInput {
                    power_watts: bot.config.critical_power_watts,
                    cadence_rpm: 90.0,
                },
                lateral_d,
                aoi_limit: MIN_AOI_NEIGHBORS,
                event_id,
                is_pacer,
                last_ack_seq: 0,
                snapshot_seq: 0,
                metadata,
                anti_cheat: AntiCheatState::default(),
                metadata_tracker: MetadataDeltaTracker::with_capacity(MIN_AOI_NEIGHBORS),
                udp_addr: None,
                cached_compact: compact,
                bot_agent: Some(bot),
            });
            self.id_to_index.insert(rider_id, idx);
            ids.push(rider_id);
        }

        self.metrics.connected_riders.store(
            self.riders.len() as u64,
            std::sync::atomic::Ordering::Relaxed,
        );
        ids
    }

    pub fn route(&self) -> &RouteProfile {
        &self.route
    }

    pub fn server_tick(&self) -> u32 {
        self.server_tick
    }

    pub fn server_time_ms(&self) -> u64 {
        self.server_time_ms
    }

    pub fn rider_count(&self) -> usize {
        self.riders.len()
    }

    pub fn metrics(&self) -> &Arc<ServerMetrics> {
        &self.metrics
    }

    pub fn get_rider(&self, rider_id: RiderId) -> Option<&AuthoritativeRider> {
        let &idx = self.id_to_index.get(&rider_id)?;
        self.riders.get(idx)
    }

    pub fn register_rider(
        &mut self,
        hello: &ClientHello,
        initial_s: f64,
        lateral_d: f32,
    ) -> RiderId {
        let rider_id = RiderId(self.next_rider_id);
        self.next_rider_id = self.next_rider_id.saturating_add(1);

        let aoi_limit =
            (hello.preferred_aoi_limit as usize).clamp(MIN_AOI_NEIGHBORS, MAX_AOI_NEIGHBORS);
        let params = RiderParams {
            rider_mass_kg: (f64::from(hello.rider_mass_kg_x10) * 0.1).clamp(35.0, 180.0),
            bike_mass_kg: (f64::from(hello.bike_mass_kg_x10) * 0.1).clamp(4.0, 25.0),
            base_cda: (f64::from(hello.base_cda_x1000) * 0.001).clamp(0.18, 0.65),
            is_time_trial: hello.is_time_trial,
        };

        let s_wrapped = self.spatial_index.wrap_s(initial_s);
        let physics_state = RiderPhysicsState {
            s_meters: s_wrapped,
            speed_mps: 0.0,
            draft_factor: 0.0,
            lean_angle_rad: 0.0,
            posture_flags: 0,
        };

        let compact = CompactRiderState::from_metric(rider_id, s_wrapped, lateral_d, 0.0, 0, 0, 0);

        let metadata = RiderMetadata {
            rider_id,
            country_code: hello.country_code,
            bike_asset_id: hello.bike_asset_id,
            jersey_asset_id: hello.jersey_asset_id,
            display_name: hello.display_name.clone(),
        };

        let idx = self.riders.len();
        self.riders.push(AuthoritativeRider {
            rider_id,
            physics_state,
            params,
            latest_input: RiderInput {
                power_watts: 0.0,
                cadence_rpm: 0.0,
            },
            lateral_d,
            aoi_limit,
            event_id: 0,
            is_pacer: false,
            last_ack_seq: 0,
            snapshot_seq: 0,
            metadata,
            anti_cheat: AntiCheatState::default(),
            metadata_tracker: MetadataDeltaTracker::with_capacity(aoi_limit),
            udp_addr: None,
            cached_compact: compact,
            bot_agent: None,
        });
        self.id_to_index.insert(rider_id, idx);
        self.metrics.connected_riders.store(
            self.riders.len() as u64,
            std::sync::atomic::Ordering::Relaxed,
        );

        rider_id
    }

    pub fn remove_rider(&mut self, rider_id: RiderId) -> bool {
        let Some(idx) = self.id_to_index.remove(&rider_id) else {
            return false;
        };

        let last_idx = self.riders.len().saturating_sub(1);
        self.riders.swap_remove(idx);
        if idx < last_idx {
            if let Some(moved) = self.riders.get(idx) {
                self.id_to_index.insert(moved.rider_id, idx);
            }
        }
        self.metrics.connected_riders.store(
            self.riders.len() as u64,
            std::sync::atomic::Ordering::Relaxed,
        );
        true
    }

    pub fn apply_client_input(
        &mut self,
        seq: u32,
        input: &ClientInputTick,
        udp_addr: Option<SocketAddr>,
    ) -> InputDecision {
        self.metrics
            .packets_received
            .fetch_add(1, std::sync::atomic::Ordering::Relaxed);

        let Some(&idx) = self.id_to_index.get(&input.rider_id) else {
            self.metrics
                .packets_rejected
                .fetch_add(1, std::sync::atomic::Ordering::Relaxed);
            return InputDecision::RejectedDuplicateSeq;
        };

        let track_len = self.route.track_length_meters;
        let now_ms = self.server_time_ms;
        let Some(rider) = self.riders.get_mut(idx) else {
            return InputDecision::RejectedDuplicateSeq;
        };

        if let Some(addr) = udp_addr {
            rider.udp_addr = Some(addr);
        }

        let predicted_s = f64::from(input.predicted_s_cm) * 0.01;
        let (decision, clean_power, clean_cadence) = rider.anti_cheat.sanitize_input(
            seq,
            now_ms,
            input.power_watts,
            input.cadence_rpm,
            rider.params.rider_mass_kg,
            predicted_s,
            rider.physics_state.s_meters,
            track_len,
        );

        match decision {
            InputDecision::RejectedRateLimit | InputDecision::RejectedDuplicateSeq => {
                self.metrics
                    .packets_rejected
                    .fetch_add(1, std::sync::atomic::Ordering::Relaxed);
                return decision;
            }
            InputDecision::Accepted | InputDecision::ClampedSpike => {
                rider.last_ack_seq = seq;
                rider.latest_input = RiderInput {
                    power_watts: clean_power,
                    cadence_rpm: clean_cadence,
                };
                // Gently accept bounded lateral road intent within +/- 3.5 m
                let target_d = (f32::from(input.predicted_d_mm) * 0.001).clamp(-3.5, 3.5);
                rider.lateral_d += (target_d - rider.lateral_d) * 0.5;
            }
        }

        decision
    }

    /// Executes one authoritative 5 Hz world tick (12 deterministic 60 Hz physics substeps),
    /// refreshes `CompactRiderState` caches, and rebuilds the O(N) spatial AoI index.
    pub fn step_authoritative_tick(&mut self) {
        let prev_time_sec = (self.server_time_ms as f64) * 0.001;
        self.server_tick = self.server_tick.saturating_add(1);
        self.server_time_ms = self
            .server_time_ms
            .saturating_add(1000 / u64::from(SERVER_TICK_HZ));
        let curr_time_sec = (self.server_time_ms as f64) * 0.001;
        let tick_dt = 1.0 / f64::from(SERVER_TICK_HZ);

        // Update AI bots (RoboPacers & Tactical Race Bots) before physics integration
        let track_len = self.route.track_length_meters;
        let finish_s = (track_len - 100.0).max(500.0);
        for rider in &mut self.riders {
            if let Some(bot) = rider.bot_agent.as_mut() {
                let road = self.route.sample_at(rider.physics_state.s_meters);
                let dist_to_finish = if finish_s >= rider.physics_state.s_meters {
                    finish_s - rider.physics_state.s_meters
                } else {
                    track_len - rider.physics_state.s_meters + finish_s
                };
                rider.latest_input = bot.decide_input(&BotPerception {
                    s_meters: rider.physics_state.s_meters,
                    speed_mps: rider.physics_state.speed_mps,
                    grade: road.grade,
                    draft_factor: rider.physics_state.draft_factor,
                    distance_to_next_sprint_or_finish_meters: dist_to_finish,
                    gap_to_leader_meters: 0.0,
                    dt_seconds: tick_dt,
                });
            }
        }

        let dt_substep = 1.0 / (self.constants.fixed_hz.max(1) as f64);
        let constants = &self.constants;
        let route = &self.route;
        let env = self.environment;

        let rider_count = self.riders.len();
        self.recent_segment_events.clear();

        if rider_count >= 512 {
            let thread_count = std::thread::available_parallelism()
                .map(|n| n.get())
                .unwrap_or(4)
                .min(8);
            let chunk_size = rider_count.div_ceil(thread_count);

            std::thread::scope(|scope| {
                for chunk in self.riders.chunks_mut(chunk_size) {
                    scope.spawn(move || {
                        for rider in chunk {
                            step_single_rider(constants, route, env, dt_substep, track_len, rider);
                        }
                    });
                }
            });
        } else {
            for rider in &mut self.riders {
                let prev_s = rider.physics_state.s_meters;
                step_single_rider(constants, route, env, dt_substep, track_len, rider);
                self.segments.update_rider(
                    rider.rider_id,
                    prev_s,
                    rider.physics_state.s_meters,
                    prev_time_sec,
                    curr_time_sec,
                    rider.latest_input.power_watts,
                    track_len,
                    &mut self.recent_segment_events,
                );
            }
            // Propagate distinctive jerseys into RiderMetadata
            if !self.recent_segment_events.is_empty() {
                for rider in &mut self.riders {
                    if !rider.is_pacer {
                        rider.metadata.jersey_asset_id =
                            self.segments.rider_jersey_asset_id(rider.rider_id);
                    }
                }
            }
        }

        // O(N) spatial index rebuild with zero heap allocation once warmed
        self.spatial_index.clear();
        for (idx, rider) in self.riders.iter().enumerate() {
            self.spatial_index.insert(SpatialRiderEntry {
                rider_id: rider.rider_id,
                world_index: idx,
                s_meters: rider.physics_state.s_meters,
                lateral_d: rider.lateral_d,
                event_id: rider.event_id,
                is_pacer: rider.is_pacer,
            });
        }
    }

    /// Queries AoI and encodes `WorldSnapshot` for a single rider into `packet_buf`.
    /// Returns `(written_bytes, optional_newly_entered_metadata)`.
    pub fn build_snapshot_for_index(
        &self,
        rider_index: usize,
        scratch: &mut AoiQueryScratch,
        neighbors_idx_buf: &mut Vec<(RiderId, usize)>,
        neighbors_compact_buf: &mut Vec<CompactRiderState>,
        packet_buf: &mut [u8],
    ) -> Option<(usize, usize)> {
        let rider = self.riders.get(rider_index)?;
        let subject = SpatialRiderEntry {
            rider_id: rider.rider_id,
            world_index: rider_index,
            s_meters: rider.physics_state.s_meters,
            lateral_d: rider.lateral_d,
            event_id: rider.event_id,
            is_pacer: rider.is_pacer,
        };

        self.spatial_index.query_neighbors_into(
            &subject,
            rider.aoi_limit,
            &[],
            scratch,
            neighbors_idx_buf,
        );

        neighbors_compact_buf.clear();
        for &(_, neighbor_idx) in neighbors_idx_buf.iter() {
            if let Some(neighbor) = self.riders.get(neighbor_idx) {
                neighbors_compact_buf.push(neighbor.cached_compact);
            }
        }

        let seq = rider.snapshot_seq.wrapping_add(1);
        let written = WorldSnapshot::encode_slice_packet(
            seq,
            self.server_tick,
            rider.last_ack_seq,
            self.server_time_ms,
            &rider.cached_compact,
            neighbors_compact_buf,
            packet_buf,
        )
        .ok()?;

        Some((written, neighbors_compact_buf.len()))
    }

    /// Runs AoI query + binary `WorldSnapshot` serialization for every rider in the world.
    /// Uses multi-core `std::thread::scope` for large crowds (>= 512 riders) and invokes
    /// `on_packet` for riders with an active UDP address (or benchmarks full serialization).
    pub fn serialize_all_snapshots_parallel(&self) -> TickBroadcastStats {
        let count = self.riders.len();
        if count == 0 {
            return TickBroadcastStats::default();
        }

        let thread_count = if count >= 512 {
            std::thread::available_parallelism()
                .map(|n| n.get())
                .unwrap_or(4)
                .min(8)
        } else {
            1
        };
        let chunk_size = count.div_ceil(thread_count);

        let mut total_bytes = 0usize;
        let mut total_built = 0usize;

        if thread_count == 1 {
            let mut scratch = AoiQueryScratch::with_capacity(256);
            let mut idx_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
            let mut compact_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
            let mut packet_buf = [0u8; MAX_SNAPSHOT_PACKET_LEN];

            for i in 0..count {
                if let Some((bytes, _)) = self.build_snapshot_for_index(
                    i,
                    &mut scratch,
                    &mut idx_buf,
                    &mut compact_buf,
                    &mut packet_buf,
                ) {
                    total_bytes += bytes;
                    total_built += 1;
                }
            }
        } else {
            std::thread::scope(|scope| {
                let mut handles = Vec::with_capacity(thread_count);
                for chunk_idx in 0..thread_count {
                    let start = chunk_idx * chunk_size;
                    if start >= count {
                        break;
                    }
                    let end = (start + chunk_size).min(count);
                    let world_ref = self;
                    handles.push(scope.spawn(move || {
                        let mut scratch = AoiQueryScratch::with_capacity(256);
                        let mut idx_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
                        let mut compact_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
                        let mut packet_buf = [0u8; MAX_SNAPSHOT_PACKET_LEN];
                        let mut local_bytes = 0usize;
                        let mut local_built = 0usize;

                        for i in start..end {
                            if let Some((bytes, _)) = world_ref.build_snapshot_for_index(
                                i,
                                &mut scratch,
                                &mut idx_buf,
                                &mut compact_buf,
                                &mut packet_buf,
                            ) {
                                local_bytes += bytes;
                                local_built += 1;
                            }
                        }
                        (local_bytes, local_built)
                    }));
                }

                for handle in handles {
                    if let Ok((b, n)) = handle.join() {
                        total_bytes += b;
                        total_built += n;
                    }
                }
            });
        }

        self.metrics
            .snapshots_sent
            .fetch_add(total_built as u64, std::sync::atomic::Ordering::Relaxed);
        self.metrics
            .bandwidth_down_bytes
            .fetch_add(total_bytes as u64, std::sync::atomic::Ordering::Relaxed);

        TickBroadcastStats {
            riders_stepped: count,
            snapshots_built: total_built,
            total_snapshot_bytes: total_bytes,
            metadata_entries_emitted: 0,
        }
    }

    /// Collects UDP snapshot packets to transmit to connected real network clients,
    /// along with delta-only `RiderMetadataBatch` entries for newly entered AoI neighbors.
    pub fn collect_network_outbound(
        &mut self,
        udp_packets_out: &mut Vec<(SocketAddr, Vec<u8>)>,
        metadata_batches_out: &mut Vec<(RiderId, RiderMetadataBatch)>,
    ) {
        udp_packets_out.clear();
        metadata_batches_out.clear();

        let mut scratch = AoiQueryScratch::with_capacity(256);
        let mut idx_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
        let mut compact_buf = Vec::with_capacity(MAX_AOI_NEIGHBORS);
        let mut newly_entered = Vec::with_capacity(MAX_AOI_NEIGHBORS);
        let mut packet_buf = [0u8; MAX_SNAPSHOT_PACKET_LEN];

        let count = self.riders.len();
        for i in 0..count {
            let Some(addr) = self.riders[i].udp_addr else {
                continue;
            };

            let subject = SpatialRiderEntry {
                rider_id: self.riders[i].rider_id,
                world_index: i,
                s_meters: self.riders[i].physics_state.s_meters,
                lateral_d: self.riders[i].lateral_d,
                event_id: self.riders[i].event_id,
                is_pacer: self.riders[i].is_pacer,
            };

            self.spatial_index.query_neighbors_into(
                &subject,
                self.riders[i].aoi_limit,
                &[],
                &mut scratch,
                &mut idx_buf,
            );

            compact_buf.clear();
            for &(_, neighbor_idx) in &idx_buf {
                if let Some(neighbor) = self.riders.get(neighbor_idx) {
                    compact_buf.push(neighbor.cached_compact);
                }
            }

            let rider_id = self.riders[i].rider_id;
            let seq = self.riders[i].snapshot_seq.wrapping_add(1);
            self.riders[i].snapshot_seq = seq;

            if let Ok(written) = WorldSnapshot::encode_slice_packet(
                seq,
                self.server_tick,
                self.riders[i].last_ack_seq,
                self.server_time_ms,
                &self.riders[i].cached_compact,
                &compact_buf,
                &mut packet_buf,
            ) {
                udp_packets_out.push((addr, packet_buf[..written].to_vec()));
                self.metrics
                    .snapshots_sent
                    .fetch_add(1, std::sync::atomic::Ordering::Relaxed);
                self.metrics
                    .bandwidth_down_bytes
                    .fetch_add(written as u64, std::sync::atomic::Ordering::Relaxed);
            }

            // Compute metadata delta (only newly entered AoI riders)
            self.riders[i]
                .metadata_tracker
                .diff_neighbors(&idx_buf, &mut newly_entered);

            if !newly_entered.is_empty() {
                let mut entries = Vec::with_capacity(newly_entered.len());
                for &entered_id in &newly_entered {
                    if let Some(&n_idx) = self.id_to_index.get(&entered_id) {
                        if let Some(neighbor) = self.riders.get(n_idx) {
                            entries.push(neighbor.metadata.clone());
                        }
                    }
                }
                if !entries.is_empty() {
                    metadata_batches_out.push((rider_id, RiderMetadataBatch { entries }));
                }
            }
        }
    }
}

#[inline]
fn step_single_rider(
    constants: &PhysicsConstants,
    route: &RouteProfile,
    env: EnvironmentSample,
    dt_substep: f64,
    track_len: f64,
    rider: &mut AuthoritativeRider,
) {
    for _ in 0..PHYSICS_SUBSTEPS_PER_TICK {
        let road = route.sample_at(rider.physics_state.s_meters);
        step_rider_physics(
            constants,
            &mut rider.physics_state,
            &rider.params,
            &rider.latest_input,
            &road,
            &env,
            dt_substep,
            track_len,
        );
    }

    let mut flags = rider.physics_state.posture_flags;
    if rider.anti_cheat.soft_flagged {
        flags |= RIDER_FLAG_SOFT_FLAGGED;
    }

    rider.cached_compact = CompactRiderState::from_metric(
        rider.rider_id,
        rider.physics_state.s_meters,
        rider.lateral_d,
        rider.physics_state.speed_mps as f32,
        rider.latest_input.power_watts.round().clamp(0.0, 65535.0) as u16,
        rider.latest_input.cadence_rpm.round().clamp(0.0, 255.0) as u8,
        flags,
    );
}

#[cfg(test)]
mod tests {
    use super::*;

    fn test_hello(name: &str, aoi: u8) -> ClientHello {
        ClientHello {
            route_id: 1,
            preferred_aoi_limit: aoi,
            rider_mass_kg_x10: 750,
            bike_mass_kg_x10: 80,
            base_cda_x1000: 320,
            is_time_trial: false,
            country_code: *b"FR",
            bike_asset_id: 100,
            jersey_asset_id: 200,
            auth_token: "test".to_owned(),
            display_name: name.to_owned(),
        }
    }

    #[test]
    fn authoritative_world_rejects_cheater_teleport_and_clamps_5000w(
    ) -> Result<(), Box<dyn std::error::Error>> {
        let raw_constants = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw_constants)?;
        let mut world = AuthoritativeWorld::new(
            constants,
            RouteProfile::preset(1),
            Arc::new(ServerMetrics::default()),
        );

        let cheater = world.register_rider(&test_hello("Cheater", 60), 0.0, 0.0);
        let legit = world.register_rider(&test_hello("Legit", 60), 0.0, 1.0);

        for tick in 1..=20u32 {
            let cheat_input = ClientInputTick {
                rider_id: cheater,
                client_time_ms: tick * 200,
                power_watts: 5000,
                cadence_rpm: 100,
                heart_rate_bpm: 170,
                rider_flags: 0,
                predicted_s_cm: 900_000, // claims to be at 9 km!
                predicted_d_mm: 0,
            };
            let legit_input = ClientInputTick {
                rider_id: legit,
                client_time_ms: tick * 200,
                power_watts: 250,
                cadence_rpm: 90,
                heart_rate_bpm: 150,
                rider_flags: 0,
                predicted_s_cm: tick * 150,
                predicted_d_mm: 1000,
            };

            let dec = world.apply_client_input(tick, &cheat_input, None);
            assert_eq!(dec, InputDecision::ClampedSpike);
            let dec_legit = world.apply_client_input(tick, &legit_input, None);
            assert_eq!(dec_legit, InputDecision::Accepted);
            world.step_authoritative_tick();
        }

        let c = world.get_rider(cheater).ok_or("cheater rider missing")?;
        // Cheater was NEVER teleported to 9000 m and was soft-flagged
        assert!(c.physics_state.s_meters < 120.0);
        assert!(c.anti_cheat.soft_flagged);
        assert_ne!(c.cached_compact.posture_flags & RIDER_FLAG_SOFT_FLAGGED, 0);

        let l = world.get_rider(legit).ok_or("legit rider missing")?;
        assert!(l.physics_state.s_meters > 10.0);
        assert!(!l.anti_cheat.soft_flagged);
        Ok(())
    }

    #[test]
    fn robopacers_and_30_tactical_bots_run_inside_authoritative_world(
    ) -> Result<(), Box<dyn std::error::Error>> {
        let raw_constants = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw_constants)?;
        let mut world = AuthoritativeWorld::new(
            constants,
            RouteProfile::preset(3),
            Arc::new(ServerMetrics::default()),
        );

        let pacers = world.spawn_default_robopacers();
        let race_bots = world.spawn_tactical_bots(RaceCategory::B, 30, 77);
        assert_eq!(pacers.len(), 6);
        assert_eq!(race_bots.len(), 30);
        assert_eq!(world.rider_count(), 36);

        for _ in 0..50 {
            world.step_authoritative_tick();
        }

        // Verify all pacers advanced cleanly around the loop
        for id in pacers {
            let r = world.get_rider(id).ok_or("pacer missing")?;
            assert!(r.is_pacer);
            assert!(r.physics_state.speed_mps > 3.0);
        }
        Ok(())
    }
}
