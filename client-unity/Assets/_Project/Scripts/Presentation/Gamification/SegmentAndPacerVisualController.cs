using System;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Gamification;
using Velo.Presentation.Assets;
using Velo.Procedural;

namespace Velo.Presentation.Gamification
{
    /// <summary>
    /// Places 3D timed segment arches (`Arch_Sprint`, `Arch_KOM`, `Arch_StartFinish`) purely via
    /// `IAssetCatalog` and applies distinctive jerseys / RoboPacer beacon tints via `MaterialPropertyBlock`
    /// with 0 B GC Alloc during rides and full Theme v1 -> v2 swap compatibility.
    /// </summary>
    public sealed class SegmentAndPacerVisualController : IDisposable
    {
        private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorPropId = Shader.PropertyToID("_Color");

        private static readonly Color GreenSprintColor = new Color(0.12f, 0.82f, 0.32f, 1.0f);
        private static readonly Color PolkaKomColor = new Color(0.95f, 0.18f, 0.25f, 1.0f);
        private static readonly Color YellowLapColor = new Color(0.98f, 0.84f, 0.12f, 1.0f);
        private static readonly Color PacerBeaconColor = new Color(0.15f, 0.85f, 1.00f, 1.0f);
        private static readonly Color DefaultJerseyColor = new Color(0.85f, 0.88f, 0.92f, 1.0f);

        private readonly Transform _archesRoot;
        private readonly GameObject[] _spawnedArches = new GameObject[32];
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private int _spawnedArchCount;
        private bool _disposed;

        public int SpawnedArchCount => _spawnedArchCount;

        public SegmentAndPacerVisualController(Transform archesRoot)
        {
            _archesRoot = archesRoot;
        }

        /// <summary>
        /// Spawns Start/Finish 3D arches for all route segments using the active theme's `IAssetCatalog`.
        /// Call at route load or theme swap, never inside Update().
        /// </summary>
        public void RebuildSegmentArches(
            SegmentDefinition[] segments,
            int segmentCount,
            ITrackEvaluator track,
            IAssetCatalog catalog)
        {
            ClearArches();
            if (segments == null || track == null || catalog == null)
            {
                return;
            }

            int count = math.min(segmentCount, segments.Length);
            for (int i = 0; i < count; i++)
            {
                SegmentDefinition seg = segments[i];
                GameObject prefab = catalog.GetPrefab(seg.ArchAssetId);
                if (prefab == null)
                {
                    continue;
                }

                SpawnArchAt(prefab, track, seg.StartS);
                SpawnArchAt(prefab, track, seg.EndS);
            }
        }

        /// <summary>
        /// Applies a distinctive jersey or RoboPacer beacon color to a rider renderer with 0 B GC Alloc.
        /// </summary>
        public void ApplyJerseyVisual(Renderer targetRenderer, JerseyKind jersey)
        {
            if (targetRenderer == null)
            {
                return;
            }

            Color c = GetColorForJersey(jersey);
            targetRenderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(BaseColorPropId, c);
            _mpb.SetColor(ColorPropId, c);
            targetRenderer.SetPropertyBlock(_mpb);
        }

        public static Color GetColorForJersey(JerseyKind jersey)
        {
            switch (jersey)
            {
                case JerseyKind.GreenSprint: return GreenSprintColor;
                case JerseyKind.PolkaDotKom: return PolkaKomColor;
                case JerseyKind.YellowLap: return YellowLapColor;
                case JerseyKind.RoboPacerBeacon: return PacerBeaconColor;
                default: return DefaultJerseyColor;
            }
        }

        public void ClearArches()
        {
            for (int i = 0; i < _spawnedArchCount; i++)
            {
                if (_spawnedArches[i] != null)
                {
                    UnityEngine.Object.Destroy(_spawnedArches[i]);
                    _spawnedArches[i] = null;
                }
            }
            _spawnedArchCount = 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            ClearArches();
            _disposed = true;
        }

        private void SpawnArchAt(GameObject prefab, ITrackEvaluator track, double s)
        {
            if (_spawnedArchCount >= _spawnedArches.Length)
            {
                return;
            }

            track.EvaluatePose(s, 0.0f, out float3 pos, out float3 fwd, out float3 up);
            Quaternion rot = math.lengthsq(fwd) > 1e-6f
                ? Quaternion.LookRotation(new Vector3(fwd.x, fwd.y, fwd.z), new Vector3(up.x, up.y, up.z))
                : Quaternion.identity;

            GameObject inst = UnityEngine.Object.Instantiate(prefab, new Vector3(pos.x, pos.y, pos.z), rot, _archesRoot);
            _spawnedArches[_spawnedArchCount++] = inst;
        }
    }
}
