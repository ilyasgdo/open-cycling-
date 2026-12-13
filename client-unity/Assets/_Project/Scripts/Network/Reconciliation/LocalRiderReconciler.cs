using Unity.Mathematics;

namespace Velo.Network.Reconciliation
{
    public enum ReconciliationAction : byte
    {
        Ignored = 0,
        SmoothConverge = 1,
        DirectResync = 2
    }

    /// <summary>
    /// Local prediction reconciliation following Phase 06 spec:
    /// - |delta_s| < 0.2 m  -> ignored (zero visual jitter)
    /// - 0.2 m..5.0 m       -> exponential smooth convergence over ~0.5 s
    /// - |delta_s| > 5.0 m  -> immediate direct resynchronization
    /// Strictly 0 B GC Alloc.
    /// </summary>
    public struct LocalRiderReconciler
    {
        public const double IgnoreThresholdMeters = 0.2;
        public const double SnapThresholdMeters = 5.0;
        public const double SmoothTimeConstantSec = 0.16; // ~95% converged in 0.5 s (3*tau)

        private double _pendingCorrectionMeters;
        public ReconciliationAction LastAction { get; private set; }
        public double LastMeasuredErrorMeters { get; private set; }

        /// <summary>
        /// Evaluates an incoming authoritative server state against the locally predicted `localS`.
        /// Reprojects `serverS` forward by half RTT before computing circular error.
        /// </summary>
        public ReconciliationAction OnAuthoritativeSnapshot(
            ref double localS,
            double serverS,
            double serverSpeedMps,
            double halfRttSeconds,
            double trackLengthMeters)
        {
            double reprojectedServerS = WrapS(serverS + serverSpeedMps * math.max(0.0, halfRttSeconds), trackLengthMeters);
            double error = SignedCircularDelta(localS, reprojectedServerS, trackLengthMeters);
            double absError = math.abs(error);
            LastMeasuredErrorMeters = error;

            if (absError < IgnoreThresholdMeters)
            {
                _pendingCorrectionMeters = 0.0;
                LastAction = ReconciliationAction.Ignored;
                return LastAction;
            }

            if (absError > SnapThresholdMeters)
            {
                localS = reprojectedServerS;
                _pendingCorrectionMeters = 0.0;
                LastAction = ReconciliationAction.DirectResync;
                return LastAction;
            }

            _pendingCorrectionMeters = error;
            LastAction = ReconciliationAction.SmoothConverge;
            return LastAction;
        }

        /// <summary>
        /// Applies a smooth exponential slice of the pending reconciliation offset on each 60 Hz frame.
        /// </summary>
        public void ApplyFrameCorrection(ref double localS, double dtSeconds, double trackLengthMeters)
        {
            if (math.abs(_pendingCorrectionMeters) < 1e-4 || dtSeconds <= 0.0)
            {
                _pendingCorrectionMeters = 0.0;
                return;
            }

            double alpha = 1.0 - math.exp(-dtSeconds / SmoothTimeConstantSec);
            double step = _pendingCorrectionMeters * alpha;
            localS = WrapS(localS + step, trackLengthMeters);
            _pendingCorrectionMeters -= step;
        }

        public static double WrapS(double s, double trackLengthMeters)
        {
            if (trackLengthMeters <= 0.0)
            {
                return s;
            }

            double wrapped = s % trackLengthMeters;
            if (wrapped < 0.0)
            {
                wrapped += trackLengthMeters;
            }
            return wrapped;
        }

        public static double SignedCircularDelta(double fromS, double toS, double trackLengthMeters)
        {
            double delta = toS - fromS;
            if (trackLengthMeters > 0.0)
            {
                double half = trackLengthMeters * 0.5;
                if (delta > half)
                {
                    delta -= trackLengthMeters;
                }
                else if (delta < -half)
                {
                    delta += trackLengthMeters;
                }
            }
            return delta;
        }
    }
}
