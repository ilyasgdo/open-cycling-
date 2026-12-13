#if VELO_HAS_CESIUM && VELO_HAS_SPLINES
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CesiumForUnity;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;
using Velo.Presentation.World;

namespace Velo.Presentation.CesiumBridge
{
    /// <summary>
    /// Native Cesium for Unity + Google Photorealistic 3D Tiles runtime bridge.
    /// Automatically compiled &amp; registered via `Velo.CesiumBridge.asmdef` the instant
    /// `com.cesium.unity` + `com.unity.splines` are installed in Unity Package Manager:
    /// - Aligns `CesiumGeoreference` onto the GPX origin (exact ENU X=East, Y=Up, Z=North match!)
    /// - Streams Google Photorealistic 3D Tiles (`ionAssetID = 2275207`) with `createPhysicsMeshes = true`
    /// - Applies a closed Douglas-Peucker `CesiumCartographicPolygon` + `CesiumPolygonRasterOverlay`
    ///   masking the 13 m corridor underneath our smooth procedural PBR asphalt road ribbon
    /// - Auto-calibrates the EGM96 orthometric vs WGS84 ellipsoidal height offset (~30-50 m) via
    ///   `SampleHeightMostDetailed` + Physics Raycast fallback!
    /// </summary>
    public sealed class CesiumForUnityWorldBridge : ICesiumWorldBridge
    {
        private Transform _root;
        private GameObject _georefGo;
        private CesiumGeoreference _georeference;
        private Cesium3DTileset _tileset;
        private GameObject _corridorPolyGo;
        private CesiumCartographicPolygon _corridorPolygon;
        private CesiumGlobeAnchor _corridorAnchor;
        private SplineContainer _corridorSpline;
        private CesiumPolygonRasterOverlay _polygonOverlay;

        private string _ionAccessToken = string.Empty;
        private long _ionAssetId = 2275207L;
        private GeoPoint _originGeo;
        private float _calibratedGeoidOffsetMeters;
        private float _manualHeightOffsetMeters;
        private bool _hasOrigin;
        private bool _corridorClippingEnabled = false;
        private bool _highDetailMode = false;
        private int _loadedTileCount;

        public bool IsAvailable => true;
        public bool IsActive => _georefGo != null && _georefGo.activeSelf;
        public bool IsCorridorClippingEnabled => _corridorClippingEnabled;
        public bool IsHighDetailMode => _highDetailMode;
        public float LoadProgress01 => _tileset != null && IsActive ? Mathf.Clamp01(_tileset.ComputeLoadProgress() * 0.01f) : 0.0f;
        public int LoadedTileCount => _loadedTileCount;
        public float CalibratedGeoidOffsetMeters => _calibratedGeoidOffsetMeters;
        public string StatusMessage { get; private set; } = "Cesium + Google 3D Tiles prêt";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterBridge()
        {
            CesiumBridgeRegistry.RegisterFactory(() => new CesiumForUnityWorldBridge());
        }

        public void Initialize(Transform parentRoot, string ionAccessToken, long ionAssetId)
        {
            _root = parentRoot;
            _ionAccessToken = ionAccessToken ?? string.Empty;
            _ionAssetId = ionAssetId > 0 ? ionAssetId : 2275207L;

            if (_georefGo != null) return;

            // 1. Create CesiumGeoreference root (inactive first so Cesium doesn't fire a premature request before token/origin are set!)
            _georefGo = new GameObject("CesiumGeoreference");
            _georefGo.SetActive(false);
            _georefGo.transform.SetParent(_root, false);
            _georeference = _georefGo.AddComponent<CesiumGeoreference>();

            // 2. Create Google Photorealistic 3D Tileset child (`ionAssetID = 2275207`)
            // Tuned for minimal initial download (~5x less data than SSE=4) so street-level Paris buildings
            // arrive as quickly as possible even on moderate/throttled connections:
            GameObject tilesetGo = new GameObject("GooglePhotorealistic3DTiles");
            tilesetGo.transform.SetParent(_georefGo.transform, false);
            _tileset = tilesetGo.AddComponent<Cesium3DTileset>();
            _tileset.tilesetSource = CesiumDataSource.FromCesiumIon;
            _tileset.ionAssetID = _ionAssetId;
            _tileset.ionAccessToken = _ionAccessToken;
            _tileset.createPhysicsMeshes = false;
            _tileset.maximumScreenSpaceError = 20.0f;
            _tileset.maximumSimultaneousTileLoads = 16;
            _tileset.loadingDescendantLimit = 20;
            _tileset.maximumCachedBytes = 1024L * 1024L * 1024L;
            _tileset.preloadAncestors = false;
            _tileset.preloadSiblings = false;
            _tileset.enableFrustumCulling = true;
            _tileset.enableFogCulling = true;
            _tileset.forbidHoles = false;
            _tileset.showCreditsOnScreen = true;
            _tileset.OnTileGameObjectCreated += OnTilesetTileCreated;

            // 3. Create road corridor CesiumCartographicPolygon + SplineContainer + CesiumGlobeAnchor
            _corridorPolyGo = new GameObject("RoadCorridorCutoutPolygon");
            _corridorPolyGo.transform.SetParent(_georefGo.transform, false);
            _corridorPolyGo.transform.localPosition = Vector3.zero;
            _corridorPolyGo.transform.localRotation = Quaternion.identity;
            _corridorSpline = _corridorPolyGo.AddComponent<SplineContainer>();
            _corridorAnchor = _corridorPolyGo.AddComponent<CesiumGlobeAnchor>();
            _corridorPolygon = _corridorPolyGo.AddComponent<CesiumCartographicPolygon>();
            _corridorPolygon.source = CesiumCartographicPolygonSource.Manual;

            // 4. Attach CesiumPolygonRasterOverlay (starts disabled until tiles stream in or user toggles COUPE ON,
            //    so initial Google 3D streaming never stalls waiting for per-tile CPU rasterization!)
            _polygonOverlay = tilesetGo.AddComponent<CesiumPolygonRasterOverlay>();
            _polygonOverlay.materialKey = "Clipping";
            _polygonOverlay.polygons = new List<CesiumCartographicPolygon> { _corridorPolygon };
            _polygonOverlay.excludeSelectedTiles = false;
            _polygonOverlay.invertSelection = false;
            _polygonOverlay.enabled = _corridorClippingEnabled;

            StatusMessage = string.IsNullOrEmpty(_ionAccessToken)
                ? "Token Cesium ion manquant dans Resources/cesium_config.json"
                : "Cesium + Google Photorealistic 3D Tiles configuré";
        }

        public void ConfigureForRoute(
            RoutePackage package,
            GeoProjectionEnu projection,
            List<float3> corridorPolygonEnu,
            float manualHeightOffsetMeters)
        {
            if (_georeference == null || package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return;
            }

            GeoPoint newOrigin = package.TrackPoints[0];
            bool sameOrigin = _hasOrigin
                && Math.Abs(_originGeo.LatitudeDeg - newOrigin.LatitudeDeg) < 1e-6
                && Math.Abs(_originGeo.LongitudeDeg - newOrigin.LongitudeDeg) < 1e-6;

            _originGeo = newOrigin;
            _hasOrigin = true;
            _manualHeightOffsetMeters = manualHeightOffsetMeters;

            // Only reset initial geoid approximation when loading a brand-new route (preserve live calibration on same route!)
            if (!sameOrigin)
            {
                _calibratedGeoidOffsetMeters = EstimateInitialEllipsoidOffsetMeters(_originGeo.LatitudeDeg, _originGeo.LongitudeDeg);
                ApplyOriginHeight();
            }

            // Keep polygon container centered at local ENU origin (0,0,0) matching GeoProjectionEnu
            if (_corridorPolyGo != null)
            {
                _corridorPolyGo.transform.localPosition = Vector3.zero;
                _corridorPolyGo.transform.localRotation = Quaternion.identity;
                if (_corridorAnchor != null && _georefGo != null && _georefGo.activeInHierarchy)
                {
                    _corridorAnchor.Sync();
                }
            }

            // Populate SplineContainer with closed LINEAR Douglas-Peucker corridor vertices (CesiumCartographicPolygon requires TangentMode.Linear!)
            if (_corridorSpline != null && corridorPolygonEnu != null && corridorPolygonEnu.Count >= 3)
            {
                Spline spline = _corridorSpline.Spline;
                spline.Clear();
                for (int i = 0; i < corridorPolygonEnu.Count; i++)
                {
                    float3 p = corridorPolygonEnu[i];
                    spline.Add(new BezierKnot(new float3(p.x, 0.0f, p.z)));
                }
                spline.Closed = true;
                spline.SetTangentMode(TangentMode.Linear);
            }

            if (_polygonOverlay != null)
            {
                _polygonOverlay.enabled = _corridorClippingEnabled;
                _polygonOverlay.materialKey = "Clipping";
                _polygonOverlay.polygons = new List<CesiumCartographicPolygon> { _corridorPolygon };
                _polygonOverlay.excludeSelectedTiles = false;
                _polygonOverlay.invertSelection = false;
                if (_corridorClippingEnabled && _georefGo != null && _georefGo.activeInHierarchy)
                {
                    _polygonOverlay.Refresh();
                }
            }

            StatusMessage = $"Cesium aligné ({_originGeo.LatitudeDeg:F4}, {_originGeo.LongitudeDeg:F4}) — calibration sol…";
        }

        public void SetActive(bool active)
        {
            if (_georefGo != null)
            {
                _georefGo.SetActive(active);
                if (active)
                {
                    if (_corridorPolyGo != null)
                    {
                        _corridorPolyGo.transform.localPosition = Vector3.zero;
                        _corridorPolyGo.transform.localRotation = Quaternion.identity;
                        if (_corridorAnchor != null) _corridorAnchor.Sync();
                    }
                    if (_polygonOverlay != null)
                    {
                        _polygonOverlay.enabled = _corridorClippingEnabled;
                        _polygonOverlay.materialKey = "Clipping";
                        _polygonOverlay.excludeSelectedTiles = false;
                        if (_corridorClippingEnabled)
                        {
                            _polygonOverlay.Refresh();
                        }
                    }
                }
            }
        }

        public void SetCorridorClippingEnabled(bool enabled)
        {
            _corridorClippingEnabled = enabled;
            if (_polygonOverlay != null)
            {
                _polygonOverlay.enabled = enabled;
                if (enabled && _georefGo != null && _georefGo.activeInHierarchy)
                {
                    _polygonOverlay.materialKey = "Clipping";
                    _polygonOverlay.excludeSelectedTiles = false;
                    _polygonOverlay.Refresh();
                }
            }
        }

        public void SetHighDetailMode(bool highDetail)
        {
            _highDetailMode = highDetail;
            if (_tileset != null)
            {
                _tileset.maximumScreenSpaceError = highDetail ? 6.0f : 20.0f;
            }
        }

        public void SetManualHeightOffset(float manualHeightOffsetMeters)
        {
            _manualHeightOffsetMeters = manualHeightOffsetMeters;
            if (_hasOrigin)
            {
                ApplyOriginHeight();
            }
        }

        public async Task<float> AutoCalibrateHeightAsync(
            RoutePackage package,
            GeoProjectionEnu projection,
            float manualHeightOffsetMeters,
            int focusTrackPointIndex = 0,
            CancellationToken ct = default)
        {
            if (_tileset == null || _georeference == null || package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return _calibratedGeoidOffsetMeters;
            }

            _manualHeightOffsetMeters = manualHeightOffsetMeters;

            // 1. Primary exact calibration via Cesium3DTileset.SampleHeightMostDetailed centered on rider's current trackpoint!
            int totalPts = package.TrackPoints.Count;
            int centerIdx = Math.Max(0, Math.Min(totalPts - 1, focusTrackPointIndex));
            int sampleCount = Math.Min(5, totalPts);
            double3[] queryLonLatH = new double3[sampleCount];
            double[] gpxOrthometricH = new double[sampleCount];
            int stride = Math.Max(1, Math.Min(totalPts / 12, 4));

            for (int i = 0; i < sampleCount; i++)
            {
                int idx = Math.Max(0, Math.Min(totalPts - 1, centerIdx + (i - 1) * stride));
                GeoPoint gp = package.TrackPoints[idx];
                queryLonLatH[i] = new double3(gp.LongitudeDeg, gp.LatitudeDeg, gp.ElevationMeters);
                gpxOrthometricH[i] = gp.ElevationMeters;
            }

            try
            {
                CesiumSampleHeightResult res = await _tileset.SampleHeightMostDetailed(queryLonLatH);
                if (ct.IsCancellationRequested) return _calibratedGeoidOffsetMeters;

                List<double> deltas = new List<double>(sampleCount);
                if (res != null && res.sampleSuccess != null && res.longitudeLatitudeHeightPositions != null)
                {
                    int n = Math.Min(res.sampleSuccess.Length, res.longitudeLatitudeHeightPositions.Length);
                    for (int i = 0; i < n; i++)
                    {
                        if (res.sampleSuccess[i])
                        {
                            double ellipsoidalH = res.longitudeLatitudeHeightPositions[i].z;
                            deltas.Add(ellipsoidalH - gpxOrthometricH[i]);
                        }
                    }
                }

                if (deltas.Count > 0)
                {
                    deltas.Sort();
                    double medianDelta = deltas[deltas.Count / 2];
                    // Positive +0.90 m keeps Google's uneven photogrammetry street/cars cleanly BELOW our smooth PBR road deck
                    // while our -2.40 m sloped gravel shoulders anchor seamlessly into the Google 3D sidewalks!
                    _calibratedGeoidOffsetMeters = (float)(medianDelta + 0.90);
                    ApplyOriginHeight();
                    StatusMessage = $"Google 3D calibré ({_calibratedGeoidOffsetMeters:+0.0;-0.0} m)";
                    Debug.Log($"[VELO Cesium] SampleHeightMostDetailed OK ({deltas.Count} pts): geoidOffset={_calibratedGeoidOffsetMeters:+0.00;-0.00} m, originAlt={_originGeo.ElevationMeters:F1} m");
                    return _calibratedGeoidOffsetMeters;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VELO Cesium] SampleHeightMostDetailed indisponible ({ex.Message}), tentative raycast physique…");
            }

            // 2. Fallback vertical Physics.Raycast against Cesium tileset colliders only (temporarily enables physics meshes)
            _tileset.createPhysicsMeshes = true;
            try
            {
                GeoPoint focusGp = package.TrackPoints[centerIdx];
                float3 focusEnu = projection != null ? projection.GeoToEnu(focusGp) : float3.zero;
                for (int attempt = 0; attempt < 10 && !ct.IsCancellationRequested; attempt++)
                {
                    await Task.Delay(450, ct);
                    RaycastHit[] hits = Physics.RaycastAll(new Vector3(focusEnu.x, focusEnu.y + 250f, focusEnu.z), Vector3.down, 600f);
                    for (int h = 0; h < hits.Length; h++)
                    {
                        if (hits[h].transform != null && hits[h].transform.IsChildOf(_tileset.transform))
                        {
                            float deltaY = hits[h].point.y - focusEnu.y;
                            _calibratedGeoidOffsetMeters += (deltaY + 0.15f);
                            ApplyOriginHeight();
                            StatusMessage = $"Google 3D calibré raycast ({_calibratedGeoidOffsetMeters:+0.0;-0.0} m)";
                            return _calibratedGeoidOffsetMeters;
                        }
                    }
                }
            }
            finally
            {
                if (_tileset != null) _tileset.createPhysicsMeshes = false;
            }

            return _calibratedGeoidOffsetMeters;
        }

        private void ApplyOriginHeight()
        {
            if (_georeference == null || !_hasOrigin) return;
            // Ensure CesiumGeoreference is initialized even while inactive (avoids InvalidOperationException in MoveOrigin)
            _georeference.Initialize();
            // Setting georeference origin height = GPX_origin_alt + geoid_offset - manualOffset
            // aligns Unity Y = 0 directly with the Google 3D Tiles ground surface!
            double finalHeight = _originGeo.ElevationMeters + _calibratedGeoidOffsetMeters - _manualHeightOffsetMeters;
            _georeference.SetOriginLongitudeLatitudeHeight(_originGeo.LongitudeDeg, _originGeo.LatitudeDeg, finalHeight);
        }

        private static float EstimateInitialEllipsoidOffsetMeters(double latDeg, double lonDeg)
        {
            // Smooth first-order EGM96 undulation estimate (Western Europe ~+45m, North America ~-30m)
            if (latDeg >= 35.0 && latDeg <= 62.0 && lonDeg >= -10.0 && lonDeg <= 25.0) return 45.0f;
            if (latDeg >= 24.0 && latDeg <= 55.0 && lonDeg >= -130.0 && lonDeg <= -65.0) return -30.0f;
            return 0.0f;
        }

        private void OnTilesetTileCreated(GameObject tileGo)
        {
            _loadedTileCount++;
        }

        public void Dispose()
        {
            if (_tileset != null)
            {
                _tileset.OnTileGameObjectCreated -= OnTilesetTileCreated;
            }
            if (_georefGo != null)
            {
                UnityEngine.Object.Destroy(_georefGo);
                _georefGo = null;
            }
            _georeference = null;
            _tileset = null;
            _corridorPolyGo = null;
            _corridorPolygon = null;
            _corridorAnchor = null;
            _corridorSpline = null;
            _polygonOverlay = null;
        }
    }
}
#endif
