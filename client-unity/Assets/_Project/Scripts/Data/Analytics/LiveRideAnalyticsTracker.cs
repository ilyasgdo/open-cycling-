using System;
using System.Collections.Generic;

namespace Velo.Core.Data.Analytics
{
    public struct PowerGraphPoint
    {
        public float PowerWatts;
        public float HeartRateBpm;
        public PowerZone Zone;
    }

    public struct PowerCurveSummary
    {
        public float Best5sWatts;
        public float Best15sWatts;
        public float Best1mWatts;
        public float Best5mWatts;
        public float Best20mWatts;
        public float Best60mWatts;

        public bool IsPr5s;
        public bool IsPr15s;
        public bool IsPr1m;
        public bool IsPr5m;
        public bool IsPr20m;
        public bool IsPr60m;

        public bool SuggestsFtpUpgrade;
        public float SuggestedFtpWatts;
    }

    public sealed class PostRideSummary
    {
        public string RouteName = string.Empty;
        public int DurationSeconds;
        public float DistanceKm;
        public float ElevationGainMeters;
        public float AvgSpeedKmh;
        public float MaxSpeedKmh;
        public float AvgPowerWatts;
        public float MaxPowerWatts;
        public float NormalizedPowerWatts;
        public float IntensityFactor;
        public float Tss;
        public float TotalWorkKj;
        public float EstimatedCaloriesKcal;
        public float AvgHeartRateBpm;
        public float MaxHeartRateBpm;
        public int XpEarned;
        public int DropsEarned;
        public float[] PowerZoneSeconds = new float[7];
        public float[] HeartRateZoneSeconds = new float[5];
        public PowerCurveSummary PowerCurve;
        public string ExportedFitPath = string.Empty;
    }

    /// <summary>
    /// Zero-GC live physiological telemetry &amp; analytics engine during a ride:
    /// - 1s / 3s / 10s rolling smoothed power
    /// - Incremental 30s Normalized Power (NP), IF, TSS, kJ / kcal
    /// - Real-time aerodynamic drafting savings (Watts saved + % reduction)
    /// - Time in Power Zones (Z1-Z7) and Heart Rate Zones (Z1-Z5)
    /// - 180-second circular graph buffer for the Zwift-style bottom HUD chart
    /// - Post-ride Mean Maximal Power (Power Curve: 5s, 15s, 1m, 5m, 20m, 60m) + Auto FTP detection
    /// </summary>
    public sealed class LiveRideAnalyticsTracker
    {
        public const int GraphCapacitySeconds = 180;
        private const int Rolling30Capacity = 30;
        private const int Rolling10Capacity = 10;

        // Pre-allocated ring buffers (0 B GC Alloc during ride)
        private readonly float[] _ring10Power = new float[Rolling10Capacity];
        private readonly float[] _ring30Power = new float[Rolling30Capacity];
        private readonly PowerGraphPoint[] _graphBuffer = new PowerGraphPoint[GraphCapacitySeconds];
        private readonly float[] _powerZoneSeconds = new float[7];
        private readonly float[] _hrZoneSeconds = new float[5];

        private int _ring10Head;
        private int _ring10Count;
        private double _ring10Sum;

        private int _ring30Head;
        private int _ring30Count;
        private double _ring30Sum;
        private double _sumRolling30Pow4;
        private int _rolling30SampleCount;

        private int _graphHead;
        private int _graphCount;

        // Continuous accumulators
        private double _oneHzAccum;
        private float _subSecPowerSum;
        private float _subSecHrSum;
        private int _subSecFrames;
        private double _elapsedSeconds;
        private double _totalDistanceMeters;
        private double _totalElevationGainMeters;
        private double _totalPowerJoules;
        private double _hrSumSeconds;
        private double _hrActiveSeconds;

        // Live scalar snapshot
        public float InstantPowerWatts { get; private set; }
        public float Power3sWatts { get; private set; }
        public float Power10sWatts { get; private set; }
        public float AveragePowerWatts { get; private set; }
        public float MaxPowerWatts { get; private set; }
        public float NormalizedPowerWatts { get; private set; }
        public float IntensityFactor { get; private set; }
        public float TrainingStressScore { get; private set; }
        public float TotalWorkKj => (float)(_totalPowerJoules / 1000.0);
        public float EstimatedCaloriesKcal => (float)(_totalPowerJoules / 1000.0); // Standard cycling ~24% gross efficiency => 1 kJ ≈ 1 kcal
        public float AverageSpeedKmh => _elapsedSeconds > 1.0 ? (float)((_totalDistanceMeters / _elapsedSeconds) * 3.6) : 0.0f;
        public float MaxSpeedKmh { get; private set; }
        public float AverageHeartRateBpm => _hrActiveSeconds > 0.5 ? (float)(_hrSumSeconds / _hrActiveSeconds) : 0.0f;
        public float MaxHeartRateBpm { get; private set; }
        public float TotalDistanceKm => (float)(_totalDistanceMeters * 0.001);
        public float TotalElevationGainMeters => (float)_totalElevationGainMeters;
        public double ElapsedSeconds => _elapsedSeconds;

        // Live drafting telemetry
        public float DraftingWattsSaved { get; private set; }
        public float DraftingPercent { get; private set; }
        public bool IsDraftingActive => DraftingPercent >= 3.0f && DraftingWattsSaved >= 4.0f;

        // Graph accessors (0 B GC)
        public int GraphCount => _graphCount;

        public PowerGraphPoint GetGraphPointChronological(int index)
        {
            if (_graphCount <= 0 || index < 0 || index >= _graphCount)
            {
                return default;
            }

            int start = _graphCount < GraphCapacitySeconds ? 0 : _graphHead;
            int actual = (start + index) % GraphCapacitySeconds;
            return _graphBuffer[actual];
        }

        public float GetPowerZoneSeconds(int zeroBasedZoneIndex)
        {
            return (zeroBasedZoneIndex >= 0 && zeroBasedZoneIndex < 7) ? _powerZoneSeconds[zeroBasedZoneIndex] : 0.0f;
        }

        public float GetHeartRateZoneSeconds(int zeroBasedZoneIndex)
        {
            return (zeroBasedZoneIndex >= 0 && zeroBasedZoneIndex < 5) ? _hrZoneSeconds[zeroBasedZoneIndex] : 0.0f;
        }

        public float GetSmoothedPower(PowerSmoothingMode mode)
        {
            switch (mode)
            {
                case PowerSmoothingMode.Instant1s: return InstantPowerWatts;
                case PowerSmoothingMode.TenSeconds: return Power10sWatts;
                case PowerSmoothingMode.ThreeSeconds:
                default:
                    return Power3sWatts;
            }
        }

        public void Reset()
        {
            Array.Clear(_ring10Power, 0, _ring10Power.Length);
            Array.Clear(_ring30Power, 0, _ring30Power.Length);
            Array.Clear(_graphBuffer, 0, _graphBuffer.Length);
            Array.Clear(_powerZoneSeconds, 0, _powerZoneSeconds.Length);
            Array.Clear(_hrZoneSeconds, 0, _hrZoneSeconds.Length);

            _ring10Head = 0;
            _ring10Count = 0;
            _ring10Sum = 0.0;

            _ring30Head = 0;
            _ring30Count = 0;
            _ring30Sum = 0.0;
            _sumRolling30Pow4 = 0.0;
            _rolling30SampleCount = 0;

            _graphHead = 0;
            _graphCount = 0;

            _oneHzAccum = 0.0f;
            _subSecPowerSum = 0.0f;
            _subSecHrSum = 0.0f;
            _subSecFrames = 0;
            _elapsedSeconds = 0.0;
            _totalDistanceMeters = 0.0;
            _totalElevationGainMeters = 0.0;
            _totalPowerJoules = 0.0;
            _hrSumSeconds = 0.0;
            _hrActiveSeconds = 0.0;

            InstantPowerWatts = 0.0f;
            Power3sWatts = 0.0f;
            Power10sWatts = 0.0f;
            AveragePowerWatts = 0.0f;
            MaxPowerWatts = 0.0f;
            NormalizedPowerWatts = 0.0f;
            IntensityFactor = 0.0f;
            TrainingStressScore = 0.0f;
            MaxSpeedKmh = 0.0f;
            MaxHeartRateBpm = 0.0f;
            DraftingWattsSaved = 0.0f;
            DraftingPercent = 0.0f;
        }

        /// <summary>
        /// Advances live analytics on every simulation frame with strictly 0 B GC Alloc.
        /// </summary>
        public void Tick(
            float dtSeconds,
            float powerWatts,
            float heartRateBpm,
            float speedMps,
            float draftFactor,
            float baseCdA,
            float altitudeMeters,
            float gradeFraction,
            CyclistProfileData profile)
        {
            if (dtSeconds <= 0.0f) return;

            float safePower = Math.Max(0.0f, powerWatts);
            float safeHr = Math.Max(0.0f, heartRateBpm);
            float safeSpeed = Math.Max(0.0f, speedMps);
            float ftp = profile != null ? Math.Max(60.0f, profile.FtpWatts) : 250.0f;

            _elapsedSeconds += dtSeconds;
            double deltaDist = safeSpeed * dtSeconds;
            _totalDistanceMeters += deltaDist;
            if (gradeFraction > 0.0f && deltaDist > 0.0)
            {
                _totalElevationGainMeters += deltaDist * gradeFraction;
            }
            _totalPowerJoules += safePower * dtSeconds;

            InstantPowerWatts = safePower;
            if (safePower > MaxPowerWatts) MaxPowerWatts = safePower;
            float speedKmh = safeSpeed * 3.6f;
            if (speedKmh > MaxSpeedKmh) MaxSpeedKmh = speedKmh;

            if (safeHr > 20.0f)
            {
                _hrSumSeconds += safeHr * dtSeconds;
                _hrActiveSeconds += dtSeconds;
                if (safeHr > MaxHeartRateBpm) MaxHeartRateBpm = safeHr;

                int hrZoneIdx = profile != null ? ((int)profile.GetHeartRateZone(safeHr) - 1) : 0;
                if (hrZoneIdx >= 0 && hrZoneIdx < 5)
                {
                    _hrZoneSeconds[hrZoneIdx] += dtSeconds;
                }
            }

            PowerZone pZone = profile != null ? profile.GetPowerZone(safePower) : PowerZone.Z1_ActiveRecovery;
            int pZoneIdx = (int)pZone - 1;
            if (pZoneIdx >= 0 && pZoneIdx < 7)
            {
                _powerZoneSeconds[pZoneIdx] += dtSeconds;
            }

            // Analytical aerodynamic power saved by drafting: P_saved = 0.5 * rho * CdA * draftFactor * v^3
            float clampedDraft = Math.Clamp(draftFactor, 0.0f, 0.45f);
            DraftingPercent = clampedDraft * 100.0f;
            if (clampedDraft > 0.005f && safeSpeed > 2.0f)
            {
                double rho = PhysicsConstantsData.AirDensitySeaLevel * Math.Exp(-Math.Max(0.0, altitudeMeters) / PhysicsConstantsData.ScaleHeightMeters);
                double saved = 0.5 * rho * Math.Max(0.18, baseCdA) * clampedDraft * safeSpeed * safeSpeed * safeSpeed;
                DraftingWattsSaved = (float)saved;
            }
            else
            {
                DraftingWattsSaved = 0.0f;
            }

            AveragePowerWatts = _elapsedSeconds > 0.5 ? (float)(_totalPowerJoules / _elapsedSeconds) : safePower;

            // Accumulate sub-second averages for 1 Hz ring buffers
            _subSecPowerSum += safePower;
            _subSecHrSum += safeHr;
            _subSecFrames++;
            _oneHzAccum += dtSeconds;

            if (_oneHzAccum >= 1.0f)
            {
                _oneHzAccum -= 1.0f;
                float p1Hz = _subSecFrames > 0 ? (_subSecPowerSum / _subSecFrames) : safePower;
                float hr1Hz = _subSecFrames > 0 ? (_subSecHrSum / _subSecFrames) : safeHr;
                _subSecPowerSum = 0.0f;
                _subSecHrSum = 0.0f;
                _subSecFrames = 0;

                PushOneHzSample(p1Hz, hr1Hz, ftp, profile);
            }
            else if (_ring10Count == 0)
            {
                // Immediate feedback during the very first second of the ride
                Power3sWatts = safePower;
                Power10sWatts = safePower;
                NormalizedPowerWatts = safePower;
                IntensityFactor = safePower / ftp;
            }
        }

        private void PushOneHzSample(float power1Hz, float hr1Hz, float ftp, CyclistProfileData profile)
        {
            // 1. Update 10-second ring buffer (gives exact 3s and 10s rolling power)
            if (_ring10Count == Rolling10Capacity)
            {
                _ring10Sum -= _ring10Power[_ring10Head];
            }
            else
            {
                _ring10Count++;
            }
            _ring10Power[_ring10Head] = power1Hz;
            _ring10Sum += power1Hz;
            int latest10Idx = _ring10Head;
            _ring10Head = (_ring10Head + 1) % Rolling10Capacity;

            Power10sWatts = _ring10Count > 0 ? (float)(_ring10Sum / _ring10Count) : power1Hz;

            // Compute 3-second average from last min(3, _ring10Count) slots
            int n3 = Math.Min(3, _ring10Count);
            float sum3 = 0.0f;
            for (int k = 0; k < n3; k++)
            {
                int idx = (latest10Idx - k + Rolling10Capacity) % Rolling10Capacity;
                sum3 += _ring10Power[idx];
            }
            Power3sWatts = n3 > 0 ? (sum3 / n3) : power1Hz;

            // 2. Update 30-second rolling buffer for incremental Normalized Power (NP)
            if (_ring30Count == Rolling30Capacity)
            {
                _ring30Sum -= _ring30Power[_ring30Head];
            }
            else
            {
                _ring30Count++;
            }
            _ring30Power[_ring30Head] = power1Hz;
            _ring30Sum += power1Hz;
            _ring30Head = (_ring30Head + 1) % Rolling30Capacity;

            double avg30 = _ring30Sum / _ring30Count;
            double p2 = avg30 * avg30;
            _sumRolling30Pow4 += p2 * p2;
            _rolling30SampleCount++;

            NormalizedPowerWatts = _rolling30SampleCount > 0
                ? (float)Math.Pow(_sumRolling30Pow4 / _rolling30SampleCount, 0.25)
                : AveragePowerWatts;
            IntensityFactor = NormalizedPowerWatts / ftp;
            TrainingStressScore = (float)((_elapsedSeconds * NormalizedPowerWatts * IntensityFactor) / (ftp * 3600.0) * 100.0);

            // 3. Push into 180-second HUD graph buffer
            _graphBuffer[_graphHead] = new PowerGraphPoint
            {
                PowerWatts = power1Hz,
                HeartRateBpm = hr1Hz,
                Zone = profile != null ? profile.GetPowerZone(power1Hz) : PowerZone.Z1_ActiveRecovery
            };
            _graphHead = (_graphHead + 1) % GraphCapacitySeconds;
            if (_graphCount < GraphCapacitySeconds)
            {
                _graphCount++;
            }
        }

        /// <summary>
        /// Computes Mean Maximal Power (Power Curve / MMP) across 5s, 15s, 1m, 5m, 20m, 60m
        /// from 1 Hz recorded power samples in O(N) using prefix sums, and detects FTP upgrades.
        /// </summary>
        public static PowerCurveSummary ComputePowerCurve(IReadOnlyList<float> samples1Hz, CyclistProfileData profile)
        {
            PowerCurveSummary res = default;
            int n = samples1Hz != null ? samples1Hz.Count : 0;
            if (n == 0)
            {
                return res;
            }

            double[] prefix = new double[n + 1];
            for (int i = 0; i < n; i++)
            {
                prefix[i + 1] = prefix[i] + Math.Max(0.0, samples1Hz[i]);
            }

            res.Best5sWatts = ComputeBestWindowAverage(prefix, n, 5);
            res.Best15sWatts = ComputeBestWindowAverage(prefix, n, 15);
            res.Best1mWatts = ComputeBestWindowAverage(prefix, n, 60);
            res.Best5mWatts = ComputeBestWindowAverage(prefix, n, 300);
            res.Best20mWatts = ComputeBestWindowAverage(prefix, n, 1200);
            res.Best60mWatts = ComputeBestWindowAverage(prefix, n, 3600);

            if (profile != null)
            {
                res.IsPr5s = res.Best5sWatts > 1.0f && res.Best5sWatts > profile.Best5sWatts + 0.5f;
                res.IsPr15s = res.Best15sWatts > 1.0f && res.Best15sWatts > profile.Best15sWatts + 0.5f;
                res.IsPr1m = res.Best1mWatts > 1.0f && res.Best1mWatts > profile.Best1mWatts + 0.5f;
                res.IsPr5m = res.Best5mWatts > 1.0f && res.Best5mWatts > profile.Best5mWatts + 0.5f;
                res.IsPr20m = res.Best20mWatts > 1.0f && res.Best20mWatts > profile.Best20mWatts + 0.5f;
                res.IsPr60m = res.Best60mWatts > 1.0f && res.Best60mWatts > profile.Best60mWatts + 0.5f;

                // Automatic FTP increase detection: 20-minute best * 0.95 > current FTP
                float estFtp20 = res.Best20mWatts * 0.95f;
                if (n >= 1200 && estFtp20 > profile.FtpWatts + 1.5f)
                {
                    res.SuggestsFtpUpgrade = true;
                    res.SuggestedFtpWatts = MathF.Round(estFtp20);
                }
            }

            return res;
        }

        private static float ComputeBestWindowAverage(double[] prefix, int n, int windowSeconds)
        {
            if (n < windowSeconds || windowSeconds <= 0)
            {
                return 0.0f;
            }

            double bestSum = 0.0;
            for (int i = windowSeconds; i <= n; i++)
            {
                double sum = prefix[i] - prefix[i - windowSeconds];
                if (sum > bestSum)
                {
                    bestSum = sum;
                }
            }
            return (float)(bestSum / windowSeconds);
        }

        public PostRideSummary BuildPostRideSummary(
            string routeName,
            IReadOnlyList<float> recordedPower1Hz,
            CyclistProfileData profile,
            int xpEarned,
            int dropsEarned)
        {
            RideLoadMetrics load = recordedPower1Hz != null && recordedPower1Hz.Count > 0
                ? TrainingMetricsCalculator.ComputeFrom1HzPower(recordedPower1Hz, profile != null ? profile.FtpWatts : 250.0f)
                : new RideLoadMetrics(AveragePowerWatts, NormalizedPowerWatts, IntensityFactor, TrainingStressScore, TotalWorkKj, (int)_elapsedSeconds);

            PostRideSummary summary = new PostRideSummary
            {
                RouteName = routeName ?? "Parcours VELO",
                DurationSeconds = Math.Max((int)Math.Round(_elapsedSeconds), load.DurationSeconds),
                DistanceKm = TotalDistanceKm,
                ElevationGainMeters = TotalElevationGainMeters,
                AvgSpeedKmh = AverageSpeedKmh,
                MaxSpeedKmh = MaxSpeedKmh,
                AvgPowerWatts = load.AveragePowerWatts > 0.1f ? load.AveragePowerWatts : AveragePowerWatts,
                MaxPowerWatts = MaxPowerWatts,
                NormalizedPowerWatts = load.NormalizedPowerWatts > 0.1f ? load.NormalizedPowerWatts : NormalizedPowerWatts,
                IntensityFactor = load.IntensityFactor > 0.001f ? load.IntensityFactor : IntensityFactor,
                Tss = load.TrainingStressScore > 0.01f ? load.TrainingStressScore : TrainingStressScore,
                TotalWorkKj = load.TotalWorkKj > 0.01f ? load.TotalWorkKj : TotalWorkKj,
                EstimatedCaloriesKcal = load.TotalWorkKj > 0.01f ? load.TotalWorkKj : EstimatedCaloriesKcal,
                AvgHeartRateBpm = AverageHeartRateBpm,
                MaxHeartRateBpm = MaxHeartRateBpm,
                XpEarned = xpEarned,
                DropsEarned = dropsEarned,
                PowerCurve = ComputePowerCurve(recordedPower1Hz, profile)
            };

            Array.Copy(_powerZoneSeconds, summary.PowerZoneSeconds, 7);
            Array.Copy(_hrZoneSeconds, summary.HeartRateZoneSeconds, 5);
            return summary;
        }
    }
}
