using System.Collections;
using System.Diagnostics;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Velo.Presentation.Sandbox;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.PlayMode
{
    public sealed class SandboxPhase01PlayModeTests
    {
        private const string SandboxSceneName = "Sandbox_Phase01";

        [UnityTest]
        public IEnumerator SandboxPhase01_ZeroGcAllocInSteadyState_AndThemeSwapCycle()
        {
            AsyncOperation loadOp = SceneManager.LoadSceneAsync(SandboxSceneName, LoadSceneMode.Single);
            Assert.IsNotNull(loadOp, $"Scene '{SandboxSceneName}' must be registered in EditorBuildSettings.");

            while (!loadOp.isDone)
            {
                yield return null;
            }

            SandboxPhase01Bootstrap bootstrap = Object.FindFirstObjectByType<SandboxPhase01Bootstrap>();
            Assert.IsNotNull(bootstrap, "SandboxPhase01Bootstrap not found in Sandbox_Phase01 scene.");

            // Wait for initial async Addressables theme load
            float timeout = 15.0f;
            while (!bootstrap.IsReady && timeout > 0.0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }
            Assert.IsTrue(bootstrap.IsReady, "Sandbox failed to finish loading initial theme within timeout.");

            // Warmup frames so TMP, Burst, and GPU Instancing caches are completely steady
            for (int i = 0; i < 30; i++)
            {
                bootstrap.ExecuteFramePipeline(1.0f / 60.0f);
                yield return null;
            }

            // Prove 0 B GC Alloc across 30 real rendered URP frames (spanning multiple 0.25s HUD refreshes)
            TestDelegate runSingleFrame = () =>
            {
                bootstrap.ExecuteFramePipeline(1.0f / 60.0f);
            };
            // Warm up all branches including 0.25s HUD refresh (20 frames)
            for (int w = 0; w < 20; w++)
            {
                runSingleFrame();
            }
            yield return null;

            long gcBefore = System.GC.GetTotalMemory(false);
            Stopwatch sw = Stopwatch.StartNew();
            for (int frame = 0; frame < 30; frame++)
            {
                Assert.That(runSingleFrame, Is.Not.AllocatingGCMemory(), $"GC allocation detected on frame {frame} (totalMemDelta={System.GC.GetTotalMemory(false) - gcBefore} B)");
                yield return null;
            }
            sw.Stop();

            double msPerFrame = sw.Elapsed.TotalMilliseconds / 30.0;
            UnityEngine.Debug.Log(
                $"[VELO PlayMode Benchmark] 30 real URP frames Zero-GC PASS: {msPerFrame:F3} ms/frame wall | " +
                $"Avatars={bootstrap.SimulationView.ActiveRiderCount} | " +
                $"Props={bootstrap.PropBatcher.TotalInstanceCount} | " +
                $"PropDrawCalls={bootstrap.PropBatcher.LastSubmittedDrawCalls}");

            Assert.Less(msPerFrame, 33.0, $"Expected real URP frame budget < 33 ms, measured {msPerFrame:F3} ms");
            Assert.LessOrEqual(bootstrap.PropBatcher.LastSubmittedDrawCalls, 100);

            // Verify live theme swap cycle: v1 -> debug -> v1 without errors or leaks
            string initialThemeId = bootstrap.AssetCatalog.ActiveTheme.ThemeId;

            Task swapToDebug = bootstrap.ToggleThemeAsync();
            while (!swapToDebug.IsCompleted)
            {
                yield return null;
            }
            Assert.IsFalse(swapToDebug.IsFaulted, $"Theme swap to debug failed: {swapToDebug.Exception}");
            Assert.AreNotEqual(initialThemeId, bootstrap.AssetCatalog.ActiveTheme.ThemeId);

            Task swapBackToV1 = bootstrap.ToggleThemeAsync();
            while (!swapBackToV1.IsCompleted)
            {
                yield return null;
            }
            Assert.IsFalse(swapBackToV1.IsFaulted, $"Theme swap back to v1 failed: {swapBackToV1.Exception}");
            Assert.AreEqual(initialThemeId, bootstrap.AssetCatalog.ActiveTheme.ThemeId);
        }
    }
}
