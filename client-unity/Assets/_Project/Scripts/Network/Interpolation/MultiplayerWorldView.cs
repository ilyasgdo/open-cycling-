using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Velo.Network.Protocol;
using Velo.Network.Reconciliation;

namespace Velo.Network.Interpolation
{
    /// <summary>
    /// Zero-GC multiplayer world view combining local 60 Hz prediction + authoritative reconciliation
    /// and Burst-interpolated remote AoI neighbors (Hermite spline + adaptive jitter buffer).
    ///
    /// Implements `ISimulationReadView` directly so `RiderVisualPool.SyncFromSimulation(...)` binds
    /// and unbinds avatars automatically as riders enter/leave the AoI with 0 B GC Alloc.
    /// </summary>
    public sealed class MultiplayerWorldView : ISimulationReadView, IDisposable
    {
        public const double DefaultRenderDelaySeconds = 0.220; // Adaptive 200-250 ms jitter buffer delay
        public const double DefaultMaxExtrapolationSeconds = 0.400;
        public const double DefaultFadeOutSeconds = 0.500;
        public const double RemoteEvictTimeoutSeconds = 1.500;

        private readonly int _maxRemoteRiders;
        private readonly double _trackLengthMeters;
        private readonly WorldSnapshotBuffer _dequeueScratch = new WorldSnapshotBuffer();

        private NativeArray<RemoteRiderJitterTrack> _remoteTracks;
        private NativeArray<RiderSimState> _interpolatedRemoteStates;
        private NativeArray<float> _remoteFadeAlphas;

        // Exposed ISimulationReadView arrays (index 0 = local rider, indices 1..ActiveRemoteCount = visible neighbors)
        private NativeArray<RiderSimState> _previousStates;
        private NativeArray<RiderSimState> _currentStates;

        private LocalRiderReconciler _reconciler;
        private RiderSimState _localState;
        private int _activeRemoteCount;
        private double _localClockSec;
        private double _estimatedServerClockOffsetSec;
        private bool _hasServerClockSync;
        private double _renderDelaySec = DefaultRenderDelaySeconds;
        private bool _disposed;

        public int ActiveRiderCount => (_localState.RiderId != 0 ? 1 : 0) + _activeRemoteCount;
        public int ActiveRemoteCount => _activeRemoteCount;
        public double TrackLengthMeters => _trackLengthMeters;
        public float InterpolationAlpha => 1.0f; // Hermite job evaluates exact render time each frame
        public ulong TickCount { get; private set; }
        public double RenderDelaySeconds => _renderDelaySec;
        public NativeArray<RiderSimState>.ReadOnly PreviousStates => _previousStates.AsReadOnly();
        public NativeArray<RiderSimState>.ReadOnly CurrentStates => _currentStates.AsReadOnly();
        public NativeArray<float>.ReadOnly RemoteFadeAlphas => _remoteFadeAlphas.AsReadOnly();
        public LocalRiderReconciler Reconciler => _reconciler;
        public RiderSimState LocalState => _localState;

        public MultiplayerWorldView(
            uint localRiderId,
            double trackLengthMeters,
            int maxRemoteRiders = VeloProtocolV1.MaxNeighborsPerSnapshot)
        {
            _maxRemoteRiders = math.clamp(maxRemoteRiders, 1, VeloProtocolV1.MaxNeighborsPerSnapshot);
            _trackLengthMeters = math.max(100.0, trackLengthMeters);

            _remoteTracks = new NativeArray<RemoteRiderJitterTrack>(_maxRemoteRiders, Allocator.Persistent);
            _interpolatedRemoteStates = new NativeArray<RiderSimState>(_maxRemoteRiders, Allocator.Persistent);
            _remoteFadeAlphas = new NativeArray<float>(_maxRemoteRiders, Allocator.Persistent);

            int totalSlots = _maxRemoteRiders + 1;
            _previousStates = new NativeArray<RiderSimState>(totalSlots, Allocator.Persistent);
            _currentStates = new NativeArray<RiderSimState>(totalSlots, Allocator.Persistent);

            _localState = new RiderSimState
            {
                RiderId = localRiderId,
                S = 0.0,
                LateralOffsetD = 0.0f,
                SpeedMps = 0.0f
            };
        }

        public void SetLocalPredictedState(in RiderSimState predictedState)
        {
            _localState = predictedState;
        }

        /// <summary>
        /// Polls all available snapshots from `transport`, updates local reconciliation and remote
        /// jitter buffers, and dispatches the Burst cubic Hermite interpolation job.
        /// Guaranteed 0 B GC Alloc per frame.
        /// </summary>
        public void UpdateFrame(IMultiplayerTransport transport, double frameDeltaSeconds)
        {
            if (_disposed)
            {
                return;
            }

            if (frameDeltaSeconds > 0.0)
            {
                _localClockSec += frameDeltaSeconds;
                TickCount++;
            }

            // 1. Drain all queued snapshots from transport without heap allocation
            if (transport != null)
            {
                while (transport.TryDequeueSnapshot(_dequeueScratch))
                {
                    IngestSnapshot(_dequeueScratch, transport.EstimatedRttSeconds);
                }
            }

            // 2. Apply smooth local reconciliation slice for this frame
            double localS = _localState.S;
            _reconciler.ApplyFrameCorrection(ref localS, frameDeltaSeconds, _trackLengthMeters);
            _localState.S = localS;

            // 3. Evict remote riders that exited AoI or disconnected beyond timeout
            EvictStaleRemoteTracks();

            // 4. Evaluate Burst cubic Hermite spline for all active remote tracks
            double renderServerTimeSec = _hasServerClockSync
                ? (_localClockSec + _estimatedServerClockOffsetSec - _renderDelaySec)
                : 0.0;

            if (_activeRemoteCount > 0)
            {
                RemoteRiderInterpolationJob job = new RemoteRiderInterpolationJob
                {
                    RenderServerTimeSec = renderServerTimeSec,
                    CurrentLocalTimeSec = _localClockSec,
                    TrackLengthMeters = _trackLengthMeters,
                    MaxExtrapolationSec = DefaultMaxExtrapolationSeconds,
                    FadeOutDurationSec = DefaultFadeOutSeconds,
                    Tracks = _remoteTracks,
                    OutputStates = _interpolatedRemoteStates,
                    OutputFadeAlphas = _remoteFadeAlphas
                };
                JobHandle handle = job.Schedule(_activeRemoteCount, 16);
                handle.Complete();
            }

            // 5. Publish unified ISimulationReadView arrays for RiderVisualPool (slot 0 = local, 1..N = remotes)
            int totalVisible = ActiveRiderCount;
            if (totalVisible > 0)
            {
                NativeArray<RiderSimState>.Copy(_currentStates, _previousStates, totalVisible);
            }

            int writeIdx = 0;
            if (_localState.RiderId != 0)
            {
                _currentStates[writeIdx] = _localState;
                _previousStates[writeIdx] = _localState;
                writeIdx++;
            }

            for (int i = 0; i < _activeRemoteCount; i++)
            {
                RiderSimState st = _interpolatedRemoteStates[i];
                _currentStates[writeIdx] = st;
                _previousStates[writeIdx] = st;
                writeIdx++;
            }
        }

        /// <summary>
        /// Directly ingests a decoded snapshot (also handy for unit tests). Guaranteed 0 B GC Alloc.
        /// </summary>
        public void IngestSnapshot(WorldSnapshotBuffer snapshot, double estimatedRttSec)
        {
            if (snapshot == null)
            {
                return;
            }

            double serverTimeSec = snapshot.ServerTimeMs * 0.001;
            double targetOffset = serverTimeSec - _localClockSec;
            if (!_hasServerClockSync)
            {
                _estimatedServerClockOffsetSec = targetOffset;
                _hasServerClockSync = true;
            }
            else
            {
                // Gentle NTP-like clock offset smoothing to absorb jitter without causing render-time jumps
                _estimatedServerClockOffsetSec += (targetOffset - _estimatedServerClockOffsetSec) * 0.1;
            }

            // Adaptive render delay: 200..250 ms based on RTT
            _renderDelaySec = math.clamp(0.200 + estimatedRttSec * 0.35, 0.200, 0.260);

            // Reconcile local rider against authoritative state
            if (_localState.RiderId == 0 || snapshot.LocalState.RiderId == _localState.RiderId)
            {
                _localState.RiderId = snapshot.LocalState.RiderId;
                double localS = _localState.S;
                _reconciler.OnAuthoritativeSnapshot(
                    ref localS,
                    snapshot.LocalState.SMeters,
                    snapshot.LocalState.SpeedMps,
                    estimatedRttSec * 0.5,
                    _trackLengthMeters);
                _localState.S = localS;
            }

            // Push neighbor samples into jitter tracks (O(N) linear scan for N <= 100, zero allocations)
            int neighborCount = math.min(snapshot.NeighborCount, _maxRemoteRiders);
            for (int i = 0; i < neighborCount; i++)
            {
                CompactRiderState neighbor = snapshot.Neighbors[i];
                if (neighbor.RiderId == 0 || neighbor.RiderId == _localState.RiderId)
                {
                    continue;
                }

                int slotIdx = FindOrAllocateTrack(neighbor.RiderId);
                if (slotIdx < 0)
                {
                    continue;
                }

                RemoteRiderJitterTrack track = _remoteTracks[slotIdx];
                RemoteSnapshotSample sample = new RemoteSnapshotSample
                {
                    ServerTimeSec = serverTimeSec,
                    S = neighbor.SMeters,
                    D = neighbor.DMeters,
                    SpeedMps = neighbor.SpeedMps,
                    PowerWatts = neighbor.PowerWatts,
                    CadenceRpm = neighbor.CadenceRpm,
                    PostureFlags = neighbor.PostureFlags,
                    Valid = 1
                };
                track.PushSample(in sample, _localClockSec);
                _remoteTracks[slotIdx] = track;
            }
        }

        public bool TryGetInterpolatedRemoteState(uint riderId, out RiderSimState state, out float fadeAlpha)
        {
            for (int i = 0; i < _activeRemoteCount; i++)
            {
                if (_remoteTracks[i].RiderId == riderId)
                {
                    state = _interpolatedRemoteStates[i];
                    fadeAlpha = _remoteFadeAlphas[i];
                    return true;
                }
            }

            state = default;
            fadeAlpha = 0.0f;
            return false;
        }

        private int FindOrAllocateTrack(uint riderId)
        {
            for (int i = 0; i < _activeRemoteCount; i++)
            {
                if (_remoteTracks[i].RiderId == riderId)
                {
                    return i;
                }
            }

            if (_activeRemoteCount >= _maxRemoteRiders)
            {
                return -1;
            }

            int idx = _activeRemoteCount++;
            RemoteRiderJitterTrack track = default;
            track.Reset(riderId);
            _remoteTracks[idx] = track;
            return idx;
        }

        private void EvictStaleRemoteTracks()
        {
            int i = 0;
            while (i < _activeRemoteCount)
            {
                RemoteRiderJitterTrack track = _remoteTracks[i];
                if ((_localClockSec - track.LastUpdateLocalTimeSec) > RemoteEvictTimeoutSeconds)
                {
                    int last = _activeRemoteCount - 1;
                    if (i != last)
                    {
                        _remoteTracks[i] = _remoteTracks[last];
                        _interpolatedRemoteStates[i] = _interpolatedRemoteStates[last];
                        _remoteFadeAlphas[i] = _remoteFadeAlphas[last];
                    }
                    _remoteTracks[last] = default;
                    _interpolatedRemoteStates[last] = default;
                    _remoteFadeAlphas[last] = 0.0f;
                    _activeRemoteCount--;
                    continue;
                }
                i++;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_remoteTracks.IsCreated) _remoteTracks.Dispose();
            if (_interpolatedRemoteStates.IsCreated) _interpolatedRemoteStates.Dispose();
            if (_remoteFadeAlphas.IsCreated) _remoteFadeAlphas.Dispose();
            if (_previousStates.IsCreated) _previousStates.Dispose();
            if (_currentStates.IsCreated) _currentStates.Dispose();
            _disposed = true;
        }
    }
}
