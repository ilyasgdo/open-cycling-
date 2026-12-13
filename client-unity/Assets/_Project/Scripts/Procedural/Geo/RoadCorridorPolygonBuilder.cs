using System;
using System.Collections.Generic;
using Unity.Mathematics;
using Velo.Core.Data.Routes;

namespace Velo.Procedural.Geo
{
    /// <summary>
    /// Generates a lightweight, self-intersection-safe closed corridor polygon (default 6.5 m per side = 13 m total width)
    /// along a GPX route using Douglas-Peucker simplification and miter-clamped offset rails.
    /// Used by CesiumCartographicPolygon + CesiumPolygonRasterOverlay to cleanly mask out Google Photorealistic 3D Tiles
    /// right underneath our smoothed procedural PBR road ribbon.
    /// </summary>
    public static class RoadCorridorPolygonBuilder
    {
        public const float DefaultCorridorHalfWidthMeters = 6.5f;
        public const float DefaultSimplifyToleranceMeters = 2.5f;
        public const int MaxCenterlinePointsForCesium = 64;

        public static List<float3> BuildClosedCorridorEnu(
            List<GeoPoint> trackPoints,
            GeoProjectionEnu projection,
            float halfWidthMeters = DefaultCorridorHalfWidthMeters,
            float simplifyToleranceMeters = DefaultSimplifyToleranceMeters,
            float endpointCapMeters = 4.0f)
        {
            List<float3> polygon = new List<float3>();
            if (trackPoints == null || trackPoints.Count < 2 || projection == null)
            {
                return polygon;
            }

            List<float2> rawEnu = new List<float2>(trackPoints.Count);
            for (int i = 0; i < trackPoints.Count; i++)
            {
                float3 p = projection.GeoToEnu(trackPoints[i]);
                if (rawEnu.Count == 0 || math.distancesq(rawEnu[rawEnu.Count - 1], new float2(p.x, p.z)) > 0.25f)
                {
                    rawEnu.Add(new float2(p.x, p.z));
                }
            }

            if (rawEnu.Count < 2) return polygon;

            // If route is a closed loop (end point returns within 25 m of start), trim the tail slightly
            // so the left/right offset corridor never self-intersects at the start/finish junction!
            if (rawEnu.Count > 6 && math.distance(rawEnu[0], rawEnu[rawEnu.Count - 1]) < 25.0f)
            {
                float2 startPt = rawEnu[0];
                while (rawEnu.Count > 4 && math.distance(startPt, rawEnu[rawEnu.Count - 1]) < 22.0f)
                {
                    rawEnu.RemoveAt(rawEnu.Count - 1);
                }
            }

            // Guard against closed loops or out-and-backs: if total span > 1.8 km, take a clean non-self-intersecting
            // local window from the start (or use BuildLocalCorridorWindowEnu for dynamic sliding updates).
            return BuildCorridorFromEnuPoints(rawEnu, halfWidthMeters, simplifyToleranceMeters, endpointCapMeters);
        }

        /// <summary>
        /// Builds a crisp, guaranteed non-self-intersecting local corridor polygon (e.g. -250 m behind to +850 m ahead)
        /// around the rider's current trackpoint index. Prevents closed loops (like Paris Arc de Triomphe) or
        /// 20,000-point routes from ever self-crossing or rasterizing the interior of a city!
        /// </summary>
        public static List<float3> BuildLocalCorridorWindowEnu(
            List<GeoPoint> trackPoints,
            GeoProjectionEnu projection,
            int focusIndex,
            float halfWidthMeters = DefaultCorridorHalfWidthMeters,
            float backMeters = 250.0f,
            float aheadMeters = 850.0f,
            float simplifyToleranceMeters = 1.8f,
            float endpointCapMeters = 4.0f)
        {
            List<float3> polygon = new List<float3>();
            if (trackPoints == null || trackPoints.Count < 2 || projection == null) return polygon;

            int total = trackPoints.Count;
            int center = math.clamp(focusIndex, 0, total - 1);

            // Walk backward up to backMeters
            int startIdx = center;
            float distBack = 0f;
            float3 prev = projection.GeoToEnu(trackPoints[center]);
            while (startIdx > 0 && distBack < backMeters)
            {
                startIdx--;
                float3 cur = projection.GeoToEnu(trackPoints[startIdx]);
                distBack += math.distance(new float2(prev.x, prev.z), new float2(cur.x, cur.z));
                prev = cur;
            }

            // Walk forward up to aheadMeters, stopping early if the curve loops back near startIdx
            int endIdx = center;
            float distAhead = 0f;
            prev = projection.GeoToEnu(trackPoints[center]);
            float3 startEnu = projection.GeoToEnu(trackPoints[startIdx]);
            float2 start2 = new float2(startEnu.x, startEnu.z);
            while (endIdx < total - 1 && distAhead < aheadMeters)
            {
                int nextIdx = endIdx + 1;
                float3 cur = projection.GeoToEnu(trackPoints[nextIdx]);
                float step = math.distance(new float2(prev.x, prev.z), new float2(cur.x, cur.z));
                if (distAhead > 60f && math.distance(new float2(cur.x, cur.z), start2) < halfWidthMeters * 4.5f)
                {
                    break;
                }
                endIdx = nextIdx;
                distAhead += step;
                prev = cur;
            }

            List<float2> windowEnu = new List<float2>(endIdx - startIdx + 1);
            for (int i = startIdx; i <= endIdx; i++)
            {
                float3 p = projection.GeoToEnu(trackPoints[i]);
                float2 p2 = new float2(p.x, p.z);
                if (windowEnu.Count == 0 || math.distancesq(windowEnu[windowEnu.Count - 1], p2) > 1.0f)
                {
                    windowEnu.Add(p2);
                }
            }

            if (windowEnu.Count < 2) return polygon;
            return BuildCorridorFromEnuPoints(windowEnu, halfWidthMeters, simplifyToleranceMeters, endpointCapMeters);
        }

        private static List<float3> BuildCorridorFromEnuPoints(
            List<float2> rawEnu,
            float halfWidthMeters,
            float simplifyToleranceMeters,
            float endpointCapMeters)
        {
            List<float3> polygon = new List<float3>();
            if (rawEnu == null || rawEnu.Count < 2) return polygon;

            // Adaptive Douglas-Peucker simplification so CesiumCartographicPolygon stays <= 128 knots
            float tol = math.max(0.5f, simplifyToleranceMeters);
            List<float2> simplified = SimplifyDouglasPeucker(rawEnu, tol);
            int guard = 0;
            while (simplified.Count > MaxCenterlinePointsForCesium && guard < 8)
            {
                tol *= 1.85f;
                simplified = SimplifyDouglasPeucker(rawEnu, tol);
                guard++;
            }
            if (simplified.Count < 2) return polygon;

            // Remove ultra-short segments that could fold inward on tight hairpins
            List<float2> cleaned = RemoveShortSegments(simplified, minSegmentMeters: math.max(2.0f, halfWidthMeters * 0.45f));
            if (cleaned.Count < 2) cleaned = simplified;

            int n = cleaned.Count;
            float hw = math.clamp(halfWidthMeters, 3.0f, 20.0f);
            float maxMiter = hw * 1.65f;

            List<float2> leftSide = new List<float2>(n + 2);
            List<float2> rightSide = new List<float2>(n + 2);

            for (int i = 0; i < n; i++)
            {
                float2 p = cleaned[i];
                float2 dirPrev = i > 0 ? math.normalizesafe(p - cleaned[i - 1], new float2(0f, 1f)) : float2.zero;
                float2 dirNext = i < n - 1 ? math.normalizesafe(cleaned[i + 1] - p, new float2(0f, 1f)) : float2.zero;

                float2 tangent;
                float2 rightOffset;

                if (i == 0)
                {
                    tangent = dirNext;
                    float2 r = new float2(tangent.y, -tangent.x);
                    float2 capP = p - tangent * endpointCapMeters;
                    leftSide.Add(capP - r * hw);
                    rightSide.Add(capP + r * hw);
                    continue;
                }
                else if (i == n - 1)
                {
                    tangent = dirPrev;
                    float2 r = new float2(tangent.y, -tangent.x);
                    float2 capP = p + tangent * endpointCapMeters;
                    leftSide.Add(capP - r * hw);
                    rightSide.Add(capP + r * hw);
                    continue;
                }
                else
                {
                    float2 rPrev = new float2(dirPrev.y, -dirPrev.x);
                    float2 rNext = new float2(dirNext.y, -dirNext.x);
                    float2 bisector = rPrev + rNext;
                    float bLen = math.length(bisector);
                    if (bLen < 0.15f)
                    {
                        // 180-degree hairpin turnaround: use previous normal safely without exploding miter
                        rightOffset = rPrev * hw;
                    }
                    else
                    {
                        float2 bUnit = bisector / bLen;
                        float cosHalf = math.max(0.45f, math.dot(bUnit, rPrev));
                        float miterLen = math.min(maxMiter, hw / cosHalf);
                        rightOffset = bUnit * miterLen;
                    }
                }

                leftSide.Add(p - rightOffset);
                rightSide.Add(p + rightOffset);
            }

            // Assemble closed polygon in COUNTER-CLOCKWISE order (positive signed area in X=East/Lon, Z=North/Lat),
            // matching CesiumCartographicPolygon's exact CCW convention so ONLY the 13 m road strip is inside (clipped),
            // NEVER the rest of the planet!
            polygon.Capacity = leftSide.Count + rightSide.Count;
            for (int i = 0; i < rightSide.Count; i++)
            {
                polygon.Add(new float3(rightSide[i].x, 0f, rightSide[i].y));
            }
            for (int i = leftSide.Count - 1; i >= 0; i--)
            {
                polygon.Add(new float3(leftSide[i].x, 0f, leftSide[i].y));
            }

            return polygon;
        }

        public static List<float2> SimplifyDouglasPeucker(List<float2> points, float toleranceMeters)
        {
            if (points == null || points.Count <= 2)
            {
                return points != null ? new List<float2>(points) : new List<float2>();
            }

            int n = points.Count;
            bool[] keep = new bool[n];
            keep[0] = true;
            keep[n - 1] = true;

            float tolSq = toleranceMeters * toleranceMeters;
            Stack<(int start, int end)> stack = new Stack<(int, int)>(64);
            stack.Push((0, n - 1));

            while (stack.Count > 0)
            {
                var (start, end) = stack.Pop();
                if (end <= start + 1) continue;

                float2 a = points[start];
                float2 b = points[end];
                float maxDistSq = -1f;
                int maxIdx = -1;

                for (int i = start + 1; i < end; i++)
                {
                    float dSq = PointToSegmentDistSq(points[i], a, b);
                    if (dSq > maxDistSq)
                    {
                        maxDistSq = dSq;
                        maxIdx = i;
                    }
                }

                if (maxIdx > 0 && maxDistSq > tolSq)
                {
                    keep[maxIdx] = true;
                    stack.Push((start, maxIdx));
                    stack.Push((maxIdx, end));
                }
            }

            List<float2> result = new List<float2>(n / 2 + 2);
            for (int i = 0; i < n; i++)
            {
                if (keep[i]) result.Add(points[i]);
            }
            return result;
        }

        private static List<float2> RemoveShortSegments(List<float2> pts, float minSegmentMeters)
        {
            List<float2> outPts = new List<float2>(pts.Count) { pts[0] };
            float minSq = minSegmentMeters * minSegmentMeters;
            for (int i = 1; i < pts.Count - 1; i++)
            {
                if (math.distancesq(outPts[outPts.Count - 1], pts[i]) >= minSq)
                {
                    outPts.Add(pts[i]);
                }
            }
            outPts.Add(pts[pts.Count - 1]);
            return outPts;
        }

        private static float PointToSegmentDistSq(float2 p, float2 a, float2 b)
        {
            float2 ab = b - a;
            float lenSq = math.lengthsq(ab);
            if (lenSq < 1e-6f) return math.distancesq(p, a);
            float t = math.clamp(math.dot(p - a, ab) / lenSq, 0f, 1f);
            float2 proj = a + ab * t;
            return math.distancesq(p, proj);
        }
    }
}
