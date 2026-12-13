using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Parallel Burst job advancing all active riders by one deterministic 60 Hz physics step
    /// using the pre-computed drafting factors and lateral offsets.
    /// </summary>
    [BurstCompile]
    public struct RiderPhysicsStepJob : IJobParallelFor
    {
        public double Dt;
        public double TrackLengthMeters;
        public EnvironmentSample Environment;

        [ReadOnly] public NativeArray<RiderSimState> PreviousStates;
        [ReadOnly] public NativeArray<RiderPhysicsParams> Params;
        [ReadOnly] public NativeArray<RiderInputState> Inputs;
        [ReadOnly] public NativeArray<RoadSample> RoadSamples;
        [ReadOnly] public NativeArray<float> DraftFactors;
        [ReadOnly] public NativeArray<float> LateralOffsets;

        [WriteOnly] public NativeArray<RiderSimState> NextStates;

        public void Execute(int index)
        {
            RiderSimState state = PreviousStates[index];
            state.DraftFactor = DraftFactors[index];
            state.LateralOffsetD = LateralOffsets[index];

            RiderPhysicsParams riderParams = Params[index];
            RiderInputState input = Inputs[index];
            RoadSample road = RoadSamples[index];

            CyclistPhysicsSolver.Step(
                ref state,
                in riderParams,
                in input,
                in road,
                in Environment,
                Dt,
                TrackLengthMeters);

            NextStates[index] = state;
        }
    }
}
