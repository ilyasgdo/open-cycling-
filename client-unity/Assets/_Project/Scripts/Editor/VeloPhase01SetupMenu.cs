using System;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Velo.Core.Data;
using Velo.Presentation.Assets;
using Velo.Presentation.Pooling;
using Velo.Presentation.Sandbox;

namespace Velo.Editor
{
    /// <summary>
    /// One-click & batchmode Editor generator creating:
    /// 1. Theme_v1_Stylized (Addressables group, lighting profile, all 22 AssetIds)
    /// 2. Theme_Debug_Primitive (Addressables group, lighting profile, all 22 AssetIds)
    /// 3. Sandbox_Phase01.unity scene wired with 100 avatars, 5,000 GPU-instanced props & HUD
    /// </summary>
    public static class VeloPhase01SetupMenu
    {
        private const string AddressablesRoot = "Assets/_Project/Addressables";
        private const string ScenesRoot = "Assets/_Project/Scenes";
        private const string SandboxScenePath = ScenesRoot + "/Sandbox_Phase01.unity";

        [MenuItem("VELO/Phase 01/Generate Themes & Sandbox Scene")]
        public static void RunInteractiveSetup()
        {
            RunBatchSetup();
            Debug.Log("[VELO] Phase 01 setup complete: Theme_v1_Stylized, Theme_Debug_Primitive, and Sandbox_Phase01.unity generated.");
        }

        public static void RunBatchSetup()
        {
            EnsureFolder("Assets/_Project");
            EnsureFolder(AddressablesRoot);
            EnsureFolder(ScenesRoot);

            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(true);

            ThemeCatalogSO themeV1 = BuildTheme(
                settings,
                themeFolderName: "Theme_v1_Stylized",
                themeId: "theme_v1_stylized",
                displayName: "Theme v1 (Stylized Low-Poly)",
                isDebugTheme: false);

            ThemeCatalogSO themeDebug = BuildTheme(
                settings,
                themeFolderName: "Theme_Debug_Primitive",
                themeId: "theme_debug_primitive",
                displayName: "Theme Debug (Primitives)",
                isDebugTheme: true);

            BuildSandboxScene(themeV1, themeDebug);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static ThemeCatalogSO BuildTheme(
            AddressableAssetSettings settings,
            string themeFolderName,
            string themeId,
            string displayName,
            bool isDebugTheme)
        {
            string basePath = $"{AddressablesRoot}/{themeFolderName}";
            string matPath = $"{basePath}/Materials";
            string meshPath = $"{basePath}/Meshes";
            string prefabPath = $"{basePath}/Prefabs";

            EnsureFolder(basePath);
            EnsureFolder(matPath);
            EnsureFolder(meshPath);
            EnsureFolder(prefabPath);

            AddressableAssetGroup group = GetOrCreateGroup(settings, themeFolderName);

            // Lighting Profile
            ThemeLightingProfileSO lighting = CreateOrLoadAsset<ThemeLightingProfileSO>($"{basePath}/LightingProfile_{themeFolderName}.asset");
            if (isDebugTheme)
            {
                lighting.SunColor = Color.white;
                lighting.SunIntensity = 1.1f;
                lighting.CameraClearColor = new Color(0.18f, 0.20f, 0.24f, 1.0f);
                lighting.EnableFog = false;
            }
            else
            {
                lighting.SunColor = new Color(1.0f, 0.96f, 0.88f, 1.0f);
                lighting.SunIntensity = 1.35f;
                lighting.CameraClearColor = new Color(0.53f, 0.76f, 0.95f, 1.0f);
                lighting.EnableFog = true;
                lighting.FogDensity = 0.0016f;
            }
            EditorUtility.SetDirty(lighting);

            // Catalog
            ThemeCatalogSO catalog = CreateOrLoadAsset<ThemeCatalogSO>($"{basePath}/Catalog_{themeFolderName}.asset");
            catalog.ThemeId = themeId;
            catalog.DisplayName = displayName;
            catalog.LightingProfile = lighting;
            catalog.Entries.Clear();

            Shader urpLit = Shader.Find("Universal Render Pipeline/Simple Lit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            for (int i = 0; i < AssetIdMetadata.Count; i++)
            {
                AssetId id = (AssetId)i;
                Color color = GetThemeColor(id, isDebugTheme);

                Material mat = CreateOrLoadMaterial($"{matPath}/Mat_{id}.mat", urpLit, color, enableInstancing: true);
                string matGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(mat), $"{themeId}/{id}_mat");

                if (AssetIdMetadata.IsRoadMaterial(id))
                {
                    catalog.Entries.Add(new AssetCatalogEntry
                    {
                        Id = id,
                        Kind = AssetEntryKind.Material,
                        MaterialRef = new AssetReferenceMaterial(matGuid),
                        CastShadows = false
                    });
                }
                else if (AssetIdMetadata.IsInstancedProp(id))
                {
                    Mesh mesh = CreateOrLoadPropMesh($"{meshPath}/Mesh_{id}.asset", id, isDebugTheme);
                    string meshGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(mesh), $"{themeId}/{id}_mesh");

                    catalog.Entries.Add(new AssetCatalogEntry
                    {
                        Id = id,
                        Kind = AssetEntryKind.InstancedMesh,
                        MeshRef = new AssetReferenceMesh(meshGuid),
                        MaterialRef = new AssetReferenceMaterial(matGuid),
                        CastShadows = id != AssetId.Env_Spectator
                    });
                }
                else
                {
                    GameObject prefab = CreateOrReplacePrefab($"{prefabPath}/Prefab_{id}.prefab", id, mat, isDebugTheme);
                    string prefabGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(prefab), $"{themeId}/{id}_prefab");

                    catalog.Entries.Add(new AssetCatalogEntry
                    {
                        Id = id,
                        Kind = AssetEntryKind.Prefab,
                        PrefabRef = new AssetReferenceGameObject(prefabGuid),
                        CastShadows = true
                    });
                }
            }

            EditorUtility.SetDirty(catalog);
            return catalog;
        }

        private static void BuildSandboxScene(ThemeCatalogSO themeV1, ThemeCatalogSO themeDebug)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Camera
            GameObject camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            Camera cam = camGo.AddComponent<Camera>();
            cam.farClipPlane = 800f;

            // Sun Light
            GameObject lightGo = new GameObject("Directional Light");
            Light sun = lightGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;

            // Ground plane
            GameObject groundGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
            groundGo.name = "Sandbox_Ground";
            groundGo.transform.localScale = new Vector3(80f, 1f, 80f);
            groundGo.transform.position = new Vector3(0f, -0.05f, 0f);

            // Canvas + Zero-GC HUD + Swap button
            GameObject canvasGo = new GameObject("Sandbox_HUD_Canvas");
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            GameObject hudTextGo = new GameObject("HUD_StatsText");
            hudTextGo.transform.SetParent(canvasGo.transform, false);
            TMP_Text hudText = hudTextGo.AddComponent<TextMeshProUGUI>();
            hudText.fontSize = 20f;
            hudText.color = Color.white;
            RectTransform hudRt = hudText.rectTransform;
            hudRt.anchorMin = new Vector2(0f, 1f);
            hudRt.anchorMax = new Vector2(0f, 1f);
            hudRt.pivot = new Vector2(0f, 1f);
            hudRt.anchoredPosition = new Vector2(20f, -20f);
            hudRt.sizeDelta = new Vector2(600f, 140f);

            GameObject btnGo = new GameObject("Btn_SwapTheme");
            btnGo.transform.SetParent(canvasGo.transform, false);
            Image btnImg = btnGo.AddComponent<Image>();
            btnImg.color = new Color(0.12f, 0.16f, 0.24f, 0.85f);
            Button swapBtn = btnGo.AddComponent<Button>();
            RectTransform btnRt = btnGo.GetComponent<RectTransform>();
            btnRt.anchorMin = new Vector2(1f, 1f);
            btnRt.anchorMax = new Vector2(1f, 1f);
            btnRt.pivot = new Vector2(1f, 1f);
            btnRt.anchoredPosition = new Vector2(-20f, -20f);
            btnRt.sizeDelta = new Vector2(220f, 44f);

            GameObject btnLabelGo = new GameObject("Label");
            btnLabelGo.transform.SetParent(btnGo.transform, false);
            TMP_Text btnLabel = btnLabelGo.AddComponent<TextMeshProUGUI>();
            btnLabel.text = "Swap Theme (T)";
            btnLabel.fontSize = 18f;
            btnLabel.alignment = TextAlignmentOptions.Center;
            btnLabel.color = Color.white;
            RectTransform labelRt = btnLabel.rectTransform;
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = Vector2.zero;
            labelRt.offsetMax = Vector2.zero;

            // Bootstrap
            GameObject bootGo = new GameObject("Sandbox_Phase01_Bootstrap");
            SandboxPhase01Bootstrap boot = bootGo.AddComponent<SandboxPhase01Bootstrap>();
            SerializedObject so = new SerializedObject(boot);
            so.FindProperty("_themeV1Stylized").objectReferenceValue = themeV1;
            so.FindProperty("_themeDebugPrimitive").objectReferenceValue = themeDebug;
            so.FindProperty("_mainCamera").objectReferenceValue = cam;
            so.FindProperty("_directionalLight").objectReferenceValue = sun;
            so.FindProperty("_hudStatsText").objectReferenceValue = hudText;
            so.FindProperty("_swapThemeButton").objectReferenceValue = swapBtn;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, SandboxScenePath);

            // Ensure Sandbox_Phase01 is registered in EditorBuildSettings for PlayMode tests & builds
            var existingScenes = EditorBuildSettings.scenes;
            bool alreadyListed = false;
            for (int i = 0; i < existingScenes.Length; i++)
            {
                if (existingScenes[i].path == SandboxScenePath)
                {
                    alreadyListed = true;
                    break;
                }
            }
            if (!alreadyListed)
            {
                var updated = new EditorBuildSettingsScene[existingScenes.Length + 1];
                Array.Copy(existingScenes, updated, existingScenes.Length);
                updated[existingScenes.Length] = new EditorBuildSettingsScene(SandboxScenePath, true);
                EditorBuildSettings.scenes = updated;
            }
        }

        private static GameObject CreateOrReplacePrefab(string assetPath, AssetId id, Material mat, bool isDebugTheme)
        {
            PrimitiveType primitive = isDebugTheme ? PrimitiveType.Cube : GetStylizedPrimitive(id);
            GameObject temp = GameObject.CreatePrimitive(primitive);
            temp.name = $"Prefab_{id}";

            Collider col = temp.GetComponent<Collider>();
            if (col != null)
            {
                UnityEngine.Object.DestroyImmediate(col);
            }

            if (id == AssetId.Avatar_Rider)
            {
                temp.transform.localScale = isDebugTheme ? new Vector3(0.6f, 1.7f, 1.8f) : new Vector3(0.55f, 1.65f, 1.75f);
                temp.AddComponent<RiderVisualObserver>();
            }
            else if (id == AssetId.Arch_Interval || id == AssetId.Arch_Sprint || id == AssetId.Arch_KOM || id == AssetId.Arch_StartFinish)
            {
                temp.transform.localScale = new Vector3(8.0f, 4.5f, 0.4f);
            }

            MeshRenderer mr = temp.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = mat;
            }

            GameObject saved = PrefabUtility.SaveAsPrefabAsset(temp, assetPath);
            UnityEngine.Object.DestroyImmediate(temp);
            return saved;
        }

        private static Mesh CreateOrLoadPropMesh(string assetPath, AssetId id, bool isDebugTheme)
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                return existing;
            }

            PrimitiveType primitive = isDebugTheme ? PrimitiveType.Cube : GetStylizedPrimitive(id);
            GameObject temp = GameObject.CreatePrimitive(primitive);
            Mesh sourceMesh = temp.GetComponent<MeshFilter>().sharedMesh;
            Mesh copy = UnityEngine.Object.Instantiate(sourceMesh);
            copy.name = $"Mesh_{id}";

            // Scale vertices cleanly into mesh space so TRS scale = 1 matches expected world size
            Vector3 scale = GetPropScale(id, isDebugTheme);
            Vector3 offset = new Vector3(0f, scale.y * 0.5f, 0f);
            Vector3[] verts = copy.vertices;
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = Vector3.Scale(verts[i], scale) + offset;
            }
            copy.vertices = verts;
            copy.RecalculateBounds();
            copy.RecalculateNormals();

            UnityEngine.Object.DestroyImmediate(temp);
            AssetDatabase.CreateAsset(copy, assetPath);
            return copy;
        }

        private static Material CreateOrLoadMaterial(string assetPath, Shader shader, Color color, bool enableInstancing)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, assetPath);
            }

            mat.color = color;
            if (mat.HasProperty("_BaseColor"))
            {
                mat.SetColor("_BaseColor", color);
            }
            mat.enableInstancing = enableInstancing;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static T CreateOrLoadAsset<T>(string assetPath) where T : ScriptableObject
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }
            return asset;
        }

        private static AddressableAssetGroup GetOrCreateGroup(AddressableAssetSettings settings, string groupName)
        {
            AddressableAssetGroup group = settings.FindGroup(groupName);
            if (group == null)
            {
                group = settings.CreateGroup(groupName, false, false, true, null,
                    typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            }
            return group;
        }

        private static string RegisterAddressable(AddressableAssetSettings settings, AddressableAssetGroup group, string assetPath, string address)
        {
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, group, readOnly: false, postEvent: false);
            entry.address = address;
            return guid;
        }

        private static PrimitiveType GetStylizedPrimitive(AssetId id)
        {
            switch (id)
            {
                case AssetId.Env_Tree_Pine:
                case AssetId.Env_Tree_Oak:
                case AssetId.Avatar_Rider:
                case AssetId.Env_Spectator:
                    return PrimitiveType.Capsule;
                case AssetId.Env_Rock_Alpine:
                    return PrimitiveType.Sphere;
                default:
                    return PrimitiveType.Cube;
            }
        }

        private static Vector3 GetPropScale(AssetId id, bool isDebugTheme)
        {
            if (isDebugTheme)
            {
                return new Vector3(1.5f, 4.0f, 1.5f);
            }

            switch (id)
            {
                case AssetId.Env_Tree_Pine: return new Vector3(2.2f, 6.5f, 2.2f);
                case AssetId.Env_Tree_Oak: return new Vector3(3.2f, 5.0f, 3.2f);
                case AssetId.Env_Rock_Alpine: return new Vector3(2.0f, 1.4f, 2.0f);
                case AssetId.Env_Building_Rural: return new Vector3(8.0f, 6.0f, 8.0f);
                case AssetId.Env_Building_Urban: return new Vector3(12.0f, 14.0f, 12.0f);
                case AssetId.Env_Guardrail: return new Vector3(0.25f, 0.9f, 3.0f);
                case AssetId.Env_Spectator: return new Vector3(0.55f, 1.75f, 0.55f);
                default: return Vector3.one;
            }
        }

        private static Color GetThemeColor(AssetId id, bool isDebugTheme)
        {
            if (isDebugTheme)
            {
                float hue = ((int)id / (float)AssetIdMetadata.Count);
                return Color.HSVToRGB(hue, 0.85f, 0.90f);
            }

            switch (id)
            {
                case AssetId.Road_Asphalt: return new Color(0.22f, 0.23f, 0.25f);
                case AssetId.Road_Cobblestone: return new Color(0.45f, 0.43f, 0.40f);
                case AssetId.Road_Gravel: return new Color(0.62f, 0.56f, 0.46f);
                case AssetId.Road_Bridge: return new Color(0.52f, 0.54f, 0.56f);
                case AssetId.Road_Tunnel: return new Color(0.18f, 0.18f, 0.20f);
                case AssetId.Env_Tree_Pine: return new Color(0.14f, 0.36f, 0.20f);
                case AssetId.Env_Tree_Oak: return new Color(0.22f, 0.48f, 0.22f);
                case AssetId.Env_Rock_Alpine: return new Color(0.52f, 0.53f, 0.55f);
                case AssetId.Env_Building_Rural: return new Color(0.84f, 0.78f, 0.68f);
                case AssetId.Env_Building_Urban: return new Color(0.72f, 0.74f, 0.78f);
                case AssetId.Env_Water_Surface: return new Color(0.16f, 0.48f, 0.76f);
                case AssetId.Env_Guardrail: return new Color(0.78f, 0.80f, 0.82f);
                case AssetId.Env_Spectator: return new Color(0.92f, 0.42f, 0.24f);
                case AssetId.Avatar_Rider: return new Color(0.96f, 0.38f, 0.14f);
                case AssetId.Arch_Interval: return new Color(0.20f, 0.78f, 0.98f);
                case AssetId.Arch_Sprint: return new Color(0.18f, 0.82f, 0.32f);
                case AssetId.Arch_KOM: return new Color(0.92f, 0.18f, 0.22f);
                case AssetId.Arch_StartFinish: return new Color(0.98f, 0.82f, 0.12f);
                default: return new Color(0.30f, 0.34f, 0.42f);
            }
        }

        private static void EnsureFolder(string fullPath)
        {
            if (AssetDatabase.IsValidFolder(fullPath))
            {
                return;
            }

            string parent = Path.GetDirectoryName(fullPath)?.Replace("\\", "/");
            string name = Path.GetFileName(fullPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }

            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
