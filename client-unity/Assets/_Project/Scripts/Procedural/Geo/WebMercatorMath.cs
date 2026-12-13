using System;

namespace Velo.Procedural.Geo
{
    /// <summary>
    /// Exact Web Mercator (EPSG:3857) slippy-map tile projection math used by both
    /// OpenStreetMap / OpenTopoMap 2D tile rendering and AWS Mapzen Terrarium DEM elevation tiles.
    /// </summary>
    public static class WebMercatorMath
    {
        public const double MaxMercatorLat = 85.05112878;
        public const int TileSizePixels = 256;

        public static void LatLonToTileDouble(double latDeg, double lonDeg, int zoom, out double tileX, out double tileY)
        {
            double clampedLat = Math.Clamp(latDeg, -MaxMercatorLat, MaxMercatorLat);
            double latRad = clampedLat * (Math.PI / 180.0);
            double n = Math.Pow(2.0, zoom);
            tileX = (lonDeg + 180.0) / 360.0 * n;
            tileY = (1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) * 0.5 * n;
        }

        public static void TileDoubleToLatLon(double tileX, double tileY, int zoom, out double latDeg, out double lonDeg)
        {
            double n = Math.Pow(2.0, zoom);
            lonDeg = (tileX / n) * 360.0 - 180.0;
            double mercN = Math.PI * (1.0 - 2.0 * (tileY / n));
            latDeg = Math.Atan(Math.Sinh(mercN)) * (180.0 / Math.PI);
        }

        public static int WrapTileX(int x, int zoom)
        {
            int n = 1 << zoom;
            int m = x % n;
            return m < 0 ? m + n : m;
        }

        public static int ClampTileY(int y, int zoom)
        {
            int max = (1 << zoom) - 1;
            return Math.Clamp(y, 0, max);
        }

        public static double MetersPerPixel(double latDeg, int zoom)
        {
            double clampedLat = Math.Clamp(latDeg, -MaxMercatorLat, MaxMercatorLat);
            return 156543.03392 * Math.Cos(clampedLat * (Math.PI / 180.0)) / Math.Pow(2.0, zoom);
        }
    }
}
