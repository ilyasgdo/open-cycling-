using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Procedural.Spline
{
    /// <summary>
    /// Burst-compatible baked sample along a 3D Catmull-Rom road spline.
    /// </summary>
    public struct SplineSamplePoint
    {
        public double S;
        public float3 Position;
        public float3 Forward;
        public float3 Right;
        public float3 Up;
        public float Grade;
        public float AltitudeMeters;
        public float CurvatureInvMeters;
        public float LookaheadCurvatureAbs;
        public float RoadWidthMeters;
        public RoadSurfaceType Surface;
        public byte IsBridge;
        public byte IsTunnel;
    }

    /// <summary>
    /// Smooth C1/C2 3D Catmull-Rom road spline with arc-length lookup table stored in NativeArray.
    /// Implements ITrackEvaluator for Presentation observers and SampleRoad(s) for 60 Hz Physics.
    /// Zero-GC on all runtime queries.
    /// </summary>
    public sealed class RoadSpline3D : ITrackEvaluator, IDisposable
    {
        public const float DefaultSampleStepMeters = 2.0f;

        private NativeArray<SplineSamplePoint> _samples;
        private readonly double _sampleSpacing;
        private readonly double _trackLengthMeters;
        private readonly bool _isLoop;
        private readonly double _originAltMeters;
        private readonly Dictionary<long, List<int>> _spatialCells;
        private const float SpatialCellSizeMeters = 128.0f;
        private bool _disposed;

        public double TrackLengthMeters => _trackLengthMeters;
        public bool IsLoop => _isLoop;
        public int SampleCount => _samples.IsCreated ? _samples.Length : 0;
        public NativeArray<SplineSamplePoint>.ReadOnly Samples => _samples.AsReadOnly();

        private RoadSpline3D(
            NativeArray<SplineSamplePoint> samples,
            double sampleSpacing,
            double trackLengthMeters,
            bool isLoop,
            double originAltMeters)
        {
            _samples = samples;
            _sampleSpacing = sampleSpacing;
            _trackLengthMeters = trackLengthMeters;
            _isLoop = isLoop;
            _originAltMeters = originAltMeters;
            _spatialCells = BuildSpatialIndex(samples);
        }

        private static Dictionary<long, List<int>> BuildSpatialIndex(NativeArray<SplineSamplePoint> samples)
        {
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>(256);
            // Index every 2nd sample (~4 m) for ultra-fast O(1) local road proximity lookups
            int stride = samples.Length > 400 ? 2 : 1;
            for (int i = 0; i < samples.Length; i += stride)
            {
                float3 p = samples[i].Position;
                long key = PackCellKey((int)math.floor(p.x / SpatialCellSizeMeters), (int)math.floor(p.z / SpatialCellSizeMeters));
                if (!grid.TryGetValue(key, out List<int> list))
                {
                    list = new List<int>(16);
                    grid[key] = list;
                }
                list.Add(i);
            }
            return grid;
        }

        private static long PackCellKey(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }

        public static RoadSpline3D BuildFromRoutePackage(
            RoutePackage pkg,
            out GeoProjectionEnu projection,
            float sampleStepMeters = DefaultSampleStepMeters,
            float visualVerticalScale = 1.0f)
        {
            if (pkg == null || pkg.TrackPoints == null || pkg.TrackPoints.Count < 2)
            {
                throw new ArgumentException("RoutePackage must contain at least 2 trackpoints.", nameof(pkg));
            }

            GeoPoint origin = pkg.TrackPoints[0];
            projection = new GeoProjectionEnu(origin.LatitudeDeg, origin.LongitudeDeg, origin.ElevationMeters);

            int rawCount = pkg.TrackPoints.Count;
            double minTrackAlt = double.MaxValue;
            double maxTrackAlt = double.MinValue;
            for (int i = 0; i < rawCount; i++)
            {
                double e = pkg.TrackPoints[i].ElevationMeters;
                if (e < minTrackAlt) minTrackAlt = e;
                if (e > maxTrackAlt) maxTrackAlt = e;
            }
            // Only overwrite TrackPoints altitudes from coarse DemGrid when TrackPoints lack elevation variation
            bool trackHasRealElevation = (maxTrackAlt - minTrackAlt) >= 0.5;
            bool hasDemGrid = pkg.DemGrid != null && pkg.DemGrid.Elevations != null && pkg.DemGrid.Elevations.Length > 0;

            double3[] ctrl = new double3[rawCount];
            for (int i = 0; i < rawCount; i++)
            {
                GeoPoint pt = pkg.TrackPoints[i];
                double3 enu = projection.GeoToEnuDouble(pt.LatitudeDeg, pt.LongitudeDeg, pt.ElevationMeters);

                if (!trackHasRealElevation && hasDemGrid)
                {
                    float demAlt = pkg.DemGrid.SampleBilinear((float)enu.x, (float)enu.z);
                    enu.y = demAlt - origin.ElevationMeters;
                }

                ctrl[i] = enu;
            }

            bool isLoop = pkg.Summary != null && pkg.Summary.IsLoop;
            ElevationSmoother.SmoothEnuElevations(ctrl, isLoop);

            float vScale = math.clamp(visualVerticalScale, 1.0f, 2.5f);
            if (math.abs(vScale - 1.0f) > 1e-4f)
            {
                for (int i = 0; i < ctrl.Length; i++)
                {
                    ctrl[i] = new double3(ctrl[i].x, ctrl[i].y * vScale, ctrl[i].z);
                }
            }

            // Evaluate dense centripetal Catmull-Rom polyline
            List<double3> densePts = EvaluateCatmullRomPolyline(ctrl, isLoop, subdivisionsPerSegment: 4);
            List<double> cumS = new List<double>(densePts.Count) { 0.0 };
            for (int i = 1; i < densePts.Count; i++)
            {
                double seg = math.length(densePts[i] - densePts[i - 1]);
                cumS.Add(cumS[i - 1] + seg);
            }

            double totalLen = cumS[cumS.Count - 1];
            double step = Math.Max(0.5, sampleStepMeters);
            int sampleCount = Math.Max(2, (int)Math.Ceiling(totalLen / step) + 1);
            double actualStep = totalLen / (sampleCount - 1);

            NativeArray<SplineSamplePoint> samples = new NativeArray<SplineSamplePoint>(sampleCount, Allocator.Persistent);

            // Resample uniformly by arc length S for O(1) runtime lookup
            int denseIdx = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                double targetS = i * actualStep;
                while (denseIdx < cumS.Count - 2 && cumS[denseIdx + 1] < targetS)
                {
                    denseIdx++;
                }

                double s0 = cumS[denseIdx];
                double s1 = cumS[denseIdx + 1];
                double t = (s1 > s0) ? math.clamp((targetS - s0) / (s1 - s0), 0.0, 1.0) : 0.0;
                double3 posD = math.lerp(densePts[denseIdx], densePts[denseIdx + 1], t);

                OsmRoadSegmentMeta meta = ResolveSegmentMeta(pkg.RoadSegments, targetS);

                samples[i] = new SplineSamplePoint
                {
                    S = targetS,
                    Position = new float3((float)posD.x, (float)posD.y, (float)posD.z),
                    AltitudeMeters = (float)(origin.ElevationMeters + posD.y / vScale),
                    RoadWidthMeters = meta.RoadWidthMeters > 2.0f ? meta.RoadWidthMeters : 7.0f,
                    Surface = meta.Surface,
                    IsBridge = meta.IsBridge ? (byte)1 : (byte)0,
                    IsTunnel = meta.IsTunnel ? (byte)1 : (byte)0
                };
            }

            // Compute smooth tangents, normals, grades, and horizontal curvature kappa = 1/R
            for (int i = 0; i < sampleCount; i++)
            {
                int prev = i > 0 ? i - 1 : (isLoop ? sampleCount - 2 : 0);
                int next = i < sampleCount - 1 ? i + 1 : (isLoop ? 1 : sampleCount - 1);

                float3 delta = samples[next].Position - samples[prev].Position;
                float len = math.length(delta);
                float3 fwd = len > 1e-5f ? delta / len : new float3(0f, 0f, 1f);
                float3 right = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), fwd), new float3(1f, 0f, 0f));
                float3 up = math.normalizesafe(math.cross(fwd, right), new float3(0f, 1f, 0f));

                // Preserve exact true physical grade (for 60 Hz physics, Watts & Geoid VE200)
                // even when 3D visual relief is amplified by vScale!
                float horiz = math.length(new float2(fwd.x, fwd.z));
                float grade = horiz > 1e-4f ? math.clamp((fwd.y / horiz) / vScale, -0.25f, 0.25f) : 0.0f;

                SplineSamplePoint sp = samples[i];
                sp.Forward = fwd;
                sp.Right = right;
                sp.Up = up;
                sp.Grade = grade;
                samples[i] = sp;
            }

            // Compute signed horizontal curvature & 25 m lookahead curvature for corner braking
            int lookaheadSteps = Math.Max(1, (int)Math.Round(25.0 / actualStep));
            for (int i = 0; i < sampleCount; i++)
            {
                int prev = Math.Max(0, i - 2);
                int next = Math.Min(sampleCount - 1, i + 2);
                float2 t0 = math.normalizesafe(new float2(samples[prev].Forward.x, samples[prev].Forward.z));
                float2 t1 = math.normalizesafe(new float2(samples[next].Forward.x, samples[next].Forward.z));
                float crossZ = t0.x * t1.y - t0.y * t1.x;
                float dot = math.clamp(math.dot(t0, t1), -1.0f, 1.0f);
                float dTheta = math.atan2(crossZ, dot);
                float arcSpan = Math.Max(0.5f, (float)((next - prev) * actualStep));

                SplineSamplePoint sp = samples[i];
                sp.CurvatureInvMeters = dTheta / arcSpan;
                samples[i] = sp;
            }

            for (int i = 0; i < sampleCount; i++)
            {
                float maxK = math.abs(samples[i].CurvatureInvMeters);
                int end = Math.Min(sampleCount - 1, i + lookaheadSteps);
                for (int j = i + 1; j <= end; j++)
                {
                    float kj = math.abs(samples[j].CurvatureInvMeters);
                    if (kj > maxK) maxK = kj;
                }
                SplineSamplePoint sp = samples[i];
                sp.LookaheadCurvatureAbs = maxK;
                samples[i] = sp;
            }

            return new RoadSpline3D(samples, actualStep, totalLen, isLoop, origin.ElevationMeters);
        }

        public void EvaluatePose(double s, float lateralOffsetD, out float3 position, out float3 forward, out float3 up)
        {
            SplineSamplePoint sp = SampleInterpolated(s);
            position = sp.Position + sp.Right * lateralOffsetD;
            forward = sp.Forward;
            up = sp.Up;
        }

        public RoadSurfaceType SampleSurface(double s)
        {
            return SampleInterpolated(s).Surface;
        }

        public RoadSample SampleRoad(double s)
        {
            SplineSamplePoint sp = SampleInterpolated(s);
            return new RoadSample
            {
                Grade = sp.Grade,
                AltitudeMeters = sp.AltitudeMeters,
                CurvatureInvMeters = sp.CurvatureInvMeters,
                LookaheadCurvatureAbs = sp.LookaheadCurvatureAbs,
                RoadWidthMeters = sp.RoadWidthMeters,
                Surface = sp.Surface
            };
        }

        public SplineSamplePoint SampleInterpolated(double s)
        {
            int count = _samples.Length;
            if (count == 0) return default;

            double wrappedS = WrapOrClampS(s);
            double fIdx = wrappedS / _sampleSpacing;
            int i0 = Math.Clamp((int)fIdx, 0, count - 1);
            int i1 = Math.Min(i0 + 1, count - 1);
            float t = (float)math.clamp(fIdx - i0, 0.0, 1.0);

            SplineSamplePoint a = _samples[i0];
            SplineSamplePoint b = _samples[i1];

            return new SplineSamplePoint
            {
                S = wrappedS,
                Position = math.lerp(a.Position, b.Position, t),
                Forward = math.normalizesafe(math.lerp(a.Forward, b.Forward, t), a.Forward),
                Right = math.normalizesafe(math.lerp(a.Right, b.Right, t), a.Right),
                Up = math.normalizesafe(math.lerp(a.Up, b.Up, t), a.Up),
                Grade = math.lerp(a.Grade, b.Grade, t),
                AltitudeMeters = math.lerp(a.AltitudeMeters, b.AltitudeMeters, t),
                CurvatureInvMeters = math.lerp(a.CurvatureInvMeters, b.CurvatureInvMeters, t),
                LookaheadCurvatureAbs = math.lerp(a.LookaheadCurvatureAbs, b.LookaheadCurvatureAbs, t),
                RoadWidthMeters = math.lerp(a.RoadWidthMeters, b.RoadWidthMeters, t),
                Surface = a.Surface,
                IsBridge = a.IsBridge,
                IsTunnel = a.IsTunnel
            };
        }

        /// <summary>
        /// Computes minimum horizontal distance from an ENU (x, z) point to the road centerline,
        /// plus the nearest spline elevation and road half-width (used for terrain carving &amp; prop exclusion).
        /// Uses O(1) 2D spatial hash lookup for points within ~128 m of the road, with coarse fallback for far tiles.
        /// </summary>
        public float FindNearestRoadInfo(float x, float z, out float roadElevationY, out float roadHalfWidth)
        {
            return FindNearestRoadInfoWithTangent(x, z, out roadElevationY, out roadHalfWidth, out _, out _);
        }

        public float FindNearestRoadInfoWithTangent(
            float x,
            float z,
            out float roadElevationY,
            out float roadHalfWidth,
            out float forwardX,
            out float forwardZ)
        {
            float bestDistSq = float.MaxValue;
            roadElevationY = 0.0f;
            roadHalfWidth = 3.5f;
            forwardX = 0.0f;
            forwardZ = 1.0f;

            int count = _samples.Length;
            if (count == 0) return float.MaxValue;

            int bestIdx = -1;
            int cx = (int)math.floor(x / SpatialCellSizeMeters);
            int cz = (int)math.floor(z / SpatialCellSizeMeters);

            // Fast O(1) 3x3 spatial cell neighborhood check (covers up to >= 128 m around the road)
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!_spatialCells.TryGetValue(PackCellKey(cx + dx, cz + dz), out List<int> cell))
                    {
                        continue;
                    }

                    for (int k = 0; k < cell.Count; k++)
                    {
                        int idx = cell[k];
                        float3 p = _samples[idx].Position;
                        float rx = x - p.x;
                        float rz = z - p.z;
                        float dSq = rx * rx + rz * rz;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestIdx = idx;
                        }
                    }
                }
            }

            if (bestIdx >= 0)
            {
                // Refine locally +/- 2 samples around best indexed sample
                int start = Math.Max(0, bestIdx - 2);
                int end = Math.Min(count - 1, bestIdx + 2);
                for (int i = start; i <= end; i++)
                {
                    float3 p = _samples[i].Position;
                    float rx = x - p.x;
                    float rz = z - p.z;
                    float dSq = rx * rx + rz * rz;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }
            }
            else
            {
                // Far-from-road fallback (only hit for coarse tile center LOD classification)
                int stride = Math.Max(1, count / 128);
                bestIdx = 0;
                for (int i = 0; i < count; i += stride)
                {
                    float3 p = _samples[i].Position;
                    float rx = x - p.x;
                    float rz = z - p.z;
                    float dSq = rx * rx + rz * rz;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }
            }

            SplineSamplePoint nearest = _samples[bestIdx];
            roadElevationY = nearest.Position.y;
            roadHalfWidth = nearest.RoadWidthMeters * 0.5f;
            float2 fwd = math.normalizesafe(new float2(nearest.Forward.x, nearest.Forward.z), new float2(0f, 1f));
            forwardX = fwd.x;
            forwardZ = fwd.y;
            return math.sqrt(bestDistSq);
        }

        private double WrapOrClampS(double s)
        {
            if (_trackLengthMeters <= 0.0) return 0.0;
            if (_isLoop)
            {
                double r = s % _trackLengthMeters;
                return r < 0.0 ? r + _trackLengthMeters : r;
            }
            return math.clamp(s, 0.0, _trackLengthMeters);
        }

        private static OsmRoadSegmentMeta ResolveSegmentMeta(List<OsmRoadSegmentMeta> segs, double s)
        {
            if (segs != null && segs.Count > 0)
            {
                int bestIdx = -1;
                double bestSpan = double.MaxValue;
                for (int i = 0; i < segs.Count; i++)
                {
                    if (s >= segs[i].StartS && s <= segs[i].EndS)
                    {
                        double span = segs[i].EndS - segs[i].StartS;
                        if (bestIdx < 0 || span < bestSpan)
                        {
                            bestIdx = i;
                            bestSpan = span;
                        }
                    }
                }
                if (bestIdx >= 0) return segs[bestIdx];
            }

            return new OsmRoadSegmentMeta
            {
                Surface = RoadSurfaceType.Asphalt,
                RoadWidthMeters = 7.0f
            };
        }

        private static List<double3> EvaluateCatmullRomPolyline(double3[] pts, bool isLoop, int subdivisionsPerSegment)
        {
            int n = pts.Length;
            List<double3> output = new List<double3>((n - 1) * subdivisionsPerSegment + 1);

            for (int i = 0; i < n - 1; i++)
            {
                double3 p0 = i > 0 ? pts[i - 1] : (isLoop ? pts[n - 2] : pts[0] + (pts[0] - pts[1]));
                double3 p1 = pts[i];
                double3 p2 = pts[i + 1];
                double3 p3 = (i + 2 < n) ? pts[i + 2] : (isLoop ? pts[1] : pts[n - 1] + (pts[n - 1] - pts[n - 2]));

                for (int s = 0; s < subdivisionsPerSegment; s++)
                {
                    double u = (double)s / subdivisionsPerSegment;
                    output.Add(CatmullRomPoint(p0, p1, p2, p3, u));
                }
            }

            output.Add(pts[n - 1]);
            return output;
        }

        private static double3 CatmullRomPoint(double3 p0, double3 p1, double3 p2, double3 p3, double t)
        {
            double t2 = t * t;
            double t3 = t2 * t;
            return 0.5 * (
                (2.0 * p1)
                + (-p0 + p2) * t
                + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2
                + (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_samples.IsCreated)
            {
                _samples.Dispose();
            }
            _disposed = true;
        }
    }
}
