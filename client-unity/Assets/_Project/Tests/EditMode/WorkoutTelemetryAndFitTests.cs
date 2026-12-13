using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Core.Data.Analytics;
using Velo.Core.Data.Export;
using Velo.Core.Data.Routes;
using Velo.Core.Data.Workouts;
using Velo.Core.Simulation;
using Velo.Core.Simulation.Workouts;
using Velo.Network.Sync;
using Velo.Presentation.Hud;
using Velo.Procedural.Spline;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class WorkoutTelemetryAndFitTests
    {
        [Test]
        public void ZwoParser_ParsesReferenceWorkoutAndRoundtripsCleanly()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string zwoPath = Path.Combine(projectRoot, "shared", "workouts", "01_threshold_intervals.zwo");
            Assert.IsTrue(File.Exists(zwoPath), $"Reference ZWO not found at {zwoPath}");

            WorkoutDefinition w = ZwoParser.ParseFromFile(zwoPath);
            Assert.AreEqual("Threshold 3x5min Intervals", w.Name);
            // Warmup(1) + 3*(On+Off)(6) + FreeRide(1) + Cooldown(1) = 9 blocks
            Assert.AreEqual(9, w.Blocks.Count);
            Assert.AreEqual(300 + 3 * (300 + 120) + 180 + 300, w.TotalDurationSeconds, 0.5f);
            Assert.IsTrue(w.Blocks[7].IsFreeRide);

            // Roundtrip serialize -> parse
            string xml = ZwoParser.SerializeToXml(w);
            WorkoutDefinition roundtrip = ZwoParser.ParseFromXml(xml);
            Assert.AreEqual(w.Blocks.Count, roundtrip.Blocks.Count);
            Assert.AreEqual(w.TotalDurationSeconds, roundtrip.TotalDurationSeconds, 0.5f);
        }

        [Test]
        public void MrcAndErgParsers_AndFtpTests_ComputeAccurateTargetsAndFtp()
        {
            const string mrc = @"[COURSE HEADER]
VERSION = 2
FILE NAME = Tempo Test
MINUTES PERCENT
[END COURSE HEADER]
[COURSE DATA]
0.00 50
5.00 85
15.00 85
[END COURSE DATA]";
            WorkoutDefinition w = MrcErgParser.Parse(mrc, isErgAbsoluteWatts: false);
            Assert.AreEqual(2, w.Blocks.Count);
            Assert.AreEqual(900.0f, w.TotalDurationSeconds, 0.5f);
            Assert.AreEqual(0.85f, w.Blocks[1].StartPowerRatio, 0.001f);

            string serialized = MrcErgParser.SerializeToMrc(w);
            WorkoutDefinition roundtrip = MrcErgParser.Parse(serialized, isErgAbsoluteWatts: false);
            Assert.AreEqual(900.0f, roundtrip.TotalDurationSeconds, 1.0f);

            Assert.AreEqual(270.0f, FtpTestFactory.ComputeRampTestFtp(360.0f), 0.1f);
            Assert.AreEqual(285.0f, FtpTestFactory.ComputeTwentyMinuteTestFtp(300.0f), 0.1f);
        }

        [Test]
        public void WorkoutRunner_HandlesErgBiasSimFreeRideStarsAndAllocatesZeroBytes()
        {
            WorkoutDefinition w = new WorkoutDefinition { Name = "Unit Test" };
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.SteadyState, DurationSeconds = 10f, StartPowerRatio = 1.0f, EndPowerRatio = 1.0f });
            w.Blocks.Add(new WorkoutBlock { Type = WorkoutBlockType.FreeRide, DurationSeconds = 10f });

            WorkoutRunner runner = new WorkoutRunner();
            runner.StartWorkout(w, riderFtpWatts: 250f);

            // Base ERG target = 250 W; +10% bias => 275 W
            runner.AdjustBiasPercent(+10);
            Assert.AreEqual(10, runner.BiasPercent);
            WorkoutStepOutput s0 = runner.Tick(0.1f, actualPowerWatts: 275f);
            Assert.IsTrue(s0.UseErgMode);
            Assert.AreEqual(275.0f, s0.TargetPowerWatts, 0.5f);

            // Clamp bias at -10% => 225 W
            runner.AdjustBiasPercent(-25);
            Assert.AreEqual(-10, runner.BiasPercent);

            // Prove 0 B GC Alloc across 60 steady-state ticks
            TestDelegate tickLoop = () =>
            {
                for (int i = 0; i < 60; i++)
                {
                    runner.Tick(0.05f, actualPowerWatts: 225f);
                }
            };
            tickLoop();
            Assert.That(tickLoop, Is.Not.AllocatingGCMemory());

            // Advance into FreeRide block -> must award Full star and switch to SIM mode
            WorkoutStepOutput sFree = default;
            for (int i = 0; i < 100; i++)
            {
                sFree = runner.Tick(0.1f, actualPowerWatts: 225f);
                if (!sFree.UseErgMode && sFree.IsActive) break;
            }
            Assert.IsTrue(sFree.IsActive);
            Assert.IsFalse(sFree.UseErgMode, "FreeRide block must switch trainer to SIM mode.");
            Assert.AreEqual(1, runner.EarnedFullStarsCount);
        }

        [Test]
        public void TrainingMetricsCalculator_ComputesExactNpIfTssAndFitnessCurve()
        {
            // 1 hour steady at 250 W with FTP = 250 W => NP = 250, IF = 1.0, TSS = 100.0, work = 900 kJ
            float[] steady1Hr = new float[3600];
            for (int i = 0; i < steady1Hr.Length; i++) steady1Hr[i] = 250.0f;

            RideLoadMetrics m = TrainingMetricsCalculator.ComputeFrom1HzPower(steady1Hr, ftpWatts: 250.0f);
            Assert.AreEqual(250.0f, m.AveragePowerWatts, 0.1f);
            Assert.AreEqual(250.0f, m.NormalizedPowerWatts, 0.1f);
            Assert.AreEqual(1.0f, m.IntensityFactor, 0.005f);
            Assert.AreEqual(100.0f, m.TrainingStressScore, 0.5f);
            Assert.AreEqual(900.0f, m.TotalWorkKj, 0.5f);

            // 14 days at 80 TSS/day -> ATL rises faster than CTL, TSB becomes negative (fatigue)
            float[] dailyTss = new float[14];
            for (int i = 0; i < 14; i++) dailyTss[i] = 80.0f;
            List<FitnessCurvePoint> curve = TrainingMetricsCalculator.ComputeFitnessCurve(dailyTss);
            Assert.AreEqual(14, curve.Count);
            Assert.Greater(curve[13].AtlFatigue, curve[13].CtlFitness);
            Assert.Less(curve[13].TsbForm, 0.0f);
        }

        [Test]
        public void ActivityRecorder_CrashRecovery_AndBinaryFitExportRoundtripWithValidCrc()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"velo_fit_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string recoveryPath = Path.Combine(tempDir, "recovery.csv");
            string fitPath = Path.Combine(tempDir, "velo_session.fit");

            try
            {
                ActivityRecorder recorder = new ActivityRecorder();
                long t0 = 1764672000L; // 2025-12-02 UTC
                recorder.StartSession(t0, recoveryPath);

                for (int sec = 0; sec < 120; sec++)
                {
                    double lat = 45.0580 + sec * 0.0001;
                    double lon = 6.0380 + sec * 0.00005;
                    float alt = 740.0f + sec * 0.4f;
                    recorder.Tick(1.0f, t0 + sec, lat, lon, alt, speedMps: 10.0f, powerWatts: 260f, cadenceRpm: 88f, heartRateBpm: 156f, gradeFraction: 0.04f);
                    if (sec == 59) recorder.TriggerLap(t0 + sec);
                }

                // Verify crash recovery checkpoint exists and recovers all samples
                recorder.WriteCrashRecoveryCheckpoint();
                Assert.IsTrue(ActivityRecorder.TryRecoverFromCheckpoint(recoveryPath, out List<ActivitySample> recovered));
                Assert.AreEqual(120, recovered.Count);
                Assert.AreEqual(260.0f, recovered[10].PowerWatts, 0.1f);

                RideLoadMetrics metrics = recorder.StopSession(t0 + 120, riderFtpWatts: 250f);
                Assert.AreEqual(2, recorder.Laps.Count);

                // Export binary .fit file and verify header + Garmin CRC-16 + GPS roundtrip via FitRouteImporter
                byte[] fitBytes = FitActivityExporter.ExportToBytes(recorder.Samples, recorder.Laps, in metrics, recorder.TotalElevationGainMeters);
                File.WriteAllBytes(fitPath, fitBytes);

                Assert.Greater(fitBytes.Length, 2000);
                Assert.AreEqual((byte)'.', fitBytes[8]);
                Assert.AreEqual((byte)'F', fitBytes[9]);
                Assert.AreEqual((byte)'I', fitBytes[10]);
                Assert.AreEqual((byte)'T', fitBytes[11]);

                // Header CRC-16 check
                ushort expectedHdrCrc = FitActivityExporter.ComputeFitCrc(new ReadOnlySpan<byte>(fitBytes, 0, 12));
                ushort actualHdrCrc = (ushort)(fitBytes[12] | (fitBytes[13] << 8));
                Assert.AreEqual(expectedHdrCrc, actualHdrCrc, "FIT Header CRC-16 mismatch!");

                // Full File CRC-16 check
                ushort expectedFileCrc = FitActivityExporter.ComputeFitCrc(new ReadOnlySpan<byte>(fitBytes, 0, fitBytes.Length - 2));
                ushort actualFileCrc = (ushort)(fitBytes[fitBytes.Length - 2] | (fitBytes[fitBytes.Length - 1] << 8));
                Assert.AreEqual(expectedFileCrc, actualFileCrc, "FIT File CRC-16 mismatch!");

                // Roundtrip decode via Phase 04 FitRouteImporter
                RoutePackage imported = FitRouteImporter.ImportFromBytes(fitBytes, "Exported Ride");
                Assert.GreaterOrEqual(imported.TrackPoints.Count, 100);
                Assert.AreEqual(45.0580, imported.TrackPoints[0].LatitudeDeg, 1e-5);
                Assert.AreEqual(740.0, imported.TrackPoints[0].ElevationMeters, 0.5);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Test]
        public void TelemetryHudController_FullTickWith100RidersAndElevationProfile_AllocatesZeroBytes()
        {
            GameObject hudGo = new GameObject("Test_TelemetryHud");
            TelemetryHudController hud = hudGo.AddComponent<TelemetryHudController>();
            hud.InitializeZeroGc();

            CyclistProfileData profile = new CyclistProfileData { WeightKg = 72f, FtpWatts = 260f, MaxHeartRateBpm = 188 };
            TelemetrySnapshot telemetry = new TelemetrySnapshot { PowerWatts = 255f, CadenceRpm = 90f, HeartRateBpm = 158f };
            WorkoutStepOutput workout = new WorkoutStepOutput { IsActive = true, UseErgMode = true, TargetPowerWatts = 260f, BlockRemainingSeconds = 45f, BiasPercent = 2 };

            RoutePackage pkg = GpxRouteImporter.ImportFromXml(
                "<gpx><trk><name>T</name><trkseg>"
                + "<trkpt lat=\"45.058\" lon=\"6.038\"><ele>740</ele></trkpt>"
                + "<trkpt lat=\"45.068\" lon=\"6.048\"><ele>810</ele></trkpt>"
                + "<trkpt lat=\"45.078\" lon=\"6.058\"><ele>890</ele></trkpt>"
                + "</trkseg></trk></gpx>");

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _))
            using (SimulationWorld world = new SimulationWorld(100, spline.TrackLengthMeters))
            {
                world.InitializeSandboxPeloton(100);
                RiderSimState localRider = world.CurrentStates[0];

                TestDelegate runHudTicks = () =>
                {
                    for (int i = 0; i < 120; i++)
                    {
                        hud.TickZeroGc(0.1f, in localRider, in telemetry, profile, world, spline, in workout, 4520f, 120f, 610);
                    }
                };
                runHudTicks(); // Warmup exact delegate

                Assert.That(runHudTicks, Is.Not.AllocatingGCMemory());
                Assert.AreEqual(255.0f, hud.Power3sAverageWatts, 0.5f);
                Assert.AreEqual(TelemetryHudController.NearbyPoolSize, hud.ActiveNearbyCount);
                Assert.Greater(hud.UpcomingElevations[TelemetryHudController.ElevationProfileSamples - 1], 740.0f);
            }

            UnityEngine.Object.DestroyImmediate(hudGo);
        }

        [Test]
        public void StravaSyncService_BuildsAuthorizeUrlAndQueuesUploadOfflineWhenExpired()
        {
            StravaSyncService strava = new StravaSyncService("12345", "secret");
            string url = strava.BuildAuthorizeUrl("state_abc");
            Assert.IsTrue(url.Contains("client_id=12345"));
            Assert.IsTrue(url.Contains("activity:write"));

            string tempFit = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(tempFit, new byte[] { 14, 0x20, 0, 0 });
                StravaUploadResult res = strava.UploadFitActivityAsync(tempFit, "Test Ride").GetAwaiter().GetResult();
                Assert.IsFalse(res.Success);
                Assert.AreEqual(1, strava.PendingOfflineUploads);
            }
            finally
            {
                if (File.Exists(tempFit)) File.Delete(tempFit);
            }
        }
    }
}
