using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Headless simulation container managing double-buffered NativeArrays of RiderSimState
    /// and orchestrating the Burst job chain: Sort -> Drafting -> LateralSteering -> 60Hz Physics.
    /// Must be disposed on shutdown to guarantee zero NativeArray leaks.
    /// </summary>
    public sealed class SimulationWorld : ISimulationReadView, IDisposable
    {
        private readonly FixedStepRunner _stepRunner;
        private readonly Action<double> _cachedStepAction;
        private readonly int _capacity;

        private NativeArray<RiderSimState> _previousStates;
        private NativeArray<RiderSimState> _currentStates;
        private NativeArray<RiderPhysicsParams> _riderParams;
        private NativeArray<RiderInputState> _riderInputs;
        private NativeArray<RoadSample> _roadSamples;
        private NativeArray<RiderSortEntry> _sortedEntries;
        private NativeArray<float> _draftFactors;
        private NativeArray<float> _lateralOffsets;

        private EnvironmentSample _environment = EnvironmentSample.Calm;
        private int _activeRiderCount;
        private double _trackLengthMeters;
        private double _simulationTime;
        private bool _disposed;

        public int Capacity => _capacity;
        public int ActiveRiderCount => _activeRiderCount;
        public double TrackLengthMeters => _trackLengthMeters;
        public float InterpolationAlpha => _stepRunner.Alpha;
        public ulong TickCount => _stepRunner.TickCount;
        public NativeArray<RiderSimState>.ReadOnly PreviousStates => _previousStates.AsReadOnly();
        public NativeArray<RiderSimState>.ReadOnly CurrentStates => _currentStates.AsReadOnly();

        public SimulationWorld(int capacity, double trackLengthMeters = 1000.0)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _capacity = capacity;
            _trackLengthMeters = trackLengthMeters;
            _previousStates = new NativeArray<RiderSimState>(capacity, Allocator.Persistent);
            _currentStates = new NativeArray<RiderSimState>(capacity, Allocator.Persistent);
            _riderParams = new NativeArray<RiderPhysicsParams>(capacity, Allocator.Persistent);
            _riderInputs = new NativeArray<RiderInputState>(capacity, Allocator.Persistent);
            _roadSamples = new NativeArray<RoadSample>(capacity, Allocator.Persistent);
            _sortedEntries = new NativeArray<RiderSortEntry>(capacity, Allocator.Persistent);
            _draftFactors = new NativeArray<float>(capacity, Allocator.Persistent);
            _lateralOffsets = new NativeArray<float>(capacity, Allocator.Persistent);

            _stepRunner = new FixedStepRunner();
            // Cache delegate once at construction to guarantee 0 B GC Alloc per frame
            _cachedStepAction = StepSingleFixedTick;
        }

        public void SetEnvironment(EnvironmentSample env)
        {
            ThrowIfDisposed();
            _environment = env;
        }

        public void SetActiveRiderCount(int count)
        {
            ThrowIfDisposed();
            _activeRiderCount = math.clamp(count, 0, _capacity);
        }

        public void SetRiderState(int index, RiderSimState state)
        {
            ThrowIfDisposed();
            _previousStates[index] = state;
            _currentStates[index] = state;
            _draftFactors[index] = state.DraftFactor;
            _lateralOffsets[index] = state.LateralOffsetD;
        }

        public void SetRiderParams(int index, RiderPhysicsParams parameters)
        {
            ThrowIfDisposed();
            _riderParams[index] = parameters;
        }

        public void SetRiderInput(int index, RiderInputState input)
        {
            ThrowIfDisposed();
            _riderInputs[index] = input;
        }

        public void SetRoadSample(int index, RoadSample sample)
        {
            ThrowIfDisposed();
            _roadSamples[index] = sample;
        }

        public void SetUniformRoadSample(RoadSample sample)
        {
            ThrowIfDisposed();
            for (int i = 0; i < _activeRiderCount; i++)
            {
                _roadSamples[i] = sample;
            }
        }

        /// <summary>
        /// Initializes a deterministic peloton of riders running full 60 Hz physics,
        /// drafting, and lateral overtaking (used in Sandbox and stress benchmarks).
        /// </summary>
        public void InitializeSandboxPeloton(int riderCount, float roadHalfWidth = 3.5f)
        {
            ThrowIfDisposed();

            int count = math.clamp(riderCount, 0, _capacity);
            _activeRiderCount = count;
            _simulationTime = 0.0;
            _stepRunner.Reset();

            RoadSample defaultRoad = RoadSample.FlatAsphalt;
            defaultRoad.RoadWidthMeters = roadHalfWidth * 2.0f;

            for (int i = 0; i < count; i++)
            {
                int lane = i % 4;
                float lateral = -roadHalfWidth * 0.6f + lane * (roadHalfWidth * 0.4f);
                // Pack riders into realistic peloton groups (~2.5 m spacing)
                double initialS = (i * 2.8) % math.max(10.0, _trackLengthMeters);
                float cruisePower = 200.0f + (i % 6) * 22.0f;
                float initialSpeed = 10.0f + (i % 5) * 0.35f;

                RiderSimState state = new RiderSimState
                {
                    RiderId = (uint)(i + 1),
                    S = initialS,
                    LateralOffsetD = lateral,
                    SpeedMps = initialSpeed,
                    PowerWatts = cruisePower,
                    CadenceRpm = 88.0f,
                    Grade = 0.0f,
                    DraftFactor = 0.0f,
                    LeanAngleRad = 0.0f,
                    PostureFlags = RiderPostureFlags.None
                };

                RiderPhysicsParams riderParams = RiderPhysicsParams.Default;
                riderParams.RiderMassKg = 68.0f + (i % 5) * 4.0f;
                riderParams.PreferredLaneD = 0.8f + (lane - 1.5f) * 0.65f;

                _previousStates[i] = state;
                _currentStates[i] = state;
                _riderParams[i] = riderParams;
                _riderInputs[i] = new RiderInputState { PowerWatts = cruisePower, CadenceRpm = 88.0f };
                _roadSamples[i] = defaultRoad;
                _draftFactors[i] = 0.0f;
                _lateralOffsets[i] = lateral;
            }
        }

        public int UpdateFrame(double frameDeltaSeconds)
        {
            ThrowIfDisposed();
            return _stepRunner.Advance(frameDeltaSeconds, _cachedStepAction);
        }

        public void StepSingleFixedTick(double dt)
        {
            ThrowIfDisposed();
            if (_activeRiderCount <= 0)
            {
                return;
            }

            // Copy current into previous before scheduling the next deterministic tick
            NativeArray<RiderSimState>.Copy(_currentStates, _previousStates, _activeRiderCount);
            _simulationTime += dt;

            // 1. Sort riders along curvilinear coordinate S
            BuildSortedRiderIndicesJob sortJob = new BuildSortedRiderIndicesJob
            {
                ActiveCount = _activeRiderCount,
                States = _previousStates,
                SortedEntries = _sortedEntries
            };
            JobHandle sortHandle = sortJob.Schedule();

            // 2. Spatial drafting cone & peloton blob effect (depends on sort)
            DraftingSpatialJob draftJob = new DraftingSpatialJob
            {
                ActiveCount = _activeRiderCount,
                TrackLengthMeters = _trackLengthMeters,
                Dt = (float)dt,
                States = _previousStates,
                Params = _riderParams,
                SortedEntries = _sortedEntries,
                NextDraftFactors = _draftFactors
            };
            JobHandle draftHandle = draftJob.Schedule(_activeRiderCount, 16, sortHandle);

            // 3. Automatic lateral steering & collision-free overtaking (depends on sort, parallel with drafting)
            LateralSteeringJob steeringJob = new LateralSteeringJob
            {
                ActiveCount = _activeRiderCount,
                TrackLengthMeters = _trackLengthMeters,
                Dt = (float)dt,
                States = _previousStates,
                Params = _riderParams,
                RoadSamples = _roadSamples,
                SortedEntries = _sortedEntries,
                NextLateralOffsets = _lateralOffsets
            };
            JobHandle steeringHandle = steeringJob.Schedule(_activeRiderCount, 16, sortHandle);

            JobHandle spatialDone = JobHandle.CombineDependencies(draftHandle, steeringHandle);

            // 4. 60 Hz deterministic physics integration (depends on drafting & steering)
            RiderPhysicsStepJob physicsJob = new RiderPhysicsStepJob
            {
                Dt = dt,
                TrackLengthMeters = _trackLengthMeters,
                Environment = _environment,
                PreviousStates = _previousStates,
                Params = _riderParams,
                Inputs = _riderInputs,
                RoadSamples = _roadSamples,
                DraftFactors = _draftFactors,
                LateralOffsets = _lateralOffsets,
                NextStates = _currentStates
            };
            JobHandle physicsHandle = physicsJob.Schedule(_activeRiderCount, 16, spatialDone);
            physicsHandle.Complete();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_previousStates.IsCreated) _previousStates.Dispose();
            if (_currentStates.IsCreated) _currentStates.Dispose();
            if (_riderParams.IsCreated) _riderParams.Dispose();
            if (_riderInputs.IsCreated) _riderInputs.Dispose();
            if (_roadSamples.IsCreated) _roadSamples.Dispose();
            if (_sortedEntries.IsCreated) _sortedEntries.Dispose();
            if (_draftFactors.IsCreated) _draftFactors.Dispose();
            if (_lateralOffsets.IsCreated) _lateralOffsets.Dispose();

            _disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SimulationWorld));
            }
        }
    }
}
