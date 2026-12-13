using System.Reflection;
using NUnit.Framework;
using Velo.Core.Data;
using Velo.Core.Simulation;

namespace Velo.Tests.EditMode
{
    public sealed class SimulationDecouplingTests
    {
        [Test]
        public void SimulationAssembly_DoesNotReferencePresentationOrAddressablesOrUI()
        {
            Assembly simAssembly = typeof(SimulationWorld).Assembly;
            AssemblyName[] referenced = simAssembly.GetReferencedAssemblies();

            string[] forbidden =
            {
                "Velo.Presentation",
                "Unity.Addressables",
                "Unity.RenderPipelines.Universal.Runtime",
                "Unity.TextMeshPro",
                "UnityEngine.UI"
            };

            for (int i = 0; i < referenced.Length; i++)
            {
                string refName = referenced[i].Name;
                for (int f = 0; f < forbidden.Length; f++)
                {
                    Assert.AreNotEqual(
                        forbidden[f],
                        refName,
                        $"Velo.Core.Simulation MUST NOT reference {forbidden[f]}");
                }
            }
        }

        [Test]
        public void DataAssembly_HasZeroUnityEngineReferences()
        {
            Assembly dataAssembly = typeof(AssetId).Assembly;
            AssemblyName[] referenced = dataAssembly.GetReferencedAssemblies();

            for (int i = 0; i < referenced.Length; i++)
            {
                string refName = referenced[i].Name;
                Assert.IsFalse(
                    refName.StartsWith("UnityEngine") || refName.StartsWith("Unity."),
                    $"Velo.Core.Data MUST remain pure C# without Unity references, found: {refName}");
            }
        }

        [Test]
        public void SimulationWorld_RunsHeadlessAndDeterministically()
        {
            using (SimulationWorld worldA = new SimulationWorld(100, 1000.0))
            using (SimulationWorld worldB = new SimulationWorld(100, 1000.0))
            {
                worldA.InitializeSandboxPeloton(100);
                worldB.InitializeSandboxPeloton(100);

                for (int tick = 0; tick < 120; tick++)
                {
                    worldA.StepSingleFixedTick(FixedStepRunner.FixedDt);
                    worldB.StepSingleFixedTick(FixedStepRunner.FixedDt);
                }

                Assert.AreEqual(100, worldA.ActiveRiderCount);
                for (int i = 0; i < 100; i++)
                {
                    Assert.AreEqual(worldA.CurrentStates[i].S, worldB.CurrentStates[i].S, 0.0);
                    Assert.AreEqual(worldA.CurrentStates[i].SpeedMps, worldB.CurrentStates[i].SpeedMps, 0.0f);
                }
            }
        }
    }
}
