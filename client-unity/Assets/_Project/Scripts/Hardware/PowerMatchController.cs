using System;

namespace Velo.Hardware
{
    /// <summary>
    /// Filtered PI Power Match controller driving a smart trainer in ERG mode so that
    /// an external Cycling Power Service (CPS) meter matches the exact workout target power.
    /// Features: 3-second rolling average filter, anti-windup clamp, and +/-15 W/s slew-rate cap.
    /// Zero-GC in Update/Tick.
    /// </summary>
    public sealed class PowerMatchController
    {
        private const int RollingWindowSize = 12; // 3 seconds at 4 Hz
        private const float MaxOffsetWatts = 80.0f;
        private const float MaxSlewRateWattsPerSec = 15.0f;

        private readonly float[] _errorRing = new float[RollingWindowSize];
        private int _ringIndex;
        private int _ringCount;

        private float _integralOffset;
        private float _currentAdjustedCommand;
        private bool _initialized;

        public float ProportionalGain { get; set; } = 0.35f;
        public float IntegralGain { get; set; } = 0.25f;
        public float CurrentOffsetWatts => _integralOffset;

        public void Reset()
        {
            _ringIndex = 0;
            _ringCount = 0;
            _integralOffset = 0.0f;
            _currentAdjustedCommand = 0.0f;
            _initialized = false;
        }

        /// <summary>
        /// Computes the adjusted ERG power command to send to the smart trainer.
        /// </summary>
        public float ComputeAdjustedTrainerTarget(
            float workoutTargetWatts,
            float externalPowerMeterWatts,
            float trainerPowerWatts,
            float dtSeconds)
        {
            if (dtSeconds <= 0.0f || workoutTargetWatts <= 0.0f)
            {
                return Math.Max(0.0f, workoutTargetWatts);
            }

            // Positive error means external power meter reads lower than target -> increase trainer ERG setpoint
            float rawError = workoutTargetWatts - externalPowerMeterWatts;
            _errorRing[_ringIndex] = rawError;
            _ringIndex = (_ringIndex + 1) % RollingWindowSize;
            if (_ringCount < RollingWindowSize)
            {
                _ringCount++;
            }

            float avgError = 0.0f;
            for (int i = 0; i < _ringCount; i++)
            {
                avgError += _errorRing[i];
            }
            avgError /= _ringCount;

            // Integrate steady-state bias between trainer and external power meter with anti-windup
            _integralOffset = Math.Clamp(
                _integralOffset + avgError * IntegralGain * dtSeconds,
                -MaxOffsetWatts,
                MaxOffsetWatts);

            float desiredCommand = Math.Max(
                0.0f,
                workoutTargetWatts + _integralOffset + avgError * ProportionalGain);

            if (!_initialized)
            {
                _currentAdjustedCommand = desiredCommand;
                _initialized = true;
                return _currentAdjustedCommand;
            }

            // Slew-rate limit (+/- 15 W/s) to prevent sudden resistance spikes on the pedals
            float maxDelta = MaxSlewRateWattsPerSec * dtSeconds;
            float delta = Math.Clamp(desiredCommand - _currentAdjustedCommand, -maxDelta, maxDelta);
            _currentAdjustedCommand = Math.Max(0.0f, _currentAdjustedCommand + delta);
            return _currentAdjustedCommand;
        }
    }
}
