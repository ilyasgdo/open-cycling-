using System;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Velo.Hardware.AntPlus;
using Velo.Hardware.Parsers;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Velo.Tests.EditMode
{
    public sealed class BleBinaryParsersTests
    {
        [Test]
        public void FtmsIndoorBikeData_ParsesSpeedCadencePowerAndHeartRate()
        {
            // Flags: bit0=0 (Speed present), bit2=1 (Cadence), bit6=1 (Power), bit9=1 (HR) => 0x0244
            // Speed = 36.00 km/h (3600 = 0x0E10), Cadence = 90.5 rpm (181 = 0x00B5), Power = 285 W (0x011D), HR = 158 bpm (0x9E)
            byte[] frame = { 0x44, 0x02, 0x10, 0x0E, 0xB5, 0x00, 0x1D, 0x01, 0x9E };

            Assert.IsTrue(FtmsIndoorBikeDataParser.TryParse(frame, out FtmsIndoorBikeData data));
            Assert.IsTrue(data.HasInstantaneousSpeed);
            Assert.AreEqual(10.0f, data.InstantaneousSpeedMps, 0.01f);
            Assert.IsTrue(data.HasInstantaneousCadence);
            Assert.AreEqual(90.5f, data.InstantaneousCadenceRpm, 0.01f);
            Assert.IsTrue(data.HasInstantaneousPower);
            Assert.AreEqual(285, data.InstantaneousPowerWatts);
            Assert.IsTrue(data.HasHeartRate);
            Assert.AreEqual(158, data.HeartRateBpm);
        }

        [Test]
        public void FtmsControlPoint_EncodesSimAndErgAndDecodesAckResponse()
        {
            byte[] buf = new byte[8];

            // SIM: wind 1.5 m/s (1500 = 0x05DC), grade -4.25% (-425 = 0xFE57), Crr 0.0040 (40 = 0x28), Cw 0.51 (51 = 0x33)
            int simLen = FtmsControlPointCodec.EncodeIndoorBikeSimulation(buf, 1.5f, -4.25f, 0.0040f, 0.51f);
            Assert.AreEqual(7, simLen);
            Assert.AreEqual(0x11, buf[0]);
            Assert.AreEqual(0xDC, buf[1]);
            Assert.AreEqual(0x05, buf[2]);
            Assert.AreEqual(0x57, buf[3]);
            Assert.AreEqual(0xFE, buf[4]);
            Assert.AreEqual(0x28, buf[5]);
            Assert.AreEqual(0x33, buf[6]);

            // ERG: 260 W (0x0104)
            int ergLen = FtmsControlPointCodec.EncodeSetTargetPower(buf, 260f);
            Assert.AreEqual(3, ergLen);
            Assert.AreEqual(0x05, buf[0]);
            Assert.AreEqual(0x04, buf[1]);
            Assert.AreEqual(0x01, buf[2]);

            // Response indication: 0x80, Request=0x11, Result=Success(0x01)
            byte[] ack = { 0x80, 0x11, 0x01 };
            Assert.IsTrue(FtmsControlPointCodec.TryDecodeResponse(ack, out FtmsControlResponse resp));
            Assert.AreEqual(FtmsOpCode.SetIndoorBikeSimulation, resp.RequestOpCode);
            Assert.AreEqual(FtmsResultCode.Success, resp.ResultCode);
        }

        [Test]
        public void HrsMeasurement_Parses8BitAnd16BitAndRrInterval()
        {
            // 8-bit HR = 162 bpm, contact detected, RR = 768/1024 = 0.75 s
            byte[] frame8 = { 0x16, 162, 0x00, 0x03 };
            Assert.IsTrue(HrsMeasurementParser.TryParse(frame8, out HrsMeasurementData d8));
            Assert.AreEqual(162, d8.HeartRateBpm);
            Assert.IsTrue(d8.SensorContactDetected);
            Assert.IsTrue(d8.HasRrInterval);
            Assert.AreEqual(0.75f, d8.LastRrIntervalSeconds, 0.001f);

            // 16-bit HR = 195 bpm (0x00C3)
            byte[] frame16 = { 0x01, 0xC3, 0x00 };
            Assert.IsTrue(HrsMeasurementParser.TryParse(frame16, out HrsMeasurementData d16));
            Assert.AreEqual(195, d16.HeartRateBpm);
        }

        [Test]
        public void CpsAndCsc_ParsePowerAndHandleUint16Rollover()
        {
            // CPS: flags bit0 (balance) + bit5 (crank) => 0x0021, power = 320 W (0x0140), balance = 51.0% (102), crankRevs = 100, crankTime = 2048
            byte[] cpsFrame = { 0x21, 0x00, 0x40, 0x01, 102, 0x64, 0x00, 0x00, 0x08 };
            Assert.IsTrue(CpsPowerParser.TryParse(cpsFrame, out CpsMeasurementData cps));
            Assert.AreEqual(320, cps.InstantaneousPowerWatts);
            Assert.AreEqual(51.0f, cps.PedalBalancePercent, 0.01f);
            Assert.IsTrue(cps.HasCrankData);
            Assert.AreEqual(100, cps.CumulativeCrankRevolutions);

            // Rollover test: prevRevs=65535 -> currRevs=1 (delta=2 revs), prevTime=65000 -> currTime=1000 (delta=1536 ticks = 1.5 s) => 80.0 RPM
            Assert.IsTrue(CscMeasurementParser.TryComputeCadenceRpm(65535, 65000, 1, 1000, out float rpm));
            Assert.AreEqual(80.0f, rpm, 0.05f);
        }

        [Test]
        public void AntFecCodec_EncodesCommandsAndDecodesTrainerPage0x19()
        {
            byte[] page = new byte[8];

            Assert.IsTrue(AntFecCodec.TryEncodeTargetPower(page, 250.25f));
            Assert.AreEqual(0x31, page[0]);
            ushort rawP = (ushort)(page[6] | (page[7] << 8));
            Assert.AreEqual(1001, rawP); // 250.25 * 4

            Assert.IsTrue(AntFecCodec.TryEncodeTrackResistance(page, 8.5f, 0.0040f));
            Assert.AreEqual(0x33, page[0]);
            ushort rawG = (ushort)(page[5] | (page[6] << 8));
            Assert.AreEqual(20850, rawG); // (8.5 + 200) / 0.01
            Assert.AreEqual(80, page[7]); // 0.0040 / 0.00005

            // Decode Page 0x19: cadence = 92 rpm, power = 310 W (0x0136)
            byte[] trainerPage = { 0x19, 42, 92, 0x00, 0x00, 0x36, 0x01, 0x00 };
            Assert.IsTrue(AntFecCodec.TryDecodeSpecificTrainerData(trainerPage, out AntFecTrainerData td));
            Assert.AreEqual(92, td.InstantaneousCadenceRpm);
            Assert.AreEqual(310, td.InstantaneousPowerWatts);
        }

        [Test]
        public void AllBleParsers_AllocateZeroBytesInSteadyState()
        {
            byte[] ftmsFrame = { 0x44, 0x02, 0x10, 0x0E, 0xB5, 0x00, 0x1D, 0x01, 0x9E };
            byte[] hrsFrame = { 0x06, 150 };
            byte[] cpsFrame = { 0x00, 0x00, 0xF0, 0x00 };
            byte[] txBuf = new byte[8];

            // Warmup JIT
            FtmsIndoorBikeDataParser.TryParse(ftmsFrame, out _);
            HrsMeasurementParser.TryParse(hrsFrame, out _);
            CpsPowerParser.TryParse(cpsFrame, out _);
            FtmsControlPointCodec.EncodeIndoorBikeSimulation(txBuf, 0f, 5.5f, 0.004f, 0.51f);

            Assert.That(() =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    FtmsIndoorBikeDataParser.TryParse(ftmsFrame, out _);
                    HrsMeasurementParser.TryParse(hrsFrame, out _);
                    CpsPowerParser.TryParse(cpsFrame, out _);
                    FtmsControlPointCodec.EncodeIndoorBikeSimulation(txBuf, 0f, 5.5f, 0.004f, 0.51f);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
