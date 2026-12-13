using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    public struct RiderSortEntry
    {
        public double S;
        public int RiderIndex;
    }

    public struct RiderSortEntryComparer : IComparer<RiderSortEntry>
    {
        public int Compare(RiderSortEntry x, RiderSortEntry y)
        {
            if (x.S < y.S) return -1;
            if (x.S > y.S) return 1;
            return x.RiderIndex.CompareTo(y.RiderIndex);
        }
    }

    /// <summary>
    /// Burst-compiled single-threaded sort of active riders by curvilinear coordinate S.
    /// Enables fast spatial window queries for both DraftingSpatialJob and LateralSteeringJob.
    /// </summary>
    [BurstCompile]
    public struct BuildSortedRiderIndicesJob : IJob
    {
        public int ActiveCount;
        [ReadOnly] public NativeArray<RiderSimState> States;
        public NativeArray<RiderSortEntry> SortedEntries;

        public void Execute()
        {
            for (int i = 0; i < ActiveCount; i++)
            {
                SortedEntries[i] = new RiderSortEntry
                {
                    S = States[i].S,
                    RiderIndex = i
                };
            }

            if (ActiveCount > 1)
            {
                SortedEntries.GetSubArray(0, ActiveCount).Sort(new RiderSortEntryComparer());
            }
        }
    }

    /// <summary>
    /// Spatial drafting cone & peloton blob-effect job (Unity Jobs + Burst, Zero-GC).
    /// Scans only riders located [0.5 m, 15.0 m] ahead and within +/-1.5 m laterally.
    /// </summary>
    [BurstCompile]
    public struct DraftingSpatialJob : IJobParallelFor
    {
        public int ActiveCount;
        public double TrackLengthMeters;
        public float Dt;

        [ReadOnly] public NativeArray<RiderSimState> States;
        [ReadOnly] public NativeArray<RiderPhysicsParams> Params;
        [ReadOnly] public NativeArray<RiderSortEntry> SortedEntries;
        [WriteOnly] public NativeArray<float> NextDraftFactors;

        public void Execute(int index)
        {
            RiderSimState self = States[index];
            RiderPhysicsParams selfParams = Params[index];

            float rawDraft = 0.0f;

            if (selfParams.IsTimeTrial == 0 && self.SpeedMps >= PhysicsConstantsData.DraftMinSpeedMps && ActiveCount > 1)
            {
                double minDist = PhysicsConstantsData.DraftMinDistanceM;
                double maxDist = PhysicsConstantsData.DraftMaxDistanceM;

                int startSortedIdx = FindFirstIndexAtOrAfter(SortedEntries, ActiveCount, self.S);
                float remainingDrag = 1.0f;

                // Scan forward in circular sorted order until deltaS exceeds maxDist
                for (int offset = 0; offset < ActiveCount; offset++)
                {
                    int sortedIdx = startSortedIdx + offset;
                    if (sortedIdx >= ActiveCount)
                    {
                        sortedIdx -= ActiveCount;
                    }

                    RiderSortEntry candidate = SortedEntries[sortedIdx];
                    if (candidate.RiderIndex == index)
                    {
                        continue;
                    }

                    double deltaS = ComputeForwardDeltaS(self.S, candidate.S, TrackLengthMeters);
                    if (deltaS < minDist)
                    {
                        continue;
                    }

                    if (deltaS > maxDist)
                    {
                        break;
                    }

                    RiderSimState other = States[candidate.RiderIndex];
                    float deltaD = math.abs(other.LateralOffsetD - self.LateralOffsetD);

                    // Cone widens slightly from 1.1 m near the wheel to 1.5 m at 15 m
                    float distNorm = (float)((deltaS - minDist) / (maxDist - minDist));
                    float maxLateralAtDist = math.lerp(1.1f, PhysicsConstantsData.DraftMaxLateralOffsetM, distNorm);

                    if (deltaD > maxLateralAtDist)
                    {
                        continue;
                    }

                    float longitudinalFactor = EvaluateLongitudinalCurve((float)deltaS);
                    float lateralNorm = deltaD / maxLateralAtDist;
                    float cosLat = math.cos(lateralNorm * (math.PI * 0.5f));
                    float lateralFactor = cosLat * cosLat;

                    float singleEffect = PhysicsConstantsData.DraftSingleRiderMaxReduction * longitudinalFactor * lateralFactor;
                    // Sub-additive peloton cumulation (blob effect)
                    remainingDrag *= (1.0f - singleEffect);
                }

                rawDraft = math.min(1.0f - remainingDrag, PhysicsConstantsData.DraftPelotonMaxReduction);
            }

            // Smooth draft factor to avoid abrupt jumps on speed and HUD
            float alpha = 1.0f - math.exp(-Dt / PhysicsConstantsData.DraftSmoothingTauSeconds);
            NextDraftFactors[index] = math.lerp(self.DraftFactor, rawDraft, math.saturate(alpha));
        }

        private static float EvaluateLongitudinalCurve(float deltaS)
        {
            // Smooth ramp-up from 0.5 m to 1.0 m, peak plateau [1.0 m, 2.5 m], smooth decay to 0 at 15 m
            if (deltaS < 1.0f)
            {
                return math.saturate((deltaS - 0.5f) / 0.5f);
            }

            if (deltaS <= 2.5f)
            {
                return 1.0f;
            }

            float t = math.saturate((deltaS - 2.5f) / (PhysicsConstantsData.DraftMaxDistanceM - 2.5f));
            // Smooth convex falloff realistic for slipstream dissipation
            float inv = 1.0f - t;
            return inv * inv;
        }

        internal static double ComputeForwardDeltaS(double fromS, double toS, double trackLength)
        {
            double delta = toS - fromS;
            if (delta < 0.0 && trackLength > 0.0)
            {
                delta += trackLength;
            }
            return delta;
        }

        internal static int FindFirstIndexAtOrAfter(NativeArray<RiderSortEntry> sorted, int count, double targetS)
        {
            int low = 0;
            int high = count;
            while (low < high)
            {
                int mid = (low + high) >> 1;
                if (sorted[mid].S < targetS)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low < count ? low : 0;
        }
    }
}
