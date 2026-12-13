using System;
using Velo.Core.Data;
using Velo.Hardware.Parsers;

namespace Velo.Hardware
{
    /// <summary>
    /// Sequential, throttled, Zero-GC FTMS Control Point (0x2AD9) controller.
    /// Enforces RULES.md §3:
    /// - Max 2-4 Hz command rate (per DeviceQuirks, e.g. Geoid VE200 = 300 ms)
    /// - Deadband: >= 0.1% grade or >= 1 W target power (or 2 s heartbeat)
    /// - Safe inclination/power clamping &amp; automatic control re-acquisition on reconnect
    /// </summary>
    public sealed class FtmsTrainerController : ITrainerController
    {
        private const int QueueCapacity = 16;
        private const float GradeDeadbandPct = 0.1f;
        private const float PowerDeadbandWatts = 1.0f;

        private struct QueuedCommand
        {
            public FtmsOpCode OpCode;
            public int Length;
            public byte B0, B1, B2, B3, B4, B5, B6;
        }

        private readonly IBleTransport _transport;
        private readonly QueuedCommand[] _queue = new QueuedCommand[QueueCapacity];
        private readonly byte[] _txBuffer = new byte[8];

        private string _deviceId;
        private TrainerDeviceQuirks _quirks = DeviceQuirks.GenericFtms;

        private int _qHead;
        private int _qCount;
        private bool _awaitingAck;
        private FtmsOpCode _inFlightOpCode;
        private float _ackTimer;
        private float _cooldownTimer;
        private float _heartbeatTimer;

        private bool _hasControl;
        private TrainerControlMode _activeMode;
        private float _trainerDifficulty = 1.0f;

        // Desired vs last-sent setpoints for deadband & automatic replay on reconnect
        private bool _hasPendingSim;
        private float _desiredSimGradePct;
        private float _desiredSimCrr = 0.0040f;
        private float _desiredSimCw = 0.51f;
        private float _desiredSimWindMps;

        private float _lastSentSimGradePct = float.NaN;
        private float _lastSentSimCrr = float.NaN;
        private float _lastSentSimWindMps = float.NaN;

        private bool _hasPendingErg;
        private float _desiredErgWatts;
        private float _lastSentErgWatts = float.NaN;

        public bool HasControl => _hasControl;
        public TrainerControlMode ActiveMode => _activeMode;
        public TrainerDeviceQuirks ActiveQuirks => _quirks;
        public int PendingQueueCount => _qCount;
        public int CommandsSentCount { get; private set; }

        public float TrainerDifficulty
        {
            get => _trainerDifficulty;
            set => _trainerDifficulty = Math.Clamp(value, 0.0f, 1.0f);
        }

        public float MinGradePct { get; private set; } = -10.0f;
        public float MaxGradePct { get; private set; } = 20.0f;
        public float MinPowerWatts { get; private set; } = 0.0f;
        public float MaxPowerWatts { get; private set; } = 2200.0f;

        public FtmsTrainerController(IBleTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public void AttachDevice(string deviceId, string deviceName)
        {
            _deviceId = deviceId;
            _quirks = DeviceQuirks.ResolveByDeviceName(deviceName);
            MinGradePct = _quirks.MinGradePct;
            MaxGradePct = _quirks.MaxGradePct;
            MinPowerWatts = _quirks.MinPowerWatts;
            MaxPowerWatts = _quirks.MaxPowerWatts;

            ResetQueueState();
            RequestControl();
        }

        public void DetachDevice()
        {
            _deviceId = null;
            _hasControl = false;
            ResetQueueState();
        }

        /// <summary>
        /// Called automatically by SensorHub/BleReconnectionManager after a BLE drop recovers.
        /// Re-acquires FTMS Control Point and replays the latest SIM/ERG setpoint seamlessly.
        /// </summary>
        public void OnDeviceReconnected()
        {
            if (string.IsNullOrEmpty(_deviceId))
            {
                return;
            }

            _hasControl = false;
            ResetQueueState();
            _lastSentSimGradePct = float.NaN;
            _lastSentErgWatts = float.NaN;

            RequestControl();
            if (_activeMode == TrainerControlMode.Erg)
            {
                _hasPendingErg = true;
            }
            else if (_activeMode == TrainerControlMode.Sim)
            {
                _hasPendingSim = true;
            }
        }

        public void ApplyReportedInclinationRange(float minPct, float maxPct)
        {
            MinGradePct = Math.Max(minPct, _quirks.MinGradePct);
            MaxGradePct = Math.Min(maxPct, _quirks.MaxGradePct);
        }

        public void ApplyReportedPowerRange(float minW, float maxW)
        {
            MinPowerWatts = Math.Max(minW, _quirks.MinPowerWatts);
            MaxPowerWatts = Math.Min(maxW, _quirks.MaxPowerWatts);
        }

        public void RequestControl()
        {
            if (string.IsNullOrEmpty(_deviceId)) return;
            int len = FtmsControlPointCodec.EncodeRequestControl(_txBuffer);
            Enqueue(FtmsOpCode.RequestControl, len);
            int startLen = FtmsControlPointCodec.EncodeStartOrResume(_txBuffer);
            Enqueue(FtmsOpCode.StartOrResume, startLen);
        }

        public void ResetTrainer()
        {
            if (string.IsNullOrEmpty(_deviceId)) return;
            _hasControl = false;
            int len = FtmsControlPointCodec.EncodeReset(_txBuffer);
            Enqueue(FtmsOpCode.Reset, len);
        }

        public void SetSimParameters(float gradePct, float crr, float cw, float windSpeedMps)
        {
            float scaledGrade = gradePct * _trainerDifficulty;
            float clampedGrade = Math.Clamp(scaledGrade, MinGradePct, MaxGradePct);

            bool modeChanged = _activeMode != TrainerControlMode.Sim;
            _activeMode = TrainerControlMode.Sim;
            _desiredSimGradePct = clampedGrade;
            _desiredSimCrr = crr;
            _desiredSimCw = cw;
            _desiredSimWindMps = windSpeedMps;
            _hasPendingErg = false;

            if (modeChanged
                || float.IsNaN(_lastSentSimGradePct)
                || Math.Abs(clampedGrade - _lastSentSimGradePct) >= GradeDeadbandPct
                || Math.Abs(crr - _lastSentSimCrr) >= 0.0005f
                || Math.Abs(windSpeedMps - _lastSentSimWindMps) >= 0.2f)
            {
                _hasPendingSim = true;
            }
        }

        public void SetErgTargetPower(float targetWatts)
        {
            float clampedPower = Math.Clamp(targetWatts, MinPowerWatts, MaxPowerWatts);

            bool modeChanged = _activeMode != TrainerControlMode.Erg;
            _activeMode = TrainerControlMode.Erg;
            _desiredErgWatts = clampedPower;
            _hasPendingSim = false;

            if (modeChanged
                || float.IsNaN(_lastSentErgWatts)
                || Math.Abs(clampedPower - _lastSentErgWatts) >= PowerDeadbandWatts)
            {
                _hasPendingErg = true;
            }
        }

        public void HandleControlPointIndication(ReadOnlySpan<byte> payload)
        {
            if (!FtmsControlPointCodec.TryDecodeResponse(payload, out FtmsControlResponse resp))
            {
                return;
            }

            if (_awaitingAck && resp.RequestOpCode == _inFlightOpCode)
            {
                _awaitingAck = false;
                _ackTimer = 0.0f;
            }

            if (resp.RequestOpCode == FtmsOpCode.RequestControl)
            {
                _hasControl = resp.ResultCode == FtmsResultCode.Success;
            }
            else if (resp.ResultCode == FtmsResultCode.ControlNotPermitted)
            {
                // Re-request control automatically if trainer dropped control ownership
                _hasControl = false;
                RequestControl();
            }
        }

        public void Tick(float dtSeconds)
        {
            if (string.IsNullOrEmpty(_deviceId) || dtSeconds <= 0.0f)
            {
                return;
            }

            if (_cooldownTimer > 0.0f)
            {
                _cooldownTimer -= dtSeconds;
            }

            if (_awaitingAck)
            {
                _ackTimer += dtSeconds;
                if (_ackTimer >= _quirks.AckTimeoutSeconds)
                {
                    // Timeout recovery without deadlocking queue
                    if (_inFlightOpCode == FtmsOpCode.RequestControl)
                    {
                        _hasControl = true; // Some trainers omit 0x80 ack on 0x00; proceed cautiously
                    }
                    _awaitingAck = false;
                    _ackTimer = 0.0f;
                }
                return;
            }

            _heartbeatTimer += dtSeconds;
            if (_heartbeatTimer >= _quirks.HeartbeatIntervalSeconds && _hasControl)
            {
                _heartbeatTimer = 0.0f;
                if (_activeMode == TrainerControlMode.Sim) _hasPendingSim = true;
                else if (_activeMode == TrainerControlMode.Erg) _hasPendingErg = true;
            }

            if (_cooldownTimer > 0.0f)
            {
                return;
            }

            // Priority 1: Drain queued handshake / control commands
            if (_qCount > 0)
            {
                QueuedCommand cmd = Dequeue();
                SendCommand(in cmd);
                return;
            }

            if (!_hasControl)
            {
                return;
            }

            // Priority 2: Send latest throttled SIM or ERG setpoint
            if (_hasPendingErg && _activeMode == TrainerControlMode.Erg)
            {
                int len = FtmsControlPointCodec.EncodeSetTargetPower(_txBuffer, _desiredErgWatts);
                _lastSentErgWatts = _desiredErgWatts;
                _hasPendingErg = false;
                _heartbeatTimer = 0.0f;
                SendRaw(FtmsOpCode.SetTargetPower, len);
            }
            else if (_hasPendingSim && _activeMode == TrainerControlMode.Sim)
            {
                int len = FtmsControlPointCodec.EncodeIndoorBikeSimulation(
                    _txBuffer,
                    _desiredSimWindMps,
                    _desiredSimGradePct,
                    _desiredSimCrr,
                    _desiredSimCw);
                _lastSentSimGradePct = _desiredSimGradePct;
                _lastSentSimCrr = _desiredSimCrr;
                _lastSentSimWindMps = _desiredSimWindMps;
                _hasPendingSim = false;
                _heartbeatTimer = 0.0f;
                SendRaw(FtmsOpCode.SetIndoorBikeSimulation, len);
            }
        }

        private void Enqueue(FtmsOpCode opCode, int len)
        {
            if (_qCount >= QueueCapacity || len <= 0)
            {
                return;
            }

            int tail = (_qHead + _qCount) % QueueCapacity;
            _queue[tail] = new QueuedCommand
            {
                OpCode = opCode,
                Length = len,
                B0 = _txBuffer[0],
                B1 = len > 1 ? _txBuffer[1] : (byte)0,
                B2 = len > 2 ? _txBuffer[2] : (byte)0,
                B3 = len > 3 ? _txBuffer[3] : (byte)0,
                B4 = len > 4 ? _txBuffer[4] : (byte)0,
                B5 = len > 5 ? _txBuffer[5] : (byte)0,
                B6 = len > 6 ? _txBuffer[6] : (byte)0
            };
            _qCount++;
        }

        private QueuedCommand Dequeue()
        {
            QueuedCommand cmd = _queue[_qHead];
            _qHead = (_qHead + 1) % QueueCapacity;
            _qCount--;
            return cmd;
        }

        private void SendCommand(in QueuedCommand cmd)
        {
            _txBuffer[0] = cmd.B0;
            _txBuffer[1] = cmd.B1;
            _txBuffer[2] = cmd.B2;
            _txBuffer[3] = cmd.B3;
            _txBuffer[4] = cmd.B4;
            _txBuffer[5] = cmd.B5;
            _txBuffer[6] = cmd.B6;
            SendRaw(cmd.OpCode, cmd.Length);
        }

        private void SendRaw(FtmsOpCode opCode, int length)
        {
            _inFlightOpCode = opCode;
            _awaitingAck = true;
            _ackTimer = 0.0f;
            _cooldownTimer = _quirks.MinCommandIntervalSeconds;
            CommandsSentCount++;

            _transport.WriteCharacteristic(
                _deviceId,
                BleUuids.ServiceFtms,
                BleUuids.CharFtmsControlPoint,
                new ReadOnlySpan<byte>(_txBuffer, 0, length),
                withResponse: true);
        }

        private void ResetQueueState()
        {
            _qHead = 0;
            _qCount = 0;
            _awaitingAck = false;
            _ackTimer = 0.0f;
            _cooldownTimer = 0.0f;
            _heartbeatTimer = 0.0f;
        }
    }
}
