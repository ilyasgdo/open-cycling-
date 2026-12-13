using System;
using System.Collections.Generic;
using System.IO;
using Velo.Core.Data.Analytics;

namespace Velo.Core.Data.Export
{
    /// <summary>
    /// Spec-compliant binary Garmin FIT (Protocol 2.0) Activity exporter.
    /// Writes FileId (0), Event (21), Record (20, 1 Hz GPS semicircles + altitude + speed + power + cadence + HR + grade),
    /// Lap (19), Session (18, NP/IF/TSS/D+/work), Activity (34), plus Header &amp; File Garmin CRC-16.
    /// </summary>
    public static class FitActivityExporter
    {
        // Garmin FIT epoch: 1989-12-31 00:00:00 UTC (631065600 seconds after Unix epoch 1970-01-01)
        public const long FitEpochUnixOffset = 631065600L;
        private const double DegreesToSemicircles = 2147483648.0 / 180.0;

        private static readonly ushort[] CrcTable =
        {
            0x0000, 0xCC01, 0xD801, 0x1400, 0xF001, 0x3C00, 0x2800, 0xE401,
            0xA001, 0x6C00, 0x7800, 0xB401, 0x5000, 0x9C01, 0x8801, 0x4400
        };

        // Local message indices
        private const byte LocalFileId = 0;
        private const byte LocalEvent = 1;
        private const byte LocalRecord = 2;
        private const byte LocalLap = 3;
        private const byte LocalSession = 4;
        private const byte LocalActivity = 5;

        // FIT Base Types
        private const byte TypeEnum = 0x00;
        private const byte TypeUint8 = 0x02;
        private const byte TypeSint16 = 0x83;
        private const byte TypeUint16 = 0x84;
        private const byte TypeSint32 = 0x85;
        private const byte TypeUint32 = 0x86;
        private const byte TypeUint32z = 0x8C;

        public static byte[] ExportToBytes(
            IReadOnlyList<ActivitySample> samples,
            IReadOnlyList<ActivityLap> laps,
            in RideLoadMetrics metrics,
            float totalElevationGainMeters)
        {
            if (samples == null || samples.Count == 0)
            {
                throw new ArgumentException("Cannot export FIT file with 0 samples.", nameof(samples));
            }

            using (MemoryStream dataStream = new MemoryStream(samples.Count * 32 + 512))
            using (BinaryWriter w = new BinaryWriter(dataStream))
            {
                uint startFitTs = ToFitTimestamp(samples[0].UnixTimestampSeconds);
                uint endFitTs = ToFitTimestamp(samples[samples.Count - 1].UnixTimestampSeconds);
                uint elapsedMs = (uint)Math.Max(1000L, (samples[samples.Count - 1].UnixTimestampSeconds - samples[0].UnixTimestampSeconds) * 1000L);

                // 1. FileId (Global Msg 0)
                WriteDefinition(w, LocalFileId, 0, new (byte num, byte size, byte type)[]
                {
                    (0, 1, TypeEnum),     // type = 4 (activity)
                    (1, 2, TypeUint16),   // manufacturer = 255 (development)
                    (2, 2, TypeUint16),   // product = 1
                    (3, 4, TypeUint32z),  // serial_number
                    (4, 4, TypeUint32)    // time_created
                });
                w.Write(LocalFileId);
                w.Write((byte)4);
                w.Write((ushort)255);
                w.Write((ushort)1);
                w.Write((uint)100001);
                w.Write(startFitTs);

                // 2. Event (Global Msg 21): timer start
                WriteDefinition(w, LocalEvent, 21, new (byte, byte, byte)[]
                {
                    (253, 4, TypeUint32), // timestamp
                    (0, 1, TypeEnum),     // event = 0 (timer)
                    (1, 1, TypeEnum)      // event_type = 0 (start) / 4 (stop_all)
                });
                w.Write(LocalEvent);
                w.Write(startFitTs);
                w.Write((byte)0);
                w.Write((byte)0);

                // 3. Record (Global Msg 20): 1 Hz telemetry
                WriteDefinition(w, LocalRecord, 20, new (byte, byte, byte)[]
                {
                    (253, 4, TypeUint32), // timestamp
                    (0, 4, TypeSint32),   // position_lat (semicircles)
                    (1, 4, TypeSint32),   // position_long (semicircles)
                    (78, 4, TypeUint32),  // enhanced_altitude (scale 5, offset 500)
                    (5, 4, TypeUint32),   // distance (scale 100 -> cm)
                    (73, 4, TypeUint32),  // enhanced_speed (scale 1000 -> mm/s)
                    (7, 2, TypeUint16),   // power (watts)
                    (4, 1, TypeUint8),    // cadence (rpm)
                    (3, 1, TypeUint8),    // heart_rate (bpm)
                    (9, 2, TypeSint16)    // grade (scale 100 -> 0.01%)
                });

                for (int i = 0; i < samples.Count; i++)
                {
                    ActivitySample s = samples[i];
                    w.Write(LocalRecord);
                    w.Write(ToFitTimestamp(s.UnixTimestampSeconds));
                    w.Write(ToSemicircles(s.LatitudeDeg));
                    w.Write(ToSemicircles(s.LongitudeDeg));
                    w.Write((uint)Math.Clamp((long)Math.Round((s.AltitudeMeters + 500.0) * 5.0), 0L, uint.MaxValue));
                    w.Write((uint)Math.Clamp((long)Math.Round(s.DistanceMeters * 100.0), 0L, uint.MaxValue));
                    w.Write((uint)Math.Clamp((long)Math.Round(s.SpeedMps * 1000.0), 0L, uint.MaxValue));
                    w.Write((ushort)Math.Clamp((int)Math.Round(s.PowerWatts), 0, 65534));
                    w.Write((byte)Math.Clamp((int)Math.Round(s.CadenceRpm), 0, 254));
                    w.Write((byte)Math.Clamp((int)Math.Round(s.HeartRateBpm), 0, 254));
                    w.Write((short)Math.Clamp((int)Math.Round(s.GradeFraction * 10000.0f), short.MinValue, short.MaxValue));
                }

                // Event: timer stop_all
                w.Write(LocalEvent);
                w.Write(endFitTs);
                w.Write((byte)0);
                w.Write((byte)4);

                // 4. Lap (Global Msg 19)
                WriteDefinition(w, LocalLap, 19, new (byte, byte, byte)[]
                {
                    (253, 4, TypeUint32), // timestamp
                    (2, 4, TypeUint32),   // start_time
                    (7, 4, TypeUint32),   // total_elapsed_time (ms)
                    (8, 4, TypeUint32),   // total_timer_time (ms)
                    (9, 4, TypeUint32),   // total_distance (cm)
                    (19, 2, TypeUint16),  // avg_power
                    (20, 2, TypeUint16),  // max_power
                    (15, 1, TypeUint8),   // avg_heart_rate
                    (17, 1, TypeUint8)    // avg_cadence
                });

                if (laps != null && laps.Count > 0)
                {
                    for (int i = 0; i < laps.Count; i++)
                    {
                        ActivityLap lap = laps[i];
                        uint lapMs = (uint)Math.Max(1000L, (long)Math.Round(lap.ElapsedSeconds * 1000.0));
                        w.Write(LocalLap);
                        w.Write(ToFitTimestamp(lap.EndUnixTimestamp));
                        w.Write(ToFitTimestamp(lap.StartUnixTimestamp));
                        w.Write(lapMs);
                        w.Write(lapMs);
                        w.Write((uint)Math.Clamp((long)Math.Round(lap.DistanceMeters * 100.0), 0L, uint.MaxValue));
                        w.Write((ushort)Math.Clamp((int)Math.Round(lap.AveragePowerWatts), 0, 65534));
                        w.Write((ushort)Math.Clamp((int)Math.Round(lap.MaxPowerWatts), 0, 65534));
                        w.Write((byte)Math.Clamp((int)Math.Round(lap.AverageHeartRateBpm), 0, 254));
                        w.Write((byte)Math.Clamp((int)Math.Round(lap.AverageCadenceRpm), 0, 254));
                    }
                }

                // 5. Session (Global Msg 18)
                float totalDist = samples[samples.Count - 1].DistanceMeters;
                WriteDefinition(w, LocalSession, 18, new (byte, byte, byte)[]
                {
                    (253, 4, TypeUint32), // timestamp
                    (2, 4, TypeUint32),   // start_time
                    (5, 1, TypeEnum),     // sport = 2 (cycling)
                    (6, 1, TypeEnum),     // sub_sport = 6 (indoor_cycling)
                    (7, 4, TypeUint32),   // total_elapsed_time (ms)
                    (8, 4, TypeUint32),   // total_timer_time (ms)
                    (9, 4, TypeUint32),   // total_distance (cm)
                    (22, 2, TypeUint16),  // total_ascent (m)
                    (20, 2, TypeUint16),  // avg_power (W)
                    (34, 2, TypeUint16),  // normalized_power (W)
                    (35, 2, TypeUint16),  // training_stress_score (scale 10)
                    (36, 2, TypeUint16),  // intensity_factor (scale 1000)
                    (48, 4, TypeUint32)   // total_work (Joules)
                });
                w.Write(LocalSession);
                w.Write(endFitTs);
                w.Write(startFitTs);
                w.Write((byte)2); // Cycling
                w.Write((byte)6); // Indoor Cycling
                w.Write(elapsedMs);
                w.Write(elapsedMs);
                w.Write((uint)Math.Clamp((long)Math.Round(totalDist * 100.0), 0L, uint.MaxValue));
                w.Write((ushort)Math.Clamp((int)Math.Round(totalElevationGainMeters), 0, 65534));
                w.Write((ushort)Math.Clamp((int)Math.Round(metrics.AveragePowerWatts), 0, 65534));
                w.Write((ushort)Math.Clamp((int)Math.Round(metrics.NormalizedPowerWatts), 0, 65534));
                w.Write((ushort)Math.Clamp((int)Math.Round(metrics.TrainingStressScore * 10.0f), 0, 65534));
                w.Write((ushort)Math.Clamp((int)Math.Round(metrics.IntensityFactor * 1000.0f), 0, 65534));
                w.Write((uint)Math.Clamp((long)Math.Round(metrics.TotalWorkKj * 1000.0), 0L, uint.MaxValue));

                // 6. Activity (Global Msg 34)
                WriteDefinition(w, LocalActivity, 34, new (byte, byte, byte)[]
                {
                    (253, 4, TypeUint32), // timestamp
                    (0, 4, TypeUint32),   // total_timer_time (ms)
                    (1, 2, TypeUint16),   // num_sessions = 1
                    (2, 1, TypeEnum)      // type = 0 (manual)
                });
                w.Write(LocalActivity);
                w.Write(endFitTs);
                w.Write(elapsedMs);
                w.Write((ushort)1);
                w.Write((byte)0);

                w.Flush();
                byte[] dataBytes = dataStream.ToArray();
                return WrapWithFitHeaderAndCrc(dataBytes);
            }
        }

        public static void ExportToFile(
            string outputFilePath,
            IReadOnlyList<ActivitySample> samples,
            IReadOnlyList<ActivityLap> laps,
            in RideLoadMetrics metrics,
            float totalElevationGainMeters)
        {
            byte[] bytes = ExportToBytes(samples, laps, in metrics, totalElevationGainMeters);
            string dir = Path.GetDirectoryName(outputFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllBytes(outputFilePath, bytes);
        }

        public static ushort ComputeFitCrc(ReadOnlySpan<byte> data)
        {
            ushort crc = 0;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                ushort tmp = CrcTable[crc & 0xF];
                crc = (ushort)((crc >> 4) & 0x0FFF);
                crc = (ushort)(crc ^ tmp ^ CrcTable[b & 0xF]);

                tmp = CrcTable[crc & 0xF];
                crc = (ushort)((crc >> 4) & 0x0FFF);
                crc = (ushort)(crc ^ tmp ^ CrcTable[(b >> 4) & 0xF]);
            }
            return crc;
        }

        private static byte[] WrapWithFitHeaderAndCrc(byte[] dataBytes)
        {
            const int headerSize = 14;
            byte[] file = new byte[headerSize + dataBytes.Length + 2];

            file[0] = headerSize; // Header size
            file[1] = 0x20;       // Protocol version 2.0
            file[2] = 0x4E;       // Profile version 2126 (21.26) LSB
            file[3] = 0x08;       // Profile version MSB

            uint dataSize = (uint)dataBytes.Length;
            file[4] = (byte)(dataSize & 0xFF);
            file[5] = (byte)((dataSize >> 8) & 0xFF);
            file[6] = (byte)((dataSize >> 16) & 0xFF);
            file[7] = (byte)((dataSize >> 24) & 0xFF);

            file[8] = (byte)'.';
            file[9] = (byte)'F';
            file[10] = (byte)'I';
            file[11] = (byte)'T';

            ushort headerCrc = ComputeFitCrc(new ReadOnlySpan<byte>(file, 0, 12));
            file[12] = (byte)(headerCrc & 0xFF);
            file[13] = (byte)((headerCrc >> 8) & 0xFF);

            Buffer.BlockCopy(dataBytes, 0, file, headerSize, dataBytes.Length);

            ushort fileCrc = ComputeFitCrc(new ReadOnlySpan<byte>(file, 0, headerSize + dataBytes.Length));
            file[headerSize + dataBytes.Length] = (byte)(fileCrc & 0xFF);
            file[headerSize + dataBytes.Length + 1] = (byte)((fileCrc >> 8) & 0xFF);

            return file;
        }

        private static void WriteDefinition(BinaryWriter w, byte localMsgType, ushort globalMsgNum, (byte num, byte size, byte type)[] fields)
        {
            w.Write((byte)(0x40 | (localMsgType & 0x0F))); // Definition header
            w.Write((byte)0);                              // Reserved
            w.Write((byte)0);                              // Architecture: 0 = Little Endian
            w.Write(globalMsgNum);
            w.Write((byte)fields.Length);
            for (int i = 0; i < fields.Length; i++)
            {
                w.Write(fields[i].num);
                w.Write(fields[i].size);
                w.Write(fields[i].type);
            }
        }

        private static uint ToFitTimestamp(long unixSeconds)
        {
            long fit = unixSeconds - FitEpochUnixOffset;
            return fit > 0 ? (uint)fit : 0u;
        }

        private static int ToSemicircles(double degrees)
        {
            return (int)Math.Round(degrees * DegreesToSemicircles);
        }
    }
}
