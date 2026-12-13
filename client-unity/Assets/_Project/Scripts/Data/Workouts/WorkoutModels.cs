using System;
using System.Collections.Generic;

namespace Velo.Core.Data.Workouts
{
    public enum WorkoutBlockType : byte
    {
        Warmup = 0,
        Cooldown = 1,
        SteadyState = 2,
        Ramp = 3,
        FreeRide = 4
    }

    public enum BlockStarAward : byte
    {
        None = 0,
        Half = 1,
        Full = 2
    }

    [Serializable]
    public sealed class WorkoutTextEvent
    {
        public float TimeOffsetSeconds;
        public string Message = string.Empty;
        public float DurationSeconds = 8.0f;
    }

    [Serializable]
    public sealed class WorkoutBlock
    {
        public WorkoutBlockType Type = WorkoutBlockType.SteadyState;
        public float DurationSeconds = 60.0f;
        public float StartPowerRatio = 0.65f;  // Fraction of FTP (or Watts if IsAbsoluteWatts == true)
        public float EndPowerRatio = 0.65f;
        public bool IsAbsoluteWatts;
        public int TargetCadenceRpm;           // 0 = no cadence target
        public List<WorkoutTextEvent> TextEvents = new List<WorkoutTextEvent>();

        public bool IsFreeRide => Type == WorkoutBlockType.FreeRide;

        public float EvaluateTargetPowerWatts(float elapsedInBlockSeconds, float ftpWatts, float biasFraction)
        {
            if (IsFreeRide) return 0.0f;

            float t = DurationSeconds > 0.001f ? Math.Clamp(elapsedInBlockSeconds / DurationSeconds, 0.0f, 1.0f) : 0.0f;
            float baseVal = StartPowerRatio + (EndPowerRatio - StartPowerRatio) * t;
            float rawWatts = IsAbsoluteWatts ? baseVal : baseVal * ftpWatts;
            float biased = rawWatts * (1.0f + Math.Clamp(biasFraction, -0.10f, 0.10f));
            return MathF.Round(Math.Max(0.0f, biased));
        }

        public float ComputeAverageFtpRatio(float ftpWatts)
        {
            if (IsFreeRide) return 0.65f;
            float avgVal = 0.5f * (StartPowerRatio + EndPowerRatio);
            if (IsAbsoluteWatts)
            {
                return ftpWatts > 1.0f ? avgVal / ftpWatts : 0.65f;
            }
            return avgVal;
        }
    }

    [Serializable]
    public sealed class WorkoutDefinition
    {
        public string Name = "Untitled Workout";
        public string Author = "VELO";
        public string Description = string.Empty;
        public string Category = "General";
        public List<WorkoutBlock> Blocks = new List<WorkoutBlock>();

        public float TotalDurationSeconds
        {
            get
            {
                float total = 0.0f;
                for (int i = 0; i < Blocks.Count; i++)
                {
                    total += Math.Max(0.0f, Blocks[i].DurationSeconds);
                }
                return total;
            }
        }

        public float ComputeEstimatedIf(float ftpWatts)
        {
            float totalSec = TotalDurationSeconds;
            if (totalSec <= 0.0f) return 0.0f;

            double sumPow4 = 0.0;
            for (int i = 0; i < Blocks.Count; i++)
            {
                float dur = Math.Max(0.0f, Blocks[i].DurationSeconds);
                double ratio = Blocks[i].ComputeAverageFtpRatio(ftpWatts);
                sumPow4 += dur * ratio * ratio * ratio * ratio;
            }
            return (float)Math.Pow(sumPow4 / totalSec, 0.25);
        }

        public float ComputeEstimatedTss(float ftpWatts)
        {
            float totalSec = TotalDurationSeconds;
            if (totalSec <= 0.0f) return 0.0f;
            float intensityFactor = ComputeEstimatedIf(ftpWatts);
            return (totalSec * intensityFactor * intensityFactor / 3600.0f) * 100.0f;
        }
    }

    /// <summary>
    /// Built-in FTP evaluation protocols (Ramp Test &amp; 20-Minute FTP Test) [V1].
    /// </summary>
    public static class FtpTestFactory
    {
        public static WorkoutDefinition CreateRampTest(float startWatts = 100.0f, float stepWatts = 20.0f, int stepCount = 22)
        {
            WorkoutDefinition w = new WorkoutDefinition
            {
                Name = "VELO Ramp FTP Test",
                Author = "VELO",
                Category = "FTP Test",
                Description = "5 min warmup followed by +20 W steps every minute until exhaustion. FTP = 75% of best 1-min power."
            };

            w.Blocks.Add(new WorkoutBlock
            {
                Type = WorkoutBlockType.Warmup,
                DurationSeconds = 300.0f,
                StartPowerRatio = 0.45f,
                EndPowerRatio = 0.60f,
                IsAbsoluteWatts = false
            });

            for (int i = 0; i < stepCount; i++)
            {
                float stepPower = startWatts + i * stepWatts;
                w.Blocks.Add(new WorkoutBlock
                {
                    Type = WorkoutBlockType.SteadyState,
                    DurationSeconds = 60.0f,
                    StartPowerRatio = stepPower,
                    EndPowerRatio = stepPower,
                    IsAbsoluteWatts = true
                });
            }

            w.Blocks.Add(new WorkoutBlock
            {
                Type = WorkoutBlockType.Cooldown,
                DurationSeconds = 300.0f,
                StartPowerRatio = 0.50f,
                EndPowerRatio = 0.35f,
                IsAbsoluteWatts = false
            });

            return w;
        }

        public static WorkoutDefinition CreateTwentyMinuteFtpTest()
        {
            WorkoutDefinition w = new WorkoutDefinition
            {
                Name = "VELO 20-Min FTP Test",
                Author = "VELO",
                Category = "FTP Test",
                Description = "Standard Allen & Coggan 20-minute FTP test. FTP = 95% of 20-min FreeRide average power."
            };

            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.Warmup, DurationSeconds = 600f, StartPowerRatio = 0.45f, EndPowerRatio = 0.65f });
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.SteadyState, DurationSeconds = 300f, StartPowerRatio = 1.10f, EndPowerRatio = 1.10f });
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.SteadyState, DurationSeconds = 600f, StartPowerRatio = 0.50f, EndPowerRatio = 0.50f });
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.FreeRide, DurationSeconds = 1200f });
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.Cooldown, DurationSeconds = 600f, StartPowerRatio = 0.50f, EndPowerRatio = 0.35f });
            return w;
        }

        public static float ComputeRampTestFtp(float bestOneMinuteAvgWatts)
        {
            return MathF.Round(Math.Max(0.0f, bestOneMinuteAvgWatts * 0.75f));
        }

        public static float ComputeTwentyMinuteTestFtp(float twentyMinuteAvgWatts)
        {
            return MathF.Round(Math.Max(0.0f, twentyMinuteAvgWatts * 0.95f));
        }
    }
}
