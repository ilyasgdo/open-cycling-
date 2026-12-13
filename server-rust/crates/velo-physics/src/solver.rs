//! Deterministic 60 Hz cycling physics solver in Rust.
//! Strictly mirrors client-unity/Assets/_Project/Scripts/Simulation/CyclistPhysicsSolver.cs
//! for C# <-> Rust parity (< 0.01 m/s over 60 s).

use crate::PhysicsConstants;

pub const POSTURE_NONE: u8 = 0;
pub const POSTURE_OUT_OF_SADDLE: u8 = 1 << 0;
pub const POSTURE_SUPERTUCK: u8 = 1 << 1;
pub const POSTURE_BRAKING: u8 = 1 << 2;
pub const POSTURE_DRAFTING: u8 = 1 << 3;

const SUPERTUCK_MAX_POWER_WATTS: f64 = 15.0;
const MAX_CORNER_BRAKING_DECEL_MPS2: f64 = 4.5;
const MAX_LEAN_ANGLE_RAD: f64 = 0.65;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RoadSurface {
    Asphalt,
    Cobblestone,
    Gravel,
    Dirt,
}

impl RoadSurface {
    pub fn as_key(self) -> &'static str {
        match self {
            RoadSurface::Asphalt => "asphalt",
            RoadSurface::Cobblestone => "cobblestone",
            RoadSurface::Gravel => "gravel",
            RoadSurface::Dirt => "dirt",
        }
    }

    pub fn from_key(key: &str) -> Self {
        match key {
            "cobblestone" => RoadSurface::Cobblestone,
            "gravel" => RoadSurface::Gravel,
            "dirt" => RoadSurface::Dirt,
            _ => RoadSurface::Asphalt,
        }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct RiderPhysicsState {
    pub s_meters: f64,
    pub speed_mps: f64,
    pub draft_factor: f64,
    pub lean_angle_rad: f64,
    pub posture_flags: u8,
}

#[derive(Debug, Clone, Copy)]
pub struct RiderParams {
    pub rider_mass_kg: f64,
    pub bike_mass_kg: f64,
    pub base_cda: f64,
    pub is_time_trial: bool,
}

#[derive(Debug, Clone, Copy)]
pub struct RiderInput {
    pub power_watts: f64,
    pub cadence_rpm: f64,
}

#[derive(Debug, Clone, Copy)]
pub struct RoadSample {
    pub grade: f64,
    pub altitude_meters: f64,
    pub curvature_inv_meters: f64,
    pub lookahead_curvature_abs: f64,
    pub surface: RoadSurface,
}

#[derive(Debug, Clone, Copy, Default)]
pub struct EnvironmentSample {
    pub headwind_mps: f64,
}

pub fn compute_air_density(constants: &PhysicsConstants, altitude_meters: f64) -> f64 {
    constants.air_density_sea_level_kgm3 * (-altitude_meters / constants.scale_height_meters).exp()
}

#[allow(clippy::too_many_arguments)]
pub fn step_rider_physics(
    constants: &PhysicsConstants,
    state: &mut RiderPhysicsState,
    params: &RiderParams,
    input: &RiderInput,
    road: &RoadSample,
    env: &EnvironmentSample,
    dt: f64,
    track_length_meters: f64,
) {
    let power = input.power_watts.max(0.0);
    let cadence = input.cadence_rpm.max(0.0);

    let total_mass = params.rider_mass_kg.max(30.0) + params.bike_mass_kg.max(4.0);
    let effective_mass = total_mass + constants.wheel_inertia_equivalent_mass_kg;

    let base_cda = params.base_cda.max(0.15);
    let draft_factor = if params.is_time_trial {
        0.0
    } else {
        state
            .draft_factor
            .clamp(0.0, constants.drafting.peloton_max_reduction)
    };

    let v0 = state.speed_mps.max(0.0);

    let is_supertuck = v0 >= constants.supertuck.min_speed_mps
        && road.grade <= constants.supertuck.max_grade
        && (cadence < constants.supertuck.max_cadence_rpm || power < SUPERTUCK_MAX_POWER_WATTS);

    let posture_mult = if is_supertuck {
        constants.supertuck.cda_multiplier
    } else {
        1.0
    };
    let effective_cda = base_cda * (1.0 - draft_factor) * posture_mult;

    let rho = compute_air_density(constants, road.altitude_meters);
    let (crr, mu) = constants
        .surfaces
        .get(road.surface.as_key())
        .map(|s| (s.crr, s.tire_friction_mu))
        .unwrap_or((0.0040, 0.85));

    let slope_angle = road.grade.atan();
    let f_gravity = total_mass * constants.gravity_mps2 * slope_angle.sin();
    let f_rolling_max = crr * total_mass * constants.gravity_mps2 * slope_angle.cos();

    let a1 = compute_acceleration(
        constants,
        v0,
        power,
        effective_mass,
        effective_cda,
        rho,
        f_gravity,
        f_rolling_max,
        env.headwind_mps,
    );
    let v_mid = (v0 + a1 * dt).max(0.0);
    let a2 = compute_acceleration(
        constants,
        v_mid,
        power,
        effective_mass,
        effective_cda,
        rho,
        f_gravity,
        f_rolling_max,
        env.headwind_mps,
    );
    let mut v_next = (v0 + 0.5 * (a1 + a2) * dt).max(0.0);

    let mut is_braking = false;
    let max_curvature = road
        .curvature_inv_meters
        .abs()
        .max(road.lookahead_curvature_abs);
    if max_curvature > 1e-4 {
        let radius = 1.0 / max_curvature;
        let safe_speed = (mu * constants.gravity_mps2 * radius).sqrt();
        if v_next > safe_speed {
            let braked = (v_next - MAX_CORNER_BRAKING_DECEL_MPS2 * dt).max(0.0);
            v_next = braked.max(safe_speed);
            is_braking = true;
        }
    }

    let target_lean = ((v_next * v_next * road.curvature_inv_meters) / constants.gravity_mps2)
        .atan()
        .clamp(-MAX_LEAN_ANGLE_RAD, MAX_LEAN_ANGLE_RAD);
    let lean_alpha = (dt * 8.0).clamp(0.0, 1.0);
    state.lean_angle_rad += (target_lean - state.lean_angle_rad) * lean_alpha;

    let v_avg = 0.5 * (v0 + v_next);
    let mut next_s = state.s_meters + v_avg * dt;
    if track_length_meters > 0.0 {
        next_s %= track_length_meters;
        if next_s < 0.0 {
            next_s += track_length_meters;
        }
    }

    state.speed_mps = v_next;
    state.s_meters = next_s;

    let mut flags = POSTURE_NONE;
    if is_supertuck {
        flags |= POSTURE_SUPERTUCK;
    }
    if is_braking {
        flags |= POSTURE_BRAKING;
    }
    if draft_factor >= 0.05 {
        flags |= POSTURE_DRAFTING;
    }
    if !is_supertuck
        && ((road.grade >= 0.06 && cadence > 10.0 && cadence < 75.0 && power > 200.0)
            || power > 550.0)
    {
        flags |= POSTURE_OUT_OF_SADDLE;
    }
    state.posture_flags = flags;
}

#[allow(clippy::too_many_arguments)]
fn compute_acceleration(
    constants: &PhysicsConstants,
    v: f64,
    power_watts: f64,
    effective_mass_kg: f64,
    effective_cda: f64,
    air_density: f64,
    f_gravity: f64,
    f_rolling_max: f64,
    headwind_mps: f64,
) -> f64 {
    let f_drive = if power_watts > 0.0 {
        let v_eff = v.max(constants.min_speed_floor_mps);
        ((constants.drivetrain_efficiency * power_watts) / v_eff)
            .min(constants.max_rear_wheel_force_newtons)
    } else {
        0.0
    };

    let roll_scale = if v > 0.05 {
        1.0
    } else if v > 0.0 {
        v / 0.05
    } else {
        0.0
    };
    let f_roll = f_rolling_max * roll_scale;

    let v_air = v + headwind_mps;
    let f_aero = 0.5 * air_density * effective_cda * v_air * v_air.abs();

    let f_net = f_drive - f_gravity - f_roll - f_aero;
    if v <= 0.0 && f_net < 0.0 {
        return 0.0;
    }

    f_net / effective_mass_kg
}
