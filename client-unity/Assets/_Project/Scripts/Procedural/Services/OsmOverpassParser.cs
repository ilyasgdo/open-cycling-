using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Procedural.Services
{
    /// <summary>
    /// Structural O(N) zero-dependency OpenStreetMap JSON parser (brace-balanced element scanner).
    /// Supports BOTH `out tags geom qt;` (Overpass inline geometry) AND `node + way.nodes` (OSM API 0.6 / classic Overpass).
    /// Because each element object `{ ... }` in `"elements": [...]` is isolated strictly by brace depth,
    /// geometries and tags can NEVER bleed across adjacent ways!
    /// Extracts:
    /// - Exact building footprints + true heights/levels (`package.Buildings`)
    /// - True main road widths &amp; surfaces (`package.RoadSegments`)
    /// - Intersecting &amp; adjacent 3D cross-roads (`package.CrossRoads`)
    /// - Exact Forests, Farmland/Meadows, Residential zones, and Water (`package.BiomePolygons`)
    /// </summary>
    public static class OsmOverpassParser
    {
        private static readonly Regex IdRegex = new Regex(@"""id""\s*:\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex LatLonPairRegex = new Regex(
            @"""lat""\s*:\s*(-?\d+(?:\.\d+)?)\s*,\s*""lon""\s*:\s*(-?\d+(?:\.\d+)?)",
            RegexOptions.Compiled);
        private static readonly Regex TagPairRegex = new Regex(
            @"""([^""]+)""\s*:\s*""([^""]*)""",
            RegexOptions.Compiled);

        public static int ParseIntoPackage(string overpassJson, RoutePackage package, HashSet<long> seenWayIds = null)
        {
            if (string.IsNullOrWhiteSpace(overpassJson) || package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return 0;
            }

            GeoPoint origin = package.TrackPoints[0];
            GeoProjectionEnu proj = new GeoProjectionEnu(origin.LatitudeDeg, origin.LongitudeDeg, origin.ElevationMeters);

            // Precompute trackpoint ENU + cumulative S
            int trackCount = package.TrackPoints.Count;
            float3[] trackEnu = new float3[trackCount];
            double[] trackS = new double[trackCount];
            for (int i = 0; i < trackCount; i++)
            {
                trackEnu[i] = proj.GeoToEnu(package.TrackPoints[i]);
                if (i > 0)
                {
                    trackS[i] = trackS[i - 1] + math.length(trackEnu[i] - trackEnu[i - 1]);
                }
            }

            if (package.BiomePolygons == null) package.BiomePolygons = new List<OsmBiomePolygon>();
            if (package.Buildings == null) package.Buildings = new List<OsmBuildingFootprint>();
            if (package.CrossRoads == null) package.CrossRoads = new List<OsmCrossRoad>();

            // Extract every top-level JSON object inside "elements": [ ... ] strictly by brace depth!
            List<string> elementSlices = ExtractElementsArrayObjects(overpassJson);
            if (elementSlices.Count == 0) return 0;

            // Pass 1: Index all standalone `node` elements (used by OSM API 0.6 & classic Overpass responses)
            Dictionary<long, (double lat, double lon)> nodes = new Dictionary<long, (double, double)>(512);
            for (int i = 0; i < elementSlices.Count; i++)
            {
                string elem = elementSlices[i];
                if (!IsElementType(elem, "node")) continue;
                Match idM = IdRegex.Match(elem);
                Match llM = LatLonPairRegex.Match(elem);
                if (idM.Success && llM.Success
                    && long.TryParse(idM.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long nid)
                    && double.TryParse(llM.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    && double.TryParse(llM.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    nodes[nid] = (lat, lon);
                }
            }

            // Pass 2: Process every `way` object strictly isolated from all other ways
            Dictionary<string, string> tags = new Dictionary<string, string>(16);
            int parsedWayCount = 0;

            for (int i = 0; i < elementSlices.Count; i++)
            {
                string elem = elementSlices[i];
                if (!IsElementType(elem, "way")) continue;

                // Deduplicate ways across overlapping corridor chunks
                if (seenWayIds != null)
                {
                    Match idM = IdRegex.Match(elem);
                    if (idM.Success && long.TryParse(idM.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long wid))
                    {
                        if (!seenWayIds.Add(wid)) continue;
                    }
                }

                // Extract `tags` object strictly inside THIS way
                if (!TryExtractSubBlock(elem, "\"tags\"", '{', '}', out string tagsBlock))
                {
                    continue;
                }
                ParseTagsInto(tagsBlock, tags);
                if (tags.Count == 0) continue;

                // Extract geometry from either `"geometry": [...]` OR `"nodes": [...]` inside THIS way
                List<Vec2D> enuVerts = null;
                if (TryExtractSubBlock(elem, "\"geometry\"", '[', ']', out string geomBlock))
                {
                    enuVerts = ParseInlineGeometry(geomBlock, proj, origin.ElevationMeters);
                }
                else if (nodes.Count > 0 && TryExtractSubBlock(elem, "\"nodes\"", '[', ']', out string nodesBlock))
                {
                    enuVerts = ParseNodeIdsGeometry(nodesBlock, nodes, proj, origin.ElevationMeters);
                }

                if (enuVerts == null || enuVerts.Count < 2) continue;
                ProcessParsedWay(enuVerts, tags, trackEnu, trackS, package);
                parsedWayCount++;
            }

            return parsedWayCount;
        }

        private static List<string> ExtractElementsArrayObjects(string json)
        {
            List<string> results = new List<string>(256);
            int keyIdx = json.IndexOf("\"elements\"", StringComparison.Ordinal);
            if (keyIdx < 0) return results;

            int arrStart = json.IndexOf('[', keyIdx);
            if (arrStart < 0) return results;

            int len = json.Length;
            bool inString = false;
            int braceDepth = 0;
            int objStart = -1;

            for (int i = arrStart + 1; i < len; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inString = false;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    continue;
                }

                if (c == '{')
                {
                    if (braceDepth == 0) objStart = i;
                    braceDepth++;
                }
                else if (c == '}')
                {
                    braceDepth--;
                    if (braceDepth == 0 && objStart >= 0)
                    {
                        results.Add(json.Substring(objStart, i - objStart + 1));
                        objStart = -1;
                    }
                }
                else if (c == ']' && braceDepth == 0)
                {
                    break;
                }
            }

            return results;
        }

        private static bool IsElementType(string elem, string expectedType)
        {
            int typeIdx = elem.IndexOf("\"type\"", StringComparison.Ordinal);
            if (typeIdx < 0 || typeIdx > 48) return false;
            int colon = elem.IndexOf(':', typeIdx + 6);
            if (colon < 0) return false;
            int q1 = elem.IndexOf('"', colon + 1);
            if (q1 < 0) return false;
            int q2 = elem.IndexOf('"', q1 + 1);
            if (q2 < 0) return false;
            return string.Compare(elem, q1 + 1, expectedType, 0, expectedType.Length, StringComparison.Ordinal) == 0
                && (q2 - q1 - 1) == expectedType.Length;
        }

        private static bool TryExtractSubBlock(string elem, string keyLiteral, char openChar, char closeChar, out string content)
        {
            content = null;
            int keyIdx = elem.IndexOf(keyLiteral, StringComparison.Ordinal);
            if (keyIdx < 0) return false;
            int start = elem.IndexOf(openChar, keyIdx + keyLiteral.Length);
            if (start < 0) return false;

            int depth = 0;
            bool inString = false;
            for (int i = start; i < elem.Length; i++)
            {
                char c = elem[i];
                if (inString)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c == openChar) depth++;
                else if (c == closeChar)
                {
                    depth--;
                    if (depth == 0)
                    {
                        content = elem.Substring(start + 1, i - start - 1);
                        return true;
                    }
                }
            }

            return false;
        }

        private static List<Vec2D> ParseInlineGeometry(string geomSlice, GeoProjectionEnu proj, double originAlt)
        {
            MatchCollection pts = LatLonPairRegex.Matches(geomSlice);
            List<Vec2D> enuVerts = new List<Vec2D>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                if (double.TryParse(pts[i].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    && double.TryParse(pts[i].Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    double3 enu = proj.GeoToEnuDouble(lat, lon, originAlt);
                    enuVerts.Add(new Vec2D((float)enu.x, (float)enu.z));
                }
            }
            return enuVerts;
        }

        private static List<Vec2D> ParseNodeIdsGeometry(
            string nodesBlock,
            Dictionary<long, (double lat, double lon)> nodes,
            GeoProjectionEnu proj,
            double originAlt)
        {
            string[] nodeIdStrs = nodesBlock.Split(',');
            List<Vec2D> enuVerts = new List<Vec2D>(nodeIdStrs.Length);
            for (int n = 0; n < nodeIdStrs.Length; n++)
            {
                if (long.TryParse(nodeIdStrs[n].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long nid)
                    && nodes.TryGetValue(nid, out var coord))
                {
                    double3 enu = proj.GeoToEnuDouble(coord.lat, coord.lon, originAlt);
                    enuVerts.Add(new Vec2D((float)enu.x, (float)enu.z));
                }
            }
            return enuVerts;
        }

        private static void ParseTagsInto(string rawTags, Dictionary<string, string> tags)
        {
            tags.Clear();
            MatchCollection tagMatches = TagPairRegex.Matches(rawTags);
            for (int t = 0; t < tagMatches.Count; t++)
            {
                tags[tagMatches[t].Groups[1].Value] = tagMatches[t].Groups[2].Value;
            }
        }

        private static void ProcessParsedWay(
            List<Vec2D> enuVerts,
            Dictionary<string, string> tags,
            float3[] trackEnu,
            double[] trackS,
            RoutePackage package)
        {
            // 1. Highway ways -> main route width/surface + intersecting 3D cross-roads!
            if (tags.TryGetValue("highway", out string hwType))
            {
                string hwLower = hwType.Trim().ToLowerInvariant();
                RoadSurfaceType surface = tags.TryGetValue("surface", out string surfTag)
                    ? OsmOverpassService.MapOsmSurfaceTag(surfTag)
                    : InferSurfaceFromHighwayClass(hwLower);

                float width = ParseWidthMeters(tags);
                bool isBridge = tags.TryGetValue("bridge", out string br) && br != "no";
                bool isTunnel = tags.TryGetValue("tunnel", out string tn) && tn != "no";

                bool overlapsMainRoute = TryFindTrackSpanForWay(enuVerts, trackEnu, trackS, out double startS, out double endS, out int offTrackVertexCount);
                if (overlapsMainRoute)
                {
                    package.RoadSegments.Add(new OsmRoadSegmentMeta
                    {
                        StartS = startS,
                        EndS = endS,
                        Surface = surface,
                        RoadWidthMeters = width,
                        IsBridge = isBridge,
                        IsTunnel = isTunnel
                    });
                }

                // Also emit intersecting / adjacent real drivable/cycleable roads as 3D CrossRoads!
                // (Skip tiny pedestrian footpaths/steps so the map stays clean & crisp)
                bool isRenderableRoad = hwLower != "footway" && hwLower != "steps" && hwLower != "pedestrian"
                    && hwLower != "corridor" && hwLower != "bridleway" && hwLower != "construction" && hwLower != "proposed";

                if (isRenderableRoad && package.CrossRoads.Count < 450)
                {
                    // Include if it's a side/cross road (doesn't completely overlap main route) and passes within 220 m of track
                    bool hasNonOverlappingSection = !overlapsMainRoute || offTrackVertexCount >= 1;
                    if (hasNonOverlappingSection && IsAnyVertexNearTrack(enuVerts, trackEnu, maxDistMeters: 220.0f))
                    {
                        package.CrossRoads.Add(new OsmCrossRoad
                        {
                            Surface = surface,
                            RoadWidthMeters = width,
                            EnuPoints = enuVerts
                        });
                    }
                }
                return;
            }

            if (enuVerts.Count < 3) return;

            // 2. Exact Building Footprints with real GPS coordinates, exact shape & real height
            if (tags.ContainsKey("building"))
            {
                int count = enuVerts.Count;
                if (count >= 4)
                {
                    float dx = enuVerts[0].X - enuVerts[count - 1].X;
                    float dz = enuVerts[0].Z - enuVerts[count - 1].Z;
                    if (dx * dx + dz * dz < 0.04f)
                    {
                        enuVerts.RemoveAt(count - 1);
                    }
                }

                if (enuVerts.Count >= 3 && package.Buildings.Count < 2000)
                {
                    float cx = 0f, cz = 0f;
                    for (int i = 0; i < enuVerts.Count; i++) { cx += enuVerts[i].X; cz += enuVerts[i].Z; }
                    cx /= enuVerts.Count;
                    cz /= enuVerts.Count;

                    if (IsNearTrack(cx, cz, trackEnu, maxDistMeters: 260.0f))
                    {
                        float heightMeters = ParseBuildingHeightMeters(tags, out bool isUrban, out bool hasPitchedRoof);
                        package.Buildings.Add(new OsmBuildingFootprint
                        {
                            HeightMeters = heightMeters,
                            IsUrban = isUrban,
                            HasPitchedRoof = hasPitchedRoof,
                            CenterX = cx,
                            CenterZ = cz,
                            EnuVertices = enuVerts
                        });

                        package.BiomePolygons.Add(new OsmBiomePolygon
                        {
                            Kind = BiomeKind.Building,
                            IsUrban = isUrban,
                            EnuVertices = enuVerts
                        });
                    }
                }
                return;
            }

            // 3. Landuse & Natural Biomes (Forest vs Farmland/Meadow vs Residential vs Water)
            if (TryClassifyBiome(tags, out BiomeKind kind, out bool isUrbanZone))
            {
                package.BiomePolygons.Add(new OsmBiomePolygon
                {
                    Kind = kind,
                    IsUrban = isUrbanZone,
                    EnuVertices = enuVerts
                });
            }
        }

        public static float ParseBuildingHeightMeters(Dictionary<string, string> tags, out bool isUrban, out bool hasPitchedRoof)
        {
            isUrban = false;
            hasPitchedRoof = true;

            string bType = tags.TryGetValue("building", out string bt) ? bt.Trim().ToLowerInvariant() : "yes";
            if (bType == "apartments" || bType == "office" || bType == "commercial" || bType == "hotel" || bType == "retail" || bType == "public" || bType == "civic")
            {
                isUrban = true;
                hasPitchedRoof = false;
            }
            else if (bType == "industrial" || bType == "warehouse")
            {
                isUrban = true;
                hasPitchedRoof = false;
            }

            if (tags.TryGetValue("roof:shape", out string roofShape))
            {
                string rs = roofShape.Trim().ToLowerInvariant();
                if (rs == "flat") hasPitchedRoof = false;
                else if (rs == "gabled" || rs == "hipped" || rs == "pyramidal") hasPitchedRoof = true;
            }

            if (tags.TryGetValue("height", out string hStr))
            {
                string cleaned = hStr.Replace("m", string.Empty).Trim();
                if (float.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out float h) && h >= 2.5f && h <= 160.0f)
                {
                    if (h >= 10.5f) { isUrban = true; hasPitchedRoof = false; }
                    return h;
                }
            }

            if (tags.TryGetValue("building:levels", out string lvStr)
                && float.TryParse(lvStr.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float levels)
                && levels >= 1.0f && levels <= 50.0f)
            {
                if (levels >= 3.0f)
                {
                    isUrban = true;
                    hasPitchedRoof = false;
                }
                return math.clamp(levels * 3.1f + 0.9f, 3.5f, 155.0f);
            }

            switch (bType)
            {
                case "apartments": return 15.0f;
                case "office":
                case "hotel": return 16.5f;
                case "commercial":
                case "retail": return 10.5f;
                case "church":
                case "cathedral": return 18.0f;
                case "industrial":
                case "warehouse": return 8.5f;
                case "barn":
                case "farm_auxiliary":
                case "cowshed": return 5.5f;
                case "garage":
                case "garages":
                case "shed":
                case "hut": return 3.4f;
                case "house":
                case "detached":
                case "semidetached_house":
                case "residential":
                case "farm":
                case "bungalow":
                case "yes":
                default:
                    return 6.6f;
            }
        }

        private static bool TryClassifyBiome(Dictionary<string, string> tags, out BiomeKind kind, out bool isUrban)
        {
            isUrban = false;
            if (tags.TryGetValue("landuse", out string lu))
            {
                string s = lu.Trim().ToLowerInvariant();
                if (s == "forest") { kind = BiomeKind.Forest; return true; }
                if (s == "farmland" || s == "meadow" || s == "pasture" || s == "grass" || s == "orchard" || s == "vineyard")
                {
                    kind = BiomeKind.Farmland;
                    return true;
                }
                if (s == "residential" || s == "industrial" || s == "commercial")
                {
                    kind = BiomeKind.Residential;
                    isUrban = s != "residential";
                    return true;
                }
            }

            if (tags.TryGetValue("natural", out string nat))
            {
                string s = nat.Trim().ToLowerInvariant();
                if (s == "wood") { kind = BiomeKind.Forest; return true; }
                if (s == "water") { kind = BiomeKind.Water; return true; }
                if (s == "grassland" || s == "heath") { kind = BiomeKind.Farmland; return true; }
            }

            if (tags.ContainsKey("waterway"))
            {
                kind = BiomeKind.Water;
                return true;
            }

            kind = BiomeKind.Forest;
            return false;
        }

        private static RoadSurfaceType InferSurfaceFromHighwayClass(string hwLower)
        {
            if (hwLower == "track" || hwLower == "bridleway") return RoadSurfaceType.Gravel;
            if (hwLower == "path") return RoadSurfaceType.Dirt;
            return RoadSurfaceType.Asphalt;
        }

        public static float ParseWidthMeters(Dictionary<string, string> tags)
        {
            if (tags.TryGetValue("width", out string widthStr))
            {
                string cleaned = widthStr.Replace("m", string.Empty).Trim();
                if (float.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out float w) && w >= 2.2f && w <= 24.0f)
                {
                    return w;
                }
            }

            if (tags.TryGetValue("lanes", out string lanesStr) && int.TryParse(lanesStr, out int lanes) && lanes >= 1)
            {
                return Math.Clamp(lanes * 3.25f, 3.5f, 16.0f);
            }

            if (tags.TryGetValue("highway", out string hw))
            {
                switch (hw.Trim().ToLowerInvariant())
                {
                    case "cycleway":
                    case "path":
                    case "footway":
                        return 3.0f;
                    case "track":
                    case "service":
                        return 3.8f;
                    case "living_street":
                    case "residential":
                    case "unclassified":
                        return 5.4f;
                    case "tertiary":
                    case "tertiary_link":
                        return 6.4f;
                    case "secondary":
                    case "secondary_link":
                        return 7.6f;
                    case "primary":
                    case "primary_link":
                    case "trunk":
                        return 9.6f;
                }
            }

            return 6.8f;
        }

        private static bool IsNearTrack(float wx, float wz, float3[] trackEnu, float maxDistMeters)
        {
            float maxSq = maxDistMeters * maxDistMeters;
            int stride = Math.Max(1, trackEnu.Length / 180);
            for (int i = 0; i < trackEnu.Length; i += stride)
            {
                float dx = wx - trackEnu[i].x;
                float dz = wz - trackEnu[i].z;
                if (dx * dx + dz * dz <= maxSq) return true;
            }
            return false;
        }

        private static bool IsAnyVertexNearTrack(List<Vec2D> verts, float3[] trackEnu, float maxDistMeters)
        {
            float maxSq = maxDistMeters * maxDistMeters;
            int stride = Math.Max(1, trackEnu.Length / 160);
            for (int v = 0; v < verts.Count; v++)
            {
                float wx = verts[v].X;
                float wz = verts[v].Z;
                for (int i = 0; i < trackEnu.Length; i += stride)
                {
                    float dx = wx - trackEnu[i].x;
                    float dz = wz - trackEnu[i].z;
                    if (dx * dx + dz * dz <= maxSq) return true;
                }
            }
            return false;
        }

        private static bool TryFindTrackSpanForWay(
            List<Vec2D> wayVerts,
            float3[] trackEnu,
            double[] trackS,
            out double startS,
            out double endS,
            out int offTrackVertexCount)
        {
            startS = double.MaxValue;
            endS = double.MinValue;
            int matches = 0;
            offTrackVertexCount = 0;

            for (int v = 0; v < wayVerts.Count; v++)
            {
                float wx = wayVerts[v].X;
                float wz = wayVerts[v].Z;
                float bestDistSq = 225.0f; // 15 m match threshold for main carriageway
                int bestIdx = -1;

                for (int i = 0; i < trackEnu.Length; i++)
                {
                    float dx = wx - trackEnu[i].x;
                    float dz = wz - trackEnu[i].z;
                    float dSq = dx * dx + dz * dz;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx >= 0)
                {
                    matches++;
                    if (trackS[bestIdx] < startS) startS = trackS[bestIdx];
                    if (trackS[bestIdx] > endS) endS = trackS[bestIdx];
                }
                else
                {
                    offTrackVertexCount++;
                }
            }

            return matches >= 2 && endS > startS;
        }
    }
}
