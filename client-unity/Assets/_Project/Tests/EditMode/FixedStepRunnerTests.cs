using NUnit.Framework;
using Velo.Core.Simulation;

namespace Velo.Tests.EditMode
{
    public sealed class FixedStepRunnerTests
    {
        [Test]
        public void FixedStepRunner_AccumulatesAndProducesExact60HzTicks()
        {
            FixedStepRunner runner = new FixedStepRunner();
            int executed = 0;

            // 1.0 second split across 100 variable 10ms frames should run exactly 60 fixed ticks
            for (int i = 0; i < 100; i++)
            {
                runner.Advance(0.01, _ => executed++);
            }

            Assert.AreEqual(60, executed);
            Assert.AreEqual(60UL, runner.TickCount);
            Assert.GreaterOrEqual(runner.Alpha, 0.0f);
            Assert.Less(runner.Alpha, 1.0f);
        }

        [Test]
        public void FixedStepRunner_ClampsHugeFrameSpikesToAvoidSpiralOfDeath()
        {
            FixedStepRunner runner = new FixedStepRunner(maxSubstepsPerFrame: 4);
            int executed = 0;

            int steps = runner.Advance(5.0, _ => executed++);

            Assert.AreEqual(4, steps);
            Assert.AreEqual(4, executed);
            Assert.Less(runner.Alpha, 1.0f);
        }
    }
}
