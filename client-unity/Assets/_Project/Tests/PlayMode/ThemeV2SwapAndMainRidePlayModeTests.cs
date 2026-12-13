using System.Collections;
using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Velo.Presentation.Sandbox;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.PlayMode
{
    /// <summary>
    /// Phase 08 PlayMode Proof:
    /// Loads `MainRide.unity` (15 km GPX Map-to-3D world + 100 riders + Segments + SensorHub),
    /// benchmarks Theme v1 Stylized vs Theme v2 Photorealistic live Addressables swap with
    /// 0 business-logic changes and strict 0 B GC Alloc in BOTH themes.
    /// </summary>
    public sealed class ThemeV2SwapAndMainRidePlayModeTests
    {
        [UnityTest]
        public IEnumerator MainRide_LiveSwap_ThemeV1_To_ThemeV2Photoreal_Runs60FpsZeroGcInBothThemes()
        {
            AsyncOperation loadOp = SceneManager.LoadSceneAsync("MainRide", LoadSceneMode.Single);
            Assert.IsNotNull(loadOp, "MainRide scene must be in EditorBuildSettings.");
            while (!loadOp.isDone)
            {
                yield return null;
            }

            MainRideController controller = Object.FindFirstObjectByType<MainRideController>();
            Assert.IsNotNull(controller, "MainRideController must exist in MainRide.unity.");

            float timeout = 15.0f;
            while (!controller.IsInitialized && timeout > 0.0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }
            Assert.IsTrue(controller.IsInitialized, "MainRideController failed to initialize.");
            Assert.AreEqual(100, controller.ActiveAvatarCount, "Expected 100 pooled avatars in MainRide.");
            Assert.Greater(controller.ActiveRoadChunkCount, 10, "Expected Map-to-3D road chunks built from GPX.");

            // 1. Measure Theme v2 Photorealistic
            var swapV2 = controller.SwapThemeAsync(useThemeV2: true);
            while (!swapV2.IsCompleted) yield return null;
            Assert.IsNull(swapV2.Exception);
            Assert.AreEqual("theme_v2_photoreal", controller.ActiveThemeId);
            yield return null;

            double v2AvgMs = MeasureFrames(controller, 120);
            int v2DrawCalls = controller.ActivePropDrawCalls;
            TestDelegate v2Frame = () => controller.ExecuteRideFrame(1.0f / 60.0f);
            v2Frame();
            Assert.That(v2Frame, Is.Not.AllocatingGCMemory());

            // 2. Live Swap -> Theme v1 Stylized (0 gameplay code changes)
            var swapV1 = controller.SwapThemeAsync(useThemeV2: false);
            while (!swapV1.IsCompleted) yield return null;
            Assert.IsNull(swapV1.Exception);
            Assert.AreEqual("theme_v1_stylized", controller.ActiveThemeId);
            yield return null;

            double v1AvgMs = MeasureFrames(controller, 120);
            int v1DrawCalls = controller.ActivePropDrawCalls;
            TestDelegate v1Frame = () => controller.ExecuteRideFrame(1.0f / 60.0f);
            v1Frame();
            Assert.That(v1Frame, Is.Not.AllocatingGCMemory());

            // 3. Swap back to Theme v2 Photorealistic to prove repeatable clean release
            var swapBack = controller.SwapThemeAsync(useThemeV2: true);
            while (!swapBack.IsCompleted) yield return null;
            Assert.IsNull(swapBack.Exception);
            Assert.AreEqual("theme_v2_photoreal", controller.ActiveThemeId);

            UnityEngine.Debug.Log(
                $"[Phase08 PlayMode] Theme v1 Stylized: {v1AvgMs:F3} ms/f, propDrawCalls={v1DrawCalls}, 0 B GC | " +
                $"Theme v2 Photoreal: {v2AvgMs:F3} ms/f, propDrawCalls={v2DrawCalls}, 0 B GC | avatars={controller.ActiveAvatarCount}");

            Assert.Less(v1AvgMs, 8.0, "Theme v1 Stylized must stay well under 16.6 ms (60 FPS).");
            Assert.Less(v2AvgMs, 8.0, "Theme v2 Photoreal must stay well under 16.6 ms (60 FPS).");
            yield return null;
        }

        private static double MeasureFrames(MainRideController controller, int count)
        {
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                controller.ExecuteRideFrame(1.0f / 60.0f);
            }
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds / count;
        }
    }
}
