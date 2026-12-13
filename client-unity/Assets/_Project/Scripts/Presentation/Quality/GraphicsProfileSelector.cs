using UnityEngine;

namespace Velo.Presentation.Quality
{
    public enum GraphicsQualityTier : byte
    {
        Low = 0,
        Medium = 1,
        High = 2,
        Ultra = 3
    }

    public struct GraphicsProfileSettings
    {
        public GraphicsQualityTier Tier;
        public bool PreferThemeV2Photoreal;
        public float PropDensityScale;
        public float DrawDistanceMeters;
        public int MaxAoiNeighbors;
        public int TargetFrameRate;
    }

    /// <summary>
    /// Adaptive multiplatform graphics profile selector (macOS, Windows, iOS, Android).
    /// Maps hardware capabilities to Theme v1 (Stylized / high perf) vs Theme v2 (Photoreal)
    /// and scales prop density, draw distance, and AoI budget without touching gameplay code.
    /// </summary>
    public static class GraphicsProfileSelector
    {
        public static GraphicsQualityTier DetectRecommendedTier()
        {
            if (Application.isMobilePlatform)
            {
                return SystemInfo.systemMemorySize >= 6000 ? GraphicsQualityTier.Medium : GraphicsQualityTier.Low;
            }

            // Apple Silicon unified memory or dedicated desktop GPU >= 4 GB VRAM
            if (SystemInfo.graphicsMemorySize >= 4096 || SystemInfo.systemMemorySize >= 16000)
            {
                return GraphicsQualityTier.High;
            }

            if (SystemInfo.graphicsMemorySize >= 2048)
            {
                return GraphicsQualityTier.Medium;
            }

            return GraphicsQualityTier.Low;
        }

        public static GraphicsProfileSettings GetSettings(GraphicsQualityTier tier)
        {
            switch (tier)
            {
                case GraphicsQualityTier.Low:
                    return new GraphicsProfileSettings
                    {
                        Tier = GraphicsQualityTier.Low,
                        PreferThemeV2Photoreal = false,
                        PropDensityScale = 0.50f,
                        DrawDistanceMeters = 800.0f,
                        MaxAoiNeighbors = 50,
                        TargetFrameRate = 60
                    };
                case GraphicsQualityTier.Medium:
                    return new GraphicsProfileSettings
                    {
                        Tier = GraphicsQualityTier.Medium,
                        PreferThemeV2Photoreal = !Application.isMobilePlatform,
                        PropDensityScale = 0.75f,
                        DrawDistanceMeters = 1200.0f,
                        MaxAoiNeighbors = 75,
                        TargetFrameRate = 60
                    };
                case GraphicsQualityTier.High:
                    return new GraphicsProfileSettings
                    {
                        Tier = GraphicsQualityTier.High,
                        PreferThemeV2Photoreal = true,
                        PropDensityScale = 1.00f,
                        DrawDistanceMeters = 1600.0f,
                        MaxAoiNeighbors = 100,
                        TargetFrameRate = 60
                    };
                default:
                    return new GraphicsProfileSettings
                    {
                        Tier = GraphicsQualityTier.Ultra,
                        PreferThemeV2Photoreal = true,
                        PropDensityScale = 1.00f,
                        DrawDistanceMeters = 2000.0f,
                        MaxAoiNeighbors = 100,
                        TargetFrameRate = 120
                    };
            }
        }

        public static GraphicsProfileSettings ApplyTier(GraphicsQualityTier tier)
        {
            GraphicsProfileSettings settings = GetSettings(tier);
            Application.targetFrameRate = settings.TargetFrameRate;
            if (QualitySettings.names != null && QualitySettings.names.Length > 0)
            {
                int idx = Mathf.Clamp((int)tier, 0, QualitySettings.names.Length - 1);
                QualitySettings.SetQualityLevel(idx, applyExpensiveChanges: false);
            }
            return settings;
        }
    }
}
