using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Network.Interpolation
{
    /// <summary>
    /// Single timestamped snapshot point stored inside a remote rider's circular jitter buffer.
    /// </summary>
    public struct RemoteSnapshotSample
    {
        public double ServerTimeSec;
        public double S;
        public float D;
        public float SpeedMps;
        public ushort PowerWatts;
        public byte CadenceRpm;
        public byte PostureFlags;
        public byte Valid;
    }

    /// <summary>
    /// Fixed 6-slot circular jitter buffer per remote rider (100% blittable & Burst-safe without unsafe code).
    /// </summary>
    public struct RemoteRiderJitterTrack
    {
        public const int SlotCount = 6;

        public uint RiderId;
        public int Count;
        public int WriteCursor;
        public double LastUpdateLocalTimeSec;

        public RemoteSnapshotSample S0;
        public RemoteSnapshotSample S1;
        public RemoteSnapshotSample S2;
        public RemoteSnapshotSample S3;
        public RemoteSnapshotSample S4;
        public RemoteSnapshotSample S5;

        public void Reset(uint riderId)
        {
            RiderId = riderId;
            Count = 0;
            WriteCursor = 0;
            LastUpdateLocalTimeSec = 0.0;
            S0 = default;
            S1 = default;
            S2 = default;
            S3 = default;
            S4 = default;
            S5 = default;
        }

        public void PushSample(in RemoteSnapshotSample sample, double localTimeSec)
        {
            // Ignore out-of-order older packets so jitter never moves a rider backwards in time
            if (Count > 0)
            {
                int latestSlot = (WriteCursor + SlotCount - 1) % SlotCount;
                RemoteSnapshotSample latest = GetSlot(latestSlot);
                if (sample.ServerTimeSec <= latest.ServerTimeSec)
                {
                    return;
                }
            }

            SetSlot(WriteCursor, in sample);
            WriteCursor = (WriteCursor + 1) % SlotCount;
            if (Count < SlotCount)
            {
                Count++;
            }
            LastUpdateLocalTimeSec = localTimeSec;
        }

        public RemoteSnapshotSample GetChronological(int indexFromOldest)
        {
            int oldestSlot = (WriteCursor + SlotCount - Count) % SlotCount;
            int actualSlot = (oldestSlot + indexFromOldest) % SlotCount;
            return GetSlot(actualSlot);
        }

        private RemoteSnapshotSample GetSlot(int index)
        {
            switch (index)
            {
                case 0: return S0;
                case 1: return S1;
                case 2: return S2;
                case 3: return S3;
                case 4: return S4;
                default: return S5;
            }
        }

        private void SetSlot(int index, in RemoteSnapshotSample sample)
        {
            switch (index)
            {
                case 0: S0 = sample; break;
                case 1: S1 = sample; break;
                case 2: S2 = sample; break;
                case 3: S3 = sample; break;
                case 4: S4 = sample; break;
                default: S5 = sample; break;
            }
        }
    }

    /// <summary>
    /// Burst-compiled cubic Hermite spline interpolator over the remote rider jitter buffer.
    ///
    /// Given bracketing snapshots (t0, s0, v0) and (t1, s1, v1) with dt = t1 - t0 and u = (t - t0) / dt:
    ///   s(u) = h00(u)*s0 + h10(u)*(v0*dt) + h01(u)*s1 + h11(u)*(v1*dt)
    ///   v(u) = (dh00*s0 + dh10*(v0*dt) + dh01*s1 + dh11*(v1*dt)) / dt
    ///
    /// Guarantees C1 continuity in position and velocity from 4-5 Hz snapshots, bounded
    /// extrapolation (< 0.4 s) during packet loss, and smooth fade-out on prolonged disconnect.
    /// </summary>
    [BurstCompile]
    public struct RemoteRiderInterpolationJob : IJobParallelFor
    {
        public double RenderServerTimeSec;
        public double CurrentLocalTimeSec;
        public double TrackLengthMeters;
        public double MaxExtrapolationSec;
        public double FadeOutDurationSec;

        [ReadOnly] public NativeArray<RemoteRiderJitterTrack> Tracks;
        public NativeArray<RiderSimState> OutputStates;
        public NativeArray<float> OutputFadeAlphas;

        public void Execute(int index)
        {
            RemoteRiderJitterTrack track = Tracks[index];
            if (track.RiderId == 0 || track.Count <= 0)
            {
                OutputStates[index] = default;
                OutputFadeAlphas[index] = 0.0f;
                return;
            }

            if (track.Count == 1)
            {
                RemoteSnapshotSample only = track.GetChronological(0);
                double dt = math.clamp(RenderServerTimeSec - only.ServerTimeSec, 0.0, MaxExtrapolationSec);
                double s = WrapS(only.S + only.SpeedMps * dt, TrackLengthMeters);
                OutputStates[index] = BuildState(track.RiderId, s, only.D, only.SpeedMps, only.PowerWatts, only.CadenceRpm, only.PostureFlags);
                OutputFadeAlphas[index] = ComputeFadeAlpha(CurrentLocalTimeSec - track.LastUpdateLocalTimeSec, MaxExtrapolationSec, FadeOutDurationSec);
                return;
            }

            RemoteSnapshotSample oldest = track.GetChronological(0);
            RemoteSnapshotSample newest = track.GetChronological(track.Count - 1);

            if (RenderServerTimeSec <= oldest.ServerTimeSec)
            {
                OutputStates[index] = BuildState(track.RiderId, oldest.S, oldest.D, oldest.SpeedMps, oldest.PowerWatts, oldest.CadenceRpm, oldest.PostureFlags);
                OutputFadeAlphas[index] = 1.0f;
                return;
            }

            // Bounded extrapolation when packet loss delays newest snapshot
            if (RenderServerTimeSec >= newest.ServerTimeSec)
            {
                double overtime = RenderServerTimeSec - newest.ServerTimeSec;
                double clampedExtrap = math.min(overtime, MaxExtrapolationSec);
                // Smooth velocity damping if extrapolating beyond 0.25 s
                double damp = overtime > 0.25 ? math.max(0.2, 1.0 - (overtime - 0.25) * 2.0) : 1.0;
                double s = WrapS(newest.S + newest.SpeedMps * damp * clampedExtrap, TrackLengthMeters);
                float v = (float)(newest.SpeedMps * damp);

                OutputStates[index] = BuildState(track.RiderId, s, newest.D, v, newest.PowerWatts, newest.CadenceRpm, newest.PostureFlags);
                OutputFadeAlphas[index] = ComputeFadeAlpha(overtime, MaxExtrapolationSec, FadeOutDurationSec);
                return;
            }

            // Locate bracketing interval [a, b] containing RenderServerTimeSec
            RemoteSnapshotSample a = oldest;
            RemoteSnapshotSample b = newest;
            for (int i = 0; i < track.Count - 1; i++)
            {
                RemoteSnapshotSample cur = track.GetChronological(i);
                RemoteSnapshotSample nxt = track.GetChronological(i + 1);
                if (RenderServerTimeSec >= cur.ServerTimeSec && RenderServerTimeSec <= nxt.ServerTimeSec)
                {
                    a = cur;
                    b = nxt;
                    break;
                }
            }

            double span = math.max(1e-4, b.ServerTimeSec - a.ServerTimeSec);
            double u = math.clamp((RenderServerTimeSec - a.ServerTimeSec) / span, 0.0, 1.0);
            double u2 = u * u;
            double u3 = u2 * u;

            // Unwrap b.S relative to a.S across circular track seam
            double deltaS = SignedCircularDelta(a.S, b.S, TrackLengthMeters);
            double s0 = 0.0;
            double s1 = deltaS;
            double m0 = a.SpeedMps * span;
            double m1 = b.SpeedMps * span;

            // Cubic Hermite basis functions
            double h00 = 2.0 * u3 - 3.0 * u2 + 1.0;
            double h10 = u3 - 2.0 * u2 + u;
            double h01 = -2.0 * u3 + 3.0 * u2;
            double h11 = u3 - u2;

            double localOffsetS = h00 * s0 + h10 * m0 + h01 * s1 + h11 * m1;
            double evalS = WrapS(a.S + localOffsetS, TrackLengthMeters);

            // Analytic C1 derivative of Hermite spline for smooth speed continuity
            double dh00 = 6.0 * u2 - 6.0 * u;
            double dh10 = 3.0 * u2 - 4.0 * u + 1.0;
            double dh01 = -6.0 * u2 + 6.0 * u;
            double dh11 = 3.0 * u2 - 2.0 * u;
            double evalSpeed = math.max(0.0, (dh00 * s0 + dh10 * m0 + dh01 * s1 + dh11 * m1) / span);

            // Smooth cubic lateral interpolation (smoothstep)
            float uFloat = (float)u;
            float smoothU = uFloat * uFloat * (3.0f - 2.0f * uFloat);
            float evalD = math.lerp(a.D, b.D, smoothU);
            ushort evalPower = (ushort)math.round(math.lerp(a.PowerWatts, b.PowerWatts, uFloat));
            byte evalCadence = (byte)math.round(math.lerp(a.CadenceRpm, b.CadenceRpm, uFloat));

            OutputStates[index] = BuildState(
                track.RiderId,
                evalS,
                evalD,
                (float)evalSpeed,
                evalPower,
                evalCadence,
                b.PostureFlags);
            OutputFadeAlphas[index] = 1.0f;
        }

        private static RiderSimState BuildState(
            uint riderId,
            double s,
            float d,
            float speedMps,
            ushort powerWatts,
            byte cadenceRpm,
            byte postureFlags)
        {
            return new RiderSimState
            {
                RiderId = riderId,
                S = s,
                LateralOffsetD = d,
                SpeedMps = speedMps,
                PowerWatts = powerWatts,
                CadenceRpm = cadenceRpm,
                Grade = 0.0f,
                DraftFactor = (postureFlags & (byte)RiderPostureFlags.Drafting) != 0 ? 0.25f : 0.0f,
                LeanAngleRad = 0.0f,
                PostureFlags = (RiderPostureFlags)(postureFlags & 0x0F)
            };
        }

        private static float ComputeFadeAlpha(double overtimeSec, double maxExtrapSec, double fadeDurationSec)
        {
            if (overtimeSec <= maxExtrapSec)
            {
                return 1.0f;
            }
            if (fadeDurationSec <= 1e-4)
            {
                return 0.0f;
            }
            return (float)math.saturate(1.0 - (overtimeSec - maxExtrapSec) / fadeDurationSec);
        }

        private static double WrapS(double s, double trackLength)
        {
            if (trackLength <= 0.0)
            {
                return s;
            }
            double w = s % trackLength;
            if (w < 0.0)
            {
                w += trackLength;
            }
            return w;
        }

        private static double SignedCircularDelta(double fromS, double toS, double trackLength)
        {
            double delta = toS - fromS;
            if (trackLength > 0.0)
            {
                double half = trackLength * 0.5;
                if (delta > half) delta -= trackLength;
                else if (delta < -half) delta += trackLength;
            }
            return delta;
        }
    }
}
