using System;

namespace Velo.Hardware.Parsers
{
    public struct HrsMeasurementData
    {
        public ushort HeartRateBpm;
        public bool SensorContactSupported;
        public bool SensorContactDetected;
        public bool HasEnergyExpended;
        public ushort EnergyExpendedKj;
        public bool HasRrInterval;
        public float LastRrIntervalSeconds;
    }

    /// <summary>
    /// Bluetooth SIG Heart Rate Measurement (0x2A37) Zero-GC binary parser.
    /// </summary>
    public static class HrsMeasurementParser
    {
        public static bool TryParse(ReadOnlySpan<byte> payload, out HrsMeasurementData data)
        {
            data = default;
            if (payload.Length < 2)
            {
                return false;
            }

            byte flags = payload[0];
            bool is16Bit = (flags & 0x01) != 0;
            byte contactBits = (byte)((flags >> 1) & 0x03);
            data.SensorContactSupported = (contactBits & 0x02) != 0;
            data.SensorContactDetected = contactBits == 0x03;

            int offset = 1;
            if (is16Bit)
            {
                if (offset + 2 > payload.Length) return false;
                data.HeartRateBpm = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset);
                offset += 2;
            }
            else
            {
                data.HeartRateBpm = payload[offset];
                offset += 1;
            }

            // Bit 3 = Energy Expended present (uint16, kJ)
            if ((flags & (1 << 3)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                data.EnergyExpendedKj = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset);
                data.HasEnergyExpended = true;
                offset += 2;
            }

            // Bit 4 = RR-Interval present (one or more uint16 in 1/1024 s)
            if ((flags & (1 << 4)) != 0)
            {
                while (offset + 2 <= payload.Length)
                {
                    ushort rawRr = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset);
                    offset += 2;
                    data.LastRrIntervalSeconds = rawRr / 1024.0f;
                    data.HasRrInterval = true;
                }
            }

            return true;
        }
    }
}
