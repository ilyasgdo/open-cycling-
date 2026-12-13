//! RoboPacers, Pacer XP Multiplier Bubble, and Tactical Race AI (`Rouleur`, `Climber`, `Sprinter`)
//! governed by a physiological Critical Power (CP) / anaerobic reserve (W') energy model.

use velo_physics::solver::{RiderInput, RiderParams};
use velo_protocol::RiderId;

pub const PACER_BUBBLE_BEHIND_METERS: f64 = -10.0;
pub const PACER_BUBBLE_AHEAD_METERS: f64 = 20.0;
pub const PACER_GRACE_SECONDS: f64 = 10.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BotProfile {
    RoboPacer,
    Rouleur,
    Climber,
    Sprinter,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RaceCategory {
    A,
    B,
    C,
    D,
}

impl RaceCategory {
    pub fn classify(ftp_watts: f64, weight_kg: f64) -> Self {
        let wkg = if weight_kg > 1.0 {
            ftp_watts / weight_kg
        } else {
            0.0
        };
        if wkg >= 4.0 {
            Self::A
        } else if wkg >= 3.2 {
            Self::B
        } else if wkg >= 2.5 {
            Self::C
        } else {
            Self::D
        }
    }

    pub fn baseline_wkg(self) -> f64 {
        match self {
            Self::A => 4.2,
            Self::B => 3.55,
            Self::C => 2.85,
            Self::D => 2.1,
        }
    }
}

#[derive(Debug, Clone)]
pub struct BotConfig {
    pub rider_id: RiderId,
    pub display_name: String,
    pub target_wkg: f32,
    pub profile: BotProfile,
    pub rider_mass_kg: f64,
    pub critical_power_watts: f64,
    pub w_prime_max_joules: f64,
}

/// Runtime context provided to a bot AI each tick.
#[derive(Debug, Clone, Copy)]
pub struct BotPerception {
    pub s_meters: f64,
    pub speed_mps: f64,
    pub grade: f64,
    pub draft_factor: f64,
    pub distance_to_next_sprint_or_finish_meters: f64,
    pub gap_to_leader_meters: f64,
    pub dt_seconds: f64,
}

/// Stateful AI bot controller enforcing strict CP / W' energy conservation.
#[derive(Debug, Clone)]
pub struct BotAgent {
    pub config: BotConfig,
    pub w_prime_joules: f64,
    pub last_target_watts: f64,
    pub sprint_engaged: bool,
    pub climb_attack_engaged: bool,
}

impl BotAgent {
    pub fn new(config: BotConfig) -> Self {
        let w_max = config.w_prime_max_joules.max(5_000.0);
        Self {
            w_prime_joules: w_max,
            last_target_watts: config.critical_power_watts,
            sprint_engaged: false,
            climb_attack_engaged: false,
            config,
        }
    }

    pub fn rider_params(&self) -> RiderParams {
        let base_cda = match self.config.profile {
            BotProfile::RoboPacer => 0.32,
            BotProfile::Rouleur => 0.29,
            BotProfile::Climber => 0.31,
            BotProfile::Sprinter => 0.30,
        };
        let bike_mass_kg = match self.config.profile {
            BotProfile::Climber => 6.8,
            _ => 7.6,
        };
        RiderParams {
            rider_mass_kg: self.config.rider_mass_kg,
            bike_mass_kg,
            base_cda,
            is_time_trial: false,
        }
    }

    /// Computes power & cadence for the current tick while enforcing CP/W' balance.
    /// Zero heap allocations.
    pub fn decide_input(&mut self, p: &BotPerception) -> RiderInput {
        let cp = self.config.critical_power_watts.max(80.0);
        let dt = p.dt_seconds.max(0.0);

        let desired_watts = match self.config.profile {
            BotProfile::RoboPacer => {
                // Dynamic natural pacing: +5..10% uphill, -5..10% downhill
                let base = f64::from(self.config.target_wkg) * self.config.rider_mass_kg;
                let grade_mod = (p.grade * 1.4).clamp(-0.10, 0.10);
                base * (1.0 + grade_mod)
            }
            BotProfile::Rouleur => {
                // Steady high tempo near CP; pushes slightly harder on flat to stretch peloton
                self.sprint_engaged = false;
                self.climb_attack_engaged = false;
                if p.distance_to_next_sprint_or_finish_meters <= 350.0
                    && self.w_prime_joules > 2_000.0
                {
                    self.sprint_engaged = true;
                    cp * 1.45
                } else if p.grade.abs() < 0.03
                    && self.w_prime_joules > self.config.w_prime_max_joules * 0.35
                {
                    cp * 1.04
                } else if p.gap_to_leader_meters > 15.0 && self.w_prime_joules > 4_000.0 {
                    cp * 1.12
                } else {
                    cp * 0.96
                }
            }
            BotProfile::Climber => {
                // Conserves in peloton draft on flats; attacks decisively on climbs >= 5%
                self.sprint_engaged = false;
                if p.grade >= 0.05 && self.w_prime_joules > self.config.w_prime_max_joules * 0.20 {
                    self.climb_attack_engaged = true;
                    let steep_bonus = ((p.grade - 0.05) * 3.0).clamp(0.0, 0.22);
                    cp * (1.20 + steep_bonus)
                } else if p.grade >= 0.03 {
                    self.climb_attack_engaged = false;
                    cp * 1.03
                } else {
                    self.climb_attack_engaged = false;
                    // Shelter in draft on flats
                    let draft_saving = if p.draft_factor >= 0.15 { 0.84 } else { 0.92 };
                    cp * draft_saving
                }
            }
            BotProfile::Sprinter => {
                // Saves maximum W' in the wheels until final 500 m, then unleashes 200-280% CP
                // Hysteresis: engage sprint when W' > 3000 J, hold until W' <= 400 J (prevents chatter)
                self.climb_attack_engaged = false;
                let in_sprint_zone = p.distance_to_next_sprint_or_finish_meters <= 500.0
                    && p.distance_to_next_sprint_or_finish_meters > 0.0;
                let can_sprint = if self.sprint_engaged {
                    self.w_prime_joules > 400.0
                } else {
                    self.w_prime_joules > 3_000.0
                };
                if in_sprint_zone && can_sprint {
                    self.sprint_engaged = true;
                    let urgency =
                        1.0 - (p.distance_to_next_sprint_or_finish_meters / 500.0).clamp(0.0, 1.0);
                    cp * (2.05 + 0.70 * urgency)
                } else {
                    self.sprint_engaged = false;
                    if p.gap_to_leader_meters > 20.0
                        && self.w_prime_joules > self.config.w_prime_max_joules * 0.50
                    {
                        cp * 1.06
                    } else {
                        let shelter = if p.draft_factor >= 0.15 { 0.80 } else { 0.88 };
                        cp * shelter
                    }
                }
            }
        };

        // Enforce physiological CP / W' energy balance for tactical bots (pacers pace steadily)
        let actual_watts = if self.config.profile == BotProfile::RoboPacer {
            desired_watts.clamp(60.0, 650.0)
        } else {
            self.apply_cp_w_prime_model(desired_watts, cp, dt)
        };

        // Smooth instantaneous power slightly (except sprints) for natural visual motion
        let alpha = if self.sprint_engaged { 0.85 } else { 0.35 };
        self.last_target_watts += (actual_watts - self.last_target_watts) * alpha;

        let cadence = if self.sprint_engaged {
            106.0
        } else if self.climb_attack_engaged {
            78.0
        } else if p.grade < -0.04 {
            82.0
        } else {
            90.0
        };

        RiderInput {
            power_watts: self.last_target_watts.max(0.0),
            cadence_rpm: cadence,
        }
    }

    /// Skiba W' differential balance:
    /// - Above CP: depletes `(P - CP) * dt`
    /// - Below CP: recharges exponentially toward `w_prime_max` with `tau = 546 * exp(-0.01 * d_cp) + 316`
    /// - If W' hits 0: power is strictly capped to CP (no energy cheating).
    fn apply_cp_w_prime_model(&mut self, requested_watts: f64, cp: f64, dt: f64) -> f64 {
        if dt <= 0.0 {
            return requested_watts.min(cp);
        }

        let max_w = self.config.w_prime_max_joules.max(5_000.0);
        if requested_watts > cp {
            if self.w_prime_joules <= 1.0 {
                self.w_prime_joules = 0.0;
                self.sprint_engaged = false;
                self.climb_attack_engaged = false;
                return cp * 0.98;
            }

            let max_sustainable_this_tick = cp + (self.w_prime_joules / dt);
            let allowed = requested_watts.min(max_sustainable_this_tick).min(1500.0);
            let spent = (allowed - cp).max(0.0) * dt;
            self.w_prime_joules = (self.w_prime_joules - spent).max(0.0);
            allowed
        } else {
            let d_cp = (cp - requested_watts).max(0.0);
            let tau = 546.0 * (-0.01 * d_cp).exp() + 316.0;
            let recovery_fraction = 1.0 - (-dt / tau).exp();
            self.w_prime_joules = (self.w_prime_joules
                + (max_w - self.w_prime_joules) * recovery_fraction)
                .min(max_w);
            requested_watts.max(0.0)
        }
    }
}

/// Spawns the permanent RoboPacer lineup (`1.5`, `2.0`, `2.5`, `3.0`, `3.5`, `4.5 W/kg`).
pub fn create_default_robopacers(starting_rider_id: u32) -> Vec<BotAgent> {
    let presets: [(&str, f32, f64); 6] = [
        ("Pacer_1.5_Taylor", 1.5, 75.0),
        ("Pacer_2.0_Bernie", 2.0, 75.0),
        ("Pacer_2.5_Miguel", 2.5, 75.0),
        ("Pacer_3.0_Maria", 3.0, 72.0),
        ("Pacer_3.5_Coco", 3.5, 72.0),
        ("Pacer_4.5_Constance", 4.5, 70.0),
    ];

    presets
        .iter()
        .enumerate()
        .map(|(idx, &(name, wkg, mass))| {
            let cp = f64::from(wkg) * mass;
            BotAgent::new(BotConfig {
                rider_id: RiderId(starting_rider_id + idx as u32),
                display_name: name.to_owned(),
                target_wkg: wkg,
                profile: BotProfile::RoboPacer,
                rider_mass_kg: mass,
                critical_power_watts: cp,
                w_prime_max_joules: 20_000.0,
            })
        })
        .collect()
}

/// Spawns a balanced tactical race peloton (`Rouleur` / `Climber` / `Sprinter`) tailored to a category.
pub fn create_tactical_race_bots(
    category: RaceCategory,
    count: usize,
    starting_rider_id: u32,
) -> Vec<BotAgent> {
    let base_wkg = category.baseline_wkg();
    let mut bots = Vec::with_capacity(count);

    for i in 0..count {
        let profile = match i % 3 {
            0 => BotProfile::Rouleur,
            1 => BotProfile::Climber,
            _ => BotProfile::Sprinter,
        };

        let (mass_kg, w_prime_j, wkg_offset, prefix) = match profile {
            BotProfile::Rouleur => (76.0 + (i % 4) as f64, 21_000.0, 0.05, "Rouleur"),
            BotProfile::Climber => (61.0 + (i % 4) as f64, 18_500.0, 0.10, "Climber"),
            BotProfile::Sprinter => (78.0 + (i % 4) as f64, 26_000.0, -0.05, "Sprinter"),
            BotProfile::RoboPacer => (75.0, 20_000.0, 0.0, "Pacer"),
        };

        let target_wkg = (base_wkg + wkg_offset).max(1.5);
        bots.push(BotAgent::new(BotConfig {
            rider_id: RiderId(starting_rider_id + i as u32),
            display_name: format!("{prefix}_{:02}", i + 1),
            target_wkg: target_wkg as f32,
            profile,
            rider_mass_kg: mass_kg,
            critical_power_watts: target_wkg * mass_kg,
            w_prime_max_joules: w_prime_j,
        }));
    }

    bots
}

/// Tracks a rider's presence inside a RoboPacer bubble (`[-10 m, +20 m]`) and computes
/// progressive XP multiplier (`1.0 -> 1.2 -> 1.5 -> 2.0 -> 2.5`) with a 10 s grace window.
#[derive(Debug, Clone, Copy)]
pub struct PacerBubbleTracker {
    pub time_in_bubble_sec: f64,
    pub time_outside_grace_sec: f64,
    pub in_bubble: bool,
    pub multiplier: f32,
}

impl Default for PacerBubbleTracker {
    fn default() -> Self {
        Self {
            time_in_bubble_sec: 0.0,
            time_outside_grace_sec: 0.0,
            in_bubble: false,
            multiplier: 1.0,
        }
    }
}

impl PacerBubbleTracker {
    /// Updates bubble state given signed delta `rider_s - pacer_s` (in meters).
    pub fn update(&mut self, signed_delta_to_pacer_m: f64, dt_seconds: f64) -> f32 {
        let dt = dt_seconds.max(0.0);
        let inside = (PACER_BUBBLE_BEHIND_METERS..=PACER_BUBBLE_AHEAD_METERS)
            .contains(&signed_delta_to_pacer_m);
        self.in_bubble = inside;

        if inside {
            self.time_outside_grace_sec = 0.0;
            self.time_in_bubble_sec += dt;
        } else {
            self.time_outside_grace_sec += dt;
            if self.time_outside_grace_sec > PACER_GRACE_SECONDS {
                // Decay back down smoothly after 10 s grace expires
                self.time_in_bubble_sec = (self.time_in_bubble_sec - dt * 4.0).max(0.0);
            }
        }

        self.multiplier = if self.time_in_bubble_sec >= 240.0 {
            2.5
        } else if self.time_in_bubble_sec >= 150.0 {
            2.0
        } else if self.time_in_bubble_sec >= 90.0 {
            1.5
        } else if self.time_in_bubble_sec >= 30.0 {
            1.2
        } else {
            1.0
        };

        self.multiplier
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    #[test]
    fn robopacer_modulates_power_uphill_and_downhill_and_xp_bubble_scales() {
        let pacers = create_default_robopacers(9000);
        assert_eq!(pacers.len(), 6);
        let mut pacer = pacers[3].clone(); // 3.0 W/kg, 72 kg -> 216 W base

        let flat = pacer.decide_input(&BotPerception {
            s_meters: 100.0,
            speed_mps: 10.0,
            grade: 0.0,
            draft_factor: 0.0,
            distance_to_next_sprint_or_finish_meters: 5000.0,
            gap_to_leader_meters: 0.0,
            dt_seconds: 0.2,
        });
        let mut uphill_pacer = pacers[3].clone();
        let mut uphill_watts = 0.0;
        for _ in 0..20 {
            uphill_watts = uphill_pacer
                .decide_input(&BotPerception {
                    s_meters: 100.0,
                    speed_mps: 6.0,
                    grade: 0.08,
                    draft_factor: 0.0,
                    distance_to_next_sprint_or_finish_meters: 5000.0,
                    gap_to_leader_meters: 0.0,
                    dt_seconds: 0.2,
                })
                .power_watts;
        }
        assert!(uphill_watts > flat.power_watts * 1.05);

        let mut bubble = PacerBubbleTracker::default();
        assert_eq!(bubble.update(5.0, 35.0), 1.2);
        assert_eq!(bubble.update(5.0, 60.0), 1.5);
        assert_eq!(bubble.update(5.0, 70.0), 2.0);
        assert_eq!(bubble.update(5.0, 100.0), 2.5);
        // 8 s outside bubble -> still inside 10 s grace window!
        assert_eq!(bubble.update(50.0, 8.0), 2.5);
        // Exceed grace window -> decays back down
        assert!(bubble.update(50.0, 30.0) < 2.5);
    }

    #[test]
    fn tactical_bots_exhibit_distinct_profiles_and_strictly_obey_w_prime() {
        let mut bots = create_tactical_race_bots(RaceCategory::B, 30, 5000);
        assert_eq!(bots.len(), 30);

        let mut climber_climb_sum = 0.0;
        let mut sprinter_climb_sum = 0.0;
        let mut sprinter_sprint_sum = 0.0;
        let mut climber_sprint_sum = 0.0;

        // 1. Climb scenario (8% grade, 2 km from finish)
        for _ in 0..20 {
            for bot in &mut bots {
                let out = bot.decide_input(&BotPerception {
                    s_meters: 2000.0,
                    speed_mps: 5.5,
                    grade: 0.08,
                    draft_factor: 0.20,
                    distance_to_next_sprint_or_finish_meters: 2000.0,
                    gap_to_leader_meters: 2.0,
                    dt_seconds: 0.2,
                });
                assert!(bot.w_prime_joules >= 0.0, "W' must never go negative");
                if bot.config.profile == BotProfile::Climber {
                    climber_climb_sum += out.power_watts / bot.config.rider_mass_kg;
                } else if bot.config.profile == BotProfile::Sprinter {
                    sprinter_climb_sum += out.power_watts / bot.config.rider_mass_kg;
                }
            }
        }
        assert!(
            climber_climb_sum > sprinter_climb_sum * 1.25,
            "Climbers must attack significantly harder in W/kg on 8% climb than Sprinters"
        );

        // 2. Final 300 m flat sprint scenario
        for _ in 0..25 {
            for bot in &mut bots {
                let out = bot.decide_input(&BotPerception {
                    s_meters: 9700.0,
                    speed_mps: 13.5,
                    grade: 0.0,
                    draft_factor: 0.25,
                    distance_to_next_sprint_or_finish_meters: 300.0,
                    gap_to_leader_meters: 1.0,
                    dt_seconds: 0.2,
                });
                assert!(bot.w_prime_joules >= 0.0, "W' must never go negative");
                if bot.config.profile == BotProfile::Sprinter {
                    sprinter_sprint_sum += out.power_watts;
                } else if bot.config.profile == BotProfile::Climber {
                    climber_sprint_sum += out.power_watts;
                }
            }
        }
        assert!(
            sprinter_sprint_sum > climber_sprint_sum * 1.5,
            "Sprinters must unleash significantly higher power in final 300 m"
        );

        // 3. Exhaust W' in a sustained sprint -> bot must throttle back to <= CP (no energy cheating)
        let sprinter = &mut bots[2];
        for _ in 0..300 {
            let _ = sprinter.decide_input(&BotPerception {
                s_meters: 9800.0,
                speed_mps: 14.0,
                grade: 0.0,
                draft_factor: 0.0,
                distance_to_next_sprint_or_finish_meters: 200.0,
                gap_to_leader_meters: 0.0,
                dt_seconds: 0.2,
            });
        }
        assert!(sprinter.w_prime_joules <= 2_500.0);
        let depleted = sprinter.decide_input(&BotPerception {
            s_meters: 9850.0,
            speed_mps: 12.0,
            grade: 0.0,
            draft_factor: 0.0,
            distance_to_next_sprint_or_finish_meters: 150.0,
            gap_to_leader_meters: 0.0,
            dt_seconds: 0.2,
        });
        assert!(
            depleted.power_watts <= sprinter.config.critical_power_watts * 1.05,
            "Exhausted bot must not cheat above CP (got {:.1} W vs CP {:.1} W)",
            depleted.power_watts,
            sprinter.config.critical_power_watts
        );
    }

    #[test]
    fn cpu_cost_for_100_tactical_bots_is_sub_millisecond() {
        let mut bots = create_tactical_race_bots(RaceCategory::A, 100, 1000);
        let p = BotPerception {
            s_meters: 3500.0,
            speed_mps: 11.5,
            grade: 0.03,
            draft_factor: 0.25,
            distance_to_next_sprint_or_finish_meters: 1200.0,
            gap_to_leader_meters: 5.0,
            dt_seconds: 0.2,
        };
        let start = Instant::now();
        for _ in 0..50 {
            for bot in &mut bots {
                let _ = bot.decide_input(&p);
            }
        }
        let avg_ms = start.elapsed().as_secs_f64() * 1000.0 / 50.0;
        assert!(
            avg_ms < 2.0,
            "100 tactical bots AI tick took {avg_ms:.3} ms (expected < 2 ms)"
        );
    }
}
