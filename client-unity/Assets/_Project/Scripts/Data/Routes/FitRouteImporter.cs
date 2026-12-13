using System;
using System.Collections.Generic;
using System.IO;

namespace Velo.Core.Data.Routes
{
    /// <summary>
    /// Pure C# binary Garmin .fit route importer [V1]:
    /// Decodes FIT definition &amp; data messages for Global Message 20 (Record) to extract
    /// GPS trackpoints (semicircles -> WGS84 degrees) and altitude into a RoutePackage.
    /// </summary>
    public static class FitRouteImporter
    {
        private const double SemicirclesToDegrees = 180.0 / 2147483648.0; // 180 / 2^31
        private const ushort GlobalMsgRecord = 20;

        private struct FieldDef
        {
            public byte FieldNum;
            public byte Size;
            public byte BaseType;
        }

        private sealed class LocalMessageDef
        {
            public ushort GlobalMsgNum;
            public bool BigEndian;
            public FieldDef[] Fields;
            public int TotalSize;
        }

        public static RoutePackage ImportFromBytes(byte[] fitBytes, string routeName = "FIT Route")
        {
            if (fitBytes == null || fitBytes.Length < 14)
            {
                throw new InvalidDataException("Invalid FIT file: too short.");
            }

            byte headerSize = fitBytes[0];
            if (headerSize < 12 || fitBytes[8] != (byte)'.' || fitBytes[9] != (byte)'F' || fitBytes[10] != (byte)'I' || fitBytes[11] != (byte)'T')
            {
                throw new InvalidDataException("Invalid FIT file header signature.");
            }

            uint dataSize = (uint)(fitBytes[4] | (fitBytes[5] << 8) | (fitBytes[6] << 16) | (fitBytes[7] << 24));
            int endOffset = Math.Min(fitBytes.Length, headerSize + (int)dataSize);
            int offset = headerSize;

            LocalMessageDef[] defs = new LocalMessageDef[16];
            List<GeoPoint> points = new List<GeoPoint>(512);

            while (offset < endOffset)
            {
                byte recordHeader = fitBytes[offset++];
                bool isCompressedTs = (recordHeader & 0x80) != 0;
                bool isDefinition = !isCompressedTs && (recordHeader & 0x40) != 0;
                bool hasDevFields = isDefinition && (recordHeader & 0x20) != 0;
                int localMsgType = isCompressedTs ? ((recordHeader >> 5) & 0x03) : (recordHeader & 0x0F);

                if (isDefinition)
                {
                    if (offset + 5 > endOffset) break;
                    offset++; // reserved
                    byte arch = fitBytes[offset++];
                    bool bigEndian = arch != 0;
                    ushort globalMsg = bigEndian
                        ? (ushort)((fitBytes[offset] << 8) | fitBytes[offset + 1])
                        : (ushort)(fitBytes[offset] | (fitBytes[offset + 1] << 8));
                    offset += 2;

                    byte numFields = fitBytes[offset++];
                    if (offset + numFields * 3 > endOffset) break;

                    FieldDef[] fields = new FieldDef[numFields];
                    int totalSize = 0;
                    for (int i = 0; i < numFields; i++)
                    {
                        fields[i] = new FieldDef
                        {
                            FieldNum = fitBytes[offset++],
                            Size = fitBytes[offset++],
                            BaseType = fitBytes[offset++]
                        };
                        totalSize += fields[i].Size;
                    }

                    if (hasDevFields && offset < endOffset)
                    {
                        byte numDevFields = fitBytes[offset++];
                        for (int i = 0; i < numDevFields && offset + 3 <= endOffset; i++)
                        {
                            offset++; // field num
                            totalSize += fitBytes[offset++];
                            offset++; // dev index
                        }
                    }

                    defs[localMsgType] = new LocalMessageDef
                    {
                        GlobalMsgNum = globalMsg,
                        BigEndian = bigEndian,
                        Fields = fields,
                        TotalSize = totalSize
                    };
                }
                else
                {
                    LocalMessageDef def = defs[localMsgType];
                    if (def == null || offset + def.TotalSize > endOffset) break;

                    if (def.GlobalMsgNum == GlobalMsgRecord)
                    {
                        int fieldOffset = offset;
                        bool hasLat = false, hasLon = false;
                        double latDeg = 0.0, lonDeg = 0.0, elevM = 0.0;

                        for (int i = 0; i < def.Fields.Length; i++)
                        {
                            FieldDef f = def.Fields[i];
                            if (f.FieldNum == 0 && f.Size == 4) // position_lat (sint32 semicircles)
                            {
                                int raw = ReadInt32(fitBytes, fieldOffset, def.BigEndian);
                                if (raw != 0x7FFFFFFF)
                                {
                                    latDeg = raw * SemicirclesToDegrees;
                                    hasLat = true;
                                }
                            }
                            else if (f.FieldNum == 1 && f.Size == 4) // position_long (sint32 semicircles)
                            {
                                int raw = ReadInt32(fitBytes, fieldOffset, def.BigEndian);
                                if (raw != 0x7FFFFFFF)
                                {
                                    lonDeg = raw * SemicirclesToDegrees;
                                    hasLon = true;
                                }
                            }
                            else if (f.FieldNum == 2 && f.Size == 2) // altitude (uint16: /5 - 500)
                            {
                                ushort raw = ReadUInt16(fitBytes, fieldOffset, def.BigEndian);
                                if (raw != 0xFFFF) elevM = raw / 5.0 - 500.0;
                            }
                            else if (f.FieldNum == 78 && f.Size == 4) // enhanced_altitude (uint32: /5 - 500)
                            {
                                uint raw = (uint)ReadInt32(fitBytes, fieldOffset, def.BigEndian);
                                if (raw != 0xFFFFFFFF) elevM = raw / 5.0 - 500.0;
                            }

                            fieldOffset += f.Size;
                        }

                        if (hasLat && hasLon)
                        {
                            points.Add(new GeoPoint(latDeg, lonDeg, elevM));
                        }
                    }

                    offset += def.TotalSize;
                }
            }

            if (points.Count < 2)
            {
                throw new InvalidDataException("FIT file contains fewer than 2 valid GPS record points.");
            }

            List<GeoPoint> deduped = GpxRouteImporter.DeduplicatePoints(points, 2.0);
            return GpxRouteImporter.BuildBasePackage(routeName, deduped);
        }

        private static ushort ReadUInt16(byte[] b, int o, bool bigEndian)
        {
            return bigEndian ? (ushort)((b[o] << 8) | b[o + 1]) : (ushort)(b[o] | (b[o + 1] << 8));
        }

        private static int ReadInt32(byte[] b, int o, bool bigEndian)
        {
            return bigEndian
                ? (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]
                : b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
        }
    }
}
