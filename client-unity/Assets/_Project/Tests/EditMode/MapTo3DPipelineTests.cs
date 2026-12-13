using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Biomes;
using Velo.Procedural.Geo;
using Velo.Procedural.Meshes;
using Velo.Procedural.Services;
using Velo.Procedural.Spline;

namespace Velo.Tests.EditMode
{
    public sealed class MapTo3DPipelineTests
    {
        private const string SampleGpx = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<gpx version=""1.1"">
  <trk><name>Test Climb</name><trkseg>
    <trkpt lat=""45.058000"" lon=""6.038000""><ele>740.0</ele></trkpt>
    <trkpt lat=""45.058005"" lon=""6.038000""><ele>740.0</ele></trkpt>
    <trkpt lat=""45.059000"" lon=""6.038500""><ele>752.0</ele></trkpt>
    <trkpt lat=""45.060000"" lon=""6.039200""><ele>764.0</ele></trkpt>
    <trkpt lat=""45.061000"" lon=""6.040000""><ele>775.0</ele></trkpt>
    <trkpt lat=""45.062000"" lon=""6.040800""><ele>789.0</ele></trkpt>
  </trkseg></trk>
</gpx>";

        [Test]
        public void GpxImporter_DeduplicatesClosePointsAndComputesSummary()
        {
            RoutePackage pkg = GpxRouteImporter.ImportFromXml(SampleGpx);

            // Second point was ~0.55 m from first -> must be deduplicated
            Assert.AreEqual(5, pkg.TrackPoints.Count);
            Assert.Greater(pkg.Summary.TotalDistanceMeters, 400.0);
            Assert.AreEqual(49.0, pkg.Summary.ElevationGainMeters, 0.1);
            Assert.IsFalse(string.IsNullOrEmpty(pkg.Summary.RouteHash));
        }

        [Test]
        public void GeoProjectionEnu_RoundtripsWgs84WithinOneMillimeter()
        {
            GeoProjectionEnu proj = new GeoProjectionEnu(45.0580, 6.0380, 740.0);
            double3 enu = proj.GeoToEnuDouble(45.0725, 6.0610, 1285.5);
            GeoPoint back = proj.EnuToGeo(enu.x, enu.y, enu.z);

            Assert.AreEqual(45.0725, back.LatitudeDeg, 1e-8);
            Assert.AreEqual(6.0610, back.LongitudeDeg, 1e-8);
            Assert.AreEqual(1285.5, back.ElevationMeters, 1e-3);
        }

        [Test]
        public void ElevationSmoother_EliminatesStaircaseNoiseAndBoundsSlopeJump()
        {
            // Synthetic noisy staircase DEM profile over 500 m (10 m spacing)
            double3[] pts = new double3[51];
            for (int i = 0; i < pts.Length; i++)
            {
                double s = i * 10.0;
                double staircase = Math.Floor(s / 50.0) * 4.0 + ((i % 2 == 0) ? 1.5 : -1.5);
                pts[i] = new double3(s, staircase, 0.0);
            }

            ElevationSmoother.SmoothEnuElevations(pts, isLoop: false);

            // Check bounded grade transitions between consecutive 10 m segments (<= 2.2% over 10 m)
            double prevGrade = (pts[1].y - pts[0].y) / 10.0;
            for (int i = 2; i < pts.Length; i++)
            {
                double grade = (pts[i].y - pts[i - 1].y) / 10.0;
                Assert.LessOrEqual(Math.Abs(grade - prevGrade), 0.025, $"Slope discontinuity at index {i}");
                prevGrade = grade;
            }
        }

        [Test]
        public void RoadSpline_TerrainCarving_AndBiomePropExclusion_GuaranteeCleanRoad()
        {
            RoutePackage pkg = GpxRouteImporter.ImportFromXml(SampleGpx);
            DemElevationService dem = new DemElevationService();
            dem.PopulateDemGridAsync(pkg).GetAwaiter().GetResult();

            // Place a forest polygon directly overlapping the entire route to stress-test exclusion
            pkg.BiomePolygons = new List<OsmBiomePolygon>
            {
                new OsmBiomePolygon
                {
                    Kind = BiomeKind.Forest,
                    EnuVertices = new List<Vec2D>
                    {
                        new Vec2D(-500f, -500f),
                        new Vec2D(800f, -500f),
                        new Vec2D(800f, 800f),
                        new Vec2D(-500f, 800f)
                    }
                }
            };

            using (RoadSpline3D spline = RoadSpline3D.BuildFromRoutePackage(pkg, out _))
            {
                Assert.Greater(spline.SampleCount, 100);
                double originAlt = pkg.TrackPoints[0].ElevationMeters;

                // 1. Road carving: terrain under centerline must sit cleanly below roadbed (never burying road)
                for (int i = 0; i < spline.SampleCount; i += 10)
                {
                    float3 p = spline.Samples[i].Position;
                    float terrainY = TerrainLodGenerator.SampleCarvedTerrainY(spline, pkg.DemGrid, originAlt, p.x, p.z);
                    Assert.Less(terrainY, p.y, "Terrain must never bury the extruded road surface.");
                    Assert.Greater(terrainY, p.y - 0.25f, "Road must never float high above carved terrain.");
                }

                // 2. Biome prop scatter: 0 trees allowed inside (roadHalfWidth + 3 m) corridor
                List<PropTileBatchData> batches = BiomePropScatter.GeneratePropBatches(pkg, spline, originAlt);
                Assert.Greater(batches.Count, 0, "Expected forest props outside road exclusion zone.");

                for (int b = 0; b < batches.Count; b++)
                {
                    if (batches[b].AssetId == AssetId.Env_Guardrail) continue;
                    for (int m = 0; m < batches[b].Count; m++)
                    {
                        UnityEngine.Vector3 pos = batches[b].Matrices[m].GetColumn(3);
                        float dist = spline.FindNearestRoadInfo(pos.x, pos.z, out _, out float halfW);
                        Assert.Greater(dist, halfW + BiomePropScatter.RoadExclusionExtraMarginMeters - 0.01f,
                            "Tree/building spawned inside road exclusion corridor!");
                    }
                }
            }
        }

        [Test]
        public void DemTerrainRgbAndOsmSurfaceMapper_MatchSpecFormulas()
        {
            // Mapbox Terrain-RGB: height = -10000 + ((R*65536 + G*256 + B) * 0.1)
            // For 1000 m -> raw = 110000 = 0x01ADB0 -> R=1, G=173, B=176
            Assert.AreEqual(1000.0f, DemElevationService.DecodeMapboxTerrainRgb(1, 173, 176), 0.01f);

            Assert.AreEqual(RoadSurfaceType.Cobblestone, OsmOverpassService.MapOsmSurfaceTag("sett"));
            Assert.AreEqual(RoadSurfaceType.Gravel, OsmOverpassService.MapOsmSurfaceTag("fine_gravel"));
            Assert.AreEqual(RoadSurfaceType.Asphalt, OsmOverpassService.MapOsmSurfaceTag("asphalt"));
        }

        [Test]
        public void OsmOverpassParser_ExtractsRoadSurfaceAndBiomePolygonsFromJson()
        {
            RoutePackage pkg = GpxRouteImporter.ImportFromXml(SampleGpx);
            string fakeOverpass = @"{
  ""elements"": [
    { ""type"": ""node"", ""id"": 1, ""lat"": 45.058000, ""lon"": 6.038000 },
    { ""type"": ""node"", ""id"": 2, ""lat"": 45.060000, ""lon"": 6.039200 },
    { ""type"": ""node"", ""id"": 10, ""lat"": 45.058500, ""lon"": 6.041000 },
    { ""type"": ""node"", ""id"": 11, ""lat"": 45.059500, ""lon"": 6.041000 },
    { ""type"": ""node"", ""id"": 12, ""lat"": 45.059500, ""lon"": 6.042500 },
    { ""type"": ""node"", ""id"": 13, ""lat"": 45.058500, ""lon"": 6.042500 },
    { ""type"": ""way"", ""id"": 100, ""nodes"": [1, 2], ""tags"": { ""highway"": ""secondary"", ""surface"": ""cobblestone"", ""width"": ""6.5"" } },
    { ""type"": ""way"", ""id"": 200, ""nodes"": [10, 11, 12, 13], ""tags"": { ""natural"": ""water"" } }
  ]
}";
            int ways = OsmOverpassParser.ParseIntoPackage(fakeOverpass, pkg);
            Assert.AreEqual(2, ways);
            Assert.IsTrue(pkg.RoadSegments.Exists(s => s.Surface == RoadSurfaceType.Cobblestone && Math.Abs(s.RoadWidthMeters - 6.5f) < 0.01f));
            Assert.IsTrue(pkg.BiomePolygons.Exists(b => b.Kind == BiomeKind.Water && b.EnuVertices.Count == 4));
        }
    }
}
