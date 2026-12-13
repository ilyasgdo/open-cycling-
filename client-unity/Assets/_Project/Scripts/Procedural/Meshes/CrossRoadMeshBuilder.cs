using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedCrossRoadBatch
    {
        public string Name;
        public AssetId SurfaceAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Extrudes real-world OpenStreetMap intersecting and adjacent streets/roads (`package.CrossRoads`)
    /// into grounded 3D road ribbons hugging the carved terrain, with seamless Z-fighting-free
    /// intersections where they meet the main route (`RoadSpline3D`).
    /// The cyclist remains guided strictly along the main `RoadSpline3D` while seeing the authentic
    /// surrounding road network (crossroads, T-junctions, side lanes, village streets).
    /// Batched by road surface into at most 3 meshes (&lt;= 3 draw calls!).
    /// </summary>
    public static class CrossRoadMeshBuilder
    {
        private const float MaxSegmentStepMeters = 5.0f;
        private const float SkirtExtraWidthMeters = 0.60f;
        private const float SkirtDropMeters = 0.95f;
        private const float UvTileLengthMeters = 8.0f;

        private sealed class MeshAccumulator
        {
            public readonly List<Vector3> Verts = new List<Vector3>(2048);
            public readonly List<Vector3> Norms = new List<Vector3>(2048);
            public readonly List<Vector2> Uvs = new List<Vector2>(2048);
            public readonly List<int> Tris = new List<int>(4096);

            public Mesh ToMesh(string name)
            {
                if (Verts.Count == 0 || Tris.Count == 0) return null;
                Mesh m = new Mesh { name = name };
                if (Verts.Count > 65535)
                {
                    m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                }
                m.SetVertices(Verts);
                m.SetNormals(Norms);
                m.SetUVs(0, Uvs);
                m.SetTriangles(Tris, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        public static List<GeneratedCrossRoadBatch> BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            float visualVerticalScale = 1.0f)
        {
            List<GeneratedCrossRoadBatch> results = new List<GeneratedCrossRoadBatch>(3);
            if (package == null || package.CrossRoads == null || package.CrossRoads.Count == 0 || spline == null)
            {
                return results;
            }

            MeshAccumulator asphaltAcc = new MeshAccumulator();
            MeshAccumulator cobbleAcc = new MeshAccumulator();
            MeshAccumulator gravelAcc = new MeshAccumulator();

            List<Vec2D> densified = new List<Vec2D>(128);
            List<Vec2D> cleanSub = new List<Vec2D>(128);

            for (int i = 0; i < package.CrossRoads.Count; i++)
            {
                OsmCrossRoad road = package.CrossRoads[i];
                if (road == null || road.EnuPoints == null || road.EnuPoints.Count < 2)
                {
                    continue;
                }

                DensifyPolyline(road.EnuPoints, densified);
                if (densified.Count < 2) continue;

                MeshAccumulator target = SelectAccumulator(road.Surface, asphaltAcc, cobbleAcc, gravelAcc);
                float roadWidth = math.clamp(road.RoadWidthMeters, 3.2f, 9.5f);

                // Split & trim polyline so parallel duplicate carriageways/lanes along our main GPX boulevard
                // NEVER overlap our road, while true perpendicular side streets tuck cleanly into intersections!
                cleanSub.Clear();
                int dCount = densified.Count;
                for (int p = 0; p < dCount; p++)
                {
                    Vec2D pt = densified[p];
                    float distToMain = spline.FindNearestRoadInfoWithTangent(
                        pt.X, pt.Z, out _, out float mainHalfW, out float mainFx, out float mainFz);

                    float segFx = 0f, segFz = 0f;
                    if (p > 0) { segFx += pt.X - densified[p - 1].X; segFz += pt.Z - densified[p - 1].Z; }
                    if (p < dCount - 1) { segFx += densified[p + 1].X - pt.X; segFz += densified[p + 1].Z - pt.Z; }
                    float sl = Mathf.Sqrt(segFx * segFx + segFz * segFz);
                    float parallelDot = sl > 1e-4f
                        ? Mathf.Abs((segFx / sl) * mainFx + (segFz / sl) * mainFz)
                        : 1.0f;

                    // Reject points inside main road corridor OR running nearly parallel within 6 m of main road
                    bool overlapsMainParallel = (distToMain < mainHalfW + 0.45f)
                        || (distToMain < mainHalfW + 5.8f && parallelDot > 0.68f);

                    if (overlapsMainParallel)
                    {
                        if (cleanSub.Count >= 2)
                        {
                            ExtrudePolyline(cleanSub, roadWidth, spline, package.DemGrid, originAltMeters, visualVerticalScale, target);
                        }
                        cleanSub.Clear();
                    }
                    else
                    {
                        // If entering from a junction, prepend one tucked anchor point at mainHalfW - 0.15 m for a seamless T-junction
                        if (cleanSub.Count == 0 && p > 0 && distToMain < mainHalfW + 6.5f && parallelDot <= 0.68f)
                        {
                            cleanSub.Add(densified[p - 1]);
                        }
                        cleanSub.Add(pt);
                    }
                }
                if (cleanSub.Count >= 2)
                {
                    ExtrudePolyline(cleanSub, roadWidth, spline, package.DemGrid, originAltMeters, visualVerticalScale, target);
                }
            }

            EmitBatch(results, "OsmCrossRoads_Asphalt", AssetId.Road_Asphalt, asphaltAcc);
            EmitBatch(results, "OsmCrossRoads_Cobblestone", AssetId.Road_Cobblestone, cobbleAcc);
            EmitBatch(results, "OsmCrossRoads_Gravel", AssetId.Road_Gravel, gravelAcc);
            return results;
        }

        private static MeshAccumulator SelectAccumulator(
            RoadSurfaceType surface,
            MeshAccumulator asphalt,
            MeshAccumulator cobble,
            MeshAccumulator gravel)
        {
            switch (surface)
            {
                case RoadSurfaceType.Cobblestone:
                    return cobble;
                case RoadSurfaceType.Gravel:
                case RoadSurfaceType.Dirt:
                    return gravel;
                case RoadSurfaceType.Asphalt:
                default:
                    return asphalt;
            }
        }

        private static void EmitBatch(
            List<GeneratedCrossRoadBatch> output,
            string name,
            AssetId surfaceAssetId,
            MeshAccumulator acc)
        {
            Mesh mesh = acc.ToMesh(name);
            if (mesh == null) return;
            output.Add(new GeneratedCrossRoadBatch
            {
                Name = name,
                SurfaceAssetId = surfaceAssetId,
                Mesh = mesh,
                WorldBounds = mesh.bounds
            });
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
                float segLen = Mathf.Sqrt(dx * dx + dz * dz);
                if (segLen < 0.25f) continue;

                int steps = Math.Max(1, (int)Math.Ceiling(segLen / MaxSegmentStepMeters));
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    output.Add(new Vec2D(prev.X + dx * t, prev.Z + dz * t));
                }

                prev = cur;
            }
        }

        private static void ExtrudePolyline(
            List<Vec2D> pts,
            float roadWidthMeters,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float visualVerticalScale,
            MeshAccumulator acc)
        {
            int count = pts.Count;
            if (count < 2) return;

            float halfW = roadWidthMeters * 0.5f;
            float skirtW = halfW + SkirtExtraWidthMeters;
            int baseVertStart = acc.Verts.Count;
            float accumDist = 0.0f;

            for (int i = 0; i < count; i++)
            {
                Vec2D p = pts[i];
                if (i > 0)
                {
                    float sdx = p.X - pts[i - 1].X;
                    float sdz = p.Z - pts[i - 1].Z;
                    accumDist += Mathf.Sqrt(sdx * sdx + sdz * sdz);
                }

                // Compute smooth horizontal tangent along the cross-road polyline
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

                // Unity left-handed XZ plane: right = (+forward.z, 0, -forward.x)
                Vector3 right = new Vector3(fz, 0f, -fx);

                float terrainY = TerrainLodGenerator.SampleCarvedTerrainY(
                    spline, demGrid, originAltMeters, p.X, p.Z, visualVerticalScale);
                float distToMain = spline.FindNearestRoadInfo(p.X, p.Z, out float mainRoadY, out float mainHalfW);

                // Seamless intersection height:
                // - Near main road edge: tucked 3.2 cm BELOW main road deck -> ZERO Z-fighting & ZERO overlapping stripes!
                // - Outside main road: hugs carved terrain cleanly at +0.045 m.
                float intersectionY = mainRoadY - 0.032f;
                float freeY = terrainY + 0.045f;
                float blend = math.smoothstep(mainHalfW, mainHalfW + 4.0f, distToMain);
                float y = math.lerp(intersectionY, freeY, blend);

                // Also evaluate local cross-road edges on slopes so side-hill cross-roads sit solidly grounded
                Vector3 center = new Vector3(p.X, y, p.Z);
                Vector3 vLeftSkirt = center - right * skirtW - new Vector3(0f, SkirtDropMeters, 0f);
                Vector3 vLeftEdge = center - right * halfW;
                Vector3 vRightEdge = center + right * halfW;
                Vector3 vRightSkirt = center + right * skirtW - new Vector3(0f, SkirtDropMeters, 0f);

                Vector3 leftBankNorm = (-right * 0.72f + Vector3.up * 0.69f).normalized;
                Vector3 rightBankNorm = (right * 0.72f + Vector3.up * 0.69f).normalized;
                float vCoord = accumDist / UvTileLengthMeters;

                acc.Verts.Add(vLeftSkirt);
                acc.Verts.Add(vLeftEdge);
                acc.Verts.Add(vRightEdge);
                acc.Verts.Add(vRightSkirt);

                acc.Norms.Add(leftBankNorm);
                acc.Norms.Add(Vector3.up);
                acc.Norms.Add(Vector3.up);
                acc.Norms.Add(rightBankNorm);

                // Clamp skirt UVs inside dark asphalt margin so side streets never wrap white edge lines onto skirts
                acc.Uvs.Add(new Vector2(0.08f, vCoord));
                acc.Uvs.Add(new Vector2(0.08f, vCoord));
                acc.Uvs.Add(new Vector2(0.92f, vCoord));
                acc.Uvs.Add(new Vector2(0.92f, vCoord));
            }

            // Connect consecutive 4-vertex rows with 3 upward-facing strips
            const int vertsPerRow = 4;
            const int strips = 3;
            for (int r = 0; r < count - 1; r++)
            {
                int row0 = baseVertStart + r * vertsPerRow;
                int row1 = baseVertStart + (r + 1) * vertsPerRow;
                for (int s = 0; s < strips; s++)
                {
                    int a = row0 + s;
                    int b = row0 + s + 1;
                    int c = row1 + s;
                    int d = row1 + s + 1;

                    acc.Tris.Add(a);
                    acc.Tris.Add(c);
                    acc.Tris.Add(b);
                    acc.Tris.Add(b);
                    acc.Tris.Add(c);
                    acc.Tris.Add(d);
                }
            }
        }
    }
}
