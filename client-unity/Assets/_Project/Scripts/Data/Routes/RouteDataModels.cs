using System;
using System.Collections.Generic;

namespace Velo.Core.Data.Routes
{
    [Serializable]
    public struct GeoPoint
    {
        public double LatitudeDeg;
        public double LongitudeDeg;
        public double ElevationMeters;

        public GeoPoint(double latDeg, double lonDeg, double elevMeters)
        {
            LatitudeDeg = latDeg;
            LongitudeDeg = lonDeg;
            ElevationMeters = elevMeters;
        }
    }

    public enum BiomeKind : byte
    {
        Forest = 0,
        Water = 1,
        Residential = 2,
        Building = 3,
        Guardrail = 4,
        Farmland = 5,
        Park = 6,
        Industrial = 7,
        Commercial = 8,
        Civic = 9,
        Pitch = 10
    }

    /// <summary>
    /// 8 architectural building categories inferred from OSM MVT `building` x `landuse` x `poi` x dimensions.
    /// Drives dedicated procedural PBR facades, roofs, spires, storefronts, and hybrid CustomModels matching.
    /// </summary>
    public enum OsmBuildingCategory : byte
    {
        House = 0,
        Apartment = 1,
        Commercial = 2,
        Industrial = 3,
        Church = 4,
        Civic = 5,
        Farm = 6,
        Garage = 7
    }

    /// <summary>
    /// Global real-world landcover classification derived from Satellite RGB imagery,
    /// 30m DEM topology (altitude + slope), latitude-calibrated treeline/snowline, and OSM polygons.
    /// </summary>
    public enum LandcoverClass : byte
    {
        OpenField = 0,
        Forest = 1,
        Urban = 2,
        RuralBuilding = 3,
        Water = 4,
        BareRock = 5,
        Snow = 6,
        Farmland = 7,
        Pitch = 8
    }

    [Serializable]
    public struct OsmRoadSegmentMeta
    {
        public double StartS;
        public double EndS;
        public RoadSurfaceType Surface;
        public float RoadWidthMeters;
        public bool IsBridge;
        public bool IsTunnel;

        public AssetId ResolveRoadAssetId()
        {
            if (IsTunnel) return AssetId.Road_Tunnel;
            if (IsBridge) return AssetId.Road_Bridge;
            switch (Surface)
            {
                case RoadSurfaceType.Cobblestone: return AssetId.Road_Cobblestone;
                case RoadSurfaceType.Gravel:
                case RoadSurfaceType.Dirt:
                    return AssetId.Road_Gravel;
                case RoadSurfaceType.Asphalt:
                default:
                    return AssetId.Road_Asphalt;
            }
        }
    }

    [Serializable]
    public struct Vec2D
    {
        public float X;
        public float Z;

        public Vec2D(float x, float z)
        {
            X = x;
            Z = z;
        }
    }

    [Serializable]
    public sealed class OsmBiomePolygon
    {
        public BiomeKind Kind;
        public bool IsUrban;
        public List<Vec2D> EnuVertices = new List<Vec2D>();
    }

    /// <summary>
    /// Exact real-world OpenStreetMap building footprint with true height (meters),
    /// urban/rural architectural classification, and pitched vs flat roof style.
    /// Extruded directly into 3D at its real GPS location along the route.
    /// </summary>
    [Serializable]
    public sealed class OsmBuildingFootprint
    {
        public float HeightMeters = 6.5f;
        public bool IsUrban;
        public bool HasPitchedRoof = true;
        public OsmBuildingCategory Category = OsmBuildingCategory.House;
        public string HexColor;
        public float CenterX;
        public float CenterZ;
        public List<Vec2D> EnuVertices = new List<Vec2D>();
    }

    /// <summary>
    /// Real-world OpenStreetMap intersecting or adjacent road/street polyline rendered in 3D
    /// around the route while the cyclist remains guided strictly along the main RoadSpline3D.
    /// </summary>
    [Serializable]
    public sealed class OsmCrossRoad
    {
        public RoadSurfaceType Surface;
        public float RoadWidthMeters = 5.5f;
        public List<Vec2D> EnuPoints = new List<Vec2D>();
    }

    /// <summary>
    /// Real-world OpenStreetMap river, stream, or canal polyline rendered as an animated 3D water ribbon
    /// with riparian bank vegetation.
    /// </summary>
    [Serializable]
    public sealed class OsmWaterway
    {
        public float WidthMeters = 4.5f;
        public List<Vec2D> EnuPoints = new List<Vec2D>();
    }

    /// <summary>
    /// Real-world OpenStreetMap railway track polyline rendered in 3D (gravel ballast + dual steel rails).
    /// </summary>
    [Serializable]
    public sealed class OsmRailway
    {
        public List<Vec2D> EnuPoints = new List<Vec2D>();
    }

    /// <summary>
    /// Real-world village, town, hamlet, or cycling landmark extracted from OSM MVT `place` / `poi` layers.
    /// </summary>
    [Serializable]
    public sealed class OsmPlaceMarker
    {
        public string Name;
        public string Kind;
        public float EnuX;
        public float EnuZ;
        public double RouteS;
    }

    /// <summary>
    /// Real-world street or highway name along a span of the main cycling route (`transportation_name` layer).
    /// </summary>
    [Serializable]
    public sealed class OsmRoadNameMarker
    {
        public string Name;
        public double StartS;
        public double EndS;
    }

    [Serializable]
    public sealed class DemHeightGridData
    {
        public double OriginLatDeg;
        public double OriginLonDeg;
        public float MinX;
        public float MinZ;
        public float CellSizeMeters;
        public int Width;
        public int Height;
        public float[] Elevations; // Row-major [z * Width + x]

        public float SampleBilinear(float enuX, float enuZ)
        {
            if (Elevations == null || Width < 2 || Height < 2 || CellSizeMeters <= 0.0f)
            {
                return 0.0f;
            }

            float gx = (enuX - MinX) / CellSizeMeters;
            float gz = (enuZ - MinZ) / CellSizeMeters;

            gx = Math.Clamp(gx, 0.0f, Width - 1.0001f);
            gz = Math.Clamp(gz, 0.0f, Height - 1.0001f);

            int x0 = (int)gx;
            int z0 = (int)gz;
            int x1 = Math.Min(x0 + 1, Width - 1);
            int z1 = Math.Min(z0 + 1, Height - 1);

            float tx = gx - x0;
            float tz = gz - z0;

            float h00 = Elevations[z0 * Width + x0];
            float h10 = Elevations[z0 * Width + x1];
            float h01 = Elevations[z1 * Width + x0];
            float h11 = Elevations[z1 * Width + x1];

            float hx0 = h00 + (h10 - h00) * tx;
            float hx1 = h01 + (h11 - h01) * tx;
            return hx0 + (hx1 - hx0) * tz;
        }

        /// <summary>
        /// Computes local terrain slope magnitude (rise/run = sqrt(dhdx^2 + dhdz^2)) via central differences.
        /// Example: 0.05 = gentle plain, 0.25 = hillside, 0.50+ = steep rocky cliff (~26.6 deg).
        /// </summary>
        public float SampleSlopeMagnitude(float enuX, float enuZ)
        {
            if (Elevations == null || Width < 2 || Height < 2 || CellSizeMeters <= 0.0f)
            {
                return 0.0f;
            }

            float eps = Math.Max(8.0f, CellSizeMeters * 0.5f);
            float hxPos = SampleBilinear(enuX + eps, enuZ);
            float hxNeg = SampleBilinear(enuX - eps, enuZ);
            float hzPos = SampleBilinear(enuX, enuZ + eps);
            float hzNeg = SampleBilinear(enuX, enuZ - eps);

            float dhdx = (hxPos - hxNeg) / (2.0f * eps);
            float dhdz = (hzPos - hzNeg) / (2.0f * eps);
            return (float)Math.Sqrt(dhdx * dhdx + dhdz * dhdz);
        }
    }

    /// <summary>
    /// 2D ENU-aligned global landcover map covering the route and its 2 km surrounding terrain buffer.
    /// Serialized cleanly via Unity JsonUtility for instant offline reloads.
    /// </summary>
    [Serializable]
    public sealed class LandcoverGridData
    {
        public float MinX;
        public float MinZ;
        public float CellSizeMeters;
        public int Width;
        public int Height;
        public bool FromSatellite;
        public byte[] Classes; // Row-major [z * Width + x] storing (byte)LandcoverClass

        public bool HasData =>
            Classes != null &&
            Width >= 2 &&
            Height >= 2 &&
            CellSizeMeters > 0.0f &&
            Classes.Length == Width * Height;

        public LandcoverClass SampleNearest(float enuX, float enuZ)
        {
            if (!HasData)
            {
                return LandcoverClass.OpenField;
            }

            int gx = (int)Math.Round((enuX - MinX) / CellSizeMeters);
            int gz = (int)Math.Round((enuZ - MinZ) / CellSizeMeters);
            gx = Math.Clamp(gx, 0, Width - 1);
            gz = Math.Clamp(gz, 0, Height - 1);
            return (LandcoverClass)Classes[gz * Width + gx];
        }
    }

    [Serializable]
    public sealed class RouteSummary
    {
        public string RouteHash;
        public string Name;
        public double TotalDistanceMeters;
        public double ElevationGainMeters;
        public float MaxGrade;
        public float MinGrade;
        public bool IsLoop;
    }

    public enum OsmLandmarkKind : byte
    {
        Monument = 0,
        Fountain = 1,
        CafeTerrace = 2,
        Tower = 3,
        Viewpoint = 4
    }

    [Serializable]
    public sealed class OsmLandmark
    {
        public string Name;
        public OsmLandmarkKind Kind;
        public float X;
        public float Z;
    }

    /// <summary>
    /// Cached, self-contained Map-to-3D package persisted on disk to allow < 3 s offline reloads.
    /// </summary>
    [Serializable]
    public sealed class RoutePackage
    {
        public const int CurrentSchemaVersion = 8;

        public int SchemaVersion = CurrentSchemaVersion;
        public RouteSummary Summary = new RouteSummary();
        public List<GeoPoint> TrackPoints = new List<GeoPoint>();
        public DemHeightGridData DemGrid = new DemHeightGridData();
        public LandcoverGridData LandcoverGrid = new LandcoverGridData();
        public string CachedSatelliteImagePath;
        public float SatelliteMinX;
        public float SatelliteMinZ;
        public float SatelliteSpanX;
        public float SatelliteSpanZ;
        public List<OsmRoadSegmentMeta> RoadSegments = new List<OsmRoadSegmentMeta>();
        public List<OsmBiomePolygon> BiomePolygons = new List<OsmBiomePolygon>();
        public List<OsmBuildingFootprint> Buildings = new List<OsmBuildingFootprint>();
        public List<OsmCrossRoad> CrossRoads = new List<OsmCrossRoad>();
        public List<OsmWaterway> Waterways = new List<OsmWaterway>();
        public List<OsmRailway> Railways = new List<OsmRailway>();
        public List<OsmPlaceMarker> PlaceMarkers = new List<OsmPlaceMarker>();
        public List<OsmRoadNameMarker> RoadNames = new List<OsmRoadNameMarker>();
        public List<OsmLandmark> Landmarks = new List<OsmLandmark>();
    }
}
