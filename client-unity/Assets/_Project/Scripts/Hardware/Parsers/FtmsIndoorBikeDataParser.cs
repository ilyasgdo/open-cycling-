using System;

namespace Velo.Hardware.Parsers
{
    public struct FtmsIndoorBikeData
    {
        public bool HasInstantaneousSpeed;
        public float InstantaneousSpeedMps;

        public bool HasInstantaneousCadence;
        public float InstantaneousCadenceRpm;

        public bool HasResistanceLevel;
        public short ResistanceLevel;

        public bool HasInstantaneousPower;
        public short InstantaneousPowerWatts;

        public bool HasHeartRate;
        public byte HeartRateBpm;
    }

    /// <summary>
    /// Strict Bluetooth SIG FTMS Indoor Bike Data (0x2AD2) binary parser.
    /// Zero managed allocations (ReadOnlySpan&lt;byte&gt;).
    /// </summary>
    public static class FtmsIndoorBikeDataParser
    {
        public static bool TryParse(ReadOnlySpan<byte> payload, out FtmsIndoorBikeData data)
        {
            data = default;
            if (payload.Length < 2)
            {
                return false;
            }

            ushort flags = (ushort)(payload[0] | (payload[1] << 8));
            int offset = 2;

            // Bit 0 = More Data (inverted): 0 => Instantaneous Speed IS present (uint16, 0.01 km/h)
            if ((flags & (1 << 0)) == 0)
            {
                if (offset + 2 > payload.Length) return false;
                ushort rawSpeed = ReadUInt16LE(payload, offset);
                offset += 2;
                data.HasInstantaneousSpeed = true;
                data.InstantaneousSpeedMps = (rawSpeed * 0.01f) / 3.6f;
            }

            // Bit 1 = Average Speed Present (uint16, 0.01 km/h)
            if ((flags & (1 << 1)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                offset += 2;
            }

            // Bit 2 = Instantaneous Cadence Present (uint16, 0.5 rpm)
            if ((flags & (1 << 2)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                ushort rawCadence = ReadUInt16LE(payload, offset);
                offset += 2;
                data.HasInstantaneousCadence = true;
                data.InstantaneousCadenceRpm = rawCadence * 0.5f;
            }

            // Bit 3 = Average Cadence Present (uint16, 0.5 rpm)
            if ((flags & (1 << 3)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                offset += 2;
            }

            // Bit 4 = Total Distance Present (uint24, 1 m)
            if ((flags & (1 << 4)) != 0)
            {
                if (offset + 3 > payload.Length) return false;
                offset += 3;
            }

            // Bit 5 = Resistance Level Present (sint16)
            if ((flags & (1 << 5)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                data.ResistanceLevel = ReadInt16LE(payload, offset);
                offset += 2;
                data.HasResistanceLevel = true;
            }

            // Bit 6 = Instantaneous Power Present (sint16, 1 W)
            if ((flags & (1 << 6)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                data.InstantaneousPowerWatts = ReadInt16LE(payload, offset);
                offset += 2;
                data.HasInstantaneousPower = true;
            }

            // Bit 7 = Average Power Present (sint16, 1 W)
            if ((flags & (1 << 7)) != 0)
            {
                if (offset + 2 > payload.Length) return false;
                offset += 2;
            }

            // Bit 8 = Expended Energy Present (Total uint16 + Per Hour uint16 + Per Minute uint8 = 5 bytes)
            if ((flags & (1 << 8)) != 0)
            {
                if (offset + 5 > payload.Length) return false;
                offset += 5;
            }

            // Bit 9 = Heart Rate Present (uint8, 1 bpm)
            if ((flags & (1 << 9)) != 0)
            {
                if (offset + 1 > payload.Length) return false;
                data.HeartRateBpm = payload[offset];
                offset += 1;
                data.HasHeartRate = true;
            }

            return true;
        }

        internal static ushort ReadUInt16LE(ReadOnlySpan<byte> span, int offset)
        {
            return (ushort)(span[offset] | (span[offset + 1] << 8));
        }

        internal static short ReadInt16LE(ReadOnlySpan<byte> span, int offset)
        {
            return (short)(span[offset] | (span[offset + 1] << 8));
        }

        internal static uint ReadUInt32LE(ReadOnlySpan<byte> span, int offset)
        {
            return (uint)(span[offset]
                | (span[offset + 1] << 8)
                | (span[offset + 2] << 16)
                | (span[offset + 3] << 24));
        }
    }
}
