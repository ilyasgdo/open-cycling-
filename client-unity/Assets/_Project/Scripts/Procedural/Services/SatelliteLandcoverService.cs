using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Procedural.Services
{
    /// <summary>
    /// Global real-world Satellite Imagery &amp; DEM Landcover Classifier.
    /// Works anywhere on Earth with zero API key:
    /// - Downloads &amp; caches ESRI World Imagery tiles covering the route + 2 km DEM buffer
    /// - Stitches an ENU-aligned satellite mosaic JPEG for real-world terrain draping
    /// - Classifies every cell of RoutePackage.LandcoverGrid into OpenField, Forest, Urban,
    ///   RuralBuilding, Water, BareRock (steep cliffs/scree), or Snow (latitude-calibrated snowline)
    /// - Fuses real OSM vector polygons when available, and degrades gracefully offline using DEM topology.
    /// </summary>
    public sealed class SatelliteLandcoverService
    {
        // Note: ArcGIS REST tile URL order is /{z}/{y}/{x}
        public const string EsriWorldImageryUrlTemplate =
            "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{1}/{2}";

        public const int DefaultLandcoverResolution = 256;
        public const int DefaultMosaicSize = 2048;

        private static readonly HttpClient SharedHttp = CreateHttpClient();

        private sealed class DecodedSatTile
        {
            public int Width;
            public int Height;
            public Color32[] Pixels;
        }

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VELO-IndoorCycling/0.5 (Global Satellite Landcover)");
            return client;
        }

        /// <summary>
        /// Latitude-calibrated alpine tree line in meters ASL.
        /// Examples: Equator (0 deg) ~3950 m, Alps/Pyrenees (45 deg) ~1970 m, Norway (65 deg) ~1090 m.
        /// </summary>
        public static float ComputeTreeLineMeters(double absLatitudeDeg)
        {
            float lat = (float)Math.Abs(absLatitudeDeg);
            return math.clamp(3950.0f - lat * 44.0f, 650.0f, 3950.0f);
        }

        /// <summary>
        /// Latitude-calibrated alpine permanent snow line in meters ASL.
        /// Examples: Equator (0 deg) ~4500 m, Alps (45 deg) ~2520 m, Norway (65 deg) ~1640 m.
        /// </summary>
        public static float ComputeSnowLineMeters(double absLatitudeDeg)
        {
            return ComputeTreeLineMeters(absLatitudeDeg) + 550.0f;
        }

        /// <summary>
        /// Pure deterministic landcover classifier combining real Satellite RGB, 30m DEM altitude,
        /// DEM slope magnitude (rise/run), and latitude-calibrated treeline/snowline.
        /// </summary>
        public static LandcoverClass ClassifyCell(
            byte r,
            byte g,
            byte b,
            bool hasSatelliteRgb,
            float altitudeMeters,
            float slopeMagnitude,
            double absLatitudeDeg)
        {
            float treeLine = ComputeTreeLineMeters(absLatitudeDeg);
            float snowLine = ComputeSnowLineMeters(absLatitudeDeg);

            // 1. High-altitude snowcap / glacier (not vertical cliff)
            if (altitudeMeters >= snowLine && slopeMagnitude < 0.72f)
            {
                return LandcoverClass.Snow;
            }

            // 2. Steep rocky cliffs / alpine escarpments (> ~25 deg slope)
            if (slopeMagnitude >= 0.46f)
            {
                return LandcoverClass.BareRock;
            }

            if (!hasSatelliteRgb)
            {
                // Offline topology-only classification
                if (altitudeMeters >= treeLine)
                {
                    return LandcoverClass.BareRock;
                }
                return LandcoverClass.OpenField;
            }

            float rf = r / 255.0f;
            float gf = g / 255.0f;
            float bf = b / 255.0f;
            float maxC = math.max(rf, math.max(gf, bf));
            float minC = math.min(rf, math.min(gf, bf));
            float sat = maxC - minC;
            float lum = rf * 0.299f + gf * 0.587f + bf * 0.114f;

            // 3. Snow visible on satellite at elevated altitude
            if (altitudeMeters >= treeLine - 150.0f && lum > 0.76f && sat < 0.14f)
            {
                return LandcoverClass.Snow;
            }

            // 4. Water bodies (lakes, rivers, sea — blue/teal on relatively flat ground)
            if (slopeMagnitude < 0.14f)
            {
                bool deepBlue = bf > rf * 1.15f && bf >= gf * 0.96f && lum < 0.56f;
                bool darkTealWater = bf > rf * 1.18f && gf > rf * 1.08f && lum < 0.30f;
                if (deepBlue || darkTealWater)
                {
                    return LandcoverClass.Water;
                }
            }

            // 5. Bare rocky summit / limestone scree above alpine treeline (e.g. Mont Ventoux summit)
            if (altitudeMeters >= treeLine)
            {
                return LandcoverClass.BareRock;
            }

            // 6. Dense forest canopy (dark lush green; distinct from brighter grass/crops)
            if (gf >= rf * 1.03f && gf >= bf * 1.08f && lum < 0.36f)
            {
                return LandcoverClass.Forest;
            }

            // 7. Built-up roofs, concrete, & towns on buildable slopes (< ~13.5 deg)
            if (slopeMagnitude < 0.24f)
            {
                bool neutralRoofOrConcrete = sat < 0.085f && lum >= 0.37f && lum <= 0.85f;
                bool terracottaRoof = rf > gf * 1.14f && gf >= bf * 1.04f && lum >= 0.28f && lum <= 0.68f && sat >= 0.08f;
                if (neutralRoofOrConcrete || terracottaRoof)
                {
                    return LandcoverClass.RuralBuilding;
                }
            }

            // 8. Everything else: open meadows, farmland, plateaus, steppes, deserts
            return LandcoverClass.OpenField;
        }

        /// <summary>
        /// Downloads ESRI World Imagery tiles (if enabled), stitches an ENU-aligned mosaic JPEG,
        /// and builds RoutePackage.LandcoverGrid fused with DEM topology.
        /// </summary>
        public async Task<bool> PopulateSatelliteAndLandcoverAsync(
            RoutePackage package,
            bool allowSatelliteTiles = true,
            string tileCacheDirectory = null,
            CancellationToken ct = default)
        {
            if (package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return false;
            }

            DemHeightGridData dem = package.DemGrid;
            if (dem == null || dem.Elevations == null || dem.Width < 2 || dem.Height < 2)
            {
                return false;
            }

            GeoPoint origin = package.TrackPoints[0];
            GeoProjectionEnu proj = new GeoProjectionEnu(origin.LatitudeDeg, origin.LongitudeDeg, origin.ElevationMeters);

            float minX = dem.MinX;
            float minZ = dem.MinZ;
            float spanX = Math.Max(64.0f, (dem.Width - 1) * dem.CellSizeMeters);
            float spanZ = Math.Max(64.0f, (dem.Height - 1) * dem.CellSizeMeters);
            float maxX = minX + spanX;
            float maxZ = minZ + spanZ;

            Dictionary<long, DecodedSatTile> satTiles = null;
            int satZoom = 13;

            if (allowSatelliteTiles)
            {
                GeoPoint sw = proj.EnuToGeo(minX, 0.0, minZ);
                GeoPoint ne = proj.EnuToGeo(maxX, 0.0, maxZ);
                double minLat = Math.Min(sw.LatitudeDeg, ne.LatitudeDeg);
                double maxLat = Math.Max(sw.LatitudeDeg, ne.LatitudeDeg);
                double minLon = Math.Min(sw.LongitudeDeg, ne.LongitudeDeg);
                double maxLon = Math.Max(sw.LongitudeDeg, ne.LongitudeDeg);

                satZoom = ChooseOptimalSatZoom(minLat, maxLat, minLon, maxLon, maxTiles: 16);
                satTiles = await DownloadSatelliteTilesAsync(minLat, maxLat, minLon, maxLon, satZoom, tileCacheDirectory, ct);
            }

            bool hasSatellite = satTiles != null && satTiles.Count > 0;

            // 1. Stitch & persist ENU-aligned satellite mosaic JPEG for 3D terrain draping
            if (hasSatellite && !string.IsNullOrEmpty(tileCacheDirectory))
            {
                string routeHash = package.Summary != null && !string.IsNullOrEmpty(package.Summary.RouteHash)
                    ? package.Summary.RouteHash
                    : "route";
                string mosaicPath = Path.Combine(tileCacheDirectory, $"mosaic_{routeHash}.jpg");
                int mosaicRes = satTiles.Count >= 4 ? DefaultMosaicSize : 512;

                if (StitchAndSaveSatelliteMosaic(proj, satTiles, satZoom, minX, minZ, spanX, spanZ, mosaicRes, mosaicPath))
                {
                    package.CachedSatelliteImagePath = mosaicPath;
                    package.SatelliteMinX = minX;
                    package.SatelliteMinZ = minZ;
                    package.SatelliteSpanX = spanX;
                    package.SatelliteSpanZ = spanZ;
                }
            }

            // 2. Build 96x96 ENU-aligned LandcoverGrid from Satellite RGB + real DEM altitude & slope
            int gridRes = DefaultLandcoverResolution;
            float cellSize = Math.Max(spanX, spanZ) / (gridRes - 1);
            int width = Math.Max(4, (int)Math.Ceiling(spanX / cellSize) + 1);
            int height = Math.Max(4, (int)Math.Ceiling(spanZ / cellSize) + 1);
            byte[] rawClasses = new byte[width * height];

            for (int gz = 0; gz < height; gz++)
            {
                float wz = minZ + gz * cellSize;
                for (int gx = 0; gx < width; gx++)
                {
                    float wx = minX + gx * cellSize;
                    float altM = dem.SampleBilinear(wx, wz);
                    float slope = dem.SampleSlopeMagnitude(wx, wz);

                    byte r = 0, g = 0, b = 0;
                    bool sampledRgb = false;
                    if (hasSatellite)
                    {
                        GeoPoint gp = proj.EnuToGeo(wx, 0.0, wz);
                        if (TrySampleSatelliteRgb(satTiles, satZoom, gp.LatitudeDeg, gp.LongitudeDeg, out Color32 rgb))
                        {
                            r = rgb.r;
                            g = rgb.g;
                            b = rgb.b;
                            sampledRgb = true;
                        }
                    }

                    LandcoverClass cls = ClassifyCell(r, g, b, sampledRgb, altM, slope, origin.LatitudeDeg);
                    rawClasses[gz * width + gx] = (byte)cls;
                }
            }

            // 3. Spatial clustering pass: promote dense built-up clusters to Urban cities, keep isolated hamlets RuralBuilding
            if (hasSatellite)
            {
                PromoteUrbanClusters(rawClasses, width, height);
            }

            package.LandcoverGrid = new LandcoverGridData
            {
                MinX = minX,
                MinZ = minZ,
                CellSizeMeters = cellSize,
                Width = width,
                Height = height,
                FromSatellite = hasSatellite,
                Classes = rawClasses
            };

            return hasSatellite;
        }

        /// <summary>
        /// Stamps vector OSM BiomePolygons (Water, Forest, Building, Residential) directly onto
        /// LandcoverGrid so vector precision fuses cleanly with global Satellite + DEM classification.
        /// </summary>
        public static void StampOsmPolygonsIntoLandcover(RoutePackage package)
        {
            if (package == null || package.LandcoverGrid == null || !package.LandcoverGrid.HasData || package.BiomePolygons == null)
            {
                return;
            }

            LandcoverGridData grid = package.LandcoverGrid;
            for (int p = 0; p < package.BiomePolygons.Count; p++)
            {
                OsmBiomePolygon poly = package.BiomePolygons[p];
                if (poly == null || poly.EnuVertices == null || poly.EnuVertices.Count < 3)
                {
                    continue;
                }

                LandcoverClass targetClass;
                switch (poly.Kind)
                {
                    case BiomeKind.Water:
                        targetClass = LandcoverClass.Water;
                        break;
                    case BiomeKind.Forest:
                        targetClass = LandcoverClass.Forest;
                        break;
                    case BiomeKind.Farmland:
                        targetClass = LandcoverClass.Farmland;
                        break;
                    case BiomeKind.Park:
                        targetClass = LandcoverClass.OpenField;
                        break;
                    case BiomeKind.Pitch:
                        targetClass = LandcoverClass.Pitch;
                        break;
                    case BiomeKind.Industrial:
                    case BiomeKind.Commercial:
                    case BiomeKind.Civic:
                        targetClass = LandcoverClass.Urban;
                        break;
                    case BiomeKind.Building:
                    case BiomeKind.Residential:
                        targetClass = poly.IsUrban ? LandcoverClass.Urban : LandcoverClass.RuralBuilding;
                        break;
                    default:
                        continue;
                }

                float pMinX = float.MaxValue, pMaxX = float.MinValue;
                float pMinZ = float.MaxValue, pMaxZ = float.MinValue;
                for (int v = 0; v < poly.EnuVertices.Count; v++)
                {
                    Vec2D pt = poly.EnuVertices[v];
                    if (pt.X < pMinX) pMinX = pt.X;
                    if (pt.X > pMaxX) pMaxX = pt.X;
                    if (pt.Z < pMinZ) pMinZ = pt.Z;
                    if (pt.Z > pMaxZ) pMaxZ = pt.Z;
                }

                int gx0 = Math.Clamp((int)Math.Floor((pMinX - grid.MinX) / grid.CellSizeMeters), 0, grid.Width - 1);
                int gx1 = Math.Clamp((int)Math.Ceiling((pMaxX - grid.MinX) / grid.CellSizeMeters), 0, grid.Width - 1);
                int gz0 = Math.Clamp((int)Math.Floor((pMinZ - grid.MinZ) / grid.CellSizeMeters), 0, grid.Height - 1);
                int gz1 = Math.Clamp((int)Math.Ceiling((pMaxZ - grid.MinZ) / grid.CellSizeMeters), 0, grid.Height - 1);

                for (int gz = gz0; gz <= gz1; gz++)
                {
                    float wz = grid.MinZ + gz * grid.CellSizeMeters;
                    for (int gx = gx0; gx <= gx1; gx++)
                    {
                        float wx = grid.MinX + gx * grid.CellSizeMeters;
                        if (IsPointInsidePolygon(wx, wz, poly.EnuVertices))
                        {
                            // Preserve steep cliffs & permanent snow over generic forest tags
                            LandcoverClass existing = (LandcoverClass)grid.Classes[gz * grid.Width + gx];
                            if (targetClass == LandcoverClass.Forest && (existing == LandcoverClass.BareRock || existing == LandcoverClass.Snow))
                            {
                                continue;
                            }
                            grid.Classes[gz * grid.Width + gx] = (byte)targetClass;
                        }
                    }
                }
            }
        }

        private static void PromoteUrbanClusters(byte[] classes, int width, int height)
        {
            byte[] copy = new byte[classes.Length];
            Buffer.BlockCopy(classes, 0, copy, 0, classes.Length);

            for (int z = 0; z < height; z++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = z * width + x;
                    if ((LandcoverClass)copy[idx] != LandcoverClass.RuralBuilding)
                    {
                        continue;
                    }

                    int builtCount = 0;
                    int total = 0;
                    for (int dz = -2; dz <= 2; dz++)
                    {
                        int nz = z + dz;
                        if (nz < 0 || nz >= height) continue;
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= width) continue;
                            total++;
                            LandcoverClass nc = (LandcoverClass)copy[nz * width + nx];
                            if (nc == LandcoverClass.RuralBuilding || nc == LandcoverClass.Urban)
                            {
                                builtCount++;
                            }
                        }
                    }

                    if (total > 0 && builtCount * 100 >= total * 32)
                    {
                        classes[idx] = (byte)LandcoverClass.Urban;
                    }
                }
            }
        }

        private static int ChooseOptimalSatZoom(double minLat, double maxLat, double minLon, double maxLon, int maxTiles)
        {
            for (int z = 14; z >= 10; z--)
            {
                WebMercatorMath.LatLonToTileDouble(maxLat, minLon, z, out double txMin, out double tyMin);
                WebMercatorMath.LatLonToTileDouble(minLat, maxLon, z, out double txMax, out double tyMax);
                int nx = Math.Max(1, (int)Math.Floor(txMax) - (int)Math.Floor(txMin) + 1);
                int ny = Math.Max(1, (int)Math.Floor(tyMax) - (int)Math.Floor(tyMin) + 1);
                if (nx * ny <= maxTiles)
                {
                    return z;
                }
            }
            return 10;
        }

        private static async Task<Dictionary<long, DecodedSatTile>> DownloadSatelliteTilesAsync(
            double minLat,
            double maxLat,
            double minLon,
            double maxLon,
            int zoom,
            string tileCacheDirectory,
            CancellationToken ct)
        {
            Dictionary<long, DecodedSatTile> result = new Dictionary<long, DecodedSatTile>(16);
            WebMercatorMath.LatLonToTileDouble(maxLat, minLon, zoom, out double txMinD, out double tyMinD);
            WebMercatorMath.LatLonToTileDouble(minLat, maxLon, zoom, out double txMaxD, out double tyMaxD);

            int x0 = (int)Math.Floor(txMinD);
            int x1 = (int)Math.Floor(txMaxD);
            int y0 = WebMercatorMath.ClampTileY((int)Math.Floor(tyMinD), zoom);
            int y1 = WebMercatorMath.ClampTileY((int)Math.Floor(tyMaxD), zoom);

            if (!string.IsNullOrEmpty(tileCacheDirectory) && !Directory.Exists(tileCacheDirectory))
            {
                Directory.CreateDirectory(tileCacheDirectory);
            }

            List<(int tx, int ty, Task<byte[]> task)> downloads = new List<(int, int, Task<byte[]>)>(16);
            for (int ty = y0; ty <= y1; ty++)
            {
                for (int tx = x0; tx <= x1; tx++)
                {
                    int wx = WebMercatorMath.WrapTileX(tx, zoom);
                    downloads.Add((wx, ty, FetchSatelliteTileBytesAsync(zoom, wx, ty, tileCacheDirectory, ct)));
                }
            }

            for (int i = 0; i < downloads.Count; i++)
            {
                byte[] imgBytes = await downloads[i].task;
                if (imgBytes == null || imgBytes.Length < 64) continue;

                Texture2D tmp = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                try
                {
                    if (ImageConversion.LoadImage(tmp, imgBytes, markNonReadable: false))
                    {
                        long key = PackTileKey(downloads[i].tx, downloads[i].ty);
                        result[key] = new DecodedSatTile
                        {
                            Width = tmp.width,
                            Height = tmp.height,
                            Pixels = tmp.GetPixels32()
                        };
                    }
                }
                finally
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(tmp);
                    else UnityEngine.Object.DestroyImmediate(tmp);
                }
            }

            return result;
        }

        private static async Task<byte[]> FetchSatelliteTileBytesAsync(int z, int x, int y, string cacheDir, CancellationToken ct)
        {
            string cachePath = !string.IsNullOrEmpty(cacheDir)
                ? Path.Combine(cacheDir, $"sat_{z}_{x}_{y}.jpg")
                : null;

            if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
            {
                try
                {
                    return File.ReadAllBytes(cachePath);
                }
                catch (Exception)
                {
                    // Re-download on read error
                }
            }

            // ESRI World Imagery REST order is /{z}/{y}/{x}
            string url = string.Format(EsriWorldImageryUrlTemplate, z, y, x);
            try
            {
                using (HttpResponseMessage resp = await SharedHttp.GetAsync(url, ct))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    byte[] data = await resp.Content.ReadAsByteArrayAsync();
                    if (!string.IsNullOrEmpty(cachePath) && data != null && data.Length > 64)
                    {
                        try { File.WriteAllBytes(cachePath, data); } catch (Exception) { }
                    }
                    return data;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TrySampleSatelliteRgb(
            Dictionary<long, DecodedSatTile> tiles,
            int zoom,
            double latDeg,
            double lonDeg,
            out Color32 color)
        {
            color = new Color32(90, 115, 70, 255);
            WebMercatorMath.LatLonToTileDouble(latDeg, lonDeg, zoom, out double txD, out double tyD);
            int tx = WebMercatorMath.WrapTileX((int)Math.Floor(txD), zoom);
            int ty = WebMercatorMath.ClampTileY((int)Math.Floor(tyD), zoom);

            if (!tiles.TryGetValue(PackTileKey(tx, ty), out DecodedSatTile tile) || tile.Pixels == null || tile.Width < 2 || tile.Height < 2)
            {
                return false;
            }

            double fracX = txD - Math.Floor(txD);
            double fracY = tyD - Math.Floor(tyD);

            // Texture2D pixel row 0 is bottom of image; slippy tile Y increases top -> bottom
            int px = Math.Clamp((int)(fracX * (tile.Width - 1)), 0, tile.Width - 1);
            int py = Math.Clamp((int)((1.0 - fracY) * (tile.Height - 1)), 0, tile.Height - 1);
            color = tile.Pixels[py * tile.Width + px];
            return true;
        }

        private static bool StitchAndSaveSatelliteMosaic(
            GeoProjectionEnu proj,
            Dictionary<long, DecodedSatTile> tiles,
            int zoom,
            float minX,
            float minZ,
            float spanX,
            float spanZ,
            int resolution,
            string outputPath)
        {
            Texture2D mosaic = new Texture2D(resolution, resolution, TextureFormat.RGB24, mipChain: false);
            try
            {
                Color32[] pixels = new Color32[resolution * resolution];
                float invDenom = 1.0f / Math.Max(1, resolution - 1);
                int validCount = 0;

                for (int py = 0; py < resolution; py++)
                {
                    float v = py * invDenom;
                    float wz = minZ + v * spanZ;
                    int rowOffset = py * resolution;
                    for (int px = 0; px < resolution; px++)
                    {
                        float u = px * invDenom;
                        float wx = minX + u * spanX;
                        GeoPoint gp = proj.EnuToGeo(wx, 0.0, wz);
                        if (TrySampleSatelliteRgb(tiles, zoom, gp.LatitudeDeg, gp.LongitudeDeg, out Color32 rgb))
                        {
                            pixels[rowOffset + px] = rgb;
                            validCount++;
                        }
                        else
                        {
                            pixels[rowOffset + px] = new Color32(95, 118, 76, 255);
                        }
                    }
                }

                if (validCount < (resolution * resolution) / 8)
                {
                    return false;
                }

                mosaic.SetPixels32(pixels);
                mosaic.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                byte[] jpg = ImageConversion.EncodeToJPG(mosaic, 84);
                if (jpg == null || jpg.Length < 128)
                {
                    return false;
                }

                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(outputPath, jpg);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(mosaic);
                else UnityEngine.Object.DestroyImmediate(mosaic);
            }
        }

        private static bool IsPointInsidePolygon(float px, float pz, List<Vec2D> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = poly[i].X, zi = poly[i].Z;
                float xj = poly[j].X, zj = poly[j].Z;
                bool intersect = ((zi > pz) != (zj > pz))
                    && (px < (xj - xi) * (pz - zi) / ((zj - zi) + 1e-6f) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        private static long PackTileKey(int x, int y) => ((long)x << 32) | (uint)y;
    }
}
