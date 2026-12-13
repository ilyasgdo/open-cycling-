using Unity.Collections;
using Velo.Core.Data;

namespace Velo.Core.Simulation
{
    /// <summary>
    /// Read-only snapshot view exposed by SimulationWorld for Presentation observers.
    /// Enforces unidirectional data flow: Presentation reads Simulation, never mutates it.
    /// </summary>
    public interface ISimulationReadView
    {
        int ActiveRiderCount { get; }
        double TrackLengthMeters { get; }
        float InterpolationAlpha { get; }
        ulong TickCount { get; }
        NativeArray<RiderSimState>.ReadOnly PreviousStates { get; }
        NativeArray<RiderSimState>.ReadOnly CurrentStates { get; }
    }
}
