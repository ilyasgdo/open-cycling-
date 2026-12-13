using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Velo.Core.Data.Routes;
using Velo.Procedural.Geo;

namespace Velo.Presentation.World
{
    public enum WorldRenderMode
    {
        Procedural = 0,
        CesiumGoogleHybrid = 1
    }

    /// <summary>
    /// Decoupled runtime contract implemented by `Velo.CesiumBridge` whenever `com.cesium.unity`
    /// and `com.unity.splines` are installed in Unity Package Manager.
    /// Keeps the project 100% compilable even before Cesium for Unity is installed!
    /// </summary>
    public interface ICesiumWorldBridge : IDisposable
    {
        bool IsAvailable { get; }
        bool IsActive { get; }
        bool IsCorridorClippingEnabled { get; }
        bool IsHighDetailMode { get; }
        float LoadProgress01 { get; }
        int LoadedTileCount { get; }
        float CalibratedGeoidOffsetMeters { get; }
        string StatusMessage { get; }

        void Initialize(Transform parentRoot, string ionAccessToken, long ionAssetId);
        void ConfigureForRoute(
            RoutePackage package,
            GeoProjectionEnu projection,
            List<float3> corridorPolygonEnu,
            float manualHeightOffsetMeters);
        void SetActive(bool active);
        void SetCorridorClippingEnabled(bool enabled);
        void SetHighDetailMode(bool highDetail);
        void SetManualHeightOffset(float manualHeightOffsetMeters);
        Task<float> AutoCalibrateHeightAsync(
            RoutePackage package,
            GeoProjectionEnu projection,
            float manualHeightOffsetMeters,
            int focusTrackPointIndex = 0,
            CancellationToken ct = default);
    }

    /// <summary>
    /// Auto-populated by `Velo.CesiumBridge` via `[RuntimeInitializeOnLoadMethod]` when `com.cesium.unity` is installed.
    /// </summary>
    public static class CesiumBridgeRegistry
    {
        private static Func<ICesiumWorldBridge> _factory;

        public static bool IsCesiumBridgeRegistered => _factory != null;

        public static void RegisterFactory(Func<ICesiumWorldBridge> factory)
        {
            _factory = factory;
        }

        public static ICesiumWorldBridge CreateBridge()
        {
            return _factory != null ? _factory() : null;
        }
    }
}
