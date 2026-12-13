using Velo.Network.Protocol;

namespace Velo.Network
{
    /// <summary>
    /// Zero-GC multiplayer transport contract between Velo.Network and gameplay/simulation layers.
    /// Implemented by real UDP+TCP NetworkClient and deterministic SimulatedNetworkTransport.
    /// </summary>
    public interface IMultiplayerTransport
    {
        bool IsConnected { get; }
        uint LocalRiderId { get; }
        uint RouteId { get; }
        double TrackLengthMeters { get; }
        double EstimatedRttSeconds { get; }

        bool SendInputTick(in ClientInputTickPacket input);
        bool TryDequeueSnapshot(WorldSnapshotBuffer target);
    }
}
