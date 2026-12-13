using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Velo.Presentation.Assets;
using Velo.Presentation.Instancing;
using Velo.Presentation.World;
using Velo.Procedural.Spline;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.PlayMode
{
    public sealed class MapTo3DPlayModeTests
    {
        [UnityTest]
        public IEnumerator MapTo3D_15kmReferenceGpx_ColdAndCachedTiming_ZeroGcStreaming_AndThemeSwap()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string gpxPath = Path.Combine(projectRoot, "shared", "routes", "03_hilly_cobbles_gravel_15km.gpx");
            Assert.IsTrue(File.Exists(gpxPath), $"Reference GPX not found at {gpxPath}");

            string tempCache = Path.Combine(Path.GetTempPath(), $"velo_map3d_cache_{System.Guid.NewGuid():N}");
            Directory.CreateDirectory(tempCache);

            GameObject rootGo = new GameObject("MapTo3D_TestRoot");
            GameObject camGo = new GameObject("MapTo3D_TestCamera");
            Camera cam = camGo.AddComponent<Camera>();
            cam.farClipPlane = 1000f;

            AddressableAssetCatalog catalog = new AddressableAssetCatalog();
            InstancedPropBatcher batcher = new InstancedPropBatcher();
            MapTo3DWorldBuilder builder = new MapTo3DWorldBuilder(rootGo.transform, tempCache);

            try
            {
#if UNITY_EDITOR
                ThemeCatalogSO themeV1 = UnityEditor.AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(
                    "Assets/_Project/Addressables/Theme_v1_Stylized/Catalog_Theme_v1_Stylized.asset");
                ThemeCatalogSO themeDebug = UnityEditor.AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(
                    "Assets/_Project/Addressables/Theme_Debug_Primitive/Catalog_Theme_Debug_Primitive.asset");
                Assert.IsNotNull(themeV1);
                Assert.IsNotNull(themeDebug);

                Task loadV1 = catalog.LoadThemeAsync(themeV1);
                while (!loadV1.IsCompleted) yield return null;
                Assert.IsFalse(loadV1.IsFaulted);
#endif
                // 1. Cold build (no cache) of real 15 km GPX route -> must be < 20 s
                Stopwatch coldSw = Stopwatch.StartNew();
                Task<RoadSpline3D> coldTask = builder.BuildFromGpxAsync(gpxPath, catalog, batcher, allowNetworkApis: false);
                while (!coldTask.IsCompleted) yield return null;
                coldSw.Stop();
                Assert.IsFalse(coldTask.IsFaulted, $"Cold Map-to-3D failed: {coldTask.Exception}");

                double coldSec = coldSw.Elapsed.TotalSeconds;
                Assert.Less(coldSec, 20.0, $"Cold 15 km build took {coldSec:F2}s (budget < 20 s)");
                Assert.Greater(builder.ActiveRoadChunkCount, 10);
                Assert.Greater(builder.ActiveTerrainTileCount, 10);
                Assert.Greater(batcher.TotalInstanceCount, 100);

                // 2. Cached reload -> must be < 3 s
                Stopwatch cachedSw = Stopwatch.StartNew();
                Task<RoadSpline3D> cachedTask = builder.BuildFromGpxAsync(gpxPath, catalog, batcher, allowNetworkApis: false);
                while (!cachedTask.IsCompleted) yield return null;
                cachedSw.Stop();
                Assert.IsFalse(cachedTask.IsFaulted);

                double cachedSec = cachedSw.Elapsed.TotalSeconds;
                Assert.Less(cachedSec, 3.0, $"Cached 15 km reload took {cachedSec:F2}s (budget < 3 s)");

                // 3. Zero-GC streaming + Burst frustum-culled GPU Instancing over 120 frames
                builder.ActiveSpline.EvaluatePose(0.0, 0.0f, out float3 startPos, out float3 startFwd, out _);
                cam.transform.position = new Vector3(startPos.x, startPos.y + 4.0f, startPos.z - 8.0f);
                cam.transform.LookAt(new Vector3(startPos.x + startFwd.x * 20f, startPos.y, startPos.z + startFwd.z * 20f));

                TestDelegate streamAndRender = () =>
                {
                    for (int f = 0; f < 120; f++)
                    {
                        builder.UpdateStreaming(startPos);
                        batcher.Render(cam, catalog);
                    }
                };
                streamAndRender(); // Warmup exact delegate

                Stopwatch renderSw = Stopwatch.StartNew();
                Assert.That(streamAndRender, Is.Not.AllocatingGCMemory());
                renderSw.Stop();

                double msPerFrame = renderSw.Elapsed.TotalMilliseconds / 120.0;
                UnityEngine.Debug.Log(
                    $"[VELO Map-to-3D 15km Benchmark] Cold={coldSec:F2}s | Cached={cachedSec:F2}s | " +
                    $"RoadChunks={builder.ActiveRoadChunkCount} | TerrainTiles={builder.ActiveTerrainTileCount} | " +
                    $"Props={batcher.TotalInstanceCount} | PropDrawCalls={batcher.LastSubmittedDrawCalls} | " +
                    $"CPU={msPerFrame:F3} ms/frame | GC=0 B");

                Assert.LessOrEqual(batcher.LastSubmittedDrawCalls, 100);

#if UNITY_EDITOR
                // 4. Live theme swap v1 -> debug on the generated 15 km real-world route
                Task loadDbg = catalog.LoadThemeAsync(themeDebug);
                while (!loadDbg.IsCompleted) yield return null;
                Assert.IsFalse(loadDbg.IsFaulted);
                builder.RebindActiveTheme(catalog);
                batcher.Render(cam, catalog);
#endif
            }
            finally
            {
                builder.Dispose();
                batcher.Dispose();
                catalog.Dispose();
                Object.Destroy(camGo);
                Object.Destroy(rootGo);
                if (Directory.Exists(tempCache)) Directory.Delete(tempCache, recursive: true);
            }
        }
    }
}
