using System;

namespace Velo.Core.Data
{
    public enum RoadSurfaceType : byte
    {
        Asphalt = 0,
        Cobblestone = 1,
        Gravel = 2,
        Dirt = 3
    }

    [Flags]
    public enum RiderPostureFlags : byte
    {
        None = 0,
        OutOfSaddle = 1 << 0,
        Supertuck = 1 << 1,
        Braking = 1 << 2,
        Drafting = 1 << 3
    }

    /// <summary>
    /// Blittable, Burst-compatible pure simulation state of a single rider.
    /// Zero UnityEngine references.
    /// </summary>
    public struct RiderSimState
    {
        public uint RiderId;
        public double S;                // Curvilinear abscissa along route spline (meters)
        public float LateralOffsetD;    // Lateral offset from road centerline (meters)
        public float SpeedMps;          // Forward speed (m/s)
        public float PowerWatts;        // Instantaneous power (W)
        public float CadenceRpm;        // Cadence (rpm)
        public float Grade;             // Longitudinal slope (tan(angle), e.g., 0.08 = 8%)
        public float DraftFactor;       // Smoothed aerodynamic drag reduction in [0, 0.40]
        public float LeanAngleRad;      // Visual/physical lean angle in corners (radians)
        public RiderPostureFlags PostureFlags;
    }

    /// <summary>
    /// Rider physiological and virtual bike parameters driving deterministic physics.
    /// Blittable and Burst-compatible.
    /// </summary>
    public struct RiderPhysicsParams
    {
        public float RiderMassKg;       // Cyclist weight (kg), e.g., 75.0
        public float BikeMassKg;        // Equipped frame + wheels weight (kg), e.g., 8.0
        public float BaseCdA;           // Effective frontal area * drag coeff (m^2), e.g., 0.32
        public float PreferredLaneD;    // Preferred lateral cruising offset (m)
        public byte IsTimeTrial;        // 1 = drafting disabled (TT event), 0 = normal

        public static RiderPhysicsParams Default => new RiderPhysicsParams
        {
            RiderMassKg = 75.0f,
            BikeMassKg = 8.0f,
            BaseCdA = 0.32f,
            PreferredLaneD = 1.2f,
            IsTimeTrial = 0
        };
    }

    /// <summary>
    /// Instantaneous rider control inputs (from BLE/ANT+ trainer, Mock, or AI/Bot).
    /// </summary>
    public struct RiderInputState
    {
        public float PowerWatts;
        public float CadenceRpm;
    }

    /// <summary>
    /// Track geometry & surface sample at curvilinear coordinate s.
    /// </summary>
    public struct RoadSample
    {
        public float Grade;                 // Slope rise/run (e.g., 0.08 = +8%)
        public float AltitudeMeters;        // Elevation above sea level (m)
        public float CurvatureInvMeters;    // Signed horizontal curvature kappa = 1/R (m^-1); +left / -right
        public float LookaheadCurvatureAbs; // Max |kappa| over braking anticipation window (m^-1)
        public float RoadWidthMeters;       // Total drivable road width (m)
        public RoadSurfaceType Surface;

        public static RoadSample FlatAsphalt => new RoadSample
        {
            Grade = 0.0f,
            AltitudeMeters = 0.0f,
            CurvatureInvMeters = 0.0f,
            LookaheadCurvatureAbs = 0.0f,
            RoadWidthMeters = 7.0f,
            Surface = RoadSurfaceType.Asphalt
        };
    }

    /// <summary>
    /// Ambient environment sample (wind & optional density override).
    /// </summary>
    public struct EnvironmentSample
    {
        public float HeadwindMps; // Positive = headwind opposing rider, negative = tailwind

        public static EnvironmentSample Calm => new EnvironmentSample { HeadwindMps = 0.0f };
    }

    public readonly struct PhysicsConstantsData
    {
        public const double FixedDt = 1.0 / 60.0;
        public const int FixedHz = 60;
        public const double GravityMps2 = 9.80665;
        public const double AirDensitySeaLevel = 1.225;
        public const double ScaleHeightMeters = 8500.0;
        public const double DrivetrainEfficiency = 0.975;
        public const double WheelInertiaEquivalentMassKg = 0.35;
        public const double MinSpeedFloorMps = 0.5;
        public const double MaxRearWheelForceNewtons = 350.0;

        // Supertuck thresholds (SPEC §4.1)
        public const double SupertuckMinSpeedMps = 57.0 / 3.6; // 15.8333 m/s (57 km/h)
        public const double SupertuckMaxGrade = -0.03;         // -3%
        public const double SupertuckMaxCadenceRpm = 10.0;
        public const double SupertuckMaxPowerWatts = 15.0;
        public const double SupertuckCdAMultiplier = 0.82;

        // Corner braking & lean limits
        public const double MaxCornerBrakingDecelMps2 = 4.5;
        public const double MaxLeanAngleRad = 0.65; // ~37 degrees

        // Drafting constants (SPEC §4.2)
        public const float DraftMinDistanceM = 0.5f;
        public const float DraftMaxDistanceM = 15.0f;
        public const float DraftMaxLateralOffsetM = 1.5f;
        public const float DraftSingleRiderMaxReduction = 0.33f; // 33% (within 25-35% spec)
        public const float DraftPelotonMaxReduction = 0.40f;     // Blob effect cap
        public const float DraftMinSpeedMps = 4.0f;
        public const float DraftSmoothingTauSeconds = 0.35f;

        // Lateral steering constants
        public const float LateralMaxSpeedMps = 1.2f;
        public const float RoadEdgeMarginMeters = 0.55f;

        public static double GetCrr(RoadSurfaceType surface)
        {
            switch (surface)
            {
                case RoadSurfaceType.Cobblestone: return 0.0095;
                case RoadSurfaceType.Gravel: return 0.0085;
                case RoadSurfaceType.Dirt: return 0.0110;
                case RoadSurfaceType.Asphalt:
                default: return 0.0040;
            }
        }

        public static double GetTireFrictionMu(RoadSurfaceType surface)
        {
            switch (surface)
            {
                case RoadSurfaceType.Cobblestone: return 0.65;
                case RoadSurfaceType.Gravel: return 0.60;
                case RoadSurfaceType.Dirt: return 0.55;
                case RoadSurfaceType.Asphalt:
                default: return 0.85;
            }
        }
    }
}
