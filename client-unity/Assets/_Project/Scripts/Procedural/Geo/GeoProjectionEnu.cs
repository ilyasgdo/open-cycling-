using System;
using Unity.Mathematics;
using Velo.Core.Data.Routes;

namespace Velo.Procedural.Geo
{
    /// <summary>
    /// High-precision WGS84 (Lat, Lon, Alt) &lt;-&gt; Local Tangent Plane ENU (East=X, Up=Y, North=Z)
    /// coordinate projector using double-precision ECEF intermediates to avoid float jitter on 100+ km routes.
    /// </summary>
    public sealed class GeoProjectionEnu
    {
        private const double Wgs84A = 6378137.0;
        private const double Wgs84F = 1.0 / 298.257223563;
        private const double Wgs84E2 = Wgs84F * (2.0 - Wgs84F);
        private const double Deg2Rad = Math.PI / 180.0;
        private const double Rad2Deg = 180.0 / Math.PI;

        public double OriginLatDeg { get; }
        public double OriginLonDeg { get; }
        public double OriginAltMeters { get; }

        private readonly double _originEcefX, _originEcefY, _originEcefZ;
        private readonly double _sinLat, _cosLat, _sinLon, _cosLon;

        public GeoProjectionEnu(double originLatDeg, double originLonDeg, double originAltMeters)
        {
            OriginLatDeg = originLatDeg;
            OriginLonDeg = originLonDeg;
            OriginAltMeters = originAltMeters;

            double latRad = originLatDeg * Deg2Rad;
            double lonRad = originLonDeg * Deg2Rad;
            _sinLat = Math.Sin(latRad);
            _cosLat = Math.Cos(latRad);
            _sinLon = Math.Sin(lonRad);
            _cosLon = Math.Cos(lonRad);

            GeodeticToEcef(originLatDeg, originLonDeg, originAltMeters, out _originEcefX, out _originEcefY, out _originEcefZ);
        }

        public double3 GeoToEnuDouble(double latDeg, double lonDeg, double altMeters)
        {
            GeodeticToEcef(latDeg, lonDeg, altMeters, out double x, out double y, out double z);
            double dx = x - _originEcefX;
            double dy = y - _originEcefY;
            double dz = z - _originEcefZ;

            double east = -_sinLon * dx + _cosLon * dy;
            double north = -_sinLat * _cosLon * dx - _sinLat * _sinLon * dy + _cosLat * dz;
            double up = _cosLat * _cosLon * dx + _cosLat * _sinLon * dy + _sinLat * dz;

            // Unity convention: X = East, Y = Up, Z = North
            return new double3(east, up, north);
        }

        public float3 GeoToEnu(in GeoPoint pt)
        {
            double3 d = GeoToEnuDouble(pt.LatitudeDeg, pt.LongitudeDeg, pt.ElevationMeters);
            return new float3((float)d.x, (float)d.y, (float)d.z);
        }

        /// <summary>
        /// Inverse ENU (X=East, Y=Up, Z=North) -> WGS84 geodetic coordinates (used for real GPS .fit export).
        /// </summary>
        public GeoPoint EnuToGeo(double east, double up, double north)
        {
            double dx = -_sinLon * east - _sinLat * _cosLon * north + _cosLat * _cosLon * up;
            double dy = _cosLon * east - _sinLat * _sinLon * north + _cosLat * _sinLon * up;
            double dz = _cosLat * north + _sinLat * up;

            EcefToGeodetic(_originEcefX + dx, _originEcefY + dy, _originEcefZ + dz, out double lat, out double lon, out double alt);
            return new GeoPoint(lat, lon, alt);
        }

        private static void GeodeticToEcef(double latDeg, double lonDeg, double altM, out double x, out double y, out double z)
        {
            double lat = latDeg * Deg2Rad;
            double lon = lonDeg * Deg2Rad;
            double sinLat = Math.Sin(lat);
            double cosLat = Math.Cos(lat);
            double sinLon = Math.Sin(lon);
            double cosLon = Math.Cos(lon);

            double n = Wgs84A / Math.Sqrt(1.0 - Wgs84E2 * sinLat * sinLat);
            x = (n + altM) * cosLat * cosLon;
            y = (n + altM) * cosLat * sinLon;
            z = (n * (1.0 - Wgs84E2) + altM) * sinLat;
        }

        private static void EcefToGeodetic(double x, double y, double z, out double latDeg, out double lonDeg, out double altM)
        {
            double p = Math.Sqrt(x * x + y * y);
            double lon = Math.Atan2(y, x);
            double lat = Math.Atan2(z, p * (1.0 - Wgs84E2));

            // Bowring / iterative refinement converges to < 1e-12 rad in 5 iterations
            double n = Wgs84A;
            for (int i = 0; i < 6; i++)
            {
                double sinLat = Math.Sin(lat);
                n = Wgs84A / Math.Sqrt(1.0 - Wgs84E2 * sinLat * sinLat);
                lat = Math.Atan2(z + Wgs84E2 * n * sinLat, p);
            }

            double cosLatFinal = Math.Cos(lat);
            double alt = Math.Abs(cosLatFinal) > 1e-6
                ? (p / cosLatFinal) - n
                : (Math.Abs(z) / Math.Abs(Math.Sin(lat))) - n * (1.0 - Wgs84E2);

            latDeg = lat * Rad2Deg;
            lonDeg = lon * Rad2Deg;
            altM = alt;
        }
    }
}
