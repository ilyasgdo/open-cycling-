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
    public sealed class GeneratedBridgeBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Generates authentic 3D bridge architecture along `RoadSpline3D` wherever OSM/MVT tags `brunnel=bridge`
    /// OR wherever the cycling route crosses over a real `OsmWaterway` river/canal:
    /// - Batch 1 (`AssetId.Road_Bridge`): stone/concrete parapet walls (+0.92 m), deck girder slab (-0.65 m),
    ///   and vertical concrete/stone bridge piers extending -9.0 m into the riverbed/valley floor.
    /// - Batch 2 (`AssetId.Env_Guardrail`): metallic upper handrail bar (+1.18 m) &amp; stanchion posts every 3 m.
    /// Strictly decoupled (references only AssetId) and batched into &lt;= 2 draw calls.
    /// </summary>
    public static class BridgeMeshBuilder
    {
        private const float ParapetHeightMeters = 0.90f;
        private const float ParapetThicknessMeters = 0.34f;
        private const float DeckSlabDepthMeters = 0.65f;
        private const float PierSpacingMeters = 16.0f;
        private const float PierDepthMeters = 9.5f;
        private const float HandrailHeightMeters = 1.16f;
        private const float WaterwayApproachMarginMeters = 14.0f;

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

                // +Y top
                AddQuad(center - hx + hy - hz, center - hx + hy + hz, center + hx + hy + hz, center + hx + hy - hz, up);
                // -Y bottom
                AddQuad(center - hx - hy + hz, center - hx - hy - hz, center + hx - hy - hz, center + hx - hy + hz, -up);
                // +X right
                AddQuad(center + hx - hy - hz, center + hx + hy - hz, center + hx + hy + hz, center + hx - hy + hz, right);
                // -X left
                AddQuad(center - hx - hy + hz, center - hx + hy + hz, center - hx + hy - hz, center - hx - hy - hz, -right);
                // +Z front
                AddQuad(center + hx - hy + hz, center + hx + hy + hz, center - hx + hy + hz, center - hx - hy + hz, forward);
                // -Z back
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

        public static bool[] ComputeBridgeSampleMask(RoutePackage package, RoadSpline3D spline)
        {
            int count = spline != null ? spline.SampleCount : 0;
            bool[] mask = new bool[count];
            if (count < 2) return mask;

            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;

            // 1. Mark every sample tagged `brunnel=bridge` from MVT/OSM
            for (int i = 0; i < count; i++)
            {
                if (samples[i].IsBridge != 0)
                {
                    mask[i] = true;
                }
            }

            // 2. Also detect real river/canal crossings so every road over a river gets a true 3D bridge!
            if (package != null && package.Waterways != null && package.Waterways.Count > 0)
            {
                for (int w = 0; w < package.Waterways.Count; w++)
                {
                    OsmWaterway ww = package.Waterways[w];
                    if (ww == null || ww.EnuPoints == null || ww.EnuPoints.Count < 2) continue;

                    float halfRiver = math.clamp(ww.WidthMeters * 0.5f, 2.5f, 45.0f);
                    float detectRadius = halfRiver + 5.5f;
                    float detectSq = detectRadius * detectRadius;

                    for (int p = 0; p < ww.EnuPoints.Count - 1; p++)
                    {
                        float2 a = new float2(ww.EnuPoints[p].X, ww.EnuPoints[p].Z);
                        float2 b = new float2(ww.EnuPoints[p + 1].X, ww.EnuPoints[p + 1].Z);
                        float2 minB = math.min(a, b) - detectRadius;
                        float2 maxB = math.max(a, b) + detectRadius;

                        for (int i = 0; i < count; i++)
                        {
                            if (mask[i]) continue;
                            float3 sp = samples[i].Position;
                            if (sp.x < minB.x || sp.x > maxB.x || sp.z < minB.y || sp.z > maxB.y) continue;

                            if (DistSqPointToSegment(new float2(sp.x, sp.z), a, b) <= detectSq)
                            {
                                mask[i] = true;
                            }
                        }
                    }
                }
            }

            // Expand each detected crossing by +/- WaterwayApproachMarginMeters (~7 samples) so bridges have full abutments
            double spacing = count > 1 && spline.TrackLengthMeters > 0.1
                ? spline.TrackLengthMeters / (count - 1)
                : RoadSpline3D.DefaultSampleStepMeters;
            int expandSamples = Math.Max(2, (int)Math.Round(WaterwayApproachMarginMeters / Math.Max(0.5, spacing)));
            bool[] expanded = new bool[count];
            for (int i = 0; i < count; i++)
            {
                if (!mask[i]) continue;
                int s0 = Math.Max(0, i - expandSamples);
                int s1 = Math.Min(count - 1, i + expandSamples);
                for (int k = s0; k <= s1; k++) expanded[k] = true;
            }
            return expanded;
        }

        public static List<GeneratedBridgeBatch> BuildAll(RoutePackage package, RoadSpline3D spline)
        {
            List<GeneratedBridgeBatch> results = new List<GeneratedBridgeBatch>(2);
            if (spline == null || spline.SampleCount < 2) return results;

            bool[] bridgeMask = ComputeBridgeSampleMask(package, spline);
            int count = spline.SampleCount;
            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;

            MeshAcc stoneAcc = new MeshAcc();
            MeshAcc railAcc = new MeshAcc();

            int i = 0;
            while (i < count - 1)
            {
                if (!bridgeMask[i])
                {
                    i++;
                    continue;
                }

                int start = i;
                while (i < count && bridgeMask[i]) i++;
                int end = i - 1;
                if (end - start < 2) continue;

                EmitBridgeSpan(samples, start, end, stoneAcc, railAcc);
            }

            Mesh stoneMesh = stoneAcc.ToMesh("Velo_3D_Bridges_Structure");
            if (stoneMesh != null)
            {
                results.Add(new GeneratedBridgeBatch
                {
                    Name = "Velo_3D_Bridges_Structure",
                    MaterialAssetId = AssetId.Road_Bridge,
                    Mesh = stoneMesh,
                    WorldBounds = stoneMesh.bounds
                });
            }

            Mesh railMesh = railAcc.ToMesh("Velo_3D_Bridges_Railings");
            if (railMesh != null)
            {
                results.Add(new GeneratedBridgeBatch
                {
                    Name = "Velo_3D_Bridges_Railings",
                    MaterialAssetId = AssetId.Env_Guardrail,
                    Mesh = railMesh,
                    WorldBounds = railMesh.bounds
                });
            }

            return results;
        }

        private static void EmitBridgeSpan(
            NativeArray<SplineSamplePoint>.ReadOnly samples,
            int startIdx,
            int endIdx,
            MeshAcc stoneAcc,
            MeshAcc railAcc)
        {
            double spanStartS = samples[startIdx].S;
            double nextPierS = spanStartS + 6.0;
            double nextPostS = spanStartS;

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
                float halfW = (s0.RoadWidthMeters + s1.RoadWidthMeters) * 0.25f;
                float parapetOffset = halfW + 0.45f;

                // 1. Underside reinforced deck slab (gives bridge real architectural depth)
                stoneAcc.AddBox(
                    mid - up * (DeckSlabDepthMeters * 0.5f + 0.04f),
                    right, up, fwd,
                    (parapetOffset + ParapetThicknessMeters) * 2.0f,
                    DeckSlabDepthMeters,
                    segLen + 0.12f);

                // 2. Left & Right stone/concrete parapet walls + top metallic handrails
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 wallCenter = mid + right * (side * parapetOffset) + up * (ParapetHeightMeters * 0.5f - 0.10f);
                    stoneAcc.AddBox(wallCenter, right, up, fwd, ParapetThicknessMeters, ParapetHeightMeters, segLen + 0.12f);

                    Vector3 railCenter = mid + right * (side * parapetOffset) + up * HandrailHeightMeters;
                    railAcc.AddBox(railCenter, right, up, fwd, 0.09f, 0.08f, segLen + 0.12f);
                }

                // 3. Stanchion posts connecting parapet to upper handrail every 3.0 m
                if (s0.S >= nextPostS)
                {
                    nextPostS = s0.S + 3.0;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 postCenter = p0 + right * (side * parapetOffset) + up * (ParapetHeightMeters + 0.12f);
                        railAcc.AddBox(postCenter, right, up, fwd, 0.07f, 0.34f, 0.07f);
                    }
                }

                // 4. Heavy concrete/stone bridge piers every 16 m extending deep into riverbed/valley
                if (s0.S >= nextPierS && k > startIdx + 1 && k < endIdx - 1)
                {
                    nextPierS = s0.S + PierSpacingMeters;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 pierCenter = p0 + right * (side * (halfW - 0.35f)) - up * (DeckSlabDepthMeters + PierDepthMeters * 0.5f);
                        stoneAcc.AddBox(pierCenter, right, up, fwd, 0.95f, PierDepthMeters, 1.35f);
                    }
                    // Cross-beam pier cap connecting left and right pillars
                    Vector3 capCenter = p0 - up * (DeckSlabDepthMeters + 0.45f);
                    stoneAcc.AddBox(capCenter, right, up, fwd, (halfW + 0.4f) * 2.0f, 0.85f, 1.45f);
                }
            }
        }

        private static float DistSqPointToSegment(float2 p, float2 a, float2 b)
        {
            float2 ab = b - a;
            float lenSq = math.lengthsq(ab);
            if (lenSq < 1e-6f) return math.distancesq(p, a);
            float t = math.clamp(math.dot(p - a, ab) / lenSq, 0f, 1f);
            return math.distancesq(p, a + ab * t);
        }
    }
}
