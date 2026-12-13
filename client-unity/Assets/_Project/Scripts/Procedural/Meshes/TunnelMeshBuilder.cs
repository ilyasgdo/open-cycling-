using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedTunnelBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Generates authentic 3D vaulted concrete tunnels along `RoadSpline3D` wherever OSM/MVT tags `brunnel=tunnel`:
    /// - Batch 1 (`AssetId.Road_Tunnel`): dark concrete arch shell, side walls &amp; reinforced tunnel entrance/exit portals.
    /// - Batch 2 (`AssetId.Env_Guardrail`): bright overhead LED light strips spaced every 14 m inside the vault.
    /// Batched into &lt;= 2 draw calls with strict AssetId decoupling.
    /// </summary>
    public static class TunnelMeshBuilder
    {
        private const float TunnelWallHeightMeters = 3.2f;
        private const float TunnelVaultHeightMeters = 5.4f;
        private const float TunnelWallThicknessMeters = 0.65f;
        private const float LightStripSpacingMeters = 14.0f;

        private sealed class MeshAcc
        {
            public readonly List<Vector3> Verts = new List<Vector3>(1024);
            public readonly List<Vector3> Norms = new List<Vector3>(1024);
            public readonly List<Vector2> Uvs = new List<Vector2>(1024);
            public readonly List<int> Tris = new List<int>(2048);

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

        public static List<GeneratedTunnelBatch> BuildAll(RoadSpline3D spline)
        {
            List<GeneratedTunnelBatch> results = new List<GeneratedTunnelBatch>(2);
            if (spline == null || spline.SampleCount < 3) return results;

            int count = spline.SampleCount;
            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;

            MeshAcc shellAcc = new MeshAcc();
            MeshAcc lightsAcc = new MeshAcc();

            int i = 0;
            while (i < count - 1)
            {
                if (samples[i].IsTunnel == 0)
                {
                    i++;
                    continue;
                }
                int start = i;
                while (i < count && samples[i].IsTunnel != 0) i++;
                int end = i - 1;
                if (end - start < 2) continue;

                EmitTunnelSpan(samples, start, end, shellAcc, lightsAcc);
            }

            Mesh shellMesh = shellAcc.ToMesh("Velo_3D_Tunnels_Vault");
            if (shellMesh != null)
            {
                results.Add(new GeneratedTunnelBatch
                {
                    Name = "Velo_3D_Tunnels_Vault",
                    MaterialAssetId = AssetId.Road_Tunnel,
                    Mesh = shellMesh,
                    WorldBounds = shellMesh.bounds
                });
            }

            Mesh lightsMesh = lightsAcc.ToMesh("Velo_3D_Tunnels_OverheadLights");
            if (lightsMesh != null)
            {
                results.Add(new GeneratedTunnelBatch
                {
                    Name = "Velo_3D_Tunnels_OverheadLights",
                    MaterialAssetId = AssetId.Env_Guardrail,
                    Mesh = lightsMesh,
                    WorldBounds = lightsMesh.bounds
                });
            }

            return results;
        }

        private static void EmitTunnelSpan(
            NativeArray<SplineSamplePoint>.ReadOnly samples,
            int startIdx,
            int endIdx,
            MeshAcc shellAcc,
            MeshAcc lightsAcc)
        {
            double nextLightS = samples[startIdx].S + 4.0;

            for (int k = startIdx; k < endIdx; k++)
            {
                SplineSamplePoint s0 = samples[k];
                SplineSamplePoint s1 = samples[k + 1];

                Vector3 p0 = s0.Position;
                Vector3 p1 = s1.Position;
                Vector3 seg = p1 - p0;
                float segLen = seg.magnitude;
                if (segLen < 0.1f) continue;

                Vector3 fwd = seg / segLen;
                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, fwd).normalized;
                if (right.sqrMagnitude < 0.1f) right = Vector3.right;

                Vector3 mid = (p0 + p1) * 0.5f;
                float halfW = (s0.RoadWidthMeters + s1.RoadWidthMeters) * 0.25f + 0.90f;

                // Left & right thick concrete tunnel walls
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 wallC = mid + right * (side * (halfW + TunnelWallThicknessMeters * 0.5f)) + up * (TunnelWallHeightMeters * 0.5f);
                    shellAcc.AddBox(wallC, right, up, fwd, TunnelWallThicknessMeters, TunnelWallHeightMeters + 0.4f, segLen + 0.15f);

                    // Angled upper haunch transitioning into tunnel ceiling vault
                    Vector3 haunchC = mid + right * (side * (halfW * 0.68f)) + up * (TunnelWallHeightMeters + 1.05f);
                    Vector3 haunchUp = (up - right * (side * 0.55f)).normalized;
                    Vector3 haunchRight = Vector3.Cross(haunchUp, fwd).normalized;
                    shellAcc.AddBox(haunchC, haunchRight, haunchUp, fwd, halfW * 0.85f, 0.55f, segLen + 0.15f);
                }

                // Overhead concrete crown ceiling
                Vector3 roofC = mid + up * TunnelVaultHeightMeters;
                shellAcc.AddBox(roofC, right, up, fwd, halfW * 1.15f, 0.55f, segLen + 0.15f);

                // Heavy entrance & exit architectural portal fascia
                if (k == startIdx || k == endIdx - 1)
                {
                    Vector3 portalPos = k == startIdx ? p0 : p1;
                    shellAcc.AddBox(portalPos + up * (TunnelVaultHeightMeters + 0.65f), right, up, fwd, (halfW + 1.4f) * 2.0f, 1.35f, 1.15f);
                }

                // Bright overhead LED strip fixtures along tunnel ceiling
                if (s0.S >= nextLightS)
                {
                    nextLightS = s0.S + LightStripSpacingMeters;
                    lightsAcc.AddBox(mid + up * (TunnelVaultHeightMeters - 0.34f), right, up, fwd, 0.45f, 0.12f, 2.6f);
                }
            }
        }
    }
}
