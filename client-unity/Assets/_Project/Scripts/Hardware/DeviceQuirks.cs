using System;

namespace Velo.Hardware
{
    /// <summary>
    /// Per-trainer firmware/BLE timing and safety parameters.
    /// Explicitly calibrated for the Geoid VE200 reference trainer.
    /// </summary>
    public readonly struct TrainerDeviceQuirks
    {
        public readonly string ProfileName;
        public readonly float MinCommandIntervalSeconds;
        public readonly float AckTimeoutSeconds;
        public readonly float HeartbeatIntervalSeconds;
        public readonly float MinGradePct;
        public readonly float MaxGradePct;
        public readonly float MinPowerWatts;
        public readonly float MaxPowerWatts;
        public readonly bool SubscribeControlIndicationsBeforeBikeData;

        public TrainerDeviceQuirks(
            string profileName,
            float minCommandIntervalSeconds,
            float ackTimeoutSeconds,
            float heartbeatIntervalSeconds,
            float minGradePct,
            float maxGradePct,
            float minPowerWatts,
            float maxPowerWatts,
            bool subscribeControlIndicationsBeforeBikeData)
        {
            ProfileName = profileName;
            MinCommandIntervalSeconds = minCommandIntervalSeconds;
            AckTimeoutSeconds = ackTimeoutSeconds;
            HeartbeatIntervalSeconds = heartbeatIntervalSeconds;
            MinGradePct = minGradePct;
            MaxGradePct = maxGradePct;
            MinPowerWatts = minPowerWatts;
            MaxPowerWatts = maxPowerWatts;
            SubscribeControlIndicationsBeforeBikeData = subscribeControlIndicationsBeforeBikeData;
        }
    }

    public static class DeviceQuirks
    {
        /// <summary>
        /// Geoid VE200 validated FTMS parameters:
        /// - 300 ms minimum interval (~3.3 Hz max) to prevent BLE GATT queue saturation
        /// - Enable 0x2AD9 indications before 0x2AD2 notifications for reliable Request Control handshake
        /// - Conservative inclination clamp [-10%, +18%]
        /// </summary>
        public static readonly TrainerDeviceQuirks GeoidVE200 = new TrainerDeviceQuirks(
            profileName: "Geoid VE200",
            minCommandIntervalSeconds: 0.30f,
            ackTimeoutSeconds: 1.50f,
            heartbeatIntervalSeconds: 2.0f,
            minGradePct: -10.0f,
            maxGradePct: 18.0f,
            minPowerWatts: 30.0f,
            maxPowerWatts: 1800.0f,
            subscribeControlIndicationsBeforeBikeData: true);

        public static readonly TrainerDeviceQuirks GenericFtms = new TrainerDeviceQuirks(
            profileName: "Generic FTMS",
            minCommandIntervalSeconds: 0.25f,
            ackTimeoutSeconds: 1.50f,
            heartbeatIntervalSeconds: 2.0f,
            minGradePct: -10.0f,
            maxGradePct: 20.0f,
            minPowerWatts: 0.0f,
            maxPowerWatts: 2200.0f,
            subscribeControlIndicationsBeforeBikeData: true);

        public static TrainerDeviceQuirks ResolveByDeviceName(string deviceName)
        {
            if (!string.IsNullOrEmpty(deviceName)
                && (deviceName.IndexOf("VE200", StringComparison.OrdinalIgnoreCase) >= 0
                    || deviceName.IndexOf("GEOID", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return GeoidVE200;
            }

            return GenericFtms;
        }
    }
}
