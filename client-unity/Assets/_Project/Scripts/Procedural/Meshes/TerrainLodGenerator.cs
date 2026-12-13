using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedTerrainTile
    {
        public int TileId;
        public int LodLevel; // 0 = near road (<=300 m), 1 = mid (<=800 m), 2 = far (<=2000 m)
        public Bounds WorldBounds;
        public Mesh Mesh;
    }

    /// <summary>
    /// Generates adaptive 3-level LOD terrain tiles (256 m x 256 m) covering the 2 km DEM buffer
    /// around the route, with seamless Hermite road-carving so the extruded road is never buried or floating.
    /// </summary>
    public static class TerrainLodGenerator
    {
        public const float TileSizeMeters = 256.0f;
        public const float RoadCarveClearanceY = 0.06f;
        public const float RoadEmbankmentBlendWidth = 15.0f;
        private const float BorderSkirtDepthMeters = 12.0f;

        public static List<GeneratedTerrainTile> GenerateTiles(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float maxBufferMeters = 2000.0f,
            float visualVerticalScale = 1.0f,
            LandcoverGridData landcoverGrid = null,
            List<OsmWaterway> waterways = null,
            List<OsmBuildingFootprint> buildings = null)
        {
            List<GeneratedTerrainTile> tiles = new List<GeneratedTerrainTile>();
            if (spline == null || spline.SampleCount < 2) return tiles;

            // Pre-rasterize real OSM rivers/streams into a fast O(1) 4 m riverbed depth map (< 1 ms)
            Dictionary<long, float> riverbedDepthMap = BuildRiverbedCarveMap(waterways);
            // Pre-rasterize urban OSM buildings into an O(1) 18 m stone-plaza paving mask so Parisian city ground is crisp stone!
            HashSet<long> urbanPlazaMask = BuildUrbanPlazaMask(buildings);

            // Determine spline bounding box in ENU space
            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < spline.SampleCount; i++)
            {
                float3 p = spline.Samples[i].Position;
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }

            int tileMinX = (int)Math.Floor((minX - maxBufferMeters) / TileSizeMeters);
            int tileMaxX = (int)Math.Floor((maxX + maxBufferMeters) / TileSizeMeters);
            int tileMinZ = (int)Math.Floor((minZ - maxBufferMeters) / TileSizeMeters);
            int tileMaxZ = (int)Math.Floor((maxZ + maxBufferMeters) / TileSizeMeters);

            int tileId = 0;
            for (int tz = tileMinZ; tz <= tileMaxZ; tz++)
            {
                for (int tx = tileMinX; tx <= tileMaxX; tx++)
                {
                    float originX = tx * TileSizeMeters;
                    float originZ = tz * TileSizeMeters;
                    float centerX = originX + TileSizeMeters * 0.5f;
                    float centerZ = originZ + TileSizeMeters * 0.5f;

                    float distToRoad = spline.FindNearestRoadInfo(centerX, centerZ, out _, out _);
                    if (distToRoad > maxBufferMeters + TileSizeMeters * 0.75f)
                    {
                        continue; // Outside 2 km corridor
                    }

                    // High-fidelity LOD0 near the road (4.0 m/quad) & LOD1 (9.1 m/quad) for crisp embankments, riverbanks & climbs!
                    int lod = distToRoad <= 340.0f ? 0 : (distToRoad <= 900.0f ? 1 : 2);
                    int resolution = lod == 0 ? 64 : (lod == 1 ? 28 : 12);
                    // Only tiles whose center is within half-diagonal + carve margin need per-vertex road carving
                    bool needsCarving = distToRoad <= (TileSizeMeters * 0.75f + RoadEmbankmentBlendWidth + 24.0f);

                    Mesh mesh = BuildTileMesh(
                        spline, demGrid, landcoverGrid, riverbedDepthMap, urbanPlazaMask,
                        originAltMeters, originX, originZ, resolution, tileId, needsCarving, visualVerticalScale);
                    tiles.Add(new GeneratedTerrainTile
                    {
                        TileId = tileId,
                        LodLevel = lod,
                        WorldBounds = mesh.bounds,
                        Mesh = mesh
                    });
                    tileId++;
                }
            }

            return tiles;
        }

        /// <summary>
        /// Samples terrain elevation with seamless road carving: vertices on/near the road
        /// smoothly blend to (roadY - 0.06 m) via Hermite smoothstep so the road never clips,
        /// while adding subtle natural micro-relief off-road for crisp 3D depth under sunlight.
        /// </summary>
        public static float SampleCarvedTerrainY(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float x,
            float z,
            float visualVerticalScale = 1.0f)
        {
            float dist = spline.FindNearestRoadInfo(x, z, out float roadY, out float roadHalfW);
            float rawDemY = (demGrid != null && demGrid.Elevations != null && demGrid.Elevations.Length > 0)
                ? (float)((demGrid.SampleBilinear(x, z) - originAltMeters) * visualVerticalScale)
                : roadY;

            float flatZone = roadHalfW + 1.35f;
            float carvedY = roadY - RoadCarveClearanceY;

            if (dist <= flatZone)
            {
                return carvedY;
            }

            // Subtle natural micro-undulations off-road (> 14 m from road) to break flat DEM polygons
            float offRoadWeight = math.saturate((dist - (flatZone + 6.0f)) / 24.0f);
            float microRelief = (math.sin(x * 0.055f + 0.8f) * math.cos(z * 0.049f - 0.5f) * 0.55f
                + math.sin((x * 0.7f - z * 0.8f) * 0.11f) * 0.28f) * offRoadWeight;
            float detailedDemY = rawDemY + microRelief;

            if (dist < flatZone + RoadEmbankmentBlendWidth)
            {
                float t = math.saturate((dist - flatZone) / RoadEmbankmentBlendWidth);
                float smooth = t * t * (3.0f - 2.0f * t);
                return math.lerp(carvedY, detailedDemY, smooth);
            }

            return detailedDemY;
        }

        private const float RiverCarveCellMeters = 4.0f;
        private const float MaxRiverbedCarveDepthMeters = 0.85f;

        private static long PackRiverCellKey(int gx, int gz)
        {
            return ((long)gx << 32) | (uint)gz;
        }

        private static Dictionary<long, float> BuildRiverbedCarveMap(List<OsmWaterway> waterways)
        {
            if (waterways == null || waterways.Count == 0) return null;
            Dictionary<long, float> depths = new Dictionary<long, float>(waterways.Count * 48);
            for (int w = 0; w < waterways.Count; w++)
            {
                OsmWaterway river = waterways[w];
                if (river == null || river.EnuPoints == null || river.EnuPoints.Count < 2) continue;
                float halfW = math.clamp(river.WidthMeters, 2.0f, 18.0f) * 0.5f;
                float bankRadius = halfW + 4.5f;
                int brushCells = Math.Max(1, (int)Math.Ceiling(bankRadius / RiverCarveCellMeters));

                List<Vec2D> pts = river.EnuPoints;
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    float ax = pts[i].X, az = pts[i].Z;
                    float dx = pts[i + 1].X - ax;
                    float dz = pts[i + 1].Z - az;
                    float len = Mathf.Sqrt(dx * dx + dz * dz);
                    int steps = Math.Max(1, (int)Math.Ceiling(len / RiverCarveCellMeters));
                    for (int s = 0; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        float px = ax + dx * t;
                        float pz = az + dz * t;
                        int cx = (int)Mathf.Floor(px / RiverCarveCellMeters);
                        int cz = (int)Mathf.Floor(pz / RiverCarveCellMeters);
                        for (int oz = -brushCells; oz <= brushCells; oz++)
                        {
                            for (int ox = -brushCells; ox <= brushCells; ox++)
                            {
                                float cellDist = Mathf.Sqrt(ox * ox + oz * oz) * RiverCarveCellMeters;
                                if (cellDist > bankRadius) continue;
                                float factor = 1.0f - math.smoothstep(halfW * 0.5f, bankRadius, cellDist);
                                float depth = MaxRiverbedCarveDepthMeters * factor;
                                long key = PackRiverCellKey(cx + ox, cz + oz);
                                if (!depths.TryGetValue(key, out float prev) || depth > prev)
                                {
                                    depths[key] = depth;
                                }
                            }
                        }
                    }
                }
            }
            return depths;
        }

        private static float SampleRiverbedCarve(Dictionary<long, float> riverbedDepthMap, RoadSpline3D spline, float wx, float wz)
        {
            if (riverbedDepthMap == null || riverbedDepthMap.Count == 0) return 0f;
            int gx = (int)Mathf.Floor(wx / RiverCarveCellMeters);
            int gz = (int)Mathf.Floor(wz / RiverCarveCellMeters);
            if (!riverbedDepthMap.TryGetValue(PackRiverCellKey(gx, gz), out float depth) || depth <= 0.001f)
            {
                return 0f;
            }
            // Fade riverbed carving cleanly out near roads so bridge abutments stay solid
            float distRoad = spline.FindNearestRoadInfo(wx, wz, out _, out float halfW);
            float roadFade = math.smoothstep(halfW + 1.5f, halfW + 5.5f, distRoad);
            return depth * roadFade;
        }

        private static float SampleSurfaceY(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            Dictionary<long, float> riverbedDepthMap,
            double originAltMeters,
            float wx,
            float wz,
            bool needsCarving,
            bool hasDem,
            float visualVerticalScale)
        {
            float baseY;
            if (needsCarving || !hasDem)
            {
                baseY = SampleCarvedTerrainY(spline, demGrid, originAltMeters, wx, wz, visualVerticalScale);
            }
            else
            {
                float rawY = (float)((demGrid.SampleBilinear(wx, wz) - originAltMeters) * visualVerticalScale);
                float micro = math.sin(wx * 0.055f + 0.8f) * math.cos(wz * 0.049f - 0.5f) * 0.55f;
                baseY = rawY + micro;
            }

            if (riverbedDepthMap != null && needsCarving)
            {
                baseY -= SampleRiverbedCarve(riverbedDepthMap, spline, wx, wz);
            }
            return baseY;
        }

        private const float UrbanPlazaCellMeters = 18.0f;

        private static HashSet<long> BuildUrbanPlazaMask(List<OsmBuildingFootprint> buildings)
        {
            if (buildings == null || buildings.Count == 0) return null;
            HashSet<long> mask = new HashSet<long>(buildings.Count * 4);
            for (int i = 0; i < buildings.Count; i++)
            {
                OsmBuildingFootprint b = buildings[i];
                if (b == null || !b.IsUrban) continue;
                int cx = (int)Math.Floor(b.CenterX / UrbanPlazaCellMeters);
                int cz = (int)Math.Floor(b.CenterZ / UrbanPlazaCellMeters);
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        mask.Add(PackRiverCellKey(cx + dx, cz + dz));
                    }
                }
            }
            return mask;
        }

        private static Color ResolveSoilVertexColor(
            LandcoverGridData landcover,
            HashSet<long> urbanPlazaMask,
            float wx,
            float wz,
            float normalY,
            float riverbedDepth)
        {
            // rgb = real-world ground soil albedo tint, a = mineral/paved texture blend (0 = organic grass/humus, 1 = stone/concrete)
            if (riverbedDepth > 0.12f)
            {
                return new Color(0.32f, 0.38f, 0.36f, 0.90f); // Dark wet gravel riverbed
            }

            if (urbanPlazaMask != null)
            {
                int cx = (int)Math.Floor(wx / UrbanPlazaCellMeters);
                int cz = (int)Math.Floor(wz / UrbanPlazaCellMeters);
                if (urbanPlazaMask.Contains(PackRiverCellKey(cx, cz)))
                {
                    return new Color(0.72f, 0.71f, 0.68f, 0.94f); // Warm Parisian stone plaza / urban courtyard paving
                }
            }

            if (landcover != null && landcover.HasData)
            {
                switch (landcover.SampleNearest(wx, wz))
                {
                    case LandcoverClass.Forest:
                        return new Color(0.34f, 0.44f, 0.24f, 0.0f); // Deep rich forest humus & mossy woodland floor
                    case LandcoverClass.Farmland:
                        return new Color(0.78f, 0.70f, 0.44f, 0.08f); // Natural golden wheat / tilled soil
                    case LandcoverClass.Urban:
                        return new Color(0.72f, 0.71f, 0.69f, 0.94f); // Parisian limestone paving / urban concrete
                    case LandcoverClass.RuralBuilding:
                        return new Color(0.72f, 0.70f, 0.64f, 0.68f); // Village courtyard gravel / stone paving
                    case LandcoverClass.Pitch:
                        return new Color(0.42f, 0.72f, 0.30f, 0.0f); // Rich manicured sports grass
                    case LandcoverClass.Water:
                        return new Color(0.30f, 0.38f, 0.38f, 0.90f); // Lakebed / dark wet bank
                    case LandcoverClass.BareRock:
                        return new Color(0.60f, 0.61f, 0.64f, 1.0f); // Alpine granite / limestone scree
                    case LandcoverClass.Snow:
                        return new Color(0.95f, 0.97f, 1.0f, 0.22f);
                    case LandcoverClass.OpenField:
                    default:
                        return new Color(0.58f, 0.70f, 0.36f, 0.0f); // Rich natural European meadow
                }
            }

            float rockBlend = math.saturate((0.84f - normalY) * 4.2f);
            Color c = Color.Lerp(new Color(0.58f, 0.70f, 0.36f, 0.0f), new Color(0.60f, 0.61f, 0.64f, 1.0f), rockBlend);
            return c;
        }

        private static Mesh BuildTileMesh(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            LandcoverGridData landcoverGrid,
            Dictionary<long, float> riverbedDepthMap,
            HashSet<long> urbanPlazaMask,
            double originAltMeters,
            float originX,
            float originZ,
            int quadsPerSide,
            int tileId,
            bool needsCarving,
            float visualVerticalScale)
        {
            int vertsPerSide = quadsPerSide + 1;
            int gridVertCount = vertsPerSide * vertsPerSide;
            // Add 4 border skirt strips (vertsPerSide vertices per edge) so LOD0/LOD1/LOD2 seams NEVER show gaps!
            int skirtVertCount = vertsPerSide * 4;
            int totalVertCount = gridVertCount + skirtVertCount;
            float step = TileSizeMeters / quadsPerSide;
            bool hasDem = demGrid != null && demGrid.Elevations != null && demGrid.Elevations.Length > 0;

            Vector3[] verts = new Vector3[totalVertCount];
            Vector3[] norms = new Vector3[totalVertCount];
            Vector2[] uvs = new Vector2[totalVertCount];
            Color[] colors = new Color[totalVertCount];

            // 1. Sample terrain height grid (including carved riverbeds!)
            for (int iz = 0; iz < vertsPerSide; iz++)
            {
                float wz = originZ + iz * step;
                for (int ix = 0; ix < vertsPerSide; ix++)
                {
                    float wx = originX + ix * step;
                    float wy = SampleSurfaceY(spline, demGrid, riverbedDepthMap, originAltMeters, wx, wz, needsCarving, hasDem, visualVerticalScale);

                    int idx = iz * vertsPerSide + ix;
                    verts[idx] = new Vector3(wx, wy, wz);
                    uvs[idx] = new Vector2(ix / (float)quadsPerSide, iz / (float)quadsPerSide);
                }
            }

            // 2. Compute seamless cross-tile normals analytically & stamp real Landcover soil colors
            float eps = Math.Max(2.5f, step * 0.5f);
            for (int iz = 0; iz < vertsPerSide; iz++)
            {
                float wz = originZ + iz * step;
                for (int ix = 0; ix < vertsPerSide; ix++)
                {
                    int idx = iz * vertsPerSide + ix;
                    float wx = originX + ix * step;
                    float hL = ix > 0 ? verts[idx - 1].y : SampleSurfaceY(spline, demGrid, riverbedDepthMap, originAltMeters, wx - eps, wz, needsCarving, hasDem, visualVerticalScale);
                    float hR = ix < vertsPerSide - 1 ? verts[idx + 1].y : SampleSurfaceY(spline, demGrid, riverbedDepthMap, originAltMeters, wx + eps, wz, needsCarving, hasDem, visualVerticalScale);
                    float hD = iz > 0 ? verts[idx - vertsPerSide].y : SampleSurfaceY(spline, demGrid, riverbedDepthMap, originAltMeters, wx, wz - eps, needsCarving, hasDem, visualVerticalScale);
                    float hU = iz < vertsPerSide - 1 ? verts[idx + vertsPerSide].y : SampleSurfaceY(spline, demGrid, riverbedDepthMap, originAltMeters, wx, wz + eps, needsCarving, hasDem, visualVerticalScale);

                    float dxSpan = (ix > 0 ? step : eps) + (ix < vertsPerSide - 1 ? step : eps);
                    float dzSpan = (iz > 0 ? step : eps) + (iz < vertsPerSide - 1 ? step : eps);
                    Vector3 n = new Vector3(-(hR - hL) / dxSpan, 1.0f, -(hU - hD) / dzSpan).normalized;
                    norms[idx] = n;

                    float rbDepth = (riverbedDepthMap != null && needsCarving) ? SampleRiverbedCarve(riverbedDepthMap, spline, wx, wz) : 0f;
                    colors[idx] = ResolveSoilVertexColor(landcoverGrid, urbanPlazaMask, wx, wz, n.y, rbDepth);
                }
            }

            // 3. Build border skirt vertices (South, North, West, East) dropping -12 m to hide LOD transitions completely
            int skirtBase = gridVertCount;
            int southSkirt = skirtBase;
            int northSkirt = skirtBase + vertsPerSide;
            int westSkirt = skirtBase + vertsPerSide * 2;
            int eastSkirt = skirtBase + vertsPerSide * 3;

            for (int i = 0; i < vertsPerSide; i++)
            {
                // South edge (iz = 0)
                CopySkirtVert(i, southSkirt + i, verts, norms, uvs, colors);
                // North edge (iz = vertsPerSide - 1)
                CopySkirtVert((vertsPerSide - 1) * vertsPerSide + i, northSkirt + i, verts, norms, uvs, colors);
                // West edge (ix = 0)
                CopySkirtVert(i * vertsPerSide, westSkirt + i, verts, norms, uvs, colors);
                // East edge (ix = vertsPerSide - 1)
                CopySkirtVert(i * vertsPerSide + (vertsPerSide - 1), eastSkirt + i, verts, norms, uvs, colors);
            }

            int gridTriCount = quadsPerSide * quadsPerSide * 6;
            int skirtTriCount = quadsPerSide * 4 * 6;
            int[] tris = new int[gridTriCount + skirtTriCount];
            int t = 0;

            for (int iz = 0; iz < quadsPerSide; iz++)
            {
                for (int ix = 0; ix < quadsPerSide; ix++)
                {
                    int a = iz * vertsPerSide + ix;
                    int b = a + 1;
                    int c = a + vertsPerSide;
                    int d = c + 1;

                    tris[t++] = a;
                    tris[t++] = c;
                    tris[t++] = b;
                    tris[t++] = b;
                    tris[t++] = c;
                    tris[t++] = d;
                }
            }

            // Stitch 4 skirts facing outward
            for (int i = 0; i < quadsPerSide; i++)
            {
                // South
                int s0 = i, s1 = i + 1, sk0 = southSkirt + i, sk1 = southSkirt + i + 1;
                tris[t++] = s0; tris[t++] = s1; tris[t++] = sk0;
                tris[t++] = s1; tris[t++] = sk1; tris[t++] = sk0;

                // North
                int n0 = (vertsPerSide - 1) * vertsPerSide + i, n1 = n0 + 1;
                int nk0 = northSkirt + i, nk1 = northSkirt + i + 1;
                tris[t++] = n0; tris[t++] = nk0; tris[t++] = n1;
                tris[t++] = n1; tris[t++] = nk0; tris[t++] = nk1;

                // West
                int w0 = i * vertsPerSide, w1 = (i + 1) * vertsPerSide;
                int wk0 = westSkirt + i, wk1 = westSkirt + i + 1;
                tris[t++] = w0; tris[t++] = wk0; tris[t++] = w1;
                tris[t++] = w1; tris[t++] = wk0; tris[t++] = wk1;

                // East
                int e0 = i * vertsPerSide + (vertsPerSide - 1), e1 = (i + 1) * vertsPerSide + (vertsPerSide - 1);
                int ek0 = eastSkirt + i, ek1 = eastSkirt + i + 1;
                tris[t++] = e0; tris[t++] = e1; tris[t++] = ek0;
                tris[t++] = e1; tris[t++] = ek1; tris[t++] = ek0;
            }

            Mesh mesh = new Mesh { name = $"TerrainTile_{tileId}" };
            if (totalVertCount > 65535)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void CopySkirtVert(int srcIdx, int dstIdx, Vector3[] verts, Vector3[] norms, Vector2[] uvs, Color[] colors)
        {
            Vector3 p = verts[srcIdx];
            verts[dstIdx] = new Vector3(p.x, p.y - BorderSkirtDepthMeters, p.z);
            norms[dstIdx] = norms[srcIdx];
            uvs[dstIdx] = uvs[srcIdx];
            colors[dstIdx] = colors[srcIdx];
        }
    }
}
