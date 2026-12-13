using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Core.Data.Analytics;
using Velo.Presentation.Data;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class ProfileAndLiveAnalyticsTests
    {
        [Test]
        public void CyclistProfileStore_PersistsAllFields_AndClampsInvalidValues()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"velo_profile_test_{Guid.NewGuid():N}.json");
            try
            {
                CyclistProfileStore store = new CyclistProfileStore(tmpPath);
                CyclistProfileData profile = new CyclistProfileData
                {
                    DisplayName = "Ilyas Pro",
                    CountryCode = "be",
                    WeightKg = 68.5f,
                    HeightCm = 182.0f,
                    FtpWatts = 290.0f,
                    MaxHeartRateBpm = 192,
                    RestingHeartRateBpm = 48,
                    TrainerDifficulty = 0.50f,
                    Units = UnitSystem.Imperial,
                    PowerSmoothing = PowerSmoothingMode.TenSeconds,
                    Best5sWatts = 980.0f,
                    Best20mWatts = 305.0f
                };

                store.Save(profile);
                CyclistProfileData reloaded = store.LoadOrDefault();

                Assert.AreEqual("Ilyas Pro", reloaded.DisplayName);
                Assert.AreEqual("BE", reloaded.CountryCode);
                reloaded.GetCountryCodeBytes(out byte c0, out byte c1);
                Assert.AreEqual((byte)'B', c0);
                Assert.AreEqual((byte)'E', c1);
                Assert.AreEqual(68.5f, reloaded.WeightKg, 0.01f);
                Assert.AreEqual(182.0f, reloaded.HeightCm, 0.01f);
                Assert.AreEqual(290.0f, reloaded.FtpWatts, 0.01f);
                Assert.AreEqual(192, reloaded.MaxHeartRateBpm);
                Assert.AreEqual(48, reloaded.RestingHeartRateBpm);
                Assert.AreEqual(0.50f, reloaded.TrainerDifficulty, 0.001f);
                Assert.AreEqual(UnitSystem.Imperial, reloaded.Units);
                Assert.AreEqual(PowerSmoothingMode.TenSeconds, reloaded.PowerSmoothing);
                Assert.AreEqual(980.0f, reloaded.Best5sWatts, 0.1f);
                Assert.AreEqual("A", reloaded.GetRaceCategoryLabel()); // 290 / 68.5 = 4.23 W/kg >= 4.0

                // Verify out-of-range clamping
                reloaded.WeightKg = 5.0f;
                reloaded.FtpWatts = 9999.0f;
                reloaded.TrainerDifficulty = 2.5f;
                reloaded.ClampToValidRanges();
                Assert.AreEqual(35.0f, reloaded.WeightKg, 0.001f);
                Assert.AreEqual(600.0f, reloaded.FtpWatts, 0.001f);
                Assert.AreEqual(1.0f, reloaded.TrainerDifficulty, 0.001f);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Test]
        public void CyclistProfile_HeightAndWeight_PropagateToRiderPhysicsParams()
        {
            EquippedGearStats gear = new EquippedGearStats { CombinedCdA = 0.30f, FrameMassKg = 6.0f, WheelsetMassKg = 1.5f };
            CyclistProfileData compact = new CyclistProfileData { WeightKg = 62.0f, HeightCm = 165.0f };
            CyclistProfileData tall = new CyclistProfileData { WeightKg = 84.0f, HeightCm = 195.0f };

            RiderPhysicsParams pCompact = gear.ToRiderPhysicsParams(compact);
            RiderPhysicsParams pTall = gear.ToRiderPhysicsParams(tall);

            Assert.AreEqual(62.0f, pCompact.RiderMassKg, 0.01f);
            Assert.AreEqual(84.0f, pTall.RiderMassKg, 0.01f);
            Assert.Less(pCompact.BaseCdA, pTall.BaseCdA, "Taller cyclist must have larger aerodynamic CdA.");
        }

        [Test]
        public void LiveRideAnalyticsTracker_ComputesMetricsAndDrafting_WithZeroGcAlloc()
        {
            CyclistProfileData profile = new CyclistProfileData { WeightKg = 74.0f, FtpWatts = 250.0f, MaxHeartRateBpm = 190 };
            LiveRideAnalyticsTracker tracker = new LiveRideAnalyticsTracker();

            // Warm up 45 seconds at 250 W, 10 m/s, 30% draft
            float dt = 1.0f / 60.0f;
            for (int f = 0; f < 45 * 60; f++)
            {
                tracker.Tick(dt, 250.0f, 155.0f, 10.0f, 0.30f, 0.32f, 0.0f, 0.02f, profile);
            }

            Assert.AreEqual(250.0f, tracker.Power3sWatts, 1.0f);
            Assert.AreEqual(250.0f, tracker.Power10sWatts, 1.0f);
            Assert.AreEqual(250.0f, tracker.NormalizedPowerWatts, 2.0f);
            Assert.AreEqual(1.0f, tracker.IntensityFactor, 0.02f);
            Assert.Greater(tracker.TrainingStressScore, 1.0f);
            Assert.Greater(tracker.TotalWorkKj, 10.0f);
            Assert.GreaterOrEqual(tracker.GraphCount, 44);
            Assert.IsTrue(tracker.IsDraftingActive);

            // Analytical drafting savings check: 0.5 * 1.225 * 0.32 * 0.30 * 10^3 = 58.8 W
            Assert.AreEqual(58.8f, tracker.DraftingWattsSaved, 1.0f);
            Assert.Greater(tracker.GetPowerZoneSeconds((int)PowerZone.Z4_LactateThreshold - 1), 40.0f);

            // Strictly 0 B GC Alloc check on hot-loop Tick (both sub-second and 1 Hz boundary)
            TestDelegate hotLoop = () =>
            {
                for (int i = 0; i < 65; i++)
                {
                    tracker.Tick(dt, 250.0f, 155.0f, 10.0f, 0.30f, 0.32f, 0.0f, 0.02f, profile);
                }
            };
            hotLoop();
            Assert.That(hotLoop, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void LiveRideAnalyticsTracker_PowerCurveMmp_DetectsPrsAndAutoFtpUpgrade()
        {
            CyclistProfileData profile = new CyclistProfileData
            {
                WeightKg = 74.0f,
                FtpWatts = 260.0f,
                Best5sWatts = 500.0f,
                Best20mWatts = 270.0f
            };

            // 22-minute ride: 1 min warmup (180 W), 10s sprint (620 W), 20 min @ 300 W, 50s cooldown (150 W)
            List<float> samples1Hz = new List<float>(1320);
            for (int i = 0; i < 60; i++) samples1Hz.Add(180.0f);
            for (int i = 0; i < 10; i++) samples1Hz.Add(620.0f);
            for (int i = 0; i < 1200; i++) samples1Hz.Add(300.0f);
            for (int i = 0; i < 50; i++) samples1Hz.Add(150.0f);

            PowerCurveSummary pc = LiveRideAnalyticsTracker.ComputePowerCurve(samples1Hz, profile);

            Assert.AreEqual(620.0f, pc.Best5sWatts, 0.5f);
            Assert.IsTrue(pc.IsPr5s);
            Assert.GreaterOrEqual(pc.Best20mWatts, 300.0f);
            Assert.IsTrue(pc.IsPr20m);
            Assert.IsTrue(pc.SuggestsFtpUpgrade, "20m @ 300W => ~285W FTP must trigger upgrade suggestion above 260W.");
            Assert.GreaterOrEqual(pc.SuggestedFtpWatts, 285.0f);
            Assert.AreEqual(0.0f, pc.Best60mWatts, 0.01f);
        }

        [Test]
        public void RideHistoryStore_PersistsRides_AndComputes90DayPmcCurve()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"velo_history_test_{Guid.NewGuid():N}.json");
            try
            {
                DateTime today = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
                RideHistoryStore store = new RideHistoryStore(tmpPath);
                store.AddRide(new RideSummaryRecord
                {
                    IsoDate = today.AddDays(-10).ToString("yyyy-MM-dd"),
                    RouteName = "Alpine Col",
                    DurationSeconds = 3600,
                    DistanceKm = 32.0f,
                    ElevationGainMeters = 900.0f,
                    NormalizedPowerWatts = 250.0f,
                    Tss = 95.0f
                });
                store.AddRide(new RideSummaryRecord
                {
                    IsoDate = today.ToString("yyyy-MM-dd"),
                    RouteName = "Flat Loop",
                    DurationSeconds = 2700,
                    DistanceKm = 28.0f,
                    ElevationGainMeters = 45.0f,
                    NormalizedPowerWatts = 235.0f,
                    Tss = 70.0f
                });

                RideHistoryStore reloaded = new RideHistoryStore(tmpPath);
                Assert.AreEqual(2, reloaded.Rides.Count);

                List<FitnessCurvePoint> pmc = reloaded.BuildPmcCurve(today, 90);
                Assert.AreEqual(90, pmc.Count);
                FitnessCurvePoint last = pmc[pmc.Count - 1];
                Assert.Greater(last.CtlFitness, 1.0f);
                Assert.Greater(last.AtlFatigue, last.CtlFitness);
                Assert.Less(last.TsbForm, 0.0f);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }
    }
}
