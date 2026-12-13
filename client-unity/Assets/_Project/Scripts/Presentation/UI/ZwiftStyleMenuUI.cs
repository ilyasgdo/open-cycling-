using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Velo.Core.Data;
using Velo.Core.Data.Analytics;
using Velo.Core.Data.Gamification;
using Velo.Core.Data.Workouts;
using Velo.Core.Simulation.Workouts;
using Velo.Hardware;
using Velo.Presentation.Companion;
using Velo.Presentation.Data;
using Velo.Presentation.Gamification;
using Velo.Presentation.Pooling;
using Velo.Presentation.Sandbox;

namespace Velo.Presentation.UI
{
    public enum ZwiftMenuTab : byte
    {
        Routes = 0,
        RoboPacers = 1,
        Workouts = 2,
        Sensors = 3,
        Garage = 4,
        Multiplayer = 5,
        Profile = 6,
        History = 7,
        MapCreator = 8
    }

    /// <summary>
    /// Zwift-inspired Home Launcher, Cyclist Profile Editor (Sprint A), Real Bluetooth Pairing (Geoid VE200),
    /// Virtual Garage, Multiplayer Join, 90-day PMC History, Pro Live In-Ride HUD (NP/IF/TSS/Drafting/
    /// Scrolling Power-HR Graph/3 km Elevation Profile/Live Segment Chrono/Workout ERG Timeline),
    /// and Post-Ride Power Curve + 1-click Garmin .FIT Export modal (Sprint B).
    /// </summary>
    public sealed class ZwiftStyleMenuUI : MonoBehaviour
    {
        private static readonly Color BgDark = ProUiThemeKit.BgCanvasDark;
        private static readonly Color BgCard = ProUiThemeKit.BgCard;
        private static readonly Color BgCardSelected = ProUiThemeKit.BgCardSelected;
        private static readonly Color BgHudPanel = ProUiThemeKit.BgHudGlass;
        private static readonly Color ZwiftOrange = ProUiThemeKit.CorsaOrange;
        private static readonly Color AccentBlue = ProUiThemeKit.ElectricCyan;
        private static readonly Color AccentGreen = ProUiThemeKit.EmeraldGreen;
        private static readonly Color AccentGold = ProUiThemeKit.SolarGold;
        private static readonly Color AccentRed = ProUiThemeKit.CrimsonRed;
        private static readonly Color MutedText = ProUiThemeKit.TextMuted;

        private const int MaxDiscoveredRows = 5;
        private const int ElevProfileSamples = 64;

        private MainRideController _controller;
        private ProUiThemeKit _themeKit;
        private Font _font;
        private Canvas _canvas;

        // Root overlays
        private GameObject _homeOverlay;
        private GameObject _inRideHudRoot;
        private GameObject _postRideOverlay;

        // Procedural Texture2D graph renderers (Zero-GC)
        private HudGraphRenderer _powerHrGraphRenderer;
        private HudGraphRenderer _elevationProfileRenderer;
        private HudGraphRenderer _pmcChartRenderer;
        private readonly float[] _elevAlts = new float[ElevProfileSamples];
        private readonly float[] _elevGrades = new float[ElevProfileSamples];
        private readonly float[] _archPositions = new float[8];
        private readonly bool[] _archIsKom = new bool[8];
        private readonly float[] _pacerPositions = new float[32];
        private readonly StringBuilder _uiSb = new StringBuilder(512);

        // Home dynamic elements
        private Text _topStatusText;
        private Text _themeToggleLabel;
        private Text _selectionSummaryText;
        private GameObject[] _tabPanels;
        private Image[] _tabButtonImages;
        private GameObject[] _tabAccentBars;
        private Image[] _routeCardBgs;
        private Image[] _pacerCardBgs;
        private Image[] _workoutCardBgs;
        private Text[] _garageItemActionTexts;

        // Sensors / BLE Pairing Tab
        private Text _bleRadioStatusText;
        private Text _bleScanBtnText;
        private Text _simModeBtnText;
        private Image _simModeBtnImg;
        private Text _powerMatchBtnText;
        private Text _slotTrainerStatusText;
        private Text _slotPowerStatusText;
        private Text _slotHrStatusText;
        private Text _slotCadenceStatusText;
        private GameObject _simControlsRow;
        private Text _simPowerReadoutText;
        private GameObject[] _discoveredRowObjs;
        private Text[] _discoveredRowLabels;
        private BleDeviceInfo[] _discoveredRowDevices;
        private Text _discoveredEmptyHintText;

        // Multiplayer Tab
        private InputField _mpHostInput;
        private InputField _mpTcpPortInput;
        private InputField _mpUdpPortInput;
        private InputField _mpNameInput;
        private Text _mpStatusText;

        // Profile Tab (Sprint A)
        private InputField _profNameInput;
        private InputField _profCountryInput;
        private InputField _profWeightInput;
        private InputField _profHeightInput;
        private InputField _profFtpInput;
        private InputField _profMaxHrInput;
        private InputField _profRestHrInput;
        private Text _profTrainerDiffLabel;
        private Image[] _profDiffPresetImgs;
        private Text _profUnitsBtnText;
        private Text _profSmoothingBtnText;
        private Text _profSaveStatusText;
        private Text _profLiveMetricsText;
        private Text _profZonesTableText;
        private float _editingTrainerDifficulty = 1.0f;
        private UnitSystem _editingUnits = UnitSystem.Metric;
        private PowerSmoothingMode _editingSmoothing = PowerSmoothingMode.ThreeSeconds;

        // History & PMC Tab (Sprint B)
        private Text _histKpiText;
        private Text _histPrTableText;
        private Text _histRidesListText;
        private RawImage _histPmcImage;

        // In-ride Pro HUD elements (Sprint B + Pro Studio Redesign)
        private Text _hudWattsText;
        private Text _hudZonePillText;
        private Image _hudZonePillBg;
        private Text _hudSmoothBadgeText;
        private Text _hudWkgValText;
        private Text _hudRpmValText;
        private Text _hudBpmValText;
        private Text _hudProStatsText;
        private Image _hudZoneBar;
        private GameObject _hudDraftPill;
        private Image _hudDraftFill;
        private Text _hudDraftText;
        private Text _hudSpeedValText;
        private Text _hudSpeedUnitText;
        private Text _hudDistValText;
        private Text _hudElevValText;
        private Text _hudTimeValText;
        private Image _hudGradeBadgeBg;
        private Text _hudGradeText;
        private GameObject _hudSegmentBanner;
        private Text _hudSegmentText;
        private GameObject _hudWorkoutPanel;
        private Text _hudWorkoutTitleText;
        private Text _hudWorkoutDetailsText;
        private Text _hudWorkoutPauseBtnText;
        private RawImage _hudElevProfileImage;
        private Text _hudElevTitleText;
        private RawImage _hudPowerGraphImage;
        private Text _hudBannerText;
        private Text _hudLeaderboardText;
        private Text _hudThemeBtnText;
        private Text _hudWorldModeBtnText;
        private Image _hudWorldModeBtnBg;
        private GameObject _hudCesiumToolsRow;
        private Text _hudCesiumStatusText;
        private Text _hudCesiumClipBtnText;
        private Text _hudCesiumQualityBtnText;
        private Text _hudCamBtnText;
        private Text _hudWeatherBtnText;
        private Text _hudAudioBtnText;
        private GameObject _hudSimWattsRow;

        // Post-Ride Summary Modal elements (Sprint B)
        private Text _postRideHeaderText;
        private Text _postRideKpiText;
        private Text _postRidePowerCurveText;
        private Text _postRideZonesText;
        private GameObject _postRideFtpBanner;
        private Text _postRideFtpText;
        private Text _postRideExportStatusText;
        private PostRideSummary _activePostRideSummary;

        // Sprint C — Interactive 2D Map Route Creator & Custom Routes Library
        private const int MaxCustomRouteRows = 4;
        private RouteCreator2DTabUI _routeCreator2D;
        private GameObject[] _customRouteRowObjs;
        private Text[] _customRouteRowLabels;
        private string[] _customRouteEntryIds;
        private Text _customRoutesEmptyText;

        // Sprint E — Companion QR Code Modal & In-Ride Toast
        private GameObject _companionQrModal;
        private Texture2D _companionQrTexture;
        private GameObject _hudToastBanner;
        private Text _hudToastText;
        private Image _hudPowerUpBtnBg;
        private Text _hudPowerUpBtnText;
        private PelotonNameplateOverlay _nameplateOverlay;
        private Color _garageJerseyColor = new Color(0.98f, 0.42f, 0.08f, 1f);
        private string _garageJerseyHex = "#FA6B14";
        private Color _garageFrameColor = new Color(0.11f, 0.13f, 0.17f, 1f);

        // Current selections
        private ZwiftMenuTab _activeTab = ZwiftMenuTab.Sensors;
        private int _selectedRouteIndex = 2;
        private bool _isUsingCustomRoute;
        private int _selectedPacerIndex = 0;
        private int _selectedWorkoutIndex = 0;
        private bool _isMenuOpen = true;
        private bool _isPostRideOpen;
        private float _hudRefreshTimer;
        private int _graphRefreshCounter;

        private static readonly string[] RouteTitles =
        {
            "01 · Flat Loop 10 km",
            "02 · Alpine Col 12 km",
            "03 · Hilly Cobbles & Gravel 15 km"
        };

        private static readonly string[] RouteDetails =
        {
            "Asphalte plat · D+ 16 m · Idéal peloton & sprint",
            "Col alpin · D+ 880 m · Pentes 6–9 % · Grimpeurs",
            "Classiques · D+ 301 m · Asphalte, Pavés & Gravel"
        };

        private static readonly string[] RouteFiles =
        {
            "01_flat_loop_10km.gpx",
            "02_alpine_col_12km.gpx",
            "03_hilly_cobbles_gravel_15km.gpx"
        };

        private static readonly string[] PacerNames =
        {
            "Aucun (Sortie Libre)",
            "Taylor · 1.5 W/kg (D)",
            "Bernie · 2.0 W/kg (D)",
            "Miguel · 2.5 W/kg (C)",
            "Maria · 3.0 W/kg (C)",
            "Coco · 3.5 W/kg (B)",
            "Constance · 4.5 W/kg (A)"
        };

        private static readonly float[] PacerWkgs = { 0f, 1.5f, 2.0f, 2.5f, 3.0f, 3.5f, 4.5f };

        private static readonly string[] WorkoutNames =
        {
            "Sortie Libre (Mode SIM)",
            "Threshold Intervals 3×8m (.zwo)",
            "Test FTP — Rampe Progressive",
            "Test FTP — 20 Minutes"
        };

        private static readonly string[] WorkoutDetails =
        {
            "Résistance home-trainer pilotée par la pente 3D × Difficulté Trainer",
            "45 min · ERG 95 % FTP · Arches 3D lumineuses + biais ±10 %",
            "Paliers +20 W / min jusqu'à épuisement · Calcul FTP auto",
            "Échauffement + 20 min à fond · FTP = 95 % puissance moyenne"
        };

        public bool IsMenuOpen => _isMenuOpen;

        public void Initialize(MainRideController controller, bool startOpen = true)
        {
            _controller = controller;
            _isMenuOpen = startOpen;
            _themeKit = new ProUiThemeKit();
            _font = _themeKit.Font;

            _powerHrGraphRenderer = new HudGraphRenderer(260, 56);
            _elevationProfileRenderer = new HudGraphRenderer(220, 74);
            _pmcChartRenderer = new HudGraphRenderer(420, 150);

            EnsureEventSystem();
            BuildCanvasHierarchy();
            LoadProfileIntoEditorFields();
            SelectTab(ZwiftMenuTab.Sensors);
            SelectRoute(_selectedRouteIndex);
            SelectPacer(_selectedPacerIndex);
            SelectWorkout(_selectedWorkoutIndex);
            SetMenuVisible(_isMenuOpen);
        }

        public void OpenSensorsTab()
        {
            ClosePostRideOverlay();
            SelectTab(ZwiftMenuTab.Sensors);
            SetMenuVisible(true);
        }

        public void OpenMultiplayerTab()
        {
            ClosePostRideOverlay();
            SelectTab(ZwiftMenuTab.Multiplayer);
            SetMenuVisible(true);
        }

        public void OpenProfileTab()
        {
            ClosePostRideOverlay();
            LoadProfileIntoEditorFields();
            SelectTab(ZwiftMenuTab.Profile);
            SetMenuVisible(true);
        }

        public void OpenMapCreatorTab()
        {
            ClosePostRideOverlay();
            SelectTab(ZwiftMenuTab.MapCreator);
            SetMenuVisible(true);
        }

        public void OpenPostRideSummary()
        {
            if (_controller == null) return;
            _activePostRideSummary = _controller.BuildCurrentPostRideSummary();
            _isPostRideOpen = true;
            _isMenuOpen = false;
            if (_homeOverlay != null) _homeOverlay.SetActive(false);
            if (_inRideHudRoot != null) _inRideHudRoot.SetActive(false);
            if (_postRideOverlay != null) _postRideOverlay.SetActive(true);
            PopulatePostRideModal(_activePostRideSummary);
        }

        private void ClosePostRideOverlay()
        {
            _isPostRideOpen = false;
            if (_postRideOverlay != null) _postRideOverlay.SetActive(false);
        }

        public void SetMenuVisible(bool visible)
        {
            ClosePostRideOverlay();
            _isMenuOpen = visible;
            if (_homeOverlay != null) _homeOverlay.SetActive(visible);
            if (_inRideHudRoot != null) _inRideHudRoot.SetActive(!visible);
            if (visible)
            {
                LoadProfileIntoEditorFields();
                RefreshHistoryTab();
            }
            RefreshSummaryLabels();
        }

        private void LateUpdate()
        {
            if (_controller == null || !_controller.IsInitialized || _isPostRideOpen)
            {
                return;
            }

            _hudRefreshTimer += Time.unscaledDeltaTime;
            if (_hudRefreshTimer < 0.2f)
            {
                return;
            }
            _hudRefreshTimer = 0.0f;

            if (_isMenuOpen)
            {
                RefreshMenuLiveFields();
            }
            else
            {
                RefreshInRideHud();
            }
        }

        private void OnDestroy()
        {
            _routeCreator2D?.Dispose();
            _powerHrGraphRenderer?.Dispose();
            _elevationProfileRenderer?.Dispose();
            _pmcChartRenderer?.Dispose();
            _themeKit?.Dispose();
            if (_companionQrTexture != null)
            {
                if (Application.isPlaying) Destroy(_companionQrTexture);
                else DestroyImmediate(_companionQrTexture);
            }
        }

        private void EnsureEventSystem()
        {
            EventSystem existing = FindFirstObjectByType<EventSystem>();
            if (existing == null)
            {
                GameObject esObj = new GameObject("EventSystem");
                esObj.AddComponent<EventSystem>();
                esObj.AddComponent<InputSystemUIInputModule>();
            }
            else if (existing.GetComponent<BaseInputModule>() == null)
            {
                existing.gameObject.AddComponent<InputSystemUIInputModule>();
            }
        }

        private void BuildCanvasHierarchy()
        {
            GameObject canvasObj = new GameObject("ZwiftStyle_UI_Canvas");
            canvasObj.transform.SetParent(transform, false);
            _canvas = canvasObj.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 50;

            CanvasScaler scaler = canvasObj.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280.0f, 720.0f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasObj.AddComponent<GraphicRaycaster>();

            BuildHomeMenu(canvasObj.transform);
            BuildInRideHud(canvasObj.transform);
            BuildPostRideModal(canvasObj.transform);
            BuildCompanionQrModal(canvasObj.transform);
            _postRideOverlay.SetActive(false);
            _companionQrModal.SetActive(false);
        }

        // =====================================================================
        // HOME LAUNCHER (8 TABS: ROUTES, PACERS, WORKOUTS, BLE, GARAGE, MP, PROFILE, HISTORY)
        // =====================================================================

        private void BuildHomeMenu(Transform parent)
        {
            _homeOverlay = CreatePanel(parent, "HomeMenuOverlay", BgDark, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);

            // Top Bar (height 72 px) with subtle glowing hairline divider
            GameObject topBar = CreatePanel(_homeOverlay.transform, "TopBar", ProUiThemeKit.BgTopBar,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -72f), Vector2.zero, ProSurfaceStyle.Flat);
            CreatePanel(topBar.transform, "TopDivider", ProUiThemeKit.HairlineDivider,
                new Vector2(0f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, 1.5f), ProSurfaceStyle.Flat);

            GameObject logoBox = CreatePanel(topBar.transform, "LogoBadge", ZwiftOrange,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, -22f), new Vector2(138f, 22f), ProSurfaceStyle.Pill);
            ProUiThemeKit.AddDropShadow(logoBox, 0.38f, -2.5f);
            CreateText(logoBox.transform, "LogoText", "VELO", 25, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);

            GameObject proTag = CreatePanel(topBar.transform, "ProTag", new Color(0.12f, 0.68f, 0.98f, 0.22f),
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(146f, -12f), new Vector2(204f, 12f), ProSurfaceStyle.Pill);
            CreateText(proTag.transform, "T", "PRO SIM", 10, FontStyle.Bold, AccentBlue, TextAnchor.MiddleCenter);

            GameObject statusObj = CreatePanel(topBar.transform, "TopStatus", Color.clear,
                new Vector2(0f, 0f), new Vector2(0.62f, 1f), new Vector2(216f, 0f), new Vector2(0f, 0f), ProSurfaceStyle.Flat);
            _topStatusText = CreateText(statusObj.transform, "StatusText", "VELO · Bluetooth Réel",
                13, FontStyle.Bold, ProUiThemeKit.TextPrimary, TextAnchor.MiddleLeft);

            Button qrBtn = CreatePillButton(topBar.transform, "CompanionQrBtn", new Color(0.10f, 0.58f, 0.36f, 1f),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-426f, -19f), new Vector2(-254f, 19f),
                "COMPANION QR", 12, out _);
            qrBtn.onClick.AddListener(() =>
            {
                if (_companionQrModal != null) _companionQrModal.SetActive(!_companionQrModal.activeSelf);
            });

            Button themeBtn = CreatePillButton(topBar.transform, "ThemeToggleBtn", new Color(0.12f, 0.45f, 0.78f, 1f),
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-244f, -19f), new Vector2(-18f, 19f),
                "THÈME : V2 PHOTORÉAL", 12, out _themeToggleLabel);
            themeBtn.onClick.AddListener(OnToggleThemeClicked);

            // Left Navigation Sidebar (224 px) with vertical hairline divider & glowing active tab bars
            GameObject sidebar = CreatePanel(_homeOverlay.transform, "Sidebar", ProUiThemeKit.BgSidebar,
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 86f), new Vector2(224f, -72f), ProSurfaceStyle.Flat);
            CreatePanel(sidebar.transform, "SideDivider", ProUiThemeKit.HairlineDivider,
                new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-1.5f, 0f), Vector2.zero, ProSurfaceStyle.Flat);

            string[] tabLabels =
            {
                "PARCOURS 3D",
                "ROBOPACERS",
                "WORKOUTS ERG",
                "CAPTEURS BLE",
                "GARAGE VÉLO",
                "MULTIJOUEUR",
                "PROFIL CYCLISTE",
                "HISTORIQUE & PMC",
                "CARTE 2D → 3D"
            };
            _tabButtonImages = new Image[tabLabels.Length];
            _tabAccentBars = new GameObject[tabLabels.Length];
            for (int i = 0; i < tabLabels.Length; i++)
            {
                int idx = i;
                float topY = -14f - i * 46f;
                Button btn = CreateButton(sidebar.transform, $"Tab_{i}", BgCard,
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, topY - 39f), new Vector2(-14f, topY),
                    tabLabels[i], 12, out Text tabTxt);
                tabTxt.alignment = TextAnchor.MiddleLeft;
                tabTxt.rectTransform.offsetMin = new Vector2(16f, 0f);
                _tabButtonImages[i] = btn.GetComponent<Image>();

                GameObject accent = CreatePanel(btn.transform, "ActiveBar", ZwiftOrange,
                    new Vector2(0f, 0.16f), new Vector2(0f, 0.84f), new Vector2(4f, 0f), new Vector2(8f, 0f), ProSurfaceStyle.Pill);
                accent.SetActive(false);
                _tabAccentBars[i] = accent;

                btn.onClick.AddListener(() => SelectTab((ZwiftMenuTab)idx));
            }

            // Main Content Area
            GameObject content = CreatePanel(_homeOverlay.transform, "ContentArea", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(242f, 94f), new Vector2(-22f, -82f), ProSurfaceStyle.Flat);

            _routeCreator2D = new RouteCreator2DTabUI(
                _controller,
                _font,
                onRouteGeneratedAndReadyToRide: () =>
                {
                    _isUsingCustomRoute = true;
                    SetMenuVisible(false);
                },
                onCustomRoutesChanged: RefreshCustomRoutesSection,
                themeKit: _themeKit);

            _tabPanels = new GameObject[9];
            _tabPanels[0] = BuildRoutesTab(content.transform);
            _tabPanels[1] = BuildPacersTab(content.transform);
            _tabPanels[2] = BuildWorkoutsTab(content.transform);
            _tabPanels[3] = BuildSensorsTab(content.transform);
            _tabPanels[4] = BuildGarageTab(content.transform);
            _tabPanels[5] = BuildMultiplayerTab(content.transform);
            _tabPanels[6] = BuildProfileTab(content.transform);
            _tabPanels[7] = BuildHistoryTab(content.transform);
            _tabPanels[8] = _routeCreator2D.BuildTab(content.transform);

            // Bottom Action Bar with top hairline & elevated Corsa Orange pill CTA
            GameObject bottomBar = CreatePanel(_homeOverlay.transform, "BottomBar", ProUiThemeKit.BgTopBar,
                new Vector2(0f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, 86f), ProSurfaceStyle.Flat);
            CreatePanel(bottomBar.transform, "BottomDivider", ProUiThemeKit.HairlineDivider,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -1.5f), Vector2.zero, ProSurfaceStyle.Flat);

            GameObject summaryHolder = CreatePanel(bottomBar.transform, "SummaryHolder", Color.clear,
                new Vector2(0f, 0f), new Vector2(0.72f, 1f), new Vector2(24f, 8f), new Vector2(0f, -8f), ProSurfaceStyle.Flat);
            _selectionSummaryText = CreateText(summaryHolder.transform, "SummaryText", "", 13, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            Button rideBtn = CreatePillButton(bottomBar.transform, "RideCtaButton", ZwiftOrange,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-264f, -28f), new Vector2(-24f, 28f),
                "ROULER   ▶", 21, out Text rideLbl);
            ProUiThemeKit.AddDropShadow(rideBtn.gameObject, 0.50f, -4f);
            ProUiThemeKit.AddTextLegibilityShadow(rideLbl);
            rideBtn.onClick.AddListener(OnStartRideClicked);
        }

        private GameObject BuildRoutesTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "RoutesTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "CHOISIS TON PARCOURS (MAP-TO-3D GPX & MES PARCOURS)",
                "Routes GPX incluses + tes parcours créés sur la Carte 2D ou importés (.gpx / .fit) avec chargement hors-ligne < 0.3 s");

            _routeCardBgs = new Image[RouteTitles.Length];
            for (int i = 0; i < RouteTitles.Length; i++)
            {
                int idx = i;
                float topY = -74f - i * 74f;
                GameObject card = CreatePanel(panel.transform, $"RouteCard_{i}", BgCard,
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, topY - 64f), new Vector2(0f, topY));
                _routeCardBgs[i] = card.GetComponent<Image>();

                Button cardBtn = card.AddComponent<Button>();
                cardBtn.targetGraphic = _routeCardBgs[i];
                cardBtn.onClick.AddListener(() => SelectRoute(idx));

                GameObject titleBox = CreatePanel(card.transform, "Title", Color.clear, new Vector2(0f, 0.48f), new Vector2(0.8f, 1f), new Vector2(18f, 0f), new Vector2(0f, -4f));
                CreateText(titleBox.transform, "T", RouteTitles[i], 17, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

                GameObject descBox = CreatePanel(card.transform, "Desc", Color.clear, new Vector2(0f, 0f), new Vector2(0.8f, 0.50f), new Vector2(18f, 4f), new Vector2(0f, 0f));
                CreateText(descBox.transform, "D", RouteDetails[i], 13, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);

                GameObject badge = CreatePanel(card.transform, "Badge", AccentBlue, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-115f, -15f), new Vector2(-16f, 15f));
                CreateText(badge.transform, "B", "GPX 3D", 12, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            }

            // Custom 2D / GPX / FIT Routes Library ("MES PARCOURS")
            GameObject customBox = CreatePanel(panel.transform, "MyCustomRoutesBox", new Color(0.08f, 0.11f, 0.17f, 0.96f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -536f), new Vector2(0f, -304f));

            GameObject cHdr = CreatePanel(customBox.transform, "Hdr", Color.clear,
                new Vector2(0f, 1f), new Vector2(0.54f, 1f), new Vector2(14f, -36f), new Vector2(0f, -6f));
            CreateText(cHdr.transform, "T", "MES PARCOURS PERSONNALISÉS (CARTE 2D / GPX / FIT) :", 13, FontStyle.Bold, ZwiftOrange, TextAnchor.MiddleLeft);

            Button openMapBtn = CreateButton(customBox.transform, "OpenMapCreatorQuickBtn", ZwiftOrange,
                new Vector2(0.55f, 1f), new Vector2(0.77f, 1f), new Vector2(0f, -36f), new Vector2(0f, -6f),
                "+ TRACER SUR CARTE 2D", 11, out _);
            openMapBtn.onClick.AddListener(() => SelectTab(ZwiftMenuTab.MapCreator));

            Button importQuickBtn = CreateButton(customBox.transform, "ImportGpxQuickBtn", AccentGreen,
                new Vector2(0.785f, 1f), new Vector2(0.985f, 1f), new Vector2(0f, -36f), new Vector2(0f, -6f),
                "IMPORTER .GPX / .FIT", 11, out _);
            importQuickBtn.onClick.AddListener(() => _routeCreator2D?.OnImportGpxFitClicked());

            GameObject emptyBox = CreatePanel(customBox.transform, "EmptyCustom", Color.clear,
                new Vector2(0f, 0.15f), new Vector2(1f, 0.80f), new Vector2(16f, 0f), new Vector2(-16f, 0f));
            _customRoutesEmptyText = CreateText(emptyBox.transform, "T",
                "Aucun parcours personnalisé enregistré.\nClique sur + TRACER SUR CARTE 2D (ou touche K) pour dessiner ta route en France/monde et la générer en 3D !",
                13, FontStyle.Normal, MutedText, TextAnchor.MiddleCenter);

            _customRouteRowObjs = new GameObject[MaxCustomRouteRows];
            _customRouteRowLabels = new Text[MaxCustomRouteRows];
            _customRouteEntryIds = new string[MaxCustomRouteRows];

            for (int i = 0; i < MaxCustomRouteRows; i++)
            {
                int rowIdx = i;
                float topY = -44f - i * 44f;
                GameObject row = CreatePanel(customBox.transform, $"CustomRouteRow_{i}", BgCard,
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, topY - 38f), new Vector2(-12f, topY));
                _customRouteRowObjs[i] = row;

                GameObject lblBox = CreatePanel(row.transform, "Lbl", Color.clear,
                    new Vector2(0f, 0f), new Vector2(0.78f, 1f), new Vector2(12f, 0f), Vector2.zero);
                _customRouteRowLabels[i] = CreateText(lblBox.transform, "T", "", 13, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

                Button rideCustomBtn = CreateButton(row.transform, "RideCustomBtn", AccentGreen,
                    new Vector2(0.80f, 0.12f), new Vector2(0.99f, 0.88f), Vector2.zero, Vector2.zero,
                    "ROULER ▶", 12, out _);
                rideCustomBtn.onClick.AddListener(() => OnRideSavedCustomRouteClicked(rowIdx));

                row.SetActive(false);
            }

            RefreshCustomRoutesSection();
            return panel;
        }

        private async void OnRideSavedCustomRouteClicked(int rowIdx)
        {
            if (_controller == null || _customRouteEntryIds == null || rowIdx < 0 || rowIdx >= _customRouteEntryIds.Length) return;
            string entryId = _customRouteEntryIds[rowIdx];
            if (string.IsNullOrEmpty(entryId)) return;

            bool loaded = await _controller.LoadSavedCustomRouteAsync(entryId);
            if (loaded)
            {
                _isUsingCustomRoute = true;
                SetMenuVisible(false);
            }
        }

        private void RefreshCustomRoutesSection()
        {
            if (_controller == null || _controller.CustomRoutes == null || _customRouteRowObjs == null) return;
            IReadOnlyList<SavedCustomRouteEntry> entries = _controller.CustomRoutes.Entries;
            int count = entries != null ? entries.Count : 0;
            if (_customRoutesEmptyText != null)
            {
                _customRoutesEmptyText.gameObject.SetActive(count == 0);
            }

            for (int i = 0; i < MaxCustomRouteRows; i++)
            {
                if (i < count)
                {
                    SavedCustomRouteEntry e = entries[i];
                    _customRouteEntryIds[i] = e.Id;
                    _customRouteRowLabels[i].text =
                        $"{e.Name}   [{e.SourceKind}]   ·   {e.DistanceKm:F2} km   ·   D+ {e.ElevationGainMeters:F0} m   ·   Max {e.MaxGradePercent:F1} %";
                    _customRouteRowObjs[i].SetActive(true);
                }
                else
                {
                    _customRouteEntryIds[i] = string.Empty;
                    _customRouteRowObjs[i].SetActive(false);
                }
            }
        }

        private GameObject BuildPacersTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "PacersTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "REJOINDRE UN ROBOPACER 24/7", "Reste dans la bulle [-10 m, +20 m] pour monter le multiplicateur d'XP jusqu'à x2.5");

            _pacerCardBgs = new Image[PacerNames.Length];
            for (int i = 0; i < PacerNames.Length; i++)
            {
                int idx = i;
                int col = i % 2;
                int row = i / 2;
                float xMin = col == 0 ? 0f : 0.51f;
                float xMax = col == 0 ? 0.49f : 1f;
                float topY = -88f - row * 82f;

                GameObject card = CreatePanel(panel.transform, $"PacerCard_{i}", BgCard,
                    new Vector2(xMin, 1f), new Vector2(xMax, 1f), new Vector2(0f, topY - 68f), new Vector2(0f, topY));
                _pacerCardBgs[i] = card.GetComponent<Image>();

                Button btn = card.AddComponent<Button>();
                btn.targetGraphic = _pacerCardBgs[i];
                btn.onClick.AddListener(() => SelectPacer(idx));

                GameObject txtBox = CreatePanel(card.transform, "Label", Color.clear, Vector2.zero, Vector2.one, new Vector2(18f, 0f), new Vector2(-18f, 0f));
                CreateText(txtBox.transform, "T", PacerNames[i], 16, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);
            }

            return panel;
        }

        private GameObject BuildWorkoutsTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "WorkoutsTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "WORKOUTS & TESTS FTP (MODE ERG)", "Pilotage automatique du home-trainer selon ta FTP profil + biais live ±10 %");

            _workoutCardBgs = new Image[WorkoutNames.Length];
            for (int i = 0; i < WorkoutNames.Length; i++)
            {
                int idx = i;
                float topY = -88f - i * 94f;
                GameObject card = CreatePanel(panel.transform, $"WorkoutCard_{i}", BgCard,
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, topY - 80f), new Vector2(0f, topY));
                _workoutCardBgs[i] = card.GetComponent<Image>();

                Button btn = card.AddComponent<Button>();
                btn.targetGraphic = _workoutCardBgs[i];
                btn.onClick.AddListener(() => SelectWorkout(idx));

                GameObject tBox = CreatePanel(card.transform, "T", Color.clear, new Vector2(0f, 0.5f), new Vector2(1f, 1f), new Vector2(20f, 0f), new Vector2(-20f, -4f));
                CreateText(tBox.transform, "L", WorkoutNames[i], 18, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

                GameObject dBox = CreatePanel(card.transform, "D", Color.clear, new Vector2(0f, 0f), new Vector2(1f, 0.5f), new Vector2(20f, 6f), new Vector2(-20f, 0f));
                CreateText(dBox.transform, "L", WorkoutDetails[i], 14, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);
            }

            return panel;
        }

        private GameObject BuildSensorsTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "SensorsTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "CONNEXION APPAREILS BLUETOOTH (GEOID VE200 / FTMS / HRS)",
                "Allume ton home-trainer puis clique sur SCANNER BLUETOOTH — ou active le Mode Simulateur pour tester sans vélo");

            GameObject actionBar = CreatePanel(panel.transform, "BleActionBar", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -138f), new Vector2(0f, -76f));

            GameObject radioBox = CreatePanel(actionBar.transform, "RadioStatus", Color.clear,
                new Vector2(0f, 0f), new Vector2(0.42f, 1f), new Vector2(16f, 0f), Vector2.zero);
            _bleRadioStatusText = CreateText(radioBox.transform, "T", "Bluetooth macOS : Vérification...", 14, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            Button scanBtn = CreateButton(actionBar.transform, "ScanBleBtn", AccentBlue,
                new Vector2(0.43f, 0.16f), new Vector2(0.68f, 0.84f), Vector2.zero, Vector2.zero,
                "SCANNER BLUETOOTH", 14, out _bleScanBtnText);
            scanBtn.onClick.AddListener(OnScanBleClicked);

            Button simBtn = CreateButton(actionBar.transform, "SimModeBtn", BgCardSelected,
                new Vector2(0.70f, 0.16f), new Vector2(0.98f, 0.84f), Vector2.zero, Vector2.zero,
                "MODE SIMULATEUR : OFF", 13, out _simModeBtnText);
            _simModeBtnImg = simBtn.GetComponent<Image>();
            simBtn.onClick.AddListener(OnToggleSimulatorModeClicked);

            _slotTrainerStatusText = CreateSensorSlotCard(panel.transform, "HOME-TRAINER (FTMS / Geoid VE200)", SensorSlot.SmartTrainer, 0f, 0.49f, -148f, -214f);
            _slotPowerStatusText = CreateSensorSlotCard(panel.transform, "CAPTEUR PUISSANCE (CPS)", SensorSlot.PowerMeter, 0.51f, 1f, -148f, -214f);
            _slotHrStatusText = CreateSensorSlotCard(panel.transform, "FRÉQUENCE CARDIAQUE (HRS)", SensorSlot.HeartRate, 0f, 0.49f, -222f, -288f);
            _slotCadenceStatusText = CreateSensorSlotCard(panel.transform, "CADENCE / VITESSE (CSC)", SensorSlot.Cadence, 0.51f, 1f, -222f, -288f);

            GameObject listPanel = CreatePanel(panel.transform, "DiscoveredDevicesPanel", new Color(0.08f, 0.11f, 0.17f, 0.96f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -492f), new Vector2(0f, -298f));

            GameObject listHdr = CreatePanel(listPanel.transform, "Hdr", Color.clear,
                new Vector2(0f, 1f), new Vector2(0.7f, 1f), new Vector2(14f, -30f), new Vector2(0f, -4f));
            CreateText(listHdr.transform, "T", "APPAREILS BLUETOOTH DÉTECTÉS (clique sur CONNECTER) :", 13, FontStyle.Bold, AccentBlue, TextAnchor.MiddleLeft);

            Button pmBtn = CreateButton(listPanel.transform, "PowerMatchBtn", BgCardSelected,
                new Vector2(0.72f, 1f), new Vector2(0.98f, 1f), new Vector2(0f, -30f), new Vector2(0f, -4f),
                "POWER MATCH : OFF", 12, out _powerMatchBtnText);
            pmBtn.onClick.AddListener(() => _controller?.TogglePowerMatch());

            GameObject emptyHintObj = CreatePanel(listPanel.transform, "EmptyHint", Color.clear,
                new Vector2(0f, 0.2f), new Vector2(1f, 0.8f), new Vector2(16f, 0f), new Vector2(-16f, 0f));
            _discoveredEmptyHintText = CreateText(emptyHintObj.transform, "T",
                "Aucun appareil détecté pour l'instant.\n1. Réveille ton Geoid VE200 (fais tourner les pédales 2 sec)  2. Clique sur SCANNER BLUETOOTH.",
                14, FontStyle.Normal, MutedText, TextAnchor.MiddleCenter);

            _discoveredRowObjs = new GameObject[MaxDiscoveredRows];
            _discoveredRowLabels = new Text[MaxDiscoveredRows];
            _discoveredRowDevices = new BleDeviceInfo[MaxDiscoveredRows];
            for (int i = 0; i < MaxDiscoveredRows; i++)
            {
                int rowIdx = i;
                float topY = -36f - i * 31f;
                GameObject row = CreatePanel(listPanel.transform, $"BleRow_{i}", BgCard,
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, topY - 27f), new Vector2(-12f, topY));
                _discoveredRowObjs[i] = row;

                GameObject lblBox = CreatePanel(row.transform, "Lbl", Color.clear,
                    new Vector2(0f, 0f), new Vector2(0.78f, 1f), new Vector2(10f, 0f), Vector2.zero);
                _discoveredRowLabels[i] = CreateText(lblBox.transform, "T", "", 13, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

                Button connectBtn = CreateButton(row.transform, "ConnectBtn", AccentGreen,
                    new Vector2(0.80f, 0.1f), new Vector2(0.99f, 0.9f), Vector2.zero, Vector2.zero,
                    "CONNECTER", 12, out _);
                connectBtn.onClick.AddListener(() =>
                {
                    if (_controller != null && !string.IsNullOrEmpty(_discoveredRowDevices[rowIdx].DeviceId))
                    {
                        _controller.ConnectDiscoveredDevice(_discoveredRowDevices[rowIdx]);
                        RefreshSensorsTab();
                    }
                });

                row.SetActive(false);
            }

            _simControlsRow = CreatePanel(panel.transform, "SimControlsRow", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -544f), new Vector2(0f, -500f));
            GameObject simTxtBox = CreatePanel(_simControlsRow.transform, "SimTxt", Color.clear,
                new Vector2(0f, 0f), new Vector2(0.55f, 1f), new Vector2(14f, 0f), Vector2.zero);
            _simPowerReadoutText = CreateText(simTxtBox.transform, "T", "Simulateur actif : 250 W", 14, FontStyle.Bold, ZwiftOrange, TextAnchor.MiddleLeft);

            Button mBtn = CreateButton(_simControlsRow.transform, "MinusW", BgCardSelected,
                new Vector2(0.58f, 0.14f), new Vector2(0.76f, 0.86f), Vector2.zero, Vector2.zero, "- 25 W", 13, out _);
            mBtn.onClick.AddListener(() => _controller?.AdjustMockPower(-25f));

            Button pBtn = CreateButton(_simControlsRow.transform, "PlusW", ZwiftOrange,
                new Vector2(0.78f, 0.14f), new Vector2(0.98f, 0.86f), Vector2.zero, Vector2.zero, "+ 25 W", 13, out _);
            pBtn.onClick.AddListener(() => _controller?.AdjustMockPower(25f));

            return panel;
        }

        private Text CreateSensorSlotCard(Transform parent, string title, SensorSlot slot, float xMin, float xMax, float topY, float bottomY)
        {
            GameObject card = CreatePanel(parent, $"Slot_{slot}", BgCard,
                new Vector2(xMin, 1f), new Vector2(xMax, 1f), new Vector2(0f, bottomY), new Vector2(0f, topY));

            GameObject titleBox = CreatePanel(card.transform, "T", Color.clear,
                new Vector2(0f, 0.50f), new Vector2(0.74f, 1f), new Vector2(12f, 0f), new Vector2(0f, -4f));
            CreateText(titleBox.transform, "L", title, 13, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            GameObject statusBox = CreatePanel(card.transform, "S", Color.clear,
                new Vector2(0f, 0.04f), new Vector2(0.74f, 0.50f), new Vector2(12f, 0f), Vector2.zero);
            Text statusTxt = CreateText(statusBox.transform, "L", "Non connecté", 13, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);

            Button discBtn = CreateButton(card.transform, "DiscBtn", new Color(0.28f, 0.14f, 0.16f, 1f),
                new Vector2(0.75f, 0.20f), new Vector2(0.98f, 0.80f), Vector2.zero, Vector2.zero,
                "DÉCO", 12, out _);
            discBtn.onClick.AddListener(() =>
            {
                _controller?.DisconnectSlot(slot);
                RefreshSensorsTab();
            });

            return statusTxt;
        }

        private GameObject BuildGarageTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "GarageTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "GARAGE VIRTUEL (IMPACT PHYSIQUE RÉEL)", "Chaque cadre et paire de roues modifie réellement la masse (kg) et le CdA dans la physique 60 Hz");

            GearItemDefinition[] items = BuiltInGearCatalog.CreateDefaultItems();
            int showCount = Mathf.Min(items.Length, 6);
            _garageItemActionTexts = new Text[showCount];

            for (int i = 0; i < showCount; i++)
            {
                GearItemDefinition item = items[i];
                int col = i % 2;
                int row = i / 2;
                float xMin = col == 0 ? 0f : 0.51f;
                float xMax = col == 0 ? 0.49f : 1f;
                float topY = -88f - row * 102f;

                GameObject card = CreatePanel(panel.transform, $"GearCard_{i}", BgCard,
                    new Vector2(xMin, 1f), new Vector2(xMax, 1f), new Vector2(0f, topY - 88f), new Vector2(0f, topY));

                GameObject nBox = CreatePanel(card.transform, "N", Color.clear, new Vector2(0f, 0.55f), new Vector2(0.72f, 1f), new Vector2(14f, 0f), new Vector2(0f, -4f));
                CreateText(nBox.transform, "L", item.Name, 15, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

                GameObject sBox = CreatePanel(card.transform, "S", Color.clear, new Vector2(0f, 0.05f), new Vector2(0.72f, 0.55f), new Vector2(14f, 0f), new Vector2(0f, 0f));
                CreateText(sBox.transform, "L", $"{item.MassKg:F1} kg · CdA {item.CdAM2:F3} · Niv {item.RequiredLevel}", 13, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);

                string itemId = item.Id;
                Button eqBtn = CreateButton(card.transform, $"Equip_{i}", AccentBlue,
                    new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-128f, -18f), new Vector2(-12f, 18f),
                    "ÉQUIPER", 13, out _garageItemActionTexts[i]);
                eqBtn.onClick.AddListener(() =>
                {
                    _controller?.EquipOrUnlockGear(itemId);
                    RefreshMenuLiveFields();
                });
            }

            // Live 3D Jersey & Bike Frame Customizer (updates local 3D cyclist avatar immediately!)
            GameObject styleCard = CreatePanel(panel.transform, "GarageStyleCard", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -542f), new Vector2(0f, -402f));
            GameObject styleHdr = CreatePanel(styleCard.transform, "Hdr", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -30f), new Vector2(-14f, -6f));
            CreateText(styleHdr.transform, "T", "PERSONNALISATION MAILLOT & CADRE (TEMPS RÉEL 3D)", 13, FontStyle.Bold, ZwiftOrange, TextAnchor.MiddleLeft);

            // Row 1: 6 WorldTour Jersey Colors
            GameObject jLbl = CreatePanel(styleCard.transform, "JLbl", Color.clear,
                new Vector2(0f, 1f), new Vector2(0.16f, 1f), new Vector2(14f, -76f), new Vector2(0f, -38f));
            CreateText(jLbl.transform, "T", "Maillot :", 12, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            string[] jerseyNames = { "ORANGE PRO", "JAUNE TOUR", "BLEU FR", "ROUGE KOM", "VERT SPRINT", "BLANC PRO" };
            string[] jerseyHexes = { "#FA6B14", "#F7CC1A", "#1C8FF0", "#DB2933", "#1AAD5C", "#EBEDF2" };
            Color[] jerseyCols =
            {
                new Color(0.98f, 0.42f, 0.08f, 1f),
                new Color(0.97f, 0.80f, 0.10f, 1f),
                new Color(0.11f, 0.56f, 0.94f, 1f),
                new Color(0.86f, 0.16f, 0.20f, 1f),
                new Color(0.10f, 0.68f, 0.36f, 1f),
                new Color(0.84f, 0.86f, 0.90f, 1f)
            };
            for (int j = 0; j < jerseyCols.Length; j++)
            {
                float x0 = 0.17f + j * 0.136f;
                float x1 = x0 + 0.128f;
                Color jCol = jerseyCols[j];
                string jHex = jerseyHexes[j];
                Button jb = CreatePillButton(styleCard.transform, $"JerseyCol_{j}", jCol,
                    new Vector2(x0, 1f), new Vector2(x1, 1f), new Vector2(0f, -74f), new Vector2(0f, -40f),
                    jerseyNames[j], 10, out _);
                jb.onClick.AddListener(() =>
                {
                    _garageJerseyColor = jCol;
                    _garageJerseyHex = jHex;
                    _controller?.ApplyLocalRiderCustomization(_garageJerseyColor, _garageJerseyHex, _garageFrameColor);
                });
            }

            // Row 2: 5 Pro Bike Frame Colors
            GameObject fLbl = CreatePanel(styleCard.transform, "FLbl", Color.clear,
                new Vector2(0f, 1f), new Vector2(0.16f, 1f), new Vector2(14f, -124f), new Vector2(0f, -86f));
            CreateText(fLbl.transform, "T", "Cadre 3D :", 12, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            string[] frameNames = { "CARBONE STEALTH", "ROUGE COURSE", "OR TOUR", "BLANC PERLE", "BLEU AÉRO" };
            Color[] frameCols =
            {
                new Color(0.14f, 0.16f, 0.21f, 1f),
                new Color(0.82f, 0.14f, 0.18f, 1f),
                new Color(0.88f, 0.70f, 0.16f, 1f),
                new Color(0.85f, 0.87f, 0.90f, 1f),
                new Color(0.12f, 0.44f, 0.82f, 1f)
            };
            for (int f = 0; f < frameCols.Length; f++)
            {
                float x0 = 0.17f + f * 0.163f;
                float x1 = x0 + 0.154f;
                Color fCol = frameCols[f];
                Button fb = CreatePillButton(styleCard.transform, $"FrameCol_{f}", fCol,
                    new Vector2(x0, 1f), new Vector2(x1, 1f), new Vector2(0f, -122f), new Vector2(0f, -88f),
                    frameNames[f], 10, out _);
                fb.onClick.AddListener(() =>
                {
                    _garageFrameColor = fCol;
                    _controller?.ApplyLocalRiderCustomization(_garageJerseyColor, _garageJerseyHex, _garageFrameColor);
                });
            }

            return panel;
        }

        private GameObject BuildMultiplayerTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "MultiplayerTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "REJOINDRE UNE PARTIE MULTIJOUEUR (SERVEUR RUST)",
                "Connecte-toi au serveur local (127.0.0.1) ou à l'IP Wi-Fi / Internet d'un ami — ton poids et ta taille du profil sont envoyés au serveur");

            GameObject formCard = CreatePanel(panel.transform, "MpFormCard", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -310f), new Vector2(0f, -82f));

            _mpNameInput = CreateLabeledInput(formCard.transform, "Pseudo Cycliste :", "Ilyas", 0f, 0.48f, -18f, -74f);
            _mpHostInput = CreateLabeledInput(formCard.transform, "Adresse IP Serveur :", "127.0.0.1", 0.52f, 1f, -18f, -74f);
            _mpTcpPortInput = CreateLabeledInput(formCard.transform, "Port TCP (Handshake) :", "7778", 0f, 0.48f, -86f, -142f);
            _mpUdpPortInput = CreateLabeledInput(formCard.transform, "Port UDP (Temps réel 5Hz) :", "7777", 0.52f, 1f, -86f, -142f);

            Button joinBtn = CreateButton(formCard.transform, "JoinMpBtn", AccentGreen,
                new Vector2(0.02f, 0f), new Vector2(0.44f, 0f), new Vector2(0f, 18f), new Vector2(0f, 64f),
                "REJOINDRE LA PARTIE  ▶", 16, out _);
            joinBtn.onClick.AddListener(OnJoinMultiplayerClicked);

            Button localPresetBtn = CreateButton(formCard.transform, "LocalPresetBtn", AccentBlue,
                new Vector2(0.46f, 0f), new Vector2(0.72f, 0f), new Vector2(0f, 18f), new Vector2(0f, 64f),
                "SERVEUR LOCAL", 14, out _);
            localPresetBtn.onClick.AddListener(() =>
            {
                if (_mpHostInput != null) _mpHostInput.text = "127.0.0.1";
                if (_mpTcpPortInput != null) _mpTcpPortInput.text = "7778";
                if (_mpUdpPortInput != null) _mpUdpPortInput.text = "7777";
            });

            Button leaveBtn = CreateButton(formCard.transform, "LeaveMpBtn", AccentRed,
                new Vector2(0.74f, 0f), new Vector2(0.98f, 0f), new Vector2(0f, 18f), new Vector2(0f, 64f),
                "QUITTER (SOLO)", 14, out _);
            leaveBtn.onClick.AddListener(() =>
            {
                _controller?.DisconnectMultiplayer();
                RefreshMultiplayerStatus();
            });

            GameObject statusCard = CreatePanel(panel.transform, "MpStatusCard", new Color(0.08f, 0.11f, 0.17f, 0.96f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -490f), new Vector2(0f, -324f));

            GameObject stBox = CreatePanel(statusCard.transform, "StatusBox", Color.clear,
                new Vector2(0f, 0.62f), new Vector2(1f, 1f), new Vector2(18f, 0f), new Vector2(-18f, -8f));
            _mpStatusText = CreateText(stBox.transform, "T", "Statut : Mode Solo (non connecté au serveur)", 16, FontStyle.Bold, ZwiftOrange, TextAnchor.MiddleLeft);

            GameObject helpBox = CreatePanel(statusCard.transform, "HelpBox", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 0.62f), new Vector2(18f, 10f), new Vector2(-18f, 0f));
            CreateText(helpBox.transform, "T",
                "Comment jouer à plusieurs :\n" +
                "1. L'hôte lance ./start_velo.sh (serveur Rust TCP 7778 & UDP 7777 + 6 RoboPacers live).\n" +
                "2. Sur ce Mac : laisse 127.0.0.1 et clique sur REJOINDRE LA PARTIE.\n" +
                "3. Un ami sur le même Wi-Fi entre ton IP locale et clique sur REJOINDRE LA PARTIE !",
                13, FontStyle.Normal, MutedText, TextAnchor.UpperLeft);

            return panel;
        }

        // =====================================================================
        // SPRINT A — TAB 6: PROFIL CYCLISTE COMPLET (SAUVEGARDÉ EN JSON)
        // =====================================================================

        private GameObject BuildProfileTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "ProfileTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "PROFIL CYCLISTE & RÉGLAGES PHYSIOLOGIQUES",
                "Sauvegardé dans velo_profile.json · Pilote directement la physique 60 Hz (poids, CdA), les zones Z1–Z7, les Workouts et ton Geoid VE200");

            // Left Card: Editable Profile Form (0% -> 59%)
            GameObject leftCard = CreatePanel(panel.transform, "ProfileFormCard", BgCard,
                new Vector2(0f, 1f), new Vector2(0.59f, 1f), new Vector2(0f, -540f), new Vector2(0f, -76f));

            _profNameInput = CreateLabeledInput(leftCard.transform, "Pseudo :", "Ilyas", 0f, 0.64f, -12f, -66f);
            _profCountryInput = CreateLabeledInput(leftCard.transform, "Pays (FR/BE/CH) :", "FR", 0.66f, 1f, -12f, -66f);

            // Weight + Quick +/- 0.5 kg
            _profWeightInput = CreateLabeledInput(leftCard.transform, "Poids (kg) [35–160] :", "74.0", 0f, 0.34f, -74f, -128f);
            Button wMinus = CreateButton(leftCard.transform, "WMinus", BgCardSelected,
                new Vector2(0.35f, 1f), new Vector2(0.42f, 1f), new Vector2(0f, -128f), new Vector2(0f, -98f), "-0.5", 11, out _);
            wMinus.onClick.AddListener(() => AdjustNumericField(_profWeightInput, -0.5f, 35f, 160f, "F1"));
            Button wPlus = CreateButton(leftCard.transform, "WPlus", BgCardSelected,
                new Vector2(0.43f, 1f), new Vector2(0.50f, 1f), new Vector2(0f, -128f), new Vector2(0f, -98f), "+0.5", 11, out _);
            wPlus.onClick.AddListener(() => AdjustNumericField(_profWeightInput, 0.5f, 35f, 160f, "F1"));

            // Height + Quick +/- 1 cm
            _profHeightInput = CreateLabeledInput(leftCard.transform, "Taille (cm) [130–220] :", "178", 0.51f, 0.84f, -74f, -128f);
            Button hMinus = CreateButton(leftCard.transform, "HMinus", BgCardSelected,
                new Vector2(0.85f, 1f), new Vector2(0.91f, 1f), new Vector2(0f, -128f), new Vector2(0f, -98f), "-1", 11, out _);
            hMinus.onClick.AddListener(() => AdjustNumericField(_profHeightInput, -1f, 130f, 220f, "F0"));
            Button hPlus = CreateButton(leftCard.transform, "HPlus", BgCardSelected,
                new Vector2(0.92f, 1f), new Vector2(0.98f, 1f), new Vector2(0f, -128f), new Vector2(0f, -98f), "+1", 11, out _);
            hPlus.onClick.AddListener(() => AdjustNumericField(_profHeightInput, 1f, 130f, 220f, "F0"));

            // FTP + Quick +/- 5 W
            _profFtpInput = CreateLabeledInput(leftCard.transform, "FTP (Watts) [60–600] :", "260", 0f, 0.34f, -138f, -192f);
            Button ftpMinus = CreateButton(leftCard.transform, "FtpMinus", BgCardSelected,
                new Vector2(0.35f, 1f), new Vector2(0.42f, 1f), new Vector2(0f, -192f), new Vector2(0f, -162f), "-5", 11, out _);
            ftpMinus.onClick.AddListener(() => AdjustNumericField(_profFtpInput, -5f, 60f, 600f, "F0"));
            Button ftpPlus = CreateButton(leftCard.transform, "FtpPlus", BgCardSelected,
                new Vector2(0.43f, 1f), new Vector2(0.50f, 1f), new Vector2(0f, -192f), new Vector2(0f, -162f), "+5", 11, out _);
            ftpPlus.onClick.AddListener(() => AdjustNumericField(_profFtpInput, 5f, 60f, 600f, "F0"));

            // HR Max & HR Rest
            _profMaxHrInput = CreateLabeledInput(leftCard.transform, "FC Max (bpm) :", "188", 0.51f, 0.75f, -138f, -192f);
            _profRestHrInput = CreateLabeledInput(leftCard.transform, "FC Repos :", "52", 0.76f, 1f, -138f, -192f);

            // Trainer Difficulty Presets (0% - 100%)
            GameObject diffLblBox = CreatePanel(leftCard.transform, "DiffLbl", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -228f), new Vector2(-14f, -202f));
            _profTrainerDiffLabel = CreateText(diffLblBox.transform, "T", "Difficulté Home-Trainer (Geoid VE200) : 100 % (pentes réelles)", 13, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            float[] diffPresets = { 0.0f, 0.25f, 0.50f, 0.75f, 1.00f };
            string[] diffNames = { "0 %", "25 %", "50 %", "75 %", "100 %" };
            _profDiffPresetImgs = new Image[diffPresets.Length];
            for (int i = 0; i < diffPresets.Length; i++)
            {
                float presetVal = diffPresets[i];
                float x0 = 0.02f + i * 0.192f;
                float x1 = x0 + 0.175f;
                Button db = CreateButton(leftCard.transform, $"Diff_{i}", BgCardSelected,
                    new Vector2(x0, 1f), new Vector2(x1, 1f), new Vector2(0f, -264f), new Vector2(0f, -232f),
                    diffNames[i], 13, out _);
                _profDiffPresetImgs[i] = db.GetComponent<Image>();
                db.onClick.AddListener(() =>
                {
                    _editingTrainerDifficulty = presetVal;
                    RefreshProfilePreview();
                });
            }

            // Units & Power Smoothing Toggles
            Button unitsBtn = CreateButton(leftCard.transform, "UnitsToggleBtn", BgCardSelected,
                new Vector2(0.02f, 1f), new Vector2(0.49f, 1f), new Vector2(0f, -314f), new Vector2(0f, -276f),
                "UNITÉS : MÉTRIQUE (km/h · m)", 12, out _profUnitsBtnText);
            unitsBtn.onClick.AddListener(() =>
            {
                _editingUnits = _editingUnits == UnitSystem.Metric ? UnitSystem.Imperial : UnitSystem.Metric;
                RefreshProfilePreview();
            });

            Button smoothBtn = CreateButton(leftCard.transform, "SmoothToggleBtn", BgCardSelected,
                new Vector2(0.51f, 1f), new Vector2(0.98f, 1f), new Vector2(0f, -314f), new Vector2(0f, -276f),
                "LISSAGE PUISSANCE : 3 sec", 12, out _profSmoothingBtnText);
            smoothBtn.onClick.AddListener(() =>
            {
                _editingSmoothing = _editingSmoothing == PowerSmoothingMode.Instant1s
                    ? PowerSmoothingMode.ThreeSeconds
                    : (_editingSmoothing == PowerSmoothingMode.ThreeSeconds ? PowerSmoothingMode.TenSeconds : PowerSmoothingMode.Instant1s);
                RefreshProfilePreview();
            });

            // Save CTA + Feedback
            Button saveBtn = CreateButton(leftCard.transform, "SaveProfileBtn", AccentGreen,
                new Vector2(0.02f, 1f), new Vector2(0.98f, 1f), new Vector2(0f, -374f), new Vector2(0f, -328f),
                "ENREGISTRER & APPLIQUER À LA PHYSIQUE 60 Hz  ✓", 15, out _);
            saveBtn.onClick.AddListener(OnSaveProfileClicked);

            GameObject saveStBox = CreatePanel(leftCard.transform, "SaveStatus", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -454f), new Vector2(-14f, -382f));
            _profSaveStatusText = CreateText(saveStBox.transform, "T",
                "Astuce : modifie ton poids ou ta FTP puis clique sur ENREGISTRER. L'impact est immédiat dans la physique, le HUD et tes Workouts ERG.",
                13, FontStyle.Normal, MutedText, TextAnchor.UpperLeft);

            // Right Card: Live Physiological Summary + 7 Coggan Zones (61% -> 100%)
            GameObject rightCard = CreatePanel(panel.transform, "ProfilePreviewCard", new Color(0.08f, 0.11f, 0.17f, 0.96f),
                new Vector2(0.61f, 1f), new Vector2(1f, 1f), new Vector2(0f, -540f), new Vector2(0f, -76f));

            GameObject topMetricBox = CreatePanel(rightCard.transform, "LiveMetrics", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -124f), new Vector2(-12f, -12f));
            GameObject topMetricTxt = CreatePanel(topMetricBox.transform, "Txt", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(12f, 8f), new Vector2(-12f, -8f));
            _profLiveMetricsText = CreateText(topMetricTxt.transform, "T", "", 13, FontStyle.Bold, Color.white, TextAnchor.UpperLeft);

            GameObject zonesBox = CreatePanel(rightCard.transform, "ZonesBox", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(14f, 12f), new Vector2(-14f, -134f));
            _profZonesTableText = CreateText(zonesBox.transform, "T", "", 13, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            return panel;
        }

        // =====================================================================
        // SPRINT B — TAB 7: HISTORIQUE & FORME PMC (CTL / ATL / TSB)
        // =====================================================================

        private GameObject BuildHistoryTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "HistoryTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateHeader(panel.transform, "HISTORIQUE DES SORTIES, RECORDS POWER CURVE & FORME (PMC)",
                "Suivi de charge Coggan sur 90 jours : Fitness (CTL 42 j), Fatigue (ATL 7 j) et Forme (TSB = CTL - ATL)");

            // KPI Summary Bar
            GameObject kpiBar = CreatePanel(panel.transform, "HistKpiBar", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -132f), new Vector2(0f, -76f));
            GameObject kpiTxt = CreatePanel(kpiBar.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(14f, 4f), new Vector2(-14f, -4f));
            _histKpiText = CreateText(kpiTxt.transform, "L", "Chargement historique...", 14, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            // Left: 90-day PMC Chart
            GameObject pmcCard = CreatePanel(panel.transform, "PmcCard", BgCard,
                new Vector2(0f, 1f), new Vector2(0.58f, 1f), new Vector2(0f, -338f), new Vector2(0f, -142f));
            GameObject pmcHdr = CreatePanel(pmcCard.transform, "Hdr", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -26f), new Vector2(-12f, -4f));
            CreateText(pmcHdr.transform, "T", "COURBE PMC (90 JOURS) — Bleu: CTL Fitness · Orange: ATL Fatigue · Vert/Rouge: TSB Forme", 11, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            GameObject pmcImgObj = CreatePanel(pmcCard.transform, "PmcRawImg", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(10f, 10f), new Vector2(-10f, -30f));
            _histPmcImage = pmcImgObj.AddComponent<RawImage>();
            _histPmcImage.texture = _pmcChartRenderer.Texture;

            // Right: All-Time Power Curve PRs
            GameObject prCard = CreatePanel(panel.transform, "PrCard", BgCard,
                new Vector2(0.60f, 1f), new Vector2(1f, 1f), new Vector2(0f, -338f), new Vector2(0f, -142f));
            GameObject prTxt = CreatePanel(prCard.transform, "Txt", Color.clear, Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f));
            _histPrTableText = CreateText(prTxt.transform, "L", "", 13, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            // Bottom: Recent Rides List
            GameObject listCard = CreatePanel(panel.transform, "RecentRidesCard", new Color(0.08f, 0.11f, 0.17f, 0.96f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -540f), new Vector2(0f, -348f));
            GameObject listTxt = CreatePanel(listCard.transform, "Txt", Color.clear, Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f));
            _histRidesListText = CreateText(listTxt.transform, "L", "", 13, FontStyle.Normal, MutedText, TextAnchor.UpperLeft);

            return panel;
        }

        // =====================================================================
        // SPRINT B — PRO IN-RIDE HUD (POWER PRO, DRAFTING, 3 KM ELEV, GRAPH, SEGMENTS, WORKOUT)
        // =====================================================================

        private void BuildInRideHud(Transform parent)
        {
            _inRideHudRoot = CreatePanel(parent, "InRideHudRoot", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);

            // 1. Top-Left Pro Power Card (Zwift/Wahoo glassmorphism: Giant 42px Watts, Zone pill, 3 structured KPI cols, Pro Stats)
            GameObject powerBox = CreatePanel(_inRideHudRoot.transform, "PowerBoxPro", BgHudPanel,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -172f), new Vector2(326f, -16f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(powerBox, 0.45f, -3f);

            GameObject zoneBarObj = CreatePanel(powerBox.transform, "ZoneBar", AccentBlue,
                new Vector2(0f, 0.08f), new Vector2(0f, 0.92f), new Vector2(6f, 0f), new Vector2(12f, 0f), ProSurfaceStyle.Pill);
            _hudZoneBar = zoneBarObj.GetComponent<Image>();

            // Giant live Power readout
            GameObject wHolder = CreatePanel(powerBox.transform, "Watts", Color.clear,
                new Vector2(0f, 0.56f), new Vector2(0.68f, 0.98f), new Vector2(22f, 0f), new Vector2(0f, -2f), ProSurfaceStyle.Flat);
            _hudWattsText = CreateText(wHolder.transform, "T", "0 W", 44, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);
            ProUiThemeKit.AddTextLegibilityShadow(_hudWattsText);

            // Coggan Zone Pill Badge (Z1..Z7)
            GameObject zPill = CreatePanel(powerBox.transform, "ZonePill", AccentBlue,
                new Vector2(0.69f, 0.72f), new Vector2(0.83f, 0.91f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Pill);
            _hudZonePillBg = zPill.GetComponent<Image>();
            _hudZonePillText = CreateText(zPill.transform, "T", "Z1", 11, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);

            // Clickable 1s / 3s / 10s Smoothing Pill
            Button smoothBtn = CreatePillButton(powerBox.transform, "HudSmoothBtn", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.845f, 0.72f), new Vector2(0.965f, 0.91f), Vector2.zero, Vector2.zero,
                "3s", 11, out _hudSmoothBadgeText);
            smoothBtn.onClick.AddListener(() =>
            {
                _controller?.CyclePowerSmoothingMode();
                RefreshInRideHud();
            });

            // 3 Structured KPI Columns: W/KG | CADENCE | CARDIO
            CreateHudKpiCell(powerBox.transform, "W/KG",    "0.00",   0.06f, 0.36f, 0.24f, 0.56f, Color.white, out _hudWkgValText);
            CreateHudKpiCell(powerBox.transform, "CADENCE", "0 RPM",  0.37f, 0.67f, 0.24f, 0.56f, AccentBlue,  out _hudRpmValText);
            CreateHudKpiCell(powerBox.transform, "CARDIO",  "-- BPM", 0.68f, 0.97f, 0.24f, 0.56f, AccentRed,   out _hudBpmValText);

            // Subtle hairline + Pro Analytics strip
            CreatePanel(powerBox.transform, "PowerDiv", ProUiThemeKit.HairlineDivider,
                new Vector2(0.06f, 0.22f), new Vector2(0.96f, 0.22f), Vector2.zero, new Vector2(0f, 1f), ProSurfaceStyle.Flat);
            GameObject proHolder = CreatePanel(powerBox.transform, "ProStats", Color.clear,
                new Vector2(0.06f, 0.02f), new Vector2(0.96f, 0.21f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            _hudProStatsText = CreateText(proHolder.transform, "T", "NP 0 W · MOY 0 W · IF 0.00 · TSS 0 · 0 kJ", 10, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            // 2. Real-Time Drafting Savings Pill (below Power Card)
            _hudDraftPill = CreatePanel(_inRideHudRoot.transform, "DraftPill", BgHudPanel,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -210f), new Vector2(326f, -178f), ProSurfaceStyle.Pill);
            GameObject draftFillObj = CreatePanel(_hudDraftPill.transform, "DraftFill", new Color(0.14f, 0.82f, 0.46f, 0.34f),
                new Vector2(0f, 0f), new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Pill);
            _hudDraftFill = draftFillObj.GetComponent<Image>();
            GameObject draftTxtBox = CreatePanel(_hudDraftPill.transform, "T", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(14f, 0f), new Vector2(-14f, 0f), ProSurfaceStyle.Flat);
            _hudDraftText = CreateText(draftTxtBox.transform, "L", "ASPIRATION : -0 W (0 %)", 12, FontStyle.Bold, AccentGreen, TextAnchor.MiddleLeft);
            _hudDraftPill.SetActive(false);

            // 3. Left-Side Workout ERG Timeline Panel (shown when Workout active)
            _hudWorkoutPanel = CreatePanel(_inRideHudRoot.transform, "WorkoutPanel", BgHudPanel,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -462f), new Vector2(316f, -222f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(_hudWorkoutPanel, 0.40f, -3f);
            GameObject wTitleBox = CreatePanel(_hudWorkoutPanel.transform, "WTitle", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -36f), new Vector2(-14f, -6f), ProSurfaceStyle.Flat);
            _hudWorkoutTitleText = CreateText(wTitleBox.transform, "T", "WORKOUT ERG", 13, FontStyle.Bold, ZwiftOrange, TextAnchor.MiddleLeft);

            GameObject wDetBox = CreatePanel(_hudWorkoutPanel.transform, "WDetails", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(14f, 44f), new Vector2(-14f, -38f), ProSurfaceStyle.Flat);
            _hudWorkoutDetailsText = CreateText(wDetBox.transform, "T", "", 12, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            Button wBiasM = CreatePillButton(_hudWorkoutPanel.transform, "WBiasM", BgCardSelected,
                new Vector2(0.04f, 0f), new Vector2(0.24f, 0f), new Vector2(0f, 10f), new Vector2(0f, 36f), "-1%", 11, out _);
            wBiasM.onClick.AddListener(() => _controller?.AdjustWorkoutBias(-1));

            Button wBiasP = CreatePillButton(_hudWorkoutPanel.transform, "WBiasP", BgCardSelected,
                new Vector2(0.26f, 0f), new Vector2(0.46f, 0f), new Vector2(0f, 10f), new Vector2(0f, 36f), "+1%", 11, out _);
            wBiasP.onClick.AddListener(() => _controller?.AdjustWorkoutBias(1));

            Button wPause = CreatePillButton(_hudWorkoutPanel.transform, "WPause", AccentBlue,
                new Vector2(0.48f, 0f), new Vector2(0.72f, 0f), new Vector2(0f, 10f), new Vector2(0f, 36f), "PAUSE", 11, out _hudWorkoutPauseBtnText);
            wPause.onClick.AddListener(() => _controller?.ToggleWorkoutPause());

            Button wSkip = CreatePillButton(_hudWorkoutPanel.transform, "WSkip", ZwiftOrange,
                new Vector2(0.74f, 0f), new Vector2(0.96f, 0f), new Vector2(0f, 10f), new Vector2(0f, 36f), "PASSER", 11, out _);
            wSkip.onClick.AddListener(() => _controller?.SkipWorkoutBlock());
            _hudWorkoutPanel.SetActive(false);

            // 4. Top-Center Pro GPS Telemetry Capsule (Speed | Distance | D+ | Chrono | Dynamic Slope Badge — zero overlap on 16:10!)
            GameObject centerPill = CreatePanel(_inRideHudRoot.transform, "CenterTelemetry", BgHudPanel,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-254f, -94f), new Vector2(254f, -16f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(centerPill, 0.45f, -3f);

            // Speed column (prominent 26px)
            GameObject spdBox = CreatePanel(centerPill.transform, "SpdBox", Color.clear,
                new Vector2(0.02f, 0.08f), new Vector2(0.25f, 0.92f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            GameObject spdTop = CreatePanel(spdBox.transform, "V", Color.clear, new Vector2(0f, 0.28f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            _hudSpeedValText = CreateText(spdTop.transform, "T", "0.0", 26, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            ProUiThemeKit.AddTextLegibilityShadow(_hudSpeedValText);
            GameObject spdBot = CreatePanel(spdBox.transform, "U", Color.clear, new Vector2(0f, 0f), new Vector2(1f, 0.30f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            _hudSpeedUnitText = CreateText(spdBot.transform, "T", "KM/H", 10, FontStyle.Bold, MutedText, TextAnchor.MiddleCenter);

            CreatePanel(centerPill.transform, "Div1", ProUiThemeKit.HairlineDivider, new Vector2(0.26f, 0.20f), new Vector2(0.26f, 0.80f), Vector2.zero, new Vector2(1f, 0f), ProSurfaceStyle.Flat);
            CreateHudKpiCell(centerPill.transform, "DISTANCE", "0.00 km", 0.27f, 0.45f, 0.10f, 0.90f, Color.white, out _hudDistValText, centerAlign: true);
            CreatePanel(centerPill.transform, "Div2", ProUiThemeKit.HairlineDivider, new Vector2(0.455f, 0.20f), new Vector2(0.455f, 0.80f), Vector2.zero, new Vector2(1f, 0f), ProSurfaceStyle.Flat);
            CreateHudKpiCell(centerPill.transform, "DÉNIVELÉ", "0 m",     0.46f, 0.62f, 0.10f, 0.90f, Color.white, out _hudElevValText, centerAlign: true);
            CreatePanel(centerPill.transform, "Div3", ProUiThemeKit.HairlineDivider, new Vector2(0.625f, 0.20f), new Vector2(0.625f, 0.80f), Vector2.zero, new Vector2(1f, 0f), ProSurfaceStyle.Flat);
            CreateHudKpiCell(centerPill.transform, "CHRONO",   "00:00",   0.63f, 0.78f, 0.10f, 0.90f, Color.white, out _hudTimeValText, centerAlign: true);

            // Dynamic 3D Slope Pill Badge (Color shifts with gradient!)
            GameObject grHolder = CreatePanel(centerPill.transform, "Grade", new Color(0.14f, 0.22f, 0.34f, 0.96f),
                new Vector2(0.79f, 0.14f), new Vector2(0.975f, 0.86f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Button);
            _hudGradeBadgeBg = grHolder.GetComponent<Image>();
            GameObject grLbl = CreatePanel(grHolder.transform, "Lbl", Color.clear, new Vector2(0f, 0.62f), new Vector2(1f, 0.96f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            CreateText(grLbl.transform, "T", "PENTE", 9, FontStyle.Bold, new Color(1f, 1f, 1f, 0.78f), TextAnchor.MiddleCenter);
            GameObject grVal = CreatePanel(grHolder.transform, "Val", Color.clear, new Vector2(0f, 0.04f), new Vector2(1f, 0.68f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            _hudGradeText = CreateText(grVal.transform, "T", "0.0%", 19, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            ProUiThemeKit.AddTextLegibilityShadow(_hudGradeText);

            // 5. Live Segment Chrono Banner (shown automatically inside Sprint / KOM)
            _hudSegmentBanner = CreatePanel(_inRideHudRoot.transform, "SegmentBanner", new Color(0.06f, 0.10f, 0.18f, 0.92f),
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-235f, -142f), new Vector2(235f, -100f), ProSurfaceStyle.Pill);
            GameObject segTxtBox = CreatePanel(_hudSegmentBanner.transform, "T", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(16f, 4f), new Vector2(-16f, -4f), ProSurfaceStyle.Flat);
            _hudSegmentText = CreateText(segTxtBox.transform, "L", "", 13, FontStyle.Bold, AccentGold, TextAnchor.MiddleCenter);
            _hudSegmentBanner.SetActive(false);

            // 6. Clean Top-Right Corner: Only 2 essential pills (FIN & .FIT + MENU) so sky & mountains stay unobstructed!
            Button menuBtn = CreatePillButton(_inRideHudRoot.transform, "MenuBtn", ZwiftOrange,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-118f, -54f), new Vector2(-18f, -16f),
                "MENU (ESC)", 11, out _);
            ProUiThemeKit.AddDropShadow(menuBtn.gameObject, 0.38f, -2f);
            menuBtn.onClick.AddListener(() => SetMenuVisible(true));

            Button finishBtn = CreatePillButton(_inRideHudRoot.transform, "HudFinishBtn", AccentGreen,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-236f, -54f), new Vector2(-126f, -16f),
                "FIN & .FIT (F)", 11, out _);
            ProUiThemeKit.AddDropShadow(finishBtn.gameObject, 0.38f, -2f);
            finishBtn.onClick.AddListener(OpenPostRideSummary);

            // 7. Right-Side 3 km Lookahead Elevation Profile (Glass Card)
            GameObject elevPanel = CreatePanel(_inRideHudRoot.transform, "ElevProfilePanel", BgHudPanel,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-296f, -184f), new Vector2(-18f, -64f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(elevPanel, 0.40f, -3f);
            GameObject elevHdr = CreatePanel(elevPanel.transform, "Hdr", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -24f), new Vector2(-12f, -4f), ProSurfaceStyle.Flat);
            _hudElevTitleText = CreateText(elevHdr.transform, "T", "PROFIL 3 KM · KOM / SPRINT", 10, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            GameObject elevImgObj = CreatePanel(elevPanel.transform, "ElevRawImg", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(10f, 10f), new Vector2(-10f, -26f), ProSurfaceStyle.Flat);
            _hudElevProfileImage = elevImgObj.AddComponent<RawImage>();
            _hudElevProfileImage.texture = _elevationProfileRenderer.Texture;

            // 8. Right-Side Nearby Riders Leaderboard (Glass Card)
            GameObject lbPanel = CreatePanel(_inRideHudRoot.transform, "NearbyRiders", BgHudPanel,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-296f, -412f), new Vector2(-18f, -194f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(lbPanel, 0.40f, -3f);
            GameObject lbTextBox = CreatePanel(lbPanel.transform, "LBText", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f), ProSurfaceStyle.Flat);
            _hudLeaderboardText = CreateText(lbTextBox.transform, "T", "PELOTON PROCHE\n...", 12, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            // 8b. Tactical Power-Up Action Pill (Aero / Feather / Draft / Sprint — click or SPACE)
            Button powerUpBtn = CreatePillButton(_inRideHudRoot.transform, "HudPowerUpBtn", ZwiftOrange,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-296f, -456f), new Vector2(-18f, -420f),
                "⚡ AÉRO (ESPACE)", 12, out _hudPowerUpBtnText);
            _hudPowerUpBtnBg = powerUpBtn.GetComponent<Image>();
            ProUiThemeKit.AddDropShadow(powerUpBtn.gameObject, 0.40f, -2f);
            powerUpBtn.onClick.AddListener(() => { _controller?.TryActivatePowerUp(); RefreshInRideHud(); });

            // 8c. Zero-GC 3D Floating Peloton Rider Nameplates Overlay
            _nameplateOverlay = _inRideHudRoot.AddComponent<PelotonNameplateOverlay>();
            _nameplateOverlay.Initialize(_inRideHudRoot.GetComponent<RectTransform>(), _font);
            _controller?.AttachNameplateOverlay(_nameplateOverlay);

            // 9. Bottom-Left Live Scrolling 3-Min Power & HR Graph + Status Strip (Glass Card)
            GameObject bottomContainer = CreatePanel(_inRideHudRoot.transform, "BottomGraphAndBanner", BgHudPanel,
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(18f, 16f), new Vector2(540f, 126f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(bottomContainer, 0.42f, -3f);

            GameObject pGraphObj = CreatePanel(bottomContainer.transform, "PowerHrRawImg", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(10f, 32f), new Vector2(-10f, -10f), ProSurfaceStyle.Flat);
            _hudPowerGraphImage = pGraphObj.AddComponent<RawImage>();
            _hudPowerGraphImage.texture = _powerHrGraphRenderer.Texture;

            GameObject bTxt = CreatePanel(bottomContainer.transform, "BTxt", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(12f, 4f), new Vector2(-12f, 28f), ProSurfaceStyle.Flat);
            _hudBannerText = CreateText(bTxt.transform, "T", "VELO", 11, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            // 10. Bottom-Right Sleek Action Dock (Compact Pills: Cam, Weather, Audio, Ride On, U-Turn, BLE, Theme)
            GameObject dock = CreatePanel(_inRideHudRoot.transform, "QuickActionDock", BgHudPanel,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-804f, 16f), new Vector2(-18f, 58f), ProSurfaceStyle.Pill);
            ProUiThemeKit.AddDropShadow(dock, 0.40f, -2f);

            Button camBtn = CreatePillButton(dock.transform, "HudCamBtn", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.010f, 0.14f), new Vector2(0.195f, 0.86f), Vector2.zero, Vector2.zero,
                "CAM 1 (C)", 10, out _hudCamBtnText);
            camBtn.onClick.AddListener(() => { _controller?.CycleCameraMode(); RefreshInRideHud(); });

            Button weatherBtn = CreatePillButton(dock.transform, "HudWeatherBtn", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.203f, 0.14f), new Vector2(0.388f, 0.86f), Vector2.zero, Vector2.zero,
                "SOLEIL (G)", 10, out _hudWeatherBtnText);
            weatherBtn.onClick.AddListener(() => { _controller?.CycleWeatherPreset(); RefreshInRideHud(); });

            Button audioBtn = CreatePillButton(dock.transform, "HudAudioBtn", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.396f, 0.14f), new Vector2(0.504f, 0.86f), Vector2.zero, Vector2.zero,
                "SON (V)", 10, out _hudAudioBtnText);
            audioBtn.onClick.AddListener(() => { _controller?.ToggleAudioMute(); RefreshInRideHud(); });

            Button rideOnBtn = CreatePillButton(dock.transform, "HudRideOnBtn", new Color(0.14f, 0.56f, 0.88f, 0.95f),
                new Vector2(0.512f, 0.14f), new Vector2(0.602f, 0.86f), Vector2.zero, Vector2.zero,
                "RIDE ON", 10, out _);
            rideOnBtn.onClick.AddListener(() => _controller?.SendRideOn());

            Button uturnBtn = CreatePillButton(dock.transform, "HudUTurnBtn", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.610f, 0.14f), new Vector2(0.674f, 0.86f), Vector2.zero, Vector2.zero,
                "↺ (U)", 10, out _);
            uturnBtn.onClick.AddListener(() => _controller?.TriggerUTurn());

            Button bleInGameBtn = CreatePillButton(dock.transform, "HudBleBtn", AccentBlue,
                new Vector2(0.682f, 0.14f), new Vector2(0.758f, 0.86f), Vector2.zero, Vector2.zero,
                "BLE (B)", 10, out _);
            bleInGameBtn.onClick.AddListener(OpenSensorsTab);

            Button worldModeBtn = CreatePillButton(dock.transform, "HudWorldModeBtn", new Color(0.16f, 0.52f, 0.42f, 0.95f),
                new Vector2(0.766f, 0.14f), new Vector2(0.916f, 0.86f), Vector2.zero, Vector2.zero,
                "3D: PROC (H)", 10, out _hudWorldModeBtnText);
            _hudWorldModeBtnBg = worldModeBtn.GetComponent<Image>();
            worldModeBtn.onClick.AddListener(() => { _controller?.ToggleWorldRenderMode(); RefreshInRideHud(); });

            Button themeBtn = CreatePillButton(dock.transform, "HudThemeBtn", BgCardSelected,
                new Vector2(0.924f, 0.14f), new Vector2(0.990f, 0.86f), Vector2.zero, Vector2.zero,
                "V2", 10, out _hudThemeBtnText);
            themeBtn.onClick.AddListener(OnToggleThemeClicked);

            // Compact Simulator Watts Controls (shown above Quick Action Dock only when Simulator Mode is ON)
            _hudSimWattsRow = CreatePanel(_inRideHudRoot.transform, "HudSimWattsRow", Color.clear,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-216f, 64f), new Vector2(-18f, 96f), ProSurfaceStyle.Flat);
            Button minusBtn = CreatePillButton(_hudSimWattsRow.transform, "HudMinusW", BgHudPanel,
                new Vector2(0f, 0f), new Vector2(0.48f, 1f), Vector2.zero, Vector2.zero, "- 25 W", 11, out _);
            minusBtn.onClick.AddListener(() => _controller?.AdjustMockPower(-25f));
            Button plusBtn = CreatePillButton(_hudSimWattsRow.transform, "HudPlusW", ZwiftOrange,
                new Vector2(0.52f, 0f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero, "+ 25 W", 11, out _);
            plusBtn.onClick.AddListener(() => _controller?.AdjustMockPower(25f));

            // Compact Google 3D Live Calibration Bar (shown only when Cesium Google 3D Hybrid Mode is ON!)
            _hudCesiumToolsRow = CreatePanel(_inRideHudRoot.transform, "HudCesiumToolsRow", BgHudPanel,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-748f, 64f), new Vector2(-228f, 96f), ProSurfaceStyle.Pill);
            GameObject cesStatusBox = CreatePanel(_hudCesiumToolsRow.transform, "CesStatus", Color.clear,
                new Vector2(0.02f, 0f), new Vector2(0.32f, 1f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            _hudCesiumStatusText = CreateText(cesStatusBox.transform, "T", "G3D · 0%", 10, FontStyle.Bold, AccentGreen, TextAnchor.MiddleLeft);
            Button solDownBtn = CreatePillButton(_hudCesiumToolsRow.transform, "SolDown", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.33f, 0.12f), new Vector2(0.45f, 0.88f), Vector2.zero, Vector2.zero, "SOL -2m", 9, out _);
            solDownBtn.onClick.AddListener(() => { _controller?.NudgeCesiumHeightOffset(-2.0f); RefreshInRideHud(); });
            Button solUpBtn = CreatePillButton(_hudCesiumToolsRow.transform, "SolUp", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.46f, 0.12f), new Vector2(0.58f, 0.88f), Vector2.zero, Vector2.zero, "SOL +2m", 9, out _);
            solUpBtn.onClick.AddListener(() => { _controller?.NudgeCesiumHeightOffset(2.0f); RefreshInRideHud(); });
            Button solAutoBtn = CreatePillButton(_hudCesiumToolsRow.transform, "SolAuto", AccentBlue,
                new Vector2(0.59f, 0.12f), new Vector2(0.69f, 0.88f), Vector2.zero, Vector2.zero, "AUTO", 9, out _);
            solAutoBtn.onClick.AddListener(() => { _controller?.RecalibrateCesiumGround(); RefreshInRideHud(); });
            Button qualBtn = CreatePillButton(_hudCesiumToolsRow.transform, "QualToggle", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.70f, 0.12f), new Vector2(0.83f, 0.88f), Vector2.zero, Vector2.zero, "ECO", 9, out _hudCesiumQualityBtnText);
            qualBtn.onClick.AddListener(() => { _controller?.ToggleCesiumHighDetail(); RefreshInRideHud(); });
            Button clipBtn = CreatePillButton(_hudCesiumToolsRow.transform, "ClipToggle", ProUiThemeKit.BgHudSubBox,
                new Vector2(0.84f, 0.12f), new Vector2(0.985f, 0.88f), Vector2.zero, Vector2.zero, "COUPE OFF", 9, out _hudCesiumClipBtnText);
            clipBtn.onClick.AddListener(() => { _controller?.ToggleCesiumCorridorClipping(); RefreshInRideHud(); });
            _hudCesiumToolsRow.SetActive(false);

            // 11. Floating Toast Banner (Ride On / U-Turn / RoboPacer Teleport / HoloReplay PR)
            _hudToastBanner = CreatePanel(_inRideHudRoot.transform, "RideToastBanner", new Color(0.08f, 0.24f, 0.16f, 0.94f),
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-240f, -190f), new Vector2(240f, -148f), ProSurfaceStyle.Pill);
            ProUiThemeKit.AddDropShadow(_hudToastBanner, 0.42f, -2f);
            GameObject toastTxtBox = CreatePanel(_hudToastBanner.transform, "T", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(16f, 4f), new Vector2(-16f, -4f), ProSurfaceStyle.Flat);
            _hudToastText = CreateText(toastTxtBox.transform, "L", "", 13, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            _hudToastBanner.SetActive(false);
        }

        private void CreateHudKpiCell(Transform parent, string label, string initialValue, float xMin, float xMax, float yMin, float yMax, Color valueColor, out Text valueText, bool centerAlign = false)
        {
            GameObject cell = CreatePanel(parent, $"Kpi_{label}", Color.clear,
                new Vector2(xMin, yMin), new Vector2(xMax, yMax), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            TextAnchor align = centerAlign ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            GameObject lObj = CreatePanel(cell.transform, "L", Color.clear, new Vector2(0f, 0.60f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            CreateText(lObj.transform, "T", label, 9, FontStyle.Bold, MutedText, align);
            GameObject vObj = CreatePanel(cell.transform, "V", Color.clear, new Vector2(0f, 0f), new Vector2(1f, 0.64f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            valueText = CreateText(vObj.transform, "T", initialValue, 15, FontStyle.Bold, valueColor, align);
            ProUiThemeKit.AddTextLegibilityShadow(valueText);
        }

        private void BuildCompanionQrModal(Transform parent)
        {
            _companionQrModal = CreatePanel(parent, "CompanionQrModal", new Color(0.02f, 0.04f, 0.08f, 0.88f),
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);

            GameObject card = CreatePanel(_companionQrModal.transform, "QrCard", ProUiThemeKit.BgTopBar,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-280f, -250f), new Vector2(280f, 250f), ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(card, 0.55f, -6f);

            GameObject titleBox = CreatePanel(card.transform, "Title", new Color(0.09f, 0.13f, 0.20f, 1f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -54f), Vector2.zero);
            CreateText(titleBox.transform, "T", "COMPANION MOBILE WI-FI (TÉLÉPHONE SUR GUIDON)", 16, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);

            string url = _controller != null ? _controller.CompanionUrl : "http://127.0.0.1:8080";
            _companionQrTexture = QrCodeMatrixEncoder.RenderToTexture(url, pixelsPerModule: 6);

            GameObject qrBox = CreatePanel(card.transform, "QrImgBox", Color.white,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-116f, -66f), new Vector2(116f, 166f));
            GameObject qrRawObj = CreatePanel(qrBox.transform, "QrRaw", Color.clear, Vector2.zero, Vector2.one, new Vector2(6f, 6f), new Vector2(-6f, -6f));
            RawImage qrRaw = qrRawObj.AddComponent<RawImage>();
            qrRaw.texture = _companionQrTexture;

            GameObject infoBox = CreatePanel(card.transform, "Info", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(20f, 68f), new Vector2(-20f, 172f));
            CreateText(infoBox.transform, "T",
                $"Scanne ce QR Code avec l'appareil photo de ton smartphone (même Wi-Fi) ou ouvre :\n\n{url}\n\n" +
                "Contrôle en direct : Caméras, Météo, Ride On 👍, Demi-tour, Biais ERG ±1% et Export .FIT !",
                13, FontStyle.Bold, AccentGreen, TextAnchor.MiddleCenter);

            Button closeBtn = CreateButton(card.transform, "CloseQrBtn", ZwiftOrange,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-110f, 16f), new Vector2(110f, 56f),
                "FERMER", 15, out _);
            closeBtn.onClick.AddListener(() => _companionQrModal.SetActive(false));
        }

        // =====================================================================
        // SPRINT B — POST-RIDE SUMMARY MODAL (POWER CURVE, ZONES, AUTO FTP, .FIT & STRAVA)
        // =====================================================================

        private void BuildPostRideModal(Transform parent)
        {
            _postRideOverlay = CreatePanel(parent, "PostRideOverlay", new Color(0.02f, 0.04f, 0.08f, 0.92f),
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);

            GameObject card = CreatePanel(_postRideOverlay.transform, "PostRideCard", ProUiThemeKit.BgTopBar,
                new Vector2(0.06f, 0.05f), new Vector2(0.94f, 0.95f), Vector2.zero, Vector2.zero, ProSurfaceStyle.HudGlass);
            ProUiThemeKit.AddDropShadow(card, 0.55f, -6f);

            // Header
            GameObject hdrBox = CreatePanel(card.transform, "Hdr", new Color(0.09f, 0.13f, 0.20f, 1f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -66f), Vector2.zero);
            GameObject hdrTxt = CreatePanel(hdrBox.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(22f, 6f), new Vector2(-22f, -6f));
            _postRideHeaderText = CreateText(hdrTxt.transform, "L", "RÉSUMÉ DE SORTIE", 22, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            // KPI Summary Card
            GameObject kpiCard = CreatePanel(card.transform, "KpiCard", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(20f, -158f), new Vector2(-20f, -78f));
            GameObject kpiTxt = CreatePanel(kpiCard.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(18f, 10f), new Vector2(-18f, -10f));
            _postRideKpiText = CreateText(kpiTxt.transform, "L", "", 15, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            // Left: Power Curve (MMP)
            GameObject pcCard = CreatePanel(card.transform, "PowerCurveCard", BgCard,
                new Vector2(0f, 1f), new Vector2(0.49f, 1f), new Vector2(20f, -412f), new Vector2(-6f, -170f));
            GameObject pcTxt = CreatePanel(pcCard.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(18f, 12f), new Vector2(-18f, -12f));
            _postRidePowerCurveText = CreateText(pcTxt.transform, "L", "", 14, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            // Right: Time in Zones (Z1-Z7 Power & Z1-Z5 HR)
            GameObject zCard = CreatePanel(card.transform, "ZonesCard", BgCard,
                new Vector2(0.51f, 1f), new Vector2(1f, 1f), new Vector2(6f, -412f), new Vector2(-20f, -170f));
            GameObject zTxt = CreatePanel(zCard.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(18f, 12f), new Vector2(-18f, -12f));
            _postRideZonesText = CreateText(zTxt.transform, "L", "", 13, FontStyle.Normal, Color.white, TextAnchor.UpperLeft);

            // Auto FTP Detection Banner (hidden unless 20m * 0.95 > FTP)
            _postRideFtpBanner = CreatePanel(card.transform, "FtpUpgradeBanner", new Color(0.18f, 0.34f, 0.14f, 0.98f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(20f, -468f), new Vector2(-20f, -422f));
            GameObject ftpTxtBox = CreatePanel(_postRideFtpBanner.transform, "T", Color.clear,
                new Vector2(0f, 0f), new Vector2(0.72f, 1f), new Vector2(16f, 0f), Vector2.zero);
            _postRideFtpText = CreateText(ftpTxtBox.transform, "L", "", 14, FontStyle.Bold, AccentGold, TextAnchor.MiddleLeft);

            Button adoptFtpBtn = CreateButton(_postRideFtpBanner.transform, "AdoptFtpBtn", AccentGreen,
                new Vector2(0.74f, 0.14f), new Vector2(0.98f, 0.86f), Vector2.zero, Vector2.zero,
                "ADOPTER NOUVELLE FTP ✓", 13, out _);
            adoptFtpBtn.onClick.AddListener(() =>
            {
                if (_controller != null && _activePostRideSummary != null && _activePostRideSummary.PowerCurve.SuggestsFtpUpgrade)
                {
                    _controller.ApplySuggestedFtp(_activePostRideSummary.PowerCurve.SuggestedFtpWatts);
                    _postRideFtpBanner.SetActive(false);
                    if (_postRideExportStatusText != null)
                    {
                        _postRideExportStatusText.text = $"FTP mise à jour à {_activePostRideSummary.PowerCurve.SuggestedFtpWatts:F0} W et sauvegardée dans velo_profile.json ✓";
                        _postRideExportStatusText.color = AccentGreen;
                    }
                }
            });
            _postRideFtpBanner.SetActive(false);

            // Export Status Line
            GameObject expBox = CreatePanel(card.transform, "ExportStatus", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(22f, 76f), new Vector2(-22f, 118f));
            _postRideExportStatusText = CreateText(expBox.transform, "L", "Clique sur EXPORTER .FIT pour enregistrer ta sortie (Garmin / Strava / Intervals.icu) + Historique PMC.", 13, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            // Bottom Action Buttons
            Button fitBtn = CreateButton(card.transform, "ExportFitBtn", AccentGreen,
                new Vector2(0.02f, 0f), new Vector2(0.28f, 0f), new Vector2(0f, 18f), new Vector2(0f, 66f),
                "EXPORTER .FIT (1-CLIC)", 14, out _);
            fitBtn.onClick.AddListener(OnExportFitClicked);

            Button stravaBtn = CreateButton(card.transform, "StravaBtn", ZwiftOrange,
                new Vector2(0.30f, 0f), new Vector2(0.52f, 0f), new Vector2(0f, 18f), new Vector2(0f, 66f),
                "UPLOAD STRAVA", 14, out _);
            stravaBtn.onClick.AddListener(OnUploadStravaClicked);

            Button resumeBtn = CreateButton(card.transform, "ResumeRideBtn", AccentBlue,
                new Vector2(0.54f, 0f), new Vector2(0.75f, 0f), new Vector2(0f, 18f), new Vector2(0f, 66f),
                "REPRENDRE", 14, out _);
            resumeBtn.onClick.AddListener(() =>
            {
                ClosePostRideOverlay();
                SetMenuVisible(false);
            });

            Button newRideBtn = CreateButton(card.transform, "NewRideMenuBtn", BgCardSelected,
                new Vector2(0.77f, 0f), new Vector2(0.98f, 0f), new Vector2(0f, 18f), new Vector2(0f, 66f),
                "NOUVELLE SORTIE / MENU", 13, out _);
            newRideBtn.onClick.AddListener(() =>
            {
                _controller?.StartFreshRideSession();
                SetMenuVisible(true);
            });
        }

        // =====================================================================
        // EVENT HANDLERS & REFRESHERS
        // =====================================================================

        private void SelectTab(ZwiftMenuTab tab)
        {
            _activeTab = tab;
            for (int i = 0; i < _tabPanels.Length; i++)
            {
                bool active = i == (int)tab;
                _tabPanels[i].SetActive(active);
                _tabButtonImages[i].color = active ? ProUiThemeKit.BgCardSelected : new Color(0.08f, 0.11f, 0.17f, 0.72f);
                if (_tabAccentBars != null && i < _tabAccentBars.Length && _tabAccentBars[i] != null)
                {
                    _tabAccentBars[i].SetActive(active);
                }
            }
            if (tab == ZwiftMenuTab.Profile)
            {
                LoadProfileIntoEditorFields();
            }
            else if (tab == ZwiftMenuTab.History)
            {
                RefreshHistoryTab();
            }
            else if (tab == ZwiftMenuTab.Routes)
            {
                RefreshCustomRoutesSection();
            }
            RefreshMenuLiveFields();
        }

        private void SelectRoute(int index)
        {
            _isUsingCustomRoute = false;
            _selectedRouteIndex = Mathf.Clamp(index, 0, RouteTitles.Length - 1);
            for (int i = 0; i < _routeCardBgs.Length; i++)
            {
                _routeCardBgs[i].color = i == _selectedRouteIndex ? BgCardSelected : BgCard;
            }
            RefreshSummaryLabels();
        }

        private void SelectPacer(int index)
        {
            _selectedPacerIndex = Mathf.Clamp(index, 0, PacerNames.Length - 1);
            for (int i = 0; i < _pacerCardBgs.Length; i++)
            {
                _pacerCardBgs[i].color = i == _selectedPacerIndex ? BgCardSelected : BgCard;
            }
            RefreshSummaryLabels();
        }

        private void SelectWorkout(int index)
        {
            _selectedWorkoutIndex = Mathf.Clamp(index, 0, WorkoutNames.Length - 1);
            for (int i = 0; i < _workoutCardBgs.Length; i++)
            {
                _workoutCardBgs[i].color = i == _selectedWorkoutIndex ? BgCardSelected : BgCard;
            }
            RefreshSummaryLabels();
        }

        private void OnToggleThemeClicked()
        {
            if (_controller == null) return;
            _ = _controller.SwapThemeAsync(!_controller.IsUsingThemeV2);
            RefreshSummaryLabels();
        }

        private void OnScanBleClicked()
        {
            if (_controller == null) return;
            if (_controller.IsScanningBle) _controller.StopBleScan();
            else _controller.StartBleScan();
            RefreshSensorsTab();
        }

        private void OnToggleSimulatorModeClicked()
        {
            if (_controller == null) return;
            _controller.SetSimulatorMode(!_controller.IsSimulatorMode);
            RefreshSensorsTab();
            RefreshSummaryLabels();
        }

        private void OnStartRideClicked()
        {
            if (_activeTab == ZwiftMenuTab.MapCreator && _routeCreator2D != null && _routeCreator2D.HasEnoughWaypoints)
            {
                _routeCreator2D.TriggerGenerate3DAndRide();
                return;
            }

            if (_controller != null)
            {
                string routeFile = _isUsingCustomRoute ? null : RouteFiles[_selectedRouteIndex];
                string routeTitle = _isUsingCustomRoute ? _controller.ActiveRouteTitle : RouteTitles[_selectedRouteIndex];
                _ = _controller.ApplyMenuSelectionsAndRideAsync(routeFile, _selectedWorkoutIndex, PacerWkgs[_selectedPacerIndex], routeTitle);
            }
            SetMenuVisible(false);
        }

        private void OnJoinMultiplayerClicked()
        {
            if (_controller == null) return;
            string host = _mpHostInput != null ? _mpHostInput.text : "127.0.0.1";
            string name = _mpNameInput != null ? _mpNameInput.text : (_controller.Profile != null ? _controller.Profile.DisplayName : "Ilyas");
            int tcpPort = 7778;
            int udpPort = 7777;
            if (_mpTcpPortInput != null && int.TryParse(_mpTcpPortInput.text, out int parsedTcp)) tcpPort = parsedTcp;
            if (_mpUdpPortInput != null && int.TryParse(_mpUdpPortInput.text, out int parsedUdp)) udpPort = parsedUdp;

            bool ok = _controller.ConnectMultiplayer(host, tcpPort, udpPort, name);
            RefreshMultiplayerStatus();
            if (ok) SetMenuVisible(false);
        }

        private void AdjustNumericField(InputField field, float delta, float min, float max, string fmt)
        {
            if (field == null) return;
            float val = ParseFloatInvariant(field.text, min);
            val = Mathf.Clamp(val + delta, min, max);
            field.text = val.ToString(fmt, CultureInfo.InvariantCulture);
            RefreshProfilePreview();
        }

        private void LoadProfileIntoEditorFields()
        {
            CyclistProfileData p = _controller != null ? _controller.Profile : null;
            if (p == null) return;

            if (_profNameInput != null) _profNameInput.text = p.DisplayName;
            if (_mpNameInput != null) _mpNameInput.text = p.DisplayName;
            if (_profCountryInput != null) _profCountryInput.text = p.GetNormalizedCountryCode();
            if (_profWeightInput != null) _profWeightInput.text = p.WeightKg.ToString("F1", CultureInfo.InvariantCulture);
            if (_profHeightInput != null) _profHeightInput.text = p.HeightCm.ToString("F0", CultureInfo.InvariantCulture);
            if (_profFtpInput != null) _profFtpInput.text = p.FtpWatts.ToString("F0", CultureInfo.InvariantCulture);
            if (_profMaxHrInput != null) _profMaxHrInput.text = p.MaxHeartRateBpm.ToString(CultureInfo.InvariantCulture);
            if (_profRestHrInput != null) _profRestHrInput.text = p.RestingHeartRateBpm.ToString(CultureInfo.InvariantCulture);
            _editingTrainerDifficulty = p.TrainerDifficulty;
            _editingUnits = p.Units;
            _editingSmoothing = p.PowerSmoothing;
            RefreshProfilePreview();
        }

        private CyclistProfileData BuildProfileFromEditorFields()
        {
            CyclistProfileData baseProf = _controller != null && _controller.Profile != null
                ? _controller.Profile.Clone()
                : new CyclistProfileData();

            if (_profNameInput != null && !string.IsNullOrWhiteSpace(_profNameInput.text))
                baseProf.DisplayName = _profNameInput.text.Trim();
            if (_profCountryInput != null && !string.IsNullOrWhiteSpace(_profCountryInput.text))
                baseProf.CountryCode = _profCountryInput.text.Trim();
            if (_profWeightInput != null)
                baseProf.WeightKg = ParseFloatInvariant(_profWeightInput.text, baseProf.WeightKg);
            if (_profHeightInput != null)
                baseProf.HeightCm = ParseFloatInvariant(_profHeightInput.text, baseProf.HeightCm);
            if (_profFtpInput != null)
                baseProf.FtpWatts = ParseFloatInvariant(_profFtpInput.text, baseProf.FtpWatts);
            if (_profMaxHrInput != null && int.TryParse(_profMaxHrInput.text, out int maxHr))
                baseProf.MaxHeartRateBpm = maxHr;
            if (_profRestHrInput != null && int.TryParse(_profRestHrInput.text, out int restHr))
                baseProf.RestingHeartRateBpm = restHr;

            baseProf.TrainerDifficulty = _editingTrainerDifficulty;
            baseProf.Units = _editingUnits;
            baseProf.PowerSmoothing = _editingSmoothing;
            baseProf.ClampToValidRanges();
            return baseProf;
        }

        private void OnSaveProfileClicked()
        {
            if (_controller == null) return;
            CyclistProfileData updated = BuildProfileFromEditorFields();
            _controller.SaveProfile(updated);
            LoadProfileIntoEditorFields();

            if (_profSaveStatusText != null)
            {
                _profSaveStatusText.text =
                    $"Profil enregistré ✓ — {updated.DisplayName} [{updated.CountryCode}] · {updated.WeightKg:F1} kg · {updated.HeightCm:F0} cm · FTP {updated.FtpWatts:F0} W ({updated.FtpWattsPerKg:F2} W/kg, Cat {updated.GetRaceCategoryLabel()}) · Difficulté {updated.TrainerDifficulty * 100f:F0} %";
                _profSaveStatusText.color = AccentGreen;
            }
            RefreshMenuLiveFields();
        }

        private void RefreshProfilePreview()
        {
            CyclistProfileData p = BuildProfileFromEditorFields();
            if (_profTrainerDiffLabel != null)
            {
                int pct = Mathf.RoundToInt(_editingTrainerDifficulty * 100f);
                string desc = pct == 100 ? "pentes réelles" : (pct == 0 ? "plat permanent" : "pentes adoucies");
                _profTrainerDiffLabel.text = $"Difficulté Home-Trainer (Geoid VE200) : {pct} % ({desc})";
            }

            if (_profDiffPresetImgs != null)
            {
                float[] vals = { 0f, 0.25f, 0.50f, 0.75f, 1.0f };
                for (int i = 0; i < _profDiffPresetImgs.Length && i < vals.Length; i++)
                {
                    bool selected = Mathf.Abs(_editingTrainerDifficulty - vals[i]) < 0.05f;
                    _profDiffPresetImgs[i].color = selected ? ZwiftOrange : BgCardSelected;
                }
            }

            if (_profUnitsBtnText != null)
            {
                _profUnitsBtnText.text = _editingUnits == UnitSystem.Metric
                    ? "UNITÉS : MÉTRIQUE (km/h · m)"
                    : "UNITÉS : IMPÉRIAL (mph · ft)";
            }

            if (_profSmoothingBtnText != null)
            {
                _profSmoothingBtnText.text = $"LISSAGE PUISSANCE : {(int)_editingSmoothing} sec";
            }

            if (_profLiveMetricsText != null)
            {
                float estCda = p.EstimateEffectiveCdA(0.32f);
                _profLiveMetricsText.text =
                    $"RÉSUMÉ PHYSIQUE LIVE ({p.DisplayName} [{p.CountryCode}])\n" +
                    $"FTP : {p.FtpWatts:F0} W  ·  {p.FtpWattsPerKg:F2} W/kg  ·  Catégorie {p.GetRaceCategoryLabel()}\n" +
                    $"Poids : {p.WeightKg:F1} kg  ·  Taille : {p.HeightCm:F0} cm\n" +
                    $"Surface frontale estimée CdA : {estCda:F3} m²\n" +
                    $"FC Repos / Max : {p.RestingHeartRateBpm} / {p.MaxHeartRateBpm} bpm";
            }

            if (_profZonesTableText != null)
            {
                float ftp = p.FtpWatts;
                int hrMax = p.MaxHeartRateBpm;
                _profZonesTableText.text =
                    "ZONES DE PUISSANCE COGGAN (Z1–Z7)\n" +
                    $"  Z1 Récup Active    :   0 – {ftp * 0.55f:F0} W\n" +
                    $"  Z2 Endurance       : {ftp * 0.55f:F0} – {ftp * 0.75f:F0} W\n" +
                    $"  Z3 Tempo           : {ftp * 0.75f:F0} – {ftp * 0.90f:F0} W\n" +
                    $"  Z4 Seuil Lactique  : {ftp * 0.90f:F0} – {ftp * 1.05f:F0} W\n" +
                    $"  Z5 VO2 Max         : {ftp * 1.05f:F0} – {ftp * 1.20f:F0} W\n" +
                    $"  Z6 Anaérobie       : {ftp * 1.20f:F0} – {ftp * 1.50f:F0} W\n" +
                    $"  Z7 Neuromusculaire : > {ftp * 1.50f:F0} W\n\n" +
                    "ZONES CARDIAQUES (Z1–Z5)\n" +
                    $"  Z1 < {hrMax * 0.60f:F0} · Z2 {hrMax * 0.60f:F0}-{hrMax * 0.70f:F0} · Z3 {hrMax * 0.70f:F0}-{hrMax * 0.80f:F0}\n" +
                    $"  Z4 {hrMax * 0.80f:F0}-{hrMax * 0.90f:F0} · Z5 > {hrMax * 0.90f:F0} bpm";
            }
        }

        private void RefreshHistoryTab()
        {
            if (_controller == null || _controller.RideHistory == null) return;
            IReadOnlyList<RideSummaryRecord> rides = _controller.RideHistory.Rides;
            List<FitnessCurvePoint> pmc = _controller.RideHistory.BuildPmcCurve(DateTime.UtcNow, 90);
            _pmcChartRenderer?.RenderPmcChart(pmc);

            float totalDist = 0f;
            float totalElev = 0f;
            for (int i = 0; i < rides.Count; i++)
            {
                totalDist += rides[i].DistanceKm;
                totalElev += rides[i].ElevationGainMeters;
            }

            FitnessCurvePoint latest = pmc.Count > 0 ? pmc[pmc.Count - 1] : default;
            if (_histKpiText != null)
            {
                _histKpiText.text =
                    $"Sorties : {rides.Count}   ·   Total : {totalDist:F1} km   ·   D+ : {totalElev:F0} m   |   " +
                    $"Fitness CTL : {latest.CtlFitness:F1}   ·   Fatigue ATL : {latest.AtlFatigue:F1}   ·   Forme TSB : {latest.TsbForm:+0.0;-0.0;0.0}";
            }

            CyclistProfileData p = _controller.Profile;
            if (_histPrTableText != null && p != null)
            {
                _histPrTableText.text =
                    "RECORDS POWER CURVE (ALL-TIME)\n\n" +
                    FormatPrRow("5 sec", p.Best5sWatts, p.WeightKg) +
                    FormatPrRow("15 sec", p.Best15sWatts, p.WeightKg) +
                    FormatPrRow("1 min", p.Best1mWatts, p.WeightKg) +
                    FormatPrRow("5 min", p.Best5mWatts, p.WeightKg) +
                    FormatPrRow("20 min", p.Best20mWatts, p.WeightKg) +
                    FormatPrRow("60 min", p.Best60mWatts, p.WeightKg);
            }

            if (_histRidesListText != null)
            {
                if (rides.Count == 0)
                {
                    _histRidesListText.text =
                        "DERNIÈRES SORTIES\n\n" +
                        "Aucune sortie enregistrée pour l'instant.\n" +
                        "Roule quelques minutes puis clique sur FIN & .FIT (F) en haut à droite pour enregistrer ta sortie et alimenter ta courbe PMC !";
                }
                else
                {
                    _uiSb.Clear();
                    _uiSb.Append("DERNIÈRES SORTIES ENREGISTRÉES :\n");
                    int start = Math.Max(0, rides.Count - 5);
                    for (int i = rides.Count - 1; i >= start; i--)
                    {
                        RideSummaryRecord r = rides[i];
                        int m = r.DurationSeconds / 60;
                        int s = r.DurationSeconds % 60;
                        _uiSb.Append("• ").Append(r.IsoDate)
                            .Append("  |  ").Append(r.RouteName)
                            .Append("  |  ").Append(m.ToString("D2")).Append(':').Append(s.ToString("D2"))
                            .Append("  |  ").Append(r.DistanceKm.ToString("F2")).Append(" km · D+ ").Append(r.ElevationGainMeters.ToString("F0")).Append(" m")
                            .Append("  |  NP ").Append(r.NormalizedPowerWatts.ToString("F0")).Append(" W · TSS ").Append(r.Tss.ToString("F0"))
                            .Append(!string.IsNullOrEmpty(r.FitFilePath) ? "  [.FIT ✓]\n" : "\n");
                    }
                    _histRidesListText.text = _uiSb.ToString();
                }
            }
        }

        private static string FormatPrRow(string label, float watts, float weightKg)
        {
            if (watts < 1.0f) return $"  {label,-7}:   --\n";
            float wkg = weightKg > 1.0f ? watts / weightKg : 0.0f;
            return $"  {label,-7}:   {watts:F0} W   ({wkg:F2} W/kg)\n";
        }

        private void PopulatePostRideModal(PostRideSummary s)
        {
            if (s == null || _controller == null) return;
            CyclistProfileData p = _controller.Profile;
            int mins = s.DurationSeconds / 60;
            int secs = s.DurationSeconds % 60;
            float distDisp = p != null ? p.ConvertDistanceForDisplay(s.DistanceKm) : s.DistanceKm;
            float spdAvgDisp = p != null ? p.ConvertSpeedForDisplay(s.AvgSpeedKmh) : s.AvgSpeedKmh;
            float spdMaxDisp = p != null ? p.ConvertSpeedForDisplay(s.MaxSpeedKmh) : s.MaxSpeedKmh;
            float elevDisp = p != null ? p.ConvertElevationForDisplay(s.ElevationGainMeters) : s.ElevationGainMeters;
            string dUnit = p != null ? p.DistanceUnitLabel : "km";
            string sUnit = p != null ? p.SpeedUnitLabel : "km/h";
            string eUnit = p != null ? p.ElevationUnitLabel : "m";

            if (_postRideHeaderText != null)
            {
                _postRideHeaderText.text = $"FIN DE SORTIE — {s.RouteName}   (+{s.XpEarned} XP · +{s.DropsEarned} Drops)";
            }

            if (_postRideKpiText != null)
            {
                string hrStr = s.AvgHeartRateBpm > 1f ? $"{s.AvgHeartRateBpm:F0} / {s.MaxHeartRateBpm:F0} bpm" : "--";
                _postRideKpiText.text =
                    $"Durée : {mins:D2}:{secs:D2}    |    Distance : {distDisp:F2} {dUnit}    |    D+ : {elevDisp:F0} {eUnit}    |    Vit Moy/Max : {spdAvgDisp:F1} / {spdMaxDisp:F1} {sUnit}\n" +
                    $"Puissance Moy / Max : {s.AvgPowerWatts:F0} / {s.MaxPowerWatts:F0} W    |    NP : {s.NormalizedPowerWatts:F0} W    |    IF : {s.IntensityFactor:F2}    |    TSS : {s.Tss:F1}    |    {s.TotalWorkKj:F0} kJ    |    FC : {hrStr}";
            }

            if (_postRidePowerCurveText != null)
            {
                PowerCurveSummary pc = s.PowerCurve;
                float wt = p != null ? p.WeightKg : 74f;
                _postRidePowerCurveText.text =
                    "COURBE DE PUISSANCE (POWER CURVE / MMP)\n\n" +
                    FormatMmpLine("5 secondes", pc.Best5sWatts, wt, pc.IsPr5s) +
                    FormatMmpLine("15 secondes", pc.Best15sWatts, wt, pc.IsPr15s) +
                    FormatMmpLine("1 minute", pc.Best1mWatts, wt, pc.IsPr1m) +
                    FormatMmpLine("5 minutes", pc.Best5mWatts, wt, pc.IsPr5m) +
                    FormatMmpLine("20 minutes", pc.Best20mWatts, wt, pc.IsPr20m) +
                    FormatMmpLine("60 minutes", pc.Best60mWatts, wt, pc.IsPr60m);
            }

            if (_postRideZonesText != null)
            {
                float totalP = 0.001f;
                for (int i = 0; i < 7; i++) totalP += s.PowerZoneSeconds[i];
                string[] zLabels = { "Z1 Récup  ", "Z2 Endur  ", "Z3 Tempo  ", "Z4 Seuil  ", "Z5 VO2Max ", "Z6 Anaér  ", "Z7 Neuro  " };

                _uiSb.Clear();
                _uiSb.Append("TEMPS PAR ZONES DE PUISSANCE (Z1–Z7)\n");
                for (int i = 0; i < 7; i++)
                {
                    float sec = s.PowerZoneSeconds[i];
                    float pct = (sec / totalP) * 100f;
                    int bars = Mathf.Clamp(Mathf.RoundToInt(pct / 5f), 0, 18);
                    _uiSb.Append(zLabels[i]).Append(" [");
                    for (int b = 0; b < 18; b++) _uiSb.Append(b < bars ? '█' : '·');
                    _uiSb.Append("] ").Append(pct.ToString("F0")).Append("% (").Append(((int)sec / 60).ToString("D2")).Append(':').Append(((int)sec % 60).ToString("D2")).Append(")\n");
                }
                _uiSb.Append("\nZONES FC : ");
                for (int i = 0; i < 5; i++)
                {
                    _uiSb.Append('Z').Append(i + 1).Append(' ').Append(Mathf.RoundToInt(s.HeartRateZoneSeconds[i])).Append("s  ");
                }
                _postRideZonesText.text = _uiSb.ToString();
            }

            if (_postRideFtpBanner != null)
            {
                bool upgrade = s.PowerCurve.SuggestsFtpUpgrade;
                _postRideFtpBanner.SetActive(upgrade);
                if (upgrade && _postRideFtpText != null && p != null)
                {
                    _postRideFtpText.text = $"NOUVELLE FTP DÉTECTÉE ! 20 min = {s.PowerCurve.Best20mWatts:F0} W  →  FTP estimée : {s.PowerCurve.SuggestedFtpWatts:F0} W (actuelle : {p.FtpWatts:F0} W)";
                }
            }

            if (_postRideExportStatusText != null)
            {
                _postRideExportStatusText.text = string.IsNullOrEmpty(s.ExportedFitPath)
                    ? "Prêt à exporter en fichier Garmin .FIT officiel (avec coordonnées GPS, altitude, puissance, cadence, FC et NP/IF/TSS)."
                    : $"Fichier .FIT enregistré ✓ : {s.ExportedFitPath}";
                _postRideExportStatusText.color = string.IsNullOrEmpty(s.ExportedFitPath) ? MutedText : AccentGreen;
            }
        }

        private static string FormatMmpLine(string label, float watts, float weightKg, bool isPr)
        {
            if (watts < 1.0f) return $"  {label,-12} :   --  (durée non atteinte)\n";
            float wkg = weightKg > 1.0f ? watts / weightKg : 0f;
            string prTag = isPr ? "   ★ NOUVEAU PR !" : string.Empty;
            return $"  {label,-12} :   {watts:F0} W   ({wkg:F2} W/kg){prTag}\n";
        }

        private void OnExportFitClicked()
        {
            if (_controller == null) return;
            string path = _controller.ExportCurrentRideToFit(_activePostRideSummary);
            if (_postRideExportStatusText != null)
            {
                if (!string.IsNullOrEmpty(path))
                {
                    _postRideExportStatusText.text = $"EXPORT .FIT RÉUSSI ✓  →  {path}";
                    _postRideExportStatusText.color = AccentGreen;
                }
                else
                {
                    _postRideExportStatusText.text = "Erreur lors de l'export .FIT.";
                    _postRideExportStatusText.color = AccentRed;
                }
            }
        }

        private async void OnUploadStravaClicked()
        {
            if (_controller == null) return;
            if (_postRideExportStatusText != null)
            {
                _postRideExportStatusText.text = "Envoi vers Strava en cours…";
                _postRideExportStatusText.color = ZwiftOrange;
            }
            string status = await _controller.UploadLastFitToStravaAsync();
            if (_postRideExportStatusText != null)
            {
                _postRideExportStatusText.text = status;
                _postRideExportStatusText.color = status.Contains("✓") ? AccentGreen : ZwiftOrange;
            }
        }

        private void RefreshSummaryLabels()
        {
            bool isV2 = _controller != null && _controller.IsUsingThemeV2;
            string themeLabel = isV2 ? "THÈME : V2 PHOTORÉAL" : "THÈME : V1 STYLISÉ";
            if (_themeToggleLabel != null) _themeToggleLabel.text = themeLabel;
            if (_hudThemeBtnText != null) _hudThemeBtnText.text = isV2 ? "V2 (T)" : "V1 (T)";

            string sensorNote = _controller == null ? ""
                : _controller.IsSimulatorMode ? "Capteur : Mode Simulateur"
                : _controller.IsAnyPowerSourceConnected ? "Capteur : Home-Trainer BLE connecté ✓"
                : "Capteur : Aucun trainer (0 W)";

            CyclistProfileData p = _controller != null ? _controller.Profile : null;
            string profNote = p != null ? $"{p.WeightKg:F1} kg · FTP {p.FtpWatts:F0} W · Diff {p.TrainerDifficulty * 100f:F0}%" : "";

            if (_selectionSummaryText != null)
            {
                _selectionSummaryText.text =
                    $"Parcours : {RouteTitles[_selectedRouteIndex]}   ·   {sensorNote}\n" +
                    $"Profil : {profNote}   ·   Workout : {WorkoutNames[_selectedWorkoutIndex]}";
            }
        }

        private void RefreshMenuLiveFields()
        {
            if (_controller == null) return;
            RefreshSummaryLabels();

            CyclistProfileData p = _controller.Profile;
            if (_topStatusText != null && p != null)
            {
                string modeTag = _controller.IsSimulatorMode ? "SIMULATEUR" : (_controller.IsAnyPowerSourceConnected ? "BLE CONNECTÉ" : "BLE NON CONNECTÉ");
                _topStatusText.text =
                    $"{p.DisplayName} [{p.GetNormalizedCountryCode()}]  ·  {p.WeightKg:F1} kg · FTP {p.FtpWatts:F0} W (Cat {p.GetRaceCategoryLabel()})  ·  {modeTag}  ·  {_controller.CurrentFps:F0} FPS";
            }

            if (_activeTab == ZwiftMenuTab.Sensors) RefreshSensorsTab();
            else if (_activeTab == ZwiftMenuTab.Multiplayer) RefreshMultiplayerStatus();
            else if (_activeTab == ZwiftMenuTab.Profile) RefreshProfilePreview();

            if (_garageItemActionTexts != null)
            {
                GearItemDefinition[] items = BuiltInGearCatalog.CreateDefaultItems();
                for (int i = 0; i < _garageItemActionTexts.Length && i < items.Length; i++)
                {
                    bool equipped = _controller.IsGearEquipped(items[i].Id);
                    _garageItemActionTexts[i].text = equipped ? "ÉQUIPÉ ✓" : "ÉQUIPER";
                }
            }
        }

        private void RefreshSensorsTab()
        {
            if (_controller == null) return;
            TelemetrySnapshot t = _controller.CurrentTelemetry;

            if (_bleRadioStatusText != null)
            {
                if (_controller.IsSimulatorMode)
                {
                    _bleRadioStatusText.text = "Mode Simulateur actif (sans trainer physique)";
                    _bleRadioStatusText.color = ZwiftOrange;
                }
                else if (_controller.IsBluetoothPoweredOn)
                {
                    _bleRadioStatusText.text = "Bluetooth macOS : ALLUMÉ (CoreBluetooth)";
                    _bleRadioStatusText.color = AccentGreen;
                }
                else
                {
                    _bleRadioStatusText.text = "Bluetooth macOS : OFF / Autorisation requise";
                    _bleRadioStatusText.color = AccentRed;
                }
            }

            if (_bleScanBtnText != null)
                _bleScanBtnText.text = _controller.IsScanningBle ? "SCAN EN COURS… (STOP)" : "SCANNER BLUETOOTH";
            if (_simModeBtnText != null)
                _simModeBtnText.text = _controller.IsSimulatorMode ? "SIMULATEUR : ON" : "SIMULATEUR : OFF";
            if (_simModeBtnImg != null)
                _simModeBtnImg.color = _controller.IsSimulatorMode ? ZwiftOrange : BgCardSelected;
            if (_powerMatchBtnText != null)
                _powerMatchBtnText.text = _controller.IsPowerMatchEnabled ? "POWER MATCH : ON" : "POWER MATCH : OFF";

            UpdateSlotLabel(_slotTrainerStatusText, SensorSlot.SmartTrainer, t.TrainerState, $"{t.TrainerPowerWatts:F0} W");
            UpdateSlotLabel(_slotPowerStatusText, SensorSlot.PowerMeter, t.PowerMeterState, $"{t.ExternalPowerWatts:F0} W");
            UpdateSlotLabel(_slotHrStatusText, SensorSlot.HeartRate, t.HeartRateState, $"{t.HeartRateBpm:F0} bpm");
            UpdateSlotLabel(_slotCadenceStatusText, SensorSlot.Cadence, t.CadenceState, $"{t.CadenceRpm:F0} rpm");

            IReadOnlyList<BleDeviceInfo> devices = _controller.DiscoveredDevices;
            int count = devices != null ? devices.Count : 0;
            if (_discoveredEmptyHintText != null) _discoveredEmptyHintText.gameObject.SetActive(count == 0);

            for (int i = 0; i < MaxDiscoveredRows; i++)
            {
                if (i < count)
                {
                    BleDeviceInfo d = devices[i];
                    _discoveredRowDevices[i] = d;
                    SensorSlot inferred = MainRideController.InferSensorSlot(d);
                    _discoveredRowLabels[i].text = $"{d.Name}   [{inferred}]   RSSI {d.Rssi} dBm";
                    _discoveredRowObjs[i].SetActive(true);
                }
                else
                {
                    _discoveredRowDevices[i] = default;
                    _discoveredRowObjs[i].SetActive(false);
                }
            }

            if (_simControlsRow != null)
            {
                _simControlsRow.SetActive(_controller.IsSimulatorMode);
                if (_simPowerReadoutText != null)
                {
                    _simPowerReadoutText.text = $"Puissance simulateur : {_controller.CurrentPowerWatts:F0} W  (↑ / ↓ en jeu)";
                }
            }
        }

        private void RefreshMultiplayerStatus()
        {
            if (_mpStatusText == null || _controller == null) return;
            if (_controller.IsMultiplayerConnected)
            {
                _mpStatusText.text = $"EN LIGNE ✓ — {_controller.MultiplayerStatus} · {_controller.MultiplayerRemoteCount} voisins visibles";
                _mpStatusText.color = AccentGreen;
            }
            else
            {
                _mpStatusText.text = $"Statut : {_controller.MultiplayerStatus}";
                _mpStatusText.color = ZwiftOrange;
            }
        }

        private void UpdateSlotLabel(Text target, SensorSlot slot, SensorConnectionState state, string liveMetric)
        {
            if (target == null) return;
            string devName = _controller.GetSlotDisplayName(slot);
            switch (state)
            {
                case SensorConnectionState.Connected:
                    target.text = $"Connecté : {devName} ({liveMetric})";
                    target.color = AccentGreen;
                    break;
                case SensorConnectionState.Connecting:
                case SensorConnectionState.Reconnecting:
                    target.text = $"Connexion en cours : {devName}…";
                    target.color = ZwiftOrange;
                    break;
                default:
                    target.text = "Non connecté";
                    target.color = MutedText;
                    break;
            }
        }

        private void RefreshInRideHud()
        {
            if (_controller == null) return;
            CyclistProfileData p = _controller.Profile;
            LiveRideAnalyticsTracker a = _controller.LiveAnalytics;

            float displayWatts = _controller.CurrentSmoothedPowerWatts;
            float wkg = p != null ? p.ComputeWattsPerKg(displayWatts) : (displayWatts / 74.0f);
            float rpm = _controller.CurrentCadenceRpm;
            float bpm = _controller.CurrentHeartRateBpm;
            float speedDisp = p != null ? p.ConvertSpeedForDisplay(_controller.CurrentSpeedKmh) : _controller.CurrentSpeedKmh;
            float distDisp = p != null ? p.ConvertDistanceForDisplay(_controller.CurrentDistanceKm) : _controller.CurrentDistanceKm;
            float elevDisp = p != null ? p.ConvertElevationForDisplay(_controller.CurrentElevationGainMeters) : _controller.CurrentElevationGainMeters;
            string sUnit = p != null ? p.SpeedUnitLabel : "km/h";
            string dUnit = p != null ? p.DistanceUnitLabel : "km";
            string eUnit = p != null ? p.ElevationUnitLabel : "m";
            float gradePct = _controller.CurrentGradePercent;

            int totalSec = Mathf.FloorToInt((float)_controller.RideElapsedSeconds);
            int mins = totalSec / 60;
            int secs = totalSec % 60;

            // 1. Top-Left Pro Power Card (Giant Watts, Coggan Zone Pill, 3 KPI cols, Pro Stats)
            if (_hudWattsText != null) _hudWattsText.text = $"{displayWatts:F0} W";
            if (_hudSmoothBadgeText != null && p != null) _hudSmoothBadgeText.text = $"{(int)p.PowerSmoothing}s";
            if (_hudWkgValText != null) _hudWkgValText.text = $"{wkg:F2}";
            if (_hudRpmValText != null) _hudRpmValText.text = $"{rpm:F0} RPM";
            if (_hudBpmValText != null) _hudBpmValText.text = bpm > 1.0f ? $"{bpm:F0} BPM" : "-- BPM";
            if (_hudProStatsText != null && a != null)
            {
                _hudProStatsText.text = $"NP {a.NormalizedPowerWatts:F0} W · MOY {a.AveragePowerWatts:F0} W · IF {a.IntensityFactor:F2} · TSS {a.TrainingStressScore:F0} · {a.TotalWorkKj:F0} kJ";
            }
            if (p != null)
            {
                PowerZone zone = p.GetPowerZone(displayWatts);
                Color zCol = HudGraphRenderer.GetPowerZoneColor(zone);
                if (_hudZoneBar != null) _hudZoneBar.color = zCol;
                if (_hudZonePillBg != null) _hudZonePillBg.color = zCol;
                if (_hudZonePillText != null) _hudZonePillText.text = $"Z{(int)zone}";
            }

            // 2. Real-Time Drafting Savings Pill
            if (_hudDraftPill != null && a != null)
            {
                bool showDraft = a.IsDraftingActive;
                _hudDraftPill.SetActive(showDraft);
                if (showDraft)
                {
                    if (_hudDraftText != null)
                    {
                        _hudDraftText.text = $"ASPIRATION : -{a.DraftingWattsSaved:F0} W  (-{a.DraftingPercent:F0} %)";
                    }
                    if (_hudDraftFill != null)
                    {
                        float fillFrac = Mathf.Clamp01(a.DraftingPercent / 40.0f);
                        _hudDraftFill.rectTransform.anchorMax = new Vector2(fillFrac, 1.0f);
                    }
                }
            }

            // 3. Top-Center Pro GPS Capsule (Speed | Distance | D+ | Chrono | Dynamic Colored Slope Badge)
            if (_hudSpeedValText != null) _hudSpeedValText.text = $"{speedDisp:F1}";
            if (_hudSpeedUnitText != null) _hudSpeedUnitText.text = sUnit.ToUpperInvariant();
            if (_hudDistValText != null) _hudDistValText.text = $"{distDisp:F2} {dUnit}";
            if (_hudElevValText != null) _hudElevValText.text = $"{elevDisp:F0} {eUnit}";
            if (_hudTimeValText != null) _hudTimeValText.text = $"{mins:D2}:{secs:D2}";
            if (_hudGradeText != null)
            {
                _hudGradeText.text = $"{gradePct:+0.0;-0.0;0.0}%";
                Color gradeTint = gradePct >= 9.0f
                    ? new Color(0.84f, 0.16f, 0.22f, 0.96f)
                    : (gradePct >= 5.5f
                        ? new Color(0.95f, 0.36f, 0.08f, 0.96f)
                        : (gradePct >= 2.5f
                            ? new Color(0.86f, 0.64f, 0.10f, 0.94f)
                            : (gradePct <= -2.5f
                                ? new Color(0.10f, 0.52f, 0.88f, 0.94f)
                                : new Color(0.12f, 0.56f, 0.34f, 0.92f))));
                if (_hudGradeBadgeBg != null) _hudGradeBadgeBg.color = gradeTint;
                _hudGradeText.color = Color.white;
            }
            if (_hudThemeBtnText != null) _hudThemeBtnText.text = _controller.IsUsingThemeV2 ? "V2" : "V1";
            if (_hudWorldModeBtnText != null)
            {
                bool isHybrid = _controller.IsCesiumHybridMode;
                _hudWorldModeBtnText.text = isHybrid ? "3D: GOOGLE (H)" : "3D: PROC (H)";
                if (_hudWorldModeBtnBg != null)
                {
                    _hudWorldModeBtnBg.color = isHybrid
                        ? new Color(0.13f, 0.62f, 0.44f, 0.96f)
                        : ProUiThemeKit.BgHudSubBox;
                }
                if (_hudCesiumToolsRow != null)
                {
                    _hudCesiumToolsRow.SetActive(isHybrid);
                    if (isHybrid)
                    {
                        int pct = Mathf.RoundToInt(_controller.CesiumLoadProgress01 * 100f);
                        int tiles = _controller.CesiumLoadedTileCount;
                        float totalOff = _controller.CesiumCalibratedOffsetMeters - _controller.CesiumManualHeightOffsetMeters;
                        if (_hudCesiumStatusText != null)
                        {
                            _hudCesiumStatusText.text = pct < 92
                                ? $"G3D {pct}% ({tiles}t)…"
                                : $"G3D {pct}% ({totalOff:+0.0;-0.0}m)";
                            _hudCesiumStatusText.color = pct < 92 ? AccentGold : AccentGreen;
                        }
                        if (_hudCesiumQualityBtnText != null)
                            _hudCesiumQualityBtnText.text = _controller.IsCesiumHighDetail ? "HD (SSE6)" : "ECO";
                        if (_hudCesiumClipBtnText != null)
                            _hudCesiumClipBtnText.text = _controller.IsCesiumCorridorClippingEnabled ? "COUPE ON" : "COUPE OFF";
                    }
                }
            }
            if (_hudCamBtnText != null) _hudCamBtnText.text = $"{_controller.CurrentCameraLabel} (C)";
            if (_hudWeatherBtnText != null) _hudWeatherBtnText.text = $"{_controller.CurrentWeatherLabel} (G)";
            if (_hudAudioBtnText != null) _hudAudioBtnText.text = _controller.IsAudioMuted ? "SON OFF" : "SON ON";
            if (_hudSimWattsRow != null) _hudSimWattsRow.SetActive(_controller.IsSimulatorMode);

            // 4. Live Segment Chrono Banner (or real OSM Village / Street Location Pill when riding freely)
            if (_hudSegmentBanner != null)
            {
                LiveSegmentTimingState seg = _controller.LiveSegmentState;
                string liveLoc = _controller.CurrentLocationBanner;
                bool showLoc = !seg.IsActive && !string.IsNullOrEmpty(liveLoc);
                _hudSegmentBanner.SetActive(seg.IsActive || showLoc);
                if (seg.IsActive && _hudSegmentText != null)
                {
                    string segName = _controller.GetSegmentName(seg.SegmentId);
                    string prDelta = seg.PersonalBestSeconds > 0.0
                        ? $"  |  vs PR {seg.DeltaVsPersonalBestSec:+0.00;-0.00;0.00}s"
                        : "  |  1er essai PR";
                    string ldr = seg.LeaderSeconds > 0.0 ? $"  |  Leader {seg.LeaderSeconds:F2}s" : "";
                    string holo = _controller.IsHoloGhostActive
                        ? $"  |  HOLO PR {_controller.HoloGhostLeadMeters:+0;-0;0}m"
                        : "";
                    _hudSegmentText.text = $"{segName.ToUpperInvariant()}  ·  {seg.ElapsedSeconds:F2}s{prDelta}{ldr}{holo}";
                    _hudSegmentText.color = seg.PersonalBestSeconds > 0.0 && seg.DeltaVsPersonalBestSec < 0.0 ? AccentGreen : AccentGold;
                }
                else if (showLoc && _hudSegmentText != null)
                {
                    _hudSegmentText.text = liveLoc;
                    _hudSegmentText.color = new Color(0.86f, 0.92f, 0.98f, 1.0f);
                }
            }

            // 4b. Floating Ride Toast (Ride On / U-Turn / Teleport / HoloReplay PR)
            if (_hudToastBanner != null)
            {
                string toast = _controller.ActiveToastMessage;
                bool hasToast = !string.IsNullOrEmpty(toast);
                _hudToastBanner.SetActive(hasToast);
                if (hasToast && _hudToastText != null)
                {
                    _hudToastText.text = toast;
                }
            }

            // 5. Left-Side Workout ERG Timeline Panel
            if (_hudWorkoutPanel != null)
            {
                bool wActive = _controller.IsWorkoutActive;
                _hudWorkoutPanel.SetActive(wActive);
                if (wActive)
                {
                    WorkoutStepOutput step = _controller.LastWorkoutStep;
                    WorkoutDefinition def = _controller.ActiveWorkoutDefinition;
                    if (_hudWorkoutTitleText != null)
                    {
                        string wName = def != null ? def.Name : "WORKOUT ERG";
                        _hudWorkoutTitleText.text = $"{wName}  ★ {_controller.WorkoutEarnedStarsTotal:F1}";
                    }
                    if (_hudWorkoutPauseBtnText != null)
                    {
                        _hudWorkoutPauseBtnText.text = step.IsPaused ? "REPR." : "PAUSE";
                    }
                    if (_hudWorkoutDetailsText != null)
                    {
                        int bRemM = Mathf.FloorToInt(step.BlockRemainingSeconds) / 60;
                        int bRemS = Mathf.FloorToInt(step.BlockRemainingSeconds) % 60;
                        int tRemM = Mathf.FloorToInt(step.TotalRemainingSeconds) / 60;
                        int tRemS = Mathf.FloorToInt(step.TotalRemainingSeconds) % 60;
                        _uiSb.Clear();
                        _uiSb.Append("Cible ERG : ").Append(step.TargetPowerWatts.ToString("F0")).Append(" W");
                        if (step.TargetCadenceRpm > 0) _uiSb.Append(" · ").Append(step.TargetCadenceRpm).Append(" RPM");
                        _uiSb.Append("  (Biais ").Append(step.BiasPercent >= 0 ? "+" : "").Append(step.BiasPercent).Append("%)\n");
                        _uiSb.Append("Bloc ").Append(step.CurrentBlockIndex + 1).Append('/').Append(step.TotalBlockCount)
                            .Append(" : reste ").Append(bRemM.ToString("D2")).Append(':').Append(bRemS.ToString("D2"))
                            .Append("  |  Total : ").Append(tRemM.ToString("D2")).Append(':').Append(tRemS.ToString("D2")).Append('\n');
                        if (!string.IsNullOrEmpty(step.ActiveTextMessage))
                        {
                            _uiSb.Append("» ").Append(step.ActiveTextMessage).Append('\n');
                        }
                        if (def != null && def.Blocks != null)
                        {
                            _uiSb.Append("\nÀ venir :\n");
                            int endIdx = Math.Min(def.Blocks.Count, step.CurrentBlockIndex + 4);
                            float ftp = p != null ? p.FtpWatts : 250f;
                            for (int bi = step.CurrentBlockIndex + 1; bi < endIdx; bi++)
                            {
                                WorkoutBlock blk = def.Blocks[bi];
                                int bm = Mathf.RoundToInt(blk.DurationSeconds) / 60;
                                int bs = Mathf.RoundToInt(blk.DurationSeconds) % 60;
                                float tgt = blk.EvaluateTargetPowerWatts(0f, ftp, step.BiasPercent * 0.01f);
                                _uiSb.Append("  ").Append(bi + 1).Append(". ").Append(blk.Type)
                                    .Append(" — ").Append(bm.ToString("D2")).Append(':').Append(bs.ToString("D2"))
                                    .Append(blk.IsFreeRide ? " (Libre)\n" : $" @ {tgt:F0} W\n");
                            }
                        }
                        _hudWorkoutDetailsText.text = _uiSb.ToString();
                    }
                }
            }

            // 6. Refresh Procedural Texture2D Graphs (~1 Hz / every 2nd HUD tick to stay ultra-light)
            _graphRefreshCounter++;
            if (_graphRefreshCounter >= 2)
            {
                _graphRefreshCounter = 0;
                if (_powerHrGraphRenderer != null && a != null && p != null)
                {
                    _powerHrGraphRenderer.RenderPowerAndHrGraph(a, p.FtpWatts, p.MaxHeartRateBpm);
                }
                if (_elevationProfileRenderer != null)
                {
                    _controller.SampleLookaheadProfile(
                        _elevAlts, _elevGrades,
                        _archPositions, _archIsKom, out int archCount,
                        _pacerPositions, out int pacerCount,
                        windowMeters: 3000.0f);
                    _elevationProfileRenderer.RenderElevationProfile(
                        _elevAlts, _elevGrades, ElevProfileSamples,
                        _archPositions, _archIsKom, archCount,
                        _pacerPositions, pacerCount);
                }
            }

            // 7. Bottom Status Banner & Leaderboard
            if (_hudBannerText != null)
            {
                if (!_controller.IsSimulatorMode && !_controller.IsAnyPowerSourceConnected)
                {
                    _hudBannerText.text = "Aucun home-trainer connecté (0 W) — CAPTEURS (B) pour connecter ton Geoid VE200";
                    _hudBannerText.color = ZwiftOrange;
                }
                else
                {
                    string mode = _controller.IsWorkoutActive
                        ? $"WORKOUT ERG · Cible {_controller.WorkoutTargetWatts:F0} W"
                        : $"SIM (Diff {(p != null ? p.TrainerDifficulty * 100f : 100f):F0}%)";
                    _hudBannerText.text = $"{mode}  |  Lvl {_controller.PlayerLevel} · {_controller.PlayerXp} XP · {_controller.CurrentFps:F0} FPS  |  [K] Carte 2D  [P] Profil  [F] Fin & .FIT";
                    _hudBannerText.color = Color.white;
                }
            }

            if (_hudLeaderboardText != null)
            {
                _hudLeaderboardText.text = _controller.BuildNearbyRidersSummary();
            }

            if (_hudPowerUpBtnText != null && _controller.PowerUpSystem != null)
            {
                CyclingPowerUpSystem pu = _controller.PowerUpSystem;
                if (pu.ActivePowerUp != CyclingPowerUpKind.None)
                {
                    _hudPowerUpBtnText.text = $"{pu.GetHudActionLabel()} · {pu.ActiveRemainingSeconds:F0}s";
                    if (_hudPowerUpBtnBg != null) _hudPowerUpBtnBg.color = AccentGreen;
                }
                else if (pu.HeldPowerUp != CyclingPowerUpKind.None)
                {
                    _hudPowerUpBtnText.text = pu.GetHudActionLabel();
                    if (_hudPowerUpBtnBg != null) _hudPowerUpBtnBg.color = ZwiftOrange;
                }
                else
                {
                    _hudPowerUpBtnText.text = pu.GetHudActionLabel();
                    if (_hudPowerUpBtnBg != null) _hudPowerUpBtnBg.color = ProUiThemeKit.BgHudSubBox;
                }
            }
        }

        private static float ParseFloatInvariant(string s, float fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            string normalized = s.Trim().Replace(',', '.');
            return float.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : fallback;
        }

        // =====================================================================
        // UI PRIMITIVE HELPERS
        // =====================================================================

        private InputField CreateLabeledInput(Transform parent, string label, string defaultValue, float xMin, float xMax, float topY, float bottomY)
        {
            GameObject holder = CreatePanel(parent, $"Field_{label}", Color.clear,
                new Vector2(xMin, 1f), new Vector2(xMax, 1f), new Vector2(10f, bottomY), new Vector2(-10f, topY), ProSurfaceStyle.Flat);

            GameObject lblBox = CreatePanel(holder.transform, "Lbl", Color.clear,
                new Vector2(0f, 0.56f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Flat);
            CreateText(lblBox.transform, "T", label, 11, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            GameObject inputObj = CreatePanel(holder.transform, "Input", ProUiThemeKit.BgInputField,
                new Vector2(0f, 0f), new Vector2(1f, 0.54f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Input);

            GameObject txtHolder = CreatePanel(inputObj.transform, "Text", Color.clear,
                Vector2.zero, Vector2.one, new Vector2(10f, 2f), new Vector2(-10f, -2f), ProSurfaceStyle.Flat);
            Text inputText = CreateText(txtHolder.transform, "T", defaultValue, 14, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            InputField field = inputObj.AddComponent<InputField>();
            field.textComponent = inputText;
            field.text = defaultValue;
            return field;
        }

        private void CreateHeader(Transform parent, string title, string subtitle)
        {
            GameObject tBox = CreatePanel(parent, "HeaderTitle", Color.clear, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -34f), Vector2.zero, ProSurfaceStyle.Flat);
            Text titleTxt = CreateText(tBox.transform, "T", title, 21, FontStyle.Bold, ProUiThemeKit.TextPrimary, TextAnchor.MiddleLeft);
            ProUiThemeKit.AddTextLegibilityShadow(titleTxt);

            GameObject sBox = CreatePanel(parent, "HeaderSub", Color.clear, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -62f), new Vector2(0f, -34f), ProSurfaceStyle.Flat);
            CreateText(sBox.transform, "S", subtitle, 12, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);
        }

        private GameObject CreatePanel(Transform parent, string name, Color bgColor, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, ProSurfaceStyle style = ProSurfaceStyle.Card)
        {
            GameObject obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            RectTransform rt = obj.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            if (bgColor.a > 0.001f)
            {
                Image img = obj.AddComponent<Image>();
                if (_themeKit != null) _themeKit.ApplySurface(img, bgColor, style);
                else img.color = bgColor;
            }
            return obj;
        }

        private Text CreateText(Transform parent, string name, string content, int fontSize, FontStyle style, Color color, TextAnchor alignment)
        {
            GameObject obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            RectTransform rt = obj.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            Text txt = obj.AddComponent<Text>();
            txt.font = _font;
            txt.text = content;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = alignment;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            return txt;
        }

        private Button CreateButton(Transform parent, string name, Color bgColor, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, string label, int fontSize, out Text labelText)
        {
            GameObject obj = CreatePanel(parent, name, bgColor, anchorMin, anchorMax, offsetMin, offsetMax, ProSurfaceStyle.Button);
            Button btn = obj.AddComponent<Button>();
            btn.targetGraphic = obj.GetComponent<Image>();
            ProUiThemeKit.ApplyProButtonColors(btn, bgColor);
            labelText = CreateText(obj.transform, "Label", label, fontSize, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            return btn;
        }

        private Button CreatePillButton(Transform parent, string name, Color bgColor, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, string label, int fontSize, out Text labelText)
        {
            GameObject obj = CreatePanel(parent, name, bgColor, anchorMin, anchorMax, offsetMin, offsetMax, ProSurfaceStyle.Pill);
            Button btn = obj.AddComponent<Button>();
            btn.targetGraphic = obj.GetComponent<Image>();
            ProUiThemeKit.ApplyProButtonColors(btn, bgColor);
            labelText = CreateText(obj.transform, "Label", label, fontSize, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            return btn;
        }
    }
}
