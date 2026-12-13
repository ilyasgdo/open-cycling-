using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedLandmarkBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Builds authentic 3D world landmarks at real-world OpenFreeMap/OSM POI coordinates (`package.Landmarks`):
    /// - Fountains: octagonal stone basin + tiered pedestal + animated blue water surface (`Env_Water_Surface`)
    /// - Monuments: classic stone obelisk / historic memorial plinth
    /// - CafeTerraces: Parisian café parasols &amp; bistro tables outside real OSM cafés/restaurants
    /// - Towers: historic stone tower / belvedere with crenellated crown
    /// - Viewpoints: alpine timber lookout platform &amp; summit signboard
    /// Strictly batched into &lt;= 3 draw calls with road corridor safety checks.
    /// </summary>
    public static class OsmLandmarkMeshBuilder
    {
        private sealed class MeshAcc
        {
            public readonly List<Vector3> Verts = new List<Vector3>(512);
            public readonly List<Vector3> Norms = new List<Vector3>(512);
            public readonly List<Vector2> Uvs = new List<Vector2>(512);
            public readonly List<int> Tris = new List<int>(1024);

            public void AddBox(Vector3 center, float sx, float sy, float sz, float yawDeg = 0f)
            {
                Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
                Vector3 right = rot * Vector3.right;
                Vector3 up = Vector3.up;
                Vector3 forward = rot * Vector3.forward;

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

            public void AddPyramid(Vector3 baseCenter, float width, float height, float yawDeg = 0f)
            {
                Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
                Vector3 r = rot * Vector3.right * (width * 0.5f);
                Vector3 f = rot * Vector3.forward * (width * 0.5f);
                Vector3 apex = baseCenter + Vector3.up * height;

                Vector3 p0 = baseCenter - r - f;
                Vector3 p1 = baseCenter + r - f;
                Vector3 p2 = baseCenter + r + f;
                Vector3 p3 = baseCenter - r + f;

                AddTri(p0, apex, p1);
                AddTri(p1, apex, p2);
                AddTri(p2, apex, p3);
                AddTri(p3, apex, p0);
            }

            private void AddTri(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                int idx = Verts.Count;
                Verts.Add(a); Verts.Add(b); Verts.Add(c);
                Norms.Add(n); Norms.Add(n); Norms.Add(n);
                Uvs.Add(new Vector2(0f, 0f)); Uvs.Add(new Vector2(0.5f, 1f)); Uvs.Add(new Vector2(1f, 0f));
                Tris.Add(idx); Tris.Add(idx + 1); Tris.Add(idx + 2);
            }

            private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                int idx = Verts.Count;
                Verts.Add(a); Verts.Add(b); Verts.Add(c); Verts.Add(d);
                Norms.Add(normal); Norms.Add(normal); Norms.Add(normal); Norms.Add(normal);
                Uvs.Add(new Vector2(0f, 0f)); Uvs.Add(new Vector2(0f, 1f));
                Uvs.Add(new Vector2(1f, 1f)); Uvs.Add(new Vector2(1f, 0f));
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

        public static List<GeneratedLandmarkBatch> BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            float visualVerticalScale = 1.0f)
        {
            List<GeneratedLandmarkBatch> results = new List<GeneratedLandmarkBatch>(3);
            if (package == null || package.Landmarks == null || package.Landmarks.Count == 0 || spline == null)
            {
                return results;
            }

            MeshAcc stoneAcc = new MeshAcc();
            MeshAcc accentAcc = new MeshAcc();
            MeshAcc waterAcc = new MeshAcc();

            for (int i = 0; i < package.Landmarks.Count; i++)
            {
                OsmLandmark lm = package.Landmarks[i];
                if (lm == null) continue;

                float dist = spline.FindNearestRoadInfo(lm.X, lm.Z, out _, out float halfW);
                if (dist < halfW + 4.5f) continue; // Keep landmarks safely off the cycling carriageway

                float y = TerrainLodGenerator.SampleCarvedTerrainY(
                    spline, package.DemGrid, originAltMeters, lm.X, lm.Z, visualVerticalScale);
                Vector3 basePos = new Vector3(lm.X, y, lm.Z);
                float yaw = ((lm.X * 17.3f + lm.Z * 31.7f) % 360f);

                switch (lm.Kind)
                {
                    case OsmLandmarkKind.Fountain:
                        // Stone stepped rim + central column + sparkling water basin
                        stoneAcc.AddBox(basePos + Vector3.up * 0.25f, 4.4f, 0.50f, 4.4f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 0.55f, 3.9f, 0.45f, 3.9f, yaw + 45f);
                        stoneAcc.AddBox(basePos + Vector3.up * 1.45f, 0.85f, 1.90f, 0.85f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 2.40f, 1.70f, 0.24f, 1.70f, yaw);
                        waterAcc.AddBox(basePos + Vector3.up * 0.72f, 3.4f, 0.14f, 3.4f, yaw);
                        break;

                    case OsmLandmarkKind.Monument:
                        // Classic limestone memorial plinth + tapered obelisk + golden pyramid cap
                        stoneAcc.AddBox(basePos + Vector3.up * 0.35f, 3.6f, 0.70f, 3.6f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 1.35f, 2.2f, 1.40f, 2.2f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 4.55f, 1.10f, 5.20f, 1.10f, yaw);
                        accentAcc.AddPyramid(basePos + Vector3.up * 7.15f, 1.15f, 1.35f, yaw);
                        break;

                    case OsmLandmarkKind.CafeTerrace:
                        // Pair of cozy Parisian sidewalk café tables + tilted sun parasols
                        for (int t = -1; t <= 1; t += 2)
                        {
                            Vector3 tp = basePos + new Vector3(t * 1.45f, 0f, 0f);
                            stoneAcc.AddBox(tp + Vector3.up * 0.74f, 0.95f, 0.08f, 0.95f, yaw);
                            stoneAcc.AddBox(tp + Vector3.up * 1.15f, 0.09f, 2.30f, 0.09f, yaw);
                            accentAcc.AddPyramid(tp + Vector3.up * 2.25f, 2.35f, 0.55f, yaw + t * 18f);
                        }
                        break;

                    case OsmLandmarkKind.Tower:
                        // Historic stone watchtower / belvedere
                        stoneAcc.AddBox(basePos + Vector3.up * 6.0f, 4.6f, 12.0f, 4.6f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 12.4f, 5.2f, 0.9f, 5.2f, yaw);
                        accentAcc.AddPyramid(basePos + Vector3.up * 12.85f, 4.8f, 3.8f, yaw);
                        break;

                    case OsmLandmarkKind.Viewpoint:
                        // Alpine wooden lookout platform & summit orientation board
                        stoneAcc.AddBox(basePos + Vector3.up * 0.20f, 4.2f, 0.40f, 3.2f, yaw);
                        accentAcc.AddBox(basePos + Vector3.up * 1.25f, 1.8f, 0.85f, 0.14f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 0.75f + new Vector3(-0.7f, 0f, 0f), 0.14f, 1.5f, 0.14f, yaw);
                        stoneAcc.AddBox(basePos + Vector3.up * 0.75f + new Vector3(0.7f, 0f, 0f), 0.14f, 1.5f, 0.14f, yaw);
                        break;
                }
            }

            EmitBatch(results, "Velo_Landmarks_Stone", AssetId.Road_Bridge, stoneAcc);
            EmitBatch(results, "Velo_Landmarks_Accent", AssetId.Arch_KOM, accentAcc);
            EmitBatch(results, "Velo_Landmarks_Water", AssetId.Env_Water_Surface, waterAcc);
            return results;
        }

        private static void EmitBatch(List<GeneratedLandmarkBatch> list, string name, AssetId matId, MeshAcc acc)
        {
            Mesh m = acc.ToMesh(name);
            if (m == null) return;
            list.Add(new GeneratedLandmarkBatch
            {
                Name = name,
                MaterialAssetId = matId,
                Mesh = m,
                WorldBounds = m.bounds
            });
        }
    }
}
