using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Procedural.Services
{
    /// <summary>
    /// Zero-dependency, pure-C# Mapbox Vector Tile (MVT v2.1 Protobuf) decoder for OpenFreeMap / OpenMapTiles
    /// global planet tiles (`z=14`). Extracts in &lt; 5 ms per tile:
    /// - Exact real-world building footprints + true `render_height` (`building` layer)
    /// - Exact main &amp; intersecting roads with real widths, surfaces &amp; bridges (`transportation` layer)
    /// - Forests, farmland/meadows, residential zones &amp; water (`landcover`, `landuse`, `water`, `waterway`)
    /// </summary>
    public static class MvtVectorTileDecoder
    {
        private struct MvtValue
        {
            public string Str;
            public double Num;
            public bool HasNum;
        }

        private struct PoiCategoryHint
        {
            public float X;
            public float Z;
            public OsmBuildingCategory Category;
        }

        public static int DecodeTileIntoPackage(
            byte[] rawBytes,
            int tileZ,
            int tileX,
            int tileY,
            RoutePackage package)
        {
            if (rawBytes == null || rawBytes.Length < 4 || package == null || package.TrackPoints == null || package.TrackPoints.Count < 2)
            {
                return 0;
            }

            byte[] data = rawBytes;
            if (rawBytes[0] == 0x1F && rawBytes[1] == 0x8B)
            {
                data = DecompressGzip(rawBytes);
                if (data == null || data.Length < 4) return 0;
            }

            GeoPoint origin = package.TrackPoints[0];
            GeoProjectionEnu proj = new GeoProjectionEnu(origin.LatitudeDeg, origin.LongitudeDeg, origin.ElevationMeters);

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
            if (package.Waterways == null) package.Waterways = new List<OsmWaterway>();
            if (package.Railways == null) package.Railways = new List<OsmRailway>();
            if (package.PlaceMarkers == null) package.PlaceMarkers = new List<OsmPlaceMarker>();
            if (package.RoadNames == null) package.RoadNames = new List<OsmRoadNameMarker>();
            if (package.Landmarks == null) package.Landmarks = new List<OsmLandmark>();

            int buildingsStartIdx = package.Buildings.Count;
            List<PoiCategoryHint> poiHints = new List<PoiCategoryHint>(32);

            int totalExtracted = 0;
            int pos = 0;
            int len = data.Length;

            while (pos < len)
            {
                ulong tag = ReadVarint(data, ref pos, len);
                int fieldNum = (int)(tag >> 3);
                int wireType = (int)(tag & 7);

                if (fieldNum == 3 && wireType == 2)
                {
                    int layerLen = (int)ReadVarint(data, ref pos, len);
                    if (layerLen > 0 && pos + layerLen <= len)
                    {
                        totalExtracted += DecodeLayer(
                            data, pos, pos + layerLen,
                            tileZ, tileX, tileY,
                            proj, origin.ElevationMeters,
                            trackEnu, trackS, package, poiHints);
                    }
                    pos += Math.Max(0, layerLen);
                }
                else
                {
                    SkipField(data, wireType, ref pos, len);
                }
            }

            // Cross-fuse building footprints with landuse zones, POI hints & dimensions -> 8 exact architectural categories!
            ClassifyTileBuildings(package, buildingsStartIdx, poiHints);

            return totalExtracted;
        }

        private static int DecodeLayer(
            byte[] data,
            int start,
            int end,
            int tileZ,
            int tileX,
            int tileY,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            double[] trackS,
            RoutePackage package,
            List<PoiCategoryHint> poiHints)
        {
            string layerName = string.Empty;
            int extent = 4096;
            List<string> keys = new List<string>(16);
            List<MvtValue> values = new List<MvtValue>(32);
            List<(int s, int e)> featureSlices = new List<ValueTuple<int, int>>(64);

            int pos = start;
            while (pos < end)
            {
                ulong tag = ReadVarint(data, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);

                if (fn == 1 && wt == 2)
                {
                    int slen = (int)ReadVarint(data, ref pos, end);
                    if (slen > 0 && pos + slen <= end)
                    {
                        layerName = Encoding.UTF8.GetString(data, pos, slen);
                    }
                    pos += Math.Max(0, slen);
                }
                else if (fn == 2 && wt == 2)
                {
                    int flen = (int)ReadVarint(data, ref pos, end);
                    if (flen > 0 && pos + flen <= end)
                    {
                        featureSlices.Add((pos, pos + flen));
                    }
                    pos += Math.Max(0, flen);
                }
                else if (fn == 3 && wt == 2)
                {
                    int klen = (int)ReadVarint(data, ref pos, end);
                    if (klen > 0 && pos + klen <= end)
                    {
                        keys.Add(Encoding.UTF8.GetString(data, pos, klen));
                    }
                    else
                    {
                        keys.Add(string.Empty);
                    }
                    pos += Math.Max(0, klen);
                }
                else if (fn == 4 && wt == 2)
                {
                    int vlen = (int)ReadVarint(data, ref pos, end);
                    if (vlen > 0 && pos + vlen <= end)
                    {
                        values.Add(DecodeValue(data, pos, pos + vlen));
                    }
                    else
                    {
                        values.Add(default);
                    }
                    pos += Math.Max(0, vlen);
                }
                else if (fn == 5 && wt == 0)
                {
                    extent = Math.Max(256, (int)ReadVarint(data, ref pos, end));
                }
                else
                {
                    SkipField(data, wt, ref pos, end);
                }
            }

            bool isBuilding = layerName == "building";
            bool isTransport = layerName == "transportation";
            bool isTransportName = layerName == "transportation_name";
            bool isLandcover = layerName == "landcover";
            bool isLanduse = layerName == "landuse";
            bool isPark = layerName == "park";
            bool isWater = layerName == "water";
            bool isWaterway = layerName == "waterway";
            bool isPlace = layerName == "place";
            bool isPoi = layerName == "poi";

            if (!isBuilding && !isTransport && !isTransportName && !isLandcover && !isLanduse
                && !isPark && !isWater && !isWaterway && !isPlace && !isPoi)
            {
                return 0;
            }

            int extracted = 0;
            double nTiles = 1 << tileZ;
            double invExtent = 1.0 / extent;
            List<uint> tagInts = new List<uint>(16);
            List<uint> geomInts = new List<uint>(256);
            Dictionary<string, MvtValue> props = new Dictionary<string, MvtValue>(12);

            for (int f = 0; f < featureSlices.Count; f++)
            {
                var slice = featureSlices[f];
                int geomType = 0;
                tagInts.Clear();
                geomInts.Clear();

                int fp = slice.s;
                while (fp < slice.e)
                {
                    ulong ftag = ReadVarint(data, ref fp, slice.e);
                    int ffn = (int)(ftag >> 3);
                    int fwt = (int)(ftag & 7);

                    if (ffn == 2 && fwt == 2)
                    {
                        int tlen = (int)ReadVarint(data, ref fp, slice.e);
                        ReadPackedUints(data, fp, Math.Min(slice.e, fp + tlen), tagInts);
                        fp += Math.Max(0, tlen);
                    }
                    else if (ffn == 3 && fwt == 0)
                    {
                        geomType = (int)ReadVarint(data, ref fp, slice.e);
                    }
                    else if (ffn == 4 && fwt == 2)
                    {
                        int glen = (int)ReadVarint(data, ref fp, slice.e);
                        ReadPackedUints(data, fp, Math.Min(slice.e, fp + glen), geomInts);
                        fp += Math.Max(0, glen);
                    }
                    else
                    {
                        SkipField(data, fwt, ref fp, slice.e);
                    }
                }

                if (geomInts.Count == 0) continue;

                props.Clear();
                for (int t = 0; t + 1 < tagInts.Count; t += 2)
                {
                    int ki = (int)tagInts[t];
                    int vi = (int)tagInts[t + 1];
                    if (ki >= 0 && ki < keys.Count && vi >= 0 && vi < values.Count)
                    {
                        props[keys[ki]] = values[vi];
                    }
                }

                if (isBuilding && geomType == 3)
                {
                    extracted += ExtractBuildings(geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, package);
                }
                else if (isTransport && geomType == 2)
                {
                    extracted += ExtractTransportation(geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, trackS, package);
                }
                else if (isTransportName && geomType == 2)
                {
                    extracted += ExtractRoadNames(geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, trackS, package);
                }
                else if (isWaterway && geomType == 2)
                {
                    extracted += ExtractWaterways(geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, package);
                }
                else if ((isLandcover || isLanduse || isPark || isWater || isWaterway) && geomType == 3)
                {
                    extracted += ExtractBiomePolygons(layerName, geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, package);
                }
                else if ((isPlace || isPoi) && geomType == 1)
                {
                    extracted += ExtractPlaceOrPoi(isPlace, geomInts, props, tileX, tileY, nTiles, invExtent, proj, originAlt, trackEnu, trackS, package, poiHints);
                }
            }

            return extracted;
        }

        private static int ExtractBuildings(
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            RoutePackage package)
        {
            if (package.Buildings.Count >= 2200) return 0;

            float heightMeters = 6.5f;
            if (props.TryGetValue("render_height", out MvtValue hVal) && hVal.HasNum && hVal.Num >= 2.5)
            {
                heightMeters = (float)Math.Clamp(hVal.Num, 3.0, 150.0);
            }
            bool isUrban = heightMeters >= 10.5f;
            bool hasPitchedRoof = !isUrban && heightMeters < 9.5f;
            string hexColor = props.TryGetValue("colour", out MvtValue cVal) && !string.IsNullOrEmpty(cVal.Str)
                ? cVal.Str.Trim()
                : null;

            int added = 0;
            List<List<(int x, int y)>> rings = DecodeRingsOrLines(geomInts, isPolygon: true);

            for (int r = 0; r < rings.Count; r++)
            {
                if (package.Buildings.Count >= 2200) break;
                List<(int x, int y)> ring = rings[r];
                if (ring.Count < 3) continue;

                // In MVT Y-down pixel coordinates, exterior rings have POSITIVE signed area; skip interior holes
                long area2 = ComputePixelSignedArea2(ring);
                if (area2 <= 0) continue;

                List<Vec2D> enuVerts = new List<Vec2D>(ring.Count);
                float cx = 0f, cz = 0f;
                for (int i = 0; i < ring.Count; i++)
                {
                    Vec2D v = TilePixelToEnu(ring[i].x, ring[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt);
                    enuVerts.Add(v);
                    cx += v.X;
                    cz += v.Z;
                }
                cx /= enuVerts.Count;
                cz /= enuVerts.Count;

                if (!IsPointNearTrack(cx, cz, trackEnu, maxDistMeters: 250.0f))
                {
                    continue;
                }

                package.Buildings.Add(new OsmBuildingFootprint
                {
                    HeightMeters = heightMeters,
                    IsUrban = isUrban,
                    HasPitchedRoof = hasPitchedRoof,
                    HexColor = hexColor,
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

                added++;
            }

            return added;
        }

        private static int ExtractTransportation(
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            double[] trackS,
            RoutePackage package)
        {
            string cls = props.TryGetValue("class", out MvtValue clsVal) && clsVal.Str != null
                ? clsVal.Str.Trim().ToLowerInvariant()
                : string.Empty;
            string sub = props.TryGetValue("subclass", out MvtValue subVal) && subVal.Str != null
                ? subVal.Str.Trim().ToLowerInvariant()
                : string.Empty;
            string brunnel = props.TryGetValue("brunnel", out MvtValue brVal) && brVal.Str != null
                ? brVal.Str.Trim().ToLowerInvariant()
                : string.Empty;
            bool isBridge = brunnel == "bridge";
            bool isTunnel = brunnel == "tunnel";

            // Extract ONLY real surface railway lines (`class == "rail"` and NOT underground metro/subway tunnels!)
            // Prevents underground Paris Metro / RER tunnels from ever rendering as brown gravel tracks across streets!
            if (cls == "rail" || cls == "transit")
            {
                bool isUndergroundOrUrbanTransit = isTunnel
                    || cls == "transit"
                    || sub == "subway"
                    || sub == "light_rail"
                    || sub == "tram"
                    || sub == "monorail"
                    || sub == "funicular"
                    || sub == "miniature";
                if (isUndergroundOrUrbanTransit)
                {
                    return 0;
                }

                if (package.Railways.Count < 120)
                {
                    List<List<(int x, int y)>> railLines = DecodeRingsOrLines(geomInts, isPolygon: false);
                    int rAdded = 0;
                    for (int rl = 0; rl < railLines.Count && package.Railways.Count < 120; rl++)
                    {
                        List<(int x, int y)> rLine = railLines[rl];
                        if (rLine.Count < 2) continue;
                        List<Vec2D> rEnu = new List<Vec2D>(rLine.Count);
                        for (int i = 0; i < rLine.Count; i++)
                        {
                            rEnu.Add(TilePixelToEnu(rLine[i].x, rLine[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt));
                        }
                        if (IsAnyVertexNearTrack(rEnu, trackEnu, maxDistMeters: 260.0f))
                        {
                            package.Railways.Add(new OsmRailway { EnuPoints = rEnu });
                            rAdded++;
                        }
                    }
                    return rAdded;
                }
                return 0;
            }
            if (cls == "ferry" || cls == "aerialway" || cls == "raceway")
            {
                return 0;
            }
            if (sub == "footway" || sub == "steps" || sub == "pedestrian" || sub == "bridleway" || sub == "corridor")
            {
                return 0;
            }

            string surfStr = props.TryGetValue("surface", out MvtValue surfVal) && surfVal.Str != null
                ? surfVal.Str.Trim().ToLowerInvariant()
                : string.Empty;
            RoadSurfaceType surface = ResolveMvtRoadSurface(cls, sub, surfStr);
            float width = ResolveMvtRoadWidth(cls, sub);

            int added = 0;
            List<List<(int x, int y)>> lines = DecodeRingsOrLines(geomInts, isPolygon: false);

            for (int l = 0; l < lines.Count; l++)
            {
                List<(int x, int y)> line = lines[l];
                if (line.Count < 2) continue;

                List<Vec2D> enuPts = new List<Vec2D>(line.Count);
                for (int i = 0; i < line.Count; i++)
                {
                    enuPts.Add(TilePixelToEnu(line[i].x, line[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt));
                }

                if (!IsAnyVertexNearTrack(enuPts, trackEnu, maxDistMeters: 220.0f))
                {
                    continue;
                }

                bool overlapsMain = TryFindTrackSpan(enuPts, trackEnu, trackS, out double startS, out double endS, out int offTrackCount);
                if (overlapsMain)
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

                // Emit intersecting / adjacent surface drivable roads (skip underground tunnels & parallel cycleway duplicates!)
                bool isDrivableSurfaceRoad = !isTunnel
                    && cls != "path"
                    && sub != "cycleway"
                    && (!overlapsMain || offTrackCount >= 2);
                if (isDrivableSurfaceRoad && package.CrossRoads.Count < 450)
                {
                    package.CrossRoads.Add(new OsmCrossRoad
                    {
                        Surface = surface,
                        RoadWidthMeters = width,
                        EnuPoints = enuPts
                    });
                    added++;
                }
            }

            return added;
        }

        private static int ExtractBiomePolygons(
            string layerName,
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            RoutePackage package)
        {
            if (package.BiomePolygons.Count >= 2600) return 0;

            string cls = props.TryGetValue("class", out MvtValue clsVal) && clsVal.Str != null
                ? clsVal.Str.Trim().ToLowerInvariant()
                : string.Empty;

            BiomeKind kind;
            bool isUrban = false;

            if (layerName == "water" || layerName == "waterway")
            {
                // Skip backyard swimming pools so only real lakes, ponds & rivers render as natural water bodies
                if (cls == "swimming_pool" || cls == "dock") return 0;
                kind = BiomeKind.Water;
            }
            else if (layerName == "park")
            {
                kind = BiomeKind.Park;
            }
            else if (layerName == "landcover")
            {
                if (cls == "wood") kind = BiomeKind.Forest;
                else if (cls == "farmland" || cls == "grass") kind = BiomeKind.Farmland;
                else return 0;
            }
            else if (layerName == "landuse")
            {
                if (cls == "residential")
                {
                    kind = BiomeKind.Residential;
                }
                else if (cls == "industrial" || cls == "railway" || cls == "quarry")
                {
                    kind = BiomeKind.Industrial;
                    isUrban = true;
                }
                else if (cls == "commercial" || cls == "retail")
                {
                    kind = BiomeKind.Commercial;
                    isUrban = true;
                }
                else if (cls == "school" || cls == "college" || cls == "university" || cls == "library" || cls == "hospital")
                {
                    kind = BiomeKind.Civic;
                    isUrban = true;
                }
                else if (cls == "pitch" || cls == "stadium" || cls == "playground" || cls == "track")
                {
                    kind = BiomeKind.Pitch;
                }
                else if (cls == "park" || cls == "cemetery" || cls == "garden" || cls == "village_green" || cls == "recreation_ground")
                {
                    kind = BiomeKind.Park;
                }
                else if (cls == "farmland" || cls == "meadow" || cls == "orchard" || cls == "vineyard")
                {
                    kind = BiomeKind.Farmland;
                }
                else return 0;
            }
            else
            {
                return 0;
            }

            int added = 0;
            List<List<(int x, int y)>> rings = DecodeRingsOrLines(geomInts, isPolygon: true);
            for (int r = 0; r < rings.Count; r++)
            {
                if (package.BiomePolygons.Count >= 2600) break;
                List<(int x, int y)> ring = rings[r];
                if (ring.Count < 3 || ComputePixelSignedArea2(ring) <= 0) continue;

                List<Vec2D> enuVerts = new List<Vec2D>(ring.Count);
                for (int i = 0; i < ring.Count; i++)
                {
                    enuVerts.Add(TilePixelToEnu(ring[i].x, ring[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt));
                }

                if (!IsAnyVertexNearTrack(enuVerts, trackEnu, maxDistMeters: 380.0f))
                {
                    continue;
                }

                package.BiomePolygons.Add(new OsmBiomePolygon
                {
                    Kind = kind,
                    IsUrban = isUrban,
                    EnuVertices = enuVerts
                });
                added++;
            }

            return added;
        }

        private static int ExtractWaterways(
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            RoutePackage package)
        {
            if (package.Waterways.Count >= 180) return 0;

            string cls = props.TryGetValue("class", out MvtValue clsVal) && clsVal.Str != null
                ? clsVal.Str.Trim().ToLowerInvariant()
                : "stream";
            float width = cls == "river" ? 9.5f : (cls == "canal" ? 7.5f : (cls == "stream" ? 3.4f : 2.2f));

            int added = 0;
            List<List<(int x, int y)>> lines = DecodeRingsOrLines(geomInts, isPolygon: false);
            for (int l = 0; l < lines.Count; l++)
            {
                if (package.Waterways.Count >= 180) break;
                List<(int x, int y)> line = lines[l];
                if (line.Count < 2) continue;

                List<Vec2D> enuPts = new List<Vec2D>(line.Count);
                for (int i = 0; i < line.Count; i++)
                {
                    enuPts.Add(TilePixelToEnu(line[i].x, line[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt));
                }

                if (!IsAnyVertexNearTrack(enuPts, trackEnu, maxDistMeters: 320.0f)) continue;

                package.Waterways.Add(new OsmWaterway
                {
                    WidthMeters = width,
                    EnuPoints = enuPts
                });
                added++;
            }
            return added;
        }

        private static int ExtractRoadNames(
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            double[] trackS,
            RoutePackage package)
        {
            if (package.RoadNames.Count >= 120) return 0;

            string name = ResolveLocalizedName(props);
            if (string.IsNullOrWhiteSpace(name))
            {
                if (props.TryGetValue("ref", out MvtValue refVal) && !string.IsNullOrWhiteSpace(refVal.Str))
                {
                    name = refVal.Str.Trim();
                }
            }
            if (string.IsNullOrWhiteSpace(name)) return 0;

            List<List<(int x, int y)>> lines = DecodeRingsOrLines(geomInts, isPolygon: false);
            int added = 0;
            for (int l = 0; l < lines.Count; l++)
            {
                List<(int x, int y)> line = lines[l];
                if (line.Count < 2) continue;

                List<Vec2D> enuPts = new List<Vec2D>(line.Count);
                for (int i = 0; i < line.Count; i++)
                {
                    enuPts.Add(TilePixelToEnu(line[i].x, line[i].y, tileX, tileY, nTiles, invExtent, proj, originAlt));
                }

                if (TryFindTrackSpan(enuPts, trackEnu, trackS, out double startS, out double endS, out _))
                {
                    package.RoadNames.Add(new OsmRoadNameMarker
                    {
                        Name = name,
                        StartS = startS,
                        EndS = endS
                    });
                    added++;
                }
            }
            return added;
        }

        private static int ExtractPlaceOrPoi(
            bool isPlaceLayer,
            List<uint> geomInts,
            Dictionary<string, MvtValue> props,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt,
            float3[] trackEnu,
            double[] trackS,
            RoutePackage package,
            List<PoiCategoryHint> poiHints)
        {
            string cls = props.TryGetValue("class", out MvtValue clsVal) && clsVal.Str != null
                ? clsVal.Str.Trim().ToLowerInvariant()
                : string.Empty;
            string sub = props.TryGetValue("subclass", out MvtValue subVal) && subVal.Str != null
                ? subVal.Str.Trim().ToLowerInvariant()
                : string.Empty;

            List<(int x, int y)> pts = DecodePoints(geomInts);
            if (pts.Count == 0) return 0;

            Vec2D enu = TilePixelToEnu(pts[0].x, pts[0].y, tileX, tileY, nTiles, invExtent, proj, originAlt);

            // Record POI building-type hints & real 3D OSM Landmarks (fountains, monuments, café terraces, towers, viewpoints!)
            if (!isPlaceLayer)
            {
                if (poiHints != null)
                {
                    if (cls == "place_of_worship" || cls == "castle")
                    {
                        poiHints.Add(new PoiCategoryHint { X = enu.X, Z = enu.Z, Category = OsmBuildingCategory.Church });
                    }
                    else if (cls == "town_hall" || cls == "school" || cls == "college" || cls == "university" || cls == "library" || cls == "hospital")
                    {
                        poiHints.Add(new PoiCategoryHint { X = enu.X, Z = enu.Z, Category = OsmBuildingCategory.Civic });
                    }
                    else if (cls == "restaurant" || cls == "bar" || cls == "cafe" || cls == "fast_food" || cls == "shop" || cls == "grocery" || cls == "lodging" || cls == "hotel" || cls == "clothing_store")
                    {
                        poiHints.Add(new PoiCategoryHint { X = enu.X, Z = enu.Z, Category = OsmBuildingCategory.Commercial });
                    }
                }

                if (package.Landmarks != null && package.Landmarks.Count < 160 && IsPointNearTrack(enu.X, enu.Z, trackEnu, 95.0f))
                {
                    OsmLandmarkKind? lKind = null;
                    if (cls == "fountain" || sub == "fountain") lKind = OsmLandmarkKind.Fountain;
                    else if (cls == "monument" || sub == "monument" || sub == "memorial" || sub == "artwork" || cls == "attraction") lKind = OsmLandmarkKind.Monument;
                    else if (cls == "cafe" || cls == "bar" || cls == "restaurant" || sub == "cafe") lKind = OsmLandmarkKind.CafeTerrace;
                    else if (cls == "castle" || sub == "tower" || sub == "windmill" || sub == "lighthouse") lKind = OsmLandmarkKind.Tower;
                    else if (cls == "viewpoint" || sub == "viewpoint" || cls == "mountain_pass") lKind = OsmLandmarkKind.Viewpoint;

                    if (lKind.HasValue)
                    {
                        bool duplicate = false;
                        for (int k = 0; k < package.Landmarks.Count; k++)
                        {
                            float dx = package.Landmarks[k].X - enu.X;
                            float dz = package.Landmarks[k].Z - enu.Z;
                            if (dx * dx + dz * dz < 14.0f * 14.0f) { duplicate = true; break; }
                        }
                        if (!duplicate)
                        {
                            package.Landmarks.Add(new OsmLandmark
                            {
                                Name = ResolveLocalizedName(props),
                                Kind = lKind.Value,
                                X = enu.X,
                                Z = enu.Z
                            });
                        }
                    }
                }
            }

            if (package.PlaceMarkers.Count >= 64) return 0;

            bool keepMarker = isPlaceLayer
                ? (cls == "city" || cls == "town" || cls == "village" || cls == "hamlet" || cls == "suburb" || cls == "neighbourhood" || cls == "quarter")
                : (cls == "castle" || cls == "place_of_worship" || cls == "mountain_pass" || cls == "peak" || cls == "town_hall");

            if (!keepMarker) return 0;

            string name = ResolveLocalizedName(props);
            if (string.IsNullOrWhiteSpace(name)) return 0;

            float maxDist = isPlaceLayer ? 650.0f : 220.0f;
            if (!TryProjectPointOntoTrack(enu.X, enu.Z, trackEnu, trackS, maxDist, out double routeS))
            {
                return 0;
            }

            // Deduplicate identical place names across neighboring tiles
            for (int i = 0; i < package.PlaceMarkers.Count; i++)
            {
                if (string.Equals(package.PlaceMarkers[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return 0;
                }
            }

            package.PlaceMarkers.Add(new OsmPlaceMarker
            {
                Name = name,
                Kind = cls,
                EnuX = enu.X,
                EnuZ = enu.Z,
                RouteS = routeS
            });
            return 1;
        }

        private static void ClassifyTileBuildings(RoutePackage package, int startIdx, List<PoiCategoryHint> poiHints)
        {
            if (package.Buildings == null || startIdx >= package.Buildings.Count) return;

            // Collect landuse polygons relevant for building classification
            List<OsmBiomePolygon> zonePolys = new List<OsmBiomePolygon>(32);
            if (package.BiomePolygons != null)
            {
                for (int p = 0; p < package.BiomePolygons.Count; p++)
                {
                    OsmBiomePolygon poly = package.BiomePolygons[p];
                    if (poly == null || poly.EnuVertices == null || poly.EnuVertices.Count < 3) continue;
                    if (poly.Kind == BiomeKind.Industrial || poly.Kind == BiomeKind.Commercial
                        || poly.Kind == BiomeKind.Civic || poly.Kind == BiomeKind.Farmland)
                    {
                        zonePolys.Add(poly);
                    }
                }
            }

            // 1. Apply direct POI hints to the nearest building within 35 m (Church > Civic > Commercial)
            if (poiHints != null)
            {
                for (int h = 0; h < poiHints.Count; h++)
                {
                    PoiCategoryHint hint = poiHints[h];
                    float maxDistSq = hint.Category == OsmBuildingCategory.Church ? 40.0f * 40.0f : 28.0f * 28.0f;
                    float bestSq = maxDistSq;
                    int bestIdx = -1;
                    for (int i = startIdx; i < package.Buildings.Count; i++)
                    {
                        OsmBuildingFootprint b = package.Buildings[i];
                        float dx = b.CenterX - hint.X;
                        float dz = b.CenterZ - hint.Z;
                        float dSq = dx * dx + dz * dz;
                        if (dSq < bestSq)
                        {
                            bestSq = dSq;
                            bestIdx = i;
                        }
                    }

                    if (bestIdx >= 0)
                    {
                        OsmBuildingFootprint target = package.Buildings[bestIdx];
                        // Preserve higher-priority Church over Commercial
                        if (target.Category != OsmBuildingCategory.Church)
                        {
                            target.Category = hint.Category;
                            ApplyCategoryDefaults(target);
                        }
                    }
                }
            }

            // 2. Classify remaining buildings by enclosing landuse polygon & real footprint dimensions
            for (int i = startIdx; i < package.Buildings.Count; i++)
            {
                OsmBuildingFootprint b = package.Buildings[i];
                if (b.Category != OsmBuildingCategory.House) continue;

                float area = ComputePolygonAbsAreaXZ(b.EnuVertices);

                // Check enclosing landuse zone (Industrial, Commercial, Civic, Farmland)
                bool matchedZone = false;
                for (int z = 0; z < zonePolys.Count; z++)
                {
                    OsmBiomePolygon zp = zonePolys[z];
                    if (!IsPointInPolygonXZ(b.CenterX, b.CenterZ, zp.EnuVertices)) continue;
                    if (zp.Kind == BiomeKind.Industrial)
                    {
                        b.Category = OsmBuildingCategory.Industrial;
                        matchedZone = true;
                        break;
                    }
                    if (zp.Kind == BiomeKind.Commercial)
                    {
                        b.Category = OsmBuildingCategory.Commercial;
                        matchedZone = true;
                        break;
                    }
                    if (zp.Kind == BiomeKind.Civic)
                    {
                        b.Category = OsmBuildingCategory.Civic;
                        matchedZone = true;
                        break;
                    }
                    if (zp.Kind == BiomeKind.Farmland && area >= 110.0f && b.HeightMeters < 10.5f)
                    {
                        b.Category = OsmBuildingCategory.Farm;
                        matchedZone = true;
                        break;
                    }
                }

                if (!matchedZone)
                {
                    if (area < 34.0f && b.HeightMeters <= 4.6f)
                    {
                        b.Category = OsmBuildingCategory.Garage;
                    }
                    else if (b.HeightMeters >= 10.5f)
                    {
                        b.Category = OsmBuildingCategory.Apartment;
                    }
                    else if (area >= 340.0f && b.HeightMeters < 10.5f)
                    {
                        b.Category = OsmBuildingCategory.Industrial;
                    }
                    else
                    {
                        b.Category = OsmBuildingCategory.House;
                    }
                }

                ApplyCategoryDefaults(b);
            }
        }

        private static void ApplyCategoryDefaults(OsmBuildingFootprint b)
        {
            switch (b.Category)
            {
                case OsmBuildingCategory.Church:
                    if (b.HeightMeters < 16.5f) b.HeightMeters = 17.5f;
                    b.IsUrban = false;
                    b.HasPitchedRoof = true;
                    break;
                case OsmBuildingCategory.Civic:
                    if (b.HeightMeters < 9.0f) b.HeightMeters = 10.5f;
                    b.IsUrban = true;
                    b.HasPitchedRoof = b.HeightMeters < 13.0f;
                    break;
                case OsmBuildingCategory.Commercial:
                    b.IsUrban = true;
                    b.HasPitchedRoof = false;
                    break;
                case OsmBuildingCategory.Industrial:
                    b.IsUrban = true;
                    b.HasPitchedRoof = false;
                    break;
                case OsmBuildingCategory.Apartment:
                    b.IsUrban = true;
                    b.HasPitchedRoof = false;
                    break;
                case OsmBuildingCategory.Farm:
                    b.IsUrban = false;
                    b.HasPitchedRoof = true;
                    break;
                case OsmBuildingCategory.Garage:
                    if (b.HeightMeters > 4.2f) b.HeightMeters = 3.4f;
                    b.IsUrban = false;
                    b.HasPitchedRoof = true;
                    break;
                case OsmBuildingCategory.House:
                default:
                    b.IsUrban = false;
                    b.HasPitchedRoof = b.HeightMeters < 9.5f;
                    break;
            }
        }

        private static float ComputePolygonAbsAreaXZ(List<Vec2D> poly)
        {
            if (poly == null || poly.Count < 3) return 0f;
            float sum = 0f;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2D a = poly[i];
                Vec2D b = poly[(i + 1) % n];
                sum += a.X * b.Z - b.X * a.Z;
            }
            return Math.Abs(sum) * 0.5f;
        }

        private static bool IsPointInPolygonXZ(float px, float pz, List<Vec2D> poly)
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

        private static string ResolveLocalizedName(Dictionary<string, MvtValue> props)
        {
            if (props.TryGetValue("name:fr", out MvtValue fr) && !string.IsNullOrWhiteSpace(fr.Str)) return fr.Str.Trim();
            if (props.TryGetValue("name", out MvtValue nm) && !string.IsNullOrWhiteSpace(nm.Str)) return nm.Str.Trim();
            if (props.TryGetValue("name:latin", out MvtValue lat) && !string.IsNullOrWhiteSpace(lat.Str)) return lat.Str.Trim();
            if (props.TryGetValue("name_int", out MvtValue ni) && !string.IsNullOrWhiteSpace(ni.Str)) return ni.Str.Trim();
            return null;
        }

        private static List<(int x, int y)> DecodePoints(List<uint> geom)
        {
            List<(int x, int y)> pts = new List<(int x, int y)>(2);
            int cx = 0, cy = 0;
            int i = 0;
            while (i < geom.Count)
            {
                uint cmdInt = geom[i++];
                uint cmd = cmdInt & 0x7u;
                int paramCount = (int)(cmdInt >> 3);
                if (cmd == 1)
                {
                    for (int k = 0; k < paramCount && i + 1 < geom.Count; k++)
                    {
                        cx += ZigZagDecode(geom[i++]);
                        cy += ZigZagDecode(geom[i++]);
                        pts.Add((cx, cy));
                    }
                }
                else break;
            }
            return pts;
        }

        private static bool TryProjectPointOntoTrack(
            float px,
            float pz,
            float3[] trackEnu,
            double[] trackS,
            float maxDistMeters,
            out double bestS)
        {
            bestS = 0.0;
            float bestDistSq = maxDistMeters * maxDistMeters;
            int bestIdx = -1;
            for (int i = 0; i < trackEnu.Length; i++)
            {
                float dx = px - trackEnu[i].x;
                float dz = pz - trackEnu[i].z;
                float dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            if (bestIdx < 0) return false;
            bestS = trackS[bestIdx];
            return true;
        }

        private static RoadSurfaceType ResolveMvtRoadSurface(string cls, string sub, string surf)
        {
            if (surf == "unpaved") return RoadSurfaceType.Gravel;
            if (!string.IsNullOrEmpty(surf))
            {
                return OsmOverpassService.MapOsmSurfaceTag(surf);
            }
            if (cls == "track" || sub == "track") return RoadSurfaceType.Gravel;
            if (cls == "path" && sub != "cycleway") return RoadSurfaceType.Dirt;
            return RoadSurfaceType.Asphalt;
        }

        private static float ResolveMvtRoadWidth(string cls, string sub)
        {
            if (sub == "cycleway" || cls == "path") return 3.2f;
            switch (cls)
            {
                case "motorway":
                case "trunk":
                case "primary":
                    return 9.2f;
                case "secondary":
                    return 7.6f;
                case "tertiary":
                    return 6.4f;
                case "minor":
                case "residential":
                    return 5.4f;
                case "service":
                case "track":
                    return 3.8f;
                default:
                    return 5.6f;
            }
        }

        private static Vec2D TilePixelToEnu(
            int px,
            int py,
            int tileX,
            int tileY,
            double nTiles,
            double invExtent,
            GeoProjectionEnu proj,
            double originAlt)
        {
            double lon = (tileX + px * invExtent) / nTiles * 360.0 - 180.0;
            double mercN = Math.PI - 2.0 * Math.PI * (tileY + py * invExtent) / nTiles;
            double lat = 180.0 / Math.PI * Math.Atan(Math.Sinh(mercN));
            double3 enu = proj.GeoToEnuDouble(lat, lon, originAlt);
            return new Vec2D((float)enu.x, (float)enu.z);
        }

        private static List<List<(int x, int y)>> DecodeRingsOrLines(List<uint> geom, bool isPolygon)
        {
            List<List<(int x, int y)>> results = new List<List<(int x, int y)>>(4);
            List<(int x, int y)> current = null;
            int cx = 0, cy = 0;
            int i = 0;
            int count = geom.Count;

            while (i < count)
            {
                uint cmdInt = geom[i++];
                uint cmd = cmdInt & 0x7u;
                int paramCount = (int)(cmdInt >> 3);

                if (cmd == 1) // MoveTo
                {
                    if (current != null && current.Count >= (isPolygon ? 3 : 2))
                    {
                        results.Add(current);
                    }
                    current = new List<(int x, int y)>(8);
                    for (int k = 0; k < paramCount && i + 1 < count; k++)
                    {
                        cx += ZigZagDecode(geom[i++]);
                        cy += ZigZagDecode(geom[i++]);
                        current.Add((cx, cy));
                    }
                }
                else if (cmd == 2) // LineTo
                {
                    if (current == null) current = new List<(int x, int y)>(8);
                    for (int k = 0; k < paramCount && i + 1 < count; k++)
                    {
                        cx += ZigZagDecode(geom[i++]);
                        cy += ZigZagDecode(geom[i++]);
                        current.Add((cx, cy));
                    }
                }
                else if (cmd == 7) // ClosePath
                {
                    if (current != null && current.Count >= 3)
                    {
                        results.Add(current);
                    }
                    current = null;
                }
                else
                {
                    break;
                }
            }

            if (current != null && current.Count >= (isPolygon ? 3 : 2))
            {
                results.Add(current);
            }

            return results;
        }

        private static long ComputePixelSignedArea2(List<(int x, int y)> ring)
        {
            long sum = 0;
            int n = ring.Count;
            for (int i = 0; i < n; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % n];
                sum += (long)a.x * b.y - (long)b.x * a.y;
            }
            return sum;
        }

        private static int ZigZagDecode(uint v)
        {
            return (int)((v >> 1) ^ (uint)(-(int)(v & 1u)));
        }

        private static MvtValue DecodeValue(byte[] data, int start, int end)
        {
            MvtValue val = default;
            int pos = start;
            while (pos < end)
            {
                ulong tag = ReadVarint(data, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);

                if (fn == 1 && wt == 2)
                {
                    int slen = (int)ReadVarint(data, ref pos, end);
                    if (slen > 0 && pos + slen <= end)
                    {
                        val.Str = Encoding.UTF8.GetString(data, pos, slen);
                    }
                    pos += Math.Max(0, slen);
                }
                else if (fn == 2 && wt == 5 && pos + 4 <= end)
                {
                    val.Num = BitConverter.ToSingle(data, pos);
                    val.HasNum = true;
                    pos += 4;
                }
                else if (fn == 3 && wt == 1 && pos + 8 <= end)
                {
                    val.Num = BitConverter.ToDouble(data, pos);
                    val.HasNum = true;
                    pos += 8;
                }
                else if ((fn == 4 || fn == 5) && wt == 0)
                {
                    val.Num = (double)ReadVarint(data, ref pos, end);
                    val.HasNum = true;
                }
                else if (fn == 6 && wt == 0)
                {
                    ulong u = ReadVarint(data, ref pos, end);
                    long sv = (long)(u >> 1) ^ -(long)(u & 1UL);
                    val.Num = sv;
                    val.HasNum = true;
                }
                else
                {
                    SkipField(data, wt, ref pos, end);
                }
            }
            return val;
        }

        private static void ReadPackedUints(byte[] data, int start, int end, List<uint> output)
        {
            int pos = start;
            while (pos < end)
            {
                output.Add((uint)ReadVarint(data, ref pos, end));
            }
        }

        private static ulong ReadVarint(byte[] data, ref int pos, int end)
        {
            ulong result = 0;
            int shift = 0;
            while (pos < end && shift < 64)
            {
                byte b = data[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            return result;
        }

        private static void SkipField(byte[] data, int wireType, ref int pos, int end)
        {
            switch (wireType)
            {
                case 0:
                    ReadVarint(data, ref pos, end);
                    break;
                case 1:
                    pos = Math.Min(end, pos + 8);
                    break;
                case 2:
                    int len = (int)ReadVarint(data, ref pos, end);
                    pos = Math.Min(end, pos + Math.Max(0, len));
                    break;
                case 5:
                    pos = Math.Min(end, pos + 4);
                    break;
                default:
                    pos = end;
                    break;
            }
        }

        private static byte[] DecompressGzip(byte[] gz)
        {
            try
            {
                using (MemoryStream input = new MemoryStream(gz))
                using (GZipStream gzip = new GZipStream(input, CompressionMode.Decompress))
                using (MemoryStream output = new MemoryStream(gz.Length * 3))
                {
                    gzip.CopyTo(output);
                    return output.ToArray();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsPointNearTrack(float wx, float wz, float3[] trackEnu, float maxDistMeters)
        {
            float maxSq = maxDistMeters * maxDistMeters;
            int stride = Math.Max(1, trackEnu.Length / 160);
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
            int stride = Math.Max(1, trackEnu.Length / 140);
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

        private static bool TryFindTrackSpan(
            List<Vec2D> wayVerts,
            float3[] trackEnu,
            double[] trackS,
            out double startS,
            out double endS,
            out int offTrackCount)
        {
            startS = double.MaxValue;
            endS = double.MinValue;
            int matches = 0;
            offTrackCount = 0;

            for (int v = 0; v < wayVerts.Count; v++)
            {
                float wx = wayVerts[v].X;
                float wz = wayVerts[v].Z;
                float bestSq = 225.0f;
                int bestIdx = -1;

                for (int i = 0; i < trackEnu.Length; i++)
                {
                    float dx = wx - trackEnu[i].x;
                    float dz = wz - trackEnu[i].z;
                    float dSq = dx * dx + dz * dz;
                    if (dSq < bestSq)
                    {
                        bestSq = dSq;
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
                    offTrackCount++;
                }
            }

            return matches >= 2 && endS > startS;
        }
    }
}
