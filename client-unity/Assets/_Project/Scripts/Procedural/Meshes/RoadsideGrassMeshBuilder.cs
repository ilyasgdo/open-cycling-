using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    /// <summary>
    /// Generates a single batched mesh of swaying 3D roadside grass tufts and alpine/meadow wildflowers
    /// designed to be rendered with `VELO/URP/SwayingGrass` (`uv.y = 0` at root, `uv.y = 1` at blade tip,
    /// per-vertex Color tinting for realistic biome greens &amp; flower accents).
    /// Strictly skips Urban blocks, Water, BareRock, Snow, Bridges, Tunnels, and Cross-Road intersections.
    /// Zero GC in runtime; single draw call.
    /// </summary>
    public static class RoadsideGrassMeshBuilder
    {
        private const float StepAlongRoadMeters = 2.8f;
        private const int MaxTuftsPerRoute = 3600;

        public static Mesh BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltitudeMeters,
            float visualVerticalScale,
            bool[] bridgeMask = null)
        {
            if (package == null || spline == null || spline.SampleCount < 4) return null;

            int count = spline.SampleCount;
            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;
            LandcoverGridData landcover = package.LandcoverGrid != null && package.LandcoverGrid.HasData
                ? package.LandcoverGrid
                : null;
            DemHeightGridData dem = package.DemGrid != null && package.DemGrid.Elevations != null && package.DemGrid.Elevations.Length > 0
                ? package.DemGrid
                : null;

            HashSet<long> crossRoadCells = BuildCrossRoadCells(package.CrossRoads);
            HashSet<long> buildingCells = BuildBuildingCells(package.Buildings);

            // Compute step budget so even 60 km routes stay sleek and under MaxTuftsPerRoute
            double totalLength = Math.Max(1.0, spline.TrackLengthMeters);
            float effectiveStep = Math.Max(StepAlongRoadMeters, (float)(totalLength / (MaxTuftsPerRoute * 0.45)));

            List<Vector3> verts = new List<Vector3>(16384);
            List<Vector3> norms = new List<Vector3>(16384);
            List<Vector2> uvs = new List<Vector2>(16384);
            List<Color> colors = new List<Color>(16384);
            List<int> tris = new List<int>(24576);

            double nextS = 4.0;
            int tuftsPlaced = 0;

            for (int i = 0; i < count && tuftsPlaced < MaxTuftsPerRoute; i++)
            {
                SplineSamplePoint sp = samples[i];
                if (sp.S < nextS) continue;
                nextS = sp.S + effectiveStep;

                if (sp.IsTunnel != 0) continue;
                if (bridgeMask != null && i < bridgeMask.Length && bridgeMask[i]) continue;

                float3 pos = sp.Position;
                float3 fwd = math.normalizesafe(sp.Forward, new float3(0f, 0f, 1f));
                float3 right = math.normalizesafe(sp.Right, new float3(1f, 0f, 0f));
                float halfW = math.max(2.6f, sp.RoadWidthMeters * 0.5f);

                // Emit 2-3 tufts on left and right roadsides where landcover is rural/natural
                for (int side = -1; side <= 1; side += 2)
                {
                    for (int band = 0; band < 2 && tuftsPlaced < MaxTuftsPerRoute; band++)
                    {
                        uint hash = Hash((uint)(i * 31 + (side + 2) * 13 + band * 7 + 911));
                        float r0 = (hash & 0xFFFFu) / 65535f;
                        float r1 = ((hash >> 16) & 0xFFFFu) / 65535f;
                        uint hash2 = Hash(hash ^ 0x9E3779B9u);
                        float r2 = (hash2 & 0xFFFFu) / 65535f;
                        float r3 = ((hash2 >> 16) & 0xFFFFu) / 65535f;

                        // Band 0: close roadside verge (halfW + 1.35..4.2 m), Band 1: meadow belt (halfW + 4.5..12.5 m)
                        float edgeOffset = band == 0
                            ? 1.35f + r0 * 2.85f
                            : 4.50f + r0 * 8.00f;
                        float lat = side * (halfW + edgeOffset);
                        float alongJitter = (r1 - 0.5f) * effectiveStep * 0.85f;

                        float wx = pos.x + right.x * lat + fwd.x * alongJitter;
                        float wz = pos.z + right.z * lat + fwd.z * alongJitter;

                        // Skip near urban buildings or cross-road intersections
                        if (IsNearCell(buildingCells, wx, wz, 14.0f, 16f)) continue;
                        if (IsNearCell(crossRoadCells, wx, wz, 6.0f, 6f)) continue;

                        LandcoverClass lc = landcover != null
                            ? landcover.SampleNearest(wx, wz)
                            : LandcoverClass.OpenField;

                        if (lc == LandcoverClass.Urban
                            || lc == LandcoverClass.Water
                            || lc == LandcoverClass.BareRock
                            || lc == LandcoverClass.Snow)
                        {
                            continue;
                        }

                        // Compute grounded elevation matching TerrainLodGenerator's carved road shoulder blend
                        float roadEdgeY = pos.y - 0.14f;
                        float wy = roadEdgeY;
                        if (dem != null)
                        {
                            float demElev = dem.SampleBilinear(wx, wz);
                            float terrainY = (float)((demElev - originAltitudeMeters) * visualVerticalScale);
                            float blend = math.smoothstep(3.5f, 18.0f, edgeOffset);
                            wy = math.lerp(roadEdgeY, terrainY, blend);
                            // Guard against cliff drop-offs (> 6.5m away from road height)
                            if (math.abs(wy - roadEdgeY) > 6.5f) continue;
                        }

                        // Determine biome-aware blade color & height
                        float height = 0.32f + r2 * 0.34f;
                        float width = 0.42f + r3 * 0.36f;
                        Color tint = PickGrassTint(lc, r2, r3, hash2);

                        // Cross-card tuft (2 crossed quads at 60-90 deg with random yaw)
                        float yaw = r1 * math.PI * 2f;
                        EmitGrassTuft(
                            new Vector3(wx, wy - 0.04f, wz),
                            width,
                            height,
                            yaw,
                            tint,
                            verts, norms, uvs, colors, tris);
                        tuftsPlaced++;
                    }
                }
            }

            if (verts.Count == 0 || tris.Count == 0) return null;

            Mesh mesh = new Mesh { name = "Velo_3D_RoadsideGrass" };
            if (verts.Count > 65535)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Color PickGrassTint(LandcoverClass lc, float r2, float r3, uint hash)
        {
            // ~12% wildflower highlight tufts in meadows/open fields
            if ((lc == LandcoverClass.OpenField || lc == LandcoverClass.Pitch || lc == LandcoverClass.Farmland)
                && (hash % 17u == 0u))
            {
                return (hash & 1u) == 0u
                    ? new Color(0.86f, 0.78f, 0.24f, 1f)  // Golden buttercup/dandelion
                    : new Color(0.92f, 0.90f, 0.82f, 1f); // White alpine daisy
            }

            switch (lc)
            {
                case LandcoverClass.Forest:
                    return Color.Lerp(new Color(0.16f, 0.34f, 0.13f, 1f), new Color(0.24f, 0.42f, 0.16f, 1f), r2);
                case LandcoverClass.Farmland:
                    return Color.Lerp(new Color(0.38f, 0.48f, 0.18f, 1f), new Color(0.56f, 0.52f, 0.22f, 1f), r3);
                case LandcoverClass.Pitch:
                    return Color.Lerp(new Color(0.22f, 0.50f, 0.18f, 1f), new Color(0.30f, 0.58f, 0.22f, 1f), r2);
                default:
                    return Color.Lerp(new Color(0.24f, 0.44f, 0.16f, 1f), new Color(0.38f, 0.54f, 0.20f, 1f), r2);
            }
        }

        private static void EmitGrassTuft(
            Vector3 root,
            float width,
            float height,
            float yaw,
            Color tint,
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            List<Color> colors,
            List<int> tris)
        {
            float hw = width * 0.5f;
            // Two intersecting angled cards (yaw and yaw + 68 degrees) for full 360-degree volume
            for (int card = 0; card < 2; card++)
            {
                float a = yaw + card * 1.1868f;
                float ca = Mathf.Cos(a);
                float sa = Mathf.Sin(a);
                Vector3 axis = new Vector3(ca * hw, 0f, sa * hw);
                Vector3 lean = new Vector3(-sa * height * 0.12f, height, ca * height * 0.12f);
                Vector3 upNorm = new Vector3(-sa * 0.25f, 0.95f, ca * 0.25f).normalized;

                int idx = verts.Count;
                verts.Add(root - axis);
                verts.Add(root + axis);
                verts.Add(root + axis * 0.72f + lean);
                verts.Add(root - axis * 0.72f + lean);

                norms.Add(upNorm);
                norms.Add(upNorm);
                norms.Add(upNorm);
                norms.Add(upNorm);

                uvs.Add(new Vector2(0f, 0f));
                uvs.Add(new Vector2(1f, 0f));
                uvs.Add(new Vector2(1f, 1f));
                uvs.Add(new Vector2(0f, 1f));

                Color rootColor = tint * 0.62f;
                rootColor.a = 1f;
                colors.Add(rootColor);
                colors.Add(rootColor);
                colors.Add(tint);
                colors.Add(tint);

                tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
                tris.Add(idx + 0); tris.Add(idx + 3); tris.Add(idx + 2);
            }
        }

        private static HashSet<long> BuildCrossRoadCells(List<OsmCrossRoad> crossRoads)
        {
            HashSet<long> set = new HashSet<long>();
            if (crossRoads == null) return set;
            for (int i = 0; i < crossRoads.Count; i++)
            {
                OsmCrossRoad cr = crossRoads[i];
                if (cr == null || cr.EnuPoints == null) continue;
                for (int j = 0; j < cr.EnuPoints.Count; j++)
                {
                    Vec2D p = cr.EnuPoints[j];
                    int cx = Mathf.FloorToInt(p.X / 6f);
                    int cz = Mathf.FloorToInt(p.Z / 6f);
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++)
                            set.Add(PackCell(cx + dx, cz + dz));
                }
            }
            return set;
        }

        private static HashSet<long> BuildBuildingCells(List<OsmBuildingFootprint> buildings)
        {
            HashSet<long> set = new HashSet<long>();
            if (buildings == null) return set;
            for (int i = 0; i < buildings.Count; i++)
            {
                OsmBuildingFootprint b = buildings[i];
                if (b == null) continue;
                int cx = Mathf.FloorToInt(b.CenterX / 16f);
                int cz = Mathf.FloorToInt(b.CenterZ / 16f);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        set.Add(PackCell(cx + dx, cz + dz));
            }
            return set;
        }

        private static bool IsNearCell(HashSet<long> cells, float x, float z, float _unusedRadius, float cellSize)
        {
            if (cells == null || cells.Count == 0) return false;
            int cx = Mathf.FloorToInt(x / cellSize);
            int cz = Mathf.FloorToInt(z / cellSize);
            return cells.Contains(PackCell(cx, cz));
        }

        private static long PackCell(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }
    }
}
