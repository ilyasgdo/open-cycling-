using System;
using Unity.Mathematics;

namespace Velo.Procedural.Spline
{
    /// <summary>
    /// Removes staircase DEM altitude noise and enforces continuous slope derivatives
    /// (max grade change <= 1% per 5 m) so smart trainers (Geoid VE200) feel completely smooth.
    /// </summary>
    public static class ElevationSmoother
    {
        public const float DefaultGaussianSigmaMeters = 6.5f;
        public const float MaxGradeDeltaPer5Meters = 0.01f; // <= 1% slope jump over 5 m

        /// <summary>
        /// Smooths the Y (elevation) coordinate of ENU control points in-place while preserving X/Z geometry.
        /// </summary>
        public static void SmoothEnuElevations(
            double3[] enuPoints,
            bool isLoop,
            float gaussianSigmaMeters = DefaultGaussianSigmaMeters,
            int smoothingPasses = 2)
        {
            int n = enuPoints != null ? enuPoints.Length : 0;
            if (n < 3) return;

            double[] arcLengths = new double[n];
            arcLengths[0] = 0.0;
            for (int i = 1; i < n; i++)
            {
                double dx = enuPoints[i].x - enuPoints[i - 1].x;
                double dz = enuPoints[i].z - enuPoints[i - 1].z;
                arcLengths[i] = arcLengths[i - 1] + Math.Sqrt(dx * dx + dz * dz);
            }

            double[] yCur = new double[n];
            double[] yTmp = new double[n];
            for (int i = 0; i < n; i++) yCur[i] = enuPoints[i].y;

            double twoSigmaSq = 2.0 * gaussianSigmaMeters * gaussianSigmaMeters;
            double windowRadius = gaussianSigmaMeters * 2.5;

            // Pass 1: Distance-weighted Gaussian smoothing along arc length
            for (int pass = 0; pass < smoothingPasses; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    double si = arcLengths[i];
                    double sumW = 0.0;
                    double sumWY = 0.0;

                    for (int j = i; j >= 0; j--)
                    {
                        double ds = si - arcLengths[j];
                        if (ds > windowRadius) break;
                        double w = Math.Exp(-(ds * ds) / twoSigmaSq);
                        sumW += w;
                        sumWY += w * yCur[j];
                    }

                    for (int j = i + 1; j < n; j++)
                    {
                        double ds = arcLengths[j] - si;
                        if (ds > windowRadius) break;
                        double w = Math.Exp(-(ds * ds) / twoSigmaSq);
                        sumW += w;
                        sumWY += w * yCur[j];
                    }

                    yTmp[i] = sumW > 0.0 ? sumWY / sumW : yCur[i];
                }

                if (isLoop)
                {
                    double avgEnd = 0.5 * (yTmp[0] + yTmp[n - 1]);
                    yTmp[0] = avgEnd;
                    yTmp[n - 1] = avgEnd;
                }

                Array.Copy(yTmp, yCur, n);
            }

            // Pass 2: Enforce bounded second derivative (|delta grade| <= 0.01 per 5 m)
            EnforceBoundedSlopeRate(arcLengths, yCur, MaxGradeDeltaPer5Meters / 5.0);

            for (int i = 0; i < n; i++)
            {
                enuPoints[i] = new double3(enuPoints[i].x, yCur[i], enuPoints[i].z);
            }
        }

        private static void EnforceBoundedSlopeRate(double[] s, double[] y, double maxGradeRatePerMeter)
        {
            int n = s.Length;
            if (n < 3) return;

            double[] grades = new double[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                double ds = Math.Max(0.5, s[i + 1] - s[i]);
                grades[i] = Math.Clamp((y[i + 1] - y[i]) / ds, -0.25, 0.25);
            }

            // Forward + backward slew-rate limiting on slope derivative
            for (int iter = 0; iter < 3; iter++)
            {
                for (int i = 1; i < grades.Length; i++)
                {
                    double ds = Math.Max(0.5, s[i + 1] - s[i]);
                    double maxDelta = maxGradeRatePerMeter * ds;
                    double diff = grades[i] - grades[i - 1];
                    if (Math.Abs(diff) > maxDelta)
                    {
                        grades[i] = grades[i - 1] + Math.Sign(diff) * maxDelta;
                    }
                }

                for (int i = grades.Length - 2; i >= 0; i--)
                {
                    double ds = Math.Max(0.5, s[i + 1] - s[i]);
                    double maxDelta = maxGradeRatePerMeter * ds;
                    double diff = grades[i] - grades[i + 1];
                    if (Math.Abs(diff) > maxDelta)
                    {
                        grades[i] = grades[i + 1] + Math.Sign(diff) * maxDelta;
                    }
                }
            }

            // Reconstruct smoothed elevations from bounded grades
            for (int i = 0; i < n - 1; i++)
            {
                double ds = s[i + 1] - s[i];
                y[i + 1] = y[i] + grades[i] * ds;
            }
        }
    }
}
