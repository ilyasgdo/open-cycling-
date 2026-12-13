using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedRailwayBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Extrudes real-world OpenStreetMap railway lines (`package.Railways`) into 3D track geometry:
    /// - Batch 1 (`AssetId.Road_Gravel`): 4-vertex crushed-stone ballast embankment bed (`3.8 m` top + sloped skirts)
    /// - Batch 2 (`AssetId.Env_Guardrail`): dual standard-gauge (`1.435 m`) steel rails hugging the terrain
    /// Smoothly blends level crossings with the main cycling road with zero Z-fighting.
    /// </summary>
    public static class RailwayMeshBuilder
    {
        private const float MaxSegmentStepMeters = 6.0f;
        private const float BallastHalfWidthMeters = 1.95f;
        private const float BallastSkirtExtraMeters = 0.75f;
        private const float BallastSkirtDropMeters = 0.85f;
        private const float StandardGaugeHalfMeters = 0.7175f; // 1.435 m standard rail gauge
        private const float RailStripHalfWidthMeters = 0.085f;

        private sealed class MeshAcc
        {
            public readonly List<Vector3> Verts = new List<Vector3>(1024);
            public readonly List<Vector3> Norms = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Tris = new List<int>(2048);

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

        public static List<GeneratedRailwayBatch> BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            float visualVerticalScale = 1.0f)
        {
            List<GeneratedRailwayBatch> results = new List<GeneratedRailwayBatch>(2);
            if (package == null || package.Railways == null || package.Railways.Count == 0 || spline == null)
            {
                return results;
            }

            MeshAcc ballastAcc = new MeshAcc();
            MeshAcc railsAcc = new MeshAcc();
            List<Vec2D> densified = new List<Vec2D>(64);

            for (int r = 0; r < package.Railways.Count; r++)
            {
                OsmRailway railway = package.Railways[r];
                if (railway == null || railway.EnuPoints == null || railway.EnuPoints.Count < 2) continue;

                DensifyPolyline(railway.EnuPoints, densified);
                if (densified.Count < 2) continue;

                // Filter out legacy cached underground metro/subway lines that run directly beneath/along the city boulevard
                if (IsLikelyUndergroundMetroAlongRoad(densified, spline, package.LandcoverGrid))
                {
                    continue;
                }

                ExtrudeTrack(densified, spline, package.DemGrid, originAltMeters, visualVerticalScale, ballastAcc, railsAcc);
            }

            Mesh ballastMesh = ballastAcc.ToMesh("OsmRailways_Ballast");
            if (ballastMesh != null)
            {
                results.Add(new GeneratedRailwayBatch
                {
                    Name = "OsmRailways_Ballast",
                    MaterialAssetId = AssetId.Road_Gravel,
                    Mesh = ballastMesh,
                    WorldBounds = ballastMesh.bounds
                });
            }

            Mesh railsMesh = railsAcc.ToMesh("OsmRailways_SteelRails");
            if (railsMesh != null)
            {
                results.Add(new GeneratedRailwayBatch
                {
                    Name = "OsmRailways_SteelRails",
                    MaterialAssetId = AssetId.Env_Guardrail,
                    Mesh = railsMesh,
                    WorldBounds = railsMesh.bounds
                });
            }

            return results;
        }

        private static bool IsLikelyUndergroundMetroAlongRoad(
            List<Vec2D> pts,
            RoadSpline3D spline,
            LandcoverGridData landcover)
        {
            int urbanOrParallelCount = 0;
            int total = pts.Count;
            for (int i = 0; i < total; i++)
            {
                Vec2D p = pts[i];
                float dist = spline.FindNearestRoadInfoWithTangent(p.X, p.Z, out _, out float halfW, out float mainFx, out float mainFz);

                // In dense urban centers (Paris, Lyon, etc.), rails directly overlapping streets are underground metros/trams
                bool isUrban = landcover != null && landcover.HasData && landcover.SampleNearest(p.X, p.Z) == LandcoverClass.Urban;
                if (isUrban && dist < halfW + 10.0f)
                {
                    urbanOrParallelCount++;
                    continue;
                }

                if (dist < halfW + 4.5f && i < total - 1)
                {
                    float dx = pts[i + 1].X - p.X;
                    float dz = pts[i + 1].Z - p.Z;
                    float l = Mathf.Sqrt(dx * dx + dz * dz);
                    if (l > 1e-3f)
                    {
                        float dot = Mathf.Abs((dx / l) * mainFx + (dz / l) * mainFz);
                        if (dot > 0.65f) urbanOrParallelCount++;
                    }
                }
            }
            return urbanOrParallelCount * 3 >= total;
        }

        private static void DensifyPolyline(List<Vec2D> raw, List<Vec2D> output)
        {
            output.Clear();
            Vec2D prev = raw[0];
            output.Add(prev);
            for (int i = 1; i < raw.Count; i++)
            {
                Vec2D cur = raw[i];
                float dx = cur.X - prev.X;
                float dz = cur.Z - prev.Z;
                float len = Mathf.Sqrt(dx * dx + dz * dz);
                if (len < 0.3f) continue;

                int steps = Math.Max(1, (int)Math.Ceiling(len / MaxSegmentStepMeters));
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    output.Add(new Vec2D(prev.X + dx * t, prev.Z + dz * t));
                }
                prev = cur;
            }
        }

        private static void ExtrudeTrack(
            List<Vec2D> pts,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float visualVerticalScale,
            MeshAcc ballastAcc,
            MeshAcc railsAcc)
        {
            int count = pts.Count;
            int ballastBase = ballastAcc.Verts.Count;
            int railsBase = railsAcc.Verts.Count;
            float accumDist = 0f;

            for (int i = 0; i < count; i++)
            {
                Vec2D p = pts[i];
                if (i > 0)
                {
                    float sdx = p.X - pts[i - 1].X;
                    float sdz = p.Z - pts[i - 1].Z;
                    accumDist += Mathf.Sqrt(sdx * sdx + sdz * sdz);
                }

                float fx = 0f, fz = 0f;
                if (i > 0)
                {
                    float dx = p.X - pts[i - 1].X;
                    float dz = p.Z - pts[i - 1].Z;
                    float l = Mathf.Sqrt(dx * dx + dz * dz);
                    if (l > 1e-4f) { fx += dx / l; fz += dz / l; }
                }
                if (i < count - 1)
                {
                    float dx = pts[i + 1].X - p.X;
                    float dz = pts[i + 1].Z - p.Z;
                    float l = Mathf.Sqrt(dx * dx + dz * dz);
                    if (l > 1e-4f) { fx += dx / l; fz += dz / l; }
                }
                float fl = Mathf.Sqrt(fx * fx + fz * fz);
                if (fl < 1e-4f) { fx = 0f; fz = 1f; }
                else { fx /= fl; fz /= fl; }

                Vector3 right = new Vector3(fz, 0f, -fx);
                float terrainY = TerrainLodGenerator.SampleCarvedTerrainY(
                    spline, demGrid, originAltMeters, p.X, p.Z, visualVerticalScale);
                float distToRoad = spline.FindNearestRoadInfo(p.X, p.Z, out float mainRoadY, out float mainHalfW);

                float crossingBlend = math.smoothstep(mainHalfW, mainHalfW + 3.0f, distToRoad);
                float bedY = math.lerp(mainRoadY + 0.008f, terrainY + 0.14f, crossingBlend);
                float railY = math.lerp(mainRoadY + 0.065f, terrainY + 0.24f, crossingBlend);
                float vCoord = accumDist * 0.2f;

                Vector3 centerBed = new Vector3(p.X, bedY, p.Z);
                float skirtW = BallastHalfWidthMeters + BallastSkirtExtraMeters;
                ballastAcc.Verts.Add(centerBed - right * skirtW - new Vector3(0f, BallastSkirtDropMeters, 0f));
                ballastAcc.Verts.Add(centerBed - right * BallastHalfWidthMeters);
                ballastAcc.Verts.Add(centerBed + right * BallastHalfWidthMeters);
                ballastAcc.Verts.Add(centerBed + right * skirtW - new Vector3(0f, BallastSkirtDropMeters, 0f));

                Vector3 lNorm = (-right * 0.7f + Vector3.up * 0.7f).normalized;
                Vector3 rNorm = (right * 0.7f + Vector3.up * 0.7f).normalized;
                ballastAcc.Norms.Add(lNorm);
                ballastAcc.Norms.Add(Vector3.up);
                ballastAcc.Norms.Add(Vector3.up);
                ballastAcc.Norms.Add(rNorm);

                ballastAcc.Uvs.Add(new Vector2(-0.2f, vCoord));
                ballastAcc.Uvs.Add(new Vector2(0.0f, vCoord));
                ballastAcc.Uvs.Add(new Vector2(1.0f, vCoord));
                ballastAcc.Uvs.Add(new Vector2(1.2f, vCoord));

                // Dual parallel steel rails (4 verts per row: left rail [0..1], right rail [2..3])
                Vector3 centerRail = new Vector3(p.X, railY, p.Z);
                Vector3 leftRailC = centerRail - right * StandardGaugeHalfMeters;
                Vector3 rightRailC = centerRail + right * StandardGaugeHalfMeters;

                railsAcc.Verts.Add(leftRailC - right * RailStripHalfWidthMeters);
                railsAcc.Verts.Add(leftRailC + right * RailStripHalfWidthMeters);
                railsAcc.Verts.Add(rightRailC - right * RailStripHalfWidthMeters);
                railsAcc.Verts.Add(rightRailC + right * RailStripHalfWidthMeters);

                railsAcc.Norms.Add(Vector3.up);
                railsAcc.Norms.Add(Vector3.up);
                railsAcc.Norms.Add(Vector3.up);
                railsAcc.Norms.Add(Vector3.up);

                railsAcc.Uvs.Add(new Vector2(0f, vCoord));
                railsAcc.Uvs.Add(new Vector2(1f, vCoord));
                railsAcc.Uvs.Add(new Vector2(0f, vCoord));
                railsAcc.Uvs.Add(new Vector2(1f, vCoord));
            }

            // Ballast 3 quad strips
            for (int r = 0; r < count - 1; r++)
            {
                int row0 = ballastBase + r * 4;
                int row1 = ballastBase + (r + 1) * 4;
                for (int s = 0; s < 3; s++)
                {
                    int a = row0 + s, b = row0 + s + 1, c = row1 + s, d = row1 + s + 1;
                    ballastAcc.Tris.Add(a); ballastAcc.Tris.Add(c); ballastAcc.Tris.Add(b);
                    ballastAcc.Tris.Add(b); ballastAcc.Tris.Add(c); ballastAcc.Tris.Add(d);
                }

                // Dual rail ribbons (strip 0 = left rail, strip 2 = right rail)
                int rr0 = railsBase + r * 4;
                int rr1 = railsBase + (r + 1) * 4;
                // Left rail
                railsAcc.Tris.Add(rr0 + 0); railsAcc.Tris.Add(rr1 + 0); railsAcc.Tris.Add(rr0 + 1);
                railsAcc.Tris.Add(rr0 + 1); railsAcc.Tris.Add(rr1 + 0); railsAcc.Tris.Add(rr1 + 1);
                // Right rail
                railsAcc.Tris.Add(rr0 + 2); railsAcc.Tris.Add(rr1 + 2); railsAcc.Tris.Add(rr0 + 3);
                railsAcc.Tris.Add(rr0 + 3); railsAcc.Tris.Add(rr1 + 2); railsAcc.Tris.Add(rr1 + 3);
            }
        }
    }
}
