using Velo.Core.Data;

namespace Velo.Hardware
{
    /// <summary>
    /// Phase 01 assembly anchor; concrete BLE/ANT+ FTMS implementation lands in Phase 03.
    /// </summary>
    public interface ITelemetrySource
    {
        bool IsConnected { get; }
        float PowerWatts { get; }
        float CadenceRpm { get; }
        float HeartRateBpm { get; }
        RoadSurfaceType ActiveSurface { get; }
    }
}
