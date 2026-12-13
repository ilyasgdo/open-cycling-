using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Presentation.UI
{
    public enum MapTileStyle : byte
    {
        EsriTopo = 0,
        CartoVoyager = 1,
        OpenStreetMap = 2
    }

    /// <summary>
    /// Interactive 2D Slippy Map uGUI Widget (Sprint C — hardened with fast CDN tiles):
    /// - ESRI World Topo (relief + contour lines), Carto Voyager (crisp roads), and OpenStreetMap Standard
    /// - Automatic fallback between tile providers + persistent disk cache (`TileCache`)
    /// - Smooth Pan (click-drag), Zoom (mouse wheel or +/- buttons, z = 6..16)
    /// - Click anywhere to place cycling waypoints via exact Web Mercator math
    /// - Renders thick orange routed polyline + green/white/red waypoint markers over live map tiles
    /// </summary>
    public sealed class InteractiveMap2DWidget : MonoBehaviour,
        IPointerDownHandler, IDragHandler, IEndDragHandler, IPointerClickHandler, IScrollHandler
    {
        private const int MapTexWidth = 560;
        private const int MapTexHeight = 330;
        private const int MinZoom = 6;
        private const int MaxZoom = 16;

        private static readonly HttpClient SharedTileHttp = CreateTileHttpClient();

        private static HttpClient CreateTileHttpClient()
        {
            HttpClient c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) VELO-Cycling/0.4");
            c.DefaultRequestHeaders.Accept.ParseAdd("image/png,image/jpeg,*/*");
            return c;
        }

        private sealed class CachedTilePixels
        {
            public int Width;
            public int Height;
            public Color32[] Pixels;
        }

        private RawImage _targetImage;
        private Texture2D _compositeTexture;
        private Color32[] _pixels;
        private string _tileCacheDir;

        private readonly Dictionary<string, CachedTilePixels> _memoryTiles = new Dictionary<string, CachedTilePixels>(128);
        private readonly HashSet<string> _inFlightDownloads = new HashSet<string>();
        private readonly Queue<(string key, byte[] imgBytes)> _completedImgs = new Queue<(string, byte[])>(16);

        private double _centerLat = 45.0911; // Alpe d'Huez default
        private double _centerLon = 6.0681;
        private int _zoom = 13;
        private MapTileStyle _style = MapTileStyle.EsriTopo;
        private bool _isDirty = true;
        private bool _wasDragged;
        private Vector2 _pointerDownPos;
        private int _loadedTilesCount;

        private IReadOnlyList<GeoPoint> _waypoints;
        private IReadOnlyList<GeoPoint> _routedTrack;

        public event Action<double, double> MapClicked;
        public event Action ViewChanged;

        public double CenterLat => _centerLat;
        public double CenterLon => _centerLon;
        public int Zoom => _zoom;
        public MapTileStyle Style => _style;
        public int LoadedTilesCount => _loadedTilesCount;

        public string StyleShortLabel
        {
            get
            {
                switch (_style)
                {
                    case MapTileStyle.EsriTopo: return "CARTE : TOPO";
                    case MapTileStyle.CartoVoyager: return "CARTE : ROUTE";
                    default: return "CARTE : OSM";
                }
            }
        }

        public void Initialize(RawImage targetImage, string tileCacheDir)
        {
            _targetImage = targetImage;
            _tileCacheDir = tileCacheDir;
            if (!string.IsNullOrEmpty(_tileCacheDir) && !Directory.Exists(_tileCacheDir))
            {
                Directory.CreateDirectory(_tileCacheDir);
            }

            _compositeTexture = new Texture2D(MapTexWidth, MapTexHeight, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _pixels = new Color32[MapTexWidth * MapTexHeight];
            _targetImage.texture = _compositeTexture;
            _isDirty = true;
            RedrawComposite();
        }

        private void OnEnable()
        {
            _isDirty = true;
        }

        public void CenterOn(double latDeg, double lonDeg, int? zoom = null)
        {
            _centerLat = Math.Clamp(latDeg, -WebMercatorMath.MaxMercatorLat, WebMercatorMath.MaxMercatorLat);
            _centerLon = Math.Clamp(lonDeg, -180.0, 180.0);
            if (zoom.HasValue)
            {
                _zoom = Math.Clamp(zoom.Value, MinZoom, MaxZoom);
            }
            _isDirty = true;
            ViewChanged?.Invoke();
        }

        public void AdjustZoom(int delta)
        {
            int next = Math.Clamp(_zoom + delta, MinZoom, MaxZoom);
            if (next != _zoom)
            {
                _zoom = next;
                _isDirty = true;
                ViewChanged?.Invoke();
            }
        }

        public void ToggleStyle()
        {
            _style = (MapTileStyle)(((int)_style + 1) % 3);
            _isDirty = true;
            ViewChanged?.Invoke();
        }

        public void SetRouteOverlay(IReadOnlyList<GeoPoint> waypoints, IReadOnlyList<GeoPoint> routedTrack)
        {
            _waypoints = waypoints;
            _routedTrack = routedTrack;
            _isDirty = true;
        }

        private void Update()
        {
            if (_compositeTexture == null) return;

            int decoded = 0;
            lock (_completedImgs)
            {
                while (_completedImgs.Count > 0 && decoded < 6)
                {
                    var item = _completedImgs.Dequeue();
                    DecodeAndCacheTile(item.key, item.imgBytes);
                    decoded++;
                    _isDirty = true;
                }
            }

            if (_isDirty)
            {
                _isDirty = false;
                RedrawComposite();
                if (decoded > 0) ViewChanged?.Invoke();
            }
        }

        private void OnDestroy()
        {
            if (_compositeTexture != null)
            {
                if (Application.isPlaying) Destroy(_compositeTexture);
                else DestroyImmediate(_compositeTexture);
            }
        }

        // =====================================================================
        // POINTER / DRAG / SCROLL INTERACTIONS
        // =====================================================================

        public void OnPointerDown(PointerEventData eventData)
        {
            _wasDragged = false;
            _pointerDownPos = eventData.position;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_targetImage == null) return;
            if ((eventData.position - _pointerDownPos).sqrMagnitude > 25.0f)
            {
                _wasDragged = true;
            }

            RectTransform rt = _targetImage.rectTransform;
            Rect rect = rt.rect;
            if (rect.width < 10f || rect.height < 10f) return;

            float scaleX = MapTexWidth / rect.width;
            float scaleY = MapTexHeight / rect.height;
            double dxTex = eventData.delta.x * scaleX;
            double dyTex = eventData.delta.y * scaleY;

            WebMercatorMath.LatLonToTileDouble(_centerLat, _centerLon, _zoom, out double cxTile, out double cyTile);
            double nextTileX = cxTile - (dxTex / WebMercatorMath.TileSizePixels);
            double nextTileY = cyTile + (dyTex / WebMercatorMath.TileSizePixels);
            WebMercatorMath.TileDoubleToLatLon(nextTileX, nextTileY, _zoom, out double newLat, out double newLon);

            _centerLat = Math.Clamp(newLat, -WebMercatorMath.MaxMercatorLat, WebMercatorMath.MaxMercatorLat);
            _centerLon = Math.Clamp(newLon, -180.0, 180.0);
            _isDirty = true;
            ViewChanged?.Invoke();
        }

        public void OnEndDrag(PointerEventData eventData)
        {
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (_wasDragged || _targetImage == null || eventData.button != PointerEventData.InputButton.Left)
            {
                _wasDragged = false;
                return;
            }

            RectTransform rt = _targetImage.rectTransform;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, eventData.position, eventData.pressEventCamera, out Vector2 localPt))
            {
                return;
            }

            Rect rect = rt.rect;
            float normX = (localPt.x - rect.xMin) / Math.Max(1.0f, rect.width);
            float normY = (localPt.y - rect.yMin) / Math.Max(1.0f, rect.height);
            if (normX < 0f || normX > 1f || normY < 0f || normY > 1f) return;

            double pxFromCenter = (normX - 0.5) * MapTexWidth;
            double pyFromCenter = (normY - 0.5) * MapTexHeight;

            WebMercatorMath.LatLonToTileDouble(_centerLat, _centerLon, _zoom, out double cxTile, out double cyTile);
            double clickTileX = cxTile + (pxFromCenter / WebMercatorMath.TileSizePixels);
            double clickTileY = cyTile - (pyFromCenter / WebMercatorMath.TileSizePixels);
            WebMercatorMath.TileDoubleToLatLon(clickTileX, clickTileY, _zoom, out double clickLat, out double clickLon);

            MapClicked?.Invoke(clickLat, clickLon);
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (eventData.scrollDelta.y > 0.05f) AdjustZoom(1);
            else if (eventData.scrollDelta.y < -0.05f) AdjustZoom(-1);
        }

        // =====================================================================
        // COMPOSITE MAP + ROUTE OVERLAY RENDERER
        // =====================================================================

        private void RedrawComposite()
        {
            Color32 fallbackBg = new Color32(22, 30, 44, 255);
            Color32 gridCol = new Color32(36, 48, 68, 255);
            for (int y = 0; y < MapTexHeight; y++)
            {
                bool hGrid = (y % 40) == 0;
                int row = y * MapTexWidth;
                for (int x = 0; x < MapTexWidth; x++)
                {
                    _pixels[row + x] = (hGrid || (x % 40) == 0) ? gridCol : fallbackBg;
                }
            }

            WebMercatorMath.LatLonToTileDouble(_centerLat, _centerLon, _zoom, out double centerTileX, out double centerTileY);
            double leftTileX = centerTileX - (MapTexWidth * 0.5) / WebMercatorMath.TileSizePixels;
            double rightTileX = centerTileX + (MapTexWidth * 0.5) / WebMercatorMath.TileSizePixels;
            double topTileY = centerTileY - (MapTexHeight * 0.5) / WebMercatorMath.TileSizePixels;
            double bottomTileY = centerTileY + (MapTexHeight * 0.5) / WebMercatorMath.TileSizePixels;

            int txMin = (int)Math.Floor(leftTileX);
            int txMax = (int)Math.Floor(rightTileX);
            int tyMin = WebMercatorMath.ClampTileY((int)Math.Floor(topTileY), _zoom);
            int tyMax = WebMercatorMath.ClampTileY((int)Math.Floor(bottomTileY), _zoom);

            for (int ty = tyMin; ty <= tyMax; ty++)
            {
                for (int tx = txMin; tx <= txMax; tx++)
                {
                    int wrappedX = WebMercatorMath.WrapTileX(tx, _zoom);
                    string key = BuildTileKey(_style, _zoom, wrappedX, ty);
                    if (_memoryTiles.TryGetValue(key, out CachedTilePixels tile))
                    {
                        BlitTile(tile, tx, ty, centerTileX, centerTileY);
                    }
                    else
                    {
                        RequestTileAsync(_style, _zoom, wrappedX, ty, key);
                    }
                }
            }

            // Draw routed polyline (thick orange with dark outline)
            IReadOnlyList<GeoPoint> path = (_routedTrack != null && _routedTrack.Count >= 2) ? _routedTrack : _waypoints;
            if (path != null && path.Count >= 2)
            {
                Color32 outline = new Color32(18, 22, 32, 240);
                Color32 routeCol = new Color32(252, 102, 25, 255);
                for (int i = 1; i < path.Count; i++)
                {
                    LatLonToCanvasPixel(path[i - 1].LatitudeDeg, path[i - 1].LongitudeDeg, centerTileX, centerTileY, out int x0, out int y0);
                    LatLonToCanvasPixel(path[i].LatitudeDeg, path[i].LongitudeDeg, centerTileX, centerTileY, out int x1, out int y1);
                    DrawThickLine(x0, y0, x1, y1, 3, outline);
                    DrawThickLine(x0, y0, x1, y1, 2, routeCol);
                }
            }

            // Draw clicked waypoints (Green Start, White Mid, Red End)
            if (_waypoints != null && _waypoints.Count > 0)
            {
                Color32 border = new Color32(15, 20, 30, 255);
                Color32 startCol = new Color32(42, 214, 112, 255);
                Color32 midCol = new Color32(255, 255, 255, 255);
                Color32 endCol = new Color32(242, 62, 68, 255);

                for (int i = 0; i < _waypoints.Count; i++)
                {
                    LatLonToCanvasPixel(_waypoints[i].LatitudeDeg, _waypoints[i].LongitudeDeg, centerTileX, centerTileY, out int px, out int py);
                    Color32 fill = i == 0 ? startCol : (i == _waypoints.Count - 1 ? endCol : midCol);
                    DrawFilledCircle(px, py, 8, border);
                    DrawFilledCircle(px, py, 6, fill);
                }
            }

            // Subtle center crosshair
            int cx = MapTexWidth / 2;
            int cy = MapTexHeight / 2;
            Color32 cross = new Color32(18, 24, 34, 150);
            for (int d = -6; d <= 6; d++)
            {
                SetPixelSafe(cx + d, cy, cross);
                SetPixelSafe(cx, cy + d, cross);
            }

            _compositeTexture.SetPixels32(_pixels);
            _compositeTexture.Apply(false);
        }

        private void BlitTile(CachedTilePixels tile, int tx, int ty, double centerTileX, double centerTileY)
        {
            if (tile == null || tile.Pixels == null || tile.Width <= 0 || tile.Height <= 0) return;

            int dstLeft = (int)Math.Round((tx - centerTileX) * WebMercatorMath.TileSizePixels + MapTexWidth * 0.5);
            int dstTop = (int)Math.Round((centerTileY - ty) * WebMercatorMath.TileSizePixels + MapTexHeight * 0.5);
            int dstBottom = dstTop - WebMercatorMath.TileSizePixels;

            int yStart = Math.Max(0, dstBottom);
            int yEnd = Math.Min(MapTexHeight, dstTop);
            int xStart = Math.Max(0, dstLeft);
            int xEnd = Math.Min(MapTexWidth, dstLeft + WebMercatorMath.TileSizePixels);

            for (int dy = yStart; dy < yEnd; dy++)
            {
                int srcY = Math.Clamp(dy - dstBottom, 0, tile.Height - 1);
                int dstRow = dy * MapTexWidth;
                int srcRow = srcY * tile.Width;
                for (int dx = xStart; dx < xEnd; dx++)
                {
                    int srcX = Math.Clamp(dx - dstLeft, 0, tile.Width - 1);
                    _pixels[dstRow + dx] = tile.Pixels[srcRow + srcX];
                }
            }
        }

        private void LatLonToCanvasPixel(double lat, double lon, double centerTileX, double centerTileY, out int px, out int py)
        {
            WebMercatorMath.LatLonToTileDouble(lat, lon, _zoom, out double tx, out double ty);
            px = (int)Math.Round((tx - centerTileX) * WebMercatorMath.TileSizePixels + MapTexWidth * 0.5);
            py = (int)Math.Round((centerTileY - ty) * WebMercatorMath.TileSizePixels + MapTexHeight * 0.5);
        }

        private void RequestTileAsync(MapTileStyle style, int z, int x, int y, string key)
        {
            lock (_inFlightDownloads)
            {
                if (_inFlightDownloads.Contains(key)) return;
                _inFlightDownloads.Add(key);
            }

            string cacheFile = !string.IsNullOrEmpty(_tileCacheDir) ? Path.Combine(_tileCacheDir, key + ".img") : null;
            string primaryUrl = BuildTileUrl(style, z, x, y);
            string fallbackUrl = BuildTileUrl(MapTileStyle.CartoVoyager, z, x, y);

            _ = Task.Run(async () =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(cacheFile) && File.Exists(cacheFile))
                    {
                        byte[] diskBytes = File.ReadAllBytes(cacheFile);
                        if (diskBytes.Length > 100)
                        {
                            lock (_completedImgs) _completedImgs.Enqueue((key, diskBytes));
                            return;
                        }
                    }

                    byte[] bytes = await TryDownloadBytesAsync(primaryUrl);
                    if (bytes == null && !string.Equals(primaryUrl, fallbackUrl, StringComparison.Ordinal))
                    {
                        bytes = await TryDownloadBytesAsync(fallbackUrl);
                    }

                    if (bytes != null && bytes.Length > 100)
                    {
                        if (!string.IsNullOrEmpty(cacheFile))
                        {
                            try { File.WriteAllBytes(cacheFile, bytes); } catch (Exception) { }
                        }
                        lock (_completedImgs) _completedImgs.Enqueue((key, bytes));
                    }
                }
                catch (Exception)
                {
                    // Offline fallback cleanly handled
                }
                finally
                {
                    lock (_inFlightDownloads) _inFlightDownloads.Remove(key);
                }
            });
        }

        private static async Task<byte[]> TryDownloadBytesAsync(string url)
        {
            try
            {
                using (HttpResponseMessage resp = await SharedTileHttp.GetAsync(url))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    return await resp.Content.ReadAsByteArrayAsync();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string BuildTileUrl(MapTileStyle style, int z, int x, int y)
        {
            switch (style)
            {
                case MapTileStyle.EsriTopo:
                    // ESRI World Topo uses {z}/{y}/{x} order!
                    return $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{z}/{y}/{x}";
                case MapTileStyle.CartoVoyager:
                    return $"https://a.basemaps.cartocdn.com/rastertiles/voyager/{z}/{x}/{y}.png";
                case MapTileStyle.OpenStreetMap:
                default:
                    return $"https://tile.openstreetmap.org/{z}/{x}/{y}.png";
            }
        }

        private void DecodeAndCacheTile(string key, byte[] imgBytes)
        {
            if (imgBytes == null || imgBytes.Length < 100) return;
            Texture2D tmp = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
            try
            {
                if (ImageConversion.LoadImage(tmp, imgBytes, markNonReadable: false))
                {
                    if (_memoryTiles.Count > 120) _memoryTiles.Clear();
                    _memoryTiles[key] = new CachedTilePixels
                    {
                        Width = tmp.width,
                        Height = tmp.height,
                        Pixels = tmp.GetPixels32()
                    };
                    _loadedTilesCount++;
                }
            }
            finally
            {
                if (Application.isPlaying) Destroy(tmp);
                else DestroyImmediate(tmp);
            }
        }

        private static string BuildTileKey(MapTileStyle style, int z, int x, int y)
        {
            string prefix = style == MapTileStyle.EsriTopo ? "esri" : (style == MapTileStyle.CartoVoyager ? "carto" : "osm");
            return $"{prefix}_{z}_{x}_{y}";
        }

        private void DrawThickLine(int x0, int y0, int x1, int y1, int radius, Color32 color)
        {
            if ((x0 < -50 && x1 < -50) || (x0 > MapTexWidth + 50 && x1 > MapTexWidth + 50)
                || (y0 < -50 && y1 < -50) || (y0 > MapTexHeight + 50 && y1 > MapTexHeight + 50))
            {
                return;
            }

            int dx = Math.Abs(x1 - x0);
            int sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0);
            int sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            int guard = 0;

            while (guard++ < 2000)
            {
                DrawFilledCircle(x0, y0, radius, color);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private void DrawFilledCircle(int cx, int cy, int radius, Color32 color)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int py = cy + dy;
                if (py < 0 || py >= MapTexHeight) continue;
                int row = py * MapTexWidth;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy <= r2)
                    {
                        int px = cx + dx;
                        if (px >= 0 && px < MapTexWidth)
                        {
                            _pixels[row + px] = color;
                        }
                    }
                }
            }
        }

        private void SetPixelSafe(int x, int y, Color32 color)
        {
            if (x >= 0 && x < MapTexWidth && y >= 0 && y < MapTexHeight)
            {
                _pixels[y * MapTexWidth + x] = color;
            }
        }
    }
}
