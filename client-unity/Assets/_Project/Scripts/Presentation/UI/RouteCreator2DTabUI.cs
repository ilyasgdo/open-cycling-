using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using Velo.Core.Data.Routes;
using Velo.Presentation.Data;
using Velo.Presentation.Sandbox;
using Velo.Procedural.Map2D;

namespace Velo.Presentation.UI
{
    /// <summary>
    /// Modular UI controller for the Sprint C "CARTE 2D → 3D" tab:
    /// - Interactive OpenStreetMap / OpenTopoMap slippy map (pan, zoom, click to place waypoints)
    /// - Real Nominatim place search + iconic French cycling climb presets
    /// - Real OSRM cycling road snapping + AWS Terrarium DEM elevation preview + 2D profile graph
    /// - 1-click "GÉNÉRER EN 3D & ROULER" -> saves to "Mes Parcours" + launches 3D world
    /// - 1-click native macOS `.gpx` / `.fit` file importer
    /// </summary>
    public sealed class RouteCreator2DTabUI : IDisposable
    {
        private static readonly Color BgCard = ProUiThemeKit.BgCard;
        private static readonly Color BgCardSelected = ProUiThemeKit.BgCardSelected;
        private static readonly Color ZwiftOrange = ProUiThemeKit.CorsaOrange;
        private static readonly Color AccentBlue = ProUiThemeKit.ElectricCyan;
        private static readonly Color AccentGreen = ProUiThemeKit.EmeraldGreen;
        private static readonly Color AccentRed = ProUiThemeKit.CrimsonRed;
        private static readonly Color MutedText = ProUiThemeKit.TextMuted;

        private readonly MainRideController _controller;
        private readonly Font _font;
        private readonly ProUiThemeKit _themeKit;
        private readonly Action _onRouteGeneratedAndReadyToRide;
        private readonly Action _onCustomRoutesChanged;
        private readonly RoutePlanner2DService _planner = new RoutePlanner2DService();

        private InteractiveMap2DWidget _mapWidget;
        private HudGraphRenderer _elevPreviewRenderer;
        private readonly float[] _previewAlts = new float[64];
        private readonly float[] _previewGrades = new float[64];

        private InputField _searchInput;
        private InputField _routeNameInput;
        private Text _mapInfoFooterText;
        private Text _styleToggleBtnText;
        private Text _statsText;
        private Text _statusText;
        private Text _generateBtnText;

        private RoutePackage _previewPackage;
        private CancellationTokenSource _previewCts;
        private bool _isGenerating3D;
        private bool _usedRealRouting;
        private bool _usedRealDem;

        public bool HasEnoughWaypoints => _planner.Waypoints.Count >= 2;
        public void TriggerGenerate3DAndRide() => OnGenerate3DClicked();

        public RouteCreator2DTabUI(
            MainRideController controller,
            Font font,
            Action onRouteGeneratedAndReadyToRide,
            Action onCustomRoutesChanged,
            ProUiThemeKit themeKit = null)
        {
            _controller = controller;
            _font = themeKit != null ? themeKit.Font : font;
            _themeKit = themeKit;
            _onRouteGeneratedAndReadyToRide = onRouteGeneratedAndReadyToRide;
            _onCustomRoutesChanged = onCustomRoutesChanged;
            _elevPreviewRenderer = new HudGraphRenderer(240, 82);
        }

        public GameObject BuildTab(Transform parent)
        {
            GameObject panel = CreatePanel(parent, "MapCreator2DTab", Color.clear, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            // Header
            GameObject tBox = CreatePanel(panel.transform, "HdrT", Color.clear, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -32f), Vector2.zero);
            CreateText(tBox.transform, "T", "CRÉER UN PARCOURS SUR LA CARTE 2D → TERRAIN 3D RÉEL", 19, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);
            GameObject sBox = CreatePanel(panel.transform, "HdrS", Color.clear, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -54f), new Vector2(0f, -32f));
            CreateText(sBox.transform, "S", "Clique sur la carte pour poser tes points · Glisser = déplacer · Molette = zoom · Routage vélo OSRM + Relief DEM 30m + Biomes OSM", 12, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);

            // Search & Quick Iconic Presets Bar
            GameObject searchBar = CreatePanel(panel.transform, "SearchBar", BgCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -100f), new Vector2(0f, -58f));

            _searchInput = CreateCompactInput(searchBar.transform, "Rechercher lieu (Alpe d'Huez, Ventoux, Paris...)", 0.01f, 0.34f);
            Button searchBtn = CreateButton(searchBar.transform, "SearchGoBtn", AccentBlue,
                new Vector2(0.35f, 0.14f), new Vector2(0.46f, 0.86f), Vector2.zero, Vector2.zero, "CHERCHER", 11, out _);
            searchBtn.onClick.AddListener(OnSearchClicked);

            // Quick 1-click cycling presets
            string[] presetShortNames = { "Alpe d'Huez", "Ventoux", "Galibier", "Tourmalet", "Paris" };
            for (int i = 0; i < presetShortNames.Length; i++)
            {
                int idx = i;
                float x0 = 0.475f + i * 0.103f;
                float x1 = x0 + 0.097f;
                Button pb = CreateButton(searchBar.transform, $"Preset_{i}", BgCardSelected,
                    new Vector2(x0, 0.14f), new Vector2(x1, 0.86f), Vector2.zero, Vector2.zero, presetShortNames[i], 10, out _);
                pb.onClick.AddListener(() => JumpToPreset(idx));
            }

            // Left Area (63%): Interactive Slippy Map Widget
            GameObject mapFrame = CreatePanel(panel.transform, "MapFrame", new Color(0.08f, 0.11f, 0.17f, 1f),
                new Vector2(0f, 1f), new Vector2(0.63f, 1f), new Vector2(0f, -536f), new Vector2(0f, -108f));

            GameObject mapRawObj = CreatePanel(mapFrame.transform, "InteractiveMapRawImg", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(6f, 30f), new Vector2(-6f, -6f));
            RawImage mapRaw = mapRawObj.AddComponent<RawImage>();
            _mapWidget = mapRawObj.AddComponent<InteractiveMap2DWidget>();
            _mapWidget.Initialize(mapRaw, _controller != null ? _controller.MapTileCacheDirectory : string.Empty);
            _mapWidget.MapClicked += OnMapClicked;
            _mapWidget.ViewChanged += RefreshMapFooter;

            // Overlaid Map Controls (Top-Right of map: +, -, TOPO/OSM)
            Button zoomInBtn = CreateButton(mapFrame.transform, "ZoomInBtn", new Color(0.06f, 0.09f, 0.15f, 0.90f),
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-42f, -42f), new Vector2(-12f, -12f), "+", 18, out _);
            zoomInBtn.onClick.AddListener(() => _mapWidget.AdjustZoom(1));

            Button zoomOutBtn = CreateButton(mapFrame.transform, "ZoomOutBtn", new Color(0.06f, 0.09f, 0.15f, 0.90f),
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-42f, -76f), new Vector2(-12f, -46f), "−", 18, out _);
            zoomOutBtn.onClick.AddListener(() => _mapWidget.AdjustZoom(-1));

            Button styleBtn = CreateButton(mapFrame.transform, "MapStyleBtn", new Color(0.06f, 0.09f, 0.15f, 0.90f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -40f), new Vector2(148f, -12f), _mapWidget.StyleShortLabel, 11, out _styleToggleBtnText);
            styleBtn.onClick.AddListener(() =>
            {
                _mapWidget.ToggleStyle();
                _styleToggleBtnText.text = _mapWidget.StyleShortLabel;
            });

            // Footer coords + zoom readout
            GameObject footerBox = CreatePanel(mapFrame.transform, "MapFooter", Color.clear,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(10f, 4f), new Vector2(-10f, 26f));
            _mapInfoFooterText = CreateText(footerBox.transform, "T", "", 11, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);
            RefreshMapFooter();

            // Right Area (35%): Route Tools, Live Elevation Preview & Generate 3D CTA
            GameObject sideCard = CreatePanel(panel.transform, "MapInspectorCard", BgCard,
                new Vector2(0.645f, 1f), new Vector2(1f, 1f), new Vector2(0f, -536f), new Vector2(0f, -108f));

            GameObject nameLbl = CreatePanel(sideCard.transform, "NameLbl", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -26f), new Vector2(-12f, -6f));
            CreateText(nameLbl.transform, "T", "NOM DU PARCOURS :", 11, FontStyle.Bold, MutedText, TextAnchor.MiddleLeft);

            GameObject nameRow = CreatePanel(sideCard.transform, "NameRow", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(8f, -58f), new Vector2(-8f, -26f));
            _routeNameInput = CreateCompactInput(nameRow.transform, "Mon Parcours 3D", 0f, 1f);
            _routeNameInput.text = "Mon Parcours 3D";

            // Waypoint Editing Buttons (2x2)
            Button undoBtn = CreateButton(sideCard.transform, "UndoPtBtn", BgCardSelected,
                new Vector2(0.03f, 1f), new Vector2(0.485f, 1f), new Vector2(0f, -96f), new Vector2(0f, -64f), "↩ ANNULER PT", 11, out _);
            undoBtn.onClick.AddListener(OnUndoClicked);

            Button loopBtn = CreateButton(sideCard.transform, "CloseLoopBtn", BgCardSelected,
                new Vector2(0.515f, 1f), new Vector2(0.97f, 1f), new Vector2(0f, -96f), new Vector2(0f, -64f), "↻ FERMER BOUCLE", 11, out _);
            loopBtn.onClick.AddListener(OnCloseLoopClicked);

            Button clearBtn = CreateButton(sideCard.transform, "ClearPtsBtn", new Color(0.32f, 0.14f, 0.16f, 1f),
                new Vector2(0.03f, 1f), new Vector2(0.485f, 1f), new Vector2(0f, -132f), new Vector2(0f, -100f), "✕ EFFACER", 11, out _);
            clearBtn.onClick.AddListener(OnClearClicked);

            Button previewBtn = CreateButton(sideCard.transform, "CalcReliefBtn", AccentBlue,
                new Vector2(0.515f, 1f), new Vector2(0.97f, 1f), new Vector2(0f, -132f), new Vector2(0f, -100f), "⛰ CALCULER RELIEF", 11, out _);
            previewBtn.onClick.AddListener(() => _ = RecalculatePreviewAsync(fetchNetwork: true));

            // Live Route Metrics
            GameObject statsBox = CreatePanel(sideCard.transform, "StatsBox", new Color(0.07f, 0.10f, 0.16f, 0.95f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -214f), new Vector2(-10f, -140f));
            GameObject statsTxtBox = CreatePanel(statsBox.transform, "T", Color.clear, Vector2.zero, Vector2.one, new Vector2(10f, 6f), new Vector2(-10f, -6f));
            _statsText = CreateText(statsTxtBox.transform, "L", "", 12, FontStyle.Bold, Color.white, TextAnchor.UpperLeft);

            // 2D Elevation Profile Preview Graph
            GameObject elevBox = CreatePanel(sideCard.transform, "ElevPreviewBox", new Color(0.07f, 0.10f, 0.16f, 0.95f),
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -308f), new Vector2(-10f, -220f));
            GameObject elevRawObj = CreatePanel(elevBox.transform, "ElevRaw", Color.clear, Vector2.zero, Vector2.one, new Vector2(4f, 4f), new Vector2(-4f, -4f));
            RawImage elevRaw = elevRawObj.AddComponent<RawImage>();
            elevRaw.texture = _elevPreviewRenderer.Texture;

            // Status / Progress text
            GameObject stBox = CreatePanel(sideCard.transform, "StatusBox", Color.clear,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -346f), new Vector2(-10f, -312f));
            _statusText = CreateText(stBox.transform, "L", "Clique 2+ points sur la carte pour tracer ta route.", 11, FontStyle.Normal, MutedText, TextAnchor.MiddleLeft);

            // Big Orange CTA: GENERATE 3D & RIDE
            Button genBtn = CreateButton(sideCard.transform, "Generate3DBtn", ZwiftOrange,
                new Vector2(0.03f, 0f), new Vector2(0.97f, 0f), new Vector2(0f, 46f), new Vector2(0f, 82f),
                "GÉNÉRER EN 3D & ROULER  ▶", 13, out _generateBtnText);
            genBtn.onClick.AddListener(OnGenerate3DClicked);

            // Quick Import GPX / FIT button
            Button importBtn = CreateButton(sideCard.transform, "ImportGpxFitBtn", AccentGreen,
                new Vector2(0.03f, 0f), new Vector2(0.97f, 0f), new Vector2(0f, 8f), new Vector2(0f, 40f),
                "IMPORTER UN FICHIER .GPX / .FIT", 12, out _);
            importBtn.onClick.AddListener(OnImportGpxFitClicked);

            RefreshStatsDisplay();
            return panel;
        }

        private void JumpToPreset(int index)
        {
            if (index < 0 || index >= RoutePlanner2DService.IconicCyclingPresets.Length) return;
            PlaceSearchResult p = RoutePlanner2DService.IconicCyclingPresets[index];
            _mapWidget.CenterOn(p.LatitudeDeg, p.LongitudeDeg, 13);
            if (_routeNameInput != null) _routeNameInput.text = p.DisplayName;
            SetStatus($"Carte centrée sur {p.DisplayName}. Clique pour poser ton tracé !", AccentBlue);
        }

        private async void OnSearchClicked()
        {
            if (_searchInput == null || string.IsNullOrWhiteSpace(_searchInput.text)) return;
            string q = _searchInput.text.Trim();
            SetStatus($"Recherche de « {q} » (Nominatim OSM)…", ZwiftOrange);

            List<PlaceSearchResult> results = await RoutePlanner2DService.SearchPlaceAsync(q);
            if (results.Count > 0)
            {
                PlaceSearchResult top = results[0];
                _mapWidget.CenterOn(top.LatitudeDeg, top.LongitudeDeg, 13);
                if (_routeNameInput != null) _routeNameInput.text = q;
                SetStatus($"Trouvé : {top.DisplayName}", AccentGreen);
            }
            else
            {
                SetStatus($"Lieu introuvable : « {q} » (vérifie la connexion ou utilise un preset).", AccentRed);
            }
        }

        private void CancelPendingPreview()
        {
            if (_previewCts != null)
            {
                try { _previewCts.Cancel(); } catch (Exception) { }
                _previewCts.Dispose();
                _previewCts = null;
            }
        }

        private void OnMapClicked(double lat, double lon)
        {
            if (_isGenerating3D) return;
            _planner.AddWaypoint(lat, lon, 0.0);
            _previewPackage = null;
            _mapWidget.SetRouteOverlay(_planner.Waypoints, null);

            if (_planner.Waypoints.Count >= 2)
            {
                _ = RecalculatePreviewAsync(fetchNetwork: true);
            }
            else
            {
                SetStatus($"Point de départ posé ({lat:F4}, {lon:F4}). Clique un 2e point pour tracer la route !", AccentGreen);
                RefreshStatsDisplay();
            }
        }

        private void OnUndoClicked()
        {
            if (_isGenerating3D) return;
            CancelPendingPreview();
            _planner.UndoLastWaypoint();
            _previewPackage = null;
            _mapWidget.SetRouteOverlay(_planner.Waypoints, null);
            if (_planner.Waypoints.Count >= 2)
            {
                _ = RecalculatePreviewAsync(fetchNetwork: true);
            }
            else
            {
                RefreshStatsDisplay();
                SetStatus("Dernier point retiré.", MutedText);
            }
        }

        private void OnCloseLoopClicked()
        {
            if (_isGenerating3D) return;
            if (_planner.CloseLoop())
            {
                _ = RecalculatePreviewAsync(fetchNetwork: true);
            }
            else
            {
                SetStatus("Pose au moins 2 points distants pour fermer une boucle.", ZwiftOrange);
            }
        }

        private void OnClearClicked()
        {
            if (_isGenerating3D) return;
            CancelPendingPreview();
            _planner.ClearWaypoints();
            _previewPackage = null;
            _usedRealRouting = false;
            _usedRealDem = false;
            _mapWidget.SetRouteOverlay(_planner.Waypoints, null);
            RefreshStatsDisplay();
            SetStatus("Tracé effacé. Clique sur la carte pour recommencer.", MutedText);
        }

        private async Task RecalculatePreviewAsync(bool fetchNetwork)
        {
            if (_planner.Waypoints.Count < 2)
            {
                RefreshStatsDisplay();
                return;
            }

            CancelPendingPreview();
            _previewCts = new CancellationTokenSource();
            CancellationToken ct = _previewCts.Token;

            try
            {
                string routeName = _routeNameInput != null && !string.IsNullOrWhiteSpace(_routeNameInput.text)
                    ? _routeNameInput.text.Trim()
                    : "Parcours Carte 2D";

                SetStatus(fetchNetwork ? "1/2 Routage vélo OSRM…" : "Calcul du tracé…", ZwiftOrange);
                RoutePackage pkg = await _planner.BuildRoutedPackageAsync(routeName, allowNetworkRouting: fetchNetwork, ct: ct);
                if (ct.IsCancellationRequested) return;

                _usedRealRouting = fetchNetwork && pkg.TrackPoints.Count > _planner.Waypoints.Count;
                _mapWidget.SetRouteOverlay(_planner.Waypoints, pkg.TrackPoints);

                _usedRealDem = false;
                if (fetchNetwork && _controller != null)
                {
                    SetStatus("2/2 Téléchargement du relief réel (DEM Terrarium 30m)…", ZwiftOrange);
                    _usedRealDem = await _controller.EnrichPreviewTrackDemAsync(pkg.TrackPoints);
                    if (ct.IsCancellationRequested) return;
                    if (_usedRealDem)
                    {
                        pkg = GpxRouteImporter.BuildBasePackage(routeName, pkg.TrackPoints);
                    }
                }

                _previewPackage = pkg;
                RenderElevationPreview(_previewPackage);
                RefreshStatsDisplay();
                SetStatus(
                    _usedRealDem
                        ? "Tracé & relief réel prêts ✓ — clique sur GÉNÉRER EN 3D & ROULER !"
                        : "Tracé prêt (mode hors-ligne / sans DEM) — prêt à générer en 3D !",
                    AccentGreen);
            }
            catch (OperationCanceledException)
            {
                // Superseded cleanly by newer click
            }
            catch (Exception ex)
            {
                SetStatus($"Erreur calcul tracé : {ex.Message}", AccentRed);
            }
        }

        private async void OnGenerate3DClicked()
        {
            if (_isGenerating3D || _controller == null) return;
            if (_planner.Waypoints.Count < 2)
            {
                SetStatus("Pose au moins 2 points sur la carte avant de générer le monde 3D !", AccentRed);
                return;
            }

            CancelPendingPreview();
            _isGenerating3D = true;
            if (_generateBtnText != null) _generateBtnText.text = "GÉNÉRATION 3D EN COURS…";
            try
            {
                string routeName = _routeNameInput != null && !string.IsNullOrWhiteSpace(_routeNameInput.text)
                    ? _routeNameInput.text.Trim()
                    : "Parcours Carte 2D";

                RoutePackage basePkg = _previewPackage;
                if (basePkg == null || basePkg.TrackPoints == null || basePkg.TrackPoints.Count < 2)
                {
                    SetStatus("1/3 Routage vélo OSRM…", ZwiftOrange);
                    basePkg = await _planner.BuildRoutedPackageAsync(routeName, allowNetworkRouting: true);
                }
                basePkg.Summary.Name = routeName;

                SavedCustomRouteEntry saved = await _controller.GenerateAndLoadCustom2DRouteAsync(
                    basePkg,
                    sourceKind: "2D Map",
                    allowNetworkApis: true,
                    onProgress: msg => SetStatus(msg, ZwiftOrange));

                if (saved != null)
                {
                    SetStatus($"Parcours « {saved.Name} » généré et sauvegardé dans Mes Parcours ✓", AccentGreen);
                    _onCustomRoutesChanged?.Invoke();
                    _onRouteGeneratedAndReadyToRide?.Invoke();
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Erreur génération 3D : {ex.Message}", AccentRed);
                Debug.LogException(ex);
            }
            finally
            {
                _isGenerating3D = false;
                if (_generateBtnText != null) _generateBtnText.text = "GÉNÉRER EN 3D & ROULER  ▶";
            }
        }

        public async void OnImportGpxFitClicked()
        {
            if (_isGenerating3D || _controller == null) return;

            string chosenPath = CustomRoutesLibrary.TryOpenMacOsGpxFitFilePicker();
            if (string.IsNullOrEmpty(chosenPath))
            {
                int scanned = _controller.CustomRoutes != null ? _controller.CustomRoutes.ScanUserImportFolder() : 0;
                if (scanned > 0)
                {
                    _onCustomRoutesChanged?.Invoke();
                    SetStatus($"{scanned} fichier(s) GPX/FIT importé(s) depuis ~/Documents/VELO/Routes ✓", AccentGreen);
                }
                else
                {
                    string folder = _controller.CustomRoutes != null ? _controller.CustomRoutes.UserImportFolder : "~/Documents/VELO/Routes";
                    SetStatus($"Aucun fichier choisi. Tu peux aussi déposer tes .gpx/.fit dans : {folder}", MutedText);
                }
                return;
            }

            _isGenerating3D = true;
            try
            {
                SavedCustomRouteEntry saved = await _controller.ImportGpxOrFitAndLoadAsync(
                    chosenPath,
                    msg => SetStatus(msg, ZwiftOrange));
                if (saved != null)
                {
                    SetStatus($"Importé & généré en 3D : {saved.Name} ({saved.DistanceKm:F1} km · D+ {saved.ElevationGainMeters:F0} m) ✓", AccentGreen);
                    _onCustomRoutesChanged?.Invoke();
                    _onRouteGeneratedAndReadyToRide?.Invoke();
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Import échoué : {ex.Message}", AccentRed);
            }
            finally
            {
                _isGenerating3D = false;
            }
        }

        private void RenderElevationPreview(RoutePackage pkg)
        {
            if (_elevPreviewRenderer == null || pkg == null || pkg.TrackPoints == null || pkg.TrackPoints.Count < 2)
            {
                return;
            }

            IReadOnlyList<GeoPoint> pts = pkg.TrackPoints;
            int n = pts.Count;
            int outLen = _previewAlts.Length;
            for (int i = 0; i < outLen; i++)
            {
                float t = (float)i / (outLen - 1);
                int idx = Mathf.Clamp(Mathf.RoundToInt(t * (n - 1)), 0, n - 1);
                _previewAlts[i] = (float)pts[idx].ElevationMeters;

                int prevIdx = Mathf.Max(0, idx - 1);
                int nextIdx = Mathf.Min(n - 1, idx + 1);
                double d = GpxRouteImporter.HaversineMeters(
                    pts[prevIdx].LatitudeDeg, pts[prevIdx].LongitudeDeg,
                    pts[nextIdx].LatitudeDeg, pts[nextIdx].LongitudeDeg);
                double dh = pts[nextIdx].ElevationMeters - pts[prevIdx].ElevationMeters;
                _previewGrades[i] = d > 1.0 ? Mathf.Clamp((float)((dh / d) * 100.0), -25.0f, 25.0f) : 0.0f;
            }

            _elevPreviewRenderer.RenderElevationProfile(_previewAlts, _previewGrades, outLen, null, null, 0, null, 0);
        }

        private void RefreshStatsDisplay()
        {
            if (_statsText == null) return;
            if (_previewPackage == null || _previewPackage.Summary == null)
            {
                _statsText.text =
                    $"Points placés : {_planner.Waypoints.Count}\n" +
                    "Distance : -- km   ·   D+ : -- m\n" +
                    "Pente max : -- %   ·   Profil 2D en attente";
                return;
            }

            RouteSummary s = _previewPackage.Summary;
            string srcTag = (_usedRealRouting ? "OSRM ✓" : "Direct") + " · " + (_usedRealDem ? "DEM 30m ✓" : "Synthèse");
            _statsText.text =
                $"Points : {_planner.Waypoints.Count} ({_previewPackage.TrackPoints.Count} pts route)  [{srcTag}]\n" +
                $"Distance : {s.TotalDistanceMeters * 0.001:F2} km   ·   Dénivelé D+ : {s.ElevationGainMeters:F0} m\n" +
                $"Pente Max : {s.MaxGrade * 100.0f:+0.0;-0.0;0.0} %   ·   Pente Min : {s.MinGrade * 100.0f:+0.0;-0.0;0.0} %";
        }

        private void RefreshMapFooter()
        {
            if (_mapInfoFooterText == null || _mapWidget == null) return;
            string tileInfo = _mapWidget.LoadedTilesCount > 0 ? $"Tuiles : {_mapWidget.LoadedTilesCount} ✓" : "Chargement carte…";
            _mapInfoFooterText.text = string.Format(
                CultureInfo.InvariantCulture,
                "{0:F4}°, {1:F4}°  ·  Zoom {2}  ·  {3}  ·  Clic = point · Glisser = déplacer",
                _mapWidget.CenterLat, _mapWidget.CenterLon, _mapWidget.Zoom, tileInfo);
        }

        private void SetStatus(string msg, Color color)
        {
            if (_statusText == null) return;
            _statusText.text = msg;
            _statusText.color = color;
        }

        public void Dispose()
        {
            CancelPendingPreview();
            if (_mapWidget != null)
            {
                _mapWidget.MapClicked -= OnMapClicked;
                _mapWidget.ViewChanged -= RefreshMapFooter;
            }
            _elevPreviewRenderer?.Dispose();
        }

        // =====================================================================
        // COMPACT UI PRIMITIVE HELPERS
        // =====================================================================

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

        private InputField CreateCompactInput(Transform parent, string placeholder, float xMin, float xMax)
        {
            GameObject inputObj = CreatePanel(parent, "InputField", ProUiThemeKit.BgInputField,
                new Vector2(xMin, 0.12f), new Vector2(xMax, 0.88f), Vector2.zero, Vector2.zero, ProSurfaceStyle.Input);

            GameObject phHolder = CreatePanel(inputObj.transform, "Placeholder", Color.clear, Vector2.zero, Vector2.one, new Vector2(10f, 2f), new Vector2(-10f, -2f));
            Text phText = CreateText(phHolder.transform, "P", placeholder, 12, FontStyle.Italic, MutedText, TextAnchor.MiddleLeft);

            GameObject txtHolder = CreatePanel(inputObj.transform, "Text", Color.clear, Vector2.zero, Vector2.one, new Vector2(10f, 2f), new Vector2(-10f, -2f));
            Text inputText = CreateText(txtHolder.transform, "T", "", 13, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);

            InputField field = inputObj.AddComponent<InputField>();
            field.textComponent = inputText;
            field.placeholder = phText;
            return field;
        }
    }
}
