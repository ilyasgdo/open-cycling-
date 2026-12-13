using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Velo.Core.Data.Routes;
using Velo.Presentation.Data;
using Velo.Procedural.Geo;
using Velo.Procedural.Map2D;
using Velo.Procedural.Services;

namespace Velo.Tests.EditMode
{
    public sealed class InteractiveMap2DAndDemTests
    {
        [Test]
        public void WebMercatorMath_RoundtripLatLonToTile_IsAccurateAcrossZooms()
        {
            double[,] coords =
            {
                { 45.0911, 6.0681 },   // Alpe d'Huez
                { 48.8594, 2.2314 },   // Paris Longchamp
                { -33.8688, 151.2093 } // Sydney
            };
            int[] zooms = { 6, 12, 16 };

            for (int c = 0; c < coords.GetLength(0); c++)
            {
                double lat = coords[c, 0];
                double lon = coords[c, 1];
                for (int z = 0; z < zooms.Length; z++)
                {
                    WebMercatorMath.LatLonToTileDouble(lat, lon, zooms[z], out double tx, out double ty);
                    WebMercatorMath.TileDoubleToLatLon(tx, ty, zooms[z], out double rLat, out double rLon);
                    Assert.AreEqual(lat, rLat, 1e-6);
                    Assert.AreEqual(lon, rLon, 1e-6);
                }
            }
        }

        [Test]
        public void DemElevationService_DecodeTerrariumRgb_MatchesAwsMapzenSpec()
        {
            // Sea level: (128 * 256 + 0 + 0/256) - 32768 = 0.0 m
            Assert.AreEqual(0.0f, DemElevationService.DecodeTerrariumRgb(128, 0, 0), 0.01f);

            // Alpe d'Huez ~1860.5 m: 1860.5 + 32768 = 34628.5 -> R=135, G=68, B=128
            Assert.AreEqual(1860.5f, DemElevationService.DecodeTerrariumRgb(135, 68, 128), 0.01f);

            // Below sea level (-400 m): 32368 -> R=126, G=112, B=0
            Assert.AreEqual(-400.0f, DemElevationService.DecodeTerrariumRgb(126, 112, 0), 0.01f);
        }

        [Test]
        public void RoutePlanner2DService_ParsesOsrmGeoJson_DensifiesAndClosesLoops()
        {
            const string sampleOsrmJson =
                "{\"code\":\"Ok\",\"routes\":[{\"geometry\":{\"coordinates\":[[6.0400,45.0600],[6.0500,45.0700],[6.0681,45.0911]],\"type\":\"LineString\"},\"distance\":5200.0}]}";

            List<GeoPoint> parsed = RoutePlanner2DService.ParseOsrmGeoJsonCoordinates(sampleOsrmJson);
            Assert.AreEqual(3, parsed.Count);
            Assert.AreEqual(45.0600, parsed[0].LatitudeDeg, 1e-5);
            Assert.AreEqual(6.0400, parsed[0].LongitudeDeg, 1e-5);
            Assert.AreEqual(45.0911, parsed[2].LatitudeDeg, 1e-5);

            List<GeoPoint> dense = RoutePlanner2DService.DensifyTrackPoints(parsed, 35.0);
            Assert.Greater(dense.Count, 50, "Densifying ~4 km route at 35 m spacing must produce > 50 samples.");

            RoutePlanner2DService planner = new RoutePlanner2DService();
            planner.AddWaypoint(45.0600, 6.0400, 750.0);
            planner.AddWaypoint(45.0911, 6.0681, 1850.0);
            Assert.IsTrue(planner.CloseLoop());
            Assert.AreEqual(3, planner.Waypoints.Count);
            Assert.AreEqual(45.0600, planner.Waypoints[2].LatitudeDeg, 1e-6);
        }

        [Test]
        public void CustomRoutesLibrary_SavesLoadsAndImportsGpxFiles()
        {
            string tmpLibDir = Path.Combine(Path.GetTempPath(), $"velo_custom_routes_{Guid.NewGuid():N}");
            string tmpDropDir = Path.Combine(Path.GetTempPath(), $"velo_drop_gpx_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpDropDir);

            try
            {
                CustomRoutesLibrary lib = new CustomRoutesLibrary(tmpLibDir, tmpDropDir);
                RoutePackage pkg = GpxRouteImporter.BuildBasePackage("Alpe Custom", new List<GeoPoint>
                {
                    new GeoPoint(45.0600, 6.0400, 740.0),
                    new GeoPoint(45.0750, 6.0550, 1300.0),
                    new GeoPoint(45.0911, 6.0681, 1860.0)
                });

                SavedCustomRouteEntry saved = lib.SaveRoutePackage(pkg, "2D Map");
                Assert.IsFalse(string.IsNullOrEmpty(saved.Id));
                Assert.Greater(saved.DistanceKm, 3.0f);
                Assert.Greater(saved.ElevationGainMeters, 1000.0f);

                // Reload from fresh library instance to prove disk persistence
                CustomRoutesLibrary reloaded = new CustomRoutesLibrary(tmpLibDir, tmpDropDir);
                Assert.AreEqual(1, reloaded.Entries.Count);
                Assert.IsTrue(reloaded.TryLoadRoutePackage(saved.Id, out RoutePackage loadedPkg));
                Assert.AreEqual(3, loadedPkg.TrackPoints.Count);

                // Drop a GPX file into the user import folder and scan
                string sampleGpx =
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                    "<gpx version=\"1.1\"><trk><name>Test Drop GPX</name><trkseg>" +
                    "<trkpt lat=\"44.1200\" lon=\"5.1800\"><ele>300</ele></trkpt>" +
                    "<trkpt lat=\"44.1400\" lon=\"5.2000\"><ele>600</ele></trkpt>" +
                    "</trkseg></trk></gpx>";
                File.WriteAllText(Path.Combine(tmpDropDir, "ventoux_mini.gpx"), sampleGpx);

                int scanned = reloaded.ScanUserImportFolder();
                Assert.AreEqual(1, scanned);
                Assert.AreEqual(2, reloaded.Entries.Count);
            }
            finally
            {
                if (Directory.Exists(tmpLibDir)) Directory.Delete(tmpLibDir, recursive: true);
                if (Directory.Exists(tmpDropDir)) Directory.Delete(tmpDropDir, recursive: true);
            }
        }
    }
}
