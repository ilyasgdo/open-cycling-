using System;
using System.Collections.Generic;
using UnityEngine;
using Velo.Core.Data;
using Velo.Core.Data.Analytics;

namespace Velo.Presentation.UI
{
    /// <summary>
    /// Reusable Zero-GC procedural Texture2D chart renderer for the In-Ride Pro HUD and PMC History tab:
    /// - Scrolling 180s Power (Z1-Z7 colored) &amp; Heart Rate curve
    /// - 3 km lookahead elevation profile colored by grade with KOM/Sprint arch markers &amp; rider positions
    /// - 90-day Performance Management Chart (CTL Fitness / ATL Fatigue / TSB Form)
    /// </summary>
    public sealed class HudGraphRenderer : IDisposable
    {
        private readonly int _width;
        private readonly int _height;
        private readonly Texture2D _texture;
        private readonly Color32[] _pixels;
        private bool _disposed;

        private static readonly Color32 BgColor = new Color32(11, 16, 26, 215);
        private static readonly Color32 GridColor = new Color32(34, 46, 68, 220);
        private static readonly Color32 FtpLineColor = new Color32(255, 255, 255, 130);
        private static readonly Color32 HrLineColor = new Color32(245, 76, 84, 255);
        private static readonly Color32 SprintArchColor = new Color32(42, 212, 112, 255);
        private static readonly Color32 KomArchColor = new Color32(248, 76, 86, 255);
        private static readonly Color32 RiderDotColor = new Color32(255, 255, 255, 255);
        private static readonly Color32 PacerDotColor = new Color32(46, 206, 255, 255);

        public Texture2D Texture => _texture;

        public HudGraphRenderer(int width, int height)
        {
            _width = Mathf.Max(64, width);
            _height = Mathf.Max(32, height);
            _texture = new Texture2D(_width, _height, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _pixels = new Color32[_width * _height];
            Clear(BgColor);
            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
        }

        public static Color GetPowerZoneColor(PowerZone zone)
        {
            switch (zone)
            {
                case PowerZone.Z1_ActiveRecovery: return new Color(0.56f, 0.62f, 0.70f, 1.0f);
                case PowerZone.Z2_Endurance: return new Color(0.18f, 0.64f, 0.96f, 1.0f);
                case PowerZone.Z3_Tempo: return new Color(0.18f, 0.80f, 0.44f, 1.0f);
                case PowerZone.Z4_LactateThreshold: return new Color(0.96f, 0.78f, 0.14f, 1.0f);
                case PowerZone.Z5_VO2Max: return new Color(0.99f, 0.45f, 0.12f, 1.0f);
                case PowerZone.Z6_AnaerobicCapacity: return new Color(0.92f, 0.22f, 0.26f, 1.0f);
                case PowerZone.Z7_Neuromuscular:
                default:
                    return new Color(0.76f, 0.24f, 0.92f, 1.0f);
            }
        }

        public static Color32 GetGradeColor32(float gradePercent)
        {
            if (gradePercent >= 10.0f) return new Color32(226, 48, 56, 235);    // Steep red
            if (gradePercent >= 6.0f) return new Color32(248, 114, 34, 235);    // Climb orange
            if (gradePercent >= 3.0f) return new Color32(236, 196, 42, 235);    // Rolling yellow
            if (gradePercent <= -3.0f) return new Color32(52, 152, 238, 235);   // Descent blue
            return new Color32(52, 186, 108, 235);                               // Flat green
        }

        public void RenderPowerAndHrGraph(LiveRideAnalyticsTracker tracker, float ftpWatts, int maxHrBpm)
        {
            if (_disposed || tracker == null) return;
            Clear(BgColor);

            float safeFtp = Mathf.Max(80.0f, ftpWatts);
            float maxPowerScale = Mathf.Max(safeFtp * 1.65f, tracker.MaxPowerWatts * 1.05f, 320.0f);
            float safeMaxHr = Mathf.Max(140.0f, maxHrBpm);

            // Horizontal reference grid lines (25%, 50%, 75%)
            DrawHorizontalLine(_height / 4, GridColor);
            DrawHorizontalLine(_height / 2, GridColor);
            DrawHorizontalLine((_height * 3) / 4, GridColor);

            // FTP dashed line
            int ftpY = Mathf.Clamp(Mathf.RoundToInt((safeFtp / maxPowerScale) * (_height - 6)) + 3, 2, _height - 3);
            for (int x = 0; x < _width; x++)
            {
                if ((x / 5) % 2 == 0)
                {
                    SetPixelSafe(x, ftpY, FtpLineColor);
                }
            }

            int count = tracker.GraphCount;
            if (count > 0)
            {
                int capacity = LiveRideAnalyticsTracker.GraphCapacitySeconds;
                int prevHrX = -1;
                int prevHrY = -1;

                for (int i = 0; i < count; i++)
                {
                    PowerGraphPoint pt = tracker.GetGraphPointChronological(i);
                    int x0 = ((capacity - count + i) * _width) / capacity;
                    int x1 = ((capacity - count + i + 1) * _width) / capacity;
                    if (x1 <= x0) x1 = x0 + 1;

                    int barTop = Mathf.Clamp(Mathf.RoundToInt((pt.PowerWatts / maxPowerScale) * (_height - 6)) + 2, 2, _height - 2);
                    Color32 zoneCol = GetPowerZoneColor(pt.Zone);
                    zoneCol.a = 215;

                    for (int x = x0; x < x1 && x < _width; x++)
                    {
                        for (int y = 2; y < barTop; y++)
                        {
                            _pixels[y * _width + x] = zoneCol;
                        }
                    }

                    if (pt.HeartRateBpm > 30.0f)
                    {
                        int hrX = Mathf.Clamp((x0 + x1) / 2, 0, _width - 1);
                        int hrY = Mathf.Clamp(Mathf.RoundToInt(((pt.HeartRateBpm - 40.0f) / (safeMaxHr - 40.0f)) * (_height - 8)) + 4, 3, _height - 3);
                        if (prevHrX >= 0)
                        {
                            DrawLine(prevHrX, prevHrY, hrX, hrY, HrLineColor);
                        }
                        prevHrX = hrX;
                        prevHrY = hrY;
                    }
                }
            }

            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
        }

        public void RenderElevationProfile(
            float[] altitudes,
            float[] gradesPercent,
            int sampleCount,
            float[] archNormPositions,
            bool[] archIsKom,
            int archCount,
            float[] pacerNormPositions,
            int pacerCount)
        {
            if (_disposed || altitudes == null || gradesPercent == null || sampleCount < 2) return;
            Clear(BgColor);

            float minAlt = altitudes[0];
            float maxAlt = altitudes[0];
            for (int i = 1; i < sampleCount; i++)
            {
                if (altitudes[i] < minAlt) minAlt = altitudes[i];
                if (altitudes[i] > maxAlt) maxAlt = altitudes[i];
            }

            float span = Mathf.Max(25.0f, (maxAlt - minAlt) * 1.25f);
            float baseAlt = minAlt - span * 0.1f;

            DrawHorizontalLine(_height / 3, GridColor);
            DrawHorizontalLine((_height * 2) / 3, GridColor);

            // Fill grade-colored elevation area
            for (int x = 0; x < _width; x++)
            {
                float u = (float)x / (_width - 1);
                float fIdx = u * (sampleCount - 1);
                int i0 = Mathf.Clamp((int)fIdx, 0, sampleCount - 2);
                float frac = fIdx - i0;
                float alt = Mathf.Lerp(altitudes[i0], altitudes[i0 + 1], frac);
                float grade = Mathf.Lerp(gradesPercent[i0], gradesPercent[i0 + 1], frac);

                int topY = Mathf.Clamp(Mathf.RoundToInt(((alt - baseAlt) / span) * (_height - 10)) + 4, 4, _height - 4);
                Color32 fillCol = GetGradeColor32(grade);
                Color32 darkFill = new Color32((byte)(fillCol.r / 2), (byte)(fillCol.g / 2), (byte)(fillCol.b / 2), 185);

                for (int y = 2; y < topY - 2; y++)
                {
                    _pixels[y * _width + x] = darkFill;
                }
                for (int y = Mathf.Max(2, topY - 2); y <= topY; y++)
                {
                    _pixels[y * _width + x] = fillCol;
                }
            }

            // Sprint / KOM arch markers
            if (archNormPositions != null && archIsKom != null)
            {
                for (int a = 0; a < archCount; a++)
                {
                    int ax = Mathf.Clamp(Mathf.RoundToInt(archNormPositions[a] * (_width - 1)), 2, _width - 3);
                    Color32 col = archIsKom[a] ? KomArchColor : SprintArchColor;
                    for (int y = 2; y < _height - 2; y++)
                    {
                        if (y % 2 == 0) SetPixelSafe(ax, y, col);
                    }
                    DrawFilledDot(ax, _height - 6, 3, col);
                }
            }

            // Nearby riders / RoboPacers dots along upcoming profile
            if (pacerNormPositions != null)
            {
                for (int p = 0; p < pacerCount; p++)
                {
                    float norm = Mathf.Clamp01(pacerNormPositions[p]);
                    int px = Mathf.Clamp(Mathf.RoundToInt(norm * (_width - 1)), 3, _width - 4);
                    int idx = Mathf.Clamp(Mathf.RoundToInt(norm * (sampleCount - 1)), 0, sampleCount - 1);
                    int py = Mathf.Clamp(Mathf.RoundToInt(((altitudes[idx] - baseAlt) / span) * (_height - 10)) + 6, 4, _height - 5);
                    DrawFilledDot(px, py, 2, PacerDotColor);
                }
            }

            // Local rider marker at left edge (x = 8%)
            int localX = Mathf.RoundToInt(_width * 0.08f);
            int localIdx = Mathf.Clamp(Mathf.RoundToInt(0.08f * (sampleCount - 1)), 0, sampleCount - 1);
            int localY = Mathf.Clamp(Mathf.RoundToInt(((altitudes[localIdx] - baseAlt) / span) * (_height - 10)) + 6, 5, _height - 5);
            DrawFilledDot(localX, localY, 4, RiderDotColor);

            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
        }

        public void RenderPmcChart(IReadOnlyList<FitnessCurvePoint> points)
        {
            if (_disposed) return;
            Clear(BgColor);

            int zeroY = _height / 3;
            DrawHorizontalLine(zeroY, GridColor);
            DrawHorizontalLine((_height * 2) / 3, GridColor);

            if (points == null || points.Count < 2)
            {
                _texture.SetPixels32(_pixels);
                _texture.Apply(false);
                return;
            }

            float maxVal = 40.0f;
            float minTsb = -25.0f;
            for (int i = 0; i < points.Count; i++)
            {
                FitnessCurvePoint pt = points[i];
                if (pt.CtlFitness > maxVal) maxVal = pt.CtlFitness;
                if (pt.AtlFatigue > maxVal) maxVal = pt.AtlFatigue;
                if (pt.TsbForm < minTsb) minTsb = pt.TsbForm;
            }

            float topRange = maxVal * 1.15f;
            float negRange = Mathf.Max(25.0f, -minTsb * 1.15f);

            Color32 ctlCol = new Color32(44, 168, 250, 255);    // Blue Fitness
            Color32 atlCol = new Color32(252, 108, 32, 255);    // Orange Fatigue
            Color32 tsbPosCol = new Color32(44, 206, 112, 210); // Green Fresh
            Color32 tsbNegCol = new Color32(226, 68, 74, 200);  // Red Fatigued

            int prevX = 0;
            int prevCtlY = zeroY;
            int prevAtlY = zeroY;

            for (int i = 0; i < points.Count; i++)
            {
                FitnessCurvePoint pt = points[i];
                int x = Mathf.RoundToInt(((float)i / (points.Count - 1)) * (_width - 1));
                int ctlY = Mathf.Clamp(zeroY + Mathf.RoundToInt((pt.CtlFitness / topRange) * (_height - zeroY - 6)), 4, _height - 4);
                int atlY = Mathf.Clamp(zeroY + Mathf.RoundToInt((pt.AtlFatigue / topRange) * (_height - zeroY - 6)), 4, _height - 4);

                // TSB vertical bar from zeroY
                int tsbY = pt.TsbForm >= 0.0f
                    ? Mathf.Clamp(zeroY + Mathf.RoundToInt((pt.TsbForm / topRange) * (_height - zeroY - 6)), zeroY, _height - 4)
                    : Mathf.Clamp(zeroY - Mathf.RoundToInt((-pt.TsbForm / negRange) * (zeroY - 4)), 4, zeroY);
                Color32 tsbCol = pt.TsbForm >= 0.0f ? tsbPosCol : tsbNegCol;
                int yMin = Mathf.Min(zeroY, tsbY);
                int yMax = Mathf.Max(zeroY, tsbY);
                for (int y = yMin; y <= yMax; y++)
                {
                    SetPixelSafe(x, y, tsbCol);
                }

                if (i > 0)
                {
                    DrawLine(prevX, prevCtlY, x, ctlY, ctlCol);
                    DrawLine(prevX, prevAtlY, x, atlY, atlCol);
                }
                prevX = x;
                prevCtlY = ctlY;
                prevAtlY = atlY;
            }

            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
        }

        private void Clear(Color32 color)
        {
            for (int i = 0; i < _pixels.Length; i++)
            {
                _pixels[i] = color;
            }
        }

        private void DrawHorizontalLine(int y, Color32 color)
        {
            if (y < 0 || y >= _height) return;
            int rowOffset = y * _width;
            for (int x = 0; x < _width; x++)
            {
                _pixels[rowOffset + x] = color;
            }
        }

        private void DrawLine(int x0, int y0, int x1, int y1, Color32 color)
        {
            int dx = Mathf.Abs(x1 - x0);
            int sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0);
            int sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;

            while (true)
            {
                SetPixelSafe(x0, y0, color);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy)
                {
                    err += dy;
                    x0 += sx;
                }
                if (e2 <= dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        private void DrawFilledDot(int cx, int cy, int radius, Color32 color)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy <= r2)
                    {
                        SetPixelSafe(cx + dx, cy + dy, color);
                    }
                }
            }
        }

        private void SetPixelSafe(int x, int y, Color32 color)
        {
            if (x >= 0 && x < _width && y >= 0 && y < _height)
            {
                _pixels[y * _width + x] = color;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_texture != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_texture);
                else UnityEngine.Object.DestroyImmediate(_texture);
            }
        }
    }
}
