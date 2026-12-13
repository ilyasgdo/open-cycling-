using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Velo.Core.Data.Routes
{
    /// <summary>
    /// Pure C# GPX track importer: parses &lt;trkpt&gt;, deduplicates points closer than 2 m,
    /// computes distance, positive elevation gain (D+), min/max grade, and deterministic route hash.
    /// </summary>
    public static class GpxRouteImporter
    {
        private const double EarthRadiusMeters = 6371008.8;
        private const double MinPointSpacingMeters = 2.0;

        public static RoutePackage ImportFromFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException("GPX file not found", filePath);
            }

            string xml = File.ReadAllText(filePath, Encoding.UTF8);
            string fallbackName = Path.GetFileNameWithoutExtension(filePath);
            return ImportFromXml(xml, fallbackName);
        }

        public static RoutePackage ImportFromXml(string gpxXml, string fallbackName = "Imported Route")
        {
            if (string.IsNullOrWhiteSpace(gpxXml))
            {
                throw new ArgumentException("GPX XML content is empty.", nameof(gpxXml));
            }

            string routeName = fallbackName;
            List<GeoPoint> rawPoints = new List<GeoPoint>(512);

            XmlDocument doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(gpxXml);

            XmlNodeList nameNodes = doc.GetElementsByTagName("name");
            if (nameNodes.Count > 0 && !string.IsNullOrWhiteSpace(nameNodes[0].InnerText))
            {
                routeName = nameNodes[0].InnerText.Trim();
            }

            XmlNodeList ptNodes = doc.GetElementsByTagName("trkpt");
            if (ptNodes.Count == 0)
            {
                ptNodes = doc.GetElementsByTagName("rtept");
            }

            for (int i = 0; i < ptNodes.Count; i++)
            {
                XmlNode node = ptNodes[i];
                XmlAttributeCollection attrs = node.Attributes;
                if (attrs == null) continue;

                string latStr = attrs["lat"]?.Value;
                string lonStr = attrs["lon"]?.Value;
                if (!double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    || !double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    continue;
                }

                double ele = 0.0;
                for (int c = 0; c < node.ChildNodes.Count; c++)
                {
                    XmlNode child = node.ChildNodes[c];
                    if (child.LocalName == "ele")
                    {
                        double.TryParse(child.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out ele);
                        break;
                    }
                }

                rawPoints.Add(new GeoPoint(lat, lon, ele));
            }

            if (rawPoints.Count < 2)
            {
                throw new InvalidDataException("GPX track must contain at least 2 valid trackpoints.");
            }

            // Deduplicate overly close trackpoints (< 2 m) to prevent zero-length spline segments
            List<GeoPoint> filtered = DeduplicatePoints(rawPoints, MinPointSpacingMeters);
            RoutePackage pkg = BuildBasePackage(routeName, filtered);
            return pkg;
        }

        public static List<GeoPoint> DeduplicatePoints(List<GeoPoint> points, double minSpacingMeters)
        {
            List<GeoPoint> result = new List<GeoPoint>(points.Count);
            if (points.Count == 0) return result;

            result.Add(points[0]);
            GeoPoint lastKept = points[0];

            for (int i = 1; i < points.Count - 1; i++)
            {
                double dist = HaversineMeters(lastKept.LatitudeDeg, lastKept.LongitudeDeg, points[i].LatitudeDeg, points[i].LongitudeDeg);
                if (dist >= minSpacingMeters)
                {
                    result.Add(points[i]);
                    lastKept = points[i];
                }
            }

            GeoPoint endPt = points[points.Count - 1];
            if (HaversineMeters(lastKept.LatitudeDeg, lastKept.LongitudeDeg, endPt.LatitudeDeg, endPt.LongitudeDeg) >= 0.5 || result.Count == 1)
            {
                result.Add(endPt);
            }

            return result;
        }

        public static RoutePackage BuildBasePackage(string routeName, List<GeoPoint> points)
        {
            double totalDist = 0.0;
            double elevGain = 0.0;
            float maxGrade = -1.0f;
            float minGrade = 1.0f;

            for (int i = 1; i < points.Count; i++)
            {
                double segDist = HaversineMeters(
                    points[i - 1].LatitudeDeg, points[i - 1].LongitudeDeg,
                    points[i].LatitudeDeg, points[i].LongitudeDeg);
                double dElev = points[i].ElevationMeters - points[i - 1].ElevationMeters;
                totalDist += segDist;
                if (dElev > 0.0) elevGain += dElev;

                if (segDist >= 2.0)
                {
                    float g = (float)Math.Clamp(dElev / segDist, -0.35, 0.35);
                    if (g > maxGrade) maxGrade = g;
                    if (g < minGrade) minGrade = g;
                }
            }

            double loopClosureDist = HaversineMeters(
                points[0].LatitudeDeg, points[0].LongitudeDeg,
                points[points.Count - 1].LatitudeDeg, points[points.Count - 1].LongitudeDeg);

            RoutePackage pkg = new RoutePackage
            {
                TrackPoints = points,
                Summary = new RouteSummary
                {
                    RouteHash = ComputeRouteHash(points),
                    Name = routeName,
                    TotalDistanceMeters = totalDist,
                    ElevationGainMeters = elevGain,
                    MaxGrade = maxGrade > -1.0f ? maxGrade : 0.0f,
                    MinGrade = minGrade < 1.0f ? minGrade : 0.0f,
                    IsLoop = loopClosureDist <= 120.0
                }
            };

            // Default single asphalt segment until Overpass OSM enrichment refines surface/width
            pkg.RoadSegments.Add(new OsmRoadSegmentMeta
            {
                StartS = 0.0,
                EndS = totalDist,
                Surface = RoadSurfaceType.Asphalt,
                RoadWidthMeters = 7.0f,
                IsBridge = false,
                IsTunnel = false
            });

            return pkg;
        }

        public static double HaversineMeters(double lat1Deg, double lon1Deg, double lat2Deg, double lon2Deg)
        {
            const double Deg2Rad = Math.PI / 180.0;
            double dLat = (lat2Deg - lat1Deg) * Deg2Rad;
            double dLon = (lon2Deg - lon1Deg) * Deg2Rad;
            double lat1 = lat1Deg * Deg2Rad;
            double lat2 = lat2Deg * Deg2Rad;

            double sinLat = Math.Sin(dLat * 0.5);
            double sinLon = Math.Sin(dLon * 0.5);
            double a = sinLat * sinLat + Math.Cos(lat1) * Math.Cos(lat2) * sinLon * sinLon;
            double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0.0, 1.0 - a)));
            return EarthRadiusMeters * c;
        }

        public static string ComputeRouteHash(List<GeoPoint> points)
        {
            StringBuilder sb = new StringBuilder(points.Count * 24);
            for (int i = 0; i < points.Count; i++)
            {
                sb.Append(Math.Round(points[i].LatitudeDeg, 5).ToString(CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(Math.Round(points[i].LongitudeDeg, 5).ToString(CultureInfo.InvariantCulture));
                sb.Append(';');
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                StringBuilder hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return hex.ToString();
            }
        }
    }
}
