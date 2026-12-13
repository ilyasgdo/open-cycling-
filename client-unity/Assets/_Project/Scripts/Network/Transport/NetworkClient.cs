using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Velo.Network.Protocol;

namespace Velo.Network.Transport
{
    /// <summary>
    /// Real UDP + TCP reliable Unity multiplayer client communicating directly with Rust `velo-server`.
    /// Background socket thread decodes into a lock-free SPSC ring buffer of pre-allocated snapshots
    /// so Unity's main thread executes with 0 B GC Alloc.
    /// </summary>
    public sealed class NetworkClient : IMultiplayerTransport, IDisposable
    {
        private readonly SpscRingBuffer<WorldSnapshotBuffer> _snapshotRing;
        private readonly byte[] _sendUdpBuf = new byte[64];
        private readonly byte[] _recvUdpBuf = new byte[VeloProtocolV1.MaxSnapshotPacketLen + 64];
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private TcpClient _tcpClient;
        private NetworkStream _tcpStream;
        private Socket _udpSocket;
        private IPEndPoint _serverUdpEndPoint;
        private Thread _udpRecvThread;
        private volatile bool _running;
        private volatile bool _connected;
        private uint _sendSeq;
        private bool _disposed;

        public bool IsConnected => _connected;
        public uint LocalRiderId { get; private set; }
        public uint RouteId { get; private set; }
        public double TrackLengthMeters { get; private set; }
        public double EstimatedRttSeconds { get; private set; } = 0.05;

        public NetworkClient(int ringCapacityPowerOfTwo = 32)
        {
            _snapshotRing = new SpscRingBuffer<WorldSnapshotBuffer>(
                ringCapacityPowerOfTwo,
                () => new WorldSnapshotBuffer());
        }

        /// <summary>
        /// Performs synchronous TCP length-prefixed ClientHello -> ServerWelcome handshake
        /// and starts the background UDP snapshot receiver thread.
        /// Call during session connect/loading, never inside Update().
        /// </summary>
        public bool Connect(string host, int tcpPort, int udpPort, in ClientHelloPacket hello, int timeoutMs = 3000)
        {
            Disconnect();

            try
            {
                _tcpClient = new TcpClient { NoDelay = true };
                IAsyncResult connectRes = _tcpClient.BeginConnect(host, tcpPort, null, null);
                if (!connectRes.AsyncWaitHandle.WaitOne(timeoutMs))
                {
                    Disconnect();
                    return false;
                }
                _tcpClient.EndConnect(connectRes);
                _tcpStream = _tcpClient.GetStream();
                _tcpStream.ReadTimeout = timeoutMs;
                _tcpStream.WriteTimeout = timeoutMs;

                byte[] helloBuf = new byte[256];
                if (!VeloProtocolV1.TryEncodeClientHello(1, in hello, helloBuf.AsSpan(2), out int written))
                {
                    Disconnect();
                    return false;
                }

                BinaryPrimitives.WriteUInt16LittleEndian(helloBuf.AsSpan(0, 2), (ushort)written);
                _tcpStream.Write(helloBuf, 0, written + 2);

                byte[] lenHdr = new byte[2];
                if (!ReadExact(_tcpStream, lenHdr, 2))
                {
                    Disconnect();
                    return false;
                }

                int respLen = BinaryPrimitives.ReadUInt16LittleEndian(lenHdr);
                if (respLen < VeloProtocolV1.PacketHeaderLen || respLen > 4096)
                {
                    Disconnect();
                    return false;
                }

                byte[] respBuf = new byte[respLen];
                if (!ReadExact(_tcpStream, respBuf, respLen))
                {
                    Disconnect();
                    return false;
                }

                if (!VeloProtocolV1.TryDecodeHeader(respBuf, out PacketHeader hdr) ||
                    hdr.Type != PacketType.ServerWelcome ||
                    !VeloProtocolV1.TryDecodeServerWelcome(respBuf.AsSpan(VeloProtocolV1.PacketHeaderLen), out ServerWelcomePacket welcome))
                {
                    Disconnect();
                    return false;
                }

                LocalRiderId = welcome.AssignedRiderId;
                RouteId = welcome.RouteId;
                TrackLengthMeters = welcome.TrackLengthMeters;

                IPAddress[] addresses = Dns.GetHostAddresses(host);
                IPAddress targetIp = addresses.Length > 0 ? addresses[0] : IPAddress.Loopback;
                _serverUdpEndPoint = new IPEndPoint(targetIp, udpPort);

                _udpSocket = new Socket(targetIp.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                _udpSocket.ReceiveTimeout = 200;
                _udpSocket.Connect(_serverUdpEndPoint);

                _running = true;
                _connected = true;
                _sendSeq = 0;

                _udpRecvThread = new Thread(UdpReceiveLoop)
                {
                    IsBackground = true,
                    Name = "VeloUdpReceiver"
                };
                _udpRecvThread.Start();
                return true;
            }
            catch
            {
                Disconnect();
                return false;
            }
        }

        /// <summary>
        /// Zero-GC unreliable datagram send (34 bytes) at 4-5 Hz.
        /// </summary>
        public bool SendInputTick(in ClientInputTickPacket input)
        {
            if (!_connected || _udpSocket == null)
            {
                return false;
            }

            uint seq = ++_sendSeq;
            if (!VeloProtocolV1.TryEncodeClientInputTick(seq, in input, _sendUdpBuf, out int written))
            {
                return false;
            }

            try
            {
                _udpSocket.Send(_sendUdpBuf, 0, written, SocketFlags.None);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Zero-GC main-thread poll popping the next decoded snapshot into `target`.
        /// </summary>
        public bool TryDequeueSnapshot(WorldSnapshotBuffer target)
        {
            if (target == null)
            {
                return false;
            }

            WorldSnapshotBuffer slot = _snapshotRing.PeekReadSlot();
            if (slot == null)
            {
                return false;
            }

            target.CopyFrom(slot);
            _snapshotRing.CommitRead();
            return true;
        }

        public void Disconnect()
        {
            _running = false;
            _connected = false;

            try { _udpSocket?.Close(); } catch { }
            try { _tcpStream?.Close(); } catch { }
            try { _tcpClient?.Close(); } catch { }

            if (_udpRecvThread != null && _udpRecvThread.IsAlive)
            {
                _udpRecvThread.Join(300);
            }

            _udpSocket = null;
            _tcpStream = null;
            _tcpClient = null;
            _udpRecvThread = null;
            _snapshotRing.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Disconnect();
            _disposed = true;
        }

        private void UdpReceiveLoop()
        {
            while (_running && _udpSocket != null)
            {
                try
                {
                    int received = _udpSocket.Receive(_recvUdpBuf, 0, _recvUdpBuf.Length, SocketFlags.None);
                    if (received < VeloProtocolV1.PacketHeaderLen)
                    {
                        continue;
                    }

                    WorldSnapshotBuffer writeSlot = _snapshotRing.AcquireWriteSlot();
                    if (writeSlot == null)
                    {
                        continue;
                    }

                    double nowSec = _clock.Elapsed.TotalSeconds;
                    if (VeloProtocolV1.TryDecodeWorldSnapshot(_recvUdpBuf.AsSpan(0, received), nowSec, writeSlot))
                    {
                        _snapshotRing.CommitWrite();
                    }
                }
                catch (SocketException)
                {
                    // Timeout or socket closed during shutdown
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    return false;
                }
                offset += read;
            }
            return true;
        }
    }
}
