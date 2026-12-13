//! Deterministic 60 Hz cycling physics constants & parity solver (C# <-> Rust).

pub mod solver;

use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use thiserror::Error;

#[derive(Debug, Error)]
pub enum PhysicsConfigError {
    #[error("failed to parse physics_constants.json: {0}")]
    Parse(#[from] serde_json::Error),
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SurfaceConstants {
    pub crr: f64,
    pub tire_friction_mu: f64,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SupertuckConstants {
    pub min_speed_mps: f64,
    pub max_grade: f64,
    pub max_cadence_rpm: f64,
    pub cda_multiplier: f64,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct DraftingConstants {
    pub min_distance_m: f64,
    pub max_distance_m: f64,
    pub max_lateral_offset_m: f64,
    pub single_rider_max_reduction: f64,
    pub peloton_max_reduction: f64,
    pub min_speed_mps: f64,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct PhysicsConstants {
    pub schema_version: String,
    pub fixed_dt_seconds: f64,
    pub fixed_hz: u32,
    pub gravity_mps2: f64,
    pub air_density_sea_level_kgm3: f64,
    pub scale_height_meters: f64,
    pub drivetrain_efficiency: f64,
    pub wheel_inertia_equivalent_mass_kg: f64,
    pub min_speed_floor_mps: f64,
    pub max_rear_wheel_force_newtons: f64,
    pub supertuck: SupertuckConstants,
    pub drafting: DraftingConstants,
    pub surfaces: BTreeMap<String, SurfaceConstants>,
}

impl PhysicsConstants {
    pub fn from_json_str(json: &str) -> Result<Self, PhysicsConfigError> {
        Ok(serde_json::from_str(json)?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::solver::{
        step_rider_physics, EnvironmentSample, RiderInput, RiderParams, RiderPhysicsState,
        RoadSample, RoadSurface, POSTURE_BRAKING, POSTURE_NONE, POSTURE_SUPERTUCK,
    };

    #[derive(Deserialize)]
    struct TestVectorFile {
        vectors: Vec<TestVector>,
    }

    #[derive(Deserialize)]
    struct TestVector {
        id: String,
        rider_mass_kg: f64,
        bike_mass_kg: f64,
        cda: f64,
        power_watts: f64,
        cadence_rpm: f64,
        grade: f64,
        altitude_m: f64,
        surface: String,
        headwind_mps: f64,
        draft_factor: f64,
        curvature_inv_m: f64,
        initial_speed_mps: f64,
        duration_s: f64,
        expected_speed_mps: f64,
        expected_distance_m: f64,
        analytical_speed_mps: Option<f64>,
        expect_supertuck: bool,
        expect_braking: bool,
    }

    #[test]
    fn loads_shared_physics_constants() -> Result<(), PhysicsConfigError> {
        let raw = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw)?;
        assert_eq!(constants.fixed_hz, 60);
        assert!(constants.surfaces.contains_key("asphalt"));
        Ok(())
    }

    #[test]
    fn matches_all_10_shared_physics_test_vectors() -> Result<(), PhysicsConfigError> {
        let raw_constants = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw_constants)?;

        let raw_vectors = include_str!("../../../../shared/physics_test_vectors.json");
        let parsed: TestVectorFile = serde_json::from_str(raw_vectors)?;
        assert_eq!(parsed.vectors.len(), 10);

        let dt = 1.0 / 60.0;
        for v in parsed.vectors {
            let mut state = RiderPhysicsState {
                s_meters: 0.0,
                speed_mps: v.initial_speed_mps,
                draft_factor: v.draft_factor,
                lean_angle_rad: 0.0,
                posture_flags: POSTURE_NONE,
            };
            let params = RiderParams {
                rider_mass_kg: v.rider_mass_kg,
                bike_mass_kg: v.bike_mass_kg,
                base_cda: v.cda,
                is_time_trial: false,
            };
            let input = RiderInput {
                power_watts: v.power_watts,
                cadence_rpm: v.cadence_rpm,
            };
            let road = RoadSample {
                grade: v.grade,
                altitude_meters: v.altitude_m,
                curvature_inv_meters: v.curvature_inv_m,
                lookahead_curvature_abs: v.curvature_inv_m.abs(),
                surface: RoadSurface::from_key(&v.surface),
            };
            let env = EnvironmentSample {
                headwind_mps: v.headwind_mps,
            };

            let ticks = (v.duration_s * 60.0).round() as usize;
            let mut saw_supertuck = false;
            let mut saw_braking = false;
            for _ in 0..ticks {
                step_rider_physics(
                    &constants, &mut state, &params, &input, &road, &env, dt, 0.0,
                );
                if (state.posture_flags & POSTURE_SUPERTUCK) != 0 {
                    saw_supertuck = true;
                }
                if (state.posture_flags & POSTURE_BRAKING) != 0 {
                    saw_braking = true;
                }
            }

            assert!(
                (state.speed_mps - v.expected_speed_mps).abs() < 0.01,
                "vector {} speed mismatch: got {}, expected {}",
                v.id,
                state.speed_mps,
                v.expected_speed_mps
            );
            assert!(
                (state.s_meters - v.expected_distance_m).abs() < 0.1,
                "vector {} distance mismatch: got {}, expected {}",
                v.id,
                state.s_meters,
                v.expected_distance_m
            );
            if let Some(ana) = v.analytical_speed_mps {
                let err_pct = ((state.speed_mps - ana).abs() / ana) * 100.0;
                assert!(
                    err_pct < 0.5,
                    "vector {} analytical error {}% >= 0.5%",
                    v.id,
                    err_pct
                );
            }
            assert_eq!(
                saw_supertuck, v.expect_supertuck,
                "vector {} supertuck",
                v.id
            );
            assert_eq!(saw_braking, v.expect_braking, "vector {} braking", v.id);
        }

        Ok(())
    }
}
