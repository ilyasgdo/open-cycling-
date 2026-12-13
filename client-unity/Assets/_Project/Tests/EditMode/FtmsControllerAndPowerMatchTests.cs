using System;
using NUnit.Framework;
using Velo.Core.Data;
using Velo.Hardware;

namespace Velo.Tests.EditMode
{
    public sealed class FtmsControllerAndPowerMatchTests
    {
        [Test]
        public void GeoidVE200_ResolvesProfile_ThrottlesCommands_AndAppliesSimAndErg()
        {
            using (MockBleTransport mock = new MockBleTransport())
            using (SensorHub hub = new SensorHub(mock, isMockMode: true))
            {
                hub.PairDevice(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);
                Assert.AreEqual("Geoid VE200", hub.FtmsController.ActiveQuirks.ProfileName);

                // Tick through RequestControl -> StartOrResume handshake
                for (int i = 0; i < 20; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }

                Assert.IsTrue(hub.TrainerController.HasControl, "Geoid VE200 must grant FTMS control.");

                // Rapidly spam tiny grade changes below 0.1% deadband -> should send only 1 SIM command
                int sentBefore = hub.FtmsController.CommandsSentCount;
                hub.SetSimParameters(6.00f, 0.004f, 0.51f, 0f);
                hub.Tick(0.35f);
                hub.SetSimParameters(6.03f, 0.004f, 0.51f, 0f);
                hub.Tick(0.35f);
                hub.SetSimParameters(6.05f, 0.004f, 0.51f, 0f);
                hub.Tick(0.35f);

                Assert.AreEqual(sentBefore + 1, hub.FtmsController.CommandsSentCount, "Deadband + throttling must avoid flooding BLE.");
                Assert.AreEqual(6.00f, mock.LastSimGradePct, 0.02f);

                // Switch to ERG 240 W
                hub.SetErgTargetPower(240f);
                for (int i = 0; i < 20; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }
                Assert.IsTrue(mock.IsErgMode);
                Assert.AreEqual(240f, mock.LastErgTargetWatts, 1.0f);
            }
        }

        [Test]
        public void BleMicroDropout_AutoReconnectsAndReacquiresControlPoint()
        {
            using (MockBleTransport mock = new MockBleTransport())
            using (SensorHub hub = new SensorHub(mock, isMockMode: true))
            {
                hub.PairDevice(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);

                for (int i = 0; i < 15; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }
                hub.SetErgTargetPower(215f);
                for (int i = 0; i < 10; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }
                Assert.IsTrue(hub.TrainerController.HasControl);

                // Simulate 1.2 s BLE dropout
                mock.SimulateTrainerDropout(1.2f);
                hub.Tick(0.1f);
                Assert.AreEqual(SensorConnectionState.Reconnecting, hub.CurrentTelemetry.TrainerState);

                // Advance 4 seconds -> must reconnect automatically, re-acquire control, and restore ERG 215 W
                for (int i = 0; i < 40; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }

                Assert.AreEqual(SensorConnectionState.Connected, hub.CurrentTelemetry.TrainerState);
                Assert.IsTrue(hub.TrainerController.HasControl, "Control Point must be re-acquired automatically after reconnect.");
                Assert.IsTrue(mock.IsErgMode);
                Assert.AreEqual(215f, mock.LastErgTargetWatts, 1.0f);
            }
        }

        [Test]
        public void PowerMatch_ConvergesExternalCpsPedalsToTargetWithin3Watts()
        {
            using (MockBleTransport mock = new MockBleTransport())
            using (SensorHub hub = new SensorHub(mock, isMockMode: true))
            {
                // External power meter reads 15 W lower than trainer (typical drivetrain loss)
                mock.SetExternalPowerBias(-15.0f);

                hub.PairDevice(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);
                hub.PairDevice(SensorSlot.PowerMeter, MockBleTransport.MockPowerMeterId, MockBleTransport.MockPowerMeterName);
                hub.SetPowerMatchEnabled(true);

                // Handshake
                for (int i = 0; i < 15; i++)
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }

                // Request 250 W ERG -> Power Match must drive trainer ~265 W so external CPS reads ~250 W
                hub.SetErgTargetPower(250f);
                for (int i = 0; i < 200; i++) // 20 seconds
                {
                    mock.Tick(0.1f);
                    hub.Tick(0.1f);
                }

                Assert.IsTrue(hub.CurrentTelemetry.IsPowerMatchActive);
                Assert.AreEqual(250.0f, hub.CurrentTelemetry.ExternalPowerWatts, 3.5f);
                Assert.Greater(mock.LastErgTargetWatts, 258.0f, "Trainer ERG target should compensate for -15 W drivetrain offset.");
            }
        }

        [Test]
        public void CyclistProfileAndEquippedGear_FeedRiderPhysicsParamsAndZonesCorrectly()
        {
            CyclistProfileData profile = new CyclistProfileData
            {
                WeightKg = 68.0f,
                HeightCm = 178.0f,
                FtpWatts = 280.0f,
                MaxHeartRateBpm = 190
            };
            EquippedGearStats aeroBike = new EquippedGearStats
            {
                FrameMassKg = 5.6f,
                WheelsetMassKg = 1.4f,
                CombinedCdA = 0.285f
            };

            RiderPhysicsParams p = aeroBike.ToRiderPhysicsParams(profile);
            Assert.AreEqual(68.0f, p.RiderMassKg, 0.01f);
            Assert.AreEqual(7.0f, p.BikeMassKg, 0.01f);
            Assert.AreEqual(0.285f, p.BaseCdA, 0.001f);
            Assert.AreEqual(PowerZone.Z4_LactateThreshold, profile.GetPowerZone(280f));
            Assert.AreEqual(HeartRateZone.Z4_Threshold, profile.GetHeartRateZone(162f));
        }

        [Test]
        public void PairedDevicesStore_PersistsAndAutoConnectsSavedDevicesOnLaunch()
        {
            string tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"velo_paired_{Guid.NewGuid():N}.json");
            try
            {
                PairedDevicesStore writer = new PairedDevicesStore(tempFile);
                writer.SaveSlot(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);
                writer.SaveSlot(SensorSlot.HeartRate, MockBleTransport.MockHrId, MockBleTransport.MockHrName);

                PairedDevicesStore reader = new PairedDevicesStore(tempFile);
                using (MockBleTransport mock = new MockBleTransport())
                using (SensorHub hub = new SensorHub(mock, isMockMode: true))
                {
                    int autoCount = reader.AutoConnectSavedDevices(hub);
                    Assert.AreEqual(2, autoCount);
                    hub.Tick(0.1f);
                    Assert.AreEqual(SensorConnectionState.Connected, hub.CurrentTelemetry.TrainerState);
                    Assert.AreEqual(SensorConnectionState.Connected, hub.CurrentTelemetry.HeartRateState);
                }
            }
            finally
            {
                if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
            }
        }
    }
}
