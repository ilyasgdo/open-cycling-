using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using Velo.Core.Data;
using Velo.Hardware;
using Velo.Hardware.Native;

namespace Velo.Presentation.Hardware
{
    /// <summary>
    /// Pairing screen &amp; cyclist profile controller (4 slots: Smart Trainer, Power Meter, Cadence, HR).
    /// Supports seamless toggling between native BLE and Mock Trainer (Geoid VE200 simulator),
    /// with Zero-GC live telemetry readouts via ZeroGcTextFormatter.
    /// </summary>
    public sealed class PairingScreenController : MonoBehaviour
    {
        [Header("Mode")]
        [SerializeField] private bool _useMockTrainer = true;
        [SerializeField] private bool _enablePowerMatch;

        [Header("Zero-GC Live Readouts (Optional)")]
        [SerializeField] private TMP_Text _trainerSlotText;
        [SerializeField] private TMP_Text _powerSlotText;
        [SerializeField] private TMP_Text _cadenceSlotText;
        [SerializeField] private TMP_Text _hrSlotText;

        private SensorHub _sensorHub;
        private MockBleTransport _mockTransport;
        private PairedDevicesStore _pairedStore;
        private CyclistProfileData _profile;
        private EquippedGearStats _equippedGear;
        private ZeroGcTextFormatter _formatter;
        private float _uiRefreshTimer;

        public ISensorHub SensorHub => _sensorHub;
        public CyclistProfileData Profile => _profile;
        public EquippedGearStats EquippedGear => _equippedGear;

        private string ProfileFilePath => Path.Combine(Application.persistentDataPath, "cyclist_profile.json");
        private string PairedDevicesFilePath => Path.Combine(Application.persistentDataPath, "paired_devices.json");

        private void Awake()
        {
            _formatter = new ZeroGcTextFormatter(128);
            LoadOrCreateProfile();
            _pairedStore = new PairedDevicesStore(PairedDevicesFilePath);
            _equippedGear = new EquippedGearStats();
            InitializeHardware(_useMockTrainer);
        }

        public void InitializeHardware(bool useMock)
        {
            _sensorHub?.Dispose();
            _useMockTrainer = useMock;

            if (useMock)
            {
                _mockTransport = new MockBleTransport();
                _sensorHub = new SensorHub(_mockTransport, isMockMode: true);
                _sensorHub.PairDevice(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);
                _sensorHub.PairDevice(SensorSlot.HeartRate, MockBleTransport.MockHrId, MockBleTransport.MockHrName);
            }
            else
            {
                _mockTransport = null;
                NativeBleTransport nativeTransport = new NativeBleTransport();
                _sensorHub = new SensorHub(nativeTransport, isMockMode: false);
                _sensorHub.StartScan();
                _pairedStore?.AutoConnectSavedDevices(_sensorHub);
            }

            _sensorHub.SetPowerMatchEnabled(_enablePowerMatch);
            _sensorHub.TrainerController.TrainerDifficulty = _profile.TrainerDifficulty;
        }

        public void PairAndRemember(SensorSlot slot, string deviceId, string displayName)
        {
            _sensorHub?.PairDevice(slot, deviceId, displayName);
            _pairedStore?.SaveSlot(slot, deviceId, displayName);
        }

        public RiderPhysicsParams BuildLocalRiderPhysicsParams(bool isTimeTrial = false)
        {
            return _equippedGear.ToRiderPhysicsParams(_profile, preferredLaneD: 1.2f, isTimeTrial: isTimeTrial);
        }

        public void SaveProfile()
        {
            _profile.ClampToValidRanges();
            string json = JsonUtility.ToJson(_profile, prettyPrint: true);
            File.WriteAllText(ProfileFilePath, json);
        }

        private void LoadOrCreateProfile()
        {
            if (File.Exists(ProfileFilePath))
            {
                string json = File.ReadAllText(ProfileFilePath);
                _profile = JsonUtility.FromJson<CyclistProfileData>(json) ?? new CyclistProfileData();
            }
            else
            {
                _profile = new CyclistProfileData();
            }
            _profile.ClampToValidRanges();
        }

        private void Update()
        {
            if (_sensorHub == null) return;

            float dt = Time.deltaTime;
            if (_mockTransport != null)
            {
                Keyboard kb = Keyboard.current;
                if (kb != null)
                {
                    if (kb.equalsKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame)
                    {
                        _mockTransport.AdjustManualPower(+10.0f);
                    }
                    else if (kb.minusKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame)
                    {
                        _mockTransport.AdjustManualPower(-10.0f);
                    }
                }
                _mockTransport.Tick(dt);
            }

            _sensorHub.Tick(dt);

            _uiRefreshTimer += dt;
            if (_uiRefreshTimer >= 0.25f)
            {
                _uiRefreshTimer = 0.0f;
                RefreshZeroGcSlotReadouts();
            }
        }

        private void RefreshZeroGcSlotReadouts()
        {
            TelemetrySnapshot t = _sensorHub.CurrentTelemetry;

            if (_trainerSlotText != null)
            {
                _formatter.Clear()
                    .AppendLiteral("Trainer: ")
                    .AppendInt((int)t.TrainerPowerWatts)
                    .AppendLiteral(" W (")
                    .AppendLiteral(GetStateLabel(t.TrainerState))
                    .AppendChar(')');
                _trainerSlotText.SetCharArray(_formatter.Buffer, 0, _formatter.Length);
            }

            if (_powerSlotText != null)
            {
                _formatter.Clear()
                    .AppendLiteral("Power: ")
                    .AppendInt((int)t.PowerWatts)
                    .AppendLiteral(" W (")
                    .AppendFixed(_profile.ComputeWattsPerKg(t.PowerWatts), 2)
                    .AppendLiteral(" W/kg)");
                _powerSlotText.SetCharArray(_formatter.Buffer, 0, _formatter.Length);
            }

            if (_cadenceSlotText != null)
            {
                _formatter.Clear()
                    .AppendLiteral("Cadence: ")
                    .AppendInt((int)t.CadenceRpm)
                    .AppendLiteral(" rpm");
                _cadenceSlotText.SetCharArray(_formatter.Buffer, 0, _formatter.Length);
            }

            if (_hrSlotText != null)
            {
                _formatter.Clear()
                    .AppendLiteral("HR: ")
                    .AppendInt((int)t.HeartRateBpm)
                    .AppendLiteral(" bpm (")
                    .AppendLiteral(GetStateLabel(t.HeartRateState))
                    .AppendChar(')');
                _hrSlotText.SetCharArray(_formatter.Buffer, 0, _formatter.Length);
            }
        }

        private static string GetStateLabel(SensorConnectionState state)
        {
            switch (state)
            {
                case SensorConnectionState.Connected: return "OK";
                case SensorConnectionState.Reconnecting: return "RECONNECT";
                case SensorConnectionState.Connecting: return "CONN";
                case SensorConnectionState.Scanning: return "SCAN";
                default: return "OFF";
            }
        }

        private void OnDestroy()
        {
            _sensorHub?.Dispose();
        }
    }
}
