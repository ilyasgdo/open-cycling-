using System;

namespace Velo.Hardware.Parsers
{
    public struct CscMeasurementData
    {
        public bool HasWheelData;
        public uint CumulativeWheelRevolutions;
        public ushort LastWheelEventTime1024;

        public bool HasCrankData;
        public ushort CumulativeCrankRevolutions;
        public ushort LastCrankEventTime1024;
    }

    /// <summary>
    /// Bluetooth SIG Cycling Speed and Cadence (0x2A5B) Zero-GC binary parser
    /// with uint16 rollover-safe speed and cadence calculators.
    /// </summary>
    public static class CscMeasurementParser
    {
        public static bool TryParse(ReadOnlySpan<byte> payload, out CscMeasurementData data)
        {
            data = default;
            if (payload.Length < 1)
            {
                return false;
            }

            byte flags = payload[0];
            int offset = 1;

            // Bit 0: Wheel Revolution Data Present (uint32 + uint16)
            if ((flags & (1 << 0)) != 0)
            {
                if (offset + 6 > payload.Length) return false;
                data.CumulativeWheelRevolutions = FtmsIndoorBikeDataParser.ReadUInt32LE(payload, offset);
                data.LastWheelEventTime1024 = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset + 4);
                data.HasWheelData = true;
                offset += 6;
            }

            // Bit 1: Crank Revolution Data Present (uint16 + uint16)
            if ((flags & (1 << 1)) != 0)
            {
                if (offset + 4 > payload.Length) return false;
                data.CumulativeCrankRevolutions = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset);
                data.LastCrankEventTime1024 = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, offset + 2);
                data.HasCrankData = true;
            }

            return true;
        }

        /// <summary>
        /// Computes cadence in RPM handling 16-bit counter &amp; 1/1024s timestamp rollover cleanly.
        /// </summary>
        public static bool TryComputeCadenceRpm(
            ushort prevRevs,
            ushort prevTime1024,
            ushort currRevs,
            ushort currTime1024,
            out float cadenceRpm)
        {
            cadenceRpm = 0.0f;
            int deltaRevs = (currRevs - prevRevs) & 0xFFFF;
            int deltaTime = (currTime1024 - prevTime1024) & 0xFFFF;

            if (deltaRevs == 0 || deltaTime == 0)
            {
                return false;
            }

            float dtSeconds = deltaTime / 1024.0f;
            float rpm = (deltaRevs / dtSeconds) * 60.0f;
            if (rpm < 0.0f || rpm > 250.0f)
            {
                return false;
            }

            cadenceRpm = rpm;
            return true;
        }

        public static bool TryComputeWheelSpeedMps(
            uint prevRevs,
            ushort prevTime1024,
            uint currRevs,
            ushort currTime1024,
            float wheelCircumferenceMeters,
            out float speedMps)
        {
            speedMps = 0.0f;
            if (currRevs <= prevRevs)
            {
                return false;
            }

            uint deltaRevs = currRevs - prevRevs;
            int deltaTime = (currTime1024 - prevTime1024) & 0xFFFF;
            if (deltaTime == 0)
            {
                return false;
            }

            float dtSeconds = deltaTime / 1024.0f;
            speedMps = (deltaRevs * wheelCircumferenceMeters) / dtSeconds;
            return true;
        }
    }
}
