using System;
using System.IO;
using System.Net.Http;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Core.Data.Gamification;
using Velo.Presentation.Companion;
using Velo.Presentation.Gamification;
using Velo.Procedural;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class SprintECompanionAndHoloReplayTests
    {
        [Test]
        public void QrCodeMatrixEncoder_GeneratesValidQrMatrixAndTexture()
        {
            const string url = "http://192.168.1.42:8080";
            bool[,] matrix = QrCodeMatrixEncoder.EncodeToMatrix(url);
            int size = matrix.GetLength(0);

            Assert.GreaterOrEqual(size, 25, "Version 2+ QR code must be at least 25x25.");
            Assert.AreEqual(size, matrix.GetLength(1));

            // Verify top-left, top-right, and bottom-left 7x7 finder cores (center 3x3 solid dark)
            Assert.IsTrue(matrix[3, 3]);
            Assert.IsTrue(matrix[size - 4, 3]);
            Assert.IsTrue(matrix[3, size - 4]);

            Texture2D tex = QrCodeMatrixEncoder.RenderToTexture(url, pixelsPerModule: 4);
            try
            {
                Assert.IsNotNull(tex);
                Assert.Greater(tex.width, 100);
                Assert.AreEqual(tex.width, tex.height);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void CompanionWebServer_ServesHtmlStateAndQueuesRemoteCommands()
        {
            const int testPort = 18089;
            using (CompanionWebServer server = new CompanionWebServer(testPort))
            {
                Assert.IsTrue(server.Start());
                server.UpdateTelemetry(new CompanionTelemetryState
                {
                    PowerWatts = 285.0f,
                    WattsPerKg = 3.85f,
                    SpeedKmh = 38.4f,
                    DraftingWattsSaved = 34.0f
                });
                server.UpdateLabels("Alpe d'Huez", "CAM 3 · Guidon", "Soleil");

                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                {
                    string html = http.GetStringAsync($"http://127.0.0.1:{testPort}/").GetAwaiter().GetResult();
                    Assert.IsTrue(html.Contains("VELO Companion"));

                    string stateJson = http.GetStringAsync($"http://127.0.0.1:{testPort}/api/state").GetAwaiter().GetResult();
                    Assert.IsTrue(stateJson.Contains("\"w\":285"));
                    Assert.IsTrue(stateJson.Contains("Alpe d'Huez"));

                    HttpResponseMessage resp = http.PostAsync($"http://127.0.0.1:{testPort}/api/cmd?action=rideon", null).GetAwaiter().GetResult();
                    Assert.IsTrue(resp.IsSuccessStatusCode);
                }

                Assert.IsTrue(server.TryDequeueCommand(out string cmd));
                Assert.AreEqual("rideon", cmd);
            }
        }

        [Test]
        public void HoloReplayController_RecordsPrAndReplaysGhost_WithZeroGcAlloc()
        {
            string tmpArchive = Path.Combine(Path.GetTempPath(), $"velo_holo_test_{Guid.NewGuid():N}.json");
            GameObject root = new GameObject("TestHoloRoot");
            try
            {
                CircularTrackEvaluator track = new CircularTrackEvaluator(2000.0);
                using (HoloReplayController holo = new HoloReplayController(root.transform, tmpArchive))
                {
                    holo.SetActiveRouteKey("test_route");
                    for (int i = 0; i <= 20; i++)
                    {
                        double t = i * 0.5;
                        RiderSimState st = new RiderSimState { S = 400.0 + t * 10.0, LateralOffsetD = 1.0f, SpeedMps = 10.0f };
                        LiveSegmentTimingState seg = new LiveSegmentTimingState { IsActive = true, SegmentId = 101u, ElapsedSeconds = t };
                        holo.Tick(0.5f, t, in st, in seg, track);
                    }
                    Assert.IsTrue(holo.OnSegmentCompleted(101u, 10.0), "First attempt must save PR.");
                    Assert.AreEqual(1, holo.SavedPrCount);
                }

                // Reload in a fresh controller -> ghost must activate on 2nd attempt with 0 B GC!
                using (HoloReplayController holo2 = new HoloReplayController(root.transform, tmpArchive))
                {
                    holo2.SetActiveRouteKey("test_route");
                    RiderSimState st2 = new RiderSimState { S = 435.0, LateralOffsetD = 1.0f, SpeedMps = 9.0f };
                    LiveSegmentTimingState seg2 = new LiveSegmentTimingState { IsActive = true, SegmentId = 101u, ElapsedSeconds = 4.0 };
                    holo2.Tick(0.016f, 104.0, in st2, in seg2, track);
                    Assert.IsTrue(holo2.IsGhostActive, "PR HoloReplay ghost must be active during 2nd segment attempt.");
                    // At t=4.0s, ghost is at S=440m while local rider is at S=435m => +5m lead
                    Assert.AreEqual(5.0f, holo2.GhostLeadMeters, 0.5f);

                    TestDelegate hotTick = () => holo2.Tick(0.016f, 104.016, in st2, in seg2, track);
                    hotTick();
                    Assert.That(hotTick, Is.Not.AllocatingGCMemory());
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                if (File.Exists(tmpArchive)) File.Delete(tmpArchive);
            }
        }
    }
}
