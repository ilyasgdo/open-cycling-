//! Pure mathematical spline road profiles for authoritative server physics (0 3D assets).

use velo_physics::solver::{RoadSample, RoadSurface};

#[derive(Debug, Clone)]
pub struct RouteProfile {
    pub route_id: u32,
    pub name: String,
    pub track_length_meters: f64,
    pub sample_spacing_meters: f64,
    samples: Vec<RoadSample>,
}

impl RouteProfile {
    /// Creates a deterministic route profile matching `shared/routes/` reference routes.
    pub fn preset(route_id: u32) -> Self {
        match route_id {
            2 => Self::build_alpine_col(2),
            3 => Self::build_hilly_cobbles_gravel(3),
            _ => Self::build_flat_loop(route_id),
        }
    }

    fn build_flat_loop(route_id: u32) -> Self {
        let track_length_meters = 10_000.0;
        let spacing = 5.0;
        let count = (track_length_meters / spacing) as usize;
        let mut samples = Vec::with_capacity(count);
        for i in 0..count {
            let s = (i as f64) * spacing;
            let phase = (s / track_length_meters) * std::f64::consts::TAU;
            let curvature = 0.002 * phase.sin();
            samples.push(RoadSample {
                grade: 0.0,
                altitude_meters: 50.0,
                curvature_inv_meters: curvature,
                lookahead_curvature_abs: curvature.abs(),
                surface: RoadSurface::Asphalt,
            });
        }
        Self {
            route_id,
            name: "01_flat_loop_10km".to_owned(),
            track_length_meters,
            sample_spacing_meters: spacing,
            samples,
        }
    }

    fn build_alpine_col(route_id: u32) -> Self {
        let track_length_meters = 12_000.0;
        let spacing = 5.0;
        let count = (track_length_meters / spacing) as usize;
        let mut samples = Vec::with_capacity(count);
        let mut altitude = 650.0;
        for i in 0..count {
            let s = (i as f64) * spacing;
            let grade = if s < 8_000.0 {
                0.065 + 0.02 * ((s / 800.0).sin())
            } else {
                -0.075
            };
            altitude = (altitude + grade * spacing).max(400.0);
            let hairpin = if (s % 1200.0) < 60.0 { 0.035 } else { 0.003 };
            samples.push(RoadSample {
                grade,
                altitude_meters: altitude,
                curvature_inv_meters: hairpin,
                lookahead_curvature_abs: hairpin,
                surface: RoadSurface::Asphalt,
            });
        }
        Self {
            route_id,
            name: "02_alpine_col_12km".to_owned(),
            track_length_meters,
            sample_spacing_meters: spacing,
            samples,
        }
    }

    fn build_hilly_cobbles_gravel(route_id: u32) -> Self {
        let track_length_meters = 15_000.0;
        let spacing = 5.0;
        let count = (track_length_meters / spacing) as usize;
        let mut samples = Vec::with_capacity(count);
        let mut altitude = 120.0;
        for i in 0..count {
            let s = (i as f64) * spacing;
            let grade = 0.045 * ((s / 1500.0) * std::f64::consts::TAU).sin();
            altitude = (altitude + grade * spacing).max(50.0);
            let surface = if (4_000.0..5_500.0).contains(&s) {
                RoadSurface::Cobblestone
            } else if (9_000.0..11_500.0).contains(&s) {
                RoadSurface::Gravel
            } else {
                RoadSurface::Asphalt
            };
            let curvature = 0.006 * ((s / 600.0).cos());
            samples.push(RoadSample {
                grade,
                altitude_meters: altitude,
                curvature_inv_meters: curvature,
                lookahead_curvature_abs: curvature.abs(),
                surface,
            });
        }
        Self {
            route_id,
            name: "03_hilly_cobbles_gravel_15km".to_owned(),
            track_length_meters,
            sample_spacing_meters: spacing,
            samples,
        }
    }

    #[inline]
    pub fn sample_at(&self, s_meters: f64) -> RoadSample {
        if self.samples.is_empty() {
            return RoadSample {
                grade: 0.0,
                altitude_meters: 0.0,
                curvature_inv_meters: 0.0,
                lookahead_curvature_abs: 0.0,
                surface: RoadSurface::Asphalt,
            };
        }

        let mut wrapped = s_meters % self.track_length_meters;
        if wrapped < 0.0 {
            wrapped += self.track_length_meters;
        }
        let idx = ((wrapped / self.sample_spacing_meters) as usize) % self.samples.len();
        self.samples[idx]
    }
}
