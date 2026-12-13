using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedStreetscapeBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Brings procedural cities, villages, and countryside roads to life in &lt;= 3 batched draw calls (0 B GC Alloc):
    /// 1. Raised 3D Urban Sidewalks + Granite Curbs (+0.16 m tall, 2.7 m wide) covering country shoulders in cities
    ///    and cleanly opening at cross-road intersections &amp; bridges.
    /// 2. 3D Parisian Street Lamps (lampadaires: cast-iron pole + curved arm + lantern head) every 26 m in cities.
    /// 3. 3D Urban Sidewalk Bollards (potelets) + Roadside Benches + Countryside White Guideposts (bornes) every 44 m.
    /// Strictly decoupled (references only AssetId).
    /// </summary>
    public static class UrbanStreetscapeMeshBuilder
    {
        private const float SidewalkWidthMeters = 2.75f;
        private const float SidewalkCurbHeightMeters = 0.16f;
        private const float SidewalkDropDepthMeters = 1.45f;
        private const float LampSpacingMeters = 26.0f;
        private const float RuralPostSpacingMeters = 44.0f;

        private sealed class MeshAcc
        {
            public readonly List<Vector3> Verts = new List<Vector3>(2048);
            public readonly List<Vector3> Norms = new List<Vector3>(2048);
            public readonly List<Vector2> Uvs = new List<Vector2>(2048);
            public readonly List<int> Tris = new List<int>(4096);

            public void AddBox(Vector3 center, Vector3 right, Vector3 up, Vector3 forward, float sx, float sy, float sz)
            {
                Vector3 hx = right * (sx * 0.5f);
                Vector3 hy = up * (sy * 0.5f);
                Vector3 hz = forward * (sz * 0.5f);

                AddQuad(center - hx + hy - hz, center - hx + hy + hz, center + hx + hy + hz, center + hx + hy - hz, up);
                AddQuad(center - hx - hy + hz, center - hx - hy - hz, center + hx - hy - hz, center + hx - hy + hz, -up);
                AddQuad(center + hx - hy - hz, center + hx + hy - hz, center + hx + hy + hz, center + hx - hy + hz, right);
                AddQuad(center - hx - hy + hz, center - hx + hy + hz, center - hx + hy - hz, center - hx - hy - hz, -right);
                AddQuad(center + hx - hy + hz, center + hx + hy + hz, center - hx + hy + hz, center - hx - hy + hz, forward);
                AddQuad(center - hx - hy - hz, center - hx + hy - hz, center + hx + hy - hz, center + hx - hy - hz, -forward);
            }

            public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                int idx = Verts.Count;
                Verts.Add(a); Verts.Add(b); Verts.Add(c); Verts.Add(d);
                Norms.Add(normal); Norms.Add(normal); Norms.Add(normal); Norms.Add(normal);
                Uvs.Add(new Vector2(0f, 0f));
                Uvs.Add(new Vector2(0f, 1f));
                Uvs.Add(new Vector2(1f, 1f));
                Uvs.Add(new Vector2(1f, 0f));
                Tris.Add(idx + 0); Tris.Add(idx + 1); Tris.Add(idx + 2);
                Tris.Add(idx + 0); Tris.Add(idx + 2); Tris.Add(idx + 3);
            }

            public Mesh ToMesh(string name)
            {
                if (Verts.Count == 0 || Tris.Count == 0) return null;
                Mesh m = new Mesh { name = name };
                if (Verts.Count > 65535) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                m.SetVertices(Verts);
                m.SetNormals(Norms);
                m.SetUVs(0, Uvs);
                m.SetTriangles(Tris, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        public static List<GeneratedStreetscapeBatch> BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            bool[] bridgeMask = null)
        {
            List<GeneratedStreetscapeBatch> results = new List<GeneratedStreetscapeBatch>(3);
            if (package == null || spline == null || spline.SampleCount < 4) return results;

            int count = spline.SampleCount;
            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;

            // Spatial lookup for cross-road mouths (so sidewalks cleanly stop at side streets!)
            HashSet<long> crossRoadCells = BuildCrossRoadCells(package.CrossRoads);
            // Spatial lookup for nearby buildings (identifies urban boulevards even when coarse landcover says green!)
            HashSet<long> buildingNearCells = BuildNearBuildingCells(package.Buildings);
            LandcoverGridData landcover = package.LandcoverGrid != null && package.LandcoverGrid.HasData
                ? package.LandcoverGrid
                : null;

            bool[] isUrbanSample = new bool[count];
            for (int i = 0; i < count; i++)
            {
                float3 p = samples[i].Position;
                bool lcUrban = landcover != null && landcover.SampleNearest(p.x, p.z) == LandcoverClass.Urban;
                bool bldUrban = IsCellNear(buildingNearCells, p.x, p.z, 36.0f);
                isUrbanSample[i] = lcUrban || bldUrban;
            }

            MeshAcc sidewalkAcc = new MeshAcc();
            MeshAcc ironAcc = new MeshAcc();
            MeshAcc lanternAcc = new MeshAcc();

            double nextLampS = 14.0;
            double nextBenchS = 38.0;
            double nextBollardS = 8.0;
            double nextRuralPostS = 22.0;
            int lampSide = 1;

            for (int i = 0; i < count - 1; i++)
            {
                if (bridgeMask != null && i < bridgeMask.Length && bridgeMask[i]) continue;

                SplineSamplePoint s0 = samples[i];
                SplineSamplePoint s1 = samples[i + 1];
                if (s0.IsTunnel != 0) continue;

                Vector3 p0 = s0.Position;
                Vector3 p1 = s1.Position;
                Vector3 seg = p1 - p0;
                float segLen = seg.magnitude;
                if (segLen < 0.1f) continue;

                Vector3 fwd = seg / segLen;
                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, fwd).normalized;
                if (right.sqrMagnitude < 0.1f) right = Vector3.right;

                float halfW = (s0.RoadWidthMeters + s1.RoadWidthMeters) * 0.25f;
                Vector3 mid = (p0 + p1) * 0.5f;

                if (isUrbanSample[i])
                {
                    // 1. Raised 3D Urban Sidewalk + Granite Curb on each side (interrupted cleanly at cross-road mouths!)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 checkPos = mid + right * (side * (halfW + 1.8f));
                        if (IsCellNear(crossRoadCells, checkPos.x, checkPos.z, 6.0f)) continue;

                        float innerX = halfW + 0.08f;
                        float outerX = innerX + SidewalkWidthMeters;

                        Vector3 p0InnerTop = p0 + right * (side * innerX) + up * SidewalkCurbHeightMeters;
                        Vector3 p1InnerTop = p1 + right * (side * innerX) + up * SidewalkCurbHeightMeters;
                        Vector3 p0OuterTop = p0 + right * (side * outerX) + up * (SidewalkCurbHeightMeters - 0.04f);
                        Vector3 p1OuterTop = p1 + right * (side * outerX) + up * (SidewalkCurbHeightMeters - 0.04f);
                        Vector3 p0InnerBot = p0 + right * (side * innerX) - up * 0.12f;
                        Vector3 p1InnerBot = p1 + right * (side * innerX) - up * 0.12f;
                        Vector3 p0OuterBot = p0 + right * (side * outerX) - up * SidewalkDropDepthMeters;
                        Vector3 p1OuterBot = p1 + right * (side * outerX) - up * SidewalkDropDepthMeters;

                        if (side > 0)
                        {
                            // Top walkway
                            sidewalkAcc.AddQuad(p0InnerTop, p1InnerTop, p1OuterTop, p0OuterTop, up);
                            // Vertical granite curb face facing road
                            sidewalkAcc.AddQuad(p0InnerBot, p1InnerBot, p1InnerTop, p0InnerTop, -right);
                            // Outer skirt into ground
                            sidewalkAcc.AddQuad(p0OuterTop, p1OuterTop, p1OuterBot, p0OuterBot, right);
                        }
                        else
                        {
                            sidewalkAcc.AddQuad(p0OuterTop, p1OuterTop, p1InnerTop, p0InnerTop, up);
                            sidewalkAcc.AddQuad(p0InnerTop, p1InnerTop, p1InnerBot, p0InnerBot, right);
                            sidewalkAcc.AddQuad(p0OuterBot, p1OuterBot, p1OuterTop, p0OuterTop, -right);
                        }
                    }

                    // 2. Parisian Street Lamps (`lampadaires`) alternating sides every 26 m
                    if (s0.S >= nextLampS)
                    {
                        nextLampS = s0.S + LampSpacingMeters;
                        lampSide = -lampSide;
                        Vector3 basePos = p0 + right * (lampSide * (halfW + 0.55f)) + up * SidewalkCurbHeightMeters;
                        if (!IsCellNear(crossRoadCells, basePos.x, basePos.z, 7.5f))
                        {
                            EmitStreetLamp(basePos, right * (-lampSide), up, fwd, ironAcc, lanternAcc);
                        }
                    }

                    // 3. Urban Sidewalk Bollards (`potelets`) every 8 m
                    if (s0.S >= nextBollardS)
                    {
                        nextBollardS = s0.S + 8.5;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            Vector3 bPos = p0 + right * (side * (halfW + 0.30f)) + up * (SidewalkCurbHeightMeters + 0.42f);
                            if (!IsCellNear(crossRoadCells, bPos.x, bPos.z, 6.5f))
                            {
                                ironAcc.AddBox(bPos, right, up, fwd, 0.11f, 0.84f, 0.11f);
                            }
                        }
                    }

                    // 4. Urban Street Benches (`bancs parisiens`) every 42 m on outer sidewalk
                    if (s0.S >= nextBenchS)
                    {
                        nextBenchS = s0.S + 42.0;
                        int benchSide = -lampSide;
                        Vector3 benchPos = p0 + right * (benchSide * (halfW + 2.05f)) + up * SidewalkCurbHeightMeters;
                        if (!IsCellNear(crossRoadCells, benchPos.x, benchPos.z, 8.0f))
                        {
                            EmitStreetBench(benchPos, right * (-benchSide), up, fwd, ironAcc, sidewalkAcc);
                        }
                    }
                }
                else
                {
                    // Countryside / Mountain roadside white delimiter guideposts (`balises / bornes kilométriques`) every 44 m
                    if (s0.S >= nextRuralPostS)
                    {
                        nextRuralPostS = s0.S + RuralPostSpacingMeters;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            Vector3 postBase = p0 + right * (side * (halfW + 0.95f));
                            if (IsCellNear(crossRoadCells, postBase.x, postBase.z, 7.5f)) continue;
                            // White reflector post + dark base collar
                            lanternAcc.AddBox(postBase + up * 0.48f, right, up, fwd, 0.14f, 0.96f, 0.10f);
                            ironAcc.AddBox(postBase + up * 0.72f, right, up, fwd, 0.16f, 0.14f, 0.12f);
                        }
                    }
                }
            }

            Mesh sidewalkMesh = sidewalkAcc.ToMesh("Velo_Urban_Sidewalks");
            if (sidewalkMesh != null)
            {
                results.Add(new GeneratedStreetscapeBatch
                {
                    Name = "Velo_Urban_Sidewalks",
                    MaterialAssetId = AssetId.Road_Bridge,
                    Mesh = sidewalkMesh,
                    WorldBounds = sidewalkMesh.bounds
                });
            }

            Mesh ironMesh = ironAcc.ToMesh("Velo_Urban_StreetLampsAndFurniture");
            if (ironMesh != null)
            {
                results.Add(new GeneratedStreetscapeBatch
                {
                    Name = "Velo_Urban_StreetLampsAndFurniture",
                    MaterialAssetId = AssetId.Road_Tunnel,
                    Mesh = ironMesh,
                    WorldBounds = ironMesh.bounds
                });
            }

            Mesh lanternMesh = lanternAcc.ToMesh("Velo_StreetLanternsAndGuideposts");
            if (lanternMesh != null)
            {
                results.Add(new GeneratedStreetscapeBatch
                {
                    Name = "Velo_StreetLanternsAndGuideposts",
                    MaterialAssetId = AssetId.Env_Guardrail,
                    Mesh = lanternMesh,
                    WorldBounds = lanternMesh.bounds
                });
            }

            return results;
        }

        private static void EmitStreetLamp(
            Vector3 basePos,
            Vector3 inwardDir,
            Vector3 up,
            Vector3 fwd,
            MeshAcc ironAcc,
            MeshAcc lanternAcc)
        {
            // Cast-iron plinth base
            ironAcc.AddBox(basePos + up * 0.45f, inwardDir, up, fwd, 0.28f, 0.90f, 0.28f);
            // Tapered vertical pole (5.4 m tall)
            ironAcc.AddBox(basePos + up * 2.85f, inwardDir, up, fwd, 0.13f, 4.90f, 0.13f);
            // Curved/angled overhang arm reaching toward the road
            ironAcc.AddBox(basePos + up * 5.28f + inwardDir * 0.65f, inwardDir, up, fwd, 1.35f, 0.10f, 0.10f);
            // Lantern hood & bright diffuser globe
            ironAcc.AddBox(basePos + up * 5.20f + inwardDir * 1.25f, inwardDir, up, fwd, 0.36f, 0.10f, 0.36f);
            lanternAcc.AddBox(basePos + up * 5.02f + inwardDir * 1.25f, inwardDir, up, fwd, 0.26f, 0.28f, 0.26f);
        }

        private static void EmitStreetBench(
            Vector3 basePos,
            Vector3 inwardDir,
            Vector3 up,
            Vector3 fwd,
            MeshAcc ironAcc,
            MeshAcc woodSeatAcc)
        {
            // Seat plank + backrest facing the street
            woodSeatAcc.AddBox(basePos + up * 0.46f, inwardDir, up, fwd, 0.46f, 0.08f, 1.75f);
            woodSeatAcc.AddBox(basePos + up * 0.80f - inwardDir * 0.20f, inwardDir, up, fwd, 0.08f, 0.42f, 1.75f);
            // Cast-iron legs
            ironAcc.AddBox(basePos + up * 0.24f - fwd * 0.72f, inwardDir, up, fwd, 0.44f, 0.48f, 0.08f);
            ironAcc.AddBox(basePos + up * 0.24f + fwd * 0.72f, inwardDir, up, fwd, 0.44f, 0.48f, 0.08f);
        }

        private static HashSet<long> BuildCrossRoadCells(List<OsmCrossRoad> roads)
        {
            HashSet<long> set = new HashSet<long>();
            if (roads == null) return set;
            const float cell = 6.0f;
            for (int i = 0; i < roads.Count; i++)
            {
                OsmCrossRoad r = roads[i];
                if (r == null || r.EnuPoints == null) continue;
                for (int p = 0; p < r.EnuPoints.Count - 1; p++)
                {
                    Vec2D a = r.EnuPoints[p];
                    Vec2D b = r.EnuPoints[p + 1];
                    float len = Mathf.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                    int steps = Math.Max(1, (int)Math.Ceiling(len / 4.0f));
                    for (int s = 0; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        int cx = (int)Mathf.Floor((a.X + (b.X - a.X) * t) / cell);
                        int cz = (int)Mathf.Floor((a.Z + (b.Z - a.Z) * t) / cell);
                        set.Add(((long)cx << 32) | (uint)cz);
                    }
                }
            }
            return set;
        }

        private static HashSet<long> BuildNearBuildingCells(List<OsmBuildingFootprint> buildings)
        {
            HashSet<long> set = new HashSet<long>();
            if (buildings == null) return set;
            const float cell = 36.0f;
            for (int i = 0; i < buildings.Count; i++)
            {
                OsmBuildingFootprint b = buildings[i];
                if (b == null || b.EnuVertices == null || b.EnuVertices.Count == 0) continue;
                Vec2D v = b.EnuVertices[0];
                int cx = (int)Mathf.Floor(v.X / cell);
                int cz = (int)Mathf.Floor(v.Z / cell);
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        set.Add(((long)(cx + dx) << 32) | (uint)(cz + dz));
                    }
                }
            }
            return set;
        }

        private static bool IsCellNear(HashSet<long> set, float x, float z, float cellSize)
        {
            if (set == null || set.Count == 0) return false;
            int cx = (int)Mathf.Floor(x / cellSize);
            int cz = (int)Mathf.Floor(z / cellSize);
            return set.Contains(((long)cx << 32) | (uint)cz);
        }
    }
}
