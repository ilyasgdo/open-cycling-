//! Structured Events: Synchronized Starting Pens, Power Categories (A-D with enforcement),
//! Individual Time Trials (staggered starts, no drafting), and Rubberbanded Group Rides.

use std::collections::HashMap;
use velo_bots::RaceCategory;
use velo_protocol::{EventStartSync, RiderId};

pub const EVENT_FLAG_RUBBERBANDING: u8 = 1 << 0;
pub const EVENT_FLAG_NO_DRAFTING: u8 = 1 << 1;

const RUBBERBAND_MIN_PEDAL_WKG: f64 = 0.5;
const RUBBERBAND_MAX_ASSIST_WATTS: f64 = 320.0;
const RUBBERBAND_MAX_DRAG_WATTS: f64 = 240.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EventMode {
    Race,
    TimeTrial { stagger_interval_sec: u32 },
    GroupRubberband,
}

#[derive(Debug, Clone)]
pub struct EventDefinition {
    pub event_id: u32,
    pub title: String,
    pub route_id: u32,
    pub mode: EventMode,
    pub start_time_sec: f64,
    pub enforce_categories: bool,
    pub pen_start_s_meters: f64,
}

#[derive(Debug, Clone)]
pub struct EventRegistration {
    pub rider_id: RiderId,
    pub assigned_category: RaceCategory,
    pub release_time_sec: f64,
}

#[derive(Debug, Default)]
pub struct EventManager {
    events: HashMap<u32, EventDefinition>,
    registrations: HashMap<u32, Vec<EventRegistration>>,
}

impl EventManager {
    pub fn schedule_event(&mut self, def: EventDefinition) {
        self.registrations.entry(def.event_id).or_default();
        self.events.insert(def.event_id, def);
    }

    pub fn get_event(&self, event_id: u32) -> Option<&EventDefinition> {
        self.events.get(&event_id)
    }

    /// Registers a rider in an event, enforcing power category from FTP/weight when enabled
    /// and computing synchronized or staggered TT release time.
    pub fn register_rider(
        &mut self,
        event_id: u32,
        rider_id: RiderId,
        requested_category: RaceCategory,
        ftp_watts: f64,
        weight_kg: f64,
    ) -> Option<EventRegistration> {
        let def = self.events.get(&event_id)?;
        let enforced = RaceCategory::classify(ftp_watts, weight_kg);
        let final_category = if def.enforce_categories {
            // Prevent sandbagging: rider cannot enter a lower category than their FTP class
            if category_rank(requested_category) < category_rank(enforced) {
                enforced
            } else {
                requested_category
            }
        } else {
            requested_category
        };

        let list = self.registrations.entry(event_id).or_default();
        if let Some(existing) = list.iter().find(|r| r.rider_id == rider_id) {
            return Some(existing.clone());
        }

        let order = list.len() as u32;
        let release_time_sec = match def.mode {
            EventMode::TimeTrial {
                stagger_interval_sec,
            } => def.start_time_sec + f64::from(order * stagger_interval_sec.max(15)),
            EventMode::Race | EventMode::GroupRubberband => def.start_time_sec,
        };

        let reg = EventRegistration {
            rider_id,
            assigned_category: final_category,
            release_time_sec,
        };
        list.push(reg.clone());
        Some(reg)
    }

    /// Returns whether a rider is currently held in the Starting Pen (warm-up allowed, speed = 0)
    /// along with the `EventStartSync` countdown packet payload.
    pub fn evaluate_starting_pen(
        &self,
        event_id: u32,
        rider_id: RiderId,
        server_time_sec: f64,
    ) -> Option<(bool, EventStartSync)> {
        let def = self.events.get(&event_id)?;
        let list = self.registrations.get(&event_id)?;
        let reg = list.iter().find(|r| r.rider_id == rider_id)?;

        let remaining_sec = (reg.release_time_sec - server_time_sec).max(0.0);
        let held_in_pen = remaining_sec > 0.0;
        let mut flags = 0u8;
        match def.mode {
            EventMode::GroupRubberband => flags |= EVENT_FLAG_RUBBERBANDING,
            EventMode::TimeTrial { .. } => flags |= EVENT_FLAG_NO_DRAFTING,
            EventMode::Race => {}
        }

        let cat_byte = match reg.assigned_category {
            RaceCategory::A => 1,
            RaceCategory::B => 2,
            RaceCategory::C => 3,
            RaceCategory::D => 4,
        };

        Some((
            held_in_pen,
            EventStartSync {
                event_id,
                countdown_ms: (remaining_sec * 1000.0).round() as u32,
                category: cat_byte,
                flags,
            },
        ))
    }

    pub fn is_drafting_disabled(&self, event_id: u32) -> bool {
        matches!(
            self.events.get(&event_id).map(|e| e.mode),
            Some(EventMode::TimeTrial { .. })
        )
    }

    pub fn is_rubberbanding_enabled(&self, event_id: u32) -> bool {
        matches!(
            self.events.get(&event_id).map(|e| e.mode),
            Some(EventMode::GroupRubberband)
        )
    }
}

/// Computes virtual elastic power adjustment (in Watts) for a Rubberbanded Group Ride.
///
/// - Riders pedaling `> 0.5 W/kg` behind `group_center_s` receive gentle forward pull.
/// - Riders far ahead of `group_center_s` experience gentle virtual drag so the peloton stays unified.
/// - Riders who stop pedaling (`< 0.5 W/kg`) receive no pull (prevents AFK free-riding).
pub fn compute_rubberband_power_delta_watts(
    rider_s: f64,
    group_center_s: f64,
    rider_power_watts: f64,
    rider_mass_kg: f64,
    track_length_meters: f64,
) -> f64 {
    let mut delta_s = rider_s - group_center_s;
    if track_length_meters > 0.0 {
        let half = track_length_meters * 0.5;
        if delta_s > half {
            delta_s -= track_length_meters;
        } else if delta_s < -half {
            delta_s += track_length_meters;
        }
    }

    let wkg = rider_power_watts / rider_mass_kg.max(35.0);
    if delta_s < -3.0 {
        // Behind group center: assist only if actively pedaling > 0.5 W/kg
        if wkg < RUBBERBAND_MIN_PEDAL_WKG {
            return 0.0;
        }
        let lag = (-delta_s - 3.0).max(0.0);
        (lag * 18.0).min(RUBBERBAND_MAX_ASSIST_WATTS)
    } else if delta_s > 3.0 {
        // Ahead of group center: gently damp breakaway
        let lead = (delta_s - 3.0).max(0.0);
        -((lead * 14.0).min(RUBBERBAND_MAX_DRAG_WATTS))
    } else {
        0.0
    }
}

fn category_rank(cat: RaceCategory) -> u8 {
    match cat {
        RaceCategory::D => 0,
        RaceCategory::C => 1,
        RaceCategory::B => 2,
        RaceCategory::A => 3,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use velo_physics::solver::{
        step_rider_physics, EnvironmentSample, RiderInput, RiderParams, RiderPhysicsState,
        RoadSample, RoadSurface,
    };
    use velo_physics::PhysicsConstants;

    #[test]
    fn starting_pen_releases_race_synchronously_and_tt_staggered_with_category_enforcement() {
        let mut mgr = EventManager::default();
        mgr.schedule_event(EventDefinition {
            event_id: 1,
            title: "Crit Race".to_owned(),
            route_id: 1,
            mode: EventMode::Race,
            start_time_sec: 60.0,
            enforce_categories: true,
            pen_start_s_meters: 0.0,
        });
        mgr.schedule_event(EventDefinition {
            event_id: 2,
            title: "Individual TT".to_owned(),
            route_id: 1,
            mode: EventMode::TimeTrial {
                stagger_interval_sec: 20,
            },
            start_time_sec: 100.0,
            enforce_categories: false,
            pen_start_s_meters: 0.0,
        });

        // Cat A rider (320W / 70kg = 4.57 W/kg) tries to enter Cat D -> enforced to Cat A!
        let r1 = mgr.register_rider(1, RiderId(10), RaceCategory::D, 320.0, 70.0);
        let r2 = mgr.register_rider(1, RiderId(11), RaceCategory::B, 250.0, 72.0);
        assert_eq!(
            r1.as_ref().map(|r| r.assigned_category),
            Some(RaceCategory::A)
        );
        assert_eq!(
            r2.as_ref().map(|r| r.assigned_category),
            Some(RaceCategory::B)
        );

        // Before start_time_sec (55s) both are held in pen; at 60.0s both release simultaneously
        assert_eq!(
            mgr.evaluate_starting_pen(1, RiderId(10), 55.0).map(|x| x.0),
            Some(true)
        );
        assert_eq!(
            mgr.evaluate_starting_pen(1, RiderId(10), 60.0).map(|x| x.0),
            Some(false)
        );
        assert_eq!(
            mgr.evaluate_starting_pen(1, RiderId(11), 60.0).map(|x| x.0),
            Some(false)
        );

        // TT staggers riders by 20 s and disables drafting
        let _ = mgr.register_rider(2, RiderId(20), RaceCategory::A, 300.0, 70.0);
        let _ = mgr.register_rider(2, RiderId(21), RaceCategory::A, 300.0, 70.0);
        assert!(mgr.is_drafting_disabled(2));
        assert_eq!(
            mgr.evaluate_starting_pen(2, RiderId(20), 105.0)
                .map(|x| x.0),
            Some(false)
        );
        assert_eq!(
            mgr.evaluate_starting_pen(2, RiderId(21), 105.0)
                .map(|x| x.0),
            Some(true)
        );
        assert_eq!(
            mgr.evaluate_starting_pen(2, RiderId(21), 120.0)
                .map(|x| x.0),
            Some(false)
        );
    }

    #[test]
    fn rubberbanding_keeps_1_5_wkg_and_4_0_wkg_riders_grouped_together(
    ) -> Result<(), Box<dyn std::error::Error>> {
        let raw = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw)?;
        let road = RoadSample {
            grade: 0.0,
            altitude_meters: 0.0,
            curvature_inv_meters: 0.0,
            lookahead_curvature_abs: 0.0,
            surface: RoadSurface::Asphalt,
        };
        let env = EnvironmentSample::default();
        let params = RiderParams {
            rider_mass_kg: 75.0,
            bike_mass_kg: 8.0,
            base_cda: 0.32,
            is_time_trial: false,
        };

        let mut weak = RiderPhysicsState {
            s_meters: 0.0,
            speed_mps: 9.0,
            draft_factor: 0.0,
            lean_angle_rad: 0.0,
            posture_flags: 0,
        };
        let mut strong = weak;

        // Simulate 120 seconds at 60 Hz: 1.5 W/kg (112.5 W) vs 4.0 W/kg (300 W)
        let dt = 1.0 / 60.0;
        for _ in 0..(120 * 60) {
            let center_s = 0.5 * (weak.s_meters + strong.s_meters);
            let weak_bonus = compute_rubberband_power_delta_watts(
                weak.s_meters,
                center_s,
                112.5,
                75.0,
                10_000.0,
            );
            let strong_bonus = compute_rubberband_power_delta_watts(
                strong.s_meters,
                center_s,
                300.0,
                75.0,
                10_000.0,
            );

            step_rider_physics(
                &constants,
                &mut weak,
                &params,
                &RiderInput {
                    power_watts: (112.5 + weak_bonus).max(0.0),
                    cadence_rpm: 85.0,
                },
                &road,
                &env,
                dt,
                10_000.0,
            );
            step_rider_physics(
                &constants,
                &mut strong,
                &params,
                &RiderInput {
                    power_watts: (300.0 + strong_bonus).max(0.0),
                    cadence_rpm: 95.0,
                },
                &road,
                &env,
                dt,
                10_000.0,
            );
        }

        let gap_meters = (strong.s_meters - weak.s_meters).abs();
        assert!(
            gap_meters < 25.0,
            "Rubberbanding must keep 1.5 W/kg and 4.0 W/kg riders in the same peloton (gap = {gap_meters:.2} m)"
        );
        Ok(())
    }
}
