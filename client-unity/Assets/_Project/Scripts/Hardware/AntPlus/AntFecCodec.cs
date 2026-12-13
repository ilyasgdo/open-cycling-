using System;

namespace Velo.Hardware.AntPlus
{
    public enum AntFecPage : byte
    {
        GeneralFeData = 0x10,
        SpecificTrainerData = 0x19,
        TargetPower = 0x31,
        TrackResistance = 0x33
    }

    public struct AntFecGeneralData
    {
        public float SpeedMps;
        public byte HeartRateBpm;
        public bool HeartRateValid;
    }

    public struct AntFecTrainerData
    {
        public byte EventCount;
        public byte InstantaneousCadenceRpm;
        public bool CadenceValid;
        public ushort InstantaneousPowerWatts;
        public bool PowerValid;
    }

    /// <summary>
    /// ANT+ FE-C (Fitness Equipment Control) 8-byte page Zero-GC binary codec.
    /// Supports desktop USB ANT+ stick integration (pages 0x10, 0x19, 0x31, 0x33).
    /// </summary>
    public static class AntFecCodec
    {
        public static bool TryDecodeGeneralFeData(ReadOnlySpan<byte> page8, out AntFecGeneralData data)
        {
            data = default;
            if (page8.Length < 8 || page8[0] != (byte)AntFecPage.GeneralFeData)
            {
                return false;
            }

            ushort rawSpeed = (ushort)(page8[4] | (page8[5] << 8));
            if (rawSpeed != 0xFFFF)
            {
                data.SpeedMps = rawSpeed * 0.001f;
            }

            if (page8[6] != 0xFF)
            {
                data.HeartRateBpm = page8[6];
                data.HeartRateValid = true;
            }

            return true;
        }

        public static bool TryDecodeSpecificTrainerData(ReadOnlySpan<byte> page8, out AntFecTrainerData data)
        {
            data = default;
            if (page8.Length < 8 || page8[0] != (byte)AntFecPage.SpecificTrainerData)
            {
                return false;
            }

            data.EventCount = page8[1];
            if (page8[2] != 0xFF)
            {
                data.InstantaneousCadenceRpm = page8[2];
                data.CadenceValid = true;
            }

            // Instantaneous Power is 12-bit unsigned across byte 5 (LSB) and lower nibble of byte 6 (MSB)
            ushort rawPower = (ushort)(page8[5] | ((page8[6] & 0x0F) << 8));
            if (rawPower != 0x0FFF)
            {
                data.InstantaneousPowerWatts = rawPower;
                data.PowerValid = true;
            }

            return true;
        }

        /// <summary>
        /// Encodes ANT+ FE-C Page 0x31 (Target Power, 0.25 W resolution in bytes 6-7 LE).
        /// </summary>
        public static bool TryEncodeTargetPower(Span<byte> page8, float targetWatts)
        {
            if (page8.Length < 8) return false;
            ushort raw = (ushort)Math.Clamp((int)Math.Round(targetWatts * 4.0f), 0, 4000);
            page8[0] = (byte)AntFecPage.TargetPower;
            page8[1] = 0xFF;
            page8[2] = 0xFF;
            page8[3] = 0xFF;
            page8[4] = 0xFF;
            page8[5] = 0xFF;
            page8[6] = (byte)(raw & 0xFF);
            page8[7] = (byte)((raw >> 8) & 0xFF);
            return true;
        }

        /// <summary>
        /// Encodes ANT+ FE-C Page 0x33 (Track Resistance):
        /// Grade in 0.01% units with +200.00% offset (bytes 5-6 LE), Crr in 5e-5 units (byte 7).
        /// </summary>
        public static bool TryEncodeTrackResistance(Span<byte> page8, float gradePct, float crr)
        {
            if (page8.Length < 8) return false;
            float clampedGrade = Math.Clamp(gradePct, -200.0f, 200.0f);
            ushort rawGrade = (ushort)Math.Clamp((int)Math.Round((clampedGrade + 200.0f) / 0.01f), 0, 40000);
            byte rawCrr = (byte)Math.Clamp((int)Math.Round(crr / 0.00005f), 0, 254);

            page8[0] = (byte)AntFecPage.TrackResistance;
            page8[1] = 0xFF;
            page8[2] = 0xFF;
            page8[3] = 0xFF;
            page8[4] = 0xFF;
            page8[5] = (byte)(rawGrade & 0xFF);
            page8[6] = (byte)((rawGrade >> 8) & 0xFF);
            page8[7] = rawCrr;
            return true;
        }
    }
}
