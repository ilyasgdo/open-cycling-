using System;
using Velo.Hardware.Parsers;

namespace Velo.Hardware
{
    /// <summary>
    /// Full binary BLE simulator emulating a Geoid VE200 (FTMS 0x1826), external CPS meter (0x1818),
    /// and HRS strap (0x180D). Emits real Bluetooth SIG byte payloads at 4 Hz so the exact same
    /// parser, command queue, reconnection watchdog, and Power Match code paths run in dev &amp; CI.
    /// </summary>
    public sealed class MockBleTransport : IBleTransport
    {
        public const string MockTrainerId = "mock-geoid-ve200";
        public const string MockTrainerName = "Geoid VE200 (Mock)";
        public const string MockPowerMeterId = "mock-cps-pedals";
        public const string MockPowerMeterName = "Assioma Duo (Mock)";
        public const string MockHrId = "mock-hrs-strap";
        public const string MockHrName = "Polar H10 (Mock)";

        private readonly byte[] _bikeDataBuf = new byte[12];
        private readonly byte[] _hrsBuf = new byte[2];
        private readonly byte[] _cpsBuf = new byte[8];
        private readonly byte[] _ackBuf = new byte[3];

        private bool _trainerConnected;
        private bool _powerMeterConnected;
        private bool _hrConnected;
        private bool _trainerHasControl;
        private bool _ergMode;
        private float _ergTargetWatts = 200.0f;
        private float _simGradePct;

        private float _manualPowerWatts = 220.0f;
        private float _simulatedTrainerPower = 220.0f;
        private float _externalPowerBiasWatts; // Optional offset to test Power Match (e.g., -12 W)
        private float _cadenceRpm = 88.0f;
        private float _heartRateBpm = 142.0f;
        private float _emitTimer;
        private float _dropRemainingSeconds;
        private int _jitterStep;

        public bool IsBluetoothPoweredOn => true;
        public float ManualPowerWatts => _manualPowerWatts;
        public float LastSimGradePct => _simGradePct;
        public float LastErgTargetWatts => _ergTargetWatts;
        public bool IsErgMode => _ergMode;

        public event Action<BleDeviceInfo> DeviceDiscovered;
        public event Action<string> DeviceConnected;
        public event Action<string, string> DeviceDisconnected;
        public event BleCharacteristicDataHandler CharacteristicValueChanged;

        public void SetManualPower(float watts)
        {
            _manualPowerWatts = Math.Clamp(watts, 0.0f, 1800.0f);
        }

        public void AdjustManualPower(float deltaWatts)
        {
            SetManualPower(_manualPowerWatts + deltaWatts);
        }

        public void SetExternalPowerBias(float biasWatts)
        {
            _externalPowerBiasWatts = biasWatts;
        }

        /// <summary>
        /// Simulates a sudden BLE micro-dropout on the trainer to test automatic reconnection.
        /// </summary>
        public void SimulateTrainerDropout(float durationSeconds)
        {
            _dropRemainingSeconds = Math.Max(0.1f, durationSeconds);
            if (_trainerConnected)
            {
                _trainerConnected = false;
                _trainerHasControl = false;
                DeviceDisconnected?.Invoke(MockTrainerId, "Simulated BLE dropout");
            }
        }

        public void StartScan(string[] serviceUuids)
        {
            DeviceDiscovered?.Invoke(new BleDeviceInfo(MockTrainerId, MockTrainerName, -52, BleUuids.ServiceFtms16));
            DeviceDiscovered?.Invoke(new BleDeviceInfo(MockPowerMeterId, MockPowerMeterName, -58, BleUuids.ServiceCps16));
            DeviceDiscovered?.Invoke(new BleDeviceInfo(MockHrId, MockHrName, -61, BleUuids.ServiceHrs16));
        }

        public void StopScan() { }

        public void Connect(string deviceId)
        {
            if (deviceId == MockTrainerId)
            {
                if (_dropRemainingSeconds > 0.0f)
                {
                    return; // Still out of range during simulated drop
                }
                _trainerConnected = true;
                DeviceConnected?.Invoke(deviceId);
            }
            else if (deviceId == MockPowerMeterId)
            {
                _powerMeterConnected = true;
                DeviceConnected?.Invoke(deviceId);
            }
            else if (deviceId == MockHrId)
            {
                _hrConnected = true;
                DeviceConnected?.Invoke(deviceId);
            }
        }

        public void Disconnect(string deviceId)
        {
            if (deviceId == MockTrainerId && _trainerConnected)
            {
                _trainerConnected = false;
                _trainerHasControl = false;
                DeviceDisconnected?.Invoke(deviceId, "User disconnect");
            }
            else if (deviceId == MockPowerMeterId && _powerMeterConnected)
            {
                _powerMeterConnected = false;
                DeviceDisconnected?.Invoke(deviceId, "User disconnect");
            }
            else if (deviceId == MockHrId && _hrConnected)
            {
                _hrConnected = false;
                DeviceDisconnected?.Invoke(deviceId, "User disconnect");
            }
        }

        public void SubscribeCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, bool isIndication) { }

        public void WriteCharacteristic(string deviceId, string serviceUuid, string characteristicUuid, ReadOnlySpan<byte> data, bool withResponse)
        {
            if (deviceId != MockTrainerId || !_trainerConnected || data.Length == 0)
            {
                return;
            }

            FtmsOpCode op = (FtmsOpCode)data[0];
            FtmsResultCode result = FtmsResultCode.Success;

            switch (op)
            {
                case FtmsOpCode.RequestControl:
                    _trainerHasControl = true;
                    break;
                case FtmsOpCode.Reset:
                    _trainerHasControl = false;
                    _ergMode = false;
                    break;
                case FtmsOpCode.StartOrResume:
                    break;
                case FtmsOpCode.SetTargetPower:
                    if (!_trainerHasControl)
                    {
                        result = FtmsResultCode.ControlNotPermitted;
                    }
                    else if (data.Length >= 3)
                    {
                        _ergMode = true;
                        _ergTargetWatts = FtmsIndoorBikeDataParser.ReadInt16LE(data, 1);
                    }
                    else
                    {
                        result = FtmsResultCode.InvalidParameter;
                    }
                    break;
                case FtmsOpCode.SetIndoorBikeSimulation:
                    if (!_trainerHasControl)
                    {
                        result = FtmsResultCode.ControlNotPermitted;
                    }
                    else if (data.Length >= 7)
                    {
                        _ergMode = false;
                        _simGradePct = FtmsIndoorBikeDataParser.ReadInt16LE(data, 3) * 0.01f;
                    }
                    else
                    {
                        result = FtmsResultCode.InvalidParameter;
                    }
                    break;
                default:
                    result = FtmsResultCode.OpCodeNotSupported;
                    break;
            }

            _ackBuf[0] = (byte)FtmsOpCode.ResponseCode;
            _ackBuf[1] = (byte)op;
            _ackBuf[2] = (byte)result;
            CharacteristicValueChanged?.Invoke(MockTrainerId, BleUuids.CharFtmsControlPoint, new ReadOnlySpan<byte>(_ackBuf, 0, 3));
        }

        public void PumpEvents() { }

        public void Tick(float dtSeconds)
        {
            if (dtSeconds <= 0.0f) return;

            if (_dropRemainingSeconds > 0.0f)
            {
                _dropRemainingSeconds = Math.Max(0.0f, _dropRemainingSeconds - dtSeconds);
            }

            // Smooth ERG convergence towards setpoint with realistic +/- 3 W deterministic ripple
            float targetP = _ergMode ? _ergTargetWatts : _manualPowerWatts;
            float alpha = 1.0f - MathF.Exp(-dtSeconds * 2.5f);
            _simulatedTrainerPower += (targetP - _simulatedTrainerPower) * alpha;

            _emitTimer += dtSeconds;
            if (_emitTimer < 0.25f) // 4 Hz sensor notifications
            {
                return;
            }
            _emitTimer -= 0.25f;
            _jitterStep++;

            float jitter = ((_jitterStep % 5) - 2) * 1.2f; // -2.4 W to +2.4 W
            short trainerWatts = (short)Math.Clamp((int)Math.Round(_simulatedTrainerPower + jitter), 0, 2000);
            ushort rawCadence = (ushort)Math.Round(_cadenceRpm * 2.0f);
            ushort rawSpeed = (ushort)Math.Round(34.5f * 100.0f); // 34.50 km/h

            if (_trainerConnected)
            {
                // Flags: bit0=0 (Speed present), bit2=1 (Cadence present), bit6=1 (Power present) => 0x0044
                _bikeDataBuf[0] = 0x44;
                _bikeDataBuf[1] = 0x00;
                _bikeDataBuf[2] = (byte)(rawSpeed & 0xFF);
                _bikeDataBuf[3] = (byte)((rawSpeed >> 8) & 0xFF);
                _bikeDataBuf[4] = (byte)(rawCadence & 0xFF);
                _bikeDataBuf[5] = (byte)((rawCadence >> 8) & 0xFF);
                _bikeDataBuf[6] = (byte)(trainerWatts & 0xFF);
                _bikeDataBuf[7] = (byte)((trainerWatts >> 8) & 0xFF);
                CharacteristicValueChanged?.Invoke(MockTrainerId, BleUuids.CharFtmsIndoorBikeData, new ReadOnlySpan<byte>(_bikeDataBuf, 0, 8));
            }

            if (_powerMeterConnected)
            {
                short externalWatts = (short)Math.Clamp((int)Math.Round(_simulatedTrainerPower + _externalPowerBiasWatts + jitter * 0.5f), 0, 2000);
                _cpsBuf[0] = 0x00;
                _cpsBuf[1] = 0x00;
                _cpsBuf[2] = (byte)(externalWatts & 0xFF);
                _cpsBuf[3] = (byte)((externalWatts >> 8) & 0xFF);
                CharacteristicValueChanged?.Invoke(MockPowerMeterId, BleUuids.CharCpsMeasurement, new ReadOnlySpan<byte>(_cpsBuf, 0, 4));
            }

            if (_hrConnected)
            {
                _heartRateBpm = Math.Clamp(115.0f + trainerWatts * 0.16f, 60.0f, 195.0f);
                _hrsBuf[0] = 0x06; // 8-bit HR + sensor contact detected
                _hrsBuf[1] = (byte)Math.Round(_heartRateBpm);
                CharacteristicValueChanged?.Invoke(MockHrId, BleUuids.CharHrsMeasurement, new ReadOnlySpan<byte>(_hrsBuf, 0, 2));
            }
        }

        public void Dispose()
        {
            _trainerConnected = false;
            _powerMeterConnected = false;
            _hrConnected = false;
        }
    }
}
