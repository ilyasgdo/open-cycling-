using System;
using System.Buffers.Binary;
using System.Text;
using Unity.Mathematics;
using Velo.Core.Data;

namespace Velo.Network.Protocol
{
    public enum PacketType : byte
    {
        ClientHello = 1,
        ServerWelcome = 2,
        ClientInputTick = 3,
        WorldSnapshot = 4,
        RiderMetadataBatch = 5,
        SegmentEvent = 6,
        EventStartSync = 7
    }

    public struct PacketHeader
    {
        public ushort Version;
        public PacketType Type;
        public byte Flags;
        public uint Seq;
        public uint ServerTick;
    }

    /// <summary>
    /// Quantized 16-byte rider state mirrored 1:1 with Rust `velo_protocol::CompactRiderState`.
    /// </summary>
    public struct CompactRiderState
    {
        public uint RiderId;
        public uint SCentimeters;
        public short DMillimeters;
        public ushort SpeedCmPerSec;
        public ushort PowerWatts;
        public byte CadenceRpm;
        public byte PostureFlags;

        public double SMeters => SCentimeters * 0.01;
        public float DMeters => DMillimeters * 0.001f;
        public float SpeedMps => SpeedCmPerSec * 0.01f;

        public static CompactRiderState FromMetric(
            uint riderId,
            double sMeters,
            float dMeters,
            float speedMps,
            ushort powerWatts,
            byte cadenceRpm,
            byte postureFlags)
        {
            double clampedS = math.clamp(math.round(math.max(0.0, sMeters) * 100.0), 0.0, uint.MaxValue);
            float clampedD = math.clamp(math.round(dMeters * 1000.0f), short.MinValue, short.MaxValue);
            float clampedV = math.clamp(math.round(math.max(0.0f, speedMps) * 100.0f), 0.0f, ushort.MaxValue);

            return new CompactRiderState
            {
                RiderId = riderId,
                SCentimeters = (uint)clampedS,
                DMillimeters = (short)clampedD,
                SpeedCmPerSec = (ushort)clampedV,
                PowerWatts = powerWatts,
                CadenceRpm = cadenceRpm,
                PostureFlags = postureFlags
            };
        }

        public RiderSimState ToRiderSimState()
        {
            return new RiderSimState
            {
                RiderId = RiderId,
                S = SMeters,
                LateralOffsetD = DMeters,
                SpeedMps = SpeedMps,
                PowerWatts = PowerWatts,
                CadenceRpm = CadenceRpm,
                Grade = 0.0f,
                DraftFactor = (PostureFlags & (byte)RiderPostureFlags.Drafting) != 0 ? 0.25f : 0.0f,
                LeanAngleRad = 0.0f,
                PostureFlags = (RiderPostureFlags)(PostureFlags & 0x0F)
            };
        }
    }

    public struct ClientHelloPacket
    {
        public uint RouteId;
        public byte PreferredAoiLimit;
        public ushort RiderMassKgX10;
        public ushort BikeMassKgX10;
        public ushort BaseCdaX1000;
        public bool IsTimeTrial;
        public byte CountryCode0;
        public byte CountryCode1;
        public ushort BikeAssetId;
        public ushort JerseyAssetId;
        public string AuthToken;
        public string DisplayName;
    }

    public struct ServerWelcomePacket
    {
        public uint AssignedRiderId;
        public uint RouteId;
        public uint TrackLengthCm;
        public ulong ServerTimeMs;
        public byte TickRateHz;
        public byte AoiLimit;

        public double TrackLengthMeters => TrackLengthCm * 0.01;
    }

    public struct ClientInputTickPacket
    {
        public uint RiderId;
        public uint ClientTimeMs;
        public ushort PowerWatts;
        public byte CadenceRpm;
        public byte HeartRateBpm;
        public byte RiderFlags;
        public uint PredictedSCentimeters;
        public short PredictedDMillimeters;
    }

    public struct SegmentEventPacket
    {
        public uint RiderId;
        public uint SegmentId;
        public byte EventKind;
        public uint ElapsedMs;
        public ushort AvgPowerWatts;
    }

    public struct EventStartSyncPacket
    {
        public uint EventId;
        public uint CountdownMs;
        public byte Category;
        public byte Flags;
    }

    /// <summary>
    /// Pre-allocated snapshot container reused across frames for 0 B GC Alloc decoding.
    /// </summary>
    public sealed class WorldSnapshotBuffer
    {
        public uint Seq;
        public uint ServerTick;
        public uint AckSeq;
        public ulong ServerTimeMs;
        public double LocalReceiveTimeSec;
        public CompactRiderState LocalState;
        public int NeighborCount;
        public readonly CompactRiderState[] Neighbors = new CompactRiderState[VeloProtocolV1.MaxNeighborsPerSnapshot];

        public void CopyFrom(WorldSnapshotBuffer source)
        {
            Seq = source.Seq;
            ServerTick = source.ServerTick;
            AckSeq = source.AckSeq;
            ServerTimeMs = source.ServerTimeMs;
            LocalReceiveTimeSec = source.LocalReceiveTimeSec;
            LocalState = source.LocalState;
            NeighborCount = source.NeighborCount;
            if (NeighborCount > 0)
            {
                Array.Copy(source.Neighbors, 0, Neighbors, 0, NeighborCount);
            }
        }
    }

    /// <summary>
    /// Zero-GC binary protocol v1 encoder/decoder strictly matching `shared/protocol/v1.md`
    /// and Rust crate `velo-protocol`.
    /// </summary>
    public static class VeloProtocolV1
    {
        public const byte Magic0 = 0x56; // 'V'
        public const byte Magic1 = 0x4C; // 'L'
        public const ushort ProtocolVersion = 1;
        public const int PacketHeaderLen = 14;
        public const int CompactRiderStateLen = 16;
        public const int ClientInputTickPayloadLen = 20;
        public const int ClientInputTickPacketLen = PacketHeaderLen + ClientInputTickPayloadLen; // 34 B
        public const int ServerWelcomePayloadLen = 22;
        public const int SegmentEventPayloadLen = 15;
        public const int EventStartSyncPayloadLen = 10;
        public const int MaxNeighborsPerSnapshot = 100;
        public const int MaxSnapshotPacketLen = PacketHeaderLen + 13 + CompactRiderStateLen * (MaxNeighborsPerSnapshot + 1);
        public const byte FlagReliable = 1 << 0;
        public const byte RiderFlagSoftFlagged = 1 << 4;

        public static bool TryEncodeHeader(in PacketHeader header, Span<byte> dst)
        {
            if (dst.Length < PacketHeaderLen)
            {
                return false;
            }

            dst[0] = Magic0;
            dst[1] = Magic1;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(2, 2), header.Version);
            dst[4] = (byte)header.Type;
            dst[5] = header.Flags;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(6, 4), header.Seq);
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(10, 4), header.ServerTick);
            return true;
        }

        public static bool TryDecodeHeader(ReadOnlySpan<byte> src, out PacketHeader header)
        {
            header = default;
            if (src.Length < PacketHeaderLen || src[0] != Magic0 || src[1] != Magic1)
            {
                return false;
            }

            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(2, 2));
            if (version != ProtocolVersion)
            {
                return false;
            }

            byte rawType = src[4];
            if (rawType < (byte)PacketType.ClientHello || rawType > (byte)PacketType.EventStartSync)
            {
                return false;
            }

            header = new PacketHeader
            {
                Version = version,
                Type = (PacketType)rawType,
                Flags = src[5],
                Seq = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(6, 4)),
                ServerTick = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(10, 4))
            };
            return true;
        }

        public static bool TryEncodeCompactState(in CompactRiderState state, Span<byte> dst)
        {
            if (dst.Length < CompactRiderStateLen)
            {
                return false;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), state.RiderId);
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(4, 4), state.SCentimeters);
            BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(8, 2), state.DMillimeters);
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(10, 2), state.SpeedCmPerSec);
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(12, 2), state.PowerWatts);
            dst[14] = state.CadenceRpm;
            dst[15] = state.PostureFlags;
            return true;
        }

        public static bool TryDecodeCompactState(ReadOnlySpan<byte> src, out CompactRiderState state)
        {
            state = default;
            if (src.Length < CompactRiderStateLen)
            {
                return false;
            }

            state = new CompactRiderState
            {
                RiderId = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(0, 4)),
                SCentimeters = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(4, 4)),
                DMillimeters = BinaryPrimitives.ReadInt16LittleEndian(src.Slice(8, 2)),
                SpeedCmPerSec = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(10, 2)),
                PowerWatts = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(12, 2)),
                CadenceRpm = src[14],
                PostureFlags = src[15]
            };
            return true;
        }

        public static bool TryEncodeClientHello(uint seq, in ClientHelloPacket hello, Span<byte> dst, out int bytesWritten)
        {
            bytesWritten = 0;
            string token = hello.AuthToken ?? string.Empty;
            string name = hello.DisplayName ?? string.Empty;
            int tokenByteCount = Encoding.UTF8.GetByteCount(token);
            int nameByteCount = Encoding.UTF8.GetByteCount(name);
            if (tokenByteCount > 64 || nameByteCount > 32)
            {
                return false;
            }

            int total = PacketHeaderLen + 20 + tokenByteCount + nameByteCount;
            if (dst.Length < total)
            {
                return false;
            }

            PacketHeader hdr = new PacketHeader
            {
                Version = ProtocolVersion,
                Type = PacketType.ClientHello,
                Flags = FlagReliable,
                Seq = seq,
                ServerTick = 0
            };
            if (!TryEncodeHeader(in hdr, dst))
            {
                return false;
            }

            int o = PacketHeaderLen;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(o, 4), hello.RouteId);
            o += 4;
            dst[o++] = hello.PreferredAoiLimit;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o, 2), hello.RiderMassKgX10);
            o += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o, 2), hello.BikeMassKgX10);
            o += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o, 2), hello.BaseCdaX1000);
            o += 2;
            dst[o++] = hello.IsTimeTrial ? (byte)1 : (byte)0;
            dst[o++] = hello.CountryCode0;
            dst[o++] = hello.CountryCode1;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o, 2), hello.BikeAssetId);
            o += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o, 2), hello.JerseyAssetId);
            o += 2;

            dst[o++] = (byte)tokenByteCount;
            if (tokenByteCount > 0)
            {
                Encoding.UTF8.GetBytes(token.AsSpan(), dst.Slice(o, tokenByteCount));
                o += tokenByteCount;
            }

            dst[o++] = (byte)nameByteCount;
            if (nameByteCount > 0)
            {
                Encoding.UTF8.GetBytes(name.AsSpan(), dst.Slice(o, nameByteCount));
                o += nameByteCount;
            }

            bytesWritten = o;
            return true;
        }

        public static bool TryDecodeServerWelcome(ReadOnlySpan<byte> payload, out ServerWelcomePacket welcome)
        {
            welcome = default;
            if (payload.Length < ServerWelcomePayloadLen)
            {
                return false;
            }

            welcome = new ServerWelcomePacket
            {
                AssignedRiderId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4)),
                RouteId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)),
                TrackLengthCm = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4)),
                ServerTimeMs = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(12, 8)),
                TickRateHz = payload[20],
                AoiLimit = payload[21]
            };
            return true;
        }

        public static bool TryEncodeClientInputTick(uint seq, in ClientInputTickPacket input, Span<byte> dst, out int bytesWritten)
        {
            bytesWritten = 0;
            if (dst.Length < ClientInputTickPacketLen)
            {
                return false;
            }

            PacketHeader hdr = new PacketHeader
            {
                Version = ProtocolVersion,
                Type = PacketType.ClientInputTick,
                Flags = 0,
                Seq = seq,
                ServerTick = 0
            };
            if (!TryEncodeHeader(in hdr, dst))
            {
                return false;
            }

            int o = PacketHeaderLen;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(o, 4), input.RiderId);
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(o + 4, 4), input.ClientTimeMs);
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(o + 8, 2), input.PowerWatts);
            dst[o + 10] = input.CadenceRpm;
            dst[o + 11] = input.HeartRateBpm;
            dst[o + 12] = input.RiderFlags;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(o + 13, 4), input.PredictedSCentimeters);
            BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(o + 17, 2), input.PredictedDMillimeters);
            dst[o + 19] = 0;

            bytesWritten = ClientInputTickPacketLen;
            return true;
        }

        public static bool TryDecodeClientInputTick(ReadOnlySpan<byte> payload, out ClientInputTickPacket input)
        {
            input = default;
            if (payload.Length < ClientInputTickPayloadLen)
            {
                return false;
            }

            input = new ClientInputTickPacket
            {
                RiderId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4)),
                ClientTimeMs = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)),
                PowerWatts = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2)),
                CadenceRpm = payload[10],
                HeartRateBpm = payload[11],
                RiderFlags = payload[12],
                PredictedSCentimeters = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(13, 4)),
                PredictedDMillimeters = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(17, 2))
            };
            return true;
        }

        public static bool TryEncodeWorldSnapshot(
            uint seq,
            uint serverTick,
            uint ackSeq,
            ulong serverTimeMs,
            in CompactRiderState localState,
            ReadOnlySpan<CompactRiderState> neighbors,
            Span<byte> dst,
            out int bytesWritten)
        {
            bytesWritten = 0;
            if (neighbors.Length > MaxNeighborsPerSnapshot)
            {
                return false;
            }

            int total = PacketHeaderLen + 12 + CompactRiderStateLen + 1 + neighbors.Length * CompactRiderStateLen;
            if (dst.Length < total)
            {
                return false;
            }

            PacketHeader hdr = new PacketHeader
            {
                Version = ProtocolVersion,
                Type = PacketType.WorldSnapshot,
                Flags = 0,
                Seq = seq,
                ServerTick = serverTick
            };
            if (!TryEncodeHeader(in hdr, dst))
            {
                return false;
            }

            int o = PacketHeaderLen;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(o, 4), ackSeq);
            o += 4;
            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(o, 8), serverTimeMs);
            o += 8;
            TryEncodeCompactState(in localState, dst.Slice(o, CompactRiderStateLen));
            o += CompactRiderStateLen;
            dst[o++] = (byte)neighbors.Length;

            for (int i = 0; i < neighbors.Length; i++)
            {
                TryEncodeCompactState(in neighbors[i], dst.Slice(o, CompactRiderStateLen));
                o += CompactRiderStateLen;
            }

            bytesWritten = o;
            return true;
        }

        public static bool TryDecodeWorldSnapshot(ReadOnlySpan<byte> packet, double localReceiveTimeSec, WorldSnapshotBuffer target)
        {
            if (target == null || !TryDecodeHeader(packet, out PacketHeader hdr) || hdr.Type != PacketType.WorldSnapshot)
            {
                return false;
            }

            ReadOnlySpan<byte> payload = packet.Slice(PacketHeaderLen);
            const int minPayload = 12 + CompactRiderStateLen + 1;
            if (payload.Length < minPayload)
            {
                return false;
            }

            uint ackSeq = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ulong serverTimeMs = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(4, 8));
            if (!TryDecodeCompactState(payload.Slice(12, CompactRiderStateLen), out CompactRiderState localState))
            {
                return false;
            }

            int countOffset = 12 + CompactRiderStateLen;
            int neighborCount = payload[countOffset];
            if (neighborCount > MaxNeighborsPerSnapshot)
            {
                return false;
            }

            int expected = countOffset + 1 + neighborCount * CompactRiderStateLen;
            if (payload.Length < expected)
            {
                return false;
            }

            target.Seq = hdr.Seq;
            target.ServerTick = hdr.ServerTick;
            target.AckSeq = ackSeq;
            target.ServerTimeMs = serverTimeMs;
            target.LocalReceiveTimeSec = localReceiveTimeSec;
            target.LocalState = localState;
            target.NeighborCount = neighborCount;

            int o = countOffset + 1;
            for (int i = 0; i < neighborCount; i++)
            {
                TryDecodeCompactState(payload.Slice(o, CompactRiderStateLen), out target.Neighbors[i]);
                o += CompactRiderStateLen;
            }

            return true;
        }
    }
}
