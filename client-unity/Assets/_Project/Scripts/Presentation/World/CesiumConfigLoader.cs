using System;
using UnityEngine;

namespace Velo.Presentation.World
{
    [Serializable]
    public sealed class CesiumConfigData
    {
        public string cesiumIonToken;
    }

    /// <summary>
    /// Loads the Cesium ion access token dynamically at runtime from `Assets/Resources/cesium_config.json`
    /// (which is gitignored so personal tokens are never committed to source control).
    /// </summary>
    public static class CesiumConfigLoader
    {
        public const string ResourceName = "cesium_config";

        public static string LoadIonToken()
        {
            TextAsset asset = Resources.Load<TextAsset>(ResourceName);
            if (asset == null || string.IsNullOrWhiteSpace(asset.text))
            {
                Debug.LogWarning("[VELO Cesium] Assets/Resources/cesium_config.json introuvable ou vide.");
                return string.Empty;
            }

            try
            {
                CesiumConfigData cfg = JsonUtility.FromJson<CesiumConfigData>(asset.text);
                return cfg != null && !string.IsNullOrWhiteSpace(cfg.cesiumIonToken)
                    ? cfg.cesiumIonToken.Trim()
                    : string.Empty;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[VELO Cesium] Erreur de lecture cesium_config.json : {ex.Message}");
                return string.Empty;
            }
        }
    }
}
