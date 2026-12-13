using UnityEngine;
using UnityEngine.Rendering;

namespace Velo.Presentation.Assets
{
    /// <summary>
    /// Theme-specific lighting, atmosphere, and URP post-processing configuration.
    /// Swapped automatically whenever a ThemeCatalogSO becomes active.
    /// </summary>
    [CreateAssetMenu(fileName = "ThemeLightingProfile", menuName = "VELO/Themes/Lighting Profile")]
    public sealed class ThemeLightingProfileSO : ScriptableObject
    {
        [Header("Directional Sun Light")]
        public Color SunColor = new Color(1.0f, 0.96f, 0.88f, 1.0f);
        public float SunIntensity = 1.35f;
        public Vector3 SunEulerAngles = new Vector3(42f, -35f, 0f);

        [Header("Ambient & Sky")]
        public Color AmbientSkyColor = new Color(0.55f, 0.72f, 0.92f, 1.0f);
        public Color AmbientEquatorColor = new Color(0.48f, 0.56f, 0.62f, 1.0f);
        public Color AmbientGroundColor = new Color(0.28f, 0.30f, 0.25f, 1.0f);
        public Color CameraClearColor = new Color(0.53f, 0.76f, 0.95f, 1.0f);
        public Material SkyboxMaterial;

        [Header("Fog")]
        public bool EnableFog = true;
        public Color FogColor = new Color(0.68f, 0.82f, 0.94f, 1.0f);
        public float FogDensity = 0.0018f;

        [Header("URP Post-Processing (Optional)")]
        public VolumeProfile PostProcessProfile;

        public void ApplyToScene(Light directionalLight, Volume globalVolume = null)
        {
            if (directionalLight != null)
            {
                directionalLight.color = SunColor;
                directionalLight.intensity = SunIntensity;
                directionalLight.transform.rotation = Quaternion.Euler(SunEulerAngles);
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = AmbientSkyColor;
            RenderSettings.ambientEquatorColor = AmbientEquatorColor;
            RenderSettings.ambientGroundColor = AmbientGroundColor;
            RenderSettings.skybox = SkyboxMaterial;
            RenderSettings.fog = EnableFog;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = FogColor;
            RenderSettings.fogDensity = FogDensity;

            if (globalVolume != null)
            {
                globalVolume.profile = PostProcessProfile;
                globalVolume.enabled = PostProcessProfile != null;
            }
        }
    }
}
