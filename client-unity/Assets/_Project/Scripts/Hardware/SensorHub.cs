using System;
using Velo.Core.Data;
using Velo.Hardware.Parsers;

namespace Velo.Hardware
{
    /// <summary>
    /// Unified Sensor Hub aggregating Smart Trainer (FTMS), External Power Meter (CPS + Power Match),
    /// Cadence/Speed (CSC), and Heart Rate (HRS) into a Zero-GC TelemetrySnapshot.
    /// </summary>
    public sealed class SensorHub : ISensorHub, ITelemetrySource
    {
        private static readonly string[] ScanServiceUuids =
        {
            BleUuids.ServiceFtms,
            BleUuids.ServiceCps,
            BleUuids.ServiceHrs,
            BleUuids.ServiceCsc
        };

        private readonly IBleTransport _transport;
        private readonly FtmsTrainerController _trainerController;
        private readonly BleReconnectionManager _reconnectManager;
        private readonly PowerMatchController _powerMatch;
        private readonly bool _isMockMode;

        private TelemetrySnapshot _snapshot;
        private bool _powerMatchEnabled;
        private float _requestedWorkoutErgWatts;
        private float _powerMatchTimer;

        // CSC/CPS rollover tracking state
        private bool _hasPrevCrank;
        private ushort _prevCrankRevs;
        private ushort _prevCrankTime1024;
        private bool _hasPrevWheel;
        private uint _prevWheelRevs;
        private ushort _prevWheelTime1024;
        private bool _disposed;

        public TelemetrySnapshot CurrentTelemetry => _snapshot;
        public ITrainerController TrainerController => _trainerController;
        public FtmsTrainerController FtmsController => _trainerController;
        public BleReconnectionManager ReconnectManager => _reconnectManager;

        // ITelemetrySource implementation for direct consumption by Simulation/Presentation
        public bool IsConnected => _snapshot.TrainerState == SensorConnectionState.Connected
            || _snapshot.PowerMeterState == SensorConnectionState.Connected;
        public float PowerWatts => _snapshot.PowerWatts;
        public float CadenceRpm => _snapshot.CadenceRpm;
        public float HeartRateBpm => _snapshot.HeartRateBpm;
        public RoadSurfaceType ActiveSurface { get; set; } = RoadSurfaceType.Asphalt;

        public event Action<BleDeviceInfo> DeviceDiscovered;

        public SensorHub(IBleTransport transport, bool isMockMode = false)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _isMockMode = isMockMode;
            _trainerController = new FtmsTrainerController(_transport);
            _reconnectManager = new BleReconnectionManager();
            _powerMatch = new PowerMatchController();

            _snapshot.IsMockMode = isMockMode;

            _transport.DeviceDiscovered += OnDeviceDiscovered;
            _transport.DeviceConnected += OnDeviceConnected;
            _transport.DeviceDisconnected += OnDeviceDisconnected;
            _transport.CharacteristicValueChanged += OnCharacteristicValueChanged;
            _reconnectManager.ReconnectRequested += OnReconnectRequested;
        }

        public void StartScan()
        {
            _transport.StartScan(ScanServiceUuids);
        }

        public void StopScan()
        {
            _transport.StopScan();
        }

        public void PairDevice(SensorSlot slot, string deviceId, string displayName)
        {
            if (string.IsNullOrEmpty(deviceId)) return;

            _reconnectManager.RegisterSlot(slot, deviceId, displayName);
            _transport.Connect(deviceId);
        }

        public void UnpairSlot(SensorSlot slot)
        {
            string deviceId = _reconnectManager.GetDeviceId(slot);
            if (!string.IsNullOrEmpty(deviceId))
            {
                if (slot == SensorSlot.SmartTrainer)
                {
                    _trainerController.DetachDevice();
                }
                _transport.Disconnect(deviceId);
            }
            _reconnectManager.ClearSlot(slot);
        }

        public void SetPowerMatchEnabled(bool enabled)
        {
            _powerMatchEnabled = enabled;
            if (!enabled)
            {
                _powerMatch.Reset();
            }
        }

        /// <summary>
        /// Commands ERG mode through SensorHub so Power Match automatically regulates the trainer
        /// when an external CPS power meter is paired and enabled.
        /// </summary>
        public void SetErgTargetPower(float workoutTargetWatts)
        {
            _requestedWorkoutErgWatts = Math.Max(0.0f, workoutTargetWatts);
            _snapshot.TargetErgWatts = _requestedWorkoutErgWatts;

            if (!IsPowerMatchEngaged() || _trainerController.ActiveMode != TrainerControlMode.Erg)
            {
                _trainerController.SetErgTargetPower(_requestedWorkoutErgWatts);
            }
        }

        public void SetSimParameters(float gradePct, float crr, float cw, float windSpeedMps)
        {
            _snapshot.TargetSimGradePct = gradePct;
            _trainerController.SetSimParameters(gradePct, crr, cw, windSpeedMps);
        }

        public void Tick(float dtSeconds)
        {
            if (_disposed || dtSeconds <= 0.0f) return;

            _transport.PumpEvents();
            _reconnectManager.Tick(dtSeconds);

            bool pmEngaged = IsPowerMatchEngaged();
            _snapshot.IsPowerMatchActive = pmEngaged;
            if (pmEngaged && _trainerController.ActiveMode == TrainerControlMode.Erg)
            {
                _powerMatchTimer += dtSeconds;
                if (_powerMatchTimer >= 0.25f)
                {
                    float adjusted = _powerMatch.ComputeAdjustedTrainerTarget(
                        _requestedWorkoutErgWatts,
                        _snapshot.ExternalPowerWatts,
                        _snapshot.TrainerPowerWatts,
                        _powerMatchTimer);
                    _powerMatchTimer = 0.0f;
                    _trainerController.SetErgTargetPower(adjusted);
                }
            }

            _trainerController.Tick(dtSeconds);

            // Sync connection states & packet ages (Zero-GC struct fields)
            _snapshot.TrainerState = _reconnectManager.GetState(SensorSlot.SmartTrainer);
            _snapshot.PowerMeterState = _reconnectManager.GetState(SensorSlot.PowerMeter);
            _snapshot.CadenceState = _reconnectManager.GetState(SensorSlot.Cadence);
            _snapshot.HeartRateState = _reconnectManager.GetState(SensorSlot.HeartRate);
            _snapshot.ControlMode = _trainerController.ActiveMode;

            _snapshot.SecondsSincePowerPacket = _snapshot.PowerMeterState == SensorConnectionState.Connected
                ? _reconnectManager.GetPacketAge(SensorSlot.PowerMeter)
                : _reconnectManager.GetPacketAge(SensorSlot.SmartTrainer);
            _snapshot.SecondsSinceHrPacket = _reconnectManager.GetPacketAge(SensorSlot.HeartRate);

            // Priority: external CPS power meter overrides trainer power when connected
            _snapshot.PowerWatts = _snapshot.PowerMeterState == SensorConnectionState.Connected
                ? _snapshot.ExternalPowerWatts
                : _snapshot.TrainerPowerWatts;
        }

        private bool IsPowerMatchEngaged()
        {
            return _powerMatchEnabled
                && _reconnectManager.GetState(SensorSlot.SmartTrainer) == SensorConnectionState.Connected
                && _reconnectManager.GetState(SensorSlot.PowerMeter) == SensorConnectionState.Connected;
        }

        private void OnDeviceDiscovered(BleDeviceInfo info)
        {
            DeviceDiscovered?.Invoke(info);
        }

        private void OnDeviceConnected(string deviceId)
        {
            if (deviceId == _reconnectManager.GetDeviceId(SensorSlot.SmartTrainer))
            {
                bool wasReconnecting = _reconnectManager.GetState(SensorSlot.SmartTrainer) == SensorConnectionState.Reconnecting;
                _reconnectManager.NotifyConnected(SensorSlot.SmartTrainer);
                string name = _reconnectManager.GetDisplayName(SensorSlot.SmartTrainer);

                // Subscribe Control Point indications BEFORE Indoor Bike Data (Geoid VE200 quirk)
                _transport.SubscribeCharacteristic(deviceId, BleUuids.ServiceFtms, BleUuids.CharFtmsControlPoint, isIndication: true);
                _transport.SubscribeCharacteristic(deviceId, BleUuids.ServiceFtms, BleUuids.CharFtmsIndoorBikeData, isIndication: false);

                if (wasReconnecting)
                {
                    _trainerController.OnDeviceReconnected();
                }
                else
                {
                    _trainerController.AttachDevice(deviceId, name);
                }
            }

            if (deviceId == _reconnectManager.GetDeviceId(SensorSlot.PowerMeter))
            {
                _reconnectManager.NotifyConnected(SensorSlot.PowerMeter);
                _transport.SubscribeCharacteristic(deviceId, BleUuids.ServiceCps, BleUuids.CharCpsMeasurement, isIndication: false);
            }

            if (deviceId == _reconnectManager.GetDeviceId(SensorSlot.HeartRate))
            {
                _reconnectManager.NotifyConnected(SensorSlot.HeartRate);
                _transport.SubscribeCharacteristic(deviceId, BleUuids.ServiceHrs, BleUuids.CharHrsMeasurement, isIndication: false);
            }

            if (deviceId == _reconnectManager.GetDeviceId(SensorSlot.Cadence))
            {
                _reconnectManager.NotifyConnected(SensorSlot.Cadence);
                _transport.SubscribeCharacteristic(deviceId, BleUuids.ServiceCsc, BleUuids.CharCscMeasurement, isIndication: false);
            }
        }

        private void OnDeviceDisconnected(string deviceId, string reason)
        {
            for (int i = 0; i < 4; i++)
            {
                SensorSlot slot = (SensorSlot)i;
                if (deviceId == _reconnectManager.GetDeviceId(slot))
                {
                    _reconnectManager.NotifyDisconnected(slot);
                }
            }
        }

        private void OnReconnectRequested(SensorSlot slot, string deviceId)
        {
            _transport.Connect(deviceId);
        }

        private void OnCharacteristicValueChanged(string deviceId, string characteristicUuid, ReadOnlySpan<byte> payload)
        {
            if (characteristicUuid == BleUuids.CharFtmsControlPoint)
            {
                _trainerController.HandleControlPointIndication(payload);
            }
            else if (characteristicUuid == BleUuids.CharFtmsIndoorBikeData)
            {
                if (FtmsIndoorBikeDataParser.TryParse(payload, out FtmsIndoorBikeData data))
                {
                    _reconnectManager.NotifyPacketReceived(SensorSlot.SmartTrainer);
                    if (data.HasInstantaneousPower) _snapshot.TrainerPowerWatts = Math.Max(0, (int)data.InstantaneousPowerWatts);
                    if (data.HasInstantaneousCadence && _reconnectManager.GetState(SensorSlot.Cadence) != SensorConnectionState.Connected)
                    {
                        _snapshot.CadenceRpm = data.InstantaneousCadenceRpm;
                    }
                    if (data.HasInstantaneousSpeed) _snapshot.WheelSpeedMps = data.InstantaneousSpeedMps;
                    if (data.HasHeartRate && _reconnectManager.GetState(SensorSlot.HeartRate) != SensorConnectionState.Connected)
                    {
                        _snapshot.HeartRateBpm = data.HeartRateBpm;
                    }
                }
            }
            else if (characteristicUuid == BleUuids.CharCpsMeasurement)
            {
                if (CpsPowerParser.TryParse(payload, out CpsMeasurementData cps))
                {
                    _reconnectManager.NotifyPacketReceived(SensorSlot.PowerMeter);
                    _snapshot.ExternalPowerWatts = Math.Max(0, (int)cps.InstantaneousPowerWatts);
                    if (cps.HasCrankData)
                    {
                        if (_hasPrevCrank && CscMeasurementParser.TryComputeCadenceRpm(
                            _prevCrankRevs, _prevCrankTime1024,
                            cps.CumulativeCrankRevolutions, cps.LastCrankEventTime1024, out float rpm))
                        {
                            _snapshot.CadenceRpm = rpm;
                        }
                        _prevCrankRevs = cps.CumulativeCrankRevolutions;
                        _prevCrankTime1024 = cps.LastCrankEventTime1024;
                        _hasPrevCrank = true;
                    }
                }
            }
            else if (characteristicUuid == BleUuids.CharHrsMeasurement)
            {
                if (HrsMeasurementParser.TryParse(payload, out HrsMeasurementData hrs))
                {
                    _reconnectManager.NotifyPacketReceived(SensorSlot.HeartRate);
                    _snapshot.HeartRateBpm = hrs.HeartRateBpm;
                }
            }
            else if (characteristicUuid == BleUuids.CharCscMeasurement)
            {
                if (CscMeasurementParser.TryParse(payload, out CscMeasurementData csc))
                {
                    _reconnectManager.NotifyPacketReceived(SensorSlot.Cadence);
                    if (csc.HasCrankData)
                    {
                        if (_hasPrevCrank && CscMeasurementParser.TryComputeCadenceRpm(
                            _prevCrankRevs, _prevCrankTime1024,
                            csc.CumulativeCrankRevolutions, csc.LastCrankEventTime1024, out float rpm))
                        {
                            _snapshot.CadenceRpm = rpm;
                        }
                        _prevCrankRevs = csc.CumulativeCrankRevolutions;
                        _prevCrankTime1024 = csc.LastCrankEventTime1024;
                        _hasPrevCrank = true;
                    }
                    if (csc.HasWheelData)
                    {
                        if (_hasPrevWheel && CscMeasurementParser.TryComputeWheelSpeedMps(
                            _prevWheelRevs, _prevWheelTime1024,
                            csc.CumulativeWheelRevolutions, csc.LastWheelEventTime1024, 2.096f, out float speed))
                        {
                            _snapshot.WheelSpeedMps = speed;
                        }
                        _prevWheelRevs = csc.CumulativeWheelRevolutions;
                        _prevWheelTime1024 = csc.LastWheelEventTime1024;
                        _hasPrevWheel = true;
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            _transport.DeviceDiscovered -= OnDeviceDiscovered;
            _transport.DeviceConnected -= OnDeviceConnected;
            _transport.DeviceDisconnected -= OnDeviceDisconnected;
            _transport.CharacteristicValueChanged -= OnCharacteristicValueChanged;
            _reconnectManager.ReconnectRequested -= OnReconnectRequested;
            _transport.Dispose();
            _disposed = true;
        }
    }
}
