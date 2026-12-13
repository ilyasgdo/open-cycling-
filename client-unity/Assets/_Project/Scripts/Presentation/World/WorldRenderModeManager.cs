using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Presentation.World
{
    /// <summary>
    /// Central coordinator enabling live real-time comparison between:
    /// 1. `WorldRenderMode.Procedural`: full procedural terrain, OSM buildings, vegetation, waterways &amp; road.
    /// 2. `WorldRenderMode.CesiumGoogleHybrid`: Google Photorealistic 3D Tiles via Cesium ion (asset 2275207)
    ///    with a Douglas-Peucker `CesiumCartographicPolygon` corridor cutout (~13 m wide) + automatic
    ///    EGM96-to-WGS84 geodetic height calibration, combined with our smoothed procedural PBR road ribbon,
    ///    sloped gravel/grass shoulder skirt, spline &amp; 60 Hz cycling physics!
    /// </summary>
    public sealed class WorldRenderModeManager : MonoBehaviour
    {
        public const long GooglePhotorealistic3DTilesAssetId = 2275207L;

        [Header("Mode de rendu Monde 3D")]
        [SerializeField] private WorldRenderMode _renderMode = WorldRenderMode.Procedural;

        [Header("Cesium + Google Photorealistic 3D Tiles")]
        [SerializeField] private long _ionAssetId = GooglePhotorealistic3DTilesAssetId;
        [SerializeField, Range(4.5f, 12.0f)] private float _roadCorridorHalfWidthMeters = 6.5f;
        [SerializeField, Range(1.0f, 6.0f)] private float _corridorSimplifyToleranceMeters = 2.5f;
        [SerializeField] private bool _autoCalibrateEllipsoidHeight = true;
        [SerializeField, Range(-80.0f, 80.0f)] private float _manualHeightOffsetMeters = 0.0f;

        [Header("Harmonisation Atmosphère & Éclairage (Mode Hybride Google 3D)")]
        [SerializeField] private Color _hybridFogColor = new Color(0.72f, 0.82f, 0.92f, 1.0f);
        [SerializeField] private float _hybridFogDensity = 0.00038f;
        [SerializeField] private float _hybridCameraFarClip = 3500.0f;
        [SerializeField] private Color _hybridSunColor = new Color(1.0f, 0.97f, 0.92f, 1.0f);
        [SerializeField] private float _hybridSunIntensity = 1.32f;

        private ICesiumWorldBridge _cesiumBridge;
        private Transform _cesiumRoot;
        private Light _directionalLight;
        private string _cesiumIonToken = string.Empty;
        private RoutePackage _activePackage;
        private GeoProjectionEnu _activeProjection;
        private Action<WorldRenderMode> _onModeChangedCallback;
        private CancellationTokenSource _calibrationCts;

        // Cached procedural atmosphere values to restore cleanly when switching back to Procedural
        private bool _capturedBaselineAtmosphere;
        private bool _baseFogEnabled;
        private FogMode _baseFogMode;
        private Color _baseFogColor;
        private float _baseFogDensity;
        private Color _baseSunColor;
        private float _baseSunIntensity;
        private float _baseCameraFarClip = 2800.0f;
        private int _currentFocusTrackPointIndex;

        private WorldRenderMode _lastAppliedMode = WorldRenderMode.Procedural;
        private float _lastAppliedHeightOffset;

        public WorldRenderMode ActiveMode => _renderMode;
        public bool IsHybridActive => _renderMode == WorldRenderMode.CesiumGoogleHybrid;
        public bool IsCesiumPackageInstalled => CesiumBridgeRegistry.IsCesiumBridgeRegistered;
        public bool IsCorridorClippingEnabled => _cesiumBridge != null && _cesiumBridge.IsCorridorClippingEnabled;
        public bool IsCesiumHighDetail => _cesiumBridge != null && _cesiumBridge.IsHighDetailMode;
        public float CesiumLoadProgress01 => _cesiumBridge != null ? _cesiumBridge.LoadProgress01 : 0.0f;
        public int CesiumLoadedTileCount => _cesiumBridge != null ? _cesiumBridge.LoadedTileCount : 0;
        public float ManualHeightOffsetMeters => _manualHeightOffsetMeters;
        public float CalibratedGeoidOffsetMeters => _cesiumBridge != null ? _cesiumBridge.CalibratedGeoidOffsetMeters : 0.0f;
        public string CesiumStatusMessage => _cesiumBridge != null
            ? _cesiumBridge.StatusMessage
            : "Package com.cesium.unity non installé (Package Manager -> My Registries -> Cesium)";

        public void Initialize(Light directionalLight, Action<WorldRenderMode> onModeChanged)
        {
            _directionalLight = directionalLight;
            _onModeChangedCallback = onModeChanged;
            _cesiumIonToken = CesiumConfigLoader.LoadIonToken();

            if (!_capturedBaselineAtmosphere)
            {
                CaptureBaselineAtmosphere();
            }

            if (_cesiumRoot == null)
            {
                GameObject rootGo = new GameObject("CesiumGoogle3D_Root");
                rootGo.transform.SetParent(transform, false);
                _cesiumRoot = rootGo.transform;
            }

            if (_cesiumBridge == null && CesiumBridgeRegistry.IsCesiumBridgeRegistered)
            {
                _cesiumBridge = CesiumBridgeRegistry.CreateBridge();
                _cesiumBridge?.Initialize(_cesiumRoot, _cesiumIonToken, _ionAssetId);
            }

            _lastAppliedMode = _renderMode;
            _lastAppliedHeightOffset = _manualHeightOffsetMeters;
            ApplyAtmosphereForMode(_renderMode);
            _cesiumBridge?.SetActive(_renderMode == WorldRenderMode.CesiumGoogleHybrid);
        }

        public void OnRouteLoaded(RoutePackage package, GeoProjectionEnu projection)
        {
            _activePackage = package;
            _activeProjection = projection;

            if (_cesiumBridge == null || package == null || projection == null)
            {
                return;
            }

            List<float3> corridor = RoadCorridorPolygonBuilder.BuildLocalCorridorWindowEnu(
                package.TrackPoints,
                projection,
                focusIndex: _currentFocusTrackPointIndex,
                halfWidthMeters: _roadCorridorHalfWidthMeters,
                backMeters: 250.0f,
                aheadMeters: 850.0f,
                simplifyToleranceMeters: _corridorSimplifyToleranceMeters);

            _cesiumBridge.ConfigureForRoute(package, projection, corridor, _manualHeightOffsetMeters);
            _cesiumBridge.SetActive(_renderMode == WorldRenderMode.CesiumGoogleHybrid);

            if (_renderMode == WorldRenderMode.CesiumGoogleHybrid && _autoCalibrateEllipsoidHeight)
            {
                TriggerAutoCalibration();
            }
        }

        public void SetRenderMode(WorldRenderMode newMode)
        {
            if (_renderMode == newMode && _lastAppliedMode == newMode)
            {
                return;
            }

            _renderMode = newMode;
            _lastAppliedMode = newMode;

            bool hybrid = newMode == WorldRenderMode.CesiumGoogleHybrid;
            if (hybrid && _cesiumBridge == null && CesiumBridgeRegistry.IsCesiumBridgeRegistered)
            {
                _cesiumBridge = CesiumBridgeRegistry.CreateBridge();
                _cesiumBridge?.Initialize(_cesiumRoot, _cesiumIonToken, _ionAssetId);
                if (_activePackage != null && _activeProjection != null)
                {
                    OnRouteLoaded(_activePackage, _activeProjection);
                }
            }

            _cesiumBridge?.SetActive(hybrid);
            ApplyAtmosphereForMode(newMode);
            _onModeChangedCallback?.Invoke(newMode);

            if (hybrid && _autoCalibrateEllipsoidHeight && _cesiumBridge != null && _activePackage != null && _activeProjection != null)
            {
                TriggerAutoCalibration();
            }
        }

        public WorldRenderMode ToggleRenderMode()
        {
            WorldRenderMode next = _renderMode == WorldRenderMode.Procedural
                ? WorldRenderMode.CesiumGoogleHybrid
                : WorldRenderMode.Procedural;
            SetRenderMode(next);
            return next;
        }

        public void SetManualHeightOffset(float offsetMeters)
        {
            _manualHeightOffsetMeters = Mathf.Clamp(offsetMeters, -80.0f, 80.0f);
            _lastAppliedHeightOffset = _manualHeightOffsetMeters;
            _cesiumBridge?.SetManualHeightOffset(_manualHeightOffsetMeters);
        }

        public void NudgeManualHeightOffset(float deltaMeters)
        {
            SetManualHeightOffset(_manualHeightOffsetMeters + deltaMeters);
        }

        public bool ToggleCorridorClipping()
        {
            if (_cesiumBridge == null) return false;
            bool next = !_cesiumBridge.IsCorridorClippingEnabled;
            _cesiumBridge.SetCorridorClippingEnabled(next);
            return next;
        }

        public bool ToggleHighDetailMode()
        {
            if (_cesiumBridge == null) return false;
            bool next = !_cesiumBridge.IsHighDetailMode;
            _cesiumBridge.SetHighDetailMode(next);
            return next;
        }

        /// <summary>
        /// Slides the 1.1 km local road corridor cutout window along the GPX route as the cyclist rides
        /// (without triggering a full height recalibration), so COUPE ON always cuts right under the bike!
        /// </summary>
        public void SlideCorridorWindowAtRouteProgress(double routeProgress01)
        {
            if (_renderMode != WorldRenderMode.CesiumGoogleHybrid || _cesiumBridge == null || _activePackage == null || _activeProjection == null)
                return;
            if (_activePackage.TrackPoints == null || _activePackage.TrackPoints.Count < 2)
                return;

            double clamped = Math.Max(0.0, Math.Min(1.0, routeProgress01));
            _currentFocusTrackPointIndex = (int)Math.Round(clamped * (_activePackage.TrackPoints.Count - 1));
            if (!_cesiumBridge.IsCorridorClippingEnabled) return;

            List<float3> corridor = RoadCorridorPolygonBuilder.BuildLocalCorridorWindowEnu(
                _activePackage.TrackPoints,
                _activeProjection,
                focusIndex: _currentFocusTrackPointIndex,
                halfWidthMeters: _roadCorridorHalfWidthMeters,
                backMeters: 250.0f,
                aheadMeters: 850.0f,
                simplifyToleranceMeters: _corridorSimplifyToleranceMeters);
            _cesiumBridge.ConfigureForRoute(_activePackage, _activeProjection, corridor, _manualHeightOffsetMeters);
        }

        public void RecalibrateAtRouteProgress(double routeProgress01, bool resetManualOffset = false)
        {
            if (resetManualOffset)
            {
                _manualHeightOffsetMeters = 0.0f;
                _lastAppliedHeightOffset = 0.0f;
                _cesiumBridge?.SetManualHeightOffset(0.0f);
            }
            if (_activePackage != null && _activePackage.TrackPoints != null && _activePackage.TrackPoints.Count > 1)
            {
                double clamped = Math.Max(0.0, Math.Min(1.0, routeProgress01));
                _currentFocusTrackPointIndex = (int)Math.Round(clamped * (_activePackage.TrackPoints.Count - 1));
            }
            if (_renderMode == WorldRenderMode.CesiumGoogleHybrid && _cesiumBridge != null && _activePackage != null && _activeProjection != null)
            {
                List<float3> corridor = RoadCorridorPolygonBuilder.BuildLocalCorridorWindowEnu(
                    _activePackage.TrackPoints,
                    _activeProjection,
                    focusIndex: _currentFocusTrackPointIndex,
                    halfWidthMeters: _roadCorridorHalfWidthMeters,
                    backMeters: 250.0f,
                    aheadMeters: 850.0f,
                    simplifyToleranceMeters: _corridorSimplifyToleranceMeters);
                _cesiumBridge.ConfigureForRoute(_activePackage, _activeProjection, corridor, _manualHeightOffsetMeters);
                TriggerAutoCalibration();
            }
        }

        private void Update()
        {
            // Live Inspector responsiveness in Play Mode (0 B GC Alloc when unchanged!)
            if (_renderMode != _lastAppliedMode)
            {
                SetRenderMode(_renderMode);
            }
            if (Mathf.Abs(_manualHeightOffsetMeters - _lastAppliedHeightOffset) > 0.001f)
            {
                SetManualHeightOffset(_manualHeightOffsetMeters);
            }
        }

        private void TriggerAutoCalibration()
        {
            CancelCalibration();
            _calibrationCts = new CancellationTokenSource();
            _ = RunCalibrationSafeAsync(_calibrationCts.Token);
        }

        private async Task RunCalibrationSafeAsync(CancellationToken ct)
        {
            if (_cesiumBridge == null || _activePackage == null || _activeProjection == null) return;
            try
            {
                await _cesiumBridge.AutoCalibrateHeightAsync(
                    _activePackage,
                    _activeProjection,
                    _manualHeightOffsetMeters,
                    _currentFocusTrackPointIndex,
                    ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VELO Cesium] Auto-calibration altimétrique interrompue : {ex.Message}");
            }
        }

        private void CaptureBaselineAtmosphere()
        {
            _baseFogEnabled = RenderSettings.fog;
            _baseFogMode = RenderSettings.fogMode;
            _baseFogColor = RenderSettings.fogColor;
            _baseFogDensity = RenderSettings.fogDensity;
            if (Camera.main != null)
            {
                _baseCameraFarClip = Camera.main.farClipPlane;
            }
            if (_directionalLight != null)
            {
                _baseSunColor = _directionalLight.color;
                _baseSunIntensity = _directionalLight.intensity;
            }
            _capturedBaselineAtmosphere = true;
        }

        private void ApplyAtmosphereForMode(WorldRenderMode mode)
        {
            if (!_capturedBaselineAtmosphere) CaptureBaselineAtmosphere();

            if (mode == WorldRenderMode.CesiumGoogleHybrid)
            {
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.ExponentialSquared;
                RenderSettings.fogColor = _hybridFogColor;
                RenderSettings.fogDensity = _hybridFogDensity;
                if (Camera.main != null)
                {
                    Camera.main.farClipPlane = Mathf.Max(_baseCameraFarClip, _hybridCameraFarClip);
                }
                if (_directionalLight != null)
                {
                    _directionalLight.color = _hybridSunColor;
                    _directionalLight.intensity = _hybridSunIntensity;
                }
            }
            else
            {
                RenderSettings.fog = _baseFogEnabled;
                RenderSettings.fogMode = _baseFogMode;
                RenderSettings.fogColor = _baseFogColor;
                RenderSettings.fogDensity = _baseFogDensity;
                if (Camera.main != null)
                {
                    Camera.main.farClipPlane = _baseCameraFarClip;
                }
                if (_directionalLight != null)
                {
                    _directionalLight.color = _baseSunColor;
                    _directionalLight.intensity = _baseSunIntensity;
                }
            }
        }

        private void CancelCalibration()
        {
            if (_calibrationCts != null)
            {
                _calibrationCts.Cancel();
                _calibrationCts.Dispose();
                _calibrationCts = null;
            }
        }

        private void OnDestroy()
        {
            CancelCalibration();
            _cesiumBridge?.Dispose();
            _cesiumBridge = null;
        }
    }
}
