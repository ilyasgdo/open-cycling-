using System;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Velo.Editor
{
    /// <summary>
    /// Builds the complete standalone Apple Silicon macOS application (`../dist/VELO.app`):
    /// 1. Ensures URP Render Pipeline &amp; PlayerSettings (Run In Background, Resizable Window, Bundle ID)
    /// 2. Builds Addressables Player Content (Theme_v1_Stylized, Theme_v2_Photoreal, Theme_Debug_Primitive)
    /// 3. Compiles StandaloneOSX player to `../dist/VELO.app`
    /// </summary>
    public static class VeloMacOsAppBuilder
    {
        [MenuItem("VELO/Build/Build Complete macOS App (dist/VELO.app)")]
        public static void BuildMacOsApp()
        {
            // 1. Ensure URP pipeline is active
            VeloUrpSetupMenu.ConfigureUrpPipeline();

            // 2. Configure standalone macOS PlayerSettings
            PlayerSettings.companyName = "VELO";
            PlayerSettings.productName = "VELO";
            PlayerSettings.bundleVersion = "1.0.0";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "com.velo.simulator");
            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1440;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;

            // Ensure macOS native BLE bundle is configured for StandaloneOSX arm64
            string bleBundleAssetPath = "Assets/Plugins/macOS/VeloBleMacOS.bundle";
            PluginImporter bleImporter = AssetImporter.GetAtPath(bleBundleAssetPath) as PluginImporter;
            if (bleImporter != null)
            {
                bleImporter.SetCompatibleWithAnyPlatform(false);
                bleImporter.SetCompatibleWithEditor(true);
                bleImporter.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, true);
                bleImporter.SaveAndReimport();
            }

            // 3. Build Addressables Player Content (all Themes)
            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings != null)
            {
                Debug.Log("[VELO Build] Building Addressables Player Content (Theme v1 + Theme v2 Photoreal)...");
                AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult addrResult);
                if (!string.IsNullOrEmpty(addrResult.Error))
                {
                    throw new Exception($"Addressables build failed: {addrResult.Error}");
                }
                Debug.Log($"[VELO Build] Addressables build succeeded in {addrResult.Duration:F1}s.");
            }

            // 4. Build StandaloneOSX player into ../dist/VELO.app
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string distDir = Path.GetFullPath(Path.Combine(projectRoot, "../dist"));
            Directory.CreateDirectory(distDir);
            string outputAppPath = Path.Combine(distDir, "VELO.app");

            string[] scenes =
            {
                "Assets/_Project/Scenes/MainRide.unity",
                "Assets/_Project/Scenes/Sandbox_Phase01.unity"
            };

            BuildPlayerOptions buildOptions = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputAppPath,
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.None
            };

            Debug.Log($"[VELO Build] Building macOS player -> {outputAppPath}");
            BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"macOS Player build failed: {report.summary.result} (errors={report.summary.totalErrors})");
            }

            Debug.Log($"[VELO Build] macOS VELO.app build SUCCEEDED! Size={report.summary.totalSize / (1024.0 * 1024.0):F1} MB, Time={report.summary.totalTime.TotalSeconds:F1}s");
        }

        [MenuItem("VELO/Build/Build Complete Windows x64 App (dist/VELO-Windows-x64/VELO.exe)")]
        public static void BuildWindows64App()
        {
            VeloUrpSetupMenu.ConfigureUrpPipeline();

            PlayerSettings.companyName = "VELO";
            PlayerSettings.productName = "VELO";
            PlayerSettings.bundleVersion = "1.0.0";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "com.velo.simulator");
            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1440;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;

            // Ensure macOS-only BLE bundle is excluded from Windows builds
            string bleBundleAssetPath = "Assets/Plugins/macOS/VeloBleMacOS.bundle";
            PluginImporter bleImporter = AssetImporter.GetAtPath(bleBundleAssetPath) as PluginImporter;
            if (bleImporter != null)
            {
                bleImporter.SetCompatibleWithAnyPlatform(false);
                bleImporter.SetCompatibleWithEditor(true);
                bleImporter.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, true);
                bleImporter.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, false);
                bleImporter.SaveAndReimport();
            }

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
                {
                    throw new Exception("Windows Build Support (StandaloneWindows64) is not installed for this Unity Editor.");
                }
            }

            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings != null)
            {
                Debug.Log("[VELO Build] Building Addressables Player Content for Windows x64...");
                AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult addrResult);
                if (!string.IsNullOrEmpty(addrResult.Error))
                {
                    throw new Exception($"Windows Addressables build failed: {addrResult.Error}");
                }
                Debug.Log($"[VELO Build] Windows Addressables build succeeded in {addrResult.Duration:F1}s.");
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string distDir = Path.GetFullPath(Path.Combine(projectRoot, "../dist/VELO-Windows-x64"));
            if (Directory.Exists(distDir)) Directory.Delete(distDir, recursive: true);
            Directory.CreateDirectory(distDir);
            string outputExePath = Path.Combine(distDir, "VELO.exe");

            string[] scenes =
            {
                "Assets/_Project/Scenes/MainRide.unity",
                "Assets/_Project/Scenes/Sandbox_Phase01.unity"
            };

            BuildPlayerOptions buildOptions = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputExePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            Debug.Log($"[VELO Build] Building Windows x64 player -> {outputExePath}");
            BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"Windows Player build failed: {report.summary.result} (errors={report.summary.totalErrors})");
            }

            // Switch active target back to macOS so local Editor workflow stays instant
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX);

            Debug.Log($"[VELO Build] Windows VELO.exe build SUCCEEDED! Size={report.summary.totalSize / (1024.0 * 1024.0):F1} MB, Time={report.summary.totalTime.TotalSeconds:F1}s");
        }
    }
}
