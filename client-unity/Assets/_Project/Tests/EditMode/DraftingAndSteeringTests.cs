using System;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Core.Simulation;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class DraftingAndSteeringTests
    {
        [Test]
        public void DirectWheelDrafting_ReducesCdABetween25And35Percent()
        {
            using (SimulationWorld world = new SimulationWorld(2, 5000.0))
            {
                world.SetActiveRiderCount(2);
                RoadSample flat = RoadSample.FlatAsphalt;

                // Rider 0 leads at s=100 m; Rider 1 sits 1.8 m behind on the same lateral line at ~40 km/h (11.1 m/s)
                RiderSimState leader = new RiderSimState { RiderId = 1, S = 100.0, LateralOffsetD = 1.0f, SpeedMps = 11.1f };
                RiderSimState follower = new RiderSimState { RiderId = 2, S = 98.2, LateralOffsetD = 1.0f, SpeedMps = 11.1f };

                world.SetRiderState(0, leader);
                world.SetRiderState(1, follower);
                world.SetRiderParams(0, RiderPhysicsParams.Default);
                world.SetRiderParams(1, RiderPhysicsParams.Default);
                world.SetRiderInput(0, new RiderInputState { PowerWatts = 310f, CadenceRpm = 90f });
                world.SetRiderInput(1, new RiderInputState { PowerWatts = 230f, CadenceRpm = 90f });
                world.SetUniformRoadSample(flat);

                // Run 2 seconds so smoothed DraftFactor converges
                for (int i = 0; i < 120; i++)
                {
                    world.StepSingleFixedTick(FixedStepRunner.FixedDt);
                }

                float followerDraft = world.CurrentStates[1].DraftFactor;
                float leaderDraft = world.CurrentStates[0].DraftFactor;

                Assert.GreaterOrEqual(followerDraft, 0.25f, $"Expected >= 25% draft reduction in direct wheel, got {followerDraft:P1}");
                Assert.LessOrEqual(followerDraft, 0.35f, $"Expected <= 35% single-rider draft reduction, got {followerDraft:P1}");
                Assert.Less(leaderDraft, 0.01f, "Leader should not receive draft.");
            }
        }

        [Test]
        public void Drafting_IsZeroOutsideConeOrInTimeTrialMode()
        {
            using (SimulationWorld world = new SimulationWorld(3, 5000.0))
            {
                world.SetActiveRiderCount(3);
                RiderPhysicsParams ttParams = RiderPhysicsParams.Default;
                ttParams.IsTimeTrial = 1;

                // Rider 0 leads; Rider 1 is 20 m behind (outside 15 m cone); Rider 2 is 1.5 m behind in TT mode
                world.SetRiderState(0, new RiderSimState { RiderId = 1, S = 100.0, LateralOffsetD = 0.0f, SpeedMps = 11.0f });
                world.SetRiderState(1, new RiderSimState { RiderId = 2, S = 80.0, LateralOffsetD = 0.0f, SpeedMps = 11.0f });
                world.SetRiderState(2, new RiderSimState { RiderId = 3, S = 98.5, LateralOffsetD = 0.0f, SpeedMps = 11.0f });

                world.SetRiderParams(0, RiderPhysicsParams.Default);
                world.SetRiderParams(1, RiderPhysicsParams.Default);
                world.SetRiderParams(2, ttParams);

                for (int i = 0; i < 3; i++)
                {
                    world.SetRiderInput(i, new RiderInputState { PowerWatts = 300f, CadenceRpm = 90f });
                }
                world.SetUniformRoadSample(RoadSample.FlatAsphalt);

                for (int t = 0; t < 60; t++)
                {
                    world.StepSingleFixedTick(FixedStepRunner.FixedDt);
                }

                Assert.AreEqual(0.0f, world.CurrentStates[1].DraftFactor, 1e-4f, "Rider 20 m behind must get 0 draft.");
                Assert.AreEqual(0.0f, world.CurrentStates[2].DraftFactor, 1e-4f, "Time Trial rider must get 0 draft.");
            }
        }

        [Test]
        public void PelotonBlobEffect_ProvidesStrongerDraftThanSingleLeader()
        {
            using (SimulationWorld singleWorld = new SimulationWorld(2, 5000.0))
            using (SimulationWorld pelotonWorld = new SimulationWorld(10, 5000.0))
            {
                singleWorld.SetActiveRiderCount(2);
                singleWorld.SetRiderState(0, new RiderSimState { RiderId = 1, S = 100.0, LateralOffsetD = 0.0f, SpeedMps = 11.0f });
                singleWorld.SetRiderState(1, new RiderSimState { RiderId = 2, S = 98.0, LateralOffsetD = 0.0f, SpeedMps = 11.0f });
                for (int i = 0; i < 2; i++)
                {
                    singleWorld.SetRiderParams(i, RiderPhysicsParams.Default);
                    singleWorld.SetRiderInput(i, new RiderInputState { PowerWatts = 280f, CadenceRpm = 90f });
                }
                singleWorld.SetUniformRoadSample(RoadSample.FlatAsphalt);

                pelotonWorld.SetActiveRiderCount(10);
                for (int i = 0; i < 10; i++)
                {
                    // 9 leaders packed ahead of rider index 9
                    double s = 100.0 - i * 1.4;
                    pelotonWorld.SetRiderState(i, new RiderSimState { RiderId = (uint)(i + 1), S = s, LateralOffsetD = 0.0f, SpeedMps = 11.0f });
                    pelotonWorld.SetRiderParams(i, RiderPhysicsParams.Default);
                    pelotonWorld.SetRiderInput(i, new RiderInputState { PowerWatts = 280f, CadenceRpm = 90f });
                }
                pelotonWorld.SetUniformRoadSample(RoadSample.FlatAsphalt);

                for (int t = 0; t < 120; t++)
                {
                    singleWorld.StepSingleFixedTick(FixedStepRunner.FixedDt);
                    pelotonWorld.StepSingleFixedTick(FixedStepRunner.FixedDt);
                }

                float singleDraft = singleWorld.CurrentStates[1].DraftFactor;
                float pelotonDraft = pelotonWorld.CurrentStates[9].DraftFactor;

                Assert.Greater(pelotonDraft, singleDraft, "Peloton blob effect must yield higher draft than a single leader.");
                Assert.LessOrEqual(pelotonDraft, PhysicsConstantsData.DraftPelotonMaxReduction + 1e-4f);
            }
        }

        [Test]
        public void FasterRider_OvertakesLaterallyWithoutBlockingAndStaysOnRoad()
        {
            using (SimulationWorld world = new SimulationWorld(2, 5000.0))
            {
                world.SetActiveRiderCount(2);
                RoadSample road = RoadSample.FlatAsphalt; // 7 m wide -> maxOffset ~2.95 m

                world.SetRiderState(0, new RiderSimState { RiderId = 1, S = 50.0, LateralOffsetD = 1.0f, SpeedMps = 8.0f });
                world.SetRiderState(1, new RiderSimState { RiderId = 2, S = 47.5, LateralOffsetD = 1.0f, SpeedMps = 12.0f });

                world.SetRiderParams(0, RiderPhysicsParams.Default);
                world.SetRiderParams(1, RiderPhysicsParams.Default);
                world.SetRiderInput(0, new RiderInputState { PowerWatts = 140f, CadenceRpm = 80f });
                world.SetRiderInput(1, new RiderInputState { PowerWatts = 400f, CadenceRpm = 95f });
                world.SetUniformRoadSample(road);

                bool shiftedLaterally = false;
                for (int t = 0; t < 180; t++)
                {
                    world.StepSingleFixedTick(FixedStepRunner.FixedDt);
                    RiderSimState fast = world.CurrentStates[1];
                    if (Math.Abs(fast.LateralOffsetD - 1.0f) > 0.25f)
                    {
                        shiftedLaterally = true;
                    }
                    Assert.LessOrEqual(Math.Abs(fast.LateralOffsetD), 3.0f, "Rider left drivable road width.");
                }

                Assert.IsTrue(shiftedLaterally, "Faster rider should steer laterally to overtake cleanly.");
                Assert.Greater(world.CurrentStates[1].S, world.CurrentStates[0].S, "Faster rider must pass slower rider without blocking.");
            }
        }

        [Test]
        public void Peloton100Riders_ExecutesCleanlyAndAllocatesZeroBytesInSteadyState()
        {
            using (SimulationWorld world = new SimulationWorld(100, 2000.0))
            {
                world.InitializeSandboxPeloton(100);

                // Warmup JIT/Burst
                for (int i = 0; i < 10; i++)
                {
                    world.StepSingleFixedTick(FixedStepRunner.FixedDt);
                }

                Assert.That(() =>
                {
                    for (int i = 0; i < 60; i++)
                    {
                        world.StepSingleFixedTick(FixedStepRunner.FixedDt);
                    }
                }, Is.Not.AllocatingGCMemory());
                Assert.Greater(world.CurrentStates[0].S, 0.0);
            }
        }
    }
}
