using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Velo.Core.Data;
using Velo.Core.Data.Analytics;
using Velo.Core.Data.Export;
using Velo.Core.Data.Gamification;
using Velo.Core.Data.Routes;
using Velo.Core.Data.Workouts;
using Velo.Core.Simulation;
using Velo.Core.Simulation.Gamification;
using Velo.Core.Simulation.Workouts;
using Velo.Hardware;
using Velo.Hardware.Native;
using Velo.Network.Interpolation;
using Velo.Network.Protocol;
using Velo.Network.Sync;
using Velo.Network.Transport;
using Velo.Presentation.Assets;
using Velo.Presentation.Audio;
using Velo.Presentation.CameraRig;
using Velo.Presentation.Companion;
using Velo.Presentation.Data;
using Velo.Presentation.Gamification;
using Velo.Presentation.Instancing;
using Velo.Presentation.Pooling;
using Velo.Presentation.Quality;
using Velo.Presentation.UI;
using Velo.Presentation.World;
using Velo.Procedural.Spline;

namespace Velo.Presentation.Sandbox
{
    /// <summary>
    /// Unified playable ride controller integrating Phases 01–08 + Sprint A (Persistent Cyclist Profile)
    /// + Sprint B (Pro Telemetry, Live NP/IF/TSS/Drafting, 3 km Elevation Profile, Workout Timeline,
    /// Post-Ride Power Curve, 1-click Garmin .FIT export, Strava sync &amp; 90-day PMC History):
    /// - Strictly 0 B GC Alloc inside `ExecuteRideFrame(float dt)`
    /// - Real macOS CoreBluetooth (`NativeBleTransport` / Geoid VE200) by default with 0 W until paired
    /// - Live Theme v1 (Stylized) <-> Theme v2 (Photorealistic) swap via 'T' or Menu
    /// </summary>
    public sealed class MainRideController : MonoBehaviour
    {
        [Header("Addressable Themes")]
        [SerializeField] private ThemeCatalogSO _themeV1Stylized;
        [SerializeField] private ThemeCatalogSO _themeV2Photoreal;

        [Header("Scene References")]
        [SerializeField] private Camera _mainCamera;
        [SerializeField] private Light _directionalLight;
        [SerializeField] private Volume _globalVolume;
        [SerializeField] private TMP_Text _hudOverlayText;

        [Header("Ride Parameters")]
        [SerializeField] private int _pelotonSize = 100;
        [SerializeField] private float _mockInitialWatts = 250.0f;
        [SerializeField] private bool _startInThemeV2 = true;
        [SerializeField] private bool _openZwiftMenuOnStart = true;

        private AddressableAssetCatalog _assetCatalog;
        private MapTo3DWorldBuilder _worldBuilder;
        private InstancedPropBatcher _propBatcher;
        private RoadSpline3D _activeSpline;
        private SimulationWorld _simulationWorld;
        private RiderVisualPool _riderPool;
        private SegmentTimerEngine _segmentTimer;
        private SegmentAndPacerVisualController _segmentVisuals;
        private ProgressionAndGarageService _progression;
        private WorkoutRunner _workoutRunner;
        private WorkoutDefinition _loadedWorkout;
        private WorkoutDefinition _activeWorkout;
        private WorkoutStepOutput _lastWorkoutStep;
        private IBleTransport _activeBleTransport;
        private MockBleTransport _mockBle;
        private SensorHub _sensorHub;
        private PairedDevicesStore _pairedStore;
        private CyclistProfileStore _profileStore;
        private RideHistoryStore _rideHistoryStore;
        private CustomRoutesLibrary _customRoutesLibrary;
        private LiveRideAnalyticsTracker _liveAnalytics;
        private ActivityRecorder _activityRecorder;
        private StravaSyncService _stravaSync;
        private NetworkClient _networkClient;
        private MultiplayerWorldView _multiplayerWorldView;
        private ZeroGcTextFormatter _hudFormatter;
        private CyclistProfileData _profile;
        private ZwiftStyleMenuUI _zwiftMenu;
        private RideCameraController _cameraController;
        private DynamicWeatherAndSkyController _weatherController;
        private WorldRenderModeManager _renderModeManager;
        private LivingWorldAmbienceController _livingAmbience;
        private LivingTrafficAndConvoyController _trafficConvoy;
        private CyclingPowerUpSystem _powerUpSystem;
        private PelotonNameplateOverlay _nameplateOverlay;
        private ProceduralCyclingAudioEngine _audioEngine;
        private HoloReplayController _holoReplay;
        private CompanionWebServer _companionServer;
        private int _liveRaceRank = 1;
        private int _liveRaceTotal = 1;
        private float _pacerAssistTimer;
        private float _pacerAssistSpeedMps;
        private string _activeToastMessage = string.Empty;
        private float _toastRemainingSec;
        private readonly StringBuilder _leaderboardSb = new StringBuilder(256);
        private readonly List<BleDeviceInfo> _discoveredDevices = new List<BleDeviceInfo>(16);
        private readonly Dictionary<SensorSlot, string> _slotDeviceNames = new Dictionary<SensorSlot, string>(4);

        private Transform _worldRoot;
        private Transform _poolRoot;
        private Transform _archesRoot;

        private string _activeRouteFile = "03_hilly_cobbles_gravel_15km.gpx";
        private string _activeRouteTitle = "03 · Hilly Cobbles & Gravel 15 km";
        private string _currentLocationBanner = string.Empty;
        private List<OsmPlaceMarker> _activePlaceMarkers;
        private List<OsmRoadNameMarker> _activeRoadNames;
        private string[] _preformattedPlaceToasts;
        private int _lastPlaceMarkerIdx = -1;
        private int _lastRoadNameIdx = -1;
        private string _multiplayerHost = "127.0.0.1";
        private string _multiplayerStatus = "Mode Solo (non connecté au serveur)";
        private string _lastExportedFitPath = string.Empty;
        private string _stravaStatusMessage = "Strava prêt (configure tes identifiants OAuth ou exporte en .FIT)";
        private float _networkSendTimer;
        private bool _usingThemeV2;
        private bool _isSwappingTheme;
        private bool _workoutActive;
        private bool _hasTmpSettings;
        private bool _isSimulatorMode;
        private bool _isScanningBle;
        private bool _powerMatchEnabled;
        private GraphicsQualityTier _qualityTier;
        private GraphicsProfileSettings _qualitySettings;
        private double _rideClockSec;
        private long _sessionStartUnix;
        private int _sessionStartXp;
        private long _sessionStartDrops;
        private float _activeBaseCdA = 0.32f;
        private float _mockWatts;
        private float _currentPowerWatts;
        private float _currentCadenceRpm;
        private float _currentHeartRateBpm;
        private float _currentSpeedKmh;
        private float _currentDistanceKm;
        private float _currentGradePercent;
        private float _workoutTargetWatts;
        private float _fpsAccum;
        private int _fpsFrames;
        private float _currentFps = 60.0f;
        private float _hudTimer;

        public bool IsInitialized { get; private set; }
        public bool IsUsingThemeV2 => _usingThemeV2;
        public string ActiveThemeId => _assetCatalog != null && _assetCatalog.ActiveTheme != null ? _assetCatalog.ActiveTheme.ThemeId : string.Empty;
        public int ActiveAvatarCount => _riderPool != null ? _riderPool.ActiveCount : 0;
        public int ActivePropDrawCalls => _propBatcher != null ? _propBatcher.LastSubmittedDrawCalls : 0;
        public int ActiveRoadChunkCount => _worldBuilder != null ? _worldBuilder.ActiveRoadChunkCount : 0;

        // Profile, Analytics, History, Custom 2D Routes & Export accessors (Sprint A, B & C)
        public CyclistProfileData Profile => _profile;
        public LiveRideAnalyticsTracker LiveAnalytics => _liveAnalytics;
        public RideHistoryStore RideHistory => _rideHistoryStore;
        public CustomRoutesLibrary CustomRoutes => _customRoutesLibrary;
        public string MapTileCacheDirectory => Path.Combine(Application.persistentDataPath, "TileCache");
        public string ActiveRouteTitle => _activeRouteTitle;
        public string CurrentLocationBanner => _currentLocationBanner;
        public string CurrentCameraLabel => _cameraController != null ? _cameraController.CurrentModeLabel : "CAM 1";
        public string CurrentWeatherLabel => _weatherController != null ? _weatherController.CurrentWeatherLabel : "MÉTÉO · Soleil";
        public WorldRenderMode ActiveWorldRenderMode => _renderModeManager != null ? _renderModeManager.ActiveMode : WorldRenderMode.Procedural;
        public bool IsCesiumHybridMode => _renderModeManager != null && _renderModeManager.IsHybridActive;
        public string WorldRenderModeLabel => IsCesiumHybridMode ? "3D: GOOGLE" : "3D: PROC";
        public float CesiumLoadProgress01 => _renderModeManager != null ? _renderModeManager.CesiumLoadProgress01 : 0.0f;
        public int CesiumLoadedTileCount => _renderModeManager != null ? _renderModeManager.CesiumLoadedTileCount : 0;
        public float CesiumManualHeightOffsetMeters => _renderModeManager != null ? _renderModeManager.ManualHeightOffsetMeters : 0.0f;
        public float CesiumCalibratedOffsetMeters => _renderModeManager != null ? _renderModeManager.CalibratedGeoidOffsetMeters : 0.0f;
        public bool IsCesiumCorridorClippingEnabled => _renderModeManager != null && _renderModeManager.IsCorridorClippingEnabled;
        public bool IsCesiumHighDetail => _renderModeManager != null && _renderModeManager.IsCesiumHighDetail;
        private double _lastCesiumCorridorSlideS = -9999.0;
        public bool IsAudioMuted => _audioEngine != null && _audioEngine.IsMuted;
        public bool IsHoloGhostActive => _holoReplay != null && _holoReplay.IsGhostActive;
        public float HoloGhostLeadMeters => _holoReplay != null ? _holoReplay.GhostLeadMeters : 0.0f;
        public string CompanionUrl => _companionServer != null ? _companionServer.LanUrl : "http://127.0.0.1:8080";
        public bool IsCompanionRunning => _companionServer != null && _companionServer.IsRunning;
        public CyclingPowerUpSystem PowerUpSystem => _powerUpSystem;
        public int LiveRaceRank => _liveRaceRank;
        public int LiveRaceTotal => _liveRaceTotal;
        public int TotalDrops => _powerUpSystem != null ? _powerUpSystem.TotalDrops : 0;
        public string ActiveToastMessage
        {
            get
            {
                if (_toastRemainingSec > 0.0f) return _activeToastMessage;
                if (_powerUpSystem != null && _powerUpSystem.HasActiveToast) return _powerUpSystem.ActiveToastText;
                return string.Empty;
            }
        }
        public string LastExportedFitPath => _lastExportedFitPath;
        public string StravaStatusMessage => _stravaStatusMessage;
        public float ActiveEffectiveCdA => _activeBaseCdA;

        // Live telemetry, Workout, Segment, BLE & Multiplayer accessors
        public float CurrentPowerWatts => _currentPowerWatts;
        public float CurrentSmoothedPowerWatts => _liveAnalytics != null && _profile != null
            ? _liveAnalytics.GetSmoothedPower(_profile.PowerSmoothing)
            : _currentPowerWatts;
        public float CurrentCadenceRpm => _currentCadenceRpm;
        public float CurrentHeartRateBpm => _currentHeartRateBpm;
        public float CurrentSpeedKmh => _currentSpeedKmh;
        public float CurrentDistanceKm => _liveAnalytics != null ? _liveAnalytics.TotalDistanceKm : _currentDistanceKm;
        public float CurrentElevationGainMeters => _liveAnalytics != null ? _liveAnalytics.TotalElevationGainMeters : 0.0f;
        public float CurrentGradePercent => _currentGradePercent;
        public float CurrentFps => _currentFps;
        public double RideElapsedSeconds => _rideClockSec;
        public bool IsWorkoutActive => _workoutActive;
        public float WorkoutTargetWatts => _workoutTargetWatts;
        public WorkoutStepOutput LastWorkoutStep => _lastWorkoutStep;
        public WorkoutDefinition ActiveWorkoutDefinition => _activeWorkout;
        public float WorkoutEarnedStarsTotal => _workoutRunner != null ? _workoutRunner.EarnedStarsTotal : 0.0f;
        public LiveSegmentTimingState LiveSegmentState => _segmentTimer != null ? _segmentTimer.LiveState : default;
        public int PlayerLevel => _progression != null ? _progression.Progression.Level : 1;
        public int PlayerXp => _progression != null ? (int)_progression.Progression.TotalXp : 0;
        public long PlayerCurrency => _progression != null ? _progression.Progression.VirtualCurrency : 0;
        public GraphicsQualityTier CurrentQualityTier => _qualityTier;
        public bool IsSimulatorMode => _isSimulatorMode;
        public bool IsScanningBle => _isScanningBle;
        public bool IsPowerMatchEnabled => _powerMatchEnabled;
        public bool IsBluetoothPoweredOn => _activeBleTransport != null && _activeBleTransport.IsBluetoothPoweredOn;
        public bool IsAnyPowerSourceConnected => _sensorHub != null && _sensorHub.IsConnected;
        public TelemetrySnapshot CurrentTelemetry => _sensorHub != null ? _sensorHub.CurrentTelemetry : default;
        public IReadOnlyList<BleDeviceInfo> DiscoveredDevices => _discoveredDevices;
        public bool IsMultiplayerConnected => _networkClient != null && _networkClient.IsConnected && _multiplayerWorldView != null;
        public string MultiplayerHost => _multiplayerHost;
        public string MultiplayerStatus => _multiplayerStatus;
        public uint MultiplayerLocalRiderId => _networkClient != null ? _networkClient.LocalRiderId : 0u;
        public int MultiplayerRemoteCount => _multiplayerWorldView != null ? _multiplayerWorldView.ActiveRemoteCount : 0;

        private async void Start()
        {
            try
            {
                await InitializeRideAsync();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[VELO] Startup error: {ex}");
            }
        }

        public async Task InitializeRideAsync()
        {
            if (IsInitialized)
            {
                return;
            }

            _qualityTier = GraphicsProfileSelector.DetectRecommendedTier();
            _qualitySettings = GraphicsProfileSelector.ApplyTier(_qualityTier);
            _mockWatts = _mockInitialWatts;

            if (_mainCamera == null)
            {
                _mainCamera = Camera.main;
            }

            _worldRoot = new GameObject("MapTo3D_WorldRoot").transform;
            _worldRoot.SetParent(transform, false);
            _poolRoot = new GameObject("RiderAvatarPoolRoot").transform;
            _poolRoot.SetParent(transform, false);
            _archesRoot = new GameObject("SegmentArchesRoot").transform;
            _archesRoot.SetParent(transform, false);

            _assetCatalog = new AddressableAssetCatalog();
            _worldBuilder = new MapTo3DWorldBuilder(_worldRoot);
            _propBatcher = new InstancedPropBatcher();
            _riderPool = new RiderVisualPool(_poolRoot, math.clamp(_pelotonSize, 10, 100));
            _segmentTimer = new SegmentTimerEngine();
            _segmentVisuals = new SegmentAndPacerVisualController(_archesRoot);
            _holoReplay = new HoloReplayController(_archesRoot, Path.Combine(Application.persistentDataPath, "velo_holoreplays.json"));

            RiderProgressionData demoProgression = new RiderProgressionData
            {
                Level = 10,
                TotalXp = 28000.0,
                VirtualCurrency = 250000
            };
            _progression = new ProgressionAndGarageService(demoProgression);
            _workoutRunner = new WorkoutRunner();
            _hudFormatter = new ZeroGcTextFormatter(512);
            _liveAnalytics = new LiveRideAnalyticsTracker();
            _activityRecorder = new ActivityRecorder();
            _cameraController = new RideCameraController();

            _weatherController = gameObject.GetComponent<DynamicWeatherAndSkyController>();
            if (_weatherController == null) _weatherController = gameObject.AddComponent<DynamicWeatherAndSkyController>();
            _weatherController.Initialize(_directionalLight);

            _renderModeManager = gameObject.GetComponent<WorldRenderModeManager>();
            if (_renderModeManager == null) _renderModeManager = gameObject.AddComponent<WorldRenderModeManager>();
            _renderModeManager.Initialize(_directionalLight, OnWorldRenderModeChanged);

            _livingAmbience = gameObject.GetComponent<LivingWorldAmbienceController>();
            if (_livingAmbience == null) _livingAmbience = gameObject.AddComponent<LivingWorldAmbienceController>();
            _livingAmbience.Initialize();

            _trafficConvoy = gameObject.GetComponent<LivingTrafficAndConvoyController>();
            if (_trafficConvoy == null) _trafficConvoy = gameObject.AddComponent<LivingTrafficAndConvoyController>();
            _trafficConvoy.Initialize();

            _powerUpSystem = new CyclingPowerUpSystem();
            _powerUpSystem.ResetForNewRide(0);

            if (!Application.isBatchMode)
            {
                _audioEngine = gameObject.GetComponent<ProceduralCyclingAudioEngine>();
                if (_audioEngine == null) _audioEngine = gameObject.AddComponent<ProceduralCyclingAudioEngine>();
                _audioEngine.Initialize();

                _companionServer = new CompanionWebServer(CompanionWebServer.DefaultPort);
                _companionServer.Start();
            }

            // Sprint A: Load persistent cyclist profile (`velo_profile.json`)
            _profileStore = new CyclistProfileStore(Path.Combine(Application.persistentDataPath, "velo_profile.json"));
            _profile = _profileStore.LoadOrDefault();
            if (_profile != null && ColorUtility.TryParseHtmlString(_profile.JerseyColorHex, out Color savedJerseyCol))
            {
                RiderVisualObserver.LocalPlayerJerseyColor = savedJerseyCol;
            }

            // Sprint B: Load ride history (`velo_ride_history.json`) & Strava service
            _rideHistoryStore = new RideHistoryStore(Path.Combine(Application.persistentDataPath, "velo_ride_history.json"));
            _stravaSync = new StravaSyncService(
                Environment.GetEnvironmentVariable("VELO_STRAVA_CLIENT_ID") ?? string.Empty,
                Environment.GetEnvironmentVariable("VELO_STRAVA_CLIENT_SECRET") ?? string.Empty);

            // Sprint C: Load custom 2D/GPX/FIT routes library ("Mes Parcours")
            _customRoutesLibrary = new CustomRoutesLibrary(Path.Combine(Application.persistentDataPath, "CustomRoutes"));
            if (!Application.isBatchMode)
            {
                _customRoutesLibrary.ScanUserImportFolder();
            }

            _pairedStore = new PairedDevicesStore(Path.Combine(Application.persistentDataPath, "velo_paired_devices.json"));

            InitializeBleTransport(useSimulatorMode: Application.isBatchMode);

            // Load initial Addressable theme (v1 Stylized or v2 Photoreal)
            _usingThemeV2 = _startInThemeV2 && _themeV2Photoreal != null;
            ThemeCatalogSO initialTheme = _usingThemeV2 ? _themeV2Photoreal : _themeV1Stylized;
            if (initialTheme != null)
            {
                await _assetCatalog.LoadThemeAsync(initialTheme);
                ApplyLightingFromCatalog();
            }

            // Build initial 3D procedural world from 15 km reference GPX route
            await LoadGpxWorldAsync(_activeRouteFile);
            StartFreshRideSession();

            // Load default threshold workout (from StreamingAssets in VELO.app OR ../../shared in Editor)
            string zwoPath = ResolveSharedDataPath("workouts/01_threshold_intervals.zwo");
            if (File.Exists(zwoPath))
            {
                _loadedWorkout = ZwoParser.ParseFromFile(zwoPath);
            }

            _hasTmpSettings = TMP_Settings.instance != null;
            if (_hudOverlayText != null && _hasTmpSettings)
            {
                // Pre-warm TMP internal char/mesh buffers & dynamic glyph atlas (all digits + both theme labels) once at boot
                _hudFormatter.Clear();
                _hudFormatter.AppendLiteral("VELO | Theme v1 Stylized / Theme v2 Photoreal | FPS: 0123456789\nPower: 9999 W  |  Speed: 99.9 km/h  |  Grade: -19.9%");
                _hudOverlayText.SetCharArray(_hudFormatter.Buffer, 0, _hudFormatter.Length);
                _hudOverlayText.ForceMeshUpdate(ignoreActiveState: true);
            }

            if (!Application.isBatchMode)
            {
                if (_hudOverlayText != null && _hudOverlayText.transform.parent != null)
                {
                    _hudOverlayText.transform.parent.gameObject.SetActive(false);
                }
                _zwiftMenu = gameObject.GetComponent<ZwiftStyleMenuUI>();
                if (_zwiftMenu == null)
                {
                    _zwiftMenu = gameObject.AddComponent<ZwiftStyleMenuUI>();
                }
                _zwiftMenu.Initialize(this, startOpen: _openZwiftMenuOnStart);
            }

            IsInitialized = true;
            ExecuteRideFrame(0.016f);
        }

        // =====================================================================
        // Sprint A — Cyclist Profile Management (persisted to velo_profile.json)
        // =====================================================================

        public void SaveProfile(CyclistProfileData updatedProfile)
        {
            if (updatedProfile == null) return;
            updatedProfile.ClampToValidRanges();
            _profile = updatedProfile;
            _profileStore?.Save(_profile);
            ApplyEquippedGarageGearToPhysics();
        }

        public void CyclePowerSmoothingMode()
        {
            if (_profile == null) return;
            switch (_profile.PowerSmoothing)
            {
                case PowerSmoothingMode.Instant1s:
                    _profile.PowerSmoothing = PowerSmoothingMode.ThreeSeconds;
                    break;
                case PowerSmoothingMode.ThreeSeconds:
                    _profile.PowerSmoothing = PowerSmoothingMode.TenSeconds;
                    break;
                default:
                    _profile.PowerSmoothing = PowerSmoothingMode.Instant1s;
                    break;
            }
            _profileStore?.Save(_profile);
        }

        public void ApplySuggestedFtp(float newFtpWatts)
        {
            if (_profile == null || newFtpWatts < 60.0f) return;
            _profile.FtpWatts = math.clamp(math.round(newFtpWatts), 60.0f, 600.0f);
            _profileStore?.Save(_profile);
        }

        // =====================================================================
        // Sprint B — Ride Session, Post-Ride Analytics, .FIT Export & Strava
        // =====================================================================

        public void StartFreshRideSession()
        {
            _rideClockSec = 0.0;
            _sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _sessionStartXp = PlayerXp;
            _sessionStartDrops = PlayerCurrency;
            _lastExportedFitPath = string.Empty;
            _liveAnalytics?.Reset();

            string recoveryPath = Application.isBatchMode
                ? null
                : Path.Combine(Application.persistentDataPath, "velo_crash_recovery.csv");
            _activityRecorder?.StartSession(_sessionStartUnix, recoveryPath);
        }

        public PostRideSummary BuildCurrentPostRideSummary()
        {
            int xpDelta = Math.Max(0, PlayerXp - _sessionStartXp);
            int dropsDelta = (int)Math.Max(0L, PlayerCurrency - _sessionStartDrops);

            List<float> powerSamples = new List<float>(_activityRecorder != null ? _activityRecorder.Samples.Count + 1 : 1);
            if (_activityRecorder != null && _activityRecorder.Samples.Count > 0)
            {
                IReadOnlyList<ActivitySample> samples = _activityRecorder.Samples;
                for (int i = 0; i < samples.Count; i++)
                {
                    powerSamples.Add(samples[i].PowerWatts);
                }
            }
            else if (_currentPowerWatts > 0.1f)
            {
                powerSamples.Add(_currentPowerWatts);
            }

            PostRideSummary summary = _liveAnalytics.BuildPostRideSummary(
                _activeRouteTitle,
                powerSamples,
                _profile,
                xpDelta,
                dropsDelta);
            summary.ExportedFitPath = _lastExportedFitPath;
            return summary;
        }

        /// <summary>
        /// Exports the current ride to a Garmin-compliant binary `.fit` file in `~/Documents/VELO/Activities/`
        /// (with fallback to `Application.persistentDataPath/Activities/`), persists the ride in `RideHistoryStore`,
        /// and updates the cyclist's All-Time Power Curve PRs.
        /// </summary>
        public string ExportCurrentRideToFit(PostRideSummary summary = null)
        {
            if (_activityRecorder == null) return string.Empty;

            long endUnix = _sessionStartUnix + Math.Max(1L, (long)_rideClockSec);
            if (_activityRecorder.Samples.Count == 0)
            {
                // Ensure at least 1 valid sample so user can test 1-click export even after a quick spin
                _activityRecorder.RecordOneHzSample(
                    endUnix,
                    _worldBuilder != null && _worldBuilder.ActiveProjection != null ? _worldBuilder.ActiveProjection.OriginLatDeg : 45.0911,
                    _worldBuilder != null && _worldBuilder.ActiveProjection != null ? _worldBuilder.ActiveProjection.OriginLonDeg : 6.0681,
                    0.0f,
                    _currentSpeedKmh / 3.6f,
                    _currentPowerWatts,
                    _currentCadenceRpm,
                    _currentHeartRateBpm,
                    _currentGradePercent * 0.01f);
            }

            RideLoadMetrics load = _activityRecorder.StopSession(endUnix, _profile != null ? _profile.FtpWatts : 250.0f);
            PostRideSummary finalSummary = summary ?? BuildCurrentPostRideSummary();

            string activitiesDir = ResolveActivitiesExportDirectory();
            Directory.CreateDirectory(activitiesDir);

            DateTime localNow = DateTime.Now;
            string fileName = $"VELO_{localNow:yyyyMMdd_HHmmss}.fit";
            string fitPath = Path.Combine(activitiesDir, fileName);

            byte[] fitBytes = FitActivityExporter.ExportToBytes(
                _activityRecorder.Samples,
                _activityRecorder.Laps,
                in load,
                finalSummary.ElevationGainMeters);
            File.WriteAllBytes(fitPath, fitBytes);

            _lastExportedFitPath = fitPath;
            finalSummary.ExportedFitPath = fitPath;

            // Update All-Time Power Curve PRs on profile
            if (_profile != null)
            {
                bool prChanged = false;
                if (finalSummary.PowerCurve.Best5sWatts > _profile.Best5sWatts) { _profile.Best5sWatts = finalSummary.PowerCurve.Best5sWatts; prChanged = true; }
                if (finalSummary.PowerCurve.Best15sWatts > _profile.Best15sWatts) { _profile.Best15sWatts = finalSummary.PowerCurve.Best15sWatts; prChanged = true; }
                if (finalSummary.PowerCurve.Best1mWatts > _profile.Best1mWatts) { _profile.Best1mWatts = finalSummary.PowerCurve.Best1mWatts; prChanged = true; }
                if (finalSummary.PowerCurve.Best5mWatts > _profile.Best5mWatts) { _profile.Best5mWatts = finalSummary.PowerCurve.Best5mWatts; prChanged = true; }
                if (finalSummary.PowerCurve.Best20mWatts > _profile.Best20mWatts) { _profile.Best20mWatts = finalSummary.PowerCurve.Best20mWatts; prChanged = true; }
                if (finalSummary.PowerCurve.Best60mWatts > _profile.Best60mWatts) { _profile.Best60mWatts = finalSummary.PowerCurve.Best60mWatts; prChanged = true; }
                if (prChanged)
                {
                    _profileStore?.Save(_profile);
                }
            }

            // Record into persistent history for 90-day PMC (CTL/ATL/TSB)
            _rideHistoryStore?.AddRide(new RideSummaryRecord
            {
                IsoDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                TimestampUnix = endUnix,
                RouteName = finalSummary.RouteName,
                DurationSeconds = finalSummary.DurationSeconds,
                DistanceKm = finalSummary.DistanceKm,
                ElevationGainMeters = finalSummary.ElevationGainMeters,
                AvgSpeedKmh = finalSummary.AvgSpeedKmh,
                MaxSpeedKmh = finalSummary.MaxSpeedKmh,
                AvgPowerWatts = finalSummary.AvgPowerWatts,
                MaxPowerWatts = finalSummary.MaxPowerWatts,
                NormalizedPowerWatts = finalSummary.NormalizedPowerWatts,
                IntensityFactor = finalSummary.IntensityFactor,
                Tss = finalSummary.Tss,
                TotalWorkKj = finalSummary.TotalWorkKj,
                AvgHeartRateBpm = finalSummary.AvgHeartRateBpm,
                Best5sWatts = finalSummary.PowerCurve.Best5sWatts,
                Best15sWatts = finalSummary.PowerCurve.Best15sWatts,
                Best1mWatts = finalSummary.PowerCurve.Best1mWatts,
                Best5mWatts = finalSummary.PowerCurve.Best5mWatts,
                Best20mWatts = finalSummary.PowerCurve.Best20mWatts,
                Best60mWatts = finalSummary.PowerCurve.Best60mWatts,
                FitFilePath = fitPath
            });

            return fitPath;
        }

        public async Task<string> UploadLastFitToStravaAsync()
        {
            if (string.IsNullOrEmpty(_lastExportedFitPath) || !File.Exists(_lastExportedFitPath))
            {
                ExportCurrentRideToFit();
            }

            if (_stravaSync == null || string.IsNullOrEmpty(_stravaSync.Tokens.AccessToken))
            {
                _stravaStatusMessage = "Strava OAuth non connecté : fichier .FIT déjà exporté prêt à importer sur strava.com/upload/select";
                return _stravaStatusMessage;
            }

            StravaUploadResult res = await _stravaSync.UploadFitActivityAsync(
                _lastExportedFitPath,
                $"VELO — {_activeRouteTitle}");
            _stravaStatusMessage = res.Success
                ? $"Upload Strava réussi ✓ (ID {res.UploadId})"
                : $"Strava : {res.StatusMessage}";
            return _stravaStatusMessage;
        }

        private static string ResolveActivitiesExportDirectory()
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrEmpty(docs))
                {
                    return Path.Combine(docs, "VELO", "Activities");
                }
            }
            catch (Exception)
            {
                // Fallback below
            }
            return Path.Combine(Application.persistentDataPath, "Activities");
        }

        // =====================================================================
        // Sprint B — Live Workout ERG Controls & Lookahead Profile Sampling
        // =====================================================================

        public void AdjustWorkoutBias(int deltaPercent)
        {
            if (!_workoutActive || _workoutRunner == null) return;
            _workoutRunner.AdjustBiasPercent(deltaPercent);
        }

        public void ToggleWorkoutPause()
        {
            if (!_workoutActive || _workoutRunner == null) return;
            if (_workoutRunner.IsPaused) _workoutRunner.Resume();
            else _workoutRunner.Pause();
        }

        public void SkipWorkoutBlock()
        {
            if (!_workoutActive || _workoutRunner == null) return;
            _workoutRunner.SkipCurrentBlock();
        }

        public string GetSegmentName(uint segmentId)
        {
            if (_segmentTimer == null) return string.Empty;
            int count = _segmentTimer.SegmentCount;
            for (int i = 0; i < count; i++)
            {
                SegmentDefinition def = _segmentTimer.GetSegment(i);
                if (def.Id == segmentId)
                {
                    return def.Name;
                }
            }
            return "Segment";
        }

        /// <summary>
        /// Zero-GC lookahead sampler for the 3 km elevation profile widget (250 m behind -> 2 750 m ahead),
        /// returning altitudes, grades (%), visible Sprint/KOM arches, and visible nearby riders/pacers.
        /// </summary>
        public void SampleLookaheadProfile(
            float[] outAltitudes,
            float[] outGradesPercent,
            float[] outArchNormPositions,
            bool[] outArchIsKom,
            out int archCount,
            float[] outPacerNormPositions,
            out int pacerCount,
            float windowMeters = 3000.0f)
        {
            archCount = 0;
            pacerCount = 0;
            if (_activeSpline == null || _simulationWorld == null || outAltitudes == null || outGradesPercent == null)
            {
                return;
            }

            double trackLen = _activeSpline.TrackLengthMeters;
            if (trackLen < 10.0) return;

            ISimulationReadView view = IsMultiplayerConnected ? (ISimulationReadView)_multiplayerWorldView : _simulationWorld;
            double localS = view.ActiveRiderCount > 0 ? view.CurrentStates[0].S : 0.0;
            double behindMeters = windowMeters * 0.08; // Matches local rider dot at x = 8%
            double startS = localS - behindMeters;

            int samples = math.min(outAltitudes.Length, outGradesPercent.Length);
            double step = windowMeters / math.max(1, samples - 1);
            for (int i = 0; i < samples; i++)
            {
                double queryS = WrapTrackS(startS + i * step, trackLen);
                RoadSample rs = _activeSpline.SampleRoad(queryS);
                outAltitudes[i] = rs.AltitudeMeters;
                outGradesPercent[i] = rs.Grade * 100.0f;
            }

            // Visible Sprint / KOM arches along [startS, startS + windowMeters]
            if (_segmentTimer != null && outArchNormPositions != null && outArchIsKom != null)
            {
                int segCount = _segmentTimer.SegmentCount;
                int maxArches = math.min(outArchNormPositions.Length, outArchIsKom.Length);
                for (int i = 0; i < segCount && archCount < maxArches; i++)
                {
                    SegmentDefinition seg = _segmentTimer.GetSegment(i);
                    double relStart = ForwardDeltaS(startS, seg.StartS, trackLen);
                    if (relStart >= 0.0 && relStart <= windowMeters)
                    {
                        outArchNormPositions[archCount] = (float)(relStart / windowMeters);
                        outArchIsKom[archCount] = seg.Type == SegmentType.KOM_QOM;
                        archCount++;
                    }
                    if (archCount < maxArches)
                    {
                        double relEnd = ForwardDeltaS(startS, seg.EndS, trackLen);
                        if (relEnd >= 0.0 && relEnd <= windowMeters)
                        {
                            outArchNormPositions[archCount] = (float)(relEnd / windowMeters);
                            outArchIsKom[archCount] = seg.Type == SegmentType.KOM_QOM;
                            archCount++;
                        }
                    }
                }
            }

            // Visible nearby riders / RoboPacers along the 3 km window
            if (outPacerNormPositions != null)
            {
                int maxPacers = outPacerNormPositions.Length;
                int riderCount = math.min(view.ActiveRiderCount, 32);
                for (int i = 1; i < riderCount && pacerCount < maxPacers; i++)
                {
                    double rel = ForwardDeltaS(startS, view.CurrentStates[i].S, trackLen);
                    if (rel >= 0.0 && rel <= windowMeters)
                    {
                        outPacerNormPositions[pacerCount++] = (float)(rel / windowMeters);
                    }
                }
            }
        }

        private static double WrapTrackS(double s, double trackLen)
        {
            double m = s % trackLen;
            return m < 0.0 ? m + trackLen : m;
        }

        private static double ForwardDeltaS(double fromS, double targetS, double trackLen)
        {
            double diff = WrapTrackS(targetS - fromS, trackLen);
            return diff;
        }

        // =====================================================================
        // Multiplayer (TCP Handshake + 5 Hz UDP)
        // =====================================================================

        public bool ConnectMultiplayer(string host, int tcpPort, int udpPort, string playerName)
        {
            DisconnectMultiplayer();

            string cleanHost = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
            string cleanName = string.IsNullOrWhiteSpace(playerName) ? _profile.DisplayName : playerName.Trim();
            if (cleanName.Length > 28) cleanName = cleanName.Substring(0, 28);
            _profile.DisplayName = cleanName;
            _profileStore?.Save(_profile);
            _multiplayerHost = cleanHost;

            EquippedGearStats gear = _progression.BuildEquippedGearStats(out bool isTt);
            RiderPhysicsParams phys = gear.ToRiderPhysicsParams(_profile, preferredLaneD: 1.0f, isTimeTrial: isTt);
            _profile.GetCountryCodeBytes(out byte cc0, out byte cc1);

            ClientHelloPacket hello = new ClientHelloPacket
            {
                RouteId = GetActiveRouteId(),
                PreferredAoiLimit = (byte)math.clamp(_qualitySettings.MaxAoiNeighbors, 50, 100),
                RiderMassKgX10 = (ushort)math.round(phys.RiderMassKg * 10.0f),
                BikeMassKgX10 = (ushort)math.round(phys.BikeMassKg * 10.0f),
                BaseCdaX1000 = (ushort)math.round(phys.BaseCdA * 1000.0f),
                IsTimeTrial = isTt,
                CountryCode0 = cc0,
                CountryCode1 = cc1,
                BikeAssetId = (ushort)gear.FrameAssetId,
                JerseyAssetId = 0,
                AuthToken = "velo-local-v1",
                DisplayName = cleanName
            };

            NetworkClient client = new NetworkClient(32);
            if (!client.Connect(cleanHost, tcpPort, udpPort, in hello, timeoutMs: 2500))
            {
                client.Dispose();
                _multiplayerStatus = $"Impossible de joindre {cleanHost}:{tcpPort} (lance ./start_velo.sh)";
                return false;
            }

            _networkClient = client;
            double trackLen = _activeSpline != null ? _activeSpline.TrackLengthMeters : client.TrackLengthMeters;
            _multiplayerWorldView = new MultiplayerWorldView(client.LocalRiderId, trackLen, 100);
            _networkSendTimer = 0.2f;
            _multiplayerStatus = $"Connecté à {cleanHost} · Rider #{client.LocalRiderId}";
            return true;
        }

        public void DisconnectMultiplayer()
        {
            _networkClient?.Dispose();
            _networkClient = null;
            _multiplayerWorldView?.Dispose();
            _multiplayerWorldView = null;
            _multiplayerStatus = "Mode Solo (non connecté au serveur)";
        }

        // =====================================================================
        // Hardware BLE / Geoid VE200 & Simulator Mode
        // =====================================================================

        public void SetSimulatorMode(bool enableSimulator)
        {
            if (_isSimulatorMode == enableSimulator && _sensorHub != null)
            {
                return;
            }
            InitializeBleTransport(enableSimulator);
        }

        private void InitializeBleTransport(bool useSimulatorMode)
        {
            if (_sensorHub != null)
            {
                _sensorHub.DeviceDiscovered -= OnBleDeviceDiscovered;
                _sensorHub.Dispose();
                _sensorHub = null;
            }
            _activeBleTransport?.Dispose();
            _activeBleTransport = null;
            _mockBle = null;
            _discoveredDevices.Clear();
            _slotDeviceNames.Clear();
            _isScanningBle = false;
            _isSimulatorMode = useSimulatorMode;

            if (useSimulatorMode)
            {
                _mockBle = new MockBleTransport();
                _mockBle.SetManualPower(_mockWatts);
                _activeBleTransport = _mockBle;
                _sensorHub = new SensorHub(_mockBle, isMockMode: true);
                _sensorHub.DeviceDiscovered += OnBleDeviceDiscovered;
                _sensorHub.StartScan();
                _sensorHub.PairDevice(SensorSlot.SmartTrainer, MockBleTransport.MockTrainerId, MockBleTransport.MockTrainerName);
                _slotDeviceNames[SensorSlot.SmartTrainer] = MockBleTransport.MockTrainerName;
            }
            else
            {
                NativeBleTransport nativeBle = new NativeBleTransport();
                _activeBleTransport = nativeBle;
                _sensorHub = new SensorHub(nativeBle, isMockMode: false);
                _sensorHub.DeviceDiscovered += OnBleDeviceDiscovered;
                _pairedStore?.AutoConnectSavedDevices(_sensorHub);
            }

            _sensorHub.SetPowerMatchEnabled(_powerMatchEnabled);
        }

        public void StartBleScan()
        {
            if (_sensorHub == null) return;
            _discoveredDevices.Clear();
            _isScanningBle = true;
            _sensorHub.StartScan();
        }

        public void StopBleScan()
        {
            if (_sensorHub == null) return;
            _isScanningBle = false;
            _sensorHub.StopScan();
        }

        public void ConnectDiscoveredDevice(BleDeviceInfo info, SensorSlot? explicitSlot = null)
        {
            if (_sensorHub == null || string.IsNullOrEmpty(info.DeviceId)) return;

            SensorSlot slot = explicitSlot ?? InferSensorSlot(info);
            _sensorHub.PairDevice(slot, info.DeviceId, info.Name);
            _slotDeviceNames[slot] = info.Name;
            if (!_isSimulatorMode)
            {
                _pairedStore?.SaveSlot(slot, info.DeviceId, info.Name);
            }
        }

        public void DisconnectSlot(SensorSlot slot)
        {
            if (_sensorHub == null) return;
            _sensorHub.UnpairSlot(slot);
            _slotDeviceNames.Remove(slot);
            if (!_isSimulatorMode)
            {
                _pairedStore?.ClearSlot(slot);
            }
        }

        public void TogglePowerMatch()
        {
            _powerMatchEnabled = !_powerMatchEnabled;
            _sensorHub?.SetPowerMatchEnabled(_powerMatchEnabled);
        }

        public string GetSlotDisplayName(SensorSlot slot)
        {
            return _slotDeviceNames.TryGetValue(slot, out string name) ? name : string.Empty;
        }

        public static SensorSlot InferSensorSlot(BleDeviceInfo info)
        {
            switch (info.PrimaryServiceUuid16)
            {
                case 0x180D: return SensorSlot.HeartRate;
                case 0x1818: return SensorSlot.PowerMeter;
                case 0x1816: return SensorSlot.Cadence;
                default: return SensorSlot.SmartTrainer;
            }
        }

        private void OnBleDeviceDiscovered(BleDeviceInfo info)
        {
            if (string.IsNullOrEmpty(info.DeviceId)) return;
            for (int i = 0; i < _discoveredDevices.Count; i++)
            {
                if (string.Equals(_discoveredDevices[i].DeviceId, info.DeviceId, StringComparison.Ordinal))
                {
                    _discoveredDevices[i] = info;
                    return;
                }
            }
            if (_discoveredDevices.Count < 16)
            {
                _discoveredDevices.Add(info);
            }
        }

        private void Update()
        {
            if (!IsInitialized || _isSwappingTheme)
            {
                return;
            }

            if (_toastRemainingSec > 0.0f)
            {
                _toastRemainingSec = math.max(0.0f, _toastRemainingSec - Time.unscaledDeltaTime);
            }

            ProcessCompanionCommands();
            HandleKeyboardControls();
            ExecuteRideFrame(Time.deltaTime);
        }

        private void ProcessCompanionCommands()
        {
            if (_companionServer == null) return;
            while (_companionServer.TryDequeueCommand(out string cmd))
            {
                switch (cmd)
                {
                    case "camera": CycleCameraMode(); break;
                    case "weather": CycleWeatherPreset(); break;
                    case "audio": ToggleAudioMute(); break;
                    case "rideon": SendRideOn(); break;
                    case "uturn": TriggerUTurn(); break;
                    case "bias_down": AdjustWorkoutBias(-1); break;
                    case "bias_up": AdjustWorkoutBias(1); break;
                    case "workout_pause": ToggleWorkoutPause(); break;
                    case "workout_skip": SkipWorkoutBlock(); break;
                    case "finish_fit": _zwiftMenu?.OpenPostRideSummary(); break;
                }
            }
            _companionServer.UpdateLabels(_activeRouteTitle, CurrentCameraLabel, CurrentWeatherLabel);
        }

        /// <summary>
        /// Zero-GC main ride frame loop (physics + multiplayer sync + live analytics + 1 Hz FIT recorder +
        /// streaming world + pooled avatars + segments + XP + HUD).
        /// </summary>
        public void ExecuteRideFrame(float dt)
        {
            if (!IsInitialized || _simulationWorld == null || _activeSpline == null)
            {
                return;
            }

            float clampedDt = math.clamp(dt, 0.0001f, 0.1f);
            double prevTime = _rideClockSec;
            _rideClockSec += clampedDt;

            // 1. Poll real BLE or Mock sensors — STRICTLY 0 W when no sensor is connected!
            if (_mockBle != null)
            {
                _mockBle.SetManualPower(_mockWatts);
                _mockBle.Tick(clampedDt);
            }
            _sensorHub.Tick(clampedDt);
            TelemetrySnapshot snap = _sensorHub.CurrentTelemetry;

            float effectivePower = 0.0f;
            float effectiveCadence = 0.0f;
            float effectiveHr = snap.HeartRateState == SensorConnectionState.Connected ? snap.HeartRateBpm : 0.0f;

            if (_isSimulatorMode)
            {
                effectivePower = snap.PowerWatts > 0.5f ? snap.PowerWatts : _mockWatts;
                effectiveCadence = snap.CadenceRpm > 0.5f ? snap.CadenceRpm : 88.0f;
                effectiveHr = snap.HeartRateBpm > 0.5f ? snap.HeartRateBpm : 145.0f;
            }
            else if (_sensorHub.IsConnected)
            {
                effectivePower = math.max(0.0f, snap.PowerWatts);
                effectiveCadence = math.max(0.0f, snap.CadenceRpm);
            }

            RiderSimState prevLocal = _simulationWorld.CurrentStates[0];
            RoadSample roadSample = _activeSpline.SampleRoad(prevLocal.S);
            _simulationWorld.SetRoadSample(0, roadSample);
            float simPowerInput = effectivePower;
            if (_powerUpSystem != null && effectivePower > 5.0f && _powerUpSystem.ActiveBonusWatts > 0.1f)
            {
                simPowerInput += _powerUpSystem.ActiveBonusWatts;
            }
            _simulationWorld.SetRiderInput(0, new RiderInputState
            {
                PowerWatts = simPowerInput,
                CadenceRpm = effectiveCadence
            });

            if (_workoutActive && _workoutRunner.IsActive)
            {
                _lastWorkoutStep = _workoutRunner.Tick(clampedDt, effectivePower);
                _workoutTargetWatts = _lastWorkoutStep.TargetPowerWatts;
                if (_lastWorkoutStep.UseErgMode)
                {
                    _sensorHub.SetErgTargetPower(_lastWorkoutStep.TargetPowerWatts);
                }
                if (_lastWorkoutStep.BlockJustCompleted)
                {
                    _audioEngine?.TriggerChime(987.7f, 0.16f);
                }
                if (_lastWorkoutStep.IsCompleted)
                {
                    _workoutActive = false;
                }
            }

            // 2. Step 60 Hz Burst local prediction physics (+ 5 s RoboPacer teleport match-speed assist)
            _simulationWorld.UpdateFrame(clampedDt);
            RiderSimState currLocal = _simulationWorld.CurrentStates[0];
            if (_pacerAssistTimer > 0.0f)
            {
                _pacerAssistTimer = math.max(0.0f, _pacerAssistTimer - clampedDt);
                if (currLocal.SpeedMps < _pacerAssistSpeedMps)
                {
                    currLocal.SpeedMps = math.lerp(currLocal.SpeedMps, _pacerAssistSpeedMps, math.saturate(clampedDt * 4.0f));
                    _simulationWorld.SetRiderState(0, currLocal);
                }
            }

            // 3. If connected to authoritative Rust server: send 5 Hz UDP ClientInputTick & interpolate remote AoI riders!
            ISimulationReadView activeVisualView = _simulationWorld;
            if (IsMultiplayerConnected)
            {
                currLocal.RiderId = _networkClient.LocalRiderId;
                _multiplayerWorldView.SetLocalPredictedState(in currLocal);

                _networkSendTimer += clampedDt;
                if (_networkSendTimer >= 0.2f)
                {
                    _networkSendTimer = 0.0f;
                    ClientInputTickPacket pkt = new ClientInputTickPacket
                    {
                        RiderId = _networkClient.LocalRiderId,
                        ClientTimeMs = (uint)(_rideClockSec * 1000.0),
                        PowerWatts = (ushort)math.clamp(math.round(effectivePower), 0.0f, 65535.0f),
                        CadenceRpm = (byte)math.clamp(math.round(effectiveCadence), 0.0f, 255.0f),
                        HeartRateBpm = (byte)math.clamp(math.round(effectiveHr), 0.0f, 255.0f),
                        RiderFlags = (byte)currLocal.PostureFlags,
                        PredictedSCentimeters = (uint)math.clamp(math.round(currLocal.S * 100.0), 0.0, uint.MaxValue),
                        PredictedDMillimeters = (short)math.clamp(math.round(currLocal.LateralOffsetD * 1000.0f), short.MinValue, short.MaxValue)
                    };
                    _networkClient.SendInputTick(in pkt);
                }

                _multiplayerWorldView.UpdateFrame(_networkClient, clampedDt);
                RiderSimState reconciledLocal = _multiplayerWorldView.LocalState;
                if (math.abs(reconciledLocal.S - currLocal.S) > 0.05)
                {
                    currLocal.S = reconciledLocal.S;
                    _simulationWorld.SetRiderState(0, currLocal);
                }
                activeVisualView = _multiplayerWorldView;
            }

            // 4. Evaluate spline pose & grade, feed TrainerDifficulty-scaled SIM grade back to Geoid VE200
            _activeSpline.EvaluatePose(currLocal.S, currLocal.LateralOffsetD, out float3 localPos, out float3 localFwd, out float3 localUp);
            float grade = roadSample.Grade;
            if (!_workoutActive && _sensorHub.IsConnected)
            {
                float diffScale = _profile != null ? _profile.TrainerDifficulty : 1.0f;
                float crr = (float)PhysicsConstantsData.GetCrr(roadSample.Surface);
                _sensorHub.SetSimParameters(grade * 100.0f * diffScale, crr, _activeBaseCdA, 0.0f);
            }

            // 5. Update Segments, XP/Currency progression, Live Analytics & 1 Hz FIT ActivityRecorder (ALL Zero-GC!)
            double trackLen = _activeSpline.TrackLengthMeters;
            double deltaDist = currLocal.S - prevLocal.S;
            if (deltaDist < -trackLen * 0.5)
            {
                deltaDist += trackLen;
            }
            if (deltaDist > 0.0 && deltaDist < 100.0)
            {
                double elevGain = grade > 0.0f ? deltaDist * grade : 0.0;
                _progression.RecordRideSlice(deltaDist, elevGain, effectivePower, clampedDt, hasNearbyPacer: false, signedDeltaToPacerMeters: 0.0);
            }
            bool segFinished = _segmentTimer.UpdateRider(1u, true, prevLocal.S, currLocal.S, prevTime, _rideClockSec, effectivePower, trackLen, out SegmentEffortRecord segEffort);
            if (_holoReplay != null)
            {
                LiveSegmentTimingState liveSeg = _segmentTimer.LiveState;
                _holoReplay.Tick(clampedDt, _rideClockSec, in currLocal, in liveSeg, _activeSpline);
                if (segFinished)
                {
                    bool newPr = _holoReplay.OnSegmentCompleted(segEffort.SegmentId, segEffort.ElapsedSeconds);
                    if (newPr) ShowRideToast("★ Nouveau PR HoloReplay enregistré !", 3.5f);
                }
            }
            if (segFinished)
            {
                _powerUpSystem?.NotifyArchCrossed(grade);
                _audioEngine?.TriggerPowerUpFanfare();
            }

            if (_powerUpSystem != null)
            {
                _powerUpSystem.TickZeroGc(currLocal.S, effectivePower, grade, currLocal.DraftFactor, clampedDt);
            }
            CyclingPowerUpSystem.ComputeLiveRaceStanding(
                currLocal.S,
                currLocal.RiderId,
                activeVisualView.CurrentStates,
                activeVisualView.ActiveRiderCount,
                out _liveRaceRank,
                out _liveRaceTotal,
                out _);

            _liveAnalytics.Tick(
                clampedDt,
                effectivePower,
                effectiveHr,
                currLocal.SpeedMps,
                currLocal.DraftFactor,
                _activeBaseCdA,
                roadSample.AltitudeMeters,
                grade,
                _profile);

            if (_activityRecorder != null && _activityRecorder.IsRecording)
            {
                double lat = 45.0911;
                double lon = 6.0681;
                if (_worldBuilder != null && _worldBuilder.ActiveProjection != null)
                {
                    GeoPoint gp = _worldBuilder.ActiveProjection.EnuToGeo(localPos.x, localPos.y, localPos.z);
                    lat = gp.LatitudeDeg;
                    lon = gp.LongitudeDeg;
                }
                long nowUnix = _sessionStartUnix + (long)_rideClockSec;
                _activityRecorder.Tick(
                    clampedDt,
                    nowUnix,
                    lat,
                    lon,
                    roadSample.AltitudeMeters,
                    currLocal.SpeedMps,
                    effectivePower,
                    effectiveCadence,
                    effectiveHr,
                    grade);
            }

            // Cache scalar telemetry for Zwift HUD & Mobile Companion (Zero-GC)
            _currentPowerWatts = effectivePower;
            _currentCadenceRpm = effectiveCadence;
            _currentHeartRateBpm = effectiveHr;
            _currentSpeedKmh = currLocal.SpeedMps * 3.6f;
            _currentDistanceKm = (float)(currLocal.S * 0.001);
            _currentGradePercent = grade * 100.0f;

            UpdateLiveLocationMarkersZeroGc(currLocal.S);

            if (_companionServer != null && _companionServer.IsRunning)
            {
                float wkg = _profile != null ? _profile.ComputeWattsPerKg(effectivePower) : (effectivePower / 74.0f);
                CompanionTelemetryState cs = new CompanionTelemetryState
                {
                    PowerWatts = CurrentSmoothedPowerWatts,
                    WattsPerKg = wkg,
                    CadenceRpm = effectiveCadence,
                    HeartRateBpm = effectiveHr,
                    SpeedKmh = _currentSpeedKmh,
                    DistanceKm = CurrentDistanceKm,
                    ElevationGainMeters = CurrentElevationGainMeters,
                    GradePercent = _currentGradePercent,
                    NormalizedPowerWatts = _liveAnalytics != null ? _liveAnalytics.NormalizedPowerWatts : effectivePower,
                    Tss = _liveAnalytics != null ? _liveAnalytics.TrainingStressScore : 0.0f,
                    DraftingWattsSaved = _liveAnalytics != null ? _liveAnalytics.DraftingWattsSaved : 0.0f,
                    ElapsedSeconds = _rideClockSec,
                    IsWorkoutActive = _workoutActive,
                    WorkoutTargetWatts = _workoutTargetWatts,
                    WorkoutBiasPercent = _workoutRunner != null ? _workoutRunner.BiasPercent : 0
                };
                _companionServer.UpdateTelemetry(in cs);
            }

            // 6. Render pooled 3D avatars + 6-mode slope-aware camera + dynamic weather/headlight + Zero-GC audio + streaming world + biome props
            _riderPool.SyncFromSimulation(activeVisualView, _activeSpline);
            if (_cameraController != null)
            {
                _activeSpline.EvaluatePose(currLocal.S + 26.0, currLocal.LateralOffsetD, out float3 lookaheadPos, out _, out _);
                _cameraController.UpdateCamera(
                    _mainCamera,
                    in localPos,
                    in localFwd,
                    in localUp,
                    currLocal.SpeedMps,
                    clampedDt,
                    grade,
                    in lookaheadPos);
            }
            else
            {
                UpdateFollowCamera(in localPos, in localFwd, in localUp, clampedDt);
            }
            if (_weatherController != null)
            {
                _weatherController.UpdateAroundRider(in localPos, in localFwd, in localUp);
            }
            if (_livingAmbience != null)
            {
                Vector3 rp = new Vector3(localPos.x, localPos.y, localPos.z);
                Vector3 rf = new Vector3(localFwd.x, localFwd.y, localFwd.z);
                Vector3 ru = new Vector3(localUp.x, localUp.y, localUp.z);
                Vector3 rr = Vector3.Cross(ru, rf);
                if (rr.sqrMagnitude > 1e-6f) rr.Normalize(); else rr = Vector3.right;
                _livingAmbience.TickZeroGc(rp, rf, rr, _currentSpeedKmh, currLocal.DraftFactor * 100.0f, clampedDt);

                if (_nameplateOverlay != null)
                {
                    bool showPlates = _zwiftMenu == null || !_zwiftMenu.IsMenuOpen;
                    _nameplateOverlay.UpdateZeroGc(_mainCamera, activeVisualView, _activeSpline, currLocal.RiderId, currLocal.S, rp, showPlates);
                }
            }
            if (_trafficConvoy != null)
            {
                bool brightLights = _weatherController != null
                    && (_weatherController.CurrentPreset == WeatherPreset.StarryNight
                        || _weatherController.CurrentPreset == WeatherPreset.AlpineRain
                        || _weatherController.CurrentPreset == WeatherPreset.GoldenSunset);
                _trafficConvoy.SetNightOrRainLighting(brightLights);
                _trafficConvoy.TickZeroGc(_activeSpline, currLocal.S, currLocal.SpeedMps, clampedDt);
            }
            if (_audioEngine != null)
            {
                _audioEngine.UpdateTelemetry(currLocal.SpeedMps, effectiveCadence, currLocal.DraftFactor, roadSample.Surface);
                float crowdLevel = 0.0f;
                if (currLocal.S < 80.0 || (trackLen - currLocal.S) < 220.0)
                    crowdLevel = 0.85f;
                else if (_segmentTimer != null && _segmentTimer.LiveState.IsActive)
                    crowdLevel = 0.45f;
                _audioEngine.SetCrowdIntensity(crowdLevel);
            }
            _worldBuilder.UpdateStreaming(localPos, _qualitySettings.DrawDistanceMeters);
            if (!IsCesiumHybridMode)
            {
                _propBatcher.Render(_mainCamera, _assetCatalog);
            }

            // 7. Refresh FPS counter & optional TMP HUD (Zero-GC)
            UpdateFpsAndLegacyHud(clampedDt, currLocal, effectivePower, grade);
        }

        public async Task ApplyMenuSelectionsAndRideAsync(string routeFileName, int workoutIndex, float pacerTargetWkg, string routeTitle = null)
        {
            if (!string.IsNullOrEmpty(routeTitle))
            {
                _activeRouteTitle = routeTitle;
            }

            if (!string.IsNullOrEmpty(routeFileName) && !string.Equals(routeFileName, _activeRouteFile, StringComparison.Ordinal))
            {
                _activeRouteFile = routeFileName;
                await LoadGpxWorldAsync(_activeRouteFile);
                StartFreshRideSession();
            }

            if (workoutIndex == 0)
            {
                _workoutActive = false;
                _activeWorkout = null;
                _lastWorkoutStep = default;
                _workoutRunner.StopWorkout();
            }
            else if (workoutIndex == 1 && _loadedWorkout != null)
            {
                _workoutActive = true;
                _activeWorkout = _loadedWorkout;
                _workoutRunner.StartWorkout(_loadedWorkout, _profile.FtpWatts);
            }
            else if (workoutIndex == 2)
            {
                _workoutActive = true;
                _activeWorkout = FtpTestFactory.CreateRampTest();
                _workoutRunner.StartWorkout(_activeWorkout, _profile.FtpWatts);
            }
            else if (workoutIndex == 3)
            {
                _workoutActive = true;
                _activeWorkout = FtpTestFactory.CreateTwentyMinuteFtpTest();
                _workoutRunner.StartWorkout(_activeWorkout, _profile.FtpWatts);
            }

            if (_isSimulatorMode && pacerTargetWkg > 0.5f)
            {
                _mockWatts = math.clamp(pacerTargetWkg * _profile.WeightKg, 100.0f, 500.0f);
            }

            if (pacerTargetWkg > 0.5f)
            {
                TeleportToRoboPacer(pacerTargetWkg, $"RoboPacer {pacerTargetWkg:F1} W/kg");
            }

            ApplyEquippedGarageGearToPhysics();
        }

        public void AdjustMockPower(float deltaWatts)
        {
            if (!_isSimulatorMode) return;
            _mockWatts = math.clamp(_mockWatts + deltaWatts, 0.0f, 800.0f);
        }

        public void CycleGraphicsQuality()
        {
            _qualityTier = (GraphicsQualityTier)(((int)_qualityTier + 1) % 4);
            _qualitySettings = GraphicsProfileSelector.ApplyTier(_qualityTier);
        }

        public void CycleCameraMode()
        {
            _cameraController?.CycleMode();
        }

        public void CycleWeatherPreset()
        {
            _weatherController?.CycleWeather();
        }

        public void ToggleAudioMute()
        {
            _audioEngine?.ToggleMute();
        }

        public void ShowRideToast(string message, float durationSec = 3.0f)
        {
            _activeToastMessage = message ?? string.Empty;
            _toastRemainingSec = durationSec;
        }

        public void SendRideOn()
        {
            _audioEngine?.TriggerChime(1046.5f, 0.14f);
            ShowRideToast("👍 Ride On ! envoyé au peloton", 2.5f);
        }

        public void TriggerUTurn()
        {
            if (_simulationWorld == null || _activeSpline == null) return;
            RiderSimState st = _simulationWorld.CurrentStates[0];
            double trackLen = _activeSpline.TrackLengthMeters;
            st.LateralOffsetD = -st.LateralOffsetD;
            st.S = WrapTrackS(st.S - 25.0, trackLen);
            st.SpeedMps = math.min(st.SpeedMps, 4.5f);
            _simulationWorld.SetRiderState(0, st);
            _audioEngine?.TriggerChime(659.25f, 0.12f);
            ShowRideToast("↺ Demi-tour effectué", 2.5f);
        }

        /// <summary>
        /// Teleports the local rider directly into the slipstream (-2.5 m) of the RoboPacer / peloton group
        /// with 5 seconds of assisted match-speed so you smoothly lock onto their wheel!
        /// </summary>
        public void TeleportToRoboPacer(float targetWkg, string pacerLabel = "RoboPacer")
        {
            if (_simulationWorld == null || _activeSpline == null) return;

            ISimulationReadView view = IsMultiplayerConnected ? (ISimulationReadView)_multiplayerWorldView : _simulationWorld;
            int count = view.ActiveRiderCount;
            if (count <= 1) return;

            int bestIdx = 1;
            float bestDiff = float.MaxValue;
            for (int i = 1; i < count; i++)
            {
                float riderWkg = view.CurrentStates[i].PowerWatts / 75.0f;
                float diff = math.abs(riderWkg - targetWkg);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIdx = i;
                }
            }

            RiderSimState target = view.CurrentStates[bestIdx];
            RiderSimState local = _simulationWorld.CurrentStates[0];
            double trackLen = _activeSpline.TrackLengthMeters;
            local.S = WrapTrackS(target.S - 2.5, trackLen);
            local.LateralOffsetD = target.LateralOffsetD;
            local.SpeedMps = math.max(target.SpeedMps, 7.5f);
            _simulationWorld.SetRiderState(0, local);

            _pacerAssistSpeedMps = local.SpeedMps;
            _pacerAssistTimer = 5.0f;
            _audioEngine?.TriggerChime(880.0f, 0.16f);
            ShowRideToast($"🚀 Téléporté dans la roue de {pacerLabel} (5 s d'accompagnement)", 3.5f);
        }

        public bool IsGearEquipped(string gearId)
        {
            if (_progression == null || string.IsNullOrEmpty(gearId)) return false;
            return string.Equals(_progression.Progression.EquippedFrameId, gearId, StringComparison.Ordinal)
                || string.Equals(_progression.Progression.EquippedWheelsetId, gearId, StringComparison.Ordinal);
        }

        public void AttachNameplateOverlay(PelotonNameplateOverlay overlay)
        {
            _nameplateOverlay = overlay;
        }

        public bool TryActivatePowerUp()
        {
            if (_powerUpSystem == null) return false;
            if (_powerUpSystem.TryActivate())
            {
                _audioEngine?.TriggerPowerUpFanfare();
                return true;
            }
            return false;
        }

        public void ApplyLocalRiderCustomization(Color jerseyColor, string jerseyHex, Color frameColor)
        {
            RiderVisualObserver.LocalPlayerJerseyColor = jerseyColor;
            RiderVisualObserver.LocalPlayerFrameColor = frameColor;
            if (_profile != null && !string.IsNullOrEmpty(jerseyHex))
            {
                _profile.JerseyColorHex = jerseyHex;
                _profileStore?.Save(_profile);
            }
            _riderPool?.RefreshLocalRiderCustomization(1u);
            ShowRideToast("🎨 Kit Pro & Cadre appliqués en direct 3D !", 2.4f);
        }

        public void EquipOrUnlockGear(string gearId)
        {
            if (_progression == null) return;
            if (!_progression.OwnsGear(gearId))
            {
                _progression.TryPurchaseGear(gearId);
            }
            if (_progression.TryEquipGear(gearId))
            {
                ApplyEquippedGarageGearToPhysics();
            }
        }

        public string BuildNearbyRidersSummary()
        {
            ISimulationReadView view = IsMultiplayerConnected ? (ISimulationReadView)_multiplayerWorldView : _simulationWorld;
            if (view == null || view.ActiveRiderCount <= 0)
            {
                return "PELOTON PROCHE";
            }

            _leaderboardSb.Clear();
            string header = IsMultiplayerConnected
                ? $"EN LIGNE · POS {_liveRaceRank}/{_liveRaceTotal} · 💧 {TotalDrops}\n"
                : $"PELOTON · POS {_liveRaceRank}/{_liveRaceTotal} · 💧 {TotalDrops}\n";
            _leaderboardSb.Append(header);

            float localWeight = _profile != null ? math.max(35.0f, _profile.WeightKg) : 74.0f;
            RiderSimState local = view.CurrentStates[0];
            int show = math.min(6, view.ActiveRiderCount);
            for (int i = 0; i < show; i++)
            {
                RiderSimState st = view.CurrentStates[i];
                if (i == 0)
                {
                    float wkg = st.PowerWatts / localWeight;
                    _leaderboardSb.Append("> ").Append(_profile.DisplayName)
                        .Append(" [").Append(_profile.GetNormalizedCountryCode()).Append("]  ")
                        .Append(wkg.ToString("F1")).Append(" W/kg\n");
                }
                else
                {
                    float wkg = st.PowerWatts / 75.0f;
                    double gapM = st.S - local.S;
                    float gapSec = (float)(gapM / math.max(3.0f, math.max(local.SpeedMps, st.SpeedMps)));
                    _leaderboardSb.Append("  Rider #").Append(st.RiderId).Append("   ")
                        .Append(wkg.ToString("F1")).Append(" W/kg  ")
                        .Append(gapSec >= 0f ? "+" : "").Append(gapSec.ToString("F1")).Append("s\n");
                }
            }
            return _leaderboardSb.ToString();
        }

        public async Task SwapThemeAsync(bool useThemeV2)
        {
            if (_isSwappingTheme || _assetCatalog == null) return;

            ThemeCatalogSO target = useThemeV2 ? _themeV2Photoreal : _themeV1Stylized;
            if (target == null) return;

            _isSwappingTheme = true;
            try
            {
                _usingThemeV2 = useThemeV2;
                await _assetCatalog.LoadThemeAsync(target);
                ApplyLightingFromCatalog();
                _worldBuilder.RebindActiveTheme(_assetCatalog);
                _riderPool.RebuildForActiveTheme(_assetCatalog);
                RebuildSegmentArches();
            }
            finally
            {
                _isSwappingTheme = false;
            }
        }

        private static string ResolveSharedDataPath(string relativeUnderShared)
        {
            string streamingPath = Path.Combine(Application.streamingAssetsPath, "shared", relativeUnderShared);
            if (File.Exists(streamingPath))
            {
                return streamingPath;
            }
            return Path.GetFullPath(Path.Combine(Application.dataPath, "../../shared", relativeUnderShared));
        }

        private uint GetActiveRouteId()
        {
            if (_activeRouteFile.StartsWith("01_")) return 1;
            if (_activeRouteFile.StartsWith("02_")) return 2;
            return 3;
        }

        // =====================================================================
        // Sprint C — Interactive 2D Map -> DEM/OSM -> 3D & Custom GPX/FIT Library
        // =====================================================================

        public Task<bool> EnrichPreviewTrackDemAsync(List<GeoPoint> points)
        {
            if (_worldBuilder == null || points == null || points.Count < 2)
            {
                return Task.FromResult(false);
            }
            return _worldBuilder.EnrichTrackPointsWithRealDemAsync(points, MapTileCacheDirectory);
        }

        public async Task<SavedCustomRouteEntry> GenerateAndLoadCustom2DRouteAsync(
            RoutePackage basePackage,
            string sourceKind = "2D Map",
            bool allowNetworkApis = true,
            Action<string> onProgress = null)
        {
            if (basePackage == null || _worldBuilder == null) return null;

            _activeSpline = await _worldBuilder.BuildFromCustomPackageAsync(
                basePackage,
                _assetCatalog,
                _propBatcher,
                allowNetworkApis: allowNetworkApis,
                tileCacheDirectory: MapTileCacheDirectory,
                onProgress: onProgress);

            RoutePackage enriched = _worldBuilder.ActivePackage ?? basePackage;
            SavedCustomRouteEntry saved = _customRoutesLibrary != null
                ? _customRoutesLibrary.SaveRoutePackage(enriched, sourceKind)
                : null;

            _activeRouteFile = saved != null ? saved.Id : "custom_2d_route";
            _activeRouteTitle = enriched.Summary != null && !string.IsNullOrWhiteSpace(enriched.Summary.Name)
                ? enriched.Summary.Name
                : "Parcours Carte 2D";

            InitializeWorldSimulationAndSegments();
            StartFreshRideSession();
            return saved;
        }

        public async Task<bool> LoadSavedCustomRouteAsync(string entryId, Action<string> onProgress = null)
        {
            if (_customRoutesLibrary == null || !_customRoutesLibrary.TryLoadRoutePackage(entryId, out RoutePackage pkg))
            {
                return false;
            }

            bool needsSchemaUpgrade = pkg.SchemaVersion < RoutePackage.CurrentSchemaVersion && !Application.isBatchMode;
            _activeSpline = await _worldBuilder.BuildFromCustomPackageAsync(
                pkg,
                _assetCatalog,
                _propBatcher,
                allowNetworkApis: needsSchemaUpgrade,
                tileCacheDirectory: MapTileCacheDirectory,
                onProgress: onProgress);

            _activeRouteFile = entryId;
            _activeRouteTitle = pkg.Summary != null && !string.IsNullOrWhiteSpace(pkg.Summary.Name)
                ? pkg.Summary.Name
                : "Parcours Personnalisé";

            InitializeWorldSimulationAndSegments();
            StartFreshRideSession();
            return true;
        }

        public async Task<SavedCustomRouteEntry> ImportGpxOrFitAndLoadAsync(string filePath, Action<string> onProgress = null)
        {
            if (_customRoutesLibrary == null || string.IsNullOrWhiteSpace(filePath)) return null;

            onProgress?.Invoke("Lecture du fichier GPX / FIT…");
            SavedCustomRouteEntry entry = _customRoutesLibrary.ImportRouteFile(filePath, out RoutePackage imported);
            return await GenerateAndLoadCustom2DRouteAsync(imported, entry.SourceKind, allowNetworkApis: true, onProgress: onProgress);
        }

        private async Task LoadGpxWorldAsync(string routeFileName)
        {
            string gpxPath = ResolveSharedDataPath("routes/" + routeFileName);
            bool fetchRealWorldTerrain = !Application.isBatchMode;
            try
            {
                _activeSpline = await _worldBuilder.BuildFromGpxAsync(
                    gpxPath,
                    _assetCatalog,
                    _propBatcher,
                    allowNetworkApis: fetchRealWorldTerrain,
                    tileCacheDirectory: MapTileCacheDirectory);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VELO] Online world fetch failed ({ex.Message}); falling back to offline 3D build.");
                _activeSpline = await _worldBuilder.BuildFromGpxAsync(
                    gpxPath,
                    _assetCatalog,
                    _propBatcher,
                    allowNetworkApis: false,
                    tileCacheDirectory: MapTileCacheDirectory);
            }
            InitializeWorldSimulationAndSegments();
        }

        private void InitializeWorldSimulationAndSegments()
        {
            if (_activeSpline == null) return;

            double trackLen = _activeSpline.TrackLengthMeters;
            int count = math.clamp(_pelotonSize, 10, 100);
            _simulationWorld?.Dispose();
            _simulationWorld = new SimulationWorld(count, trackLen);
            _simulationWorld.InitializeSandboxPeloton(count, roadHalfWidth: 3.5f);

            if (!_isSimulatorMode && !IsAnyPowerSourceConnected)
            {
                RiderSimState stoppedLocal = _simulationWorld.CurrentStates[0];
                stoppedLocal.SpeedMps = 0.0f;
                stoppedLocal.PowerWatts = 0.0f;
                stoppedLocal.CadenceRpm = 0.0f;
                _simulationWorld.SetRiderState(0, stoppedLocal);
            }

            ApplyEquippedGarageGearToPhysics();

            _segmentTimer.ClearSegments();
            double sprintStart = math.min(400.0, trackLen * 0.12);
            double sprintEnd = math.min(sprintStart + 400.0, trackLen * 0.30);
            if (sprintEnd > sprintStart + 50.0)
            {
                _segmentTimer.AddSegment(new SegmentDefinition
                {
                    Id = 101,
                    RouteId = GetActiveRouteId(),
                    Name = "Boulevard Sprint",
                    Type = SegmentType.Sprint,
                    StartS = sprintStart,
                    EndS = sprintEnd,
                    ForwardDirection = true
                });
            }

            double komStart = math.min(2500.0, trackLen * 0.45);
            double komEnd = math.min(komStart + 1200.0, trackLen * 0.85);
            if (komEnd > komStart + 100.0)
            {
                _segmentTimer.AddSegment(new SegmentDefinition
                {
                    Id = 102,
                    RouteId = GetActiveRouteId(),
                    Name = "Hill KOM",
                    Type = SegmentType.KOM_QOM,
                    StartS = komStart,
                    EndS = komEnd,
                    ForwardDirection = true
                });
            }

            _riderPool.RebuildForActiveTheme(_assetCatalog);
            RebuildSegmentArches();
            _holoReplay?.SetActiveRouteKey(_activeRouteFile);

            // Prepare zero-GC live village/landmark & road-name banners extracted from real OSM MVT data
            RoutePackage activePkg = _worldBuilder != null ? _worldBuilder.ActivePackage : null;
            _activePlaceMarkers = activePkg != null ? activePkg.PlaceMarkers : null;
            _activeRoadNames = activePkg != null ? activePkg.RoadNames : null;
            _lastPlaceMarkerIdx = -1;
            _lastRoadNameIdx = -1;
            _currentLocationBanner = string.Empty;
            if (_activePlaceMarkers != null && _activePlaceMarkers.Count > 0)
            {
                _preformattedPlaceToasts = new string[_activePlaceMarkers.Count];
                for (int i = 0; i < _activePlaceMarkers.Count; i++)
                {
                    OsmPlaceMarker m = _activePlaceMarkers[i];
                    _preformattedPlaceToasts[i] = m != null && !string.IsNullOrWhiteSpace(m.Name)
                        ? $"📍 {m.Name}"
                        : string.Empty;
                }
            }
            else
            {
                _preformattedPlaceToasts = null;
            }
            // Notify WorldRenderModeManager so CesiumGeoreference, Google 3D Tiles & RoadCorridorCutout align with the loaded GPX!
            if (_renderModeManager != null && activePkg != null && _worldBuilder != null)
            {
                _renderModeManager.OnRouteLoaded(activePkg, _worldBuilder.ActiveProjection);
            }
        }

        public void ToggleWorldRenderMode()
        {
            if (_renderModeManager == null) return;
            WorldRenderMode next = _renderModeManager.ToggleRenderMode();
            if (next == WorldRenderMode.CesiumGoogleHybrid)
            {
                RecalibrateCesiumGround();
                string msg = _renderModeManager.IsCesiumPackageInstalled
                    ? "Mode Hybride : Google Photorealistic 3D Tiles + Route PBR"
                    : "Mode Hybride activé (installez com.cesium.unity via Package Manager -> My Registries)";
                ShowRideToast(msg, 4.0f);
            }
            else
            {
                ShowRideToast("Mode Procédural Complet (Terrain + OSM + Forêts)", 3.0f);
            }
        }

        public void NudgeCesiumHeightOffset(float deltaMeters)
        {
            if (_renderModeManager == null) return;
            _renderModeManager.NudgeManualHeightOffset(deltaMeters);
            ShowRideToast($"Hauteur sol Google 3D : {_renderModeManager.ManualHeightOffsetMeters:+0.0;-0.0} m", 2.0f);
        }

        public void RecalibrateCesiumGround(bool resetManualOffset = true)
        {
            if (_renderModeManager == null) return;
            double progress = 0.0;
            if (_activeSpline != null && _activeSpline.TrackLengthMeters > 1.0)
            {
                double distM = (_currentDistanceKm * 1000.0) % _activeSpline.TrackLengthMeters;
                if (distM < 0.0) distM += _activeSpline.TrackLengthMeters;
                progress = Math.Max(0.0, Math.Min(1.0, distM / _activeSpline.TrackLengthMeters));
            }
            _renderModeManager.RecalibrateAtRouteProgress(progress, resetManualOffset);
        }

        public void ToggleCesiumCorridorClipping()
        {
            if (_renderModeManager == null) return;
            bool enabled = _renderModeManager.ToggleCorridorClipping();
            if (enabled)
            {
                _lastCesiumCorridorSlideS = -9999.0;
                double progress = 0.0;
                if (_activeSpline != null && _activeSpline.TrackLengthMeters > 1.0)
                {
                    double distM = (_currentDistanceKm * 1000.0) % _activeSpline.TrackLengthMeters;
                    if (distM < 0.0) distM += _activeSpline.TrackLengthMeters;
                    progress = Math.Max(0.0, Math.Min(1.0, distM / _activeSpline.TrackLengthMeters));
                }
                _renderModeManager.SlideCorridorWindowAtRouteProgress(progress);
            }
            ShowRideToast(enabled ? "Découpe route Google 3D : ACTIVÉE" : "Découpe route Google 3D : DÉSACTIVÉE", 2.2f);
        }

        public void ToggleCesiumHighDetail()
        {
            if (_renderModeManager == null) return;
            bool hd = _renderModeManager.ToggleHighDetailMode();
            ShowRideToast(hd ? "Google 3D : Qualité HD (SSE 6 · bâtiments plus nets)" : "Google 3D : Mode ÉCO VPN (SSE 20 · plus rapide)", 2.5f);
        }

        public void SetWorldRenderMode(WorldRenderMode mode)
        {
            _renderModeManager?.SetRenderMode(mode);
        }

        private void OnWorldRenderModeChanged(WorldRenderMode mode)
        {
            if (_worldBuilder == null) return;
            RoadSpline3D updated = _worldBuilder.SwitchRenderMode(mode, _assetCatalog);
            if (updated != null)
            {
                _activeSpline = updated;
            }
            RebuildSegmentArches();
        }

        private void UpdateLiveLocationMarkersZeroGc(double riderS)
        {
            if (IsCesiumHybridMode && _renderModeManager != null && _activeSpline != null && _activeSpline.TrackLengthMeters > 1.0)
            {
                if (Math.Abs(riderS - _lastCesiumCorridorSlideS) >= 350.0)
                {
                    _lastCesiumCorridorSlideS = riderS;
                    double progress = Math.Max(0.0, Math.Min(1.0, (riderS % _activeSpline.TrackLengthMeters) / _activeSpline.TrackLengthMeters));
                    _renderModeManager.SlideCorridorWindowAtRouteProgress(progress);
                }
            }

            if (_activePlaceMarkers != null && _preformattedPlaceToasts != null)
            {
                int count = _activePlaceMarkers.Count;
                for (int i = 0; i < count; i++)
                {
                    OsmPlaceMarker m = _activePlaceMarkers[i];
                    if (m == null) continue;
                    if (Math.Abs(riderS - m.RouteS) <= 180.0)
                    {
                        if (i != _lastPlaceMarkerIdx)
                        {
                            _lastPlaceMarkerIdx = i;
                            string label = _preformattedPlaceToasts[i];
                            if (!string.IsNullOrEmpty(label))
                            {
                                _currentLocationBanner = label;
                                ShowRideToast(label, 3.5f);
                            }
                        }
                        return;
                    }
                }
            }

            if (_activeRoadNames != null && _activeRoadNames.Count > 0)
            {
                int rCount = _activeRoadNames.Count;
                for (int i = 0; i < rCount; i++)
                {
                    OsmRoadNameMarker rn = _activeRoadNames[i];
                    if (rn == null) continue;
                    if (riderS >= rn.StartS - 15.0 && riderS <= rn.EndS + 15.0)
                    {
                        if (i != _lastRoadNameIdx && !string.IsNullOrEmpty(rn.Name))
                        {
                            _lastRoadNameIdx = i;
                            _currentLocationBanner = rn.Name;
                        }
                        return;
                    }
                }
            }
        }

        private void ApplyEquippedGarageGearToPhysics()
        {
            if (_simulationWorld == null || _progression == null || _profile == null) return;
            EquippedGearStats stats = _progression.BuildEquippedGearStats(out bool isTt);
            RiderPhysicsParams p = stats.ToRiderPhysicsParams(_profile, preferredLaneD: 1.0f, isTimeTrial: isTt);
            _activeBaseCdA = p.BaseCdA;
            _simulationWorld.SetRiderParams(0, p);
        }

        private void HandleKeyboardControls()
        {
            if (UnityEngine.EventSystems.EventSystem.current != null &&
                UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null &&
                UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.GetComponent<UnityEngine.UI.InputField>() != null)
            {
                return;
            }

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (kb.escapeKey.wasPressedThisFrame && _zwiftMenu != null)
            {
                _zwiftMenu.SetMenuVisible(!_zwiftMenu.IsMenuOpen);
            }
            else if (kb.bKey.wasPressedThisFrame && _zwiftMenu != null)
            {
                _zwiftMenu.OpenSensorsTab();
            }
            else if (kb.mKey.wasPressedThisFrame && _zwiftMenu != null)
            {
                _zwiftMenu.OpenMultiplayerTab();
            }
            else if (kb.pKey.wasPressedThisFrame && _zwiftMenu != null)
            {
                _zwiftMenu.OpenProfileTab();
            }
            else if (kb.kKey.wasPressedThisFrame && _zwiftMenu != null)
            {
                _zwiftMenu.OpenMapCreatorTab();
            }
            else if (kb.fKey.wasPressedThisFrame && _zwiftMenu != null && !_zwiftMenu.IsMenuOpen)
            {
                _zwiftMenu.OpenPostRideSummary();
            }
            else if (kb.spaceKey.wasPressedThisFrame && (_zwiftMenu == null || !_zwiftMenu.IsMenuOpen))
            {
                TryActivatePowerUp();
            }
            else if (kb.cKey.wasPressedThisFrame)
            {
                CycleCameraMode();
            }
            else if (kb.gKey.wasPressedThisFrame)
            {
                CycleWeatherPreset();
            }
            else if (kb.hKey.wasPressedThisFrame)
            {
                ToggleWorldRenderMode();
            }
            else if (kb.vKey.wasPressedThisFrame)
            {
                ToggleAudioMute();
            }
            else if (kb.uKey.wasPressedThisFrame)
            {
                TriggerUTurn();
            }
            else if (kb.rKey.wasPressedThisFrame)
            {
                SendRideOn();
            }
            else if (kb.tKey.wasPressedThisFrame)
            {
                _ = SwapThemeAsync(!_usingThemeV2);
            }
            else if (kb.qKey.wasPressedThisFrame)
            {
                CycleGraphicsQuality();
            }
            else if (kb.wKey.wasPressedThisFrame && _loadedWorkout != null)
            {
                _workoutActive = !_workoutActive;
                if (_workoutActive)
                {
                    _activeWorkout = _loadedWorkout;
                    _workoutRunner.StartWorkout(_loadedWorkout, _profile.FtpWatts);
                }
                else
                {
                    _activeWorkout = null;
                    _lastWorkoutStep = default;
                    _workoutRunner.StopWorkout();
                }
            }
            else if (kb.upArrowKey.wasPressedThisFrame)
            {
                AdjustMockPower(25.0f);
            }
            else if (kb.downArrowKey.wasPressedThisFrame)
            {
                AdjustMockPower(-25.0f);
            }
        }

        private void ApplyLightingFromCatalog()
        {
            ThemeLightingProfileSO lighting = _assetCatalog.GetLightingProfile();
            if (lighting != null)
            {
                lighting.ApplyToScene(_directionalLight, _globalVolume);
                if (_mainCamera != null)
                {
                    if (lighting.SkyboxMaterial != null)
                    {
                        _mainCamera.clearFlags = CameraClearFlags.Skybox;
                    }
                    else
                    {
                        _mainCamera.clearFlags = CameraClearFlags.SolidColor;
                        _mainCamera.backgroundColor = lighting.CameraClearColor;
                    }
                }
            }
        }

        private void RebuildSegmentArches()
        {
            if (_activeSpline == null) return;
            int count = _segmentTimer.SegmentCount;
            SegmentDefinition[] defs = new SegmentDefinition[count];
            for (int i = 0; i < count; i++)
            {
                defs[i] = _segmentTimer.GetSegment(i);
            }
            _segmentVisuals.RebuildSegmentArches(defs, count, _activeSpline, _assetCatalog);
        }

        private void UpdateFollowCamera(in float3 pos, in float3 fwd, in float3 up, float dt)
        {
            if (_mainCamera == null) return;
            Vector3 riderPos = new Vector3(pos.x, pos.y, pos.z);
            Vector3 forward = new Vector3(fwd.x, fwd.y, fwd.z);
            Vector3 upVec = new Vector3(up.x, up.y, up.z);

            Vector3 desiredPos = riderPos - forward * 7.5f + upVec * 3.4f;
            Transform camT = _mainCamera.transform;
            if (camT.position.sqrMagnitude < 0.01f)
            {
                camT.position = desiredPos;
            }
            else
            {
                camT.position = Vector3.Lerp(camT.position, desiredPos, math.saturate(dt * 8.0f));
            }
            camT.LookAt(riderPos + forward * 12.0f + upVec * 1.2f, upVec);
        }

        private void UpdateFpsAndLegacyHud(float dt, in RiderSimState local, float powerWatts, float grade)
        {
            _fpsAccum += dt;
            _fpsFrames++;
            _hudTimer += dt;
            if (_hudTimer < 0.25f) return;

            if (_fpsAccum > 0.001f) _currentFps = _fpsFrames / _fpsAccum;
            _fpsAccum = 0.0f;
            _fpsFrames = 0;
            _hudTimer = 0.0f;

            if (_hudOverlayText == null || !_hasTmpSettings || _zwiftMenu != null) return;

            _hudFormatter.Clear();
            _hudFormatter.AppendLiteral("VELO | ");
            _hudFormatter.AppendLiteral(_usingThemeV2 ? "Theme v2 Photoreal" : "Theme v1 Stylized");
            _hudFormatter.AppendLiteral(" | FPS: ").AppendInt((int)math.round(_currentFps));
            _hudFormatter.AppendLiteral("\nPower: ").AppendInt((int)math.round(powerWatts));
            _hudFormatter.AppendLiteral(" W  |  Speed: ").AppendFixed(local.SpeedMps * 3.6f, 1);
            _hudFormatter.AppendLiteral(" km/h  |  Grade: ").AppendFixed(grade * 100.0f, 1);
            _hudFormatter.AppendLiteral("%");
            if (!Application.isBatchMode)
            {
                _hudOverlayText.SetCharArray(_hudFormatter.Buffer, 0, _hudFormatter.Length);
            }
        }

        private void OnDestroy()
        {
            _companionServer?.Dispose();
            _holoReplay?.Dispose();
            DisconnectMultiplayer();
            if (_sensorHub != null)
            {
                _sensorHub.DeviceDiscovered -= OnBleDeviceDiscovered;
                _sensorHub.Dispose();
            }
            _activeBleTransport?.Dispose();
            _segmentVisuals?.Dispose();
            _riderPool?.Dispose();
            _simulationWorld?.Dispose();
            _propBatcher?.Dispose();
            _worldBuilder?.Dispose();
            _assetCatalog?.Dispose();
        }
    }
}
