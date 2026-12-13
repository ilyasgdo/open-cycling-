using System;
using NUnit.Framework;
using Velo.Core.Data;
using Velo.Core.Simulation;

namespace Velo.Tests.EditMode
{
    public sealed class CyclistPhysicsTests
    {
        private static (RiderSimState finalState, bool sawSupertuck, bool sawBraking) RunScenario(
            float powerWatts,
            float cadenceRpm,
            float grade,
            float altitudeMeters,
            RoadSurfaceType surface,
            float initialSpeedMps,
            float durationSeconds,
            float curvatureInvM = 0.0f,
            float draftFactor = 0.0f,
            float headwindMps = 0.0f)
        {
            RiderSimState state = new RiderSimState
            {
                RiderId = 1,
                S = 0.0,
                LateralOffsetD = 0.0f,
                SpeedMps = initialSpeedMps,
                PowerWatts = powerWatts,
                CadenceRpm = cadenceRpm,
                Grade = grade,
                DraftFactor = draftFactor,
                LeanAngleRad = 0.0f,
                PostureFlags = RiderPostureFlags.None
            };

            RiderPhysicsParams rider = RiderPhysicsParams.Default;
            RiderInputState input = new RiderInputState { PowerWatts = powerWatts, CadenceRpm = cadenceRpm };
            RoadSample road = new RoadSample
            {
                Grade = grade,
                AltitudeMeters = altitudeMeters,
                CurvatureInvMeters = curvatureInvM,
                LookaheadCurvatureAbs = Math.Abs(curvatureInvM),
                RoadWidthMeters = 7.0f,
                Surface = surface
            };
            EnvironmentSample env = new EnvironmentSample { HeadwindMps = headwindMps };

            int ticks = (int)Math.Round(durationSeconds * PhysicsConstantsData.FixedHz);
            bool sawSupertuck = false;
            bool sawBraking = false;

            for (int i = 0; i < ticks; i++)
            {
                CyclistPhysicsSolver.Step(ref state, in rider, in input, in road, in env, PhysicsConstantsData.FixedDt, 0.0);
                if ((state.PostureFlags & RiderPostureFlags.Supertuck) != 0) sawSupertuck = true;
                if ((state.PostureFlags & RiderPostureFlags.Braking) != 0) sawBraking = true;
            }

            return (state, sawSupertuck, sawBraking);
        }

        [TestCase("flat_200w", 200f, 85f, 0.00f, 0f, RoadSurfaceType.Asphalt, 9.0f, 120f, 9.4288f, 9.4289f)]
        [TestCase("flat_300w", 300f, 90f, 0.00f, 0f, RoadSurfaceType.Asphalt, 10.0f, 120f, 10.9434f, 10.9434f)]
        [TestCase("flat_400w", 400f, 95f, 0.00f, 0f, RoadSurfaceType.Asphalt, 12.0f, 120f, 12.1377f, 12.1377f)]
        [TestCase("climb_5pct_250w", 250f, 80f, 0.05f, 500f, RoadSurfaceType.Asphalt, 5.0f, 60f, 5.0200f, 5.0200f)]
        [TestCase("climb_10pct_280w", 280f, 72f, 0.10f, 1200f, RoadSurfaceType.Asphalt, 3.0f, 60f, 3.1763f, 3.1763f)]
        [TestCase("climb_15pct_300w", 300f, 65f, 0.15f, 1800f, RoadSurfaceType.Asphalt, 2.0f, 60f, 2.3431f, 2.3431f)]
        [TestCase("cobblestone_250w", 250f, 85f, 0.00f, 0f, RoadSurfaceType.Cobblestone, 8.0f, 120f, 9.5367f, 9.5368f)]
        public void SteadyStateVectors_MatchAnalyticalWithinHalfPercent_AndRustParityWithin1cmPerSec(
            string id, float power, float cadence, float grade, float alt, RoadSurfaceType surface,
            float initV, float durS, float expectedSimV, float analyticalV)
        {
            var (state, _, _) = RunScenario(power, cadence, grade, alt, surface, initV, durS);

            double analyticalErrPct = Math.Abs(state.SpeedMps - analyticalV) / analyticalV * 100.0;
            Assert.Less(analyticalErrPct, 0.5, $"{id}: analytical error {analyticalErrPct:F4}% >= 0.5%");
            Assert.AreEqual(expectedSimV, state.SpeedMps, 0.01f, $"{id}: C#/Rust parity tolerance 0.01 m/s exceeded");
        }

        [Test]
        public void Descent6Pct_ActivatesSupertuckAndReducesDrag()
        {
            var (state, sawSupertuck, _) = RunScenario(
                powerWatts: 0f, cadenceRpm: 0f, grade: -0.06f, altitudeMeters: 800f,
                surface: RoadSurfaceType.Asphalt, initialSpeedMps: 16.5f, durationSeconds: 60f);

            Assert.IsTrue(sawSupertuck, "Expected automatic supertuck on -6% descent above 57 km/h with 0 cadence.");
            Assert.AreEqual(17.6076f, state.SpeedMps, 0.01f);
        }

        [Test]
        public void SprintAccelerationFromZero_ProducesRealisticSpeedWithoutNaNOrSpike()
        {
            var (state, _, _) = RunScenario(
                powerWatts: 800f, cadenceRpm: 105f, grade: 0.0f, altitudeMeters: 0f,
                surface: RoadSurfaceType.Asphalt, initialSpeedMps: 0.0f, durationSeconds: 10f);

            Assert.AreEqual(11.8689f, state.SpeedMps, 0.02f);
            Assert.Greater(state.S, 75.0);
        }

        [Test]
        public void TightCornerR25m_TriggersAutomaticBrakingAndLeanAngle()
        {
            var (state, _, sawBraking) = RunScenario(
                powerWatts: 200f, cadenceRpm: 80f, grade: 0.0f, altitudeMeters: 0f,
                surface: RoadSurfaceType.Asphalt, initialSpeedMps: 18.0f, durationSeconds: 5f,
                curvatureInvM: 0.04f);

            Assert.IsTrue(sawBraking, "Expected automatic corner braking at R = 25 m when entering at 18 m/s.");
            Assert.LessOrEqual(state.SpeedMps, 14.44f);
            Assert.Greater(Math.Abs(state.LeanAngleRad), 0.1f);
        }

        [Test]
        public void SteepClimbZeroPower_StopsCleanlyWithoutRollingBackwards()
        {
            var (state, _, _) = RunScenario(
                powerWatts: 0f, cadenceRpm: 0f, grade: 0.12f, altitudeMeters: 0f,
                surface: RoadSurfaceType.Asphalt, initialSpeedMps: 1.5f, durationSeconds: 10f);

            Assert.AreEqual(0.0f, state.SpeedMps, 1e-5f);
            Assert.GreaterOrEqual(state.S, 0.0);
        }

        [Test]
        public void Determinism_TwoIdenticalRunsOver3600TicksProduceBitIdenticalResults()
        {
            var (a, _, _) = RunScenario(265f, 88f, 0.03f, 400f, RoadSurfaceType.Gravel, 4.0f, 60f);
            var (b, _, _) = RunScenario(265f, 88f, 0.03f, 400f, RoadSurfaceType.Gravel, 4.0f, 60f);

            Assert.AreEqual(a.S, b.S, 0.0);
            Assert.AreEqual(a.SpeedMps, b.SpeedMps, 0.0f);
        }
    }
}
