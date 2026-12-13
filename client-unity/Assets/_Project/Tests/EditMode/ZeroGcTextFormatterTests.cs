using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class ZeroGcTextFormatterTests
    {
        [Test]
        public void Formatter_ProducesExactStringsForIntFixedAndTimer()
        {
            ZeroGcTextFormatter fmt = new ZeroGcTextFormatter(64);

            fmt.Clear().AppendInt(245).AppendLiteral(" W");
            Assert.IsTrue(fmt.SequenceEquals("245 W"));

            fmt.Clear().AppendFixed(3.75f, 2).AppendLiteral(" W/kg");
            Assert.IsTrue(fmt.SequenceEquals("3.75 W/kg"));

            fmt.Clear().AppendTimerMmSs(125);
            Assert.IsTrue(fmt.SequenceEquals("02:05"));

            fmt.Clear().AppendInt(-42);
            Assert.IsTrue(fmt.SequenceEquals("-42"));
        }

        [Test]
        public void Formatter_AllocatesZeroBytesInSteadyState()
        {
            ZeroGcTextFormatter fmt = new ZeroGcTextFormatter(128);

            TestDelegate runLoop = () =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    fmt.Clear()
                        .AppendLiteral("FPS: ")
                        .AppendFixed(59.8f, 1)
                        .AppendLiteral(" | W: ")
                        .AppendInt(280 + (i % 50))
                        .AppendLiteral(" | T: ")
                        .AppendTimerMmSs(i);
                }
            };

            // Warmup JIT on the exact delegate
            runLoop();

            Assert.That(runLoop, Is.Not.AllocatingGCMemory());
        }
    }
}
