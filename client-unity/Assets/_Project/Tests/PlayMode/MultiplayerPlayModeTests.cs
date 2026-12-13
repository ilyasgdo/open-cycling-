using System;
using System.Collections;
using System.Diagnostics;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Network.Interpolation;
using Velo.Network.Transport;
using Velo.Presentation.Assets;
using Velo.Presentation.Pooling;
using Velo.Procedural;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.PlayMode
{
    public sealed class MultiplayerPlayModeTests
    {
        private sealed class PrimitiveTestCatalog : IAssetCatalog
        {
            private readonly GameObject _prefab;

            public ThemeCatalogSO ActiveTheme => null;
            public bool IsThemeLoaded => true;

            public PrimitiveTestCatalog()
            {
                _prefab = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                _prefab.SetActive(false);
            }

            public Task LoadThemeAsync(ThemeCatalogSO theme, IProgress<float> progress = null) => Task.CompletedTask;
            public void UnloadActiveTheme() { }
            public GameObject GetPrefab(AssetId id) => id == AssetId.Avatar_Rider ? _prefab : null;
            public Material GetMaterial(AssetId id) => null;
            public bool TryGetInstancedAsset(AssetId id, out InstancedMeshAsset asset)
            {
                asset = default;
                return false;
            }
            public int GetInstancedVariantCount(AssetId id) => 0;
            public bool TryGetInstancedVariant(AssetId id, int variantIndex, out InstancedMeshAsset asset)
            {
                asset = default;
                return false;
            }
            public ThemeLightingProfileSO GetLightingProfile() => null;

            public void Dispose()
            {
                if (_prefab != null)
                {
                    UnityEngine.Object.DestroyImmediate(_prefab);
                }
            }
        }

        [UnityTest]
        public IEnumerator MultiplayerPoolSync_80NeighborsUnderDegradedNetwork_Runs60FpsZeroGc()
        {
            const int neighborCount = 80;

            GameObject root = new GameObject("MP_Pool_Root");
            PrimitiveTestCatalog catalog = new PrimitiveTestCatalog();
            CircularTrackEvaluator track = new CircularTrackEvaluator(1600.0);
            double trackLength = track.TrackLengthMeters;

            SimulatedNetworkTransport transport = new SimulatedNetworkTransport(
                localRiderId: 1,
                neighborCount: neighborCount,
                trackLengthMeters: trackLength,
                impairment: NetworkImpairmentProfile.Degraded100ms3PctLoss);

            using (RiderVisualPool pool = new RiderVisualPool(root.transform, capacity: 100))
            using (MultiplayerWorldView worldView = new MultiplayerWorldView(1, trackLength, 100))
            {
                pool.RebuildForActiveTheme(catalog);

                const double dt = 1.0 / 60.0;
                // Warm up jitter buffer and bind all 81 avatars (local + 80 remote neighbors)
                for (int i = 0; i < 60; i++)
                {
                    transport.StepSimulation(dt);
                    worldView.UpdateFrame(transport, dt);
                    pool.SyncFromSimulation(worldView, track);
                }

                Assert.AreEqual(neighborCount + 1, pool.ActiveCount, "Pool must bind local + 80 AoI neighbors.");
                yield return null;

                // Measure CPU frame budget over 120 frames
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < 120; i++)
                {
                    transport.StepSimulation(dt);
                    worldView.UpdateFrame(transport, dt);
                    pool.SyncFromSimulation(worldView, track);
                }
                sw.Stop();
                double avgMs = sw.Elapsed.TotalMilliseconds / 120.0;
                UnityEngine.Debug.Log($"[Phase06 PlayMode] 80 AoI neighbors Hermite + RiderVisualPool avg CPU = {avgMs:F3} ms/frame (dropped={transport.DroppedPacketCount}, delivered={transport.DeliveredPacketCount})");
                Assert.Less(avgMs, 4.0, "Multiplayer Hermite + Pool sync must stay far below 16.6 ms (60 FPS).");

                // Strict 0 B GC Alloc assertion over live multiplayer frame
                TestDelegate liveFrame = () =>
                {
                    transport.StepSimulation(dt);
                    worldView.UpdateFrame(transport, dt);
                    pool.SyncFromSimulation(worldView, track);
                };
                liveFrame();
                Assert.That(liveFrame, Is.Not.AllocatingGCMemory());
            }

            catalog.Dispose();
            UnityEngine.Object.DestroyImmediate(root);
            yield return null;
        }
    }
}
