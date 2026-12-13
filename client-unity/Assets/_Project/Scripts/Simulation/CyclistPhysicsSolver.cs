using Unity.Burst;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Deterministic 60 Hz cycling physics solver (Burst-compatible, zero-GC).
    /// Mirrors server-rust/crates/velo-physics/src/solver.rs for strict C# <-> Rust parity.
    /// </summary>
    [BurstCompile]
    public static class CyclistPhysicsSolver
    {
        /// <summary>
        /// Advances a single rider's longitudinal physics by a fixed time step dt (1/60 s)
        /// using deterministic 2nd-order Runge-Kutta (Heun / midpoint) integration.
        /// </summary>
        public static void Step(
            ref RiderSimState state,
            in RiderPhysicsParams rider,
            in RiderInputState input,
            in RoadSample road,
            in EnvironmentSample env,
            double dt,
            double trackLengthMeters)
        {
            double power = math.max(0.0, (double)input.PowerWatts);
            double cadence = math.max(0.0, (double)input.CadenceRpm);

            state.PowerWatts = (float)power;
            state.CadenceRpm = (float)cadence;
            state.Grade = road.Grade;

            double riderMass = math.max(30.0, (double)rider.RiderMassKg);
            double bikeMass = math.max(4.0, (double)rider.BikeMassKg);
            double totalMass = riderMass + bikeMass;
            double effectiveMass = totalMass + PhysicsConstantsData.WheelInertiaEquivalentMassKg;

            double baseCdA = math.max(0.15, (double)rider.BaseCdA);
            double draftFactor = rider.IsTimeTrial != 0
                ? 0.0
                : math.clamp((double)state.DraftFactor, 0.0, (double)PhysicsConstantsData.DraftPelotonMaxReduction);

            double v0 = math.max(0.0, (double)state.SpeedMps);

            // Automatic aerodynamic supertuck detection in steep fast descents
            bool isSupertuck = v0 >= PhysicsConstantsData.SupertuckMinSpeedMps
                && road.Grade <= PhysicsConstantsData.SupertuckMaxGrade
                && (cadence < PhysicsConstantsData.SupertuckMaxCadenceRpm || power < PhysicsConstantsData.SupertuckMaxPowerWatts);

            double postureCdAMult = isSupertuck ? PhysicsConstantsData.SupertuckCdAMultiplier : 1.0;
            double effectiveCdA = baseCdA * (1.0 - draftFactor) * postureCdAMult;

            double rho = ComputeAirDensity(road.AltitudeMeters);
            double crr = PhysicsConstantsData.GetCrr(road.Surface);
            double slopeAngle = math.atan((double)road.Grade);
            double sinAlpha = math.sin(slopeAngle);
            double cosAlpha = math.cos(slopeAngle);

            double fGravity = totalMass * PhysicsConstantsData.GravityMps2 * sinAlpha;
            double fRollingMax = crr * totalMass * PhysicsConstantsData.GravityMps2 * cosAlpha;

            // RK2 (Heun's method) for deterministic, accurate force integration at 60 Hz
            double a1 = ComputeAcceleration(v0, power, effectiveMass, effectiveCdA, rho, fGravity, fRollingMax, env.HeadwindMps);
            double vMid = math.max(0.0, v0 + a1 * dt);
            double a2 = ComputeAcceleration(vMid, power, effectiveMass, effectiveCdA, rho, fGravity, fRollingMax, env.HeadwindMps);
            double vNext = v0 + 0.5 * (a1 + a2) * dt;

            // Prevent rolling backwards when stopped on steep climbs or flat
            if (vNext < 0.0)
            {
                vNext = 0.0;
            }

            // Automatic corner braking based on road curvature (instantaneous & lookahead)
            bool isBraking = false;
            double maxCurvature = math.max(math.abs((double)road.CurvatureInvMeters), (double)road.LookaheadCurvatureAbs);
            if (maxCurvature > 1e-4)
            {
                double radius = 1.0 / maxCurvature;
                double mu = PhysicsConstantsData.GetTireFrictionMu(road.Surface);
                double safeCornerSpeed = math.sqrt(mu * PhysicsConstantsData.GravityMps2 * radius);
                if (vNext > safeCornerSpeed)
                {
                    double brakedSpeed = vNext - PhysicsConstantsData.MaxCornerBrakingDecelMps2 * dt;
                    vNext = math.max(safeCornerSpeed, math.max(0.0, brakedSpeed));
                    isBraking = true;
                }
            }

            // Compute smooth lean angle from signed instantaneous curvature: tan(theta) = v^2 * kappa / g
            double targetLean = math.atan((vNext * vNext * (double)road.CurvatureInvMeters) / PhysicsConstantsData.GravityMps2);
            targetLean = math.clamp(targetLean, -PhysicsConstantsData.MaxLeanAngleRad, PhysicsConstantsData.MaxLeanAngleRad);
            state.LeanAngleRad = math.lerp(state.LeanAngleRad, (float)targetLean, (float)math.saturate(dt * 8.0));

            // Advance curvilinear abscissa using trapezoidal velocity
            double vAvg = 0.5 * (v0 + vNext);
            double nextS = state.S + vAvg * dt;
            if (trackLengthMeters > 0.0)
            {
                nextS %= trackLengthMeters;
                if (nextS < 0.0)
                {
                    nextS += trackLengthMeters;
                }
            }

            state.SpeedMps = (float)vNext;
            state.S = nextS;

            // Update posture bitflags
            RiderPostureFlags flags = RiderPostureFlags.None;
            if (isSupertuck)
            {
                flags |= RiderPostureFlags.Supertuck;
            }
            if (isBraking)
            {
                flags |= RiderPostureFlags.Braking;
            }
            if (draftFactor >= 0.05)
            {
                flags |= RiderPostureFlags.Drafting;
            }
            if (!isSupertuck && ((road.Grade >= 0.06f && cadence > 10.0 && cadence < 75.0 && power > 200.0) || power > 550.0))
            {
                flags |= RiderPostureFlags.OutOfSaddle;
            }
            state.PostureFlags = flags;
        }

        public static double ComputeAirDensity(double altitudeMeters)
        {
            return PhysicsConstantsData.AirDensitySeaLevel * math.exp(-altitudeMeters / PhysicsConstantsData.ScaleHeightMeters);
        }

        public static double ComputeAcceleration(
            double v,
            double powerWatts,
            double effectiveMassKg,
            double effectiveCdA,
            double airDensity,
            double fGravity,
            double fRollingMax,
            double headwindMps)
        {
            double fDrive = 0.0;
            if (powerWatts > 0.0)
            {
                double vEffective = math.max(v, PhysicsConstantsData.MinSpeedFloorMps);
                fDrive = (PhysicsConstantsData.DrivetrainEfficiency * powerWatts) / vEffective;
                if (fDrive > PhysicsConstantsData.MaxRearWheelForceNewtons)
                {
                    fDrive = PhysicsConstantsData.MaxRearWheelForceNewtons;
                }
            }

            // Rolling resistance opposes motion and vanishes smoothly at v = 0
            double rollScale = v > 0.05 ? 1.0 : (v > 0.0 ? v / 0.05 : 0.0);
            double fRoll = fRollingMax * rollScale;

            // Aerodynamic drag: 0.5 * rho * CdA * (v + v_wind)^2 * sign(v + v_wind)
            double vAir = v + headwindMps;
            double fAero = 0.5 * airDensity * effectiveCdA * vAir * math.abs(vAir);

            double fNet = fDrive - fGravity - fRoll - fAero;

            // When stationary with net negative force (e.g. coasting on flat/uphill), stay stationary
            if (v <= 0.0 && fNet < 0.0)
            {
                return 0.0;
            }

            return fNet / effectiveMassKg;
        }
    }
}
