using System;

namespace Velo.Hardware.Parsers
{
    public struct CpsMeasurementData
    {
        public short InstantaneousPowerWatts;
        public bool HasPedalBalance;
        public float PedalBalancePercent;
        public bool HasCrankData;
        public ushort CumulativeCrankRevolutions;
        public ushort LastCrankEventTime1024;
    }

    /// <summary>
    /// Bluetooth SIG Cycling Power Measurement (0x2A63) Zero-GC binary parser.
    /// Supports external power meters and crank-revolution cadence extraction.
    /// </summary>
    public static class CpsPowerParser
    {
        public static bool TryParse(ReadOnlySpan<byte> payload, out CpsMeasurementData data)
        {
            data = default;
            if (payload.Length < 4)
            {
                return false;
            }

            ushort flags = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, 0);
            data.InstantaneousPowerWatts = FtmsIndoorBikeDataParser.ReadInt16LE(payload, 2);
            int offset = 4;

            // Bit 0: Pedal Power Balance Present (uint8, 0.5%)
            if ((flags & (1 << 0)) != 0)
            {
                if (offset + 1 > payload.Length) return false;
                data.PedalBalancePercent = payload[offset] * 0.5f;
                data.HasPedalBalance = true;
                offset += 1;
            }

            // Bit 2: Accumulated Torque Present (uint16)
            if ((flags & (1 << 2)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                offset += 2;
            }

            // Bit 4: Wheel Revolution Data Present (uint32 + uint16 = 6 bytes)
            if ((flags & (1 << 4)) != 0)
            {
                if (offset + 6 > payload.Length) return false;
                offset += 6;
            }

            // Bit 5: Crank Revolution Data Present (uint16 + uint16 = 4 bytes)
            if ((flags & (1 << 5)) != 0)
            {
                if (offset + 4 > payload.Length) return false;
                data.CumulativeCrankRevolutions = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset);
                data.LastCrankEventTime1024 = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset + 2);
                data.HasCrankData = true;
            }

            return true;
        }
    }
}
