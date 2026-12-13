namespace Velo.Core.Data
{
    public enum SensorSlot : byte
    {
        SmartTrainer = 0,
        PowerMeter = 1,
        Cadence = 2,
        HeartRate = 3
    }

    public enum SensorConnectionState : byte
    {
        Disconnected = 0,
        Scanning = 1,
        Connecting = 2,
        Connected = 3,
        Reconnecting = 4
    }

    public enum TrainerControlMode : byte
    {
        None = 0,
        Sim = 1,
        Erg = 2
    }

    /// <summary>
    /// Zero-GC unified snapshot of live hardware telemetry exposed to Simulation and HUD.
    /// </summary>
    public struct TelemetrySnapshot
    {
        public float PowerWatts;
        public float TrainerPowerWatts;
        public float ExternalPowerWatts;
        public float CadenceRpm;
        public float WheelSpeedMps;
        public float HeartRateBpm;

        public float SecondsSincePowerPacket;
        public float SecondsSinceHrPacket;

        public SensorConnectionState TrainerState;
        public SensorConnectionState PowerMeterState;
        public SensorConnectionState CadenceState;
        public SensorConnectionState HeartRateState;

        public TrainerControlMode ControlMode;
        public float TargetErgWatts;
        public float TargetSimGradePct;
        public bool IsPowerMatchActive;
        public bool IsMockMode;
    }
}
