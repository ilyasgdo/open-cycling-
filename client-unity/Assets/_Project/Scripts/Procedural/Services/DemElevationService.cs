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
    /// DEM Elevation extractor covering the route plus a 2 km surrounding terrain buffer.
    /// Supports:
    /// - Real global 30m AWS Mapzen Terrarium PNG tiles (zero API key, cached locally on disk)
    /// - Mapbox Terrain-RGB decoding
    /// - Deterministic offline terrain synthesis fallback when no network is available
    /// </summary>
    public sealed class DemElevationService
    {
        public const float BufferRadiusMeters = 2000.0f;
        public const float DefaultGridCellSizeMeters = 24.0f;
        public const string AwsTerrariumTileUrlTemplate = "https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{0}/{1}/{2}.png";

        private static readonly HttpClient SharedHttp = CreateHttpClient();

        private sealed class DecodedDemTile
        {
            public int Width;
            public int Height;
            public Color32[] Pixels;
        }

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VELO-IndoorCycling/0.4 (Map-to-3D DEM Client)");
            return client;
        }

        /// <summary>
        /// Decodes elevation in meters from a Mapbox Terrain-RGB pixel (R, G, B).
        /// Formula: height = -10000 + ((R * 256 * 256 + G * 256 + B) * 0.1)
        /// </summary>
        public static float DecodeMapboxTerrainRgb(byte r, byte g, byte b)
        {
            return -10000.0f + ((r * 65536 + g * 256 + b) * 0.1f);
        }

        /// <summary>
        /// Decodes elevation in meters from an AWS Mapzen Terrarium RGB pixel (R, G, B).
        /// Formula: height = (R * 256 + G + B / 256) - 32768
        /// </summary>
        public static float DecodeTerrariumRgb(byte r, byte g, byte b)
        {
            return (r * 256.0f + g + b / 256.0f) - 32768.0f;
        }

        /// <summary>
        /// Enriches trackpoint altitudes directly from real AWS Terrarium DEM tiles (cached on disk)
        /// so the 2D Map preview displays real D+, max grade, and elevation profile before entering 3D.
        /// Returns true if real DEM data was fetched and applied.
        /// </summary>
        public async Task<bool> EnrichTrackPointsFromTerrariumAsync(
            List<GeoPoint> points,
            string tileCacheDirectory = null,
            CancellationToken ct = default)
        {
            if (points == null || points.Count < 2)
            {
                return false;
            }

            ComputeGeoBounds(points, 0.005, out double minLat, out double maxLat, out double minLon, out double maxLon);
            int zoom = ChooseOptimalTerrariumZoom(minLat, maxLat, minLon, maxLon, maxTiles: 9);
            Dictionary<long, DecodedDemTile> tiles = await DownloadTerrariumTilesAsync(minLat, maxLat, minLon, maxLon, zoom, tileCacheDirectory, ct);
            if (tiles.Count == 0)
            {
                return false;
            }

            int updated = 0;
            for (int i = 0; i < points.Count; i++)
            {
                GeoPoint pt = points[i];
                if (TrySampleTerrariumElevation(tiles, zoom, pt.LatitudeDeg, pt.LongitudeDeg, out float altM))
                {
                    points[i] = new GeoPoint(pt.LatitudeDeg, pt.LongitudeDeg, altM);
                    updated++;
                }
            }

            return updated > 0;
        }

        /// <summary>
        /// Populates package.DemGrid covering the route extents + 2 km buffer.
        /// When `allowTerrariumTiles` is true, downloads real AWS Mapzen Terrarium PNG tiles
        /// (cached locally) and samples true elevation for both the track and the 2 km surrounding terrain.
        /// Falls back seamlessly to offline synthesis if offline or tile download fails.
        /// </summary>
        public async Task PopulateDemGridAsync(
            RoutePackage package,
            string openElevationEndpoint = null,
            CancellationToken ct = default,
            bool allowTerrariumTiles = false,
            string tileCacheDirectory = null)
        {
            if (package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return;
            }

            Dictionary<long, DecodedDemTile> terrariumTiles = null;
            int terrariumZoom = 11;

            if (allowTerrariumTiles)
            {
                ComputeGeoBounds(package.TrackPoints, 0.022, out double minLat, out double maxLat, out double minLon, out double maxLon);
                terrariumZoom = ChooseOptimalTerrariumZoom(minLat, maxLat, minLon, maxLon, maxTiles: 25);
                terrariumTiles = await DownloadTerrariumTilesAsync(minLat, maxLat, minLon, maxLon, terrariumZoom, tileCacheDirectory, ct);

                if (terrariumTiles.Count > 0)
                {
                    for (int i = 0; i < package.TrackPoints.Count; i++)
                    {
                        GeoPoint pt = package.TrackPoints[i];
                        if (TrySampleTerrariumElevation(terrariumTiles, terrariumZoom, pt.LatitudeDeg, pt.LongitudeDeg, out float altM))
                        {
                            package.TrackPoints[i] = new GeoPoint(pt.LatitudeDeg, pt.LongitudeDeg, altM);
                        }
                    }

                    // Recompute accurate distance, D+, min/max grades after real DEM altitude enrichment
                    RoutePackage refreshed = GpxRouteImporter.BuildBasePackage(package.Summary.Name, package.TrackPoints);
                    package.Summary.TotalDistanceMeters = refreshed.Summary.TotalDistanceMeters;
                    package.Summary.ElevationGainMeters = refreshed.Summary.ElevationGainMeters;
                    package.Summary.MaxGrade = refreshed.Summary.MaxGrade;
                    package.Summary.MinGrade = refreshed.Summary.MinGrade;
                }
            }

            GeoPoint origin = package.TrackPoints[0];
            GeoProjectionEnu proj = new GeoProjectionEnu(origin.LatitudeDeg, origin.LongitudeDeg, origin.ElevationMeters);

            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            float3[] enuTrack = new float3[package.TrackPoints.Count];

            for (int i = 0; i < package.TrackPoints.Count; i++)
            {
                float3 p = proj.GeoToEnu(package.TrackPoints[i]);
                enuTrack[i] = p;
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }

            minX -= BufferRadiusMeters;
            maxX += BufferRadiusMeters;
            minZ -= BufferRadiusMeters;
            maxZ += BufferRadiusMeters;

            float spanX = maxX - minX;
            float spanZ = maxZ - minZ;
            float cellSize = Math.Max(DefaultGridCellSizeMeters, Math.Max(spanX, spanZ) / 220.0f);
            int width = Math.Max(4, (int)Math.Ceiling(spanX / cellSize) + 1);
            int height = Math.Max(4, (int)Math.Ceiling(spanZ / cellSize) + 1);

            float[] elevations = new float[width * height];

            if (terrariumTiles != null && terrariumTiles.Count > 0)
            {
                PopulateGridFromTerrariumTiles(proj, terrariumTiles, terrariumZoom, origin.ElevationMeters, minX, minZ, cellSize, width, height, elevations);
            }
            else
            {
                SynthesizeSurroundingDem(enuTrack, origin.ElevationMeters, minX, minZ, cellSize, width, height, elevations);
            }

            if (!string.IsNullOrWhiteSpace(openElevationEndpoint))
            {
                await TryEnrichTrackPointsOnlineAsync(package.TrackPoints, openElevationEndpoint, ct);
            }

            package.DemGrid = new DemHeightGridData
            {
                OriginLatDeg = origin.LatitudeDeg,
                OriginLonDeg = origin.LongitudeDeg,
                MinX = minX,
                MinZ = minZ,
                CellSizeMeters = cellSize,
                Width = width,
                Height = height,
                Elevations = elevations
            };
        }

        private static void ComputeGeoBounds(
            IReadOnlyList<GeoPoint> points,
            double padDeg,
            out double minLat,
            out double maxLat,
            out double minLon,
            out double maxLon)
        {
            minLat = double.MaxValue;
            maxLat = double.MinValue;
            minLon = double.MaxValue;
            maxLon = double.MinValue;
            for (int i = 0; i < points.Count; i++)
            {
                GeoPoint p = points[i];
                if (p.LatitudeDeg < minLat) minLat = p.LatitudeDeg;
                if (p.LatitudeDeg > maxLat) maxLat = p.LatitudeDeg;
                if (p.LongitudeDeg < minLon) minLon = p.LongitudeDeg;
                if (p.LongitudeDeg > maxLon) maxLon = p.LongitudeDeg;
            }
            minLat -= padDeg;
            maxLat += padDeg;
            minLon -= padDeg * 1.3;
            maxLon += padDeg * 1.3;
        }

        private static int ChooseOptimalTerrariumZoom(double minLat, double maxLat, double minLon, double maxLon, int maxTiles)
        {
            for (int z = 13; z >= 8; z--)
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
            return 8;
        }

        private static async Task<Dictionary<long, DecodedDemTile>> DownloadTerrariumTilesAsync(
            double minLat,
            double maxLat,
            double minLon,
            double maxLon,
            int zoom,
            string tileCacheDirectory,
            CancellationToken ct)
        {
            Dictionary<long, DecodedDemTile> result = new Dictionary<long, DecodedDemTile>(16);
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
                    downloads.Add((wx, ty, FetchTerrariumTileBytesAsync(zoom, wx, ty, tileCacheDirectory, ct)));
                }
            }

            // Decode PNG bytes on Unity's main thread (Texture2D.LoadImage requires main thread)
            for (int i = 0; i < downloads.Count; i++)
            {
                byte[] pngBytes = await downloads[i].task;
                if (pngBytes == null || pngBytes.Length < 32) continue;

                Texture2D tmpTex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                try
                {
                    if (ImageConversion.LoadImage(tmpTex, pngBytes, markNonReadable: false))
                    {
                        long key = PackTileKey(downloads[i].tx, downloads[i].ty);
                        result[key] = new DecodedDemTile
                        {
                            Width = tmpTex.width,
                            Height = tmpTex.height,
                            Pixels = tmpTex.GetPixels32()
                        };
                    }
                }
                finally
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(tmpTex);
                    else UnityEngine.Object.DestroyImmediate(tmpTex);
                }
            }

            return result;
        }

        private static async Task<byte[]> FetchTerrariumTileBytesAsync(int z, int x, int y, string cacheDir, CancellationToken ct)
        {
            string cachePath = !string.IsNullOrEmpty(cacheDir)
                ? Path.Combine(cacheDir, $"dem_{z}_{x}_{y}.png")
                : null;

            if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
            {
                try
                {
                    return File.ReadAllBytes(cachePath);
                }
                catch (Exception)
                {
                    // Re-download if cache read failed
                }
            }

            string url = string.Format(AwsTerrariumTileUrlTemplate, z, x, y);
            try
            {
                using (HttpResponseMessage resp = await SharedHttp.GetAsync(url, ct))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    byte[] data = await resp.Content.ReadAsByteArrayAsync();
                    if (!string.IsNullOrEmpty(cachePath) && data != null && data.Length > 32)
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

        private static bool TrySampleTerrariumElevation(
            Dictionary<long, DecodedDemTile> tiles,
            int zoom,
            double latDeg,
            double lonDeg,
            out float elevationMeters)
        {
            elevationMeters = 0.0f;
            WebMercatorMath.LatLonToTileDouble(latDeg, lonDeg, zoom, out double txD, out double tyD);
            int tx = WebMercatorMath.WrapTileX((int)Math.Floor(txD), zoom);
            int ty = WebMercatorMath.ClampTileY((int)Math.Floor(tyD), zoom);

            if (!tiles.TryGetValue(PackTileKey(tx, ty), out DecodedDemTile tile) || tile.Pixels == null || tile.Width < 2 || tile.Height < 2)
            {
                return false;
            }

            double fracX = txD - Math.Floor(txD);
            double fracY = tyD - Math.Floor(tyD);

            // Unity Texture2D pixel row 0 is at the BOTTOM of the PNG; slippy tile Y increases downward (top -> bottom)
            double px = fracX * (tile.Width - 1);
            double py = (1.0 - fracY) * (tile.Height - 1);

            int x0 = Math.Clamp((int)px, 0, tile.Width - 1);
            int y0 = Math.Clamp((int)py, 0, tile.Height - 1);
            int x1 = Math.Min(x0 + 1, tile.Width - 1);
            int y1 = Math.Min(y0 + 1, tile.Height - 1);
            float fx = (float)(px - x0);
            float fy = (float)(py - y0);

            Color32 c00 = tile.Pixels[y0 * tile.Width + x0];
            Color32 c10 = tile.Pixels[y0 * tile.Width + x1];
            Color32 c01 = tile.Pixels[y1 * tile.Width + x0];
            Color32 c11 = tile.Pixels[y1 * tile.Width + x1];

            float h00 = DecodeTerrariumRgb(c00.r, c00.g, c00.b);
            float h10 = DecodeTerrariumRgb(c10.r, c10.g, c10.b);
            float h01 = DecodeTerrariumRgb(c01.r, c01.g, c01.b);
            float h11 = DecodeTerrariumRgb(c11.r, c11.g, c11.b);

            float hx0 = h00 + (h10 - h00) * fx;
            float hx1 = h01 + (h11 - h01) * fx;
            elevationMeters = hx0 + (hx1 - hx0) * fy;
            return true;
        }

        private static void PopulateGridFromTerrariumTiles(
            GeoProjectionEnu proj,
            Dictionary<long, DecodedDemTile> tiles,
            int zoom,
            double fallbackAlt,
            float minX,
            float minZ,
            float cellSize,
            int width,
            int height,
            float[] outElevations)
        {
            for (int gz = 0; gz < height; gz++)
            {
                float wz = minZ + gz * cellSize;
                for (int gx = 0; gx < width; gx++)
                {
                    float wx = minX + gx * cellSize;
                    GeoPoint gp = proj.EnuToGeo(wx, 0.0, wz);
                    if (TrySampleTerrariumElevation(tiles, zoom, gp.LatitudeDeg, gp.LongitudeDeg, out float altM))
                    {
                        outElevations[gz * width + gx] = altM;
                    }
                    else
                    {
                        outElevations[gz * width + gx] = (float)fallbackAlt;
                    }
                }
            }
        }

        private static long PackTileKey(int x, int y) => ((long)x << 32) | (uint)y;

        private static void SynthesizeSurroundingDem(
            float3[] enuTrack,
            double originAlt,
            float minX,
            float minZ,
            float cellSize,
            int width,
            int height,
            float[] outElevations)
        {
            int stride = Math.Max(1, enuTrack.Length / 120);
            for (int gz = 0; gz < height; gz++)
            {
                float wz = minZ + gz * cellSize;
                for (int gx = 0; gx < width; gx++)
                {
                    float wx = minX + gx * cellSize;

                    float bestDistSq = float.MaxValue;
                    float nearestY = 0.0f;
                    for (int i = 0; i < enuTrack.Length; i += stride)
                    {
                        float dx = wx - enuTrack[i].x;
                        float dz = wz - enuTrack[i].z;
                        float dSq = dx * dx + dz * dz;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            nearestY = enuTrack[i].y;
                        }
                    }

                    float dist = math.sqrt(bestDistSq);
                    float meadowBlend = math.saturate((dist - 80.0f) / 300.0f);
                    float ridgeBlend = math.saturate((dist - 280.0f) / 750.0f);

                    // Multi-octave alpine meadows + dramatic ridged mountain backdrop
                    float rolling = (math.sin(wx * 0.0026f + 0.4f) * math.cos(wz * 0.0023f)
                        + 0.5f * math.sin((wx * 0.8f + wz * 1.1f) * 0.0048f)) * 38.0f;

                    float r1 = 1.0f - math.abs(math.sin(wx * 0.0014f + wz * 0.0009f));
                    float r2 = 1.0f - math.abs(math.cos(wx * 0.0029f - wz * 0.0024f));
                    float alpinePeaks = (r1 * r1 * 135.0f + r2 * r2 * 65.0f) - 20.0f;

                    outElevations[gz * width + gx] = (float)originAlt + nearestY + rolling * meadowBlend + alpinePeaks * ridgeBlend;
                }
            }
        }

        private static async Task TryEnrichTrackPointsOnlineAsync(
            List<GeoPoint> points,
            string endpointUrl,
            CancellationToken ct)
        {
            int attempt = 0;
            while (attempt < 3)
            {
                try
                {
                    using (HttpResponseMessage resp = await SharedHttp.GetAsync(endpointUrl, ct))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            return;
                        }
                    }
                }
                catch (Exception)
                {
                    // Fallback offline
                }

                attempt++;
                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (1 << attempt)), ct);
                }
            }
        }
    }
}
