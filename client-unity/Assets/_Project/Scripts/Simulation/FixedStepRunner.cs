using System;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Deterministic fixed-step accumulator (60 Hz) decoupled from variable frame rate.
    /// Presentation layers consume Alpha in [0, 1] to interpolate between previous and current states.
    /// </summary>
    public sealed class FixedStepRunner
    {
        public const double FixedDt = PhysicsConstantsData.FixedDt;
        public const int DefaultMaxSubstepsPerFrame = 8;

        private readonly int _maxSubstepsPerFrame;
        private double _accumulator;
        private ulong _tickCount;

        public double Accumulator => _accumulator;
        public ulong TickCount => _tickCount;
        public float Alpha => (float)(_accumulator / FixedDt);

        public FixedStepRunner(int maxSubstepsPerFrame = DefaultMaxSubstepsPerFrame)
        {
            _maxSubstepsPerFrame = maxSubstepsPerFrame > 0 ? maxSubstepsPerFrame : DefaultMaxSubstepsPerFrame;
        }

        public void Reset()
        {
            _accumulator = 0.0;
            _tickCount = 0;
        }

        /// <summary>
        /// Advances the fixed simulation loop with a non-allocating step callback.
        /// Returns the number of fixed steps executed this frame.
        /// </summary>
        public int Advance(double frameDeltaSeconds, Action<double> stepCallback)
        {
            if (frameDeltaSeconds <= 0.0 || stepCallback == null)
            {
                return 0;
            }

            double clampedDelta = frameDeltaSeconds > 0.25 ? 0.25 : frameDeltaSeconds;
            _accumulator += clampedDelta;

            int steps = 0;
            while (_accumulator >= FixedDt && steps < _maxSubstepsPerFrame)
            {
                stepCallback(FixedDt);
                _accumulator -= FixedDt;
                _tickCount++;
                steps++;
            }

            if (steps == _maxSubstepsPerFrame && _accumulator >= FixedDt)
            {
                // Avoid spiral of death while keeping accumulator bounded in [0, FixedDt)
                _accumulator %= FixedDt;
            }

            return steps;
        }
    }
}
