using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Velo.Presentation.Assets;
using Velo.Procedural;

namespace Velo.Presentation.Pooling
{
    /// <summary>
    /// Pre-warmed, zero-GC object pool for nearby rider avatars (default 100 slots).
    /// Supports full visual rebuild on theme swap without affecting simulation state.
    /// </summary>
    public sealed class RiderVisualPool : IDisposable
    {
        private readonly Transform _poolRoot;
        private readonly int _capacity;
        private readonly RiderVisualObserver[] _slots;
        private bool _isWarmed;
        private bool _disposed;

        public int Capacity => _capacity;
        public int ActiveCount { get; private set; }

        public RiderVisualPool(Transform poolRoot, int capacity = 100)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _poolRoot = poolRoot;
            _capacity = capacity;
            _slots = new RiderVisualObserver[capacity];
        }

        /// <summary>
        /// Pre-warms all avatar instances from the active theme catalog (AssetId.Avatar_Rider).
        /// Must be called during loading / theme swap, never inside Update().
        /// </summary>
        public void RebuildForActiveTheme(IAssetCatalog catalog)
        {
            ClearInstances();

            GameObject prefab = catalog != null ? catalog.GetPrefab(AssetId.Avatar_Rider) : null;
            if (prefab == null)
            {
                Debug.LogWarning("[RiderVisualPool] Active theme does not provide AssetId.Avatar_Rider prefab.");
                return;
            }

            for (int i = 0; i < _capacity; i++)
            {
                GameObject instance = UnityEngine.Object.Instantiate(prefab, _poolRoot);
                RiderVisualObserver observer = instance.GetComponent<RiderVisualObserver>();
                if (observer == null)
                {
                    observer = instance.AddComponent<RiderVisualObserver>();
                }

                instance.SetActive(false);
                _slots[i] = observer;
            }

            _isWarmed = true;
            ActiveCount = 0;
        }

        /// <summary>
        /// Synchronizes all pooled visual observers from the read-only simulation snapshot.
        /// Guaranteed 0 B GC Alloc per call.
        /// </summary>
        public void SyncFromSimulation(ISimulationReadView simulation, ITrackEvaluator track)
        {
            if (!_isWarmed || simulation == null || track == null)
            {
                return;
            }

            NativeArray<RiderSimState>.ReadOnly prevStates = simulation.PreviousStates;
            NativeArray<RiderSimState>.ReadOnly currStates = simulation.CurrentStates;
            int simCount = simulation.ActiveRiderCount;
            int visibleCount = simCount < _capacity ? simCount : _capacity;
            float alpha = math.saturate(simulation.InterpolationAlpha);
            double trackLen = simulation.TrackLengthMeters;

            for (int i = 0; i < visibleCount; i++)
            {
                RiderVisualObserver observer = _slots[i];
                if (observer == null)
                {
                    continue;
                }

                RiderSimState prev = prevStates[i];
                RiderSimState curr = currStates[i];

                if (!observer.IsActiveInPool || observer.BoundRiderId != curr.RiderId)
                {
                    observer.Bind(curr.RiderId);
                }

                double interpolatedS = InterpolateCircularS(prev.S, curr.S, alpha, trackLen);
                float interpolatedD = math.lerp(prev.LateralOffsetD, curr.LateralOffsetD, alpha);

                track.EvaluatePose(interpolatedS, interpolatedD, out float3 pos, out float3 fwd, out float3 up);
                observer.ApplyPose(in pos, in fwd, in up, in curr);
            }

            // Return unused slots to idle pool
            for (int i = visibleCount; i < _capacity; i++)
            {
                RiderVisualObserver observer = _slots[i];
                if (observer != null && observer.IsActiveInPool)
                {
                    observer.Unbind();
                }
            }

            ActiveCount = visibleCount;
        }

        /// <summary>
        /// Refreshes custom jersey &amp; bike frame colors on the active local cyclist avatar immediately.
        /// </summary>
        public void RefreshLocalRiderCustomization(uint localRiderId = 1u)
        {
            for (int i = 0; i < _capacity; i++)
            {
                RiderVisualObserver obs = _slots[i];
                if (obs != null && obs.IsActiveInPool && obs.BoundRiderId == localRiderId)
                {
                    obs.ApplyTeamAndCustomColors(localRiderId);
                }
            }
        }

        public void ClearInstances()
        {
            for (int i = 0; i < _capacity; i++)
            {
                if (_slots[i] != null)
                {
                    UnityEngine.Object.Destroy(_slots[i].gameObject);
                    _slots[i] = null;
                }
            }

            _isWarmed = false;
            ActiveCount = 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            ClearInstances();
            _disposed = true;
        }

        private static double InterpolateCircularS(double prevS, double currS, float alpha, double trackLength)
        {
            double delta = currS - prevS;
            if (trackLength > 0.0)
            {
                double half = trackLength * 0.5;
                if (delta < -half)
                {
                    delta += trackLength;
                }
                else if (delta > half)
                {
                    delta -= trackLength;
                }

                double result = prevS + delta * alpha;
                result %= trackLength;
                if (result < 0.0)
                {
                    result += trackLength;
                }
                return result;
            }

            return prevS + delta * alpha;
        }
    }
}
