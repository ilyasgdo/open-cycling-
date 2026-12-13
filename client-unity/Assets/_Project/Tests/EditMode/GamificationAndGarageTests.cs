using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Core.Data.Gamification;
using Velo.Core.Simulation;
using Velo.Core.Simulation.Gamification;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class GamificationAndGarageTests
    {
        [Test]
        public void PacerBubbleAndProgression_ScalesXpMultiplierAndCurrency_ZeroGc()
        {
            ProgressionAndGarageService service = new ProgressionAndGarageService();

            // Ride 250 seconds inside RoboPacer bubble (+5 m ahead of pacer)
            for (int i = 0; i < 250; i++)
            {
                service.RecordRideSlice(10.0, 0.1, 250.0, 1.0, hasNearbyPacer: true, signedDeltaToPacerMeters: 5.0);
            }

            Assert.AreEqual(2.5f, service.PacerBubble.XpMultiplier, 1e-4f, "Must reach x2.5 XP multiplier after 240 s in pacer bubble.");
            Assert.Greater(service.Progression.TotalXp, 50.0);
            Assert.Greater(service.Progression.VirtualCurrency, 500L);

            // Step outside bubble for 8 s -> still protected by 10 s grace window
            service.RecordRideSlice(80.0, 0.0, 250.0, 8.0, hasNearbyPacer: true, signedDeltaToPacerMeters: 40.0);
            Assert.AreEqual(2.5f, service.PacerBubble.XpMultiplier, 1e-4f);

            // Stay outside for 25 more seconds -> decays below x2.5
            service.RecordRideSlice(250.0, 0.0, 250.0, 25.0, hasNearbyPacer: true, signedDeltaToPacerMeters: 40.0);
            Assert.Less(service.PacerBubble.XpMultiplier, 2.5f);

            // Strict 0 B GC Alloc during ride slice accumulation
            TestDelegate tick = () =>
            {
                service.RecordRideSlice(0.18, 0.01, 260.0, 1.0 / 60.0, hasNearbyPacer: true, signedDeltaToPacerMeters: 2.0);
            };
            tick();
            Assert.That(tick, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void SegmentTimer_SubFrameAccuracy_Leaderboard_Jerseys_AndZeroGc()
        {
            SegmentTimerEngine engine = new SegmentTimerEngine();
            Assert.IsTrue(engine.AddSegment(new SegmentDefinition
            {
                Id = 101,
                RouteId = 1,
                Name = "City Boulevard Sprint",
                Type = SegmentType.Sprint,
                StartS = 2000.0,
                EndS = 2400.0,
                ForwardDirection = true
            }));

            // Constant 12.5 m/s across 400 m => exact 32.000 s
            double s = 1995.0;
            double t = 10.0;
            const double dt = 1.0 / 60.0;
            bool finished = false;
            SegmentEffortRecord record = default;

            for (int f = 0; f < 2400; f++)
            {
                double nextS = s + 12.5 * dt;
                double nextT = t + dt;
                if (engine.UpdateRider(1u, true, s, nextS, t, nextT, 400.0f, 10000.0, out SegmentEffortRecord effort))
                {
                    finished = true;
                    record = effort;
                }
                s = nextS;
                t = nextT;
            }

            Assert.IsTrue(finished, "Local rider must complete sprint segment.");
            Assert.AreEqual(32.0, record.ElapsedSeconds, 0.005, "Sub-frame crossing accuracy must be < 0.005 s.");
            Assert.AreEqual(JerseyKind.GreenSprint, engine.GetRiderJersey(1u));

            // Faster remote rider takes Green Jersey
            engine.IngestCompletedEffort(new SegmentEffortRecord
            {
                RiderId = 2u,
                SegmentId = 101,
                ElapsedSeconds = 29.45,
                AvgPowerWatts = 540,
                CompletedAtSec = t + 5.0
            }, isLocalRider: false);

            Assert.AreEqual(JerseyKind.GreenSprint, engine.GetRiderJersey(2u));
            Assert.AreEqual(JerseyKind.None, engine.GetRiderJersey(1u));

            // Strict 0 B GC Alloc on hot-path UpdateRider
            double testS = 2100.0;
            double testT = 500.0;
            TestDelegate updateCall = () =>
            {
                engine.UpdateRider(1u, true, testS, testS + 0.2, testT, testT + dt, 300.0f, 10000.0, out _);
            };
            updateCall();
            Assert.That(updateCall, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void EventCategoriesAndStartingPen_EnforcesCategoriesAndTimeTrialNoDraft()
        {
            Assert.AreEqual(PowerCategory.A, EventCategoryClassifier.Classify(320f, 75f)); // 4.27 W/kg
            Assert.AreEqual(PowerCategory.B, EventCategoryClassifier.Classify(260f, 75f)); // 3.47 W/kg
            Assert.AreEqual(PowerCategory.C, EventCategoryClassifier.Classify(210f, 75f)); // 2.80 W/kg
            Assert.AreEqual(PowerCategory.D, EventCategoryClassifier.Classify(160f, 75f)); // 2.13 W/kg

            // Anti-sandbagging enforcement
            Assert.AreEqual(PowerCategory.A, EventCategoryClassifier.EnforceCategory(PowerCategory.D, 320f, 75f, enforce: true));

            ProgressionAndGarageService svc = new ProgressionAndGarageService();
            EventScheduleEntry ttEvent = new EventScheduleEntry
            {
                EventId = 42,
                Title = "Chrono 15km",
                RouteId = 1,
                Mode = EventMode.TimeTrial,
                StartServerTimeSec = 100.0,
                EnforceCategories = true,
                StaggerIntervalSeconds = 20
            };

            // Stagger index 1 releases at 120.0 s (25 s remaining from t=95 s)
            svc.EnterStartingPen(in ttEvent, 280f, 70f, currentServerTimeSec: 95.0, staggerIndex: 1);
            Assert.IsTrue(svc.StartingPen.IsInPen);
            Assert.IsTrue(svc.StartingPen.IsDraftingDisabled);
            Assert.AreEqual(25.0, svc.StartingPen.CountdownSeconds, 1e-4);

            svc.UpdateStartingPen(25.0);
            Assert.IsFalse(svc.StartingPen.IsInPen);
            Assert.IsTrue(svc.StartingPen.IsReleased);
        }

        [Test]
        public void VirtualGarage_ModifiesVisualAssetIdsAndRealPhysics_AeroFasterFlat_ClimberFaster10Pct()
        {
            RiderProgressionData prog = new RiderProgressionData
            {
                Level = 10,
                TotalXp = 30000.0,
                VirtualCurrency = 500000
            };
            ProgressionAndGarageService garage = new ProgressionAndGarageService(prog);
            CyclistProfileData profile = new CyclistProfileData { WeightKg = 72.0f, HeightCm = 178.0f, FtpWatts = 280.0f };

            // Purchase and equip Aero setup (Frame Aero Blade + Deep 80mm Wheels)
            Assert.IsTrue(garage.TryPurchaseGear("frame_aero_blade"));
            Assert.IsTrue(garage.TryPurchaseGear("wheels_deep_aero80"));
            Assert.IsTrue(garage.TryEquipGear("frame_aero_blade"));
            Assert.IsTrue(garage.TryEquipGear("wheels_deep_aero80"));

            EquippedGearStats aeroStats = garage.BuildEquippedGearStats(out bool aeroIsTt);
            Assert.IsFalse(aeroIsTt);
            Assert.AreEqual(AssetId.Bike_Frame_Aero, aeroStats.FrameAssetId);
            Assert.AreEqual(AssetId.Bike_Wheel_Deep, aeroStats.WheelAssetId);
            RiderPhysicsParams aeroParams = aeroStats.ToRiderPhysicsParams(profile);

            // Purchase and equip Climber setup (Alpe Featherlight + Summit Carbon 28mm)
            Assert.IsTrue(garage.TryPurchaseGear("frame_climber_feather"));
            Assert.IsTrue(garage.TryPurchaseGear("wheels_lightweight_climb"));
            Assert.IsTrue(garage.TryEquipGear("frame_climber_feather"));
            Assert.IsTrue(garage.TryEquipGear("wheels_lightweight_climb"));

            EquippedGearStats climberStats = garage.BuildEquippedGearStats(out bool climberIsTt);
            Assert.IsFalse(climberIsTt);
            Assert.AreEqual(AssetId.Bike_Frame_Climber, climberStats.FrameAssetId);
            Assert.AreEqual(AssetId.Bike_Wheel_Standard, climberStats.WheelAssetId);
            RiderPhysicsParams climberParams = climberStats.ToRiderPhysicsParams(profile);

            // Simulate 90 seconds at equal 250 W on FLAT (0% grade)
            double aeroFlatKmh = SimulateSteadySpeedKmh(aeroParams, grade: 0.0f, powerWatts: 250.0f);
            double climberFlatKmh = SimulateSteadySpeedKmh(climberParams, grade: 0.0f, powerWatts: 250.0f);

            // Simulate 90 seconds at equal 250 W on 10% CLIMB
            double aeroClimbKmh = SimulateSteadySpeedKmh(aeroParams, grade: 0.10f, powerWatts: 250.0f);
            double climberClimbKmh = SimulateSteadySpeedKmh(climberParams, grade: 0.10f, powerWatts: 250.0f);

            Debug.Log($"[Phase07 Garage Physics] Flat 0% @250W: Aero={aeroFlatKmh:F2} km/h vs Climber={climberFlatKmh:F2} km/h (delta={aeroFlatKmh - climberFlatKmh:+0.00} km/h) | Climb 10% @250W: Climber={climberClimbKmh:F2} km/h vs Aero={aeroClimbKmh:F2} km/h (delta={climberClimbKmh - aeroClimbKmh:+0.00} km/h)");

            Assert.Greater(aeroFlatKmh, climberFlatKmh + 1.5, "Aero setup must be measurably faster on flat 0% at equal 250 W.");
            Assert.Greater(climberClimbKmh, aeroClimbKmh + 0.2, "Lighter Climber setup must be measurably faster on 10% climb at equal 250 W.");
        }

        private static double SimulateSteadySpeedKmh(RiderPhysicsParams parameters, float grade, float powerWatts)
        {
            RiderSimState state = new RiderSimState
            {
                RiderId = 1,
                S = 0.0,
                SpeedMps = 5.0f,
                PowerWatts = powerWatts,
                CadenceRpm = 90.0f
            };
            RiderInputState input = new RiderInputState { PowerWatts = powerWatts, CadenceRpm = 90.0f };
            RoadSample road = RoadSample.FlatAsphalt;
            road.Grade = grade;

            const double dt = 1.0 / 60.0;
            for (int i = 0; i < 90 * 60; i++)
            {
                CyclistPhysicsSolver.Step(ref state, in parameters, in input, in road, EnvironmentSample.Calm, dt, 100000.0);
            }
            return state.SpeedMps * 3.6;
        }
    }
}
