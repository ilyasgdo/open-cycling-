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
    public sealed class GeneratedSignageBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Generates authentic Tour-de-France 3D roadside race signage &amp; barriers in &lt;= 3 batched draw calls:
    /// 1. **Flamme Rouge (`1 000 m` from finish)**: iconic crimson overhead arch &amp; red kilometer marker posts
    ///    (`Arch_KOM` crimson material).
    /// 2. **Finish-line &amp; Sprint/KOM Race Barriers (`barrières Tour de France`)**: crisp white/metallic
    ///    crowded barriers lining the final 160 m and 30 m around each segment arch (`Env_Guardrail`).
    /// 3. **Distance &amp; Steep Climb Category Signposts** (`5 KM`, `3 KM`, `500 M` &amp; `>= 6%` ramp warning signs)
    ///    mounted on roadside metallic poles (`Arch_StartFinish` yellow/amber panels + `Road_Tunnel` dark posts).
    /// Strictly decoupled (references only AssetId).
    /// </summary>
    public static class RoadSignageMeshBuilder
    {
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

        public static List<GeneratedSignageBatch> BuildAll(RoutePackage package, RoadSpline3D spline)
        {
            List<GeneratedSignageBatch> results = new List<GeneratedSignageBatch>(3);
            if (spline == null || spline.SampleCount < 4) return results;

            double totalLen = spline.TrackLengthMeters;
            MeshAcc crimsonAcc = new MeshAcc(); // Flamme Rouge arch + climb red banners
            MeshAcc barrierAcc = new MeshAcc(); // White/steel Tour-de-France roadside barriers & poles
            MeshAcc yellowAcc = new MeshAcc();  // Distance countdown boards & climb warning panels

            // 1. Flamme Rouge (1 000 m before finish) — iconic crimson arch + red triangular pennant
            if (totalLen >= 1350.0)
            {
                double flammeS = totalLen - 1000.0;
                EmitFlammeRougeArch(spline, flammeS, crimsonAcc, barrierAcc);
            }

            // 2. Distance countdown boards (5 km, 3 km, 2 km, 500 m, 200 m before finish)
            double[] countdownMeters = { 5000.0, 3000.0, 2000.0, 500.0, 200.0 };
            for (int c = 0; c < countdownMeters.Length; c++)
            {
                double targetS = totalLen - countdownMeters[c];
                if (targetS > 120.0 && targetS < totalLen - 40.0)
                {
                    EmitRoadsideSignBoard(spline, targetS, isRightSide: (c % 2 == 0), isRedUrgent: countdownMeters[c] <= 500.0,
                        yellowAcc, crimsonAcc, barrierAcc);
                }
            }

            // 3. Steep Climb Category Warning Signs before sustained ramps >= 6%
            NativeArray<SplineSamplePoint>.ReadOnly samples = spline.Samples;
            int count = spline.SampleCount;
            double lastClimbSignS = -500.0;
            for (int i = 2; i < count - 2; i++)
            {
                SplineSamplePoint sp = samples[i];
                if (sp.IsTunnel != 0) continue;
                if (sp.Grade >= 0.06f && sp.S - lastClimbSignS >= 750.0)
                {
                    // Confirm sustained ramp over next 2 samples
                    if (samples[i + 1].Grade >= 0.055f)
                    {
                        EmitClimbCategorySign(spline, Math.Max(30.0, sp.S - 25.0), yellowAcc, crimsonAcc, barrierAcc);
                        lastClimbSignS = sp.S;
                    }
                }
            }

            // 4. Tour-de-France Finish Line Chute Barriers (final 160 m on both sides!)
            double finishBarrierStart = Math.Max(40.0, totalLen - 160.0);
            double finishBarrierEnd = Math.Max(finishBarrierStart + 8.0, totalLen - 4.0);
            EmitRaceBarrierRun(spline, finishBarrierStart, finishBarrierEnd, barrierAcc, yellowAcc);

            // 5. Start Line Chute Barriers (first 60 m so departure feels like a real race!)
            if (totalLen > 120.0)
            {
                EmitRaceBarrierRun(spline, 6.0, 58.0, barrierAcc, yellowAcc);
            }

            // 6. Intermediate Sprint / Town cheering barrier pockets along longer routes (>= 2.5 km)
            if (totalLen >= 2500.0)
            {
                double sprintS = totalLen * 0.35;
                EmitRaceBarrierRun(spline, sprintS - 24.0, sprintS + 8.0, barrierAcc, crimsonAcc);
                double komS = totalLen * 0.70;
                EmitRaceBarrierRun(spline, komS - 24.0, komS + 8.0, barrierAcc, crimsonAcc);
            }

            Mesh crimsonMesh = crimsonAcc.ToMesh("Velo_3D_Signage_FlammeRouge");
            if (crimsonMesh != null)
            {
                results.Add(new GeneratedSignageBatch
                {
                    Name = "Velo_3D_Signage_FlammeRouge",
                    MaterialAssetId = AssetId.Arch_KOM,
                    Mesh = crimsonMesh,
                    WorldBounds = crimsonMesh.bounds
                });
            }

            Mesh barrierMesh = barrierAcc.ToMesh("Velo_3D_Signage_RaceBarriers");
            if (barrierMesh != null)
            {
                results.Add(new GeneratedSignageBatch
                {
                    Name = "Velo_3D_Signage_RaceBarriers",
                    MaterialAssetId = AssetId.Env_Guardrail,
                    Mesh = barrierMesh,
                    WorldBounds = barrierMesh.bounds
                });
            }

            Mesh yellowMesh = yellowAcc.ToMesh("Velo_3D_Signage_CourseBoards");
            if (yellowMesh != null)
            {
                results.Add(new GeneratedSignageBatch
                {
                    Name = "Velo_3D_Signage_CourseBoards",
                    MaterialAssetId = AssetId.Arch_StartFinish,
                    Mesh = yellowMesh,
                    WorldBounds = yellowMesh.bounds
                });
            }

            return results;
        }

        private static SplineSamplePoint SampleNearestAtS(RoadSpline3D spline, double s)
        {
            int idx = Mathf.Clamp((int)Math.Round(s / RoadSpline3D.DefaultSampleStepMeters), 0, spline.SampleCount - 1);
            return spline.Samples[idx];
        }

        private static void EmitFlammeRougeArch(
            RoadSpline3D spline,
            double distanceMeters,
            MeshAcc crimsonAcc,
            MeshAcc steelAcc)
        {
            SplineSamplePoint sp = SampleNearestAtS(spline, distanceMeters);
            if (sp.IsTunnel != 0) return;

            Vector3 p = new Vector3(sp.Position.x, sp.Position.y, sp.Position.z);
            Vector3 fwd = new Vector3(sp.Forward.x, sp.Forward.y, sp.Forward.z).normalized;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, fwd).normalized;
            float halfW = Mathf.Max(2.8f, sp.RoadWidthMeters * 0.5f) + 0.85f;
            float archHeight = 5.4f;

            // Left & right inflatable crimson pillars
            crimsonAcc.AddBox(p - right * halfW + up * (archHeight * 0.5f), right, up, fwd, 0.72f, archHeight, 0.72f);
            crimsonAcc.AddBox(p + right * halfW + up * (archHeight * 0.5f), right, up, fwd, 0.72f, archHeight, 0.72f);

            // Overhead crimson banner truss + central Flamme Rouge triangle badge
            float span = halfW * 2f + 0.72f;
            crimsonAcc.AddBox(p + up * (archHeight + 0.35f), right, up, fwd, span, 0.95f, 0.58f);
            // Iconic red kilometer pennant hanging below center
            crimsonAcc.AddBox(p + up * (archHeight - 0.55f), right, up, fwd, 1.35f, 0.85f, 0.22f);

            // White/steel stabilizer feet & trim bars
            steelAcc.AddBox(p - right * halfW + up * 0.12f, right, up, fwd, 1.15f, 0.24f, 1.15f);
            steelAcc.AddBox(p + right * halfW + up * 0.12f, right, up, fwd, 1.15f, 0.24f, 1.15f);
            steelAcc.AddBox(p + up * (archHeight + 0.88f), right, up, fwd, span + 0.2f, 0.12f, 0.64f);
        }

        private static void EmitRoadsideSignBoard(
            RoadSpline3D spline,
            double distanceMeters,
            bool isRightSide,
            bool isRedUrgent,
            MeshAcc yellowAcc,
            MeshAcc crimsonAcc,
            MeshAcc steelAcc)
        {
            SplineSamplePoint sp = SampleNearestAtS(spline, distanceMeters);
            if (sp.IsTunnel != 0) return;

            Vector3 p = new Vector3(sp.Position.x, sp.Position.y, sp.Position.z);
            Vector3 fwd = new Vector3(sp.Forward.x, 0f, sp.Forward.z).normalized;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, fwd).normalized;

            float side = isRightSide ? 1f : -1f;
            float offset = Mathf.Max(2.8f, sp.RoadWidthMeters * 0.5f) + 1.35f;
            Vector3 basePos = p + right * (side * offset);

            // Twin metallic mounting poles
            steelAcc.AddBox(basePos - right * 0.45f + up * 1.15f, right, up, fwd, 0.08f, 2.3f, 0.08f);
            steelAcc.AddBox(basePos + right * 0.45f + up * 1.15f, right, up, fwd, 0.08f, 2.3f, 0.08f);

            // High-visibility race countdown board facing approaching riders
            MeshAcc boardAcc = isRedUrgent ? crimsonAcc : yellowAcc;
            boardAcc.AddBox(basePos + up * 2.15f, right, up, fwd, 1.45f, 0.78f, 0.10f);
            // Crisp white backing frame
            steelAcc.AddBox(basePos + up * 2.15f + fwd * 0.06f, right, up, fwd, 1.54f, 0.86f, 0.04f);
        }

        private static void EmitClimbCategorySign(
            RoadSpline3D spline,
            double distanceMeters,
            MeshAcc yellowAcc,
            MeshAcc crimsonAcc,
            MeshAcc steelAcc)
        {
            SplineSamplePoint sp = SampleNearestAtS(spline, distanceMeters);
            if (sp.IsTunnel != 0) return;

            Vector3 p = new Vector3(sp.Position.x, sp.Position.y, sp.Position.z);
            Vector3 fwd = new Vector3(sp.Forward.x, 0f, sp.Forward.z).normalized;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, fwd).normalized;

            float offset = Mathf.Max(2.8f, sp.RoadWidthMeters * 0.5f) + 1.45f;
            Vector3 basePos = p + right * offset;

            // Pole
            steelAcc.AddBox(basePos + up * 1.35f, right, up, fwd, 0.09f, 2.7f, 0.09f);
            // Yellow climb info rectangle + crimson KOM crown topper
            yellowAcc.AddBox(basePos + up * 2.25f, right, up, fwd, 1.10f, 0.85f, 0.09f);
            crimsonAcc.AddBox(basePos + up * 2.86f, right, up, fwd, 0.92f, 0.34f, 0.10f);
        }

        private static void EmitRaceBarrierRun(
            RoadSpline3D spline,
            double startS,
            double endS,
            MeshAcc barrierAcc,
            MeshAcc sponsorBannerAcc)
        {
            const double panelLength = 3.2;
            int idx = 0;
            for (double s = startS; s <= endS; s += panelLength)
            {
                SplineSamplePoint sp = SampleNearestAtS(spline, s);
                if (sp.IsTunnel != 0) continue;

                Vector3 p = new Vector3(sp.Position.x, sp.Position.y, sp.Position.z);
                Vector3 fwd = new Vector3(sp.Forward.x, sp.Forward.y, sp.Forward.z).normalized;
                if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, fwd).normalized;
                float halfW = Mathf.Max(2.6f, sp.RoadWidthMeters * 0.5f) + 0.55f;

                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 bPos = p + right * (side * halfW);
                    // Metallic barrier rail + legs
                    barrierAcc.AddBox(bPos + up * 0.98f, right, up, fwd, 0.07f, 0.07f, (float)panelLength - 0.08f);
                    barrierAcc.AddBox(bPos + up * 0.10f, right, up, fwd, 0.42f, 0.08f, 0.08f);
                    barrierAcc.AddBox(bPos + up * 0.52f - fwd * ((float)panelLength * 0.46f), right, up, fwd, 0.07f, 0.96f, 0.07f);

                    // Alternating Tour-de-France sponsor advertising skirts clipped to barriers!
                    if (((idx + (side > 0 ? 1 : 0)) & 1) == 0)
                    {
                        sponsorBannerAcc.AddBox(bPos + up * 0.56f, right, up, fwd, 0.09f, 0.72f, (float)panelLength - 0.18f);
                    }
                    else
                    {
                        barrierAcc.AddBox(bPos + up * 0.56f, right, up, fwd, 0.08f, 0.68f, (float)panelLength - 0.18f);
                    }
                }
                idx++;
            }
        }
    }
}
