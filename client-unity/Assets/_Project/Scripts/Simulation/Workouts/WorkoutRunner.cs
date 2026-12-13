using System;
using Velo.Core.Data;
using Velo.Core.Data.Workouts;

namespace Velo.Core.Simulation.Workouts
{
    public struct WorkoutStepOutput
    {
        public bool IsActive;
        public bool IsPaused;
        public bool IsCompleted;
        public bool UseErgMode;
        public float TargetPowerWatts;
        public int TargetCadenceRpm;
        public int CurrentBlockIndex;
        public int TotalBlockCount;
        public float BlockElapsedSeconds;
        public float BlockRemainingSeconds;
        public float TotalElapsedSeconds;
        public float TotalRemainingSeconds;
        public int BiasPercent;
        public PowerZone CurrentBlockZone;
        public PowerZone NextBlockZone;
        public bool BlockJustCompleted;
        public BlockStarAward LastBlockStar;
        public string ActiveTextMessage;
    }

    /// <summary>
    /// Zero-GC structured workout execution engine:
    /// - Automatic ERG (structured blocks) <-> SIM (FreeRide) control
    /// - Live FTP bias adjustment (+/- 10% in 1% steps)
    /// - Pause, Resume, Skip Block, per-block star scoring, and active TextEvents
    /// </summary>
    public sealed class WorkoutRunner
    {
        public const int MinBiasPercent = -10;
        public const int MaxBiasPercent = 10;
        private const float StarPowerToleranceFraction = 0.08f; // +/- 8%

        private WorkoutDefinition _workout;
        private float _ftpWatts = 250.0f;
        private int _biasPercent;
        private int _blockIndex;
        private float _blockElapsed;
        private float _totalElapsed;
        private float _totalDuration;
        private bool _isRunning;
        private bool _isPaused;
        private bool _isCompleted;

        // Per-block star tracking
        private float _blockTimeInZone;
        private BlockStarAward[] _earnedStars = Array.Empty<BlockStarAward>();
        private BlockStarAward _lastAwardedStar;

        public bool IsActive => _isRunning && !_isCompleted && _workout != null;
        public bool IsCompleted => _isCompleted;
        public bool IsPaused => _isPaused;
        public int BiasPercent => _biasPercent;
        public int EarnedFullStarsCount { get; private set; }
        public float EarnedStarsTotal { get; private set; }

        public void StartWorkout(WorkoutDefinition workout, float riderFtpWatts)
        {
            if (workout == null || workout.Blocks == null || workout.Blocks.Count == 0)
            {
                throw new ArgumentException("WorkoutDefinition must have at least 1 block.", nameof(workout));
            }

            _workout = workout;
            _ftpWatts = Math.Max(50.0f, riderFtpWatts);
            _biasPercent = 0;
            _blockIndex = 0;
            _blockElapsed = 0.0f;
            _totalElapsed = 0.0f;
            _totalDuration = workout.TotalDurationSeconds;
            _blockTimeInZone = 0.0f;
            _lastAwardedStar = BlockStarAward.None;
            EarnedFullStarsCount = 0;
            EarnedStarsTotal = 0.0f;
            _earnedStars = new BlockStarAward[workout.Blocks.Count];
            _isRunning = true;
            _isPaused = false;
            _isCompleted = false;
        }

        public void StopWorkout()
        {
            _isRunning = false;
            _isPaused = false;
        }

        public void Pause() => _isPaused = true;
        public void Resume() => _isPaused = false;

        public void AdjustBiasPercent(int deltaPercent)
        {
            _biasPercent = Math.Clamp(_biasPercent + deltaPercent, MinBiasPercent, MaxBiasPercent);
        }

        public void SetBiasPercent(int biasPercent)
        {
            _biasPercent = Math.Clamp(biasPercent, MinBiasPercent, MaxBiasPercent);
        }

        public void SkipCurrentBlock()
        {
            if (!IsActive) return;
            WorkoutBlock cur = _workout.Blocks[_blockIndex];
            float remaining = Math.Max(0.0f, cur.DurationSeconds - _blockElapsed);
            _totalElapsed += remaining;
            AdvanceToNextBlock(awardStar: false);
        }

        /// <summary>
        /// Advances workout state by dt seconds with 0 B GC Alloc.
        /// </summary>
        public WorkoutStepOutput Tick(float dtSeconds, float actualPowerWatts)
        {
            WorkoutStepOutput output = default;
            if (_workout == null || !_isRunning)
            {
                output.IsCompleted = _isCompleted;
                return output;
            }

            if (_isCompleted)
            {
                output.IsCompleted = true;
                output.TotalBlockCount = _workout.Blocks.Count;
                output.TotalElapsedSeconds = _totalDuration;
                output.BiasPercent = _biasPercent;
                output.LastBlockStar = _lastAwardedStar;
                return output;
            }

            WorkoutBlock current = _workout.Blocks[_blockIndex];
            float biasFrac = _biasPercent * 0.01f;
            float targetW = current.EvaluateTargetPowerWatts(_blockElapsed, _ftpWatts, biasFrac);

            if (!_isPaused && dtSeconds > 0.0f)
            {
                // Track adherence for block star scoring
                if (current.IsFreeRide)
                {
                    if (actualPowerWatts >= 30.0f) _blockTimeInZone += dtSeconds;
                }
                else if (targetW > 0.0f)
                {
                    float tol = Math.Max(12.0f, targetW * StarPowerToleranceFraction);
                    if (Math.Abs(actualPowerWatts - targetW) <= tol)
                    {
                        _blockTimeInZone += dtSeconds;
                    }
                }

                _blockElapsed += dtSeconds;
                _totalElapsed += dtSeconds;

                if (_blockElapsed >= current.DurationSeconds)
                {
                    float overflow = _blockElapsed - current.DurationSeconds;
                    AdvanceToNextBlock(awardStar: true);
                    output.BlockJustCompleted = true;
                    output.LastBlockStar = _lastAwardedStar;
                    if (!_isCompleted)
                    {
                        _blockElapsed = Math.Min(overflow, _workout.Blocks[_blockIndex].DurationSeconds);
                        current = _workout.Blocks[_blockIndex];
                        targetW = current.EvaluateTargetPowerWatts(_blockElapsed, _ftpWatts, biasFrac);
                    }
                }
            }

            if (_isCompleted)
            {
                output.IsCompleted = true;
                output.TotalBlockCount = _workout.Blocks.Count;
                output.TotalElapsedSeconds = _totalDuration;
                output.BiasPercent = _biasPercent;
                output.LastBlockStar = _lastAwardedStar;
                return output;
            }

            output.IsActive = true;
            output.IsPaused = _isPaused;
            output.UseErgMode = !current.IsFreeRide;
            output.TargetPowerWatts = targetW;
            output.TargetCadenceRpm = current.TargetCadenceRpm;
            output.CurrentBlockIndex = _blockIndex;
            output.TotalBlockCount = _workout.Blocks.Count;
            output.BlockElapsedSeconds = _blockElapsed;
            output.BlockRemainingSeconds = Math.Max(0.0f, current.DurationSeconds - _blockElapsed);
            output.TotalElapsedSeconds = _totalElapsed;
            output.TotalRemainingSeconds = Math.Max(0.0f, _totalDuration - _totalElapsed);
            output.BiasPercent = _biasPercent;
            output.CurrentBlockZone = ComputeZoneForRatio(current.ComputeAverageFtpRatio(_ftpWatts));

            int nextIdx = _blockIndex + 1;
            output.NextBlockZone = nextIdx < _workout.Blocks.Count
                ? ComputeZoneForRatio(_workout.Blocks[nextIdx].ComputeAverageFtpRatio(_ftpWatts))
                : PowerZone.Z1_ActiveRecovery;

            output.ActiveTextMessage = FindActiveTextMessage(current, _blockElapsed);
            return output;
        }

        private void AdvanceToNextBlock(bool awardStar)
        {
            if (awardStar)
            {
                WorkoutBlock finished = _workout.Blocks[_blockIndex];
                float adherence = finished.DurationSeconds > 0.01f ? (_blockTimeInZone / finished.DurationSeconds) : 1.0f;
                BlockStarAward star = adherence >= 0.80f
                    ? BlockStarAward.Full
                    : (adherence >= 0.50f ? BlockStarAward.Half : BlockStarAward.None);

                _earnedStars[_blockIndex] = star;
                _lastAwardedStar = star;
                if (star == BlockStarAward.Full)
                {
                    EarnedFullStarsCount++;
                    EarnedStarsTotal += 1.0f;
                }
                else if (star == BlockStarAward.Half)
                {
                    EarnedStarsTotal += 0.5f;
                }
            }
            else
            {
                _lastAwardedStar = BlockStarAward.None;
            }

            _blockIndex++;
            _blockElapsed = 0.0f;
            _blockTimeInZone = 0.0f;

            if (_blockIndex >= _workout.Blocks.Count)
            {
                _isCompleted = true;
            }
        }

        private static PowerZone ComputeZoneForRatio(float ratio)
        {
            if (ratio < 0.55f) return PowerZone.Z1_ActiveRecovery;
            if (ratio < 0.75f) return PowerZone.Z2_Endurance;
            if (ratio < 0.90f) return PowerZone.Z3_Tempo;
            if (ratio < 1.05f) return PowerZone.Z4_LactateThreshold;
            if (ratio < 1.20f) return PowerZone.Z5_VO2Max;
            if (ratio < 1.50f) return PowerZone.Z6_AnaerobicCapacity;
            return PowerZone.Z7_Neuromuscular;
        }

        private static string FindActiveTextMessage(WorkoutBlock block, float blockElapsed)
        {
            if (block.TextEvents == null || block.TextEvents.Count == 0) return null;
            for (int i = 0; i < block.TextEvents.Count; i++)
            {
                WorkoutTextEvent ev = block.TextEvents[i];
                if (blockElapsed >= ev.TimeOffsetSeconds && blockElapsed <= ev.TimeOffsetSeconds + ev.DurationSeconds)
                {
                    return ev.Message;
                }
            }
            return null;
        }
    }
}
