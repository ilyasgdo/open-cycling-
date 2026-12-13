using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Velo.Core.Data;
using Velo.Presentation.CameraRig;
using Velo.Presentation.Pooling;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class SprintDVisualAndCameraTests
    {
        [Test]
        public void RideCameraController_CyclesAll6Modes_WithZeroGcAlloc()
        {
            GameObject camObj = new GameObject("TestRideCamera");
            try
            {
                Camera cam = camObj.AddComponent<Camera>();
                RideCameraController rig = new RideCameraController();

                float3 pos = new float3(10f, 5f, 20f);
                float3 fwd = new float3(0f, 0f, 1f);
                float3 up = new float3(0f, 1f, 0f);

                for (int i = 0; i < 6; i++)
                {
                    Assert.AreEqual((RideCameraMode)i, rig.Mode);
                    rig.UpdateCamera(cam, in pos, in fwd, in up, 11.0f, 1.0f / 60.0f);
                    rig.CycleMode();
                }
                Assert.AreEqual(RideCameraMode.FollowThirdPerson, rig.Mode);

                // Strictly 0 B GC Alloc during ride camera updates
                TestDelegate updateCall = () => rig.UpdateCamera(cam, in pos, in fwd, in up, 11.0f, 1.0f / 60.0f);
                updateCall();
                Assert.That(updateCall, Is.Not.AllocatingGCMemory());
            }
            finally
            {
                Object.DestroyImmediate(camObj);
            }
        }

        [Test]
        public void RideCameraController_CreatesTrue3DClimbAndDescentPerception()
        {
            GameObject camObj = new GameObject("TestSlopeCamera");
            try
            {
                Camera cam = camObj.AddComponent<Camera>();
                RideCameraController flatRig = new RideCameraController();
                RideCameraController climbRig = new RideCameraController();
                RideCameraController descentRig = new RideCameraController();

                float3 pos = new float3(0f, 100f, 0f);
                float3 up = new float3(0f, 1f, 0f);

                // Flat 0%
                float3 flatFwd = new float3(0f, 0f, 1f);
                float3 flatAhead = new float3(0f, 100f, 26f);
                flatRig.UpdateCamera(cam, in pos, in flatFwd, in up, 9.0f, 1.0f / 60.0f, 0.0f, in flatAhead);
                float flatY = cam.transform.position.y;
                float flatRoadScreenY = cam.WorldToViewportPoint(new Vector3(0f, 100f, 26f)).y;

                // Steep Climb +12%
                float3 climbFwd = math.normalize(new float3(0f, 0.12f, 1f));
                float3 climbAhead = new float3(0f, 100f + 26f * 0.12f, 26f);
                climbRig.UpdateCamera(cam, in pos, in climbFwd, in up, 5.0f, 1.0f / 60.0f, 0.12f, in climbAhead);
                float climbY = cam.transform.position.y;
                float climbRoadScreenY = cam.WorldToViewportPoint(new Vector3(0f, 100f + 26f * 0.12f, 26f)).y;

                // Steep Descent -10%
                float3 descFwd = math.normalize(new float3(0f, -0.10f, 1f));
                float3 descAhead = new float3(0f, 100f - 26f * 0.10f, 26f);
                descentRig.UpdateCamera(cam, in pos, in descFwd, in up, 16.0f, 1.0f / 60.0f, -0.10f, in descAhead);
                float descY = cam.transform.position.y;

                Assert.Less(climbY, flatY - 0.3f, "Camera must drop lower behind the rider on steep climbs to accentuate 3D slope rise.");
                Assert.Greater(climbRoadScreenY, flatRoadScreenY + 0.04f, "Road ahead must visually rise higher in the viewport on a 12% climb!");
                Assert.Greater(descY, flatY + 0.25f, "Camera must elevate slightly on descents to open the valley plunge.");
            }
            finally
            {
                Object.DestroyImmediate(camObj);
            }
        }

        [Test]
        public void RiderVisualObserver_ArticulatedRig_SpinsWheelsAndCranks_WithZeroGcAlloc()
        {
            GameObject root = new GameObject("TestArticulatedRider");
            try
            {
                RiderVisualObserver obs = root.AddComponent<RiderVisualObserver>();
                GameObject pivot = new GameObject("BikeBodyPivot");
                pivot.transform.SetParent(root.transform, false);
                GameObject fw = new GameObject("FrontWheelSpin");
                fw.transform.SetParent(pivot.transform, false);
                GameObject crank = new GameObject("CrankPivot");
                crank.transform.SetParent(pivot.transform, false);
                GameObject torso = new GameObject("RiderUpperBody");
                torso.transform.SetParent(pivot.transform, false);
                torso.transform.localPosition = new Vector3(0f, 1.06f, -0.16f);

                obs.Bind(42u);
                float3 pos = new float3(0f, 0f, 0f);
                float3 fwd = new float3(0f, 0f, 1f);
                float3 up = new float3(0f, 1f, 0f);
                RiderSimState st = new RiderSimState
                {
                    RiderId = 42u,
                    SpeedMps = 10.0f,
                    CadenceRpm = 90.0f,
                    PowerWatts = 320.0f,
                    Grade = 0.08f // Triggers out-of-saddle climbing animation
                };

                obs.ApplyPose(in pos, in fwd, in up, in st);
                Assert.AreNotEqual(Quaternion.identity, fw.transform.localRotation, "Front wheel must spin.");
                Assert.AreNotEqual(Quaternion.identity, crank.transform.localRotation, "Crankset must rotate.");

                TestDelegate poseCall = () => obs.ApplyPose(in pos, in fwd, in up, in st);
                poseCall();
                Assert.That(poseCall, Is.Not.AllocatingGCMemory());
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
