using System;
using System.Collections.Generic;
using NUnit.Framework;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Presentation.Gamification;
using Velo.Procedural.Biomes;
using Velo.Procedural.Meshes;
using Velo.Procedural.Services;
using Velo.Procedural.Spline;

namespace Velo.Tests.EditMode
{
    public sealed class GlobalLandcoverAndTopologyTests
    {
        [Test]
        public void SatelliteClassifier_DistinguishesGlobalBiomesAccurately()
        {
            // 1. Steep cliff (> 25 deg slope) -> BareRock regardless of green color
            Assert.AreEqual(
                LandcoverClass.BareRock,
                SatelliteLandcoverService.ClassifyCell(40, 85, 35, true, altitudeMeters: 900f, slopeMagnitude: 0.62f, absLatitudeDeg: 45.0));

            // 2. High alpine summit above snowline (45 deg lat snowline ~2520 m) -> Snow
            Assert.AreEqual(
                LandcoverClass.Snow,
                SatelliteLandcoverService.ClassifyCell(210, 215, 220, true, altitudeMeters: 2700f, slopeMagnitude: 0.22f, absLatitudeDeg: 45.0));

            // 3. Above alpine treeline (~1970 m at 45 deg lat, e.g. Mont Ventoux summit) -> BareRock
            Assert.AreEqual(
                LandcoverClass.BareRock,
                SatelliteLandcoverService.ClassifyCell(160, 155, 145, true, altitudeMeters: 2050f, slopeMagnitude: 0.18f, absLatitudeDeg: 44.17));

            // 4. Dense dark forest canopy below treeline -> Forest
            Assert.AreEqual(
                LandcoverClass.Forest,
                SatelliteLandcoverService.ClassifyCell(36, 74, 30, true, altitudeMeters: 850f, slopeMagnitude: 0.12f, absLatitudeDeg: 45.0));

            // 5. Lake / sea deep blue on flat ground -> Water
            Assert.AreEqual(
                LandcoverClass.Water,
                SatelliteLandcoverService.ClassifyCell(26, 62, 118, true, altitudeMeters: 400f, slopeMagnitude: 0.02f, absLatitudeDeg: 46.0));

            // 6. Grey urban roof / concrete on buildable ground -> RuralBuilding (promoted to Urban in clusters)
            Assert.AreEqual(
                LandcoverClass.RuralBuilding,
                SatelliteLandcoverService.ClassifyCell(148, 146, 144, true, altitudeMeters: 60f, slopeMagnitude: 0.03f, absLatitudeDeg: 48.86));

            // 7. Warm European terracotta roof -> RuralBuilding
            Assert.AreEqual(
                LandcoverClass.RuralBuilding,
                SatelliteLandcoverService.ClassifyCell(162, 108, 84, true, altitudeMeters: 210f, slopeMagnitude: 0.04f, absLatitudeDeg: 43.3));

            // 8. Sahara desert / arid open plateau -> OpenField (not fake forest, not building)
            Assert.AreEqual(
                LandcoverClass.OpenField,
                SatelliteLandcoverService.ClassifyCell(208, 178, 132, true, altitudeMeters: 420f, slopeMagnitude: 0.05f, absLatitudeDeg: 25.0));

            // 9. Latitude adaptation: Equatorial treeline > Alps treeline > Arctic treeline
            float eqTree = SatelliteLandcoverService.ComputeTreeLineMeters(0.0);
            float alpTree = SatelliteLandcoverService.ComputeTreeLineMeters(45.0);
            float norTree = SatelliteLandcoverService.ComputeTreeLineMeters(66.0);
            Assert.Greater(eqTree, alpTree + 1500f);
            Assert.Greater(alpTree, norTree + 700f);
        }

        [Test]
        public void DemHeightGrid_ComputesAccurateSlopeMagnitude()
        {
            // Plane rising 100 m along +X over 200 m => slope = 0.50 m/m
            int w = 10, h = 10;
            float cell = 50f;
            float[] elev = new float[w * h];
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    elev[z * w + x] = 500f + (x * cell) * 0.50f;
                }
            }

            DemHeightGridData grid = new DemHeightGridData
            {
                OriginLatDeg = 45.0,
                OriginLonDeg = 6.0,
                MinX = 0f,
                MinZ = 0f,
                CellSizeMeters = cell,
                Width = w,
                Height = h,
                Elevations = elev
            };

            float slope = grid.SampleSlopeMagnitude(200f, 200f);
            Assert.AreEqual(0.50f, slope, 0.02f);
        }

        [Test]
        public void BiomePropScatter_HonorsRealWorldLandcover_UrbanCliffWaterAndForest()
        {
            // Build a clean straight 600 m road along +Z
            RoutePackage pkg = BuildStraightPackage(600, originAlt: 250.0);
            RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _);
            try
            {
                // Case A: Pure Urban City (Paris-like) -> spawns Env_Building_Urban, zero pines
                pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.Urban, fromSatellite: true);
                List<PropTileBatchData> urbanBatches = BiomePropScatter.GeneratePropBatches(pkg, spline, 250.0);
                int urbanBuildings = CountAsset(urbanBatches, AssetId.Env_Building_Urban);
                int urbanPines = CountAsset(urbanBatches, AssetId.Env_Tree_Pine);
                Assert.Greater(urbanBuildings, 5, "Urban landcover must generate urban buildings.");
                Assert.AreEqual(0, urbanPines, "Urban landcover must not spawn mountain pines.");

                // Case B: Pure Water (causeway / lake) -> zero trees, zero buildings, zero rocks
                pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.Water, fromSatellite: true);
                List<PropTileBatchData> waterBatches = BiomePropScatter.GeneratePropBatches(pkg, spline, 250.0);
                Assert.AreEqual(0, CountAsset(waterBatches, AssetId.Env_Tree_Pine));
                Assert.AreEqual(0, CountAsset(waterBatches, AssetId.Env_Tree_Oak));
                Assert.AreEqual(0, CountAsset(waterBatches, AssetId.Env_Building_Urban));
                Assert.AreEqual(0, CountAsset(waterBatches, AssetId.Env_Building_Rural));
                Assert.AreEqual(0, CountAsset(waterBatches, AssetId.Env_Rock_Alpine));

                // Case C: Pure BareRock steep cliff -> rocks only, zero trees & zero buildings
                pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.BareRock, fromSatellite: true);
                List<PropTileBatchData> cliffBatches = BiomePropScatter.GeneratePropBatches(pkg, spline, 250.0);
                Assert.Greater(CountAsset(cliffBatches, AssetId.Env_Rock_Alpine), 10, "BareRock cliffs must spawn alpine rocks.");
                Assert.AreEqual(0, CountAsset(cliffBatches, AssetId.Env_Tree_Pine));
                Assert.AreEqual(0, CountAsset(cliffBatches, AssetId.Env_Tree_Oak));
                Assert.AreEqual(0, CountAsset(cliffBatches, AssetId.Env_Building_Urban));

                // Case D: Pure Forest below treeline -> dense trees, zero buildings
                pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.Forest, fromSatellite: true);
                List<PropTileBatchData> forestBatches = BiomePropScatter.GeneratePropBatches(pkg, spline, 250.0);
                int forestTrees = CountAsset(forestBatches, AssetId.Env_Tree_Pine) + CountAsset(forestBatches, AssetId.Env_Tree_Oak);
                Assert.Greater(forestTrees, 30, "Forest landcover below treeline must spawn dense woodland.");
                Assert.AreEqual(0, CountAsset(forestBatches, AssetId.Env_Building_Urban));

                // Verify strict road exclusion corridor on every placed prop
                for (int b = 0; b < urbanBatches.Count; b++)
                {
                    PropTileBatchData batch = urbanBatches[b];
                    if (batch.AssetId == AssetId.Env_Guardrail) continue;
                    for (int m = 0; m < batch.Count; m++)
                    {
                        var pos = batch.Matrices[m].GetColumn(3);
                        float dist = spline.FindNearestRoadInfo(pos.x, pos.z, out _, out float halfW);
                        Assert.Greater(dist, halfW + BiomePropScatter.RoadExclusionExtraMarginMeters - 0.01f);
                    }
                }
            }
            finally
            {
                spline.Dispose();
            }
        }

        private static RoutePackage BuildStraightPackage(int lengthMeters, double originAlt)
        {
            List<GeoPoint> pts = new List<GeoPoint>();
            double baseLat = 45.0;
            double baseLon = 6.0;
            for (int m = 0; m <= lengthMeters; m += 20)
            {
                pts.Add(new GeoPoint(baseLat + m / 111320.0, baseLon, originAlt));
            }

            RoutePackage pkg = GpxRouteImporter.BuildBasePackage("GlobalLandcoverTest", pts);
            pkg.DemGrid = new DemHeightGridData
            {
                OriginLatDeg = baseLat,
                OriginLonDeg = baseLon,
                MinX = -400f,
                MinZ = -400f,
                CellSizeMeters = 50f,
                Width = 24,
                Height = 28,
                Elevations = new float[24 * 28]
            };
            for (int i = 0; i < pkg.DemGrid.Elevations.Length; i++)
            {
                pkg.DemGrid.Elevations[i] = (float)originAlt;
            }
            return pkg;
        }

        private static LandcoverGridData MakeUniformLandcover(LandcoverClass cls, bool fromSatellite)
        {
            int w = 24, h = 28;
            byte[] arr = new byte[w * h];
            for (int i = 0; i < arr.Length; i++)
            {
                arr[i] = (byte)cls;
            }
            return new LandcoverGridData
            {
                MinX = -400f,
                MinZ = -400f,
                CellSizeMeters = 50f,
                Width = w,
                Height = h,
                FromSatellite = fromSatellite,
                Classes = arr
            };
        }

        private static int CountAsset(List<PropTileBatchData> batches, AssetId id)
        {
            int total = 0;
            for (int i = 0; i < batches.Count; i++)
            {
                if (batches[i].AssetId == id) total += batches[i].Count;
            }
            return total;
        }

        [Test]
        public void OsmOverpassGeomParser_ExtractsExactBuildingHeights_RoadWidths_AndFarmland_AndExtrudes3D()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 400.0);
            string geomJson = @"{
  ""elements"": [
    {
      ""type"": ""way"", ""id"": 1,
      ""geometry"": [ { ""lat"": 45.0000, ""lon"": 6.0000 }, { ""lat"": 45.0015, ""lon"": 6.0000 } ],
      ""tags"": { ""highway"": ""secondary"", ""surface"": ""asphalt"" }
    },
    {
      ""type"": ""way"", ""id"": 2,
      ""geometry"": [
        { ""lat"": 45.0005, ""lon"": 6.0003 },
        { ""lat"": 45.0005, ""lon"": 6.0005 },
        { ""lat"": 45.0006, ""lon"": 6.0005 },
        { ""lat"": 45.0006, ""lon"": 6.0003 },
        { ""lat"": 45.0005, ""lon"": 6.0003 }
      ],
      ""tags"": { ""building"": ""apartments"", ""height"": ""18 m"" }
    },
    {
      ""type"": ""way"", ""id"": 3,
      ""geometry"": [
        { ""lat"": 45.0010, ""lon"": 5.9994 },
        { ""lat"": 45.0010, ""lon"": 5.9996 },
        { ""lat"": 45.0011, ""lon"": 5.9996 },
        { ""lat"": 45.0011, ""lon"": 5.9994 }
      ],
      ""tags"": { ""building"": ""house"", ""building:levels"": ""2"" }
    },
    {
      ""type"": ""way"", ""id"": 4,
      ""geometry"": [
        { ""lat"": 45.0002, ""lon"": 6.0010 },
        { ""lat"": 45.0002, ""lon"": 6.0020 },
        { ""lat"": 45.0012, ""lon"": 6.0020 },
        { ""lat"": 45.0012, ""lon"": 6.0010 }
      ],
      ""tags"": { ""landuse"": ""farmland"" }
    }
  ]
}";

            int ways = OsmOverpassParser.ParseIntoPackage(geomJson, pkg);
            Assert.AreEqual(4, ways);
            Assert.IsTrue(pkg.RoadSegments.Exists(r => Math.Abs(r.RoadWidthMeters - 7.6f) < 0.05f), "Secondary highway width should be 7.6 m.");
            Assert.AreEqual(2, pkg.Buildings.Count, "Both exact OSM buildings must be extracted.");
            Assert.IsTrue(pkg.Buildings.Exists(b => b.IsUrban && !b.HasPitchedRoof && Math.Abs(b.HeightMeters - 18.0f) < 0.1f));
            Assert.IsTrue(pkg.Buildings.Exists(b => !b.IsUrban && b.HasPitchedRoof && b.HeightMeters > 6.5f && b.HeightMeters < 8.0f));
            Assert.IsTrue(pkg.BiomePolygons.Exists(p => p.Kind == BiomeKind.Farmland), "Farmland zone must be classified distinctly from forest.");

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.65f))
            {
                List<GeneratedBuildingBatch> meshes = OsmBuildingMeshBuilder.BuildAll(pkg, spline, 400.0, visualVerticalScale: 1.65f);
                Assert.GreaterOrEqual(meshes.Count, 2, "Expected extruded 3D wall & roof meshes for exact OSM buildings.");
                for (int i = 0; i < meshes.Count; i++)
                {
                    Assert.GreaterOrEqual(meshes[i].Mesh.vertexCount, 4);
                    Assert.GreaterOrEqual(meshes[i].Mesh.triangles.Length, 6);
                    UnityEngine.Object.DestroyImmediate(meshes[i].Mesh);
                }
            }
        }

        [Test]
        public void RoadSpline3D_VisualReliefExaggeration_Amplifies3DSlope_WhilePreservingExactPhysicsGrade()
        {
            List<GeoPoint> climbPts = new List<GeoPoint>();
            // 500 m climb at exact 8.0% grade (+40 m elevation gain)
            for (int m = 0; m <= 500; m += 25)
            {
                climbPts.Add(new GeoPoint(45.0 + m / 111320.0, 6.0, 500.0 + m * 0.08));
            }
            RoutePackage pkg = GpxRouteImporter.BuildBasePackage("ClimbReliefTest", climbPts);

            using (RoadSpline3D realSpline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            using (RoadSpline3D amplifiedSpline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.65f))
            {
                var realMid = realSpline.SampleInterpolated(250.0);
                var ampMid = amplifiedSpline.SampleInterpolated(250.0);

                // Visual 3D Y elevation is 1.65x more pronounced on screen
                Assert.AreEqual(realMid.Position.y * 1.65f, ampMid.Position.y, 0.35f);
                // True physical grade & altitude remain 100% authentic for 60 Hz physics & smart trainer!
                Assert.AreEqual(realMid.Grade, ampMid.Grade, 0.004f);
                Assert.AreEqual(realMid.AltitudeMeters, ampMid.AltitudeMeters, 0.25f);
            }
        }

        [Test]
        public void OsmOverpassStructuralParser_HandlesNestedBoundsWithoutBleeding_AndExtractsCrossRoads()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 400.0);
            // Exact real Overpass FR `out tags geom qt;` format including nested `"bounds": {...}`
            string realOverpassJson = @"{
  ""version"": 0.6,
  ""elements"": [
    {
      ""type"": ""way"",
      ""id"": 101,
      ""bounds"": { ""minlat"": 45.0005, ""minlon"": 5.9990, ""maxlat"": 45.0005, ""maxlon"": 6.0010 },
      ""geometry"": [
        { ""lat"": 45.0005, ""lon"": 5.9990 },
        { ""lat"": 45.0005, ""lon"": 6.0000 },
        { ""lat"": 45.0005, ""lon"": 6.0010 }
      ],
      ""tags"": { ""highway"": ""residential"", ""surface"": ""asphalt"", ""name"": ""Rue Traversière"" }
    },
    {
      ""type"": ""way"",
      ""id"": 102,
      ""bounds"": { ""minlat"": 45.0008, ""minlon"": 6.0002, ""maxlat"": 45.0010, ""maxlon"": 6.0004 },
      ""geometry"": [
        { ""lat"": 45.0008, ""lon"": 6.0002 },
        { ""lat"": 45.0008, ""lon"": 6.0004 },
        { ""lat"": 45.0010, ""lon"": 6.0004 },
        { ""lat"": 45.0010, ""lon"": 6.0002 },
        { ""lat"": 45.0008, ""lon"": 6.0002 }
      ],
      ""tags"": { ""building"": ""yes"", ""height"": ""12"" }
    },
    {
      ""type"": ""way"",
      ""id"": 103,
      ""bounds"": { ""minlat"": 45.0012, ""minlon"": 5.9992, ""maxlat"": 45.0012, ""maxlon"": 6.0008 },
      ""geometry"": [
        { ""lat"": 45.0012, ""lon"": 5.9992 },
        { ""lat"": 45.0012, ""lon"": 6.0008 }
      ],
      ""tags"": { ""highway"": ""track"", ""surface"": ""gravel"" }
    }
  ]
}";

            int ways = OsmOverpassParser.ParseIntoPackage(realOverpassJson, pkg);
            Assert.AreEqual(3, ways);
            Assert.AreEqual(1, pkg.Buildings.Count, "Exactly 1 building must be extracted without bleeding from nested bounds.");
            Assert.AreEqual(12.0f, pkg.Buildings[0].HeightMeters, 0.05f);
            Assert.GreaterOrEqual(pkg.CrossRoads.Count, 2, "Both asphalt & gravel intersecting cross-roads must be extracted.");
            Assert.IsTrue(pkg.CrossRoads.Exists(r => r.Surface == RoadSurfaceType.Asphalt));
            Assert.IsTrue(pkg.CrossRoads.Exists(r => r.Surface == RoadSurfaceType.Gravel));
        }

        [Test]
        public void OsmBuildingMeshBuilder_ExtrudesConcaveLShapedBuilding_WithExactHeightAndFootprint()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 300.0);
            // Concave L-shaped building 20m right of road, 14m tall
            pkg.Buildings.Add(new OsmBuildingFootprint
            {
                HeightMeters = 14.0f,
                IsUrban = true,
                HasPitchedRoof = false,
                CenterX = 28f,
                CenterZ = 100f,
                EnuVertices = new List<Vec2D>
                {
                    new Vec2D(20f, 90f),
                    new Vec2D(36f, 90f),
                    new Vec2D(36f, 96f),
                    new Vec2D(26f, 96f),
                    new Vec2D(26f, 110f),
                    new Vec2D(20f, 110f)
                }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                List<GeneratedBuildingBatch> batches = OsmBuildingMeshBuilder.BuildAll(pkg, spline, 300.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(2, batches.Count, "Expected urban wall batch and ear-clipped flat roof batch.");

                GeneratedBuildingBatch walls = batches.Find(b => b.Name.Contains("Walls"));
                GeneratedBuildingBatch roofs = batches.Find(b => b.Name.Contains("Roofs"));
                Assert.IsNotNull(walls);
                Assert.IsNotNull(roofs);

                // Exact height check: flat terrain is at y = 0, walls reach 14.0 m and urban rooftop parapet reaches 14.45 m
                Assert.AreEqual(14.0f, walls.Mesh.bounds.max.y, 0.15f);
                Assert.AreEqual(14.45f, roofs.Mesh.bounds.max.y, 0.15f);
                // 6-vertex L-shape ear-clips into 4 roof triangles (12 indices) + 6 parapet quads (36 indices) = 48 indices
                Assert.GreaterOrEqual(roofs.Mesh.triangles.Length, 12);

                for (int i = 0; i < batches.Count; i++)
                {
                    UnityEngine.Object.DestroyImmediate(batches[i].Mesh);
                }
            }
        }

        [Test]
        public void CrossRoadMeshBuilder_ExtrudesIntersectingRoadsWithoutZFighting_AndBlocksProps()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 250.0);
            // Perpendicular street crossing the main road at Z = 120 m, from X = -80 m to X = +80 m
            pkg.CrossRoads.Add(new OsmCrossRoad
            {
                Surface = RoadSurfaceType.Asphalt,
                RoadWidthMeters = 6.0f,
                EnuPoints = new List<Vec2D>
                {
                    new Vec2D(-80f, 120f),
                    new Vec2D(0f, 120f),
                    new Vec2D(80f, 120f)
                }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                List<GeneratedCrossRoadBatch> batches = CrossRoadMeshBuilder.BuildAll(pkg, spline, 250.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(1, batches.Count);
                Assert.AreEqual(AssetId.Road_Asphalt, batches[0].SurfaceAssetId);
                Assert.Greater(batches[0].Mesh.vertexCount, 64, "160 m cross-road should densify into smooth terrain-hugging segments.");

                // Verify intersection vertices stay below main road crown (+0.05 m) so zero Z-fighting occurs
                UnityEngine.Vector3[] verts = batches[0].Mesh.vertices;
                bool checkedIntersection = false;
                for (int i = 0; i < verts.Length; i++)
                {
                    if (Math.Abs(verts[i].x) < 2.0f && Math.Abs(verts[i].z - 120f) < 3.5f && verts[i].y > -0.2f)
                    {
                        Assert.Less(verts[i].y, 0.04f, "Cross-road deck at intersection must sit cleanly below main road crown (+0.05 m).");
                        checkedIntersection = true;
                    }
                }
                Assert.IsTrue(checkedIntersection, "Expected cross-road vertices passing through the intersection.");

                // Verify prop scatter exclusion prevents trees/props on cross-roads
                Assert.IsTrue(BiomePropScatter.IsBlockedByCrossRoadOrBuilding(40f, 120f, pkg.CrossRoads, pkg.Buildings));
                Assert.IsFalse(BiomePropScatter.IsBlockedByCrossRoadOrBuilding(40f, 150f, pkg.CrossRoads, pkg.Buildings));

                UnityEngine.Object.DestroyImmediate(batches[0].Mesh);
            }
        }

        [Test]
        public void MvtVectorTileDecoder_DecodesBuildingHeightAndCrossRoad_FromBinaryProtobuf()
        {
            // Build a minimal valid MVT v2.1 binary tile covering our 45.0, 6.0 test route at z=14
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 300.0);
            var tiles = OsmOverpassService.CollectTrackMvtTiles(pkg.TrackPoints, zoom: 14, maxTiles: 4);
            Assert.GreaterOrEqual(tiles.Count, 1);
            int tx = tiles[0].tx;
            int ty = tiles[0].ty;

            // Compute exact tile pixel of origin (45.0, 6.0)
            int n = 1 << 14;
            int origPx = (int)Math.Round(((6.0 + 180.0) / 360.0 * n - tx) * 4096.0);
            double latRad = 45.0 * Math.PI / 180.0;
            int origPy = (int)Math.Round(((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) * 0.5 * n - ty) * 4096.0);

            // Helper to encode protobuf fields
            byte[] tileBytes = BuildSyntheticMvtTile(origPx, origPy);
            int extracted = MvtVectorTileDecoder.DecodeTileIntoPackage(tileBytes, 14, tx, ty, pkg);
            Assert.GreaterOrEqual(extracted, 2, "Expected MVT decoder to extract both building and cross-road.");
            Assert.GreaterOrEqual(pkg.Buildings.Count, 1);
            Assert.AreEqual(14.0f, pkg.Buildings[0].HeightMeters, 0.1f);
            Assert.IsTrue(pkg.Buildings[0].IsUrban);
            Assert.GreaterOrEqual(pkg.CrossRoads.Count, 1);
            Assert.AreEqual(RoadSurfaceType.Asphalt, pkg.CrossRoads[0].Surface);
        }

        [Test]
        public void OsmBuildingMeshBuilder_GeneratesOverhangingGabledRoof_AndOptionBHybridCustomHouses()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 200.0);
            // Rectangular 12 m x 8 m village house 25 m right of road
            pkg.Buildings.Add(new OsmBuildingFootprint
            {
                HeightMeters = 6.2f,
                IsUrban = false,
                HasPitchedRoof = true,
                HexColor = "#e6d8c3",
                CenterX = 25f,
                CenterZ = 100f,
                EnuVertices = new List<Vec2D>
                {
                    new Vec2D(19f, 96f),
                    new Vec2D(31f, 96f),
                    new Vec2D(31f, 104f),
                    new Vec2D(19f, 104f)
                }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                // Mode 1: AAA Architectural procedural facade + overhanging 2-slope gabled roof
                List<GeneratedBuildingBatch> procedural = OsmBuildingMeshBuilder.BuildAll(pkg, spline, 200.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(2, procedural.Count);
                GeneratedBuildingBatch walls = procedural.Find(b => !b.IsRoofBatch);
                GeneratedBuildingBatch roofs = procedural.Find(b => b.IsRoofBatch);
                Assert.IsNotNull(walls);
                Assert.IsNotNull(roofs);
                // Roof eaves overhang past the 12 m wall span (> 12.6 m) and rise cleanly above eave height (6.2 m)
                Assert.Greater(roofs.Mesh.bounds.size.x, 12.5f, "Gabled roof should include realistic overhanging eaves.");
                Assert.Greater(roofs.Mesh.bounds.max.y, 7.6f, "Gabled roof ridge should rise visibly above 6.2 m eaves.");
                Assert.AreEqual(walls.Mesh.vertexCount, walls.Mesh.colors.Length, "Per-building architectural vertex colors required.");
                for (int i = 0; i < procedural.Count; i++) UnityEngine.Object.DestroyImmediate(procedural[i].Mesh);

                // Mode 2 (Option B Hybrid): when user custom 3D house models exist, simple rural house matches exact parcel transform
                List<UnityEngine.Matrix4x4> hybridTransforms = new List<UnityEngine.Matrix4x4>();
                List<GeneratedBuildingBatch> hybridRemaining = OsmBuildingMeshBuilder.BuildAll(
                    pkg, spline, 200.0, visualVerticalScale: 1.0f,
                    deferSimpleRuralToCustomModels: true,
                    customRuralModelSize: new UnityEngine.Vector3(8f, 7.2f, 6f),
                    outCustomRuralTransforms: hybridTransforms);
                Assert.AreEqual(1, hybridTransforms.Count, "Simple rural house should emit 1 oriented/scaled custom 3D model transform.");
                Assert.AreEqual(0, hybridRemaining.Count, "House deferred to CustomModels must not double-extrude.");
                UnityEngine.Vector3 placedPos = hybridTransforms[0].GetColumn(3);
                Assert.AreEqual(25f, placedPos.x, 0.25f);
                Assert.AreEqual(100f, placedPos.z, 0.25f);
            }
        }

        [Test]
        public void WaterwayMeshBuilder_AndOrganicForestScatter_Generate3DRiverAndLowlandBroadleafWoods()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 160.0);
            // River crossing perpendicular under the main road at Z = 150 m
            pkg.Waterways.Add(new OsmWaterway
            {
                WidthMeters = 8.0f,
                EnuPoints = new List<Vec2D>
                {
                    new Vec2D(-90f, 150f),
                    new Vec2D(0f, 150f),
                    new Vec2D(90f, 150f)
                }
            });

            // Lowland forest polygon (160 m ASL -> predominantly deciduous Oak)
            pkg.BiomePolygons.Add(new OsmBiomePolygon
            {
                Kind = BiomeKind.Forest,
                EnuVertices = new List<Vec2D>
                {
                    new Vec2D(15f, 20f),
                    new Vec2D(140f, 20f),
                    new Vec2D(140f, 120f),
                    new Vec2D(15f, 120f)
                }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                GeneratedWaterwayBatch river = WaterwayMeshBuilder.BuildAll(pkg, spline, 160.0, visualVerticalScale: 1.0f);
                Assert.IsNotNull(river);
                Assert.AreEqual(AssetId.Env_Water_Surface, river.SurfaceAssetId);
                Assert.Greater(river.Mesh.vertexCount, 40);

                // Under main road bridge (x ~ 0), river dips cleanly below road crown (< 0)
                bool checkedUnderBridge = false;
                UnityEngine.Vector3[] verts = river.Mesh.vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    if (Math.Abs(verts[i].x) < 1.5f && Math.Abs(verts[i].z - 150f) < 5.0f)
                    {
                        Assert.Less(verts[i].y, 0.0f, "River must dip beneath main road bridge to avoid Z-fighting.");
                        checkedUnderBridge = true;
                    }
                }
                Assert.IsTrue(checkedUnderBridge);
                UnityEngine.Object.DestroyImmediate(river.Mesh);

                // Lowland forest + riparian banks should produce lush Oaks (> Pines)
                List<PropTileBatchData> props = BiomePropScatter.GeneratePropBatches(pkg, spline, 160.0);
                int oaks = CountAsset(props, AssetId.Env_Tree_Oak);
                int pines = CountAsset(props, AssetId.Env_Tree_Pine);
                Assert.Greater(oaks, 20, "Lowland forest + riparian riverbanks must generate lush oaks.");
                Assert.Greater(oaks, pines, "Lowland European valley should favor deciduous oaks over alpine pines.");
            }
        }

        [Test]
        public void BuildingCategories_CarvedRiverbeds_TerrainSoils_And3DRailways_GenerateCleanly()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 150.0);
            pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.Urban, fromSatellite: true);
            pkg.Railways.Add(new OsmRailway
            {
                EnuPoints = new List<Vec2D> { new Vec2D(-60f, 110f), new Vec2D(0f, 110f), new Vec2D(60f, 110f) }
            });
            pkg.Waterways.Add(new OsmWaterway
            {
                WidthMeters = 8.0f,
                EnuPoints = new List<Vec2D> { new Vec2D(40f, 40f), new Vec2D(40f, 180f) }
            });
            pkg.Buildings.Add(new OsmBuildingFootprint
            {
                Category = OsmBuildingCategory.Church,
                HeightMeters = 17.5f,
                IsUrban = false,
                HasPitchedRoof = true,
                CenterX = 28f,
                CenterZ = 80f,
                EnuVertices = new List<Vec2D>
                {
                    new Vec2D(22f, 74f), new Vec2D(34f, 74f), new Vec2D(34f, 86f), new Vec2D(22f, 86f)
                }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                // 1. 3D Railways -> Ballast + Dual Steel Rails
                List<GeneratedRailwayBatch> rails = RailwayMeshBuilder.BuildAll(pkg, spline, 150.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(2, rails.Count);
                Assert.IsTrue(rails.Exists(r => r.MaterialAssetId == AssetId.Road_Gravel && r.Mesh.vertexCount > 40));
                Assert.IsTrue(rails.Exists(r => r.MaterialAssetId == AssetId.Env_Guardrail && r.Mesh.vertexCount > 40));
                for (int i = 0; i < rails.Count; i++) UnityEngine.Object.DestroyImmediate(rails[i].Mesh);

                // 2. Terrain Soils (Urban paved alpha > 0.8) & Carved Riverbed (< -0.25 m under river at X=40)
                List<GeneratedTerrainTile> tiles = TerrainLodGenerator.GenerateTiles(
                    spline, pkg.DemGrid, 150.0, maxBufferMeters: 300.0f, visualVerticalScale: 1.0f,
                    landcoverGrid: pkg.LandcoverGrid, waterways: pkg.Waterways);
                Assert.Greater(tiles.Count, 0);
                bool foundUrbanPavedSoil = false;
                bool foundCarvedRiverbed = false;
                for (int t = 0; t < tiles.Count; t++)
                {
                    UnityEngine.Vector3[] v = tiles[t].Mesh.vertices;
                    UnityEngine.Color[] c = tiles[t].Mesh.colors;
                    for (int i = 0; i < v.Length; i++)
                    {
                        if (v[i].y > -5.0f && c[i].a > 0.85f) foundUrbanPavedSoil = true;
                        if (Math.Abs(v[i].x - 40f) < 4.0f && v[i].z > 60f && v[i].z < 160f && v[i].y < -0.25f && v[i].y > -3.0f)
                        {
                            foundCarvedRiverbed = true;
                        }
                    }
                    UnityEngine.Object.DestroyImmediate(tiles[t].Mesh);
                }
                Assert.IsTrue(foundUrbanPavedSoil, "Urban LandcoverGrid must stamp paved mineral alpha onto terrain vertices.");
                Assert.IsTrue(foundCarvedRiverbed, "Terrain under OSM waterways must carve a recessed riverbed channel.");

                // 3. Church building category encoded in vertexColor.a (~(4 + 0.5)/8 = 0.5625) with tall steep spire roof
                List<GeneratedBuildingBatch> blds = OsmBuildingMeshBuilder.BuildAll(pkg, spline, 150.0, visualVerticalScale: 1.0f);
                GeneratedBuildingBatch walls = blds.Find(b => !b.IsRoofBatch);
                GeneratedBuildingBatch roofs = blds.Find(b => b.IsRoofBatch);
                Assert.IsNotNull(walls);
                Assert.IsNotNull(roofs);
                Assert.AreEqual((4.5f / 8.0f), walls.Mesh.colors[0].a, 0.02f);
                Assert.Greater(roofs.Mesh.bounds.max.y, 22.0f, "Church pitched spire roof should tower cleanly above 17.5 m walls.");
                for (int i = 0; i < blds.Count; i++) UnityEngine.Object.DestroyImmediate(blds[i].Mesh);
            }
        }

        [Test]
        public void CesiumHybridMode_CorridorPolygon_AndWiderSlopedShoulderSkirt_AndConfigToken_WorkCleanly()
        {
            // 1. Verify Douglas-Peucker closed corridor polygon (~13 m wide = 6.5 m per side) on a route with a bend
            List<GeoPoint> pts = new List<GeoPoint>();
            double baseLat = 48.706;
            double baseLon = 2.074;
            for (int i = 0; i <= 20; i++)
            {
                pts.Add(new GeoPoint(baseLat + i * 0.0002, baseLon, 135.0));
            }
            for (int i = 1; i <= 20; i++)
            {
                pts.Add(new GeoPoint(baseLat + 20 * 0.0002, baseLon + i * 0.0003, 135.0));
            }

            RoutePackage pkg = GpxRouteImporter.BuildBasePackage("CesiumCorridorTest", pts);
            Velo.Procedural.Geo.GeoProjectionEnu proj = new Velo.Procedural.Geo.GeoProjectionEnu(baseLat, baseLon, 135.0);
            var poly = Velo.Procedural.Geo.RoadCorridorPolygonBuilder.BuildClosedCorridorEnu(
                pts, proj, halfWidthMeters: 6.5f, simplifyToleranceMeters: 2.5f);

            // Simplified from 41 trackpoints down to a compact closed polygon (left + right rails)
            Assert.GreaterOrEqual(poly.Count, 6);
            Assert.Less(poly.Count, 30, "Douglas-Peucker simplification should keep CesiumCartographicPolygon lightweight.");

            // 2. Verify Hybrid road ribbon produces wider sloped shoulder skirt (> procedural road width by ~2 m total)
            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                var procChunks = RoadMeshExtruder.ExtrudeAllChunks(spline, isCesiumHybridMode: false);
                var hybridChunks = RoadMeshExtruder.ExtrudeAllChunks(spline, isCesiumHybridMode: true);
                Assert.AreEqual(procChunks.Count, hybridChunks.Count);
                Assert.Greater(hybridChunks[0].WorldBounds.size.x, procChunks[0].WorldBounds.size.x + 1.5f,
                    "Cesium Hybrid mode must widen sloped shoulder skirt to blend cleanly into Google 3D Tiles.");
                Assert.Less(hybridChunks[0].WorldBounds.min.y, procChunks[0].WorldBounds.min.y - 0.5f,
                    "Cesium Hybrid mode skirt must drop deeper to prevent floating gaps.");
                for (int i = 0; i < procChunks.Count; i++) UnityEngine.Object.DestroyImmediate(procChunks[i].Mesh);
                for (int i = 0; i < hybridChunks.Count; i++) UnityEngine.Object.DestroyImmediate(hybridChunks[i].Mesh);
            }

            // 3. Verify cesium_config.json loads cleanly via Resources
            string token = Velo.Presentation.World.CesiumConfigLoader.LoadIonToken();
            Assert.IsFalse(string.IsNullOrWhiteSpace(token), "cesium_config.json token must load from Assets/Resources/cesium_config.json.");
        }

        [Test]
        public void Bridges_UrbanStreetscape_AndUndergroundMetroExclusion_WorkCleanly()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 45.0);
            pkg.LandcoverGrid = MakeUniformLandcover(LandcoverClass.Urban, fromSatellite: true);
            // River crossing perpendicular at Z = 150 m -> must auto-generate a 3D bridge with parapets & piers!
            pkg.Waterways.Add(new OsmWaterway
            {
                WidthMeters = 10.0f,
                EnuPoints = new List<Vec2D> { new Vec2D(-60f, 150f), new Vec2D(0f, 150f), new Vec2D(60f, 150f) }
            });
            // Underground metro line running directly along the urban boulevard -> must be filtered out by RailwayMeshBuilder!
            pkg.Railways.Add(new OsmRailway
            {
                EnuPoints = new List<Vec2D> { new Vec2D(0.5f, 10f), new Vec2D(0.5f, 120f), new Vec2D(0.5f, 240f) }
            });
            // Parallel duplicate boulevard carriageway 2 m right of main road -> must be stripped by CrossRoadMeshBuilder!
            pkg.CrossRoads.Add(new OsmCrossRoad
            {
                Surface = RoadSurfaceType.Asphalt,
                RoadWidthMeters = 6.5f,
                EnuPoints = new List<Vec2D> { new Vec2D(2.0f, 10f), new Vec2D(2.0f, 200f) }
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                // 1. 3D Bridge over the river (stone deck/parapets/piers + metallic railings)
                List<GeneratedBridgeBatch> bridges = BridgeMeshBuilder.BuildAll(pkg, spline);
                Assert.AreEqual(2, bridges.Count, "Bridge over river must generate stone structure + metallic railings.");
                Assert.IsTrue(bridges.Exists(b => b.MaterialAssetId == AssetId.Road_Bridge && b.Mesh.bounds.min.y < -4.0f));
                Assert.IsTrue(bridges.Exists(b => b.MaterialAssetId == AssetId.Env_Guardrail && b.Mesh.bounds.max.y > 1.0f));
                for (int i = 0; i < bridges.Count; i++) UnityEngine.Object.DestroyImmediate(bridges[i].Mesh);

                // 2. Urban streetscape (raised sidewalks + street lamps + bollards/benches)
                bool[] bridgeMask = BridgeMeshBuilder.ComputeBridgeSampleMask(pkg, spline);
                List<GeneratedStreetscapeBatch> street = UrbanStreetscapeMeshBuilder.BuildAll(pkg, spline, bridgeMask);
                Assert.GreaterOrEqual(street.Count, 2, "Urban boulevard must generate raised sidewalks & street lamps.");
                for (int i = 0; i < street.Count; i++) UnityEngine.Object.DestroyImmediate(street[i].Mesh);

                // 3. Underground metro along urban street must NOT render on surface
                List<GeneratedRailwayBatch> rails = RailwayMeshBuilder.BuildAll(pkg, spline, 45.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(0, rails.Count, "Parallel underground urban metro line must be filtered out.");

                // 4. Parallel duplicate carriageway must NOT overlap main road
                List<GeneratedCrossRoadBatch> cross = CrossRoadMeshBuilder.BuildAll(pkg, spline, 45.0, visualVerticalScale: 1.0f);
                Assert.AreEqual(0, cross.Count, "Duplicate parallel boulevard lane must be excluded.");
            }
        }

        private static byte[] BuildSyntheticMvtTile(int cx, int cy)
        {
            var ms = new System.IO.MemoryStream();

            void WriteVarint(System.IO.Stream s, ulong v)
            {
                while (v >= 0x80) { s.WriteByte((byte)((v & 0x7F) | 0x80)); v >>= 7; }
                s.WriteByte((byte)v);
            }
            void WriteBytesField(System.IO.Stream s, int fn, byte[] b)
            {
                WriteVarint(s, (ulong)((fn << 3) | 2));
                WriteVarint(s, (ulong)b.Length);
                s.Write(b, 0, b.Length);
            }
            uint ZigZag(int v) => (uint)((v << 1) ^ (v >> 31));
            byte[] PackUints(uint[] arr)
            {
                var p = new System.IO.MemoryStream();
                for (int i = 0; i < arr.Length; i++) WriteVarint(p, arr[i]);
                return p.ToArray();
            }

            // Layer 1: "building" with 1 clockwise exterior polygon (+30px right of origin) and render_height = 14
            {
                var layer = new System.IO.MemoryStream();
                WriteBytesField(layer, 1, System.Text.Encoding.UTF8.GetBytes("building"));

                // Feature
                var feat = new System.IO.MemoryStream();
                WriteBytesField(feat, 2, PackUints(new uint[] { 0, 0 })); // key 0 -> val 0
                WriteVarint(feat, (3 << 3) | 0); WriteVarint(feat, 3); // geomType = POLYGON
                // MoveTo(cx+30, cy-40), LineTo(+25,0), LineTo(0,+25), LineTo(-25,0), ClosePath
                WriteBytesField(feat, 4, PackUints(new uint[]
                {
                    (1u << 3) | 1u, ZigZag(cx + 30), ZigZag(cy - 40),
                    (3u << 3) | 2u, ZigZag(25), ZigZag(0), ZigZag(0), ZigZag(25), ZigZag(-25), ZigZag(0),
                    (1u << 3) | 7u
                }));
                WriteBytesField(layer, 2, feat.ToArray());

                WriteBytesField(layer, 3, System.Text.Encoding.UTF8.GetBytes("render_height"));
                var val = new System.IO.MemoryStream();
                WriteVarint(val, (4 << 3) | 0); WriteVarint(val, 14); // int_value = 14
                WriteBytesField(layer, 4, val.ToArray());
                WriteVarint(layer, (5 << 3) | 0); WriteVarint(layer, 4096);

                WriteBytesField(ms, 3, layer.ToArray());
            }

            // Layer 2: "transportation" with 1 perpendicular residential road crossing the track
            {
                var layer = new System.IO.MemoryStream();
                WriteBytesField(layer, 1, System.Text.Encoding.UTF8.GetBytes("transportation"));

                var feat = new System.IO.MemoryStream();
                WriteBytesField(feat, 2, PackUints(new uint[] { 0, 0 }));
                WriteVarint(feat, (3 << 3) | 0); WriteVarint(feat, 2); // geomType = LINESTRING
                WriteBytesField(feat, 4, PackUints(new uint[]
                {
                    (1u << 3) | 1u, ZigZag(cx - 80), ZigZag(cy - 50),
                    (1u << 3) | 2u, ZigZag(160), ZigZag(0)
                }));
                WriteBytesField(layer, 2, feat.ToArray());

                WriteBytesField(layer, 3, System.Text.Encoding.UTF8.GetBytes("class"));
                var val = new System.IO.MemoryStream();
                WriteBytesField(val, 1, System.Text.Encoding.UTF8.GetBytes("minor"));
                WriteBytesField(layer, 4, val.ToArray());
                WriteVarint(layer, (5 << 3) | 0); WriteVarint(layer, 4096);

                WriteBytesField(ms, 3, layer.ToArray());
            }

            return ms.ToArray();
        }

        [Test]
        public void TunnelMeshBuilder_BuildsVaultAndOverheadLights_ForTunnelSpan()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 250.0);
            pkg.RoadSegments.Add(new OsmRoadSegmentMeta
            {
                StartS = 80.0,
                EndS = 180.0,
                Surface = RoadSurfaceType.Asphalt,
                RoadWidthMeters = 7.0f,
                IsTunnel = true
            });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                List<GeneratedTunnelBatch> batches = TunnelMeshBuilder.BuildAll(spline);
                Assert.AreEqual(2, batches.Count, "Expected vaulted concrete shell + overhead LED strips.");
                Assert.AreEqual(AssetId.Road_Tunnel, batches[0].MaterialAssetId);
                Assert.AreEqual(AssetId.Env_Guardrail, batches[1].MaterialAssetId);
                Assert.Greater(batches[0].Mesh.vertexCount, 60);
                Assert.Greater(batches[1].Mesh.vertexCount, 24);
                for (int i = 0; i < batches.Count; i++) UnityEngine.Object.DestroyImmediate(batches[i].Mesh);
            }
        }

        [Test]
        public void OsmLandmarkMeshBuilder_BuildsAllFiveLandmarkArchetypes()
        {
            RoutePackage pkg = BuildStraightPackage(300, originAlt: 120.0);
            pkg.Landmarks.Add(new OsmLandmark { Name = "Fontaine", Kind = OsmLandmarkKind.Fountain, X = 12f, Z = 50f });
            pkg.Landmarks.Add(new OsmLandmark { Name = "Monument", Kind = OsmLandmarkKind.Monument, X = -12f, Z = 90f });
            pkg.Landmarks.Add(new OsmLandmark { Name = "Café de Flore", Kind = OsmLandmarkKind.CafeTerrace, X = 11f, Z = 130f });
            pkg.Landmarks.Add(new OsmLandmark { Name = "Tour", Kind = OsmLandmarkKind.Tower, X = -18f, Z = 170f });
            pkg.Landmarks.Add(new OsmLandmark { Name = "Belvédère", Kind = OsmLandmarkKind.Viewpoint, X = 14f, Z = 210f });

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                List<GeneratedLandmarkBatch> batches = OsmLandmarkMeshBuilder.BuildAll(pkg, spline, 120.0, 1.0f);
                Assert.AreEqual(3, batches.Count, "Expected Stone, Water, and Accent batches for all 5 landmark kinds.");
                bool hasWater = false;
                for (int i = 0; i < batches.Count; i++)
                {
                    if (batches[i].MaterialAssetId == AssetId.Env_Water_Surface) hasWater = true;
                    Assert.Greater(batches[i].Mesh.vertexCount, 8);
                    UnityEngine.Object.DestroyImmediate(batches[i].Mesh);
                }
                Assert.IsTrue(hasWater, "Fountain landmark should produce an animated water basin batch.");
            }
        }

        [Test]
        public void RoadsideGrassMeshBuilder_EmitsRuralTufts_AndSkipsUrbanTiles()
        {
            RoutePackage rural = BuildStraightPackage(200, originAlt: 200.0);
            rural.LandcoverGrid = new LandcoverGridData
            {
                MinX = -200f, MinZ = -200f, CellSizeMeters = 20f, Width = 30, Height = 30,
                Classes = new byte[900] // OpenField = 0
            };

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(rural, out _, visualVerticalScale: 1.0f))
            {
                UnityEngine.Mesh grass = RoadsideGrassMeshBuilder.BuildAll(rural, spline, 200.0, 1.0f);
                Assert.IsNotNull(grass, "Rural OpenField road should emit swaying 3D roadside grass mesh.");
                Assert.Greater(grass.vertexCount, 120);
                Assert.AreEqual(grass.vertexCount, grass.colors.Length, "Grass tufts must carry per-vertex biome tint colors.");
                UnityEngine.Object.DestroyImmediate(grass);
            }

            // Pure Urban landcover -> zero roadside grass!
            RoutePackage urban = BuildStraightPackage(200, originAlt: 100.0);
            byte[] urbanCells = new byte[900];
            for (int i = 0; i < urbanCells.Length; i++) urbanCells[i] = (byte)LandcoverClass.Urban;
            urban.LandcoverGrid = new LandcoverGridData
            {
                MinX = -200f, MinZ = -200f, CellSizeMeters = 20f, Width = 30, Height = 30,
                Classes = urbanCells
            };
            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(urban, out _, visualVerticalScale: 1.0f))
            {
                UnityEngine.Mesh urbanGrass = RoadsideGrassMeshBuilder.BuildAll(urban, spline, 100.0, 1.0f);
                Assert.IsNull(urbanGrass, "Pure Urban boulevard should not spawn wild grass tufts.");
            }
        }

        [Test]
        public void RoadSignageMeshBuilder_BuildsFlammeRougeBarriersAndClimbSigns()
        {
            // Build a 1 800 m route with a steep 8% ramp so Flamme Rouge (1 km), barriers, and climb sign all generate
            RoutePackage pkg = BuildStraightPackage(1800, originAlt: 200.0);
            for (int i = 10; i < pkg.TrackPoints.Count; i++)
            {
                GeoPoint gp = pkg.TrackPoints[i];
                if (i >= 30 && i <= 60)
                {
                    gp.ElevationMeters = 200.0 + (i - 30) * 1.6; // ~8% climb over 600 m
                }
                else if (i > 60)
                {
                    gp.ElevationMeters = 200.0 + 30 * 1.6;
                }
                pkg.TrackPoints[i] = gp;
            }

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _, visualVerticalScale: 1.0f))
            {
                List<GeneratedSignageBatch> batches = RoadSignageMeshBuilder.BuildAll(pkg, spline);
                Assert.AreEqual(3, batches.Count, "Expected Flamme Rouge crimson, steel barriers, and yellow countdown/climb boards.");
                for (int i = 0; i < batches.Count; i++)
                {
                    Assert.Greater(batches[i].Mesh.vertexCount, 24);
                    UnityEngine.Object.DestroyImmediate(batches[i].Mesh);
                }
            }
        }

        [Test]
        public void CyclingPowerUpSystem_GrantsActivatesAppliesBonusAndEarnsDrops()
        {
            CyclingPowerUpSystem sys = new CyclingPowerUpSystem();
            sys.ResetForNewRide(100);
            Assert.AreEqual(CyclingPowerUpKind.AeroHelmet, sys.HeldPowerUp);
            Assert.AreEqual(100, sys.TotalDrops);

            // Activate Aero Helmet -> bonus watts & 0.80 CdA multiplier
            Assert.IsTrue(sys.TryActivate());
            Assert.AreEqual(CyclingPowerUpKind.AeroHelmet, sys.ActivePowerUp);
            Assert.AreEqual(CyclingPowerUpKind.None, sys.HeldPowerUp);
            Assert.Less(sys.ActiveAeroCdaMultiplier, 0.85f);
            Assert.Greater(sys.ActiveBonusWatts, 20f);

            // Ride 16 seconds at 280 W up 5% slope -> expires Aero, earns Drops, and crossing 1 500 m grants next power-up
            for (int i = 0; i < 16; i++)
            {
                sys.TickZeroGc(rideDistanceMeters: 100.0 * (i + 1), watts: 280f, grade: 0.05f, draftSavingPct: 0.15f, dt: 1.0f);
            }
            Assert.AreEqual(CyclingPowerUpKind.None, sys.ActivePowerUp, "Aero Helmet should expire cleanly after 15 s.");
            Assert.AreEqual(CyclingPowerUpKind.FeatherClimb, sys.HeldPowerUp, "Steep 5% climb past 1.5 km should grant Feather Climb.");
            Assert.Greater(sys.TotalDrops, 600, "Climbing at 280 W should earn substantial Drops currency.");
        }
    }
}
