using System;
using TMPro;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Velo.Core.Simulation.Workouts;
using Velo.Presentation.Workouts;
using Velo.Procedural.Spline;

namespace Velo.Presentation.Hud
{
    public struct NearbyRiderHudEntry
    {
        public uint RiderId;
        public double SignedDeltaSMeters;
        public float TimeGapSeconds; // Positive = ahead, negative = behind
        public float WattsPerKg;
        public bool IsDrafting;
    }

    /// <summary>
    /// 100% Zero-GC real-time cycling telemetry HUD:
    /// - Instant &amp; 3-second rolling power, W/kg, Coggan zone color, cadence, HR + zone color
    /// - Speed (km/h), distance (km), elevation gain D+ (m), grade (%), elapsed time
    /// - Dynamic upcoming 3 km elevation profile (64-point pre-allocated buffer)
    /// - Nearby Riders list (15-slot pre-allocated pool sorted by proximity with 0 B GC Alloc)
    /// - Active workout banner (target W, remaining time, bias +/- 10%)
    /// </summary>
    public sealed class TelemetryHudController : MonoBehaviour
    {
        public const int Power3sRingCapacity = 180; // 3 seconds at 60 Hz
        public const int NearbyPoolSize = 15;
        public const int ElevationProfileSamples = 64;
        public const float ElevationLookaheadMeters = 3000.0f;

        [Header("Primary Telemetry Texts (Optional in headless tests)")]
        [SerializeField] private TMP_Text _powerText;
        [SerializeField] private TMP_Text _wkgText;
        [SerializeField] private TMP_Text _cadenceText;
        [SerializeField] private TMP_Text _heartRateText;
        [SerializeField] private TMP_Text _speedText;
        [SerializeField] private TMP_Text _distanceText;
        [SerializeField] private TMP_Text _elevationGainText;
        [SerializeField] private TMP_Text _gradeText;
        [SerializeField] private TMP_Text _timerText;
        [SerializeField] private TMP_Text _workoutText;
        [SerializeField] private TMP_Text[] _nearbyRowTexts;

        private readonly float[] _power3sRing = new float[Power3sRingCapacity];
        private readonly NearbyRiderHudEntry[] _nearbyPool = new NearbyRiderHudEntry[NearbyPoolSize];
        private readonly float[] _upcomingElevations = new float[ElevationProfileSamples];
        private readonly float[] _upcomingGrades = new float[ElevationProfileSamples];
        private readonly ZeroGcTextFormatter _fmt = new ZeroGcTextFormatter(128);

        private int _powerRingIdx;
        private int _powerRingCount;
        private double _powerRingSum;
        private float _nearbyRefreshTimer;
        private float _profileRefreshTimer;
        private bool _hasTmpSettings;
        private bool _initialized;

        public float Power3sAverageWatts { get; private set; }
        public int ActiveNearbyCount { get; private set; }
        public NearbyRiderHudEntry[] NearbyEntries => _nearbyPool;
        public float[] UpcomingElevations => _upcomingElevations;
        public float[] UpcomingGrades => _upcomingGrades;

        private void Awake()
        {
            InitializeZeroGc();
        }

        public void InitializeZeroGc()
        {
            if (_initialized) return;
            _hasTmpSettings = TMP_Settings.instance != null;
            _initialized = true;
        }

        /// <summary>
        /// Full Zero-GC HUD update callable in Update() or automated Zero-GC tests.
        /// </summary>
        public void TickZeroGc(
            float dtSeconds,
            in RiderSimState localRider,
            in TelemetrySnapshot telemetry,
            CyclistProfileData profile,
            ISimulationReadView simulation,
            RoadSpline3D spline,
            in WorkoutStepOutput workout,
            float totalDistanceMeters,
            float totalElevationGainMeters,
            int elapsedSeconds)
        {
            if (!_initialized) InitializeZeroGc();

            // 1. Update 3-second rolling average power in O(1)
            float instPower = Math.Max(0.0f, telemetry.PowerWatts > 0.0f ? telemetry.PowerWatts : localRider.PowerWatts);
            if (_powerRingCount == Power3sRingCapacity)
            {
                _powerRingSum -= _power3sRing[_powerRingIdx];
            }
            else
            {
                _powerRingCount++;
            }
            _power3sRing[_powerRingIdx] = instPower;
            _powerRingSum += instPower;
            _powerRingIdx = (_powerRingIdx + 1) % Power3sRingCapacity;
            Power3sAverageWatts = _powerRingCount > 0 ? (float)(_powerRingSum / _powerRingCount) : instPower;

            float riderWeight = profile != null ? profile.WeightKg : 75.0f;
            float wkg = riderWeight > 1.0f ? Power3sAverageWatts / riderWeight : 0.0f;
            PowerZone pZone = profile != null ? profile.GetPowerZone(Power3sAverageWatts) : PowerZone.Z2_Endurance;
            HeartRateZone hrZone = profile != null ? profile.GetHeartRateZone(telemetry.HeartRateBpm) : HeartRateZone.Z2_Aerobic;

            // 2. Format primary metrics into ZeroGcTextFormatter (0 B GC Alloc)
            WriteMetric(_powerText, _fmt.Clear().AppendInt((int)MathF.Round(Power3sAverageWatts)).AppendLiteral(" W"), WorkoutArchRenderer.GetZoneColor(pZone));
            WriteMetric(_wkgText, _fmt.Clear().AppendFixed(wkg, 1).AppendLiteral(" W/kg"), WorkoutArchRenderer.GetZoneColor(pZone));
            WriteMetric(_cadenceText, _fmt.Clear().AppendInt((int)MathF.Round(telemetry.CadenceRpm)).AppendLiteral(" rpm"), Color.white);
            WriteMetric(_heartRateText, _fmt.Clear().AppendInt((int)MathF.Round(telemetry.HeartRateBpm)).AppendLiteral(" bpm"), GetHrZoneColor(hrZone));
            WriteMetric(_speedText, _fmt.Clear().AppendFixed(localRider.SpeedMps * 3.6f, 1).AppendLiteral(" km/h"), Color.white);
            WriteMetric(_distanceText, _fmt.Clear().AppendFixed(totalDistanceMeters * 0.001f, 2).AppendLiteral(" km"), Color.white);
            WriteMetric(_elevationGainText, _fmt.Clear().AppendInt((int)MathF.Round(totalElevationGainMeters)).AppendLiteral(" m"), Color.white);
            WriteMetric(_gradeText, _fmt.Clear().AppendFixed(localRider.Grade * 100.0f, 1).AppendChar('%'), Color.white);
            WriteMetric(_timerText, _fmt.Clear().AppendTimerMmSs(elapsedSeconds), Color.white);

            if (workout.IsActive)
            {
                _fmt.Clear()
                    .AppendLiteral(workout.UseErgMode ? "ERG " : "SIM ")
                    .AppendInt((int)MathF.Round(workout.TargetPowerWatts))
                    .AppendLiteral("W | ")
                    .AppendTimerMmSs((int)MathF.Ceiling(workout.BlockRemainingSeconds))
                    .AppendLiteral(" | Bias ")
                    .AppendInt(workout.BiasPercent)
                    .AppendChar('%');
                WriteMetric(_workoutText, _fmt, WorkoutArchRenderer.GetZoneColor(workout.CurrentBlockZone));
            }

            // 3. Refresh Nearby Riders list at 2 Hz (0 B GC Alloc)
            _nearbyRefreshTimer += dtSeconds;
            if (_nearbyRefreshTimer >= 0.5f && simulation != null)
            {
                _nearbyRefreshTimer = 0.0f;
                RefreshNearbyRidersZeroGc(in localRider, simulation);
            }

            // 4. Refresh dynamic upcoming 3 km elevation profile at 2 Hz (0 B GC Alloc)
            _profileRefreshTimer += dtSeconds;
            if (_profileRefreshTimer >= 0.5f && spline != null)
            {
                _profileRefreshTimer = 0.0f;
                RefreshUpcomingElevationProfileZeroGc(localRider.S, spline);
            }
        }

        private void RefreshNearbyRidersZeroGc(in RiderSimState localRider, ISimulationReadView simulation)
        {
            NativeArray<RiderSimState>.ReadOnly states = simulation.CurrentStates;
            int total = simulation.ActiveRiderCount;
            double trackLen = simulation.TrackLengthMeters;
            float refSpeed = math.max(3.0f, localRider.SpeedMps);

            int filled = 0;

            for (int i = 0; i < total; i++)
            {
                RiderSimState other = states[i];
                if (other.RiderId == localRider.RiderId) continue;

                double deltaS = other.S - localRider.S;
                if (trackLen > 0.0)
                {
                    double half = trackLen * 0.5;
                    if (deltaS > half) deltaS -= trackLen;
                    else if (deltaS < -half) deltaS += trackLen;
                }

                double absDelta = Math.Abs(deltaS);
                if (filled == NearbyPoolSize && absDelta >= Math.Abs(_nearbyPool[NearbyPoolSize - 1].SignedDeltaSMeters))
                {
                    continue;
                }

                NearbyRiderHudEntry entry = new NearbyRiderHudEntry
                {
                    RiderId = other.RiderId,
                    SignedDeltaSMeters = deltaS,
                    TimeGapSeconds = (float)(deltaS / refSpeed),
                    WattsPerKg = other.PowerWatts / 75.0f,
                    IsDrafting = (other.PostureFlags & RiderPostureFlags.Drafting) != 0
                };

                // Insertion sort into fixed 15-slot pool by |deltaS|
                int insertPos = filled < NearbyPoolSize ? filled++ : NearbyPoolSize - 1;
                while (insertPos > 0 && absDelta < Math.Abs(_nearbyPool[insertPos - 1].SignedDeltaSMeters))
                {
                    _nearbyPool[insertPos] = _nearbyPool[insertPos - 1];
                    insertPos--;
                }
                _nearbyPool[insertPos] = entry;
            }

            ActiveNearbyCount = filled;

            if (_nearbyRowTexts != null && _hasTmpSettings)
            {
                int rowCount = Math.Min(_nearbyRowTexts.Length, NearbyPoolSize);
                for (int r = 0; r < rowCount; r++)
                {
                    TMP_Text row = _nearbyRowTexts[r];
                    if (row == null) continue;
                    if (r < filled)
                    {
                        NearbyRiderHudEntry e = _nearbyPool[r];
                        _fmt.Clear()
                            .AppendLiteral("#")
                            .AppendInt((int)e.RiderId)
                            .AppendLiteral("  ")
                            .AppendChar(e.TimeGapSeconds >= 0f ? '+' : '-')
                            .AppendTimerMmSs((int)MathF.Abs(e.TimeGapSeconds))
                            .AppendLiteral("  ")
                            .AppendFixed(e.WattsPerKg, 1)
                            .AppendLiteral(" W/kg");
                        row.SetCharArray(_fmt.Buffer, 0, _fmt.Length);
                    }
                    else
                    {
                        row.SetCharArray(_fmt.Clear().Buffer, 0, 0);
                    }
                }
            }
        }

        private void RefreshUpcomingElevationProfileZeroGc(double currentS, RoadSpline3D spline)
        {
            float step = ElevationLookaheadMeters / (ElevationProfileSamples - 1);
            for (int i = 0; i < ElevationProfileSamples; i++)
            {
                RoadSample sample = spline.SampleRoad(currentS + i * step);
                _upcomingElevations[i] = sample.AltitudeMeters;
                _upcomingGrades[i] = sample.Grade;
            }
        }

        private void WriteMetric(TMP_Text target, ZeroGcTextFormatter formatter, Color color)
        {
            if (target == null || !_hasTmpSettings) return;
            target.color = color;
            target.SetCharArray(formatter.Buffer, 0, formatter.Length);
        }

        public static Color GetHrZoneColor(HeartRateZone zone)
        {
            switch (zone)
            {
                case HeartRateZone.Z1_Recovery: return new Color(0.65f, 0.70f, 0.75f, 1.0f);
                case HeartRateZone.Z2_Aerobic: return new Color(0.20f, 0.62f, 0.96f, 1.0f);
                case HeartRateZone.Z3_Tempo: return new Color(0.20f, 0.82f, 0.44f, 1.0f);
                case HeartRateZone.Z4_Threshold: return new Color(0.98f, 0.62f, 0.14f, 1.0f);
                default: return new Color(0.94f, 0.20f, 0.24f, 1.0f);
            }
        }
    }
}
