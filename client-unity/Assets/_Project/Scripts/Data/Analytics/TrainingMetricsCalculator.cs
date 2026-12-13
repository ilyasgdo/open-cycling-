using System;
using System.Collections.Generic;
using System.IO;

namespace Velo.Core.Data.Analytics
{
    public readonly struct RideLoadMetrics
    {
        public readonly float AveragePowerWatts;
        public readonly float NormalizedPowerWatts;
        public readonly float IntensityFactor;
        public readonly float TrainingStressScore;
        public readonly float TotalWorkKj;
        public readonly int DurationSeconds;

        public RideLoadMetrics(float avgW, float npW, float intensityFactor, float tss, float kj, int durationSec)
        {
            AveragePowerWatts = avgW;
            NormalizedPowerWatts = npW;
            IntensityFactor = intensityFactor;
            TrainingStressScore = tss;
            TotalWorkKj = kj;
            DurationSeconds = durationSec;
        }
    }

    public readonly struct FitnessCurvePoint
    {
        public readonly int DayIndex;
        public readonly float DailyTss;
        public readonly float CtlFitness; // 42-day EMA
        public readonly float AtlFatigue; // 7-day EMA
        public readonly float TsbForm;    // CTL - ATL

        public FitnessCurvePoint(int dayIndex, float dailyTss, float ctl, float atl, float tsb)
        {
            DayIndex = dayIndex;
            DailyTss = dailyTss;
            CtlFitness = ctl;
            AtlFatigue = atl;
            TsbForm = tsb;
        }
    }

    /// <summary>
    /// Coggan physiological training load engine:
    /// Normalized Power (30s rolling 4th-power), Intensity Factor (IF), TSS, kJ, and PMC curve (CTL/ATL/TSB).
    /// </summary>
    public static class TrainingMetricsCalculator
    {
        private const int RollingWindow30Sec = 30;
        private const double CtlTimeConstantDays = 42.0;
        private const double AtlTimeConstantDays = 7.0;

        /// <summary>
        /// Computes NP, IF, TSS, average power, and work (kJ) from 1 Hz power samples.
        /// </summary>
        public static RideLoadMetrics ComputeFrom1HzPower(IReadOnlyList<float> powerSamples1Hz, float ftpWatts)
        {
            int n = powerSamples1Hz != null ? powerSamples1Hz.Count : 0;
            if (n == 0)
            {
                return default;
            }

            double sumP = 0.0;
            double rollingSum = 0.0;
            double sumRollingPow4 = 0.0;
            int rollingSamples = 0;

            for (int i = 0; i < n; i++)
            {
                double p = Math.Max(0.0, powerSamples1Hz[i]);
                sumP += p;
                rollingSum += p;

                if (i >= RollingWindow30Sec)
                {
                    rollingSum -= Math.Max(0.0, powerSamples1Hz[i - RollingWindow30Sec]);
                }

                int windowCount = i + 1 < RollingWindow30Sec ? (i + 1) : RollingWindow30Sec;
                if (windowCount == RollingWindow30Sec || n < RollingWindow30Sec)
                {
                    double avg30 = rollingSum / windowCount;
                    double p2 = avg30 * avg30;
                    sumRollingPow4 += p2 * p2;
                    rollingSamples++;
                }
            }

            float avgPower = (float)(sumP / n);
            float np = rollingSamples > 0 ? (float)Math.Pow(sumRollingPow4 / rollingSamples, 0.25) : avgPower;
            float safeFtp = Math.Max(50.0f, ftpWatts);
            float intensityFactor = np / safeFtp;
            float tss = (float)((n * np * intensityFactor) / (safeFtp * 3600.0) * 100.0);
            float totalKj = (float)(sumP / 1000.0);

            return new RideLoadMetrics(avgPower, np, intensityFactor, tss, totalKj, n);
        }

        /// <summary>
        /// Computes multi-week Performance Management Chart (CTL 42d, ATL 7d, TSB = CTL - ATL).
        /// </summary>
        public static List<FitnessCurvePoint> ComputeFitnessCurve(
            IReadOnlyList<float> dailyTssHistory,
            float initialCtl = 0.0f,
            float initialAtl = 0.0f)
        {
            int days = dailyTssHistory != null ? dailyTssHistory.Count : 0;
            List<FitnessCurvePoint> curve = new List<FitnessCurvePoint>(days);

            double ctl = initialCtl;
            double atl = initialAtl;
            double ctlAlpha = 1.0 - Math.Exp(-1.0 / CtlTimeConstantDays);
            double atlAlpha = 1.0 - Math.Exp(-1.0 / AtlTimeConstantDays);

            for (int d = 0; d < days; d++)
            {
                double tss = Math.Max(0.0, dailyTssHistory[d]);
                ctl += (tss - ctl) * ctlAlpha;
                atl += (tss - atl) * atlAlpha;
                double tsb = ctl - atl;
                curve.Add(new FitnessCurvePoint(d, (float)tss, (float)ctl, (float)atl, (float)tsb));
            }

            return curve;
        }
    }

    [Serializable]
    public sealed class ScheduledWorkoutEntry
    {
        public string IsoDate; // YYYY-MM-DD
        public string WorkoutName;
        public string WorkoutFilePath;
        public float PlannedTss;
        public bool IsCompleted;
        public float CompletedTss;
    }

    [Serializable]
    public sealed class TrainingCalendarData
    {
        public int SchemaVersion = 1;
        public List<ScheduledWorkoutEntry> Entries = new List<ScheduledWorkoutEntry>();
    }
}
