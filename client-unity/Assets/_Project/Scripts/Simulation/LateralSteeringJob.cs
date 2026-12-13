using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Automatic lateral road positioning job (Unity Jobs + Burst, Zero-GC):
    /// - Cruises in preferred lane by default
    /// - Slides smoothly into slipstream behind a rider ahead of similar speed
    /// - Shifts cleanly to overtake faster without blocking collisions
    /// - Applies soft lateral spacing to prevent avatar stacking in dense pelotons
    /// </summary>
    [BurstCompile]
    public struct LateralSteeringJob : IJobParallelFor
    {
        public int ActiveCount;
        public double TrackLengthMeters;
        public float Dt;

        [ReadOnly] public NativeArray<RiderSimState> States;
        [ReadOnly] public NativeArray<RiderPhysicsParams> Params;
        [ReadOnly] public NativeArray<RoadSample> RoadSamples;
        [ReadOnly] public NativeArray<RiderSortEntry> SortedEntries;
        [WriteOnly] public NativeArray<float> NextLateralOffsets;

        public void Execute(int index)
        {
            RiderSimState self = States[index];
            RiderPhysicsParams selfParams = Params[index];
            RoadSample road = RoadSamples[index];

            float halfWidth = math.max(2.0f, road.RoadWidthMeters * 0.5f);
            float maxOffset = math.max(0.5f, halfWidth - PhysicsConstantsData.RoadEdgeMarginMeters);

            float targetD = math.clamp(selfParams.PreferredLaneD, -maxOffset, maxOffset);

            if (ActiveCount > 1)
            {
                bool overtaking = false;
                float bestDraftDist = 10.5f;
                float bestDraftLane = targetD;
                bool foundDraftTarget = false;
                float repulsionForce = 0.0f;

                double searchStartS = self.S - 2.5;
                if (searchStartS < 0.0 && TrackLengthMeters > 0.0)
                {
                    searchStartS += TrackLengthMeters;
                }

                int startIdx = DraftingSpatialJob.FindFirstIndexAtOrAfter(SortedEntries, ActiveCount, searchStartS);

                for (int offset = 0; offset < ActiveCount; offset++)
                {
                    int sortedIdx = startIdx + offset;
                    if (sortedIdx >= ActiveCount)
                    {
                        sortedIdx -= ActiveCount;
                    }

                    RiderSortEntry entry = SortedEntries[sortedIdx];
                    if (entry.RiderIndex == index)
                    {
                        continue;
                    }

                    double signedDeltaS = ComputeSignedDeltaS(self.S, entry.S, TrackLengthMeters);
                    if (signedDeltaS < -2.5)
                    {
                        continue;
                    }
                    if (signedDeltaS > 10.5)
                    {
                        break;
                    }

                    RiderSimState other = States[entry.RiderIndex];
                    float deltaD = other.LateralOffsetD - self.LateralOffsetD;
                    float absDeltaD = math.abs(deltaD);

                    // 1. Soft lateral repulsion when side-by-side to avoid visual overlap
                    if (math.abs(signedDeltaS) < 1.8 && absDeltaD < 0.75f)
                    {
                        float pushDir = deltaD >= 0.0f ? -1.0f : 1.0f;
                        if (absDeltaD < 0.05f)
                        {
                            // Deterministic tie-breaker by RiderId
                            pushDir = self.RiderId < other.RiderId ? -1.0f : 1.0f;
                        }
                        float strength = (0.75f - absDeltaD) / 0.75f;
                        repulsionForce += pushDir * strength * 0.9f;
                    }

                    // 2. Clean overtaking when closing faster on a rider immediately ahead
                    if (signedDeltaS >= 0.2 && signedDeltaS <= 3.5 && absDeltaD < 1.05f && self.SpeedMps > other.SpeedMps + 0.5f)
                    {
                        float passLeft = other.LateralOffsetD - 1.35f;
                        float passRight = other.LateralOffsetD + 1.35f;
                        targetD = passLeft >= -maxOffset ? passLeft : math.min(maxOffset, passRight);
                        overtaking = true;
                        break;
                    }

                    // 3. Draft alignment when rider ahead has comparable speed (non-TT)
                    if (!overtaking && selfParams.IsTimeTrial == 0 && signedDeltaS >= 1.5 && signedDeltaS <= 10.0
                        && absDeltaD <= 2.2f && math.abs(self.SpeedMps - other.SpeedMps) <= 0.85f)
                    {
                        if ((float)signedDeltaS < bestDraftDist)
                        {
                            bestDraftDist = (float)signedDeltaS;
                            bestDraftLane = other.LateralOffsetD;
                            foundDraftTarget = true;
                        }
                    }
                }

                if (!overtaking && foundDraftTarget)
                {
                    targetD = bestDraftLane;
                }

                targetD += repulsionForce;
                targetD = math.clamp(targetD, -maxOffset, maxOffset);
            }

            // Smooth lateral movement with bounded lateral speed (no jerky snapping)
            float desiredMove = (targetD - self.LateralOffsetD) * 2.5f;
            float maxDelta = PhysicsConstantsData.LateralMaxSpeedMps * Dt;
            float step = math.clamp(desiredMove * Dt, -maxDelta, maxDelta);
            NextLateralOffsets[index] = math.clamp(self.LateralOffsetD + step, -maxOffset, maxOffset);
        }

        private static double ComputeSignedDeltaS(double fromS, double toS, double trackLength)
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
