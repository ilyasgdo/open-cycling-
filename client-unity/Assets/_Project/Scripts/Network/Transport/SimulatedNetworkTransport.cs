using System;
using Unity.Mathematics;
using Velo.Network.Protocol;

namespace Velo.Network.Transport
{
    public struct NetworkImpairmentProfile
    {
        public double BaseRttSeconds;
        public double JitterSeconds;
        public double PacketLossRate;

        /// <summary>
        /// Phase 06 verification profile: 100 ms RTT + 30 ms jitter + 3 % packet loss.
        /// </summary>
        public static NetworkImpairmentProfile Degraded100ms3PctLoss => new NetworkImpairmentProfile
        {
            BaseRttSeconds = 0.100,
            JitterSeconds = 0.030,
            PacketLossRate = 0.03
        };
    }

    /// <summary>
    /// Deterministic, 0 B GC Alloc in-memory multiplayer transport simulating a 5 Hz authoritative
    /// server with configurable RTT, jitter, packet loss, and a peloton of 50-100 AoI neighbors
    /// encoded and decoded through the real binary `VeloProtocolV1` wire format.
    /// </summary>
    public sealed class SimulatedNetworkTransport : IMultiplayerTransport
    {
        private const int DelayedQueueCapacity = 32;

        private readonly byte[][] _delayedWireBuffers;
        private readonly int[] _delayedWireLengths;
        private readonly double[] _delayedDeliverTimes;
        private readonly bool[] _delayedOccupied;
        private readonly CompactRiderState[] _neighborScratch = new CompactRiderState[VeloProtocolV1.MaxNeighborsPerSnapshot];
        private readonly byte[] _encodeScratch = new byte[VeloProtocolV1.MaxSnapshotPacketLen];

        private readonly double[] _botS;
        private readonly float[] _botD;
        private readonly float[] _botSpeed;
        private readonly ushort[] _botPower;

        private readonly NetworkImpairmentProfile _impairment;
        private readonly int _neighborCount;
        private readonly double _trackLengthMeters;

        private double _simClockSec;
        private double _nextServerTickSec;
        private uint _serverTick;
        private uint _snapshotSeq;
        private uint _lastAckSeq;
        private double _localAuthS;
        private float _localAuthD;
        private float _localAuthSpeed;
        private ushort _localAuthPower;
        private byte _localAuthCadence;
        private ulong _prngState = 0x517C_C1B7_2722_0A95UL;

        public bool IsConnected { get; private set; }
        public uint LocalRiderId { get; }
        public uint RouteId { get; }
        public double TrackLengthMeters => _trackLengthMeters;
        public double EstimatedRttSeconds => _impairment.BaseRttSeconds;
        public int DroppedPacketCount { get; private set; }
        public int DeliveredPacketCount { get; private set; }

        public SimulatedNetworkTransport(
            uint localRiderId,
            int neighborCount,
            double trackLengthMeters,
            NetworkImpairmentProfile impairment)
        {
            LocalRiderId = localRiderId;
            RouteId = 1;
            _trackLengthMeters = math.max(100.0, trackLengthMeters);
            _neighborCount = math.clamp(neighborCount, 0, VeloProtocolV1.MaxNeighborsPerSnapshot);
            _impairment = impairment;

            _delayedWireBuffers = new byte[DelayedQueueCapacity][];
            _delayedWireLengths = new int[DelayedQueueCapacity];
            _delayedDeliverTimes = new double[DelayedQueueCapacity];
            _delayedOccupied = new bool[DelayedQueueCapacity];
            for (int i = 0; i < DelayedQueueCapacity; i++)
            {
                _delayedWireBuffers[i] = new byte[VeloProtocolV1.MaxSnapshotPacketLen];
            }

            _botS = new double[_neighborCount];
            _botD = new float[_neighborCount];
            _botSpeed = new float[_neighborCount];
            _botPower = new ushort[_neighborCount];

            for (int i = 0; i < _neighborCount; i++)
            {
                _botS[i] = (i * 2.4) % _trackLengthMeters;
                _botD[i] = ((i % 5) - 2) * 0.65f;
                _botSpeed[i] = 10.5f + (i % 6) * 0.35f;
                _botPower[i] = (ushort)(240 + (i % 7) * 18);
            }

            _localAuthS = 0.0;
            _localAuthSpeed = 11.0f;
            _localAuthPower = 260;
            _localAuthCadence = 90;
            IsConnected = true;
        }

        public bool SendInputTick(in ClientInputTickPacket input)
        {
            if (!IsConnected)
            {
                return false;
            }

            _lastAckSeq++;
            _localAuthPower = input.PowerWatts;
            _localAuthCadence = input.CadenceRpm;
            _localAuthD = input.PredictedDMillimeters * 0.001f;
            return true;
        }

        /// <summary>
        /// Advances the simulated 5 Hz authoritative server and schedules binary snapshots
        /// with configured RTT latency, jitter, and packet loss. Guaranteed 0 B GC Alloc.
        /// </summary>
        public void StepSimulation(double dtSeconds)
        {
            if (!IsConnected || dtSeconds <= 0.0)
            {
                return;
            }

            _simClockSec += dtSeconds;

            while (_simClockSec >= _nextServerTickSec)
            {
                const double tickDt = 0.2; // 5 Hz
                _nextServerTickSec += tickDt;
                _serverTick++;

                // Advance local authoritative state and neighbors deterministically
                _localAuthS = (_localAuthS + _localAuthSpeed * tickDt) % _trackLengthMeters;
                for (int i = 0; i < _neighborCount; i++)
                {
                    _botS[i] = (_botS[i] + _botSpeed[i] * tickDt) % _trackLengthMeters;
                    _neighborScratch[i] = CompactRiderState.FromMetric(
                        (uint)(i + 2),
                        _botS[i],
                        _botD[i],
                        _botSpeed[i],
                        _botPower[i],
                        88,
                        0x08);
                }

                // Deterministic packet loss check
                if (NextUnitDouble() < _impairment.PacketLossRate)
                {
                    DroppedPacketCount++;
                    continue;
                }

                CompactRiderState localCompact = CompactRiderState.FromMetric(
                    LocalRiderId,
                    _localAuthS,
                    _localAuthD,
                    _localAuthSpeed,
                    _localAuthPower,
                    _localAuthCadence,
                    0x00);

                _snapshotSeq++;
                ulong serverTimeMs = (ulong)math.round(_nextServerTickSec * 1000.0);
                if (!VeloProtocolV1.TryEncodeWorldSnapshot(
                        _snapshotSeq,
                        _serverTick,
                        _lastAckSeq,
                        serverTimeMs,
                        in localCompact,
                        _neighborScratch.AsSpan(0, _neighborCount),
                        _encodeScratch,
                        out int written))
                {
                    continue;
                }

                double jitterOffset = (NextUnitDouble() * 2.0 - 1.0) * _impairment.JitterSeconds;
                double oneWayDelay = math.max(0.005, _impairment.BaseRttSeconds * 0.5 + jitterOffset);
                EnqueueDelayedPacket(_encodeScratch, written, _simClockSec + oneWayDelay);
            }
        }

        public bool TryDequeueSnapshot(WorldSnapshotBuffer target)
        {
            if (target == null)
            {
                return false;
            }

            int earliestIdx = -1;
            double earliestTime = double.MaxValue;
            for (int i = 0; i < DelayedQueueCapacity; i++)
            {
                if (_delayedOccupied[i] && _delayedDeliverTimes[i] <= _simClockSec && _delayedDeliverTimes[i] < earliestTime)
                {
                    earliestTime = _delayedDeliverTimes[i];
                    earliestIdx = i;
                }
            }

            if (earliestIdx < 0)
            {
                return false;
            }

            _delayedOccupied[earliestIdx] = false;
            int len = _delayedWireLengths[earliestIdx];
            bool ok = VeloProtocolV1.TryDecodeWorldSnapshot(
                _delayedWireBuffers[earliestIdx].AsSpan(0, len),
                _simClockSec,
                target);

            if (ok)
            {
                DeliveredPacketCount++;
            }
            return ok;
        }

        private void EnqueueDelayedPacket(byte[] src, int length, double deliverAtSec)
        {
            for (int i = 0; i < DelayedQueueCapacity; i++)
            {
                if (!_delayedOccupied[i])
                {
                    Buffer.BlockCopy(src, 0, _delayedWireBuffers[i], 0, length);
                    _delayedWireLengths[i] = length;
                    _delayedDeliverTimes[i] = deliverAtSec;
                    _delayedOccupied[i] = true;
                    return;
                }
            }
        }

        private double NextUnitDouble()
        {
            _prngState = _prngState * 6364136223846793005UL + 1442695040888963407UL;
            return ((_prngState >> 11) & 0x1FFFFF_FFFFFFFFUL) / (double)(1UL << 53);
        }
    }
}
