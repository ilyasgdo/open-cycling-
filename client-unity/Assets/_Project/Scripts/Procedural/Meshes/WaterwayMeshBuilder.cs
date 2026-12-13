using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedWaterwayBatch
    {
        public string Name;
        public AssetId SurfaceAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Extrudes real-world OpenStreetMap rivers, streams, and canals (`package.Waterways`)
    /// into a single grounded 3D animated water ribbon mesh (`Env_Water_Surface`, 1 draw call).
    /// Automatically dips cleanly beneath roads where a river passes under a bridge so water never Z-fights!
    /// </summary>
    public static class WaterwayMeshBuilder
    {
        private const float MaxSegmentStepMeters = 6.0f;
        private const float UvTileLengthMeters = 10.0f;

        public static GeneratedWaterwayBatch BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            float visualVerticalScale = 1.0f)
        {
            if (package == null || package.Waterways == null || package.Waterways.Count == 0 || spline == null)
            {
                return null;
            }

            List<Vector3> verts = new List<Vector3>(1024);
            List<Vector3> norms = new List<Vector3>(1024);
            List<Vector2> uvs = new List<Vector2>(1024);
            List<int> tris = new List<int>(2048);
            List<Vec2D> densified = new List<Vec2D>(64);

            for (int w = 0; w < package.Waterways.Count; w++)
            {
                OsmWaterway river = package.Waterways[w];
                if (river == null || river.EnuPoints == null || river.EnuPoints.Count < 2) continue;

                DensifyPolyline(river.EnuPoints, densified);
                if (densified.Count < 2) continue;

                float halfW = math.clamp(river.WidthMeters, 2.0f, 18.0f) * 0.5f;
                int baseV = verts.Count;
                float accumDist = 0f;

                for (int i = 0; i < densified.Count; i++)
                {
                    Vec2D p = densified[i];
                    if (i > 0)
                    {
                        float sdx = p.X - densified[i - 1].X;
                        float sdz = p.Z - densified[i - 1].Z;
                        accumDist += Mathf.Sqrt(sdx * sdx + sdz * sdz);
                    }

                    float fx = 0f, fz = 0f;
                    if (i > 0)
                    {
                        float dx = p.X - densified[i - 1].X;
                        float dz = p.Z - densified[i - 1].Z;
                        float l = Mathf.Sqrt(dx * dx + dz * dz);
                        if (l > 1e-4f) { fx += dx / l; fz += dz / l; }
                    }
                    if (i < densified.Count - 1)
                    {
                        float dx = densified[i + 1].X - p.X;
                        float dz = densified[i + 1].Z - p.Z;
                        float l = Mathf.Sqrt(dx * dx + dz * dz);
                        if (l > 1e-4f) { fx += dx / l; fz += dz / l; }
                    }
                    float fl = Mathf.Sqrt(fx * fx + fz * fz);
                    if (fl < 1e-4f) { fx = 0f; fz = 1f; }
                    else { fx /= fl; fz /= fl; }

                    Vector3 right = new Vector3(fz, 0f, -fx);
                    float terrainY = TerrainLodGenerator.SampleCarvedTerrainY(
                        spline, package.DemGrid, originAltMeters, p.X, p.Z, visualVerticalScale);
                    float distToRoad = spline.FindNearestRoadInfo(p.X, p.Z, out float mainRoadY, out float mainHalfW);

                    // Sit recessed inside the -0.85 m carved riverbed trough (-0.16 m below bank top),
                    // and dip cleanly under roads/bridges so water never covers asphalt
                    float freeWaterY = terrainY - 0.16f;
                    float underBridgeY = mainRoadY - 0.35f;
                    float bridgeBlend = math.smoothstep(mainHalfW + 0.5f, mainHalfW + 4.0f, distToRoad);
                    float y = math.lerp(underBridgeY, freeWaterY, bridgeBlend);

                    Vector3 center = new Vector3(p.X, y, p.Z);
                    verts.Add(center - right * halfW);
                    verts.Add(center + right * halfW);
                    norms.Add(Vector3.up);
                    norms.Add(Vector3.up);

                    float vCoord = accumDist / UvTileLengthMeters;
                    uvs.Add(new Vector2(0f, vCoord));
                    uvs.Add(new Vector2(1f, vCoord));
                }

                for (int r = 0; r < densified.Count - 1; r++)
                {
                    int a = baseV + r * 2;
                    int b = a + 1;
                    int c = a + 2;
                    int d = a + 3;
                    tris.Add(a);
                    tris.Add(c);
                    tris.Add(b);
                    tris.Add(b);
                    tris.Add(c);
                    tris.Add(d);
                }
            }

            if (verts.Count == 0 || tris.Count == 0) return null;

            Mesh mesh = new Mesh { name = "OsmWaterways_3DRivers" };
            if (verts.Count > 65535)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            return new GeneratedWaterwayBatch
            {
                Name = "OsmWaterways_3DRivers",
                SurfaceAssetId = AssetId.Env_Water_Surface,
                Mesh = mesh,
                WorldBounds = mesh.bounds
            };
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
                if (segLen < 0.3f) continue;

                int steps = Math.Max(1, (int)Math.Ceiling(segLen / MaxSegmentStepMeters));
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    output.Add(new Vec2D(prev.X + dx * t, prev.Z + dz * t));
                }
                prev = cur;
            }
        }
    }
}
