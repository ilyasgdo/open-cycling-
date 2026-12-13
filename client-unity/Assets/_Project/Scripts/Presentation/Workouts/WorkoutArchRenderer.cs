using System;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Simulation.Workouts;
using Velo.Presentation.Assets;
using Velo.Procedural;

namespace Velo.Presentation.Workouts
{
    /// <summary>
    /// Places and tints the 3D luminous interval arch (AssetId.Arch_Interval via IAssetCatalog)
    /// dynamically along the track spline so the rider crosses it right as the interval ends.
    /// Zero-GC in Update via MaterialPropertyBlock.
    /// </summary>
    public sealed class WorkoutArchRenderer : IDisposable
    {
        private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorPropId = Shader.PropertyToID("_Color");

        private readonly Transform _parent;
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();

        private GameObject _archInstance;
        private MeshRenderer _archRenderer;
        private PowerZone _lastAppliedZone;
        private float _smoothedSpeedMps = 9.0f;
        private bool _disposed;

        public bool IsArchVisible => _archInstance != null && _archInstance.activeSelf;
        public double LastArchS { get; private set; }

        public WorkoutArchRenderer(Transform parent)
        {
            _parent = parent;
        }

        public void RebuildForActiveTheme(IAssetCatalog catalog)
        {
            if (_archInstance != null)
            {
                UnityEngine.Object.Destroy(_archInstance);
                _archInstance = null;
                _archRenderer = null;
            }

            GameObject prefab = catalog != null ? catalog.GetPrefab(AssetId.Arch_Interval) : null;
            if (prefab == null) return;

            _archInstance = UnityEngine.Object.Instantiate(prefab, _parent);
            _archInstance.name = "Workout_Interval_Arch";
            _archRenderer = _archInstance.GetComponentInChildren<MeshRenderer>();
            _archInstance.SetActive(false);
            _lastAppliedZone = 0;
        }

        /// <summary>
        /// Dynamically updates arch world pose and zone color with 0 B GC Alloc.
        /// </summary>
        public void Sync(in WorkoutStepOutput workoutState, in RiderSimState localRider, ITrackEvaluator track, float dt)
        {
            if (_archInstance == null || track == null) return;

            if (!workoutState.IsActive || workoutState.BlockRemainingSeconds > 90.0f)
            {
                if (_archInstance.activeSelf) _archInstance.SetActive(false);
                return;
            }

            if (!_archInstance.activeSelf) _archInstance.SetActive(true);

            // Smooth speed so the arch glides naturally without jittering back and forth
            float targetSpeed = math.max(3.5f, localRider.SpeedMps);
            _smoothedSpeedMps = math.lerp(_smoothedSpeedMps, targetSpeed, math.saturate(dt * 2.0f));

            double distAhead = math.max(1.5, _smoothedSpeedMps * (double)workoutState.BlockRemainingSeconds);
            double archS = localRider.S + distAhead;
            if (track.TrackLengthMeters > 0.0)
            {
                archS %= track.TrackLengthMeters;
            }
            LastArchS = archS;

            track.EvaluatePose(archS, 0.0f, out float3 pos, out float3 fwd, out float3 up);
            Transform t = _archInstance.transform;
            t.position = new Vector3(pos.x, pos.y + 2.25f, pos.z);
            Vector3 f = new Vector3(fwd.x, 0.0f, fwd.z);
            if (f.sqrMagnitude > 1e-5f)
            {
                t.rotation = Quaternion.LookRotation(f, Vector3.up);
            }

            if (_archRenderer != null && workoutState.NextBlockZone != _lastAppliedZone)
            {
                _lastAppliedZone = workoutState.NextBlockZone;
                Color zoneColor = GetZoneColor(workoutState.NextBlockZone);
                _archRenderer.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorPropId, zoneColor);
                _mpb.SetColor(ColorPropId, zoneColor);
                _archRenderer.SetPropertyBlock(_mpb);
            }
        }

        public static Color GetZoneColor(PowerZone zone)
        {
            switch (zone)
            {
                case PowerZone.Z1_ActiveRecovery: return new Color(0.62f, 0.65f, 0.70f, 1.0f); // Grey
                case PowerZone.Z2_Endurance: return new Color(0.18f, 0.58f, 0.96f, 1.0f);      // Blue
                case PowerZone.Z3_Tempo: return new Color(0.18f, 0.80f, 0.42f, 1.0f);          // Green
                case PowerZone.Z4_LactateThreshold: return new Color(0.98f, 0.82f, 0.14f, 1.0f); // Yellow
                case PowerZone.Z5_VO2Max: return new Color(0.98f, 0.46f, 0.14f, 1.0f);         // Orange
                case PowerZone.Z6_AnaerobicCapacity:
                case PowerZone.Z7_Neuromuscular:
                default: return new Color(0.92f, 0.18f, 0.22f, 1.0f);                          // Red
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_archInstance != null)
            {
                UnityEngine.Object.Destroy(_archInstance);
                _archInstance = null;
            }
            _disposed = true;
        }
    }
}
