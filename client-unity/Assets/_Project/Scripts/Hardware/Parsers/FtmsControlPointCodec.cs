using System;

namespace Velo.Hardware.Parsers
{
    public enum FtmsOpCode : byte
    {
        RequestControl = 0x00,
        Reset = 0x01,
        SetTargetPower = 0x05,
        StartOrResume = 0x07,
        StopOrPause = 0x08,
        SetIndoorBikeSimulation = 0x11,
        ResponseCode = 0x80
    }

    public enum FtmsResultCode : byte
    {
        Success = 0x01,
        OpCodeNotSupported = 0x02,
        InvalidParameter = 0x03,
        OperationFailed = 0x04,
        ControlNotPermitted = 0x05
    }

    public readonly struct FtmsControlResponse
    {
        public readonly FtmsOpCode RequestOpCode;
        public readonly FtmsResultCode ResultCode;

        public FtmsControlResponse(FtmsOpCode requestOpCode, FtmsResultCode resultCode)
        {
            RequestOpCode = requestOpCode;
            ResultCode = resultCode;
        }
    }

    /// <summary>
    /// Zero-GC binary encoder/decoder for FTMS Control Point (0x2AD9) and supported ranges (0x2AD5/0x2AD8).
    /// </summary>
    public static class FtmsControlPointCodec
    {
        public static int EncodeRequestControl(Span<byte> buffer)
        {
            if (buffer.Length < 1) return 0;
            buffer[0] = (byte)FtmsOpCode.RequestControl;
            return 1;
        }

        public static int EncodeReset(Span<byte> buffer)
        {
            if (buffer.Length < 1) return 0;
            buffer[0] = (byte)FtmsOpCode.Reset;
            return 1;
        }

        public static int EncodeStartOrResume(Span<byte> buffer)
        {
            if (buffer.Length < 1) return 0;
            buffer[0] = (byte)FtmsOpCode.StartOrResume;
            return 1;
        }

        /// <summary>
        /// Encodes ERG target power (OpCode 0x05 + sint16 LE watts).
        /// </summary>
        public static int EncodeSetTargetPower(Span<byte> buffer, float watts)
        {
            if (buffer.Length < 3) return 0;
            int clamped = (int)Math.Round(Math.Clamp(watts, 0.0f, 4000.0f));
            short raw = (short)clamped;
            buffer[0] = (byte)FtmsOpCode.SetTargetPower;
            buffer[1] = (byte)(raw & 0xFF);
            buffer[2] = (byte)((raw >> 8) & 0xFF);
            return 3;
        }

        /// <summary>
        /// Encodes Indoor Bike Simulation Parameters (OpCode 0x11):
        /// Wind Speed (sint16, 0.001 m/s), Grade (sint16, 0.01 %), Crr (uint8, 0.0001), Cw (uint8, 0.01 kg/m).
        /// Total length: 7 bytes.
        /// </summary>
        public static int EncodeIndoorBikeSimulation(
            Span<byte> buffer,
            float windSpeedMps,
            float gradePct,
            float crr,
            float cwKgPerM)
        {
            if (buffer.Length < 7) return 0;

            short rawWind = (short)Math.Clamp((int)Math.Round(windSpeedMps / 0.001f), short.MinValue, short.MaxValue);
            short rawGrade = (short)Math.Clamp((int)Math.Round(gradePct / 0.01f), short.MinValue, short.MaxValue);
            byte rawCrr = (byte)Math.Clamp((int)Math.Round(crr / 0.0001f), 0, 255);
            byte rawCw = (byte)Math.Clamp((int)Math.Round(cwKgPerM / 0.01f), 0, 255);

            buffer[0] = (byte)FtmsOpCode.SetIndoorBikeSimulation;
            buffer[1] = (byte)(rawWind & 0xFF);
            buffer[2] = (byte)((rawWind >> 8) & 0xFF);
            buffer[3] = (byte)(rawGrade & 0xFF);
            buffer[4] = (byte)((rawGrade >> 8) & 0xFF);
            buffer[5] = rawCrr;
            buffer[6] = rawCw;
            return 7;
        }

        public static bool TryDecodeResponse(ReadOnlySpan<byte> payload, out FtmsControlResponse response)
        {
            response = default;
            if (payload.Length < 3 || payload[0] != (byte)FtmsOpCode.ResponseCode)
            {
                return false;
            }

            response = new FtmsControlResponse((FtmsOpCode)payload[1], (FtmsResultCode)payload[2]);
            return true;
        }

        /// <summary>
        /// Parses Supported Inclination Range (0x2AD5): min (sint16, 0.1%), max (sint16, 0.1%), min increment (uint16, 0.1%).
        /// </summary>
        public static bool TryDecodeInclinationRange(ReadOnlySpan<byte> payload, out float minPct, out float maxPct, out float stepPct)
        {
            minPct = -10.0f;
            maxPct = 20.0f;
            stepPct = 0.1f;
            if (payload.Length < 6) return false;

            minPct = FtmsIndoorBikeDataParser.ReadInt16LE(payload, 0) * 0.1f;
            maxPct = FtmsIndoorBikeDataParser.ReadInt16LE(payload, 2) * 0.1f;
            stepPct = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, 4) * 0.1f;
            return true;
        }

        /// <summary>
        /// Parses Supported Power Range (0x2AD8): min (sint16, 1 W), max (sint16, 1 W), min increment (uint16, 1 W).
        /// </summary>
        public static bool TryDecodePowerRange(ReadOnlySpan<byte> payload, out float minW, out float maxW, out float stepW)
        {
            minW = 0.0f;
            maxW = 2000.0f;
            stepW = 1.0f;
            if (payload.Length < 6) return false;

            minW = FtmsIndoorBikeDataParser.ReadInt16LE(payload, 0);
            maxW = FtmsIndoorBikeDataParser.ReadInt16LE(payload, 2);
            stepW = FtmsIndoorBikeDataParser.ReadUInt16LE(payload, 4);
            return true;
        }
    }
}
