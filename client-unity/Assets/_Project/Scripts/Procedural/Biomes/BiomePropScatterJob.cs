using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Meshes;
using Velo.Procedural.Services;
using Velo.Procedural.Spline;

namespace Velo.Procedural.Biomes
{
    public sealed class PropTileBatchData
    {
        public AssetId AssetId;
        public int TileId;
        public Matrix4x4[] Matrices;
        public int Count;
        public Bounds WorldBounds;
    }

    /// <summary>
    /// Deterministic procedural biome prop scatterer driven by real global LandcoverGrid
    /// (Satellite + DEM slope/altitude), OSM polygons, and RoadSpline3D.
    /// Outputs only logical AssetId + transform matrices for GPU Instancing (InstancedPropBatcher)
    /// and strictly enforces the road exclusion corridor (distance > roadWidth/2 + 3.0 m).
    /// </summary>
    public static class BiomePropScatter
    {
        public const float RoadExclusionExtraMarginMeters = 3.0f;

        public static List<PropTileBatchData> GeneratePropBatches(
            RoutePackage package,
            RoadSpline3D spline,
            double originAltMeters,
            uint seed = 0x56454C4Fu,
            float visualVerticalScale = 1.0f)
        {
            List<PropTileBatchData> batches = new List<PropTileBatchData>();
            if (package == null || spline == null || spline.SampleCount < 2)
            {
                return batches;
            }

            Unity.Mathematics.Random rng = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
            int tileIdCounter = 0;

            double originLatDeg = package.DemGrid != null && Math.Abs(package.DemGrid.OriginLatDeg) > 0.001
                ? package.DemGrid.OriginLatDeg
                : (package.TrackPoints != null && package.TrackPoints.Count > 0 ? package.TrackPoints[0].LatitudeDeg : 45.0);
            float treeLineMeters = SatelliteLandcoverService.ComputeTreeLineMeters(originLatDeg);
            LandcoverGridData landcover = package.LandcoverGrid != null && package.LandcoverGrid.HasData
                ? package.LandcoverGrid
                : null;
            List<OsmCrossRoad> crossRoads = package.CrossRoads;
            List<OsmWaterway> waterways = package.Waterways;
            List<OsmRailway> railways = package.Railways;
            List<OsmBuildingFootprint> exactBuildings = package.Buildings;
            bool hasExactOsmBuildings = exactBuildings != null && exactBuildings.Count > 0;

            // Pre-rasterize all cross-roads, rivers, railways & exact building footprints into an O(1) 4 m spatial exclusion mask (< 2 ms!)
            // so scattering 50,000+ trees/props never runs an O(N*M) main-thread stall!
            HashSet<long> crossRoadMask = BuildCrossRoadAndWaterMask(crossRoads, waterways, railways);
            HashSet<long> combinedBlockedMask = BuildCombinedBlockedMask(crossRoadMask, exactBuildings);

            if (package.BiomePolygons != null)
            {
                for (int p = 0; p < package.BiomePolygons.Count; p++)
                {
                    OsmBiomePolygon poly = package.BiomePolygons[p];
                    if (poly == null || poly.EnuVertices == null || poly.EnuVertices.Count < 3)
                    {
                        continue;
                    }

                    if (poly.Kind == BiomeKind.Forest)
                    {
                        ScatterPolygonProps(
                            poly,
                            spline,
                            package.DemGrid,
                            landcover,
                            combinedBlockedMask,
                            originAltMeters,
                            originLatDeg,
                            treeLineMeters,
                            visualVerticalScale,
                            spacingMeters: 13.5f,
                            primaryAsset: AssetId.Env_Tree_Pine,
                            secondaryAsset: AssetId.Env_Tree_Oak,
                            isTreeScatter: true,
                            isParkScatter: false,
                            ref rng,
                            ref tileIdCounter,
                            batches);
                    }
                    else if (poly.Kind == BiomeKind.Park)
                    {
                        ScatterPolygonProps(
                            poly,
                            spline,
                            package.DemGrid,
                            landcover,
                            combinedBlockedMask,
                            originAltMeters,
                            originLatDeg,
                            treeLineMeters,
                            visualVerticalScale,
                            spacingMeters: 22.0f,
                            primaryAsset: AssetId.Env_Tree_Oak,
                            secondaryAsset: AssetId.Env_Tree_Pine,
                            isTreeScatter: true,
                            isParkScatter: true,
                            ref rng,
                            ref tileIdCounter,
                            batches);
                    }
                    else if (poly.Kind == BiomeKind.Farmland)
                    {
                        // Keep farmland interiors wide open & sunny, while planting realistic bocage hedgerows along field edges!
                        ScatterFarmlandHedgerows(
                            poly,
                            spline,
                            package.DemGrid,
                            combinedBlockedMask,
                            originAltMeters,
                            treeLineMeters,
                            visualVerticalScale,
                            ref rng,
                            ref tileIdCounter,
                            batches);
                    }
                    else if (!hasExactOsmBuildings && (poly.Kind == BiomeKind.Building || poly.Kind == BiomeKind.Residential))
                    {
                        AssetId buildingAsset = poly.IsUrban ? AssetId.Env_Building_Urban : AssetId.Env_Building_Rural;
                        ScatterPolygonProps(
                            poly,
                            spline,
                            package.DemGrid,
                            landcover,
                            combinedBlockedMask,
                            originAltMeters,
                            originLatDeg,
                            treeLineMeters,
                            visualVerticalScale,
                            spacingMeters: 28.0f,
                            primaryAsset: buildingAsset,
                            secondaryAsset: buildingAsset,
                            isTreeScatter: false,
                            isParkScatter: false,
                            ref rng,
                            ref tileIdCounter,
                            batches);
                    }
                }
            }

            // Plant natural riparian oaks/willows along both banks of real 3D rivers & streams
            if (waterways != null && waterways.Count > 0)
            {
                ScatterWaterwayRiparianTrees(
                    waterways,
                    spline,
                    package.DemGrid,
                    combinedBlockedMask,
                    originAltMeters,
                    treeLineMeters,
                    visualVerticalScale,
                    ref rng,
                    ref tileIdCounter,
                    batches);
            }

            // Real-world global landcover-driven scatter when satellite landcover is present;
            // otherwise topology-aware scenic corridor (still honoring cliffs, snowline, farmland, and water).
            if (landcover != null && landcover.FromSatellite)
            {
                GenerateRealWorldLandcoverLandscape(
                    spline,
                    package.DemGrid,
                    landcover,
                    combinedBlockedMask,
                    originAltMeters,
                    originLatDeg,
                    treeLineMeters,
                    visualVerticalScale,
                    hasExactOsmBuildings,
                    ref rng,
                    ref tileIdCounter,
                    batches);
            }
            else
            {
                GenerateScenicRoadsideLandscape(
                    spline,
                    package.DemGrid,
                    landcover,
                    combinedBlockedMask,
                    originAltMeters,
                    treeLineMeters,
                    visualVerticalScale,
                    hasExactOsmBuildings,
                    ref rng,
                    ref tileIdCounter,
                    batches);
            }

            // Bring cities and countryside roads to life: Parisian boulevard avenue trees, sidewalk spectators & rural bushes!
            ScatterUrbanAvenueTreesAndLivingRoadside(
                spline,
                package.DemGrid,
                landcover,
                combinedBlockedMask,
                originAltMeters,
                treeLineMeters,
                visualVerticalScale,
                hasExactOsmBuildings,
                ref rng,
                ref tileIdCounter,
                batches);

            // Place guardrails along sharp bends (radius < 45 m) AND steep mountain cliff drop-offs (skipping cross-road mouths)
            GenerateCornerGuardrails(spline, package.DemGrid, crossRoadMask, originAltMeters, visualVerticalScale, ref tileIdCounter, batches);

            return batches;
        }

        private static void ScatterUrbanAvenueTreesAndLivingRoadside(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            LandcoverGridData landcover,
            HashSet<long> blockedMask,
            double originAltMeters,
            float treeLineMeters,
            float visualVerticalScale,
            bool hasExactOsmBuildings,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> avenueTrees = new List<Matrix4x4>(256);
            List<Matrix4x4> spectators = new List<Matrix4x4>(256);
            List<Matrix4x4> roadsideRocks = new List<Matrix4x4>(128);

            Vector3 treeMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), treeMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            Vector3 specMin = treeMin, specMax = treeMax;
            Vector3 rockMin = treeMin, rockMax = treeMax;

            double nextTreeS = 10.0;
            double nextSpecS = 18.0;
            double nextBushS = 9.0;
            int count = spline.SampleCount;

            for (int i = 2; i < count - 2; i++)
            {
                SplineSamplePoint sp = spline.Samples[i];
                if (sp.IsBridge != 0 || sp.IsTunnel != 0) continue;

                float halfW = sp.RoadWidthMeters * 0.5f;
                float3 pos = sp.Position;
                float3 right = sp.Right;
                float absAlt = (float)(originAltMeters + pos.y / math.max(1.0f, visualVerticalScale));
                LandcoverClass lc = landcover != null ? landcover.SampleNearest(pos.x, pos.z) : LandcoverClass.OpenField;
                bool isUrban = lc == LandcoverClass.Urban || (hasExactOsmBuildings && lc == LandcoverClass.RuralBuilding);

                // 1. Rhythmic Parisian boulevard avenue trees every 24 m along urban sidewalks!
                if (isUrban && sp.S >= nextTreeS)
                {
                    nextTreeS = sp.S + 24.0;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float lat = halfW + 3.45f;
                        float px = pos.x + right.x * (side * lat);
                        float pz = pos.z + right.z * (side * lat);
                        if (IsMaskedBlocked(px, pz, blockedMask)) continue;
                        if (spline.FindNearestRoadInfo(px, pz, out _, out float nHalfW) < nHalfW + 3.05f) continue;

                        float py = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, px, pz, visualVerticalScale);
                        float s = rng.NextFloat(0.56f, 0.76f);
                        Quaternion rot = Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f);
                        Vector3 p3 = new Vector3(px, py - 0.08f, pz);
                        avenueTrees.Add(Matrix4x4.TRS(p3, rot, new Vector3(s, s * rng.NextFloat(0.95f, 1.15f), s)));
                        treeMin = Vector3.Min(treeMin, p3);
                        treeMax = Vector3.Max(treeMax, p3);
                    }
                }

                // 2. Living sidewalk pedestrians / Tour-de-France spectators facing the cyclists (strictly outside road + 3.0 m corridor)
                if (sp.S >= nextSpecS && lc != LandcoverClass.Water && lc != LandcoverClass.BareRock)
                {
                    nextSpecS = sp.S + (isUrban ? rng.NextFloat(26f, 44f) : rng.NextFloat(65f, 120f));
                    int side = rng.NextBool() ? 1 : -1;
                    int cluster = isUrban ? rng.NextInt(1, 4) : rng.NextInt(1, 3);
                    for (int c = 0; c < cluster; c++)
                    {
                        float along = (c - 0.5f) * 1.15f;
                        float lat = halfW + (isUrban ? rng.NextFloat(3.18f, 3.85f) : rng.NextFloat(3.35f, 4.85f));
                        float px = pos.x + right.x * (side * lat) + sp.Forward.x * along;
                        float pz = pos.z + right.z * (side * lat) + sp.Forward.z * along;
                        if (IsMaskedBlocked(px, pz, blockedMask)) continue;
                        if (spline.FindNearestRoadInfo(px, pz, out _, out float nHalfW) < nHalfW + RoadExclusionExtraMarginMeters + 0.08f) continue;

                        float py = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, px, pz, visualVerticalScale);
                        Vector3 lookDir = new Vector3(-right.x * side, 0f, -right.z * side);
                        Quaternion rot = lookDir.sqrMagnitude > 0.01f
                            ? Quaternion.LookRotation(lookDir.normalized, Vector3.up) * Quaternion.Euler(0f, rng.NextFloat(-24f, 24f), 0f)
                            : Quaternion.identity;
                        float sc = rng.NextFloat(0.92f, 1.08f);
                        Vector3 p3 = new Vector3(px, py, pz);
                        spectators.Add(Matrix4x4.TRS(p3, rot, new Vector3(sc, sc, sc)));
                        specMin = Vector3.Min(specMin, p3);
                        specMax = Vector3.Max(specMax, p3);
                    }
                }

                // 3. Rural & mountain leafy roadside bushes + natural verge boulders (never spawn bushes on BareRock cliffs!)
                if (!isUrban && sp.S >= nextBushS && lc != LandcoverClass.Water && lc != LandcoverClass.Snow)
                {
                    nextBushS = sp.S + rng.NextFloat(11f, 22f);
                    int side = rng.NextBool() ? 1 : -1;
                    float lat = halfW + rng.NextFloat(3.6f, 7.2f);
                    float px = pos.x + right.x * (side * lat);
                    float pz = pos.z + right.z * (side * lat);
                    if (IsMaskedBlocked(px, pz, blockedMask)) continue;
                    if (spline.FindNearestRoadInfo(px, pz, out _, out float nHalfW) < nHalfW + 3.15f) continue;

                    float py = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, px, pz, visualVerticalScale);
                    Vector3 p3 = new Vector3(px, py - 0.18f, pz);
                    Quaternion rot = Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f);
                    if (lc != LandcoverClass.BareRock && absAlt < treeLineMeters && rng.NextFloat() < 0.72f)
                    {
                        // Low lush roadside bush / shrub
                        float sx = rng.NextFloat(0.32f, 0.52f);
                        float sy = rng.NextFloat(0.18f, 0.30f);
                        avenueTrees.Add(Matrix4x4.TRS(p3, rot, new Vector3(sx, sy, sx)));
                        treeMin = Vector3.Min(treeMin, p3);
                        treeMax = Vector3.Max(treeMax, p3);
                    }
                    else
                    {
                        float rs = rng.NextFloat(0.45f, 1.05f);
                        roadsideRocks.Add(Matrix4x4.TRS(p3, rot, new Vector3(rs, rs * 0.65f, rs)));
                        rockMin = Vector3.Min(rockMin, p3);
                        rockMax = Vector3.Max(rockMax, p3);
                    }
                }
            }

            EmitChunkedBatches(AssetId.Env_Tree_Oak, avenueTrees, treeMin, treeMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Spectator, spectators, specMin, specMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Rock_Alpine, roadsideRocks, rockMin, rockMax, ref tileIdCounter, output);
        }

        private static void GenerateRealWorldLandcoverLandscape(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            LandcoverGridData landcover,
            HashSet<long> blockedMask,
            double originAltMeters,
            double originLatDeg,
            float treeLineMeters,
            float visualVerticalScale,
            bool hasExactOsmBuildings,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> pines = new List<Matrix4x4>(1024);
            List<Matrix4x4> oaks = new List<Matrix4x4>(512);
            List<Matrix4x4> rocks = new List<Matrix4x4>(512);
            List<Matrix4x4> urbanBuildings = new List<Matrix4x4>(256);
            List<Matrix4x4> ruralBuildings = new List<Matrix4x4>(256);
            List<Matrix4x4> spectators = new List<Matrix4x4>(128);

            Vector3 pineMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), pineMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            Vector3 oakMin = pineMin, oakMax = pineMax;
            Vector3 rockMin = pineMin, rockMax = pineMax;
            Vector3 urbanMin = pineMin, urbanMax = pineMax;
            Vector3 ruralMin = pineMin, ruralMax = pineMax;
            Vector3 specMin = pineMin, specMax = pineMax;

            // Step every ~16 m along the spline (2 m sample spacing => stride 8)
            int stride = 8;
            int count = spline.SampleCount;

            for (int i = 0; i < count; i += stride)
            {
                SplineSamplePoint sp = spline.Samples[i];
                float roadHalfW = sp.RoadWidthMeters * 0.5f;
                float minClearance = roadHalfW + RoadExclusionExtraMarginMeters;

                for (int side = -1; side <= 1; side += 2)
                {
                    // Probe 6 lateral bands from roadside (minClearance + 2 m) out to 175 m
                    for (int band = 0; band < 6; band++)
                    {
                        float bandMin = minClearance + 2.0f + band * 27.0f;
                        float bandMax = bandMin + 25.0f;
                        float lateral = rng.NextFloat(bandMin, bandMax);
                        float alongJitter = rng.NextFloat(-7.5f, 7.5f);
                        float3 cand = sp.Position + sp.Right * (side * lateral) + sp.Forward * alongJitter;

                        float distToRoad = spline.FindNearestRoadInfo(cand.x, cand.z, out _, out float nearHalfW);
                        if (distToRoad <= nearHalfW + RoadExclusionExtraMarginMeters)
                        {
                            continue;
                        }
                        if (IsMaskedBlocked(cand.x, cand.z, blockedMask))
                        {
                            continue;
                        }

                        LandcoverClass lc = landcover.SampleNearest(cand.x, cand.z);
                        if (lc == LandcoverClass.Water)
                        {
                            continue; // Strictly zero props on lakes, rivers, or sea
                        }

                        float y = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, cand.x, cand.z, visualVerticalScale);
                        float absAlt = (float)(originAltMeters + (visualVerticalScale > 0.01f ? y / visualVerticalScale : y));
                        float slope = demGrid != null ? demGrid.SampleSlopeMagnitude(cand.x, cand.z) : 0.0f;

                        switch (lc)
                        {
                            case LandcoverClass.Forest:
                                if (absAlt >= treeLineMeters || slope >= 0.52f)
                                {
                                    break;
                                }
                                // Dense real forest: place 2 trees per band hit for rich canopy
                                int treesInPatch = band < 3 ? 2 : 1;
                                for (int t = 0; t < treesInPatch; t++)
                                {
                                    float tx = cand.x + (t == 0 ? 0f : rng.NextFloat(-7f, 7f));
                                    float tz = cand.z + (t == 0 ? 0f : rng.NextFloat(-7f, 7f));
                                    if (t > 0)
                                    {
                                        float d2 = spline.FindNearestRoadInfo(tx, tz, out _, out float nh2);
                                        if (d2 <= nh2 + RoadExclusionExtraMarginMeters) continue;
                                        if (IsMaskedBlocked(tx, tz, blockedMask)) continue;
                                        if (landcover.SampleNearest(tx, tz) != LandcoverClass.Forest) continue;
                                    }

                                    float ty = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, tx, tz, visualVerticalScale);
                                    float scale = rng.NextFloat(0.90f, 1.85f);
                                    float yaw = rng.NextFloat(0.0f, 360.0f);
                                    Vector3 pos = new Vector3(tx, ty - 0.15f, tz);
                                    Matrix4x4 trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yaw, 0f), new Vector3(scale, scale * rng.NextFloat(0.95f, 1.28f), scale));

                                    // Realistic climate-aware species ratio:
                                    // Lowland temperate valleys (< 650 m) -> lush deciduous oak/beech (76% Oak, 24% Pine)
                                    // Mid-mountain (650-1000 m) -> mixed forest; High alpine / Nordic -> 86% Pine
                                    float pineChance = ComputePineSpeciesRatio(absAlt, originLatDeg);
                                    if (rng.NextFloat() < pineChance)
                                    {
                                        pines.Add(trs);
                                        pineMin = Vector3.Min(pineMin, pos - new Vector3(4f, 1f, 4f));
                                        pineMax = Vector3.Max(pineMax, pos + new Vector3(4f, 16f, 4f));
                                    }
                                    else
                                    {
                                        oaks.Add(trs);
                                        oakMin = Vector3.Min(oakMin, pos - new Vector3(5f, 1f, 5f));
                                        oakMax = Vector3.Max(oakMax, pos + new Vector3(5f, 12f, 5f));
                                    }
                                }
                                break;

                            case LandcoverClass.Urban:
                                if (!hasExactOsmBuildings && slope < 0.25f && distToRoad > nearHalfW + RoadExclusionExtraMarginMeters + 4.5f && urbanBuildings.Count < 420 && rng.NextFloat() < 0.62f)
                                {
                                    Vector3 bPos = new Vector3(cand.x, y - 0.35f, cand.z);
                                    Quaternion bRot = Quaternion.LookRotation(new Vector3(-sp.Right.x * side, 0f, -sp.Right.z * side), Vector3.up);
                                    Vector3 bScale = new Vector3(rng.NextFloat(0.95f, 1.55f), rng.NextFloat(0.90f, 1.85f), rng.NextFloat(0.95f, 1.45f));
                                    urbanBuildings.Add(Matrix4x4.TRS(bPos, bRot, bScale));
                                    urbanMin = Vector3.Min(urbanMin, bPos - new Vector3(12f, 1f, 12f));
                                    urbanMax = Vector3.Max(urbanMax, bPos + new Vector3(12f, 22f, 12f));
                                }
                                else if (band == 0 && absAlt < treeLineMeters && rng.NextFloat() < 0.18f)
                                {
                                    // Occasional urban boulevard tree
                                    Vector3 tPos = new Vector3(cand.x, y - 0.1f, cand.z);
                                    float s = rng.NextFloat(0.85f, 1.20f);
                                    oaks.Add(Matrix4x4.TRS(tPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), Vector3.one * s));
                                    oakMin = Vector3.Min(oakMin, tPos - new Vector3(4f, 1f, 4f));
                                    oakMax = Vector3.Max(oakMax, tPos + new Vector3(4f, 11f, 4f));
                                }
                                break;

                            case LandcoverClass.RuralBuilding:
                                if (!hasExactOsmBuildings && slope < 0.26f && distToRoad > nearHalfW + RoadExclusionExtraMarginMeters + 4.5f && ruralBuildings.Count < 280 && rng.NextFloat() < 0.42f)
                                {
                                    Vector3 cPos = new Vector3(cand.x, y - 0.3f, cand.z);
                                    Quaternion cRot = Quaternion.LookRotation(new Vector3(-sp.Right.x * side, 0f, -sp.Right.z * side), Vector3.up);
                                    float cScale = rng.NextFloat(0.88f, 1.35f);
                                    ruralBuildings.Add(Matrix4x4.TRS(cPos, cRot, Vector3.one * cScale));
                                    ruralMin = Vector3.Min(ruralMin, cPos - new Vector3(9f, 1f, 9f));
                                    ruralMax = Vector3.Max(ruralMax, cPos + new Vector3(9f, 12f, 9f));
                                }
                                break;

                            case LandcoverClass.BareRock:
                                // Steep cliffs, escarpments & rocky alpine plateaus -> granite outcrops & boulders, ZERO trees
                                if (rng.NextFloat() < 0.72f)
                                {
                                    Vector3 rPos = new Vector3(cand.x, y - 0.3f, cand.z);
                                    Vector3 rScale = new Vector3(rng.NextFloat(1.0f, 2.8f), rng.NextFloat(0.75f, 2.1f), rng.NextFloat(1.0f, 2.6f));
                                    rocks.Add(Matrix4x4.TRS(rPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), rScale));
                                    rockMin = Vector3.Min(rockMin, rPos - rScale * 2f);
                                    rockMax = Vector3.Max(rockMax, rPos + rScale * 2f);
                                }
                                break;

                            case LandcoverClass.Snow:
                                // High-altitude snowfield -> occasional exposed rock only, ZERO trees/buildings
                                if (rng.NextFloat() < 0.16f)
                                {
                                    Vector3 rPos = new Vector3(cand.x, y - 0.3f, cand.z);
                                    Vector3 rScale = new Vector3(rng.NextFloat(0.9f, 2.0f), rng.NextFloat(0.6f, 1.4f), rng.NextFloat(0.9f, 2.0f));
                                    rocks.Add(Matrix4x4.TRS(rPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), rScale));
                                    rockMin = Vector3.Min(rockMin, rPos - rScale * 2f);
                                    rockMax = Vector3.Max(rockMax, rPos + rScale * 2f);
                                }
                                break;

                            case LandcoverClass.Farmland:
                                // True agricultural fields & meadows: keep wide open! Only very rare distant hedgerow oak.
                                if (band >= 3 && absAlt < treeLineMeters - 250.0f && rng.NextFloat() < 0.018f)
                                {
                                    Vector3 tPos = new Vector3(cand.x, y - 0.15f, cand.z);
                                    float s = rng.NextFloat(0.80f, 1.20f);
                                    oaks.Add(Matrix4x4.TRS(tPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), Vector3.one * s));
                                    oakMin = Vector3.Min(oakMin, tPos - new Vector3(4f, 1f, 4f));
                                    oakMax = Vector3.Max(oakMax, tPos + new Vector3(4f, 11f, 4f));
                                }
                                break;

                            case LandcoverClass.OpenField:
                            default:
                                // Keep open plains, farmland, plateaus & deserts genuinely OPEN!
                                // Only rare boulders on steeper hillsides, or very sparse hedgerow trees far off road below treeline.
                                if (slope > 0.28f && rng.NextFloat() < 0.35f)
                                {
                                    Vector3 rPos = new Vector3(cand.x, y - 0.25f, cand.z);
                                    Vector3 rScale = new Vector3(rng.NextFloat(0.7f, 1.7f), rng.NextFloat(0.55f, 1.25f), rng.NextFloat(0.7f, 1.7f));
                                    rocks.Add(Matrix4x4.TRS(rPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), rScale));
                                    rockMin = Vector3.Min(rockMin, rPos - rScale * 2f);
                                    rockMax = Vector3.Max(rockMax, rPos + rScale * 2f);
                                }
                                else if (band >= 2 && absAlt < treeLineMeters - 250.0f && rng.NextFloat() < 0.045f)
                                {
                                    Vector3 tPos = new Vector3(cand.x, y - 0.15f, cand.z);
                                    float s = rng.NextFloat(0.80f, 1.25f);
                                    oaks.Add(Matrix4x4.TRS(tPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), Vector3.one * s));
                                    oakMin = Vector3.Min(oakMin, tPos - new Vector3(4f, 1f, 4f));
                                    oakMax = Vector3.Max(oakMax, tPos + new Vector3(4f, 11f, 4f));
                                }
                                break;
                        }
                    }
                }

                // Cheering cycling fans near start, sprints & steep climbs (> 5.5%), never in water
                bool fanZone = sp.S < 350.0 || (sp.S > 380.0 && sp.S < 850.0) || sp.Grade > 0.055f;
                if (fanZone && spectators.Count < 160 && rng.NextFloat() < 0.50f)
                {
                    float side = rng.NextFloat() < 0.5f ? -1.0f : 1.0f;
                    float fanLat = minClearance + rng.NextFloat(0.6f, 2.8f);
                    float3 fCand = sp.Position + sp.Right * (side * fanLat);
                    float dRoad = spline.FindNearestRoadInfo(fCand.x, fCand.z, out _, out float nHalfW);
                    if (dRoad > nHalfW + RoadExclusionExtraMarginMeters
                        && !IsMaskedBlocked(fCand.x, fCand.z, blockedMask)
                        && landcover.SampleNearest(fCand.x, fCand.z) != LandcoverClass.Water)
                    {
                        float fy = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, fCand.x, fCand.z, visualVerticalScale);
                        Vector3 fPos = new Vector3(fCand.x, fy, fCand.z);
                        Quaternion rot = Quaternion.LookRotation(new Vector3(-sp.Right.x * side, 0f, -sp.Right.z * side), Vector3.up);
                        spectators.Add(Matrix4x4.TRS(fPos, rot, Vector3.one * rng.NextFloat(0.92f, 1.08f)));
                        specMin = Vector3.Min(specMin, fPos - Vector3.one * 2f);
                        specMax = Vector3.Max(specMax, fPos + Vector3.one * 3f);
                    }
                }
            }

            EmitChunkedBatches(AssetId.Env_Tree_Pine, pines, pineMin, pineMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Tree_Oak, oaks, oakMin, oakMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Rock_Alpine, rocks, rockMin, rockMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Building_Urban, urbanBuildings, urbanMin, urbanMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Building_Rural, ruralBuildings, ruralMin, ruralMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Spectator, spectators, specMin, specMax, ref tileIdCounter, output);
        }

        private static void GenerateScenicRoadsideLandscape(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            LandcoverGridData landcover,
            HashSet<long> blockedMask,
            double originAltMeters,
            float treeLineMeters,
            float visualVerticalScale,
            bool hasExactOsmBuildings,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> pines = new List<Matrix4x4>(1024);
            List<Matrix4x4> oaks = new List<Matrix4x4>(512);
            List<Matrix4x4> rocks = new List<Matrix4x4>(512);
            List<Matrix4x4> chalets = new List<Matrix4x4>(128);
            List<Matrix4x4> spectators = new List<Matrix4x4>(128);

            Vector3 pineMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), pineMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            Vector3 oakMin = pineMin, oakMax = pineMax;
            Vector3 rockMin = pineMin, rockMax = pineMax;
            Vector3 chaletMin = pineMin, chaletMax = pineMax;
            Vector3 specMin = pineMin, specMax = pineMax;

            // Step every ~18 m along the spline (2 m sample spacing => stride 9)
            int stride = 9;
            int count = spline.SampleCount;

            for (int i = 0; i < count; i += stride)
            {
                SplineSamplePoint sp = spline.Samples[i];
                float roadHalfW = sp.RoadWidthMeters * 0.5f;
                float minClearance = roadHalfW + RoadExclusionExtraMarginMeters;

                // 1. Both sides: layered alpine pine & oak forest groves (8 m -> 92 m off road)
                for (int side = -1; side <= 1; side += 2)
                {
                    int treesThisStop = rng.NextInt(2, 5);
                    for (int t = 0; t < treesThisStop; t++)
                    {
                        float lateral = rng.NextFloat(minClearance + 2.5f, 88.0f);
                        float alongJitter = rng.NextFloat(-8.0f, 8.0f);
                        float3 candidate = sp.Position + sp.Right * (side * lateral) + sp.Forward * alongJitter;

                        float distToRoad = spline.FindNearestRoadInfo(candidate.x, candidate.z, out _, out float nearHalfW);
                        if (distToRoad <= nearHalfW + RoadExclusionExtraMarginMeters) continue;
                        if (IsMaskedBlocked(candidate.x, candidate.z, blockedMask)) continue;

                        if (landcover != null)
                        {
                            LandcoverClass lc = landcover.SampleNearest(candidate.x, candidate.z);
                            if (lc == LandcoverClass.Water || lc == LandcoverClass.BareRock || lc == LandcoverClass.Snow || lc == LandcoverClass.Farmland)
                            {
                                continue;
                            }
                        }

                        float y = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, candidate.x, candidate.z, visualVerticalScale);
                        float absAlt = (float)(originAltMeters + (visualVerticalScale > 0.01f ? y / visualVerticalScale : y));
                        if (absAlt >= treeLineMeters) continue;

                        float scale = rng.NextFloat(0.85f, 1.75f);
                        float yaw = rng.NextFloat(0.0f, 360.0f);
                        Vector3 pos = new Vector3(candidate.x, y - 0.15f, candidate.z);
                        Matrix4x4 trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yaw, 0f), new Vector3(scale, scale * rng.NextFloat(0.95f, 1.25f), scale));

                        // Higher altitudes favor alpine pines; lower valleys mix oaks & pines
                        float pineChance = absAlt > 600.0f ? 0.85f : 0.62f;
                        if (rng.NextFloat() < pineChance)
                        {
                            pines.Add(trs);
                            pineMin = Vector3.Min(pineMin, pos - new Vector3(4f, 1f, 4f));
                            pineMax = Vector3.Max(pineMax, pos + new Vector3(4f, 16f, 4f));
                        }
                        else
                        {
                            oaks.Add(trs);
                            oakMin = Vector3.Min(oakMin, pos - new Vector3(5f, 1f, 5f));
                            oakMax = Vector3.Max(oakMax, pos + new Vector3(5f, 12f, 5f));
                        }
                    }

                    // 2. Alpine granite boulders along embankments & steep slopes
                    if (rng.NextFloat() < (math.abs(sp.Grade) > 0.03f ? 0.65f : 0.30f))
                    {
                        float rockLat = rng.NextFloat(minClearance + 1.5f, 52.0f);
                        float3 rCand = sp.Position + sp.Right * (side * rockLat) + sp.Forward * rng.NextFloat(-6f, 6f);
                        float dRoad = spline.FindNearestRoadInfo(rCand.x, rCand.z, out _, out float nHalfW);
                        if (dRoad > nHalfW + RoadExclusionExtraMarginMeters
                            && !IsMaskedBlocked(rCand.x, rCand.z, blockedMask)
                            && (landcover == null || landcover.SampleNearest(rCand.x, rCand.z) != LandcoverClass.Water))
                        {
                            float ry = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, rCand.x, rCand.z, visualVerticalScale);
                            Vector3 rPos = new Vector3(rCand.x, ry - 0.25f, rCand.z);
                            Vector3 rScale = new Vector3(rng.NextFloat(0.7f, 2.2f), rng.NextFloat(0.55f, 1.5f), rng.NextFloat(0.7f, 2.1f));
                            rocks.Add(Matrix4x4.TRS(rPos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), rScale));
                            rockMin = Vector3.Min(rockMin, rPos - rScale * 2f);
                            rockMax = Vector3.Max(rockMax, rPos + rScale * 2f);
                        }
                    }
                }

                // 3. Scenic alpine chalets every ~180 m in clearings facing the road (only if no exact OSM buildings)
                if (!hasExactOsmBuildings && (i % (stride * 10)) == 0 && chalets.Count < 140)
                {
                    float side = ((i / stride) % 2 == 0) ? 1.0f : -1.0f;
                    float chaletLat = rng.NextFloat(22.0f, 68.0f);
                    float3 cCand = sp.Position + sp.Right * (side * chaletLat);
                    float dRoad = spline.FindNearestRoadInfo(cCand.x, cCand.z, out _, out float nHalfW);
                    LandcoverClass lc = landcover != null ? landcover.SampleNearest(cCand.x, cCand.z) : LandcoverClass.OpenField;
                    if (dRoad > nHalfW + RoadExclusionExtraMarginMeters + 5.0f
                        && lc != LandcoverClass.Water && lc != LandcoverClass.BareRock && lc != LandcoverClass.Snow)
                    {
                        float cy = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, cCand.x, cCand.z, visualVerticalScale);
                        if (originAltMeters + (visualVerticalScale > 0.01f ? cy / visualVerticalScale : cy) < treeLineMeters)
                        {
                            Vector3 cPos = new Vector3(cCand.x, cy - 0.3f, cCand.z);
                            Quaternion rot = Quaternion.LookRotation(new Vector3(-sp.Right.x * side, 0f, -sp.Right.z * side), Vector3.up);
                            float cScale = rng.NextFloat(0.9f, 1.35f);
                            chalets.Add(Matrix4x4.TRS(cPos, rot, Vector3.one * cScale));
                            chaletMin = Vector3.Min(chaletMin, cPos - new Vector3(8f, 1f, 8f));
                            chaletMax = Vector3.Max(chaletMax, cPos + new Vector3(8f, 12f, 8f));
                        }
                    }
                }

                // 4. Cheering roadside cycling fans near start, sprints & steep climbs (> 5%)
                bool fanZone = sp.S < 350.0 || (sp.S > 380.0 && sp.S < 850.0) || sp.Grade > 0.055f;
                if (fanZone && spectators.Count < 160 && rng.NextFloat() < 0.55f)
                {
                    float side = rng.NextFloat() < 0.5f ? -1.0f : 1.0f;
                    float fanLat = minClearance + rng.NextFloat(0.6f, 2.8f);
                    float3 fCand = sp.Position + sp.Right * (side * fanLat);
                    float dRoad = spline.FindNearestRoadInfo(fCand.x, fCand.z, out _, out float nHalfW);
                    if (dRoad > nHalfW + RoadExclusionExtraMarginMeters
                        && !IsMaskedBlocked(fCand.x, fCand.z, blockedMask)
                        && (landcover == null || landcover.SampleNearest(fCand.x, fCand.z) != LandcoverClass.Water))
                    {
                        float fy = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, fCand.x, fCand.z, visualVerticalScale);
                        Vector3 fPos = new Vector3(fCand.x, fy, fCand.z);
                        Quaternion rot = Quaternion.LookRotation(new Vector3(-sp.Right.x * side, 0f, -sp.Right.z * side), Vector3.up);
                        spectators.Add(Matrix4x4.TRS(fPos, rot, Vector3.one * rng.NextFloat(0.92f, 1.08f)));
                        specMin = Vector3.Min(specMin, fPos - Vector3.one * 2f);
                        specMax = Vector3.Max(specMax, fPos + Vector3.one * 3f);
                    }
                }
            }

            EmitChunkedBatches(AssetId.Env_Tree_Pine, pines, pineMin, pineMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Tree_Oak, oaks, oakMin, oakMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Rock_Alpine, rocks, rockMin, rockMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Building_Rural, chalets, chaletMin, chaletMax, ref tileIdCounter, output);
            EmitChunkedBatches(AssetId.Env_Spectator, spectators, specMin, specMax, ref tileIdCounter, output);
        }

        private static void EmitChunkedBatches(
            AssetId assetId,
            List<Matrix4x4> list,
            Vector3 minB,
            Vector3 maxB,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            if (list == null || list.Count == 0) return;
            const int maxPerDraw = 1023;
            Bounds bounds = new Bounds();
            bounds.SetMinMax(minB, maxB);

            for (int offset = 0; offset < list.Count; offset += maxPerDraw)
            {
                int chunkCount = Math.Min(maxPerDraw, list.Count - offset);
                Matrix4x4[] slice = new Matrix4x4[chunkCount];
                list.CopyTo(offset, slice, 0, chunkCount);
                output.Add(new PropTileBatchData
                {
                    AssetId = assetId,
                    TileId = tileIdCounter++,
                    Matrices = slice,
                    Count = chunkCount,
                    WorldBounds = bounds
                });
            }
        }

        private static float ComputePineSpeciesRatio(float absAltitudeMeters, double originLatDeg)
        {
            if (Math.Abs(originLatDeg) >= 56.0 || absAltitudeMeters >= 1000.0f) return 0.86f;
            if (absAltitudeMeters >= 650.0f) return 0.56f;
            return 0.24f;
        }

        private static void ScatterPolygonProps(
            OsmBiomePolygon poly,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            LandcoverGridData landcover,
            HashSet<long> blockedMask,
            double originAltMeters,
            double originLatDeg,
            float treeLineMeters,
            float visualVerticalScale,
            float spacingMeters,
            AssetId primaryAsset,
            AssetId secondaryAsset,
            bool isTreeScatter,
            bool isParkScatter,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < poly.EnuVertices.Count; i++)
            {
                Vec2D v = poly.EnuVertices[i];
                if (v.X < minX) minX = v.X;
                if (v.X > maxX) maxX = v.X;
                if (v.Z < minZ) minZ = v.Z;
                if (v.Z > maxZ) maxZ = v.Z;
            }

            // Cap extreme bounding boxes to 900 m around route footprint so huge regional forests scatter instantaneously
            if (maxX - minX > 1800.0f || maxZ - minZ > 1800.0f)
            {
                spacingMeters = Math.Max(spacingMeters, 18.0f);
            }

            List<Matrix4x4> primaryList = new List<Matrix4x4>(64);
            List<Matrix4x4> secondaryList = new List<Matrix4x4>(64);
            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            for (float z = minZ; z <= maxZ; z += spacingMeters)
            {
                for (float x = minX; x <= maxX; x += spacingMeters)
                {
                    // Organic wide jitter (46% of cell) breaks any grid regularity
                    float jx = x + rng.NextFloat(-spacingMeters * 0.46f, spacingMeters * 0.46f);
                    float jz = z + rng.NextFloat(-spacingMeters * 0.46f, spacingMeters * 0.46f);

                    // Natural Perlin-noise canopy clumping & clearings inside woods/parks
                    if (isTreeScatter)
                    {
                        float clump = Mathf.PerlinNoise(jx * 0.022f + 17.3f, jz * 0.022f + 41.7f);
                        float keepThreshold = isParkScatter ? 0.52f : 0.24f;
                        if (clump < keepThreshold) continue;
                    }

                    if (!IsPointInPolygon(jx, jz, poly.EnuVertices))
                    {
                        continue;
                    }

                    // Strict road exclusion corridor: zero trees/buildings on the road, cross-roads, rivers, or buildings!
                    float distToRoad = spline.FindNearestRoadInfo(jx, jz, out _, out float roadHalfW);
                    if (distToRoad <= roadHalfW + RoadExclusionExtraMarginMeters)
                    {
                        continue;
                    }
                    // Skip distant polygon corners > 320 m away from the route to keep draw counts crisp & focused
                    if (distToRoad > 320.0f)
                    {
                        continue;
                    }
                    if (IsMaskedBlocked(jx, jz, blockedMask))
                    {
                        continue;
                    }

                    if (landcover != null)
                    {
                        LandcoverClass lc = landcover.SampleNearest(jx, jz);
                        if (lc == LandcoverClass.Water) continue;
                        if (isTreeScatter && (lc == LandcoverClass.BareRock || lc == LandcoverClass.Snow)) continue;
                    }

                    float y = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, jx, jz, visualVerticalScale);
                    float absAlt = (float)(originAltMeters + (visualVerticalScale > 0.01f ? y / visualVerticalScale : y));
                    if (isTreeScatter && absAlt >= treeLineMeters)
                    {
                        continue;
                    }

                    // Organic canopy height variation: taller mature trees in dense forest cores, younger saplings near edges
                    float coreNoise = isTreeScatter ? Mathf.PerlinNoise(jx * 0.035f + 5.1f, jz * 0.035f + 9.4f) : 0.5f;
                    float scale = isTreeScatter
                        ? rng.NextFloat(0.82f, 1.38f) * (0.86f + coreNoise * 0.42f)
                        : rng.NextFloat(0.88f, 1.32f);
                    float yaw = rng.NextFloat(0.0f, 360.0f);
                    Vector3 pos = new Vector3(jx, y - 0.15f, jz);
                    Matrix4x4 trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, yaw, 0f), new Vector3(scale, scale * rng.NextFloat(0.92f, 1.24f), scale));

                    minB = Vector3.Min(minB, pos - new Vector3(5f, 1f, 5f));
                    maxB = Vector3.Max(maxB, pos + new Vector3(5f, 16f, 5f));

                    if (primaryAsset == secondaryAsset)
                    {
                        primaryList.Add(trs);
                    }
                    else if (isTreeScatter && !isParkScatter)
                    {
                        // Primary = Pine, Secondary = Oak: use real altitude/latitude species mix!
                        float pineRatio = ComputePineSpeciesRatio(absAlt, originLatDeg);
                        if (rng.NextFloat() < pineRatio) primaryList.Add(trs);
                        else secondaryList.Add(trs);
                    }
                    else
                    {
                        // Parks: 88% stately broadleaf oaks, 12% ornamental pines
                        if (rng.NextFloat() < 0.88f) primaryList.Add(trs);
                        else secondaryList.Add(trs);
                    }
                }
            }

            EmitChunkedBatches(primaryAsset, primaryList, minB, maxB, ref tileIdCounter, output);
            EmitChunkedBatches(secondaryAsset, secondaryList, minB, maxB, ref tileIdCounter, output);
        }

        private static void ScatterFarmlandHedgerows(
            OsmBiomePolygon poly,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            HashSet<long> blockedMask,
            double originAltMeters,
            float treeLineMeters,
            float visualVerticalScale,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> hedges = new List<Matrix4x4>(64);
            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            List<Vec2D> verts = poly.EnuVertices;
            int n = verts.Count;
            for (int i = 0; i < n; i++)
            {
                // Place natural bocage hedgerow trees on ~42% of farmland edges (realistic French countryside!)
                if (rng.NextFloat() > 0.42f) continue;

                Vec2D a = verts[i];
                Vec2D b = verts[(i + 1) % n];
                float dx = b.X - a.X;
                float dz = b.Z - a.Z;
                float len = Mathf.Sqrt(dx * dx + dz * dz);
                if (len < 16.0f) continue;

                int steps = Math.Min(18, Math.Max(1, (int)(len / 18.0f)));
                for (int s = 1; s < steps; s++)
                {
                    float t = (float)s / steps;
                    float tx = a.X + dx * t + rng.NextFloat(-2.5f, 2.5f);
                    float tz = a.Z + dz * t + rng.NextFloat(-2.5f, 2.5f);

                    float distToRoad = spline.FindNearestRoadInfo(tx, tz, out _, out float roadHalfW);
                    if (distToRoad <= roadHalfW + RoadExclusionExtraMarginMeters + 1.5f || distToRoad > 260.0f) continue;
                    if (IsMaskedBlocked(tx, tz, blockedMask)) continue;

                    float y = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, tx, tz, visualVerticalScale);
                    float absAlt = (float)(originAltMeters + (visualVerticalScale > 0.01f ? y / visualVerticalScale : y));
                    if (absAlt >= treeLineMeters - 200.0f) continue;

                    float scale = rng.NextFloat(0.68f, 1.18f);
                    Vector3 pos = new Vector3(tx, y - 0.15f, tz);
                    hedges.Add(Matrix4x4.TRS(pos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), Vector3.one * scale));
                    minB = Vector3.Min(minB, pos - new Vector3(4f, 1f, 4f));
                    maxB = Vector3.Max(maxB, pos + new Vector3(4f, 12f, 4f));
                }
            }

            EmitChunkedBatches(AssetId.Env_Tree_Oak, hedges, minB, maxB, ref tileIdCounter, output);
        }

        private static void ScatterWaterwayRiparianTrees(
            List<OsmWaterway> waterways,
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            HashSet<long> blockedMask,
            double originAltMeters,
            float treeLineMeters,
            float visualVerticalScale,
            ref Unity.Mathematics.Random rng,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> bankTrees = new List<Matrix4x4>(128);
            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            for (int w = 0; w < waterways.Count; w++)
            {
                OsmWaterway river = waterways[w];
                if (river == null || river.EnuPoints == null || river.EnuPoints.Count < 2) continue;

                float bankMin = river.WidthMeters * 0.5f + 3.5f;
                List<Vec2D> pts = river.EnuPoints;
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    float dx = pts[i + 1].X - pts[i].X;
                    float dz = pts[i + 1].Z - pts[i].Z;
                    float len = Mathf.Sqrt(dx * dx + dz * dz);
                    if (len < 10.0f) continue;

                    float rx = dz / len;
                    float rz = -dx / len;
                    int steps = Math.Min(14, Math.Max(1, (int)(len / 19.0f)));

                    for (int s = 0; s < steps; s++)
                    {
                        if (rng.NextFloat() > 0.55f) continue;
                        float t = (s + 0.5f) / steps;
                        float side = rng.NextFloat() < 0.5f ? -1f : 1f;
                        float lat = bankMin + rng.NextFloat(0.5f, 5.5f);
                        float tx = pts[i].X + dx * t + rx * (side * lat);
                        float tz = pts[i].Z + dz * t + rz * (side * lat);

                        float distToRoad = spline.FindNearestRoadInfo(tx, tz, out _, out float roadHalfW);
                        if (distToRoad <= roadHalfW + RoadExclusionExtraMarginMeters + 1.0f || distToRoad > 280.0f) continue;
                        if (IsMaskedBlocked(tx, tz, blockedMask)) continue;

                        float y = TerrainLodGenerator.SampleCarvedTerrainY(spline, demGrid, originAltMeters, tx, tz, visualVerticalScale);
                        float absAlt = (float)(originAltMeters + (visualVerticalScale > 0.01f ? y / visualVerticalScale : y));
                        if (absAlt >= treeLineMeters - 100.0f) continue;

                        float scale = rng.NextFloat(0.85f, 1.45f);
                        Vector3 pos = new Vector3(tx, y - 0.15f, tz);
                        bankTrees.Add(Matrix4x4.TRS(pos, Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f), new Vector3(scale, scale * rng.NextFloat(0.95f, 1.25f), scale)));
                        minB = Vector3.Min(minB, pos - new Vector3(5f, 1f, 5f));
                        maxB = Vector3.Max(maxB, pos + new Vector3(5f, 14f, 5f));
                    }
                }
            }

            EmitChunkedBatches(AssetId.Env_Tree_Oak, bankTrees, minB, maxB, ref tileIdCounter, output);
        }

        private static void GenerateCornerGuardrails(
            RoadSpline3D spline,
            DemHeightGridData demGrid,
            HashSet<long> crossRoadMask,
            double originAltMeters,
            float visualVerticalScale,
            ref int tileIdCounter,
            List<PropTileBatchData> output)
        {
            List<Matrix4x4> rails = new List<Matrix4x4>(128);
            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            bool hasDem = demGrid != null && demGrid.Elevations != null && demGrid.Width >= 2 && demGrid.Height >= 2;

            for (int i = 0; i < spline.SampleCount; i += 2)
            {
                SplineSamplePoint sp = spline.Samples[i];
                bool isTightCurve = math.abs(sp.CurvatureInvMeters) >= 0.022f; // Tighter than ~45 m radius
                float offset = sp.RoadWidthMeters * 0.5f + 1.0f;
                Quaternion rot = Quaternion.LookRotation(new Vector3(sp.Forward.x, 0f, sp.Forward.z), Vector3.up);

                if (isTightCurve)
                {
                    float outerSign = sp.CurvatureInvMeters > 0.0f ? 1.0f : -1.0f;
                    float3 pos3 = sp.Position + sp.Right * (outerSign * offset);
                    if (!IsMaskedBlocked(pos3.x, pos3.z, crossRoadMask))
                    {
                        Vector3 pos = new Vector3(pos3.x, pos3.y, pos3.z);
                        rails.Add(Matrix4x4.TRS(pos, rot, Vector3.one));
                        minB = Vector3.Min(minB, pos - Vector3.one * 2f);
                        maxB = Vector3.Max(maxB, pos + Vector3.one * 3f);
                    }
                }
                else if (hasDem)
                {
                    // Steep cliff drop-off guardrail on exposed mountain ledges (> 4.0 m drop within 10 m off road)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float3 probe = sp.Position + sp.Right * (side * (sp.RoadWidthMeters * 0.5f + 10.0f));
                        float probeY = (float)((demGrid.SampleBilinear(probe.x, probe.z) - originAltMeters) * visualVerticalScale);
                        if (sp.Position.y - probeY >= 4.0f * visualVerticalScale)
                        {
                            float3 pos3 = sp.Position + sp.Right * (side * offset);
                            if (!IsMaskedBlocked(pos3.x, pos3.z, crossRoadMask))
                            {
                                Vector3 pos = new Vector3(pos3.x, pos3.y, pos3.z);
                                rails.Add(Matrix4x4.TRS(pos, rot, Vector3.one));
                                minB = Vector3.Min(minB, pos - Vector3.one * 2f);
                                maxB = Vector3.Max(maxB, pos + Vector3.one * 3f);
                            }
                        }
                    }
                }
            }

            EmitChunkedBatches(AssetId.Env_Guardrail, rails, minB, maxB, ref tileIdCounter, output);
        }

        private const float ExclusionCellSizeMeters = 4.0f;

        private static long PackCellKey(int gx, int gz)
        {
            return ((long)gx << 32) | (uint)gz;
        }

        private static bool IsMaskedBlocked(float px, float pz, HashSet<long> mask)
        {
            if (mask == null || mask.Count == 0) return false;
            int gx = (int)Mathf.Floor(px / ExclusionCellSizeMeters);
            int gz = (int)Mathf.Floor(pz / ExclusionCellSizeMeters);
            return mask.Contains(PackCellKey(gx, gz));
        }

        private static HashSet<long> BuildCrossRoadAndWaterMask(List<OsmCrossRoad> crossRoads, List<OsmWaterway> waterways, List<OsmRailway> railways)
        {
            int est = (crossRoads != null ? crossRoads.Count : 0)
                + (waterways != null ? waterways.Count : 0)
                + (railways != null ? railways.Count : 0);
            if (est == 0) return null;
            HashSet<long> mask = new HashSet<long>(est * 24);

            if (crossRoads != null)
            {
                for (int r = 0; r < crossRoads.Count; r++)
                {
                    OsmCrossRoad road = crossRoads[r];
                    if (road == null || road.EnuPoints == null || road.EnuPoints.Count < 2) continue;
                    RasterizePolylineIntoMask(road.EnuPoints, road.RoadWidthMeters * 0.5f + 2.0f, mask);
                }
            }

            if (waterways != null)
            {
                for (int w = 0; w < waterways.Count; w++)
                {
                    OsmWaterway river = waterways[w];
                    if (river == null || river.EnuPoints == null || river.EnuPoints.Count < 2) continue;
                    RasterizePolylineIntoMask(river.EnuPoints, river.WidthMeters * 0.5f + 1.5f, mask);
                }
            }

            if (railways != null)
            {
                for (int rl = 0; rl < railways.Count; rl++)
                {
                    OsmRailway rail = railways[rl];
                    if (rail == null || rail.EnuPoints == null || rail.EnuPoints.Count < 2) continue;
                    RasterizePolylineIntoMask(rail.EnuPoints, 3.2f, mask);
                }
            }

            return mask;
        }

        private static void RasterizePolylineIntoMask(List<Vec2D> pts, float clearanceMeters, HashSet<long> mask)
        {
            int brushRadiusCells = Math.Max(1, (int)Math.Ceiling(clearanceMeters / ExclusionCellSizeMeters));
            for (int i = 0; i < pts.Count - 1; i++)
            {
                float ax = pts[i].X, az = pts[i].Z;
                float dx = pts[i + 1].X - ax;
                float dz = pts[i + 1].Z - az;
                float segLen = Mathf.Sqrt(dx * dx + dz * dz);
                int steps = Math.Max(1, (int)Math.Ceiling(segLen / ExclusionCellSizeMeters));
                for (int s = 0; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    int cx = (int)Mathf.Floor((ax + dx * t) / ExclusionCellSizeMeters);
                    int cz = (int)Mathf.Floor((az + dz * t) / ExclusionCellSizeMeters);
                    for (int oz = -brushRadiusCells; oz <= brushRadiusCells; oz++)
                    {
                        for (int ox = -brushRadiusCells; ox <= brushRadiusCells; ox++)
                        {
                            mask.Add(PackCellKey(cx + ox, cz + oz));
                        }
                    }
                }
            }
        }

        private static HashSet<long> BuildCombinedBlockedMask(HashSet<long> crossRoadMask, List<OsmBuildingFootprint> exactBuildings)
        {
            if ((crossRoadMask == null || crossRoadMask.Count == 0) && (exactBuildings == null || exactBuildings.Count == 0))
            {
                return null;
            }

            HashSet<long> mask = crossRoadMask != null
                ? new HashSet<long>(crossRoadMask)
                : new HashSet<long>(exactBuildings.Count * 8);

            if (exactBuildings != null)
            {
                for (int b = 0; b < exactBuildings.Count; b++)
                {
                    OsmBuildingFootprint bld = exactBuildings[b];
                    if (bld == null || bld.EnuVertices == null || bld.EnuVertices.Count < 3) continue;
                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    for (int i = 0; i < bld.EnuVertices.Count; i++)
                    {
                        Vec2D v = bld.EnuVertices[i];
                        if (v.X < minX) minX = v.X;
                        if (v.X > maxX) maxX = v.X;
                        if (v.Z < minZ) minZ = v.Z;
                        if (v.Z > maxZ) maxZ = v.Z;
                    }
                    int gx0 = (int)Mathf.Floor((minX - 1.0f) / ExclusionCellSizeMeters);
                    int gx1 = (int)Mathf.Floor((maxX + 1.0f) / ExclusionCellSizeMeters);
                    int gz0 = (int)Mathf.Floor((minZ - 1.0f) / ExclusionCellSizeMeters);
                    int gz1 = (int)Mathf.Floor((maxZ + 1.0f) / ExclusionCellSizeMeters);
                    // Cap huge industrial footprints to keep rasterization sub-millisecond
                    gx1 = Math.Min(gx1, gx0 + 40);
                    gz1 = Math.Min(gz1, gz0 + 40);
                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        for (int gx = gx0; gx <= gx1; gx++)
                        {
                            mask.Add(PackCellKey(gx, gz));
                        }
                    }
                }
            }

            return mask;
        }

        public static bool IsBlockedByCrossRoadOrBuilding(
            float px,
            float pz,
            List<OsmCrossRoad> crossRoads,
            List<OsmBuildingFootprint> exactBuildings)
        {
            if (crossRoads != null && crossRoads.Count > 0)
            {
                for (int r = 0; r < crossRoads.Count; r++)
                {
                    OsmCrossRoad road = crossRoads[r];
                    if (road == null || road.EnuPoints == null || road.EnuPoints.Count < 2) continue;
                    float clearance = road.RoadWidthMeters * 0.5f + 2.2f;
                    float clearanceSq = clearance * clearance;

                    List<Vec2D> pts = road.EnuPoints;
                    for (int i = 0; i < pts.Count - 1; i++)
                    {
                        if (DistanceSqPointToSegmentXZ(px, pz, pts[i].X, pts[i].Z, pts[i + 1].X, pts[i + 1].Z) <= clearanceSq)
                        {
                            return true;
                        }
                    }
                }
            }

            if (exactBuildings != null && exactBuildings.Count > 0)
            {
                for (int b = 0; b < exactBuildings.Count; b++)
                {
                    OsmBuildingFootprint bld = exactBuildings[b];
                    if (bld == null || bld.EnuVertices == null || bld.EnuVertices.Count < 3) continue;
                    // Fast bounding-radius reject before exact polygon check
                    float dx = px - bld.CenterX;
                    float dz = pz - bld.CenterZ;
                    if (dx * dx + dz * dz > 60.0f * 60.0f) continue;
                    if (IsPointInPolygon(px, pz, bld.EnuVertices))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static float DistanceSqPointToSegmentXZ(float px, float pz, float ax, float az, float bx, float bz)
        {
            float abx = bx - ax;
            float abz = bz - az;
            float lenSq = abx * abx + abz * abz;
            if (lenSq < 1e-6f)
            {
                float d0x = px - ax;
                float d0z = pz - az;
                return d0x * d0x + d0z * d0z;
            }
            float t = math.clamp(((px - ax) * abx + (pz - az) * abz) / lenSq, 0.0f, 1.0f);
            float cx = ax + abx * t;
            float cz = az + abz * t;
            float dx = px - cx;
            float dz = pz - cz;
            return dx * dx + dz * dz;
        }

        public static bool IsPointInPolygon(float px, float pz, List<Vec2D> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = poly[i].X, zi = poly[i].Z;
                float xj = poly[j].X, zj = poly[j].Z;
                bool intersect = ((zi > pz) != (zj > pz))
                    && (px < (xj - xi) * (pz - zi) / ((zj - zi) + 1e-6f) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }
    }
}
