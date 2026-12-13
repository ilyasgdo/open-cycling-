using System;
using Velo.Core.Data;

namespace Velo.Hardware
{
    public readonly struct BleDeviceInfo
    {
        public readonly string DeviceId;
        public readonly string Name;
        public readonly int Rssi;
        public readonly ushort PrimaryServiceUuid16;

        public BleDeviceInfo(string deviceId, string name, int rssi, ushort primaryServiceUuid16)
        {
            DeviceId = deviceId;
            Name = name;
            Rssi = rssi;
            PrimaryServiceUuid16 = primaryServiceUuid16;
        }
    }

    public delegate void BleCharacteristicDataHandler(string deviceId, string characteristicUuid, ReadOnlySpan<byte> payload);

    /// <summary>
    /// Cross-platform native BLE transport abstraction (macOS CoreBluetooth, Windows WinRT, iOS, Android, Mock).
    /// </summary>
    public interface IBleTransport : IDisposable
    {
        bool IsBluetoothPoweredOn { get; }

        event Action<BleDeviceInfo> DeviceDiscovered;
        event Action<string> DeviceConnected;
        event Action<string, string> DeviceDisconnected;
        event BleCharacteristicDataHandler CharacteristicValueChanged;

        void StartScan(string[] serviceUuids);
        void StopScan();
        void Connect(string deviceId);
        void Disconnect(string deviceId);
        void SubscribeCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, bool isIndication);
        void WriteCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, ReadOnlySpan<byte> data, bool withResponse);
        void PumpEvents();
    }

    /// <summary>
    /// Bidirectional smart trainer control contract (FTMS SIM/ERG or ANT+ FE-C).
    /// </summary>
    public interface ITrainerController
    {
        bool HasControl { get; }
        TrainerControlMode ActiveMode { get; }
        float TrainerDifficulty { get; set; }
        float MinGradePct { get; }
        float MaxGradePct { get; }
        float MinPowerWatts { get; }
        float MaxPowerWatts { get; }

        void RequestControl();
        void ResetTrainer();
        void SetSimParameters(float gradePct, float crr, float cw, float windSpeedMps);
        void SetErgTargetPower(float targetWatts);
        void Tick(float dtSeconds);
    }

    /// <summary>
    /// Unified hardware hub aggregating Smart Trainer, external Power Meter (Power Match),
    /// Cadence, and Heart Rate into a Zero-GC TelemetrySnapshot.
    /// </summary>
    public interface ISensorHub : IDisposable
    {
        TelemetrySnapshot CurrentTelemetry { get; }
        ITrainerController TrainerController { get; }

        void StartScan();
        void StopScan();
        void PairDevice(SensorSlot slot, string deviceId, string displayName);
        void UnpairSlot(SensorSlot slot);
        void SetPowerMatchEnabled(bool enabled);
        void Tick(float dtSeconds);
    }
}
