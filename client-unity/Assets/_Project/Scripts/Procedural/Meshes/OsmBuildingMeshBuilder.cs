using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Meshes
{
    public sealed class GeneratedBuildingBatch
    {
        public string Name;
        public AssetId MaterialAssetId;
        public int SubMaterialIndex;
        public bool IsRoofBatch;
        public Mesh Mesh;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Extrudes exact OpenStreetMap building footprints (real GPS polygon + real OSM height/colour)
    /// into grounded AAA architectural 3D meshes with:
    /// - Metric wall UVs (for VELO/URP/ArchitecturalFacade: multi-story reflective windows, shutters, front doors, stone plinth &amp; AO)
    /// - Per-building realistic architectural color palette + real OSM `colour` support via vertex colors
    /// - Overhanging 2-slope gabled roofs + gable triangles + chimneys on rectangular rural houses
    /// - Overhanging hipped roofs on 5-6 sided rural houses &amp; ear-clipped flat roofs + rooftop parapets on urban/L-shaped buildings
    /// - Option B Hybrid Mode: when user drops custom 3D house models into CustomModels/Buildings_Rural/,
    ///   matches simple detached rural footprints to exact oriented &amp; scaled Matrix4x4 transforms for GPU instancing!
    /// </summary>
    public static class OsmBuildingMeshBuilder
    {
        private const float FoundationDepthMeters = 2.5f;
        private const float RoofOverhangMeters = 0.45f;

        private static readonly Color[] RuralFacadePalette =
        {
            new Color(0.89f, 0.85f, 0.77f, 0.0f), // Warm French cream plaster
            new Color(0.85f, 0.79f, 0.69f, 0.0f), // Limestone / pierre de taille
            new Color(0.88f, 0.77f, 0.61f, 0.0f), // Soft Provence ochre
            new Color(0.92f, 0.90f, 0.86f, 0.0f), // Crisp off-white stucco
            new Color(0.81f, 0.77f, 0.72f, 0.0f), // Warm light stone grey
            new Color(0.83f, 0.69f, 0.58f, 0.0f), // Muted warm sandstone / brick
            new Color(0.87f, 0.83f, 0.72f, 0.0f), // Butter cream
        };

        private static readonly Color[] UrbanFacadePalette =
        {
            new Color(0.86f, 0.84f, 0.79f, 1.0f), // Haussmann warm limestone
            new Color(0.79f, 0.81f, 0.84f, 1.0f), // Modern cool architectural grey
            new Color(0.88f, 0.87f, 0.85f, 1.0f), // Bright white concrete
            new Color(0.75f, 0.72f, 0.67f, 1.0f), // Travertine beige
            new Color(0.70f, 0.74f, 0.79f, 1.0f), // Contemporary slate-glass facade
            new Color(0.80f, 0.67f, 0.59f, 1.0f), // Warm urban brick
        };

        private static readonly Color[] RuralRoofPalette =
        {
            new Color(0.62f, 0.27f, 0.17f, 0.0f), // Classic terracotta clay tiles
            new Color(0.50f, 0.25f, 0.17f, 0.0f), // Aged dark terracotta
            new Color(0.42f, 0.27f, 0.20f, 0.0f), // Warm rustic brown tiles
            new Color(0.28f, 0.31f, 0.36f, 0.0f), // French blue-grey slate (ardoise)
            new Color(0.56f, 0.32f, 0.20f, 0.0f), // Sun-baked orange-red tiles
        };

        private static readonly Color[] UrbanRoofPalette =
        {
            new Color(0.36f, 0.38f, 0.41f, 1.0f), // Zinc / anthracite membrane
            new Color(0.46f, 0.45f, 0.43f, 1.0f), // Ballasted roof gravel
            new Color(0.31f, 0.34f, 0.39f, 1.0f), // Slate grey flat roof
        };

        private sealed class MeshAccumulator
        {
            public readonly List<Vector3> Verts = new List<Vector3>(2048);
            public readonly List<Vector3> Norms = new List<Vector3>(2048);
            public readonly List<Vector2> Uvs = new List<Vector2>(2048);
            public readonly List<Vector2> Uv2s = new List<Vector2>(2048);
            public readonly List<Color> Colors = new List<Color>(2048);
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
                m.SetUVs(1, Uv2s);
                m.SetColors(Colors);
                m.SetTriangles(Tris, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        public static List<GeneratedBuildingBatch> BuildAll(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            float visualVerticalScale = 1.0f,
            bool deferSimpleRuralToCustomModels = false,
            Vector3 customRuralModelSize = default,
            List<Matrix4x4> outCustomRuralTransforms = null)
        {
            List<GeneratedBuildingBatch> results = new List<GeneratedBuildingBatch>(4);
            if (package == null || package.Buildings == null || package.Buildings.Count == 0 || spline == null)
            {
                return results;
            }

            MeshAccumulator ruralWalls = new MeshAccumulator();
            MeshAccumulator ruralRoofs = new MeshAccumulator();
            MeshAccumulator urbanWalls = new MeshAccumulator();
            MeshAccumulator urbanRoofs = new MeshAccumulator();

            Vector3 refModelSize = new Vector3(
                Mathf.Max(2.0f, customRuralModelSize.x),
                Mathf.Max(2.0f, customRuralModelSize.y),
                Mathf.Max(2.0f, customRuralModelSize.z));

            for (int i = 0; i < package.Buildings.Count; i++)
            {
                OsmBuildingFootprint b = package.Buildings[i];
                if (b == null || b.EnuVertices == null || b.EnuVertices.Count < 3)
                {
                    continue;
                }

                // Only reject if the building center itself falls onto the main road carriageway
                float cDist = spline.FindNearestRoadInfo(b.CenterX, b.CenterZ, out _, out float cHalfW);
                if (cDist <= cHalfW + 0.4f)
                {
                    continue;
                }

                List<Vec2D> poly = CleanPolygon(b.EnuVertices);
                if (poly.Count < 3) continue;

                float signedArea = ComputeSignedAreaXZ(poly);
                float absArea = Mathf.Abs(signedArea);
                if (absArea < 2.0f) continue;

                if (signedArea < 0.0f)
                {
                    poly.Reverse();
                    signedArea = -signedArea;
                }

                // Option B Hybrid Mode: if user imported custom 3D house models into CustomModels/Buildings_Rural/,
                // fit simple detached Houses cleanly onto their exact OSM parcel (keep Churches, Farms, Garages & Shops extruded!)
                if (deferSimpleRuralToCustomModels
                    && outCustomRuralTransforms != null
                    && !b.IsUrban
                    && b.Category == OsmBuildingCategory.House
                    && poly.Count <= 6
                    && absArea >= 24.0f && absArea <= 220.0f
                    && TryComputeOrientedBoxTransform(poly, b.HeightMeters, spline, package.DemGrid, originAltMeters, visualVerticalScale, refModelSize, out Matrix4x4 houseTrs))
                {
                    outCustomRuralTransforms.Add(houseTrs);
                    continue;
                }

                float seed01 = ComputeDeterministicSeed01(b.CenterX, b.CenterZ, i);
                ExtrudeFootprint(
                    b,
                    poly,
                    absArea,
                    seed01,
                    spline,
                    package.DemGrid,
                    originAltMeters,
                    visualVerticalScale,
                    b.IsUrban ? urbanWalls : ruralWalls,
                    b.IsUrban ? urbanRoofs : ruralRoofs);
            }

            EmitBatch(results, "OsmBuildings_Rural_Walls", AssetId.Env_Building_Rural, 0, isRoof: false, ruralWalls);
            EmitBatch(results, "OsmBuildings_Rural_Roofs", AssetId.Env_Building_Rural, 1, isRoof: true, ruralRoofs);
            EmitBatch(results, "OsmBuildings_Urban_Walls", AssetId.Env_Building_Urban, 0, isRoof: false, urbanWalls);
            EmitBatch(results, "OsmBuildings_Urban_Roofs", AssetId.Env_Building_Urban, 2, isRoof: true, urbanRoofs);
            return results;
        }

        private static bool TryComputeOrientedBoxTransform(
            List<Vec2D> poly,
            float heightMeters,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float visualVerticalScale,
            Vector3 refModelSize,
            out Matrix4x4 trs)
        {
            trs = Matrix4x4.identity;
            int n = poly.Count;

            // Find longest edge to align the custom 3D house model cleanly with the street/parcel orientation
            float bestLenSq = 0f;
            float dirX = 1f, dirZ = 0f;
            for (int i = 0; i < n; i++)
            {
                Vec2D p0 = poly[i];
                Vec2D p1 = poly[(i + 1) % n];
                float dx = p1.X - p0.X;
                float dz = p1.Z - p0.Z;
                float lenSq = dx * dx + dz * dz;
                if (lenSq > bestLenSq)
                {
                    bestLenSq = lenSq;
                    float l = Mathf.Sqrt(lenSq);
                    dirX = dx / l;
                    dirZ = dz / l;
                }
            }
            if (bestLenSq < 4.0f) return false;

            float perpX = -dirZ;
            float perpZ = dirX;

            float minU = float.MaxValue, maxU = float.MinValue;
            float minV = float.MaxValue, maxV = float.MinValue;
            float minGroundY = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                float u = poly[i].X * dirX + poly[i].Z * dirZ;
                float v = poly[i].X * perpX + poly[i].Z * perpZ;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;

                float gy = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, poly[i].X, poly[i].Z, visualVerticalScale);
                if (gy < minGroundY) minGroundY = gy;
            }

            float obbLen = maxU - minU;
            float obbWid = maxV - minV;
            if (obbLen < 4.0f || obbWid < 3.5f) return false;
            if (obbLen / obbWid > 2.6f) return false; // Keep very elongated barns/terraces as exact extrusions

            float midU = 0.5f * (minU + maxU);
            float midV = 0.5f * (minV + maxV);
            float centerX = midU * dirX + midV * perpX;
            float centerZ = midU * dirZ + midV * perpZ;

            float targetH = math.clamp(heightMeters + 1.8f, 5.2f, 11.5f);
            float sx = math.clamp(obbLen / refModelSize.x, 0.55f, 2.2f);
            float sy = math.clamp(targetH / refModelSize.y, 0.65f, 1.8f);
            float sz = math.clamp(obbWid / refModelSize.z, 0.55f, 2.2f);

            float yawDeg = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg - 90.0f;
            Vector3 pos = new Vector3(centerX, minGroundY - 0.35f, centerZ);
            trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yawDeg, 0f), new Vector3(sx, sy, sz));
            return true;
        }

        private static void EmitBatch(
            List<GeneratedBuildingBatch> output,
            string name,
            AssetId matAssetId,
            int subMatIdx,
            bool isRoof,
            MeshAccumulator acc)
        {
            Mesh mesh = acc.ToMesh(name);
            if (mesh == null) return;
            output.Add(new GeneratedBuildingBatch
            {
                Name = name,
                MaterialAssetId = matAssetId,
                SubMaterialIndex = subMatIdx,
                IsRoofBatch = isRoof,
                Mesh = mesh,
                WorldBounds = mesh.bounds
            });
        }

        private static void ExtrudeFootprint(
            OsmBuildingFootprint b,
            List<Vec2D> poly,
            float absArea,
            float seed01,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            double originAltMeters,
            float visualVerticalScale,
            MeshAccumulator wallAcc,
            MeshAccumulator roofAcc)
        {
            int n = poly.Count;

            float minGroundY = float.MaxValue;
            float sumGroundY = 0.0f;
            float cx = 0.0f, cz = 0.0f;
            for (int i = 0; i < n; i++)
            {
                Vec2D pt = poly[i];
                cx += pt.X;
                cz += pt.Z;
                float gy = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, pt.X, pt.Z, visualVerticalScale);
                if (gy < minGroundY) minGroundY = gy;
                sumGroundY += gy;
            }
            cx /= n;
            cz /= n;
            float avgGroundY = sumGroundY / n;

            float heightM = math.clamp(b.HeightMeters, 3.0f, 140.0f);
            float baseY = minGroundY - FoundationDepthMeters;
            float eaveY = avgGroundY + heightM;

            Color wallColor = ResolveFacadeColor(b, seed01);
            Color roofColor = ResolveRoofColor(b, seed01);
            Vector2 wallMeta = new Vector2(heightM, seed01);

            // 1. Extrude exact vertical walls with true metric UVs (uv.x = edge meters, uv.y = meters above ground)
            float vBase = baseY - avgGroundY;
            float vTop = heightM;
            for (int i = 0; i < n; i++)
            {
                Vec2D p0 = poly[i];
                Vec2D p1 = poly[(i + 1) % n];
                float dx = p1.X - p0.X;
                float dz = p1.Z - p0.Z;
                float edgeLen = Mathf.Sqrt(dx * dx + dz * dz);
                if (edgeLen < 0.08f) continue;

                Vector3 normal = new Vector3(dz / edgeLen, 0.0f, -dx / edgeLen);
                EmitQuad(
                    wallAcc,
                    new Vector3(p0.X, baseY, p0.Z),
                    new Vector3(p1.X, baseY, p1.Z),
                    new Vector3(p1.X, eaveY, p1.Z),
                    new Vector3(p0.X, eaveY, p0.Z),
                    normal,
                    new Vector2(0f, vBase),
                    new Vector2(edgeLen, vBase),
                    new Vector2(edgeLen, vTop),
                    new Vector2(0f, vTop),
                    wallMeta,
                    wallColor);
            }

            // 2. Architectural Roofs:
            //    - Rectangular rural house (n == 4, convex): true overhanging 2-slope Gabled Roof + gable end walls + chimney!
            //    - 5-6 sided convex rural house: overhanging hipped pitched roof + chimney
            //    - Urban or concave L/U/T building: exact ear-clipped flat roof + crisp 0.45 m rooftop parapet!
            bool isConvex = n <= 6 && IsConvexCcw(poly);
            if (b.HasPitchedRoof && isConvex)
            {
                float approxRadius = Mathf.Sqrt(absArea / Mathf.PI);
                float peakScale = b.Category == OsmBuildingCategory.Church ? 1.85f : (b.Category == OsmBuildingCategory.Garage ? 0.65f : 1.0f);
                float peakHeight = math.clamp(approxRadius * 0.46f * peakScale, 1.0f, b.Category == OsmBuildingCategory.Church ? 9.5f : 3.8f);
                bool hasChimney = b.Category == OsmBuildingCategory.House || b.Category == OsmBuildingCategory.Farm;

                if (n == 4 && TryEmitGabledRoof(poly, eaveY, peakHeight, heightM, wallMeta, wallColor, roofColor, wallAcc, roofAcc))
                {
                    if (hasChimney) EmitChimney(cx, cz, eaveY, peakHeight, seed01, wallColor, wallAcc, roofAcc);
                    return;
                }

                // Overhanging hipped roof for 3, 5, 6-sided or nearly-square convex houses/churches
                List<Vec2D> eavePoly = OffsetConvexPolygonOutward(poly, RoofOverhangMeters);
                Vector3 apex = new Vector3(cx, eaveY + peakHeight, cz);
                for (int i = 0; i < n; i++)
                {
                    Vec2D p0 = eavePoly[i];
                    Vec2D p1 = eavePoly[(i + 1) % n];
                    Vector3 a = new Vector3(p0.X, eaveY - 0.14f, p0.Z);
                    Vector3 c = new Vector3(p1.X, eaveY - 0.14f, p1.Z);
                    Vector3 triN = Vector3.Cross(apex - a, c - a).normalized;
                    if (triN.y < 0.0f) triN = -triN;

                    float edgeLen = Vector3.Distance(a, c);
                    float slopeLen = Vector3.Distance(0.5f * (a + c), apex);
                    EmitTriangle(
                        roofAcc, a, apex, c, triN,
                        new Vector2(0f, 0f),
                        new Vector2(edgeLen * 0.5f, slopeLen),
                        new Vector2(edgeLen, 0f),
                        Vector2.zero,
                        roofColor);
                }

                if (hasChimney) EmitChimney(cx, cz, eaveY, peakHeight, seed01, wallColor, wallAcc, roofAcc);
            }
            else
            {
                // Exact 2D Ear-Clipping flat roof for arbitrary concave L/U/T-shaped buildings & urban apartments
                List<int> roofTris = TriangulateEarClippingCcw(poly);
                int baseRoofVert = roofAcc.Verts.Count;
                for (int i = 0; i < n; i++)
                {
                    Vec2D p = poly[i];
                    roofAcc.Verts.Add(new Vector3(p.X, eaveY, p.Z));
                    roofAcc.Norms.Add(Vector3.up);
                    roofAcc.Uvs.Add(new Vector2(p.X * 0.25f, p.Z * 0.25f));
                    roofAcc.Uv2s.Add(Vector2.zero);
                    roofAcc.Colors.Add(roofColor);
                }
                for (int t = 0; t + 2 < roofTris.Count; t += 3)
                {
                    roofAcc.Tris.Add(baseRoofVert + roofTris[t]);
                    roofAcc.Tris.Add(baseRoofVert + roofTris[t + 2]);
                    roofAcc.Tris.Add(baseRoofVert + roofTris[t + 1]);
                }

                // Crisp architectural parapet rim (+0.45 m) around urban/modern flat roofs
                if (b.IsUrban)
                {
                    float parapetTopY = eaveY + 0.45f;
                    Color parapetCol = new Color(wallColor.r * 0.90f, wallColor.g * 0.90f, wallColor.b * 0.90f, 1.0f);
                    for (int i = 0; i < n; i++)
                    {
                        Vec2D p0 = poly[i];
                        Vec2D p1 = poly[(i + 1) % n];
                        float dx = p1.X - p0.X;
                        float dz = p1.Z - p0.Z;
                        float edgeLen = Mathf.Sqrt(dx * dx + dz * dz);
                        if (edgeLen < 0.08f) continue;

                        Vector3 normal = new Vector3(dz / edgeLen, 0.0f, -dx / edgeLen);
                        EmitQuad(
                            roofAcc,
                            new Vector3(p0.X, eaveY, p0.Z),
                            new Vector3(p1.X, eaveY, p1.Z),
                            new Vector3(p1.X, parapetTopY, p1.Z),
                            new Vector3(p0.X, parapetTopY, p0.Z),
                            normal,
                            new Vector2(0f, 0f),
                            new Vector2(edgeLen * 0.25f, 0f),
                            new Vector2(edgeLen * 0.25f, 0.12f),
                            new Vector2(0f, 0.12f),
                            Vector2.zero,
                            parapetCol);
                    }
                }
            }
        }

        private static bool TryEmitGabledRoof(
            List<Vec2D> poly,
            float eaveY,
            float peakHeight,
            float wallHeightM,
            Vector2 wallMeta,
            Color wallColor,
            Color roofColor,
            MeshAccumulator wallAcc,
            MeshAccumulator roofAcc)
        {
            // poly has 4 CCW corners: 0 -> 1 -> 2 -> 3
            float len01 = Dist2D(poly[0], poly[1]);
            float len12 = Dist2D(poly[1], poly[2]);
            float len23 = Dist2D(poly[2], poly[3]);
            float len30 = Dist2D(poly[3], poly[0]);

            float avgA = 0.5f * (len01 + len23);
            float avgB = 0.5f * (len12 + len30);
            if (Mathf.Min(avgA, avgB) < 2.2f) return false;

            // Choose ridge along the LONGER pair of edges so gables sit on the shorter ends
            int i0, i1, i2, i3;
            if (avgA >= avgB)
            {
                // Long edges are (0->1) and (2->3); gable ends are (1->2) and (3->0)
                i0 = 0; i1 = 1; i2 = 2; i3 = 3;
            }
            else
            {
                // Long edges are (1->2) and (3->0); gable ends are (2->3) and (0->1)
                i0 = 1; i1 = 2; i2 = 3; i3 = 0;
            }

            Vector3 c0 = new Vector3(poly[i0].X, eaveY, poly[i0].Z);
            Vector3 c1 = new Vector3(poly[i1].X, eaveY, poly[i1].Z);
            Vector3 c2 = new Vector3(poly[i2].X, eaveY, poly[i2].Z);
            Vector3 c3 = new Vector3(poly[i3].X, eaveY, poly[i3].Z);

            // Ridge endpoints centered above gable ends (3->0) and (1->2)
            Vector3 ridgeA = 0.5f * (c3 + c0) + new Vector3(0f, peakHeight, 0f);
            Vector3 ridgeB = 0.5f * (c1 + c2) + new Vector3(0f, peakHeight, 0f);

            // 1. Emit triangular masonry gable end walls closing the roof cleanly
            Vector3 gNormA = Vector3.Cross(ridgeA - c3, c0 - c3).normalized;
            if (Vector3.Dot(gNormA, (c3 + c0) * 0.5f - (c1 + c2) * 0.5f) < 0f) gNormA = -gNormA;
            EmitTriangle(
                wallAcc, c3, ridgeA, c0, gNormA,
                new Vector2(0f, wallHeightM),
                new Vector2(DistXZ(c3, c0) * 0.5f, wallHeightM + peakHeight),
                new Vector2(DistXZ(c3, c0), wallHeightM),
                new Vector2(wallHeightM + peakHeight, wallMeta.y),
                wallColor);

            Vector3 gNormB = Vector3.Cross(ridgeB - c1, c2 - c1).normalized;
            if (Vector3.Dot(gNormB, (c1 + c2) * 0.5f - (c3 + c0) * 0.5f) < 0f) gNormB = -gNormB;
            EmitTriangle(
                wallAcc, c1, ridgeB, c2, gNormB,
                new Vector2(0f, wallHeightM),
                new Vector2(DistXZ(c1, c2) * 0.5f, wallHeightM + peakHeight),
                new Vector2(DistXZ(c1, c2), wallHeightM),
                new Vector2(wallHeightM + peakHeight, wallMeta.y),
                wallColor);

            // 2. Extend eaves & ridge slightly outward (+0.45 m overhang) for realistic European roof eaves
            Vector3 ridgeDir = (ridgeB - ridgeA).normalized;
            Vector3 rAExt = ridgeA - ridgeDir * (RoofOverhangMeters * 0.7f);
            Vector3 rBExt = ridgeB + ridgeDir * (RoofOverhangMeters * 0.7f);

            Vector3 out01 = Vector3.Cross(Vector3.up, (c1 - c0).normalized); // Outward from edge 0->1
            if (Vector3.Dot(out01, (c0 + c1) * 0.5f - (c2 + c3) * 0.5f) < 0f) out01 = -out01;
            Vector3 out23 = -out01;

            Vector3 e0 = c0 + out01 * RoofOverhangMeters - ridgeDir * (RoofOverhangMeters * 0.7f) - new Vector3(0f, 0.16f, 0f);
            Vector3 e1 = c1 + out01 * RoofOverhangMeters + ridgeDir * (RoofOverhangMeters * 0.7f) - new Vector3(0f, 0.16f, 0f);
            Vector3 e2 = c2 + out23 * RoofOverhangMeters + ridgeDir * (RoofOverhangMeters * 0.7f) - new Vector3(0f, 0.16f, 0f);
            Vector3 e3 = c3 + out23 * RoofOverhangMeters - ridgeDir * (RoofOverhangMeters * 0.7f) - new Vector3(0f, 0.16f, 0f);

            float slopeLen1 = Vector3.Distance(0.5f * (e0 + e1), 0.5f * (rAExt + rBExt));
            float runLen1 = Vector3.Distance(e0, e1);
            Vector3 nSlope1 = Vector3.Cross(rAExt - e0, e1 - e0).normalized;
            if (nSlope1.y < 0f) nSlope1 = -nSlope1;
            EmitQuad(
                roofAcc, e0, e1, rBExt, rAExt, nSlope1,
                new Vector2(0f, 0f),
                new Vector2(runLen1, 0f),
                new Vector2(runLen1, slopeLen1),
                new Vector2(0f, slopeLen1),
                Vector2.zero,
                roofColor);

            float slopeLen2 = Vector3.Distance(0.5f * (e2 + e3), 0.5f * (rAExt + rBExt));
            float runLen2 = Vector3.Distance(e2, e3);
            Vector3 nSlope2 = Vector3.Cross(rBExt - e2, e3 - e2).normalized;
            if (nSlope2.y < 0f) nSlope2 = -nSlope2;
            EmitQuad(
                roofAcc, e2, e3, rAExt, rBExt, nSlope2,
                new Vector2(0f, 0f),
                new Vector2(runLen2, 0f),
                new Vector2(runLen2, slopeLen2),
                new Vector2(0f, slopeLen2),
                Vector2.zero,
                roofColor);

            return true;
        }

        private static void EmitChimney(
            float cx,
            float cz,
            float eaveY,
            float peakHeight,
            float seed01,
            Color wallColor,
            MeshAccumulator wallAcc,
            MeshAccumulator roofAcc)
        {
            if (seed01 < 0.25f) return; // ~75% of village houses have a realistic brick/stone chimney
            float offX = (seed01 - 0.5f) * 1.4f;
            float offZ = (Mathf.Repeat(seed01 * 7.3f, 1.0f) - 0.5f) * 1.4f;
            float x = cx + offX;
            float z = cz + offZ;
            float hw = 0.34f;
            float y0 = eaveY + peakHeight * 0.45f;
            float y1 = eaveY + peakHeight + 0.72f;
            Color brickCol = new Color(
                Mathf.Lerp(wallColor.r * 0.78f, 0.58f, 0.45f),
                Mathf.Lerp(wallColor.g * 0.74f, 0.34f, 0.45f),
                Mathf.Lerp(wallColor.b * 0.72f, 0.26f, 0.45f),
                0.0f);
            Color capCol = new Color(0.28f, 0.28f, 0.30f, 1.0f);

            Vector3 p00 = new Vector3(x - hw, y0, z - hw);
            Vector3 p10 = new Vector3(x + hw, y0, z - hw);
            Vector3 p11 = new Vector3(x + hw, y0, z + hw);
            Vector3 p01 = new Vector3(x - hw, y0, z + hw);

            Vector3 q00 = new Vector3(x - hw, y1, z - hw);
            Vector3 q10 = new Vector3(x + hw, y1, z - hw);
            Vector3 q11 = new Vector3(x + hw, y1, z + hw);
            Vector3 q01 = new Vector3(x - hw, y1, z + hw);

            // Emit into roofAcc (so chimney never accidentally gets window cutouts from wall shader!)
            EmitQuad(roofAcc, p00, p10, q10, q00, Vector3.back, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, brickCol);
            EmitQuad(roofAcc, p10, p11, q11, q10, Vector3.right, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, brickCol);
            EmitQuad(roofAcc, p11, p01, q01, q11, Vector3.forward, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, brickCol);
            EmitQuad(roofAcc, p01, p00, q00, q01, Vector3.left, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, brickCol);
            EmitQuad(roofAcc, q00, q10, q11, q01, Vector3.up, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Vector2.zero, capCol);
        }

        private static List<Vec2D> OffsetConvexPolygonOutward(List<Vec2D> poly, float offsetMeters)
        {
            int n = poly.Count;
            float cx = 0f, cz = 0f;
            for (int i = 0; i < n; i++) { cx += poly[i].X; cz += poly[i].Z; }
            cx /= n; cz /= n;

            List<Vec2D> expanded = new List<Vec2D>(n);
            for (int i = 0; i < n; i++)
            {
                float dx = poly[i].X - cx;
                float dz = poly[i].Z - cz;
                float l = Mathf.Sqrt(dx * dx + dz * dz);
                if (l > 0.1f)
                {
                    expanded.Add(new Vec2D(poly[i].X + (dx / l) * offsetMeters, poly[i].Z + (dz / l) * offsetMeters));
                }
                else
                {
                    expanded.Add(poly[i]);
                }
            }
            return expanded;
        }

        private static Color ResolveFacadeColor(OsmBuildingFootprint b, float seed01)
        {
            // Encode 8 building categories cleanly into vertexColor.a: (cat + 0.5) / 8.0
            OsmBuildingCategory effectiveCat = b.Category;
            if (effectiveCat == OsmBuildingCategory.House && b.IsUrban)
            {
                effectiveCat = OsmBuildingCategory.Apartment;
            }
            float catAlpha = ((int)effectiveCat + 0.5f) / 8.0f;

            if (!string.IsNullOrEmpty(b.HexColor) && TryParseHexColor(b.HexColor, out Color osmCol))
            {
                Color natural = Color.Lerp(osmCol, new Color(0.86f, 0.84f, 0.79f, 1f), 0.25f);
                natural.a = catAlpha;
                return natural;
            }

            Color baseCol;
            switch (effectiveCat)
            {
                case OsmBuildingCategory.Industrial:
                    baseCol = seed01 < 0.5f ? new Color(0.60f, 0.65f, 0.70f, 1f) : new Color(0.68f, 0.69f, 0.71f, 1f);
                    break;
                case OsmBuildingCategory.Church:
                    baseCol = new Color(0.82f, 0.78f, 0.70f, 1f); // Aged cathedral ashlar limestone
                    break;
                case OsmBuildingCategory.Civic:
                    baseCol = new Color(0.89f, 0.87f, 0.81f, 1f); // Bright institutional French limestone
                    break;
                case OsmBuildingCategory.Farm:
                    baseCol = seed01 < 0.5f ? new Color(0.76f, 0.69f, 0.58f, 1f) : new Color(0.70f, 0.62f, 0.52f, 1f);
                    break;
                case OsmBuildingCategory.Garage:
                    baseCol = new Color(0.82f, 0.81f, 0.78f, 1f);
                    break;
                case OsmBuildingCategory.Commercial:
                case OsmBuildingCategory.Apartment:
                {
                    int uIdx = Mathf.Clamp((int)(seed01 * UrbanFacadePalette.Length), 0, UrbanFacadePalette.Length - 1);
                    baseCol = UrbanFacadePalette[uIdx];
                    break;
                }
                case OsmBuildingCategory.House:
                default:
                {
                    int rIdx = Mathf.Clamp((int)(seed01 * RuralFacadePalette.Length), 0, RuralFacadePalette.Length - 1);
                    baseCol = RuralFacadePalette[rIdx];
                    break;
                }
            }

            float shade = 0.94f + 0.12f * Mathf.Repeat(seed01 * 13.7f, 1.0f);
            return new Color(
                Mathf.Clamp01(baseCol.r * shade),
                Mathf.Clamp01(baseCol.g * shade),
                Mathf.Clamp01(baseCol.b * shade),
                catAlpha);
        }

        private static Color ResolveRoofColor(OsmBuildingFootprint b, float seed01)
        {
            float roofAlpha = b.IsUrban || !b.HasPitchedRoof ? 1.0f : 0.0f;
            if (b.Category == OsmBuildingCategory.Church || b.Category == OsmBuildingCategory.Civic)
            {
                return new Color(0.24f, 0.28f, 0.35f, 0.0f); // Classic French blue-grey ardoise slate
            }
            if (b.Category == OsmBuildingCategory.Industrial)
            {
                return new Color(0.42f, 0.45f, 0.48f, 1.0f); // Industrial zinc/corrugated metal roof
            }
            if (b.Category == OsmBuildingCategory.Farm)
            {
                return new Color(0.44f, 0.24f, 0.17f, 0.0f); // Weathered rustic barn tiles
            }

            Color[] palette = b.IsUrban ? UrbanRoofPalette : RuralRoofPalette;
            int idx = Mathf.Clamp((int)(Mathf.Repeat(seed01 * 5.31f, 1.0f) * palette.Length), 0, palette.Length - 1);
            Color baseCol = palette[idx];
            float shade = 0.90f + 0.20f * Mathf.Repeat(seed01 * 19.3f, 1.0f);
            return new Color(
                Mathf.Clamp01(baseCol.r * shade),
                Mathf.Clamp01(baseCol.g * shade),
                Mathf.Clamp01(baseCol.b * shade),
                roofAlpha);
        }

        private static bool TryParseHexColor(string hex, out Color color)
        {
            color = Color.white;
            string s = hex.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length != 6) return false;
            if (byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                color = new Color(r / 255f, g / 255f, b / 255f, 1f);
                return true;
            }
            return false;
        }

        private static float ComputeDeterministicSeed01(float x, float z, int index)
        {
            int h = Mathf.RoundToInt(x * 13.0f) * 73856093 ^ Mathf.RoundToInt(z * 13.0f) * 19349663 ^ (index * 83492791);
            return ((h & 0x7FFFFFFF) % 10000) / 10000.0f;
        }

        private static void EmitQuad(
            MeshAccumulator acc,
            Vector3 p0,
            Vector3 p1,
            Vector3 p2,
            Vector3 p3,
            Vector3 normal,
            Vector2 uv0,
            Vector2 uv1,
            Vector2 uv2,
            Vector2 uv3,
            Vector2 metaUv2,
            Color color)
        {
            int vIdx = acc.Verts.Count;
            acc.Verts.Add(p0);
            acc.Verts.Add(p1);
            acc.Verts.Add(p2);
            acc.Verts.Add(p3);

            acc.Norms.Add(normal);
            acc.Norms.Add(normal);
            acc.Norms.Add(normal);
            acc.Norms.Add(normal);

            acc.Uvs.Add(uv0);
            acc.Uvs.Add(uv1);
            acc.Uvs.Add(uv2);
            acc.Uvs.Add(uv3);

            acc.Uv2s.Add(metaUv2);
            acc.Uv2s.Add(metaUv2);
            acc.Uv2s.Add(metaUv2);
            acc.Uv2s.Add(metaUv2);

            acc.Colors.Add(color);
            acc.Colors.Add(color);
            acc.Colors.Add(color);
            acc.Colors.Add(color);

            acc.Tris.Add(vIdx + 0);
            acc.Tris.Add(vIdx + 2);
            acc.Tris.Add(vIdx + 1);
            acc.Tris.Add(vIdx + 0);
            acc.Tris.Add(vIdx + 3);
            acc.Tris.Add(vIdx + 2);
        }

        private static void EmitTriangle(
            MeshAccumulator acc,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 normal,
            Vector2 uvA,
            Vector2 uvB,
            Vector2 uvC,
            Vector2 metaUv2,
            Color color)
        {
            int rIdx = acc.Verts.Count;
            acc.Verts.Add(a);
            acc.Verts.Add(b);
            acc.Verts.Add(c);
            acc.Norms.Add(normal);
            acc.Norms.Add(normal);
            acc.Norms.Add(normal);
            acc.Uvs.Add(uvA);
            acc.Uvs.Add(uvB);
            acc.Uvs.Add(uvC);
            acc.Uv2s.Add(metaUv2);
            acc.Uv2s.Add(metaUv2);
            acc.Uv2s.Add(metaUv2);
            acc.Colors.Add(color);
            acc.Colors.Add(color);
            acc.Colors.Add(color);
            acc.Tris.Add(rIdx + 0);
            acc.Tris.Add(rIdx + 1);
            acc.Tris.Add(rIdx + 2);
        }

        private static float Dist2D(Vec2D a, Vec2D b)
        {
            float dx = b.X - a.X;
            float dz = b.Z - a.Z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static float DistXZ(Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x;
            float dz = b.z - a.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static List<Vec2D> CleanPolygon(List<Vec2D> raw)
        {
            List<Vec2D> cleaned = new List<Vec2D>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                Vec2D p = raw[i];
                if (cleaned.Count > 0)
                {
                    Vec2D prev = cleaned[cleaned.Count - 1];
                    float dx = p.X - prev.X;
                    float dz = p.Z - prev.Z;
                    if (dx * dx + dz * dz < 0.04f) continue;
                }
                cleaned.Add(p);
            }
            if (cleaned.Count >= 2)
            {
                Vec2D first = cleaned[0];
                Vec2D last = cleaned[cleaned.Count - 1];
                float dx = first.X - last.X;
                float dz = first.Z - last.Z;
                if (dx * dx + dz * dz < 0.04f) cleaned.RemoveAt(cleaned.Count - 1);
            }
            return cleaned;
        }

        private static float ComputeSignedAreaXZ(List<Vec2D> poly)
        {
            float area = 0f;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2D a = poly[i];
                Vec2D b = poly[(i + 1) % n];
                area += (a.X * b.Z - b.X * a.Z);
            }
            return area * 0.5f;
        }

        private static bool IsConvexCcw(List<Vec2D> poly)
        {
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2D a = poly[i];
                Vec2D b = poly[(i + 1) % n];
                Vec2D c = poly[(i + 2) % n];
                float cross = (b.X - a.X) * (c.Z - b.Z) - (b.Z - a.Z) * (c.X - b.X);
                if (cross < -1e-3f) return false;
            }
            return true;
        }

        private static List<int> TriangulateEarClippingCcw(List<Vec2D> poly)
        {
            int n = poly.Count;
            List<int> tris = new List<int>((n - 2) * 3);
            if (n < 3) return tris;

            List<int> indices = new List<int>(n);
            for (int i = 0; i < n; i++) indices.Add(i);

            int guard = n * n;
            while (indices.Count > 3 && guard-- > 0)
            {
                bool earFound = false;
                int m = indices.Count;
                for (int i = 0; i < m; i++)
                {
                    int iPrev = indices[(i + m - 1) % m];
                    int iCurr = indices[i];
                    int iNext = indices[(i + 1) % m];

                    Vec2D a = poly[iPrev];
                    Vec2D b = poly[iCurr];
                    Vec2D c = poly[iNext];

                    float cross = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
                    if (cross <= 1e-4f) continue;

                    bool containsOther = false;
                    for (int j = 0; j < m; j++)
                    {
                        int idx = indices[j];
                        if (idx == iPrev || idx == iCurr || idx == iNext) continue;
                        if (IsPointInTriangle(poly[idx], a, b, c))
                        {
                            containsOther = true;
                            break;
                        }
                    }

                    if (!containsOther)
                    {
                        tris.Add(iPrev);
                        tris.Add(iCurr);
                        tris.Add(iNext);
                        indices.RemoveAt(i);
                        earFound = true;
                        break;
                    }
                }

                if (!earFound) break;
            }

            if (indices.Count == 3)
            {
                tris.Add(indices[0]);
                tris.Add(indices[1]);
                tris.Add(indices[2]);
            }

            return tris;
        }

        private static bool IsPointInTriangle(Vec2D p, Vec2D a, Vec2D b, Vec2D c)
        {
            float d1 = Sign2D(p, a, b);
            float d2 = Sign2D(p, b, c);
            float d3 = Sign2D(p, c, a);
            bool hasNeg = (d1 < 0f) || (d2 < 0f) || (d3 < 0f);
            bool hasPos = (d1 > 0f) || (d2 > 0f) || (d3 > 0f);
            return !(hasNeg && hasPos);
        }

        private static float Sign2D(Vec2D p1, Vec2D p2, Vec2D p3)
        {
            return (p1.X - p3.X) * (p2.Z - p3.Z) - (p2.X - p3.X) * (p1.Z - p3.Z);
        }
    }
}
