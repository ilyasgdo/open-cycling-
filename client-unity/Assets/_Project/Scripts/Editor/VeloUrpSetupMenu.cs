using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Velo.Editor
{
    /// <summary>
    /// Creates and assigns the project's Universal Render Pipeline (URP) asset &amp; renderer
    /// in GraphicsSettings and all QualitySettings tiers so URP Lit / Simple Lit materials
    /// render properly instead of falling back to magenta error shaders.
    /// </summary>
    public static class VeloUrpSetupMenu
    {
        private const string SettingsDir = "Assets/_Project/Settings";
        private const string UrpAssetPath = SettingsDir + "/VeloURPAsset.asset";
        private const string RendererAssetPath = SettingsDir + "/VeloURPRenderer.asset";

        [MenuItem("VELO/Setup/Configure URP Render Pipeline")]
        public static void ConfigureUrpPipeline()
        {
            EnsureFolder("Assets/_Project");
            EnsureFolder(SettingsDir);

            UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererAssetPath);
            if (rendererData == null)
            {
                rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                rendererData.name = "VeloURPRenderer";
                AssetDatabase.CreateAsset(rendererData, RendererAssetPath);
            }

            UniversalRenderPipelineAsset urpAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(UrpAssetPath);
            if (urpAsset == null)
            {
                urpAsset = UniversalRenderPipelineAsset.Create(rendererData);
                urpAsset.name = "VeloURPAsset";
                urpAsset.supportsHDR = true;
                urpAsset.msaaSampleCount = 4;
                urpAsset.renderScale = 1.0f;
                urpAsset.shadowDistance = 120.0f;
                urpAsset.shadowCascadeCount = 2;
                AssetDatabase.CreateAsset(urpAsset, UrpAssetPath);
            }

            EditorUtility.SetDirty(rendererData);
            EditorUtility.SetDirty(urpAsset);

            // Assign to GraphicsSettings (default render pipeline)
            GraphicsSettings.defaultRenderPipeline = urpAsset;

            // Assign to every QualitySettings level so quality switching never drops back to Built-in RP
            int originalQuality = QualitySettings.GetQualityLevel();
            string[] names = QualitySettings.names;
            for (int i = 0; i < names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, applyExpensiveChanges: false);
                QualitySettings.renderPipeline = urpAsset;
            }
            QualitySettings.SetQualityLevel(originalQuality, applyExpensiveChanges: false);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[VELO] URP Render Pipeline configured: VeloURPAsset assigned to GraphicsSettings and all QualitySettings tiers.");
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path)?.Replace("\\", "/");
            string name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
