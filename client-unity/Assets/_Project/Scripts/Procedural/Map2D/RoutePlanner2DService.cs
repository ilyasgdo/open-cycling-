using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Velo.Core.Data.Routes;

namespace Velo.Procedural.Map2D
{
    public readonly struct PlaceSearchResult
    {
        public readonly string DisplayName;
        public readonly double LatitudeDeg;
        public readonly double LongitudeDeg;

        public PlaceSearchResult(string displayName, double latDeg, double lonDeg)
        {
            DisplayName = displayName;
            LatitudeDeg = latDeg;
            LongitudeDeg = lonDeg;
        }
    }

    /// <summary>
    /// Interactive 2D Map route planner [V1 / Sprint C]:
    /// - Manages user waypoints (add, undo, clear, close loop)
    /// - Real OSRM cycling road snapping with GeoJSON coordinates parser + offline densified fallback
    /// - Real OpenStreetMap Nominatim place search ("Alpe d'Huez", "Mont Ventoux", "Paris"...)
    /// - Generates RoutePackage previews (distance, D+, elevation profile)
    /// </summary>
    public sealed class RoutePlanner2DService
    {
        public const string DefaultOsrmCyclingEndpoint = "https://router.project-osrm.org/route/v1/cycling";
        public const string DefaultNominatimEndpoint = "https://nominatim.openstreetmap.org/search";

        private static readonly HttpClient SharedHttp = CreateHttpClient();
        private static readonly Regex CoordinatePairRegex = new Regex(
            @"\[\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*\]",
            RegexOptions.Compiled);
        private static readonly Regex NominatimItemRegex = new Regex(
            @"\{[^{}]*""lat""\s*:\s*""(-?\d+(?:\.\d+)?)""[^{}]*""lon""\s*:\s*""(-?\d+(?:\.\d+)?)""[^{}]*""display_name""\s*:\s*""([^""]*)""[^{}]*\}",
            RegexOptions.Compiled);

        private readonly List<GeoPoint> _waypoints = new List<GeoPoint>(32);

        public IReadOnlyList<GeoPoint> Waypoints => _waypoints;

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VELO-IndoorCycling/0.3 (Interactive 2D Route Planner)");
            return client;
        }

        public static readonly PlaceSearchResult[] IconicCyclingPresets =
        {
            new PlaceSearchResult("Alpe d'Huez (Isère)", 45.0911, 6.0681),
            new PlaceSearchResult("Mont Ventoux (Bédoin)", 44.1242, 5.1806),
            new PlaceSearchResult("Col du Galibier", 45.0641, 6.4077),
            new PlaceSearchResult("Col du Tourmalet", 42.9083, 0.1456),
            new PlaceSearchResult("Paris — Longchamp", 48.8594, 2.2314),
            new PlaceSearchResult("Nice — Promenade des Anglais", 43.6947, 7.2597)
        };

        public void ClearWaypoints() => _waypoints.Clear();

        public void AddWaypoint(double latDeg, double lonDeg, double elevMeters = 0.0)
        {
            _waypoints.Add(new GeoPoint(latDeg, lonDeg, elevMeters));
        }

        public void UndoLastWaypoint()
        {
            if (_waypoints.Count > 0)
            {
                _waypoints.RemoveAt(_waypoints.Count - 1);
            }
        }

        public bool CloseLoop()
        {
            if (_waypoints.Count < 2) return false;
            GeoPoint first = _waypoints[0];
            GeoPoint last = _waypoints[_waypoints.Count - 1];
            double dist = GpxRouteImporter.HaversineMeters(first.LatitudeDeg, first.LongitudeDeg, last.LatitudeDeg, last.LongitudeDeg);
            if (dist < 20.0) return false;
            _waypoints.Add(first);
            return true;
        }

        public string BuildOsrmRequestUrl(string baseEndpoint = DefaultOsrmCyclingEndpoint)
        {
            if (_waypoints.Count < 2) return string.Empty;

            StringBuilder sb = new StringBuilder(baseEndpoint.Length + _waypoints.Count * 24 + 48);
            sb.Append(baseEndpoint.TrimEnd('/')).Append('/');
            for (int i = 0; i < _waypoints.Count; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append(_waypoints[i].LongitudeDeg.ToString("F6", CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(_waypoints[i].LatitudeDeg.ToString("F6", CultureInfo.InvariantCulture));
            }
            sb.Append("?overview=full&geometries=geojson");
            return sb.ToString();
        }

        /// <summary>
        /// Parses the first route's GeoJSON LineString `coordinates: [[lon, lat], ...]` from an OSRM JSON response.
        /// </summary>
        public static List<GeoPoint> ParseOsrmGeoJsonCoordinates(string osrmJson)
        {
            List<GeoPoint> points = new List<GeoPoint>(256);
            if (string.IsNullOrWhiteSpace(osrmJson)) return points;

            int geomIdx = osrmJson.IndexOf("\"geometry\"", StringComparison.Ordinal);
            if (geomIdx < 0) return points;
            int coordIdx = osrmJson.IndexOf("\"coordinates\"", geomIdx, StringComparison.Ordinal);
            if (coordIdx < 0) return points;
            int openBracket = osrmJson.IndexOf("[[", coordIdx, StringComparison.Ordinal);
            if (openBracket < 0) return points;
            int closeBracket = osrmJson.IndexOf("]]", openBracket, StringComparison.Ordinal);
            if (closeBracket < 0) return points;

            string slice = osrmJson.Substring(openBracket, (closeBracket - openBracket) + 2);
            MatchCollection matches = CoordinatePairRegex.Matches(slice);
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
                    && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                {
                    points.Add(new GeoPoint(lat, lon, 0.0));
                }
            }
            return points;
        }

        /// <summary>
        /// Densifies sparse straight-line waypoints so every segment has samples spaced at most `maxStepMeters`
        /// for accurate DEM sampling and smooth 3D road splines even when offline.
        /// </summary>
        public static List<GeoPoint> DensifyTrackPoints(IReadOnlyList<GeoPoint> source, double maxStepMeters = 35.0)
        {
            List<GeoPoint> dense = new List<GeoPoint>(Math.Max(16, source.Count * 4));
            if (source == null || source.Count == 0) return dense;

            dense.Add(source[0]);
            for (int i = 1; i < source.Count; i++)
            {
                GeoPoint a = source[i - 1];
                GeoPoint b = source[i];
                double dist = GpxRouteImporter.HaversineMeters(a.LatitudeDeg, a.LongitudeDeg, b.LatitudeDeg, b.LongitudeDeg);
                int steps = Math.Max(1, (int)Math.Ceiling(dist / Math.Max(5.0, maxStepMeters)));
                for (int s = 1; s <= steps; s++)
                {
                    double t = (double)s / steps;
                    dense.Add(new GeoPoint(
                        a.LatitudeDeg + (b.LatitudeDeg - a.LatitudeDeg) * t,
                        a.LongitudeDeg + (b.LongitudeDeg - a.LongitudeDeg) * t,
                        a.ElevationMeters + (b.ElevationMeters - a.ElevationMeters) * t));
                }
            }
            return dense;
        }

        /// <summary>
        /// Searches real geographic places via OpenStreetMap Nominatim (plus instant local preset match).
        /// </summary>
        public static async Task<List<PlaceSearchResult>> SearchPlaceAsync(string query, CancellationToken ct = default)
        {
            List<PlaceSearchResult> results = new List<PlaceSearchResult>(6);
            if (string.IsNullOrWhiteSpace(query)) return results;

            string q = query.Trim();

            // Check iconic presets first for instant match even offline
            for (int i = 0; i < IconicCyclingPresets.Length; i++)
            {
                if (IconicCyclingPresets[i].DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(IconicCyclingPresets[i]);
                }
            }

            try
            {
                string url = $"{DefaultNominatimEndpoint}?format=json&limit=5&q={Uri.EscapeDataString(q)}";
                using (HttpResponseMessage resp = await SharedHttp.GetAsync(url, ct))
                {
                    if (resp.IsSuccessStatusCode)
                    {
                        string json = await resp.Content.ReadAsStringAsync();
                        MatchCollection matches = NominatimItemRegex.Matches(json);
                        for (int i = 0; i < matches.Count; i++)
                        {
                            Match m = matches[i];
                            if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                            {
                                string name = Regex.Unescape(m.Groups[3].Value);
                                if (name.Length > 56) name = name.Substring(0, 56) + "…";
                                results.Add(new PlaceSearchResult(name, lat, lon));
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Offline fallback: return any preset matches found above
            }

            return results;
        }

        public async Task<RoutePackage> BuildRoutedPackageAsync(
            string routeName = "Custom 2D Route",
            bool allowNetworkRouting = false,
            CancellationToken ct = default)
        {
            if (_waypoints.Count < 2)
            {
                throw new InvalidOperationException("At least 2 waypoints are required to build a route.");
            }

            List<GeoPoint> routedPoints = null;

            if (allowNetworkRouting)
            {
                string url = BuildOsrmRequestUrl();
                try
                {
                    using (HttpResponseMessage resp = await SharedHttp.GetAsync(url, ct))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string json = await resp.Content.ReadAsStringAsync();
                            List<GeoPoint> parsed = ParseOsrmGeoJsonCoordinates(json);
                            if (parsed.Count >= 2)
                            {
                                routedPoints = parsed;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Fallback to direct waypoint densification
                }
            }

            List<GeoPoint> finalTrack = routedPoints != null && routedPoints.Count >= 2
                ? DensifyTrackPoints(GpxRouteImporter.DeduplicatePoints(routedPoints, 4.0), 40.0)
                : DensifyTrackPoints(_waypoints, 35.0);

            return GpxRouteImporter.BuildBasePackage(routeName, finalTrack);
        }
    }
}
