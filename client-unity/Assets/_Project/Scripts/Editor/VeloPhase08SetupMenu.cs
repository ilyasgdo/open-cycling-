using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Velo.Core.Data;
using Velo.Presentation.Assets;
using Velo.Presentation.Pooling;
using Velo.Presentation.Sandbox;

namespace Velo.Editor
{
    /// <summary>
    /// Phase 08 / Sprint D V3 Photorealistic Editor generator building:
    /// 1. `Theme_v2_Photoreal` Addressables pack:
    ///    - Real CC0 Poly Haven 1K PBR textures (Asphalt, Cobbles, Gravel, Grass, Rock, Snow)
    ///    - Real CC0 Panoramic Alpine HDRI Skybox + URP Post-Processing Volume (ACES Tonemapping + Bloom)
    ///    - V3 Triplanar Multi-Layer URP Terrain material (`Resources/Velo_TriplanarTerrain_Mat.mat`)
    ///    - V3 Animated URP Water material (`VELO/URP/AnimatedWater`)
    ///    - Multi-tier sculpted alpine pines, oaks, boulders, chalets &amp; guardrails (GPU-instanced)
    ///    - Fully articulated &amp; animated V3 road bike + cyclist prefab (spinning wheels, crankset,
    ///      articulated thighs/shins, out-of-saddle sway, supertuck, drop handlebars, aero helmet, tail light)
    /// 2. `MainRide.unity` unified playable scene with Global Post-Processing Volume.
    /// Zero business logic changes in Simulation, Procedural, Hardware, or Network!
    /// </summary>
    public static class VeloPhase08SetupMenu
    {
        private const string AddressablesRoot = "Assets/_Project/Addressables";
        private const string ScenesRoot = "Assets/_Project/Scenes";
        private const string ResourcesRoot = "Assets/_Project/Resources";
        private const string ThemeV1CatalogPath = AddressablesRoot + "/Theme_v1_Stylized/Catalog_Theme_v1_Stylized.asset";
        private const string MainRideScenePath = ScenesRoot + "/MainRide.unity";

        [MenuItem("VELO/Phase 08/Generate Theme v2 Photoreal & MainRide Scene")]
        public static void RunInteractiveSetup()
        {
            RunBatchSetup();
            Debug.Log("[VELO] Phase 08 / Sprint D V3 Photoreal setup complete: Theme_v2_Photoreal & MainRide.unity generated.");
        }

        public static void RunBatchSetup()
        {
            ThemeCatalogSO themeV1 = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(ThemeV1CatalogPath);
            if (themeV1 == null)
            {
                VeloPhase01SetupMenu.RunBatchSetup();
                themeV1 = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(ThemeV1CatalogPath);
            }

            AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
            BuildThemeV2Photoreal(settings);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            BuildMainRideScene();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static ThemeCatalogSO BuildThemeV2Photoreal(AddressableAssetSettings settings)
        {
            const string folderName = "Theme_v2_Photoreal";
            const string themeId = "theme_v2_photoreal";

            string basePath = $"{AddressablesRoot}/{folderName}";
            string texPath = $"{basePath}/Textures";
            string matPath = $"{basePath}/Materials";
            string meshPath = $"{basePath}/Meshes";
            string prefabPath = $"{basePath}/Prefabs";

            EnsureFolder(basePath);
            EnsureFolder(texPath);
            EnsureFolder(matPath);
            EnsureFolder(meshPath);
            EnsureFolder(prefabPath);
            EnsureFolder(ResourcesRoot);
            VeloCustomAssetReplacer.EnsureAllCustomModelFolders();

            AddressableAssetGroup group = GetOrCreateOptionalPackGroup(settings, folderName);

            // Configure & load real CC0 Poly Haven PBR textures (with Tour-de-France markings composited on real asphalt!)
            Texture2D rawAsphalt    = LoadOrFallbackTexture($"{texPath}/PH_Asphalt_Albedo.jpg", $"{texPath}/Tex_Asphalt_Albedo.png", PbrTexKind.AsphaltAlbedo, isNormal: false);
            Texture2D asphaltAlbedo = CompositeRoadMarkingsOntoAsphalt(rawAsphalt, $"{texPath}/Tex_Asphalt_Marked_Albedo.png");
            Texture2D asphaltNormal = LoadOrFallbackTexture($"{texPath}/PH_Asphalt_Normal.png", $"{texPath}/Tex_Asphalt_Normal.png", PbrTexKind.AsphaltNormal, isNormal: true);
            Texture2D cobbleAlbedo  = LoadOrFallbackTexture($"{texPath}/PH_Cobble_Albedo.jpg",  $"{texPath}/Tex_Cobble_Albedo.png",  PbrTexKind.CobbleAlbedo,  isNormal: false);
            Texture2D cobbleNormal  = LoadOrFallbackTexture($"{texPath}/PH_Cobble_Normal.png",  $"{texPath}/Tex_Cobble_Normal.png",  PbrTexKind.CobbleNormal,  isNormal: true);
            Texture2D gravelAlbedo  = LoadOrFallbackTexture($"{texPath}/PH_Gravel_Albedo.jpg",  $"{texPath}/Tex_Gravel_Albedo.png",  PbrTexKind.GravelAlbedo,  isNormal: false);
            Texture2D gravelNormal  = LoadOrFallbackTexture($"{texPath}/PH_Gravel_Normal.png",  $"{texPath}/Tex_Asphalt_Normal.png", PbrTexKind.AsphaltNormal, isNormal: true);
            Texture2D grassAlbedo   = LoadOrFallbackTexture($"{texPath}/PH_Grass_Albedo.jpg",   $"{texPath}/Tex_Gravel_Albedo.png",  PbrTexKind.GravelAlbedo,  isNormal: false);
            Texture2D rockAlbedo    = LoadOrFallbackTexture($"{texPath}/PH_Rock_Albedo.jpg",    $"{texPath}/Tex_Cobble_Albedo.png",  PbrTexKind.CobbleAlbedo,  isNormal: false);
            Texture2D snowAlbedo    = LoadOrFallbackTexture($"{texPath}/PH_Snow_Albedo.jpg",    $"{texPath}/Tex_Gravel_Albedo.png",  PbrTexKind.GravelAlbedo,  isNormal: false);
            Texture2D waterNormal   = GeneratePbrTexture($"{texPath}/Tex_Water_Normal.png", PbrTexKind.WaterNormal, isNormal: true);

            // V4 Real CC0 Foliage & Architecture Textures (Poly Haven)
            Texture2D pineBarkAlbedo  = LoadOptionalTexture($"{texPath}/PH_PineBark_Albedo.png", isNormal: false);
            Texture2D pineBarkNormal  = LoadOptionalTexture($"{texPath}/PH_PineBark_Normal.png", isNormal: true);
            Texture2D pineFoliageRgba = ComposeRgbaAlphaTexture($"{texPath}/PH_PineTwig_RGB.png", $"{texPath}/PH_PineTwig_Alpha.png", $"{texPath}/PH_PineFoliage_RGBA.png");
            Texture2D pineTwigNormal  = LoadOptionalTexture($"{texPath}/PH_PineTwig_Normal.png", isNormal: true);
            Texture2D oakFoliageRgba  = ComposeRgbaAlphaTexture($"{texPath}/PH_OakLeaves_RGB.png", $"{texPath}/PH_OakLeaves_Alpha.png", $"{texPath}/PH_OakFoliage_RGBA.png");
            Texture2D oakLeavesNormal = LoadOptionalTexture($"{texPath}/PH_OakLeaves_Normal.png", isNormal: true);
            Texture2D chaletWoodAlb   = LoadOptionalTexture($"{texPath}/PH_ChaletWood_Albedo.jpg", isNormal: false);
            Texture2D chaletWoodNorm  = LoadOptionalTexture($"{texPath}/PH_ChaletWood_Normal.png", isNormal: true);
            Texture2D roofTilesAlb    = LoadOptionalTexture($"{texPath}/PH_RoofTiles_Albedo.jpg", isNormal: false);
            Texture2D roofTilesNorm   = LoadOptionalTexture($"{texPath}/PH_RoofTiles_Normal.png", isNormal: true);
            Texture2D urbanFacadeAlb  = LoadOptionalTexture($"{texPath}/PH_UrbanFacade_Albedo.jpg", isNormal: false);
            Texture2D urbanFacadeNorm = LoadOptionalTexture($"{texPath}/PH_UrbanFacade_Normal.png", isNormal: true);

            // Optional user texture overrides inside CustomModels/Textures/ (drop asphalt.jpg, sky.jpg, facade.jpg, roof.jpg, etc. to swap instantly!)
            asphaltAlbedo  = VeloCustomAssetReplacer.LoadTextureOverride("asphalt", asphaltAlbedo);
            cobbleAlbedo   = VeloCustomAssetReplacer.LoadTextureOverride("cobbles", cobbleAlbedo);
            gravelAlbedo   = VeloCustomAssetReplacer.LoadTextureOverride("gravel", gravelAlbedo);
            grassAlbedo    = VeloCustomAssetReplacer.LoadTextureOverride("grass", grassAlbedo);
            rockAlbedo     = VeloCustomAssetReplacer.LoadTextureOverride("rock", rockAlbedo);
            snowAlbedo     = VeloCustomAssetReplacer.LoadTextureOverride("snow", snowAlbedo);
            urbanFacadeAlb = VeloCustomAssetReplacer.LoadTextureOverride("facade", urbanFacadeAlb);
            roofTilesAlb   = VeloCustomAssetReplacer.LoadTextureOverride("roof", roofTilesAlb);

            // Build V3 Multi-Layer URP Triplanar Terrain Material inside Resources/ (always included in VELO.app!)
            BuildTriplanarTerrainMaterial($"{ResourcesRoot}/Velo_TriplanarTerrain_Mat.mat", grassAlbedo, rockAlbedo, snowAlbedo);
            // Build AAA Architectural Facade & Roof PBR Materials inside Resources/ (for exact OSM buildings!)
            BuildArchitecturalBuildingMaterials(
                $"{ResourcesRoot}/Velo_ArchitecturalFacade_Mat.mat",
                $"{ResourcesRoot}/Velo_ArchitecturalRoof_Mat.mat",
                urbanFacadeAlb,
                rockAlbedo,
                roofTilesAlb);
            // Build Volumetric Swaying 3D Grass Material inside Resources/ (always included in VELO.app!)
            BuildSwayingGrassMaterial($"{ResourcesRoot}/Velo_SwayingGrass_Mat.mat");
            // Ensure URP Screen Space Ambient Occlusion (SSAO) is enabled on VeloURPRenderer for grounded AAA contact shadows!
            EnsureUrpSsaoFeatureEnabled();

            // Build Panoramic Alpine Skybox Material from CC0 Poly Haven sky (or user override CustomModels/Textures/sky.*)
            string skyTexPath = VeloCustomAssetReplacer.FindTextureOverridePath("sky") ?? $"{texPath}/PH_AlpineSky_Panorama.jpg";
            Material skyboxMat = BuildPanoramicSkyboxMaterial($"{matPath}/Mat_Skybox_AlpinePanorama.mat", skyTexPath);

            // Build URP Post-Processing VolumeProfile (ACES Tonemapping + Bloom + subtle Vignette)
            VolumeProfile postProfile = BuildPostProcessProfile($"{basePath}/PostProcess_{folderName}.asset");

            // Atmospheric alpine golden-daylight profile
            ThemeLightingProfileSO lighting = CreateOrLoadAsset<ThemeLightingProfileSO>($"{basePath}/LightingProfile_{folderName}.asset");
            lighting.SunColor = new Color(1.0f, 0.94f, 0.84f, 1.0f);
            lighting.SunIntensity = 1.60f;
            lighting.SunEulerAngles = new Vector3(34.0f, -32.0f, 0.0f);
            lighting.AmbientSkyColor = new Color(0.56f, 0.72f, 0.92f, 1.0f);
            lighting.AmbientEquatorColor = new Color(0.54f, 0.60f, 0.66f, 1.0f);
            lighting.AmbientGroundColor = new Color(0.24f, 0.28f, 0.22f, 1.0f);
            lighting.CameraClearColor = new Color(0.42f, 0.64f, 0.86f, 1.0f);
            lighting.SkyboxMaterial = skyboxMat;
            lighting.EnableFog = true;
            lighting.FogColor = new Color(0.72f, 0.82f, 0.92f, 1.0f);
            lighting.FogDensity = 0.00075f;
            lighting.PostProcessProfile = postProfile;
            EditorUtility.SetDirty(lighting);

            ThemeCatalogSO catalog = CreateOrLoadAsset<ThemeCatalogSO>($"{basePath}/Catalog_{folderName}.asset");
            catalog.ThemeId = themeId;
            catalog.DisplayName = "Theme v2 (Photorealistic V3 PBR)";
            catalog.LightingProfile = lighting;
            catalog.Entries.Clear();

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Simple Lit") ?? Shader.Find("Standard");
            Shader waterShader = Shader.Find("VELO/URP/AnimatedWater") ?? urpLit;
            Shader roadShader = Shader.Find("VELO/URP/PbrRoad") ?? urpLit;

            // Dedicated rider sub-part PBR materials for realistic articulated road bike + cyclist
            RiderRigMaterials rigMats = BuildRiderRigMaterials(matPath, urpLit);

            for (int i = 0; i < AssetIdMetadata.Count; i++)
            {
                AssetId id = (AssetId)i;
                Shader targetShader = id == AssetId.Env_Water_Surface
                    ? waterShader
                    : (id == AssetId.Road_Asphalt ? roadShader : urpLit);
                Material mat = CreateOrLoadPbrMaterial(
                    $"{matPath}/Mat_PBR_{id}.mat",
                    targetShader,
                    id,
                    asphaltAlbedo,
                    asphaltNormal,
                    cobbleAlbedo,
                    cobbleNormal,
                    gravelAlbedo,
                    gravelNormal,
                    waterNormal);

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
                    string meshAssetPath = $"{meshPath}/Mesh_V2_{id}.asset";
                    Mesh mesh;
                    Material primaryMat = mat;
                    List<AssetReferenceMaterial> extraMatRefs = null;
                    List<InstancedMeshVariantEntry> extraVariantEntries = null;

                    // Priority 1: ALL user / CC0 dropped 3D models inside Assets/_Project/CustomModels/<Category>/
                    List<VeloCustomAssetReplacer.CustomPropResult> customVariants = VeloCustomAssetReplacer.TryImportAllCustomProps(
                        id,
                        meshPath,
                        matPath,
                        urpLit);

                    if (customVariants != null && customVariants.Count > 0)
                    {
                        VeloCustomAssetReplacer.CustomPropResult primary = customVariants[0];
                        mesh = primary.Mesh;
                        primaryMat = primary.Materials[0];
                        matGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(primaryMat), $"{themeId}/{id}_mat");

                        if (primary.Materials.Length > 1)
                        {
                            extraMatRefs = new List<AssetReferenceMaterial>(primary.Materials.Length - 1);
                            for (int sm = 1; sm < primary.Materials.Length; sm++)
                            {
                                string extraGuid = RegisterAddressable(
                                    settings,
                                    group,
                                    AssetDatabase.GetAssetPath(primary.Materials[sm]),
                                    $"{themeId}/{id}_mat_sub{sm}");
                                extraMatRefs.Add(new AssetReferenceMaterial(extraGuid));
                            }
                        }

                        if (customVariants.Count > 1)
                        {
                            extraVariantEntries = new List<InstancedMeshVariantEntry>(customVariants.Count - 1);
                            for (int v = 1; v < customVariants.Count; v++)
                            {
                                VeloCustomAssetReplacer.CustomPropResult variant = customVariants[v];
                                if (variant.Mesh == null || variant.Materials == null || variant.Materials.Length == 0) continue;

                                string vMeshGuid = RegisterAddressable(
                                    settings,
                                    group,
                                    AssetDatabase.GetAssetPath(variant.Mesh),
                                    $"{themeId}/{id}_var{v}_mesh");
                                string vMat0Guid = RegisterAddressable(
                                    settings,
                                    group,
                                    AssetDatabase.GetAssetPath(variant.Materials[0]),
                                    $"{themeId}/{id}_var{v}_mat");

                                List<AssetReferenceMaterial> vExtraMats = null;
                                if (variant.Materials.Length > 1)
                                {
                                    vExtraMats = new List<AssetReferenceMaterial>(variant.Materials.Length - 1);
                                    for (int sm = 1; sm < variant.Materials.Length; sm++)
                                    {
                                        string smGuid = RegisterAddressable(
                                            settings,
                                            group,
                                            AssetDatabase.GetAssetPath(variant.Materials[sm]),
                                            $"{themeId}/{id}_var{v}_mat_sub{sm}");
                                        vExtraMats.Add(new AssetReferenceMaterial(smGuid));
                                    }
                                }

                                extraVariantEntries.Add(new InstancedMeshVariantEntry
                                {
                                    MeshRef = new AssetReferenceMesh(vMeshGuid),
                                    MaterialRef = new AssetReferenceMaterial(vMat0Guid),
                                    ExtraMaterialRefs = vExtraMats
                                });
                            }
                        }
                    }
                    else
                    {
                        // Priority 2: V5 Multi-Variant Photo-Textured AAA Default Props
                        // (3 Pine species, 4 Broadleaf species with spherical canopy normals, 4 colorful Tour de France spectators!)
                        List<(Mesh varMesh, Material[] varMats)> defaultVariants = BuildBuiltInPhotorealVariants(
                            meshPath,
                            matPath,
                            id,
                            urpLit,
                            mat,
                            pineBarkAlbedo, pineBarkNormal,
                            pineFoliageRgba, pineTwigNormal,
                            oakFoliageRgba, oakLeavesNormal,
                            chaletWoodAlb, chaletWoodNorm,
                            roofTilesAlb, roofTilesNorm,
                            urbanFacadeAlb, urbanFacadeNorm);

                        mesh = defaultVariants[0].varMesh;
                        Material[] builtMats = defaultVariants[0].varMats;

                        if (builtMats != null && builtMats.Length > 0)
                        {
                            primaryMat = builtMats[0];
                            matGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(primaryMat), $"{themeId}/{id}_mat");
                            if (builtMats.Length > 1)
                            {
                                extraMatRefs = new List<AssetReferenceMaterial>(builtMats.Length - 1);
                                for (int sm = 1; sm < builtMats.Length; sm++)
                                {
                                    string extraGuid = RegisterAddressable(
                                        settings,
                                        group,
                                        AssetDatabase.GetAssetPath(builtMats[sm]),
                                        $"{themeId}/{id}_mat_sub{sm}");
                                    extraMatRefs.Add(new AssetReferenceMaterial(extraGuid));
                                }
                            }
                        }

                        if (defaultVariants.Count > 1)
                        {
                            extraVariantEntries = new List<InstancedMeshVariantEntry>(defaultVariants.Count - 1);
                            for (int v = 1; v < defaultVariants.Count; v++)
                            {
                                Mesh vMesh = defaultVariants[v].varMesh;
                                Material[] vMats = defaultVariants[v].varMats;
                                if (vMesh == null || vMats == null || vMats.Length == 0) continue;

                                string vMeshGuid = RegisterAddressable(
                                    settings, group, AssetDatabase.GetAssetPath(vMesh), $"{themeId}/{id}_var{v}_mesh");
                                string vMat0Guid = RegisterAddressable(
                                    settings, group, AssetDatabase.GetAssetPath(vMats[0]), $"{themeId}/{id}_var{v}_mat");

                                List<AssetReferenceMaterial> vExtraMats = null;
                                if (vMats.Length > 1)
                                {
                                    vExtraMats = new List<AssetReferenceMaterial>(vMats.Length - 1);
                                    for (int sm = 1; sm < vMats.Length; sm++)
                                    {
                                        string smGuid = RegisterAddressable(
                                            settings, group, AssetDatabase.GetAssetPath(vMats[sm]), $"{themeId}/{id}_var{v}_mat_sub{sm}");
                                        vExtraMats.Add(new AssetReferenceMaterial(smGuid));
                                    }
                                }

                                extraVariantEntries.Add(new InstancedMeshVariantEntry
                                {
                                    MeshRef = new AssetReferenceMesh(vMeshGuid),
                                    MaterialRef = new AssetReferenceMaterial(vMat0Guid),
                                    ExtraMaterialRefs = vExtraMats
                                });
                            }
                        }
                    }

                    string meshGuid = RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(mesh), $"{themeId}/{id}_mesh");

                    catalog.Entries.Add(new AssetCatalogEntry
                    {
                        Id = id,
                        Kind = AssetEntryKind.InstancedMesh,
                        MeshRef = new AssetReferenceMesh(meshGuid),
                        MaterialRef = new AssetReferenceMaterial(matGuid),
                        ExtraMaterialRefs = extraMatRefs,
                        ExtraVariants = extraVariantEntries,
                        CastShadows = id != AssetId.Env_Spectator
                    });
                }
                else
                {
                    GameObject prefab = CreateDetailedPrefab($"{prefabPath}/Prefab_V2_{id}.prefab", id, mat, rigMats, matPath, urpLit);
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
            RegisterAddressable(settings, group, AssetDatabase.GetAssetPath(catalog), $"{themeId}/catalog");
            return catalog;
        }

        private static void BuildArchitecturalBuildingMaterials(
            string facadeMatPath,
            string roofMatPath,
            Texture2D wallTex,
            Texture2D stoneTex,
            Texture2D roofTex)
        {
            Shader facadeShader = Shader.Find("VELO/URP/ArchitecturalFacade")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            Material facadeMat = AssetDatabase.LoadAssetAtPath<Material>(facadeMatPath);
            if (facadeMat == null)
            {
                facadeMat = new Material(facadeShader);
                AssetDatabase.CreateAsset(facadeMat, facadeMatPath);
            }
            else
            {
                facadeMat.shader = facadeShader;
            }
            AssignTexture(facadeMat, "_WallTex", wallTex);
            AssignTexture(facadeMat, "_StoneTex", stoneTex);
            if (facadeMat.HasProperty("_TexScale")) facadeMat.SetFloat("_TexScale", 0.28f);
            if (facadeMat.HasProperty("_GlassReflectivity")) facadeMat.SetFloat("_GlassReflectivity", 0.95f);
            facadeMat.enableInstancing = true;
            EditorUtility.SetDirty(facadeMat);

            Shader roofShader = Shader.Find("VELO/URP/ArchitecturalRoof")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");
            Material roofMat = AssetDatabase.LoadAssetAtPath<Material>(roofMatPath);
            if (roofMat == null)
            {
                roofMat = new Material(roofShader);
                AssetDatabase.CreateAsset(roofMat, roofMatPath);
            }
            else
            {
                roofMat.shader = roofShader;
            }
            AssignTexture(roofMat, "_RoofTex", roofTex);
            if (roofMat.HasProperty("_TexScale")) roofMat.SetFloat("_TexScale", 0.38f);
            if (roofMat.HasProperty("_Smoothness")) roofMat.SetFloat("_Smoothness", 0.24f);
            roofMat.enableInstancing = true;
            EditorUtility.SetDirty(roofMat);
        }

        private static void BuildTriplanarTerrainMaterial(string path, Texture2D grassTex, Texture2D rockTex, Texture2D snowTex)
        {
            Shader triplanar = Shader.Find("VELO/URP/TriplanarTerrain")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(triplanar);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = triplanar;
            }

            AssignTexture(mat, "_GrassTex", grassTex);
            AssignTexture(mat, "_RockTex", rockTex);
            AssignTexture(mat, "_SnowTex", snowTex);
            if (mat.HasProperty("_GrassColor")) mat.SetColor("_GrassColor", new Color(0.76f, 0.90f, 0.58f, 1f));
            if (mat.HasProperty("_ForestColor")) mat.SetColor("_ForestColor", new Color(0.40f, 0.58f, 0.30f, 1f));
            if (mat.HasProperty("_MeadowWarmColor")) mat.SetColor("_MeadowWarmColor", new Color(0.78f, 0.76f, 0.46f, 1f));
            if (mat.HasProperty("_RockColor")) mat.SetColor("_RockColor", new Color(0.76f, 0.77f, 0.80f, 1f));
            if (mat.HasProperty("_SnowColor")) mat.SetColor("_SnowColor", new Color(0.96f, 0.98f, 1.0f, 1f));
            if (mat.HasProperty("_TileScale")) mat.SetFloat("_TileScale", 0.055f);
            if (mat.HasProperty("_RockSlopeStart")) mat.SetFloat("_RockSlopeStart", 0.11f);
            if (mat.HasProperty("_RockSlopeEnd")) mat.SetFloat("_RockSlopeEnd", 0.28f);
            if (mat.HasProperty("_SnowStartHeight")) mat.SetFloat("_SnowStartHeight", 240.0f);
            if (mat.HasProperty("_SnowBlendRange")) mat.SetFloat("_SnowBlendRange", 120.0f);
            EditorUtility.SetDirty(mat);
        }

        private static Material BuildPanoramicSkyboxMaterial(string matPath, string skyTexPath)
        {
            Texture2D skyTex = AssetDatabase.LoadAssetAtPath<Texture2D>(skyTexPath);
            if (skyTex != null)
            {
                TextureImporter imp = AssetImporter.GetAtPath(skyTexPath) as TextureImporter;
                if (imp != null)
                {
                    imp.textureType = TextureImporterType.Default;
                    imp.wrapMode = TextureWrapMode.Clamp;
                    imp.maxTextureSize = 2048;
                    imp.mipmapEnabled = false;
                    imp.SaveAndReimport();
                }
                skyTex = AssetDatabase.LoadAssetAtPath<Texture2D>(skyTexPath);
            }

            Shader skyShader = Shader.Find("Skybox/Panoramic") ?? Shader.Find("Skybox/Procedural");
            if (skyShader == null) return null;

            Material skyMat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (skyMat == null)
            {
                skyMat = new Material(skyShader);
                AssetDatabase.CreateAsset(skyMat, matPath);
            }
            else
            {
                skyMat.shader = skyShader;
            }

            if (skyTex != null && skyMat.HasProperty("_MainTex"))
            {
                skyMat.SetTexture("_MainTex", skyTex);
            }
            if (skyMat.HasProperty("_Exposure")) skyMat.SetFloat("_Exposure", 1.05f);
            if (skyMat.HasProperty("_Rotation")) skyMat.SetFloat("_Rotation", 45.0f);
            EditorUtility.SetDirty(skyMat);
            return skyMat;
        }

        private static VolumeProfile BuildPostProcessProfile(string path)
        {
            VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, path);
            }

            if (!profile.TryGet(out Tonemapping tonemap))
            {
                tonemap = profile.Add<Tonemapping>(overrides: true);
            }
            tonemap.mode.overrideState = true;
            tonemap.mode.value = TonemappingMode.ACES;

            if (!profile.TryGet(out Bloom bloom))
            {
                bloom = profile.Add<Bloom>(overrides: true);
            }
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 1.05f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.28f;
            bloom.scatter.overrideState = true;
            bloom.scatter.value = 0.62f;

            if (!profile.TryGet(out ColorAdjustments colorAdj))
            {
                colorAdj = profile.Add<ColorAdjustments>(overrides: true);
            }
            colorAdj.postExposure.overrideState = true;
            colorAdj.postExposure.value = 0.08f;
            colorAdj.contrast.overrideState = true;
            colorAdj.contrast.value = 8.0f;
            colorAdj.saturation.overrideState = true;
            colorAdj.saturation.value = 10.0f;

            if (!profile.TryGet(out Vignette vig))
            {
                vig = profile.Add<Vignette>(overrides: true);
            }
            vig.intensity.overrideState = true;
            vig.intensity.value = 0.14f;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private struct RiderRigMaterials
        {
            public Material CarbonFrame;
            public Material TireRubber;
            public Material WheelRim;
            public Material AlloyMetallic;
            public Material JerseyPro;
            public Material BibShorts;
            public Material SkinTone;
            public Material AeroHelmet;
            public Material TailLightRed;
        }

        private static RiderRigMaterials BuildRiderRigMaterials(string matPath, Shader urpLit)
        {
            return new RiderRigMaterials
            {
                CarbonFrame  = CreateSimpleRigMat($"{matPath}/Mat_Rig_Carbon.mat",     urpLit, new Color(0.09f, 0.11f, 0.14f, 1f), 0.55f, 0.72f),
                TireRubber   = CreateSimpleRigMat($"{matPath}/Mat_Rig_Tire.mat",       urpLit, new Color(0.08f, 0.08f, 0.09f, 1f), 0.05f, 0.18f),
                WheelRim     = CreateSimpleRigMat($"{matPath}/Mat_Rig_WheelRim.mat",   urpLit, new Color(0.16f, 0.18f, 0.22f, 1f), 0.70f, 0.80f),
                AlloyMetallic= CreateSimpleRigMat($"{matPath}/Mat_Rig_Alloy.mat",      urpLit, new Color(0.76f, 0.78f, 0.82f, 1f), 0.85f, 0.85f),
                JerseyPro    = CreateSimpleRigMat($"{matPath}/Mat_Rig_Jersey.mat",     urpLit, new Color(0.98f, 0.38f, 0.10f, 1f), 0.04f, 0.26f),
                BibShorts    = CreateSimpleRigMat($"{matPath}/Mat_Rig_Bib.mat",        urpLit, new Color(0.10f, 0.11f, 0.15f, 1f), 0.04f, 0.22f),
                SkinTone     = CreateSimpleRigMat($"{matPath}/Mat_Rig_Skin.mat",       urpLit, new Color(0.84f, 0.65f, 0.52f, 1f), 0.02f, 0.30f),
                AeroHelmet   = CreateSimpleRigMat($"{matPath}/Mat_Rig_Helmet.mat",     urpLit, new Color(0.95f, 0.96f, 0.98f, 1f), 0.15f, 0.86f),
                TailLightRed = CreateEmissiveRigMat($"{matPath}/Mat_Rig_TailLight.mat",urpLit, new Color(1.0f, 0.08f, 0.08f, 1f), 2.8f)
            };
        }

        private static Material CreateSimpleRigMat(string path, Shader shader, Color color, float metallic, float smoothness)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }
            mat.enableInstancing = true;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateEmissiveRigMat(string path, Shader shader, Color color, float intensity)
        {
            Material mat = CreateSimpleRigMat(path, shader, color, 0.1f, 0.85f);
            mat.EnableKeyword("_EMISSION");
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", color * intensity);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void BuildMainRideScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            ThemeCatalogSO themeV1 = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(ThemeV1CatalogPath);
            ThemeCatalogSO themeV2 = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>($"{AddressablesRoot}/Theme_v2_Photoreal/Catalog_Theme_v2_Photoreal.asset");
            if (themeV1 == null || themeV2 == null)
            {
                Debug.LogError($"[VELO Phase 08] Failed to load ThemeCatalogSO assets: v1={(themeV1 != null)}, v2={(themeV2 != null)}");
            }

            // Camera (with URP Post-Processing enabled + AudioListener for Sprint D procedural audio)
            GameObject camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            Camera cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.backgroundColor = new Color(0.45f, 0.68f, 0.90f, 1.0f);
            cam.farClipPlane = 2800.0f;
            cam.fieldOfView = 62.0f;
            camObj.AddComponent<AudioListener>();
            UniversalAdditionalCameraData camData = camObj.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;

            // Directional Sun Light
            GameObject lightObj = new GameObject("Sun Directional Light");
            Light sun = lightObj.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.60f;
            sun.shadows = LightShadows.Soft;
            lightObj.transform.rotation = Quaternion.Euler(34.0f, -32.0f, 0.0f);

            // Global Post-Processing Volume (ACES Tonemapping + Bloom)
            GameObject volObj = new GameObject("Global PostProcess Volume");
            Volume globalVolume = volObj.AddComponent<Volume>();
            globalVolume.isGlobal = true;
            globalVolume.priority = 1.0f;
            if (themeV2 != null && themeV2.LightingProfile != null)
            {
                globalVolume.profile = themeV2.LightingProfile.PostProcessProfile;
            }

            // Legacy HUD Overlay Canvas (used only in BatchMode tests)
            GameObject canvasObj = new GameObject("MainRide_HUD_Canvas");
            Canvas canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvasObj.AddComponent<CanvasScaler>();
            canvasObj.AddComponent<GraphicRaycaster>();

            GameObject hudPanel = new GameObject("HUD_Stats_Background");
            hudPanel.transform.SetParent(canvasObj.transform, false);
            Image bg = hudPanel.AddComponent<Image>();
            bg.color = new Color(0.05f, 0.07f, 0.11f, 0.72f);
            RectTransform bgRect = hudPanel.GetComponent<RectTransform>();
            bgRect.anchorMin = new Vector2(0.0f, 1.0f);
            bgRect.anchorMax = new Vector2(0.0f, 1.0f);
            bgRect.pivot = new Vector2(0.0f, 1.0f);
            bgRect.anchoredPosition = new Vector2(18.0f, -18.0f);
            bgRect.sizeDelta = new Vector2(560.0f, 128.0f);

            GameObject hudTextObj = new GameObject("HUD_Stats_Text");
            hudTextObj.transform.SetParent(hudPanel.transform, false);
            TextMeshProUGUI tmp = hudTextObj.AddComponent<TextMeshProUGUI>();
            tmp.fontSize = 19.0f;
            tmp.color = Color.white;
            tmp.text = "VELO Loading...";
            RectTransform txtRect = hudTextObj.GetComponent<RectTransform>();
            txtRect.anchorMin = Vector2.zero;
            txtRect.anchorMax = Vector2.one;
            txtRect.offsetMin = new Vector2(12.0f, 8.0f);
            txtRect.offsetMax = new Vector2(-12.0f, -8.0f);

            // MainRideController
            GameObject controllerObj = new GameObject("MainRideController");
            MainRideController controller = controllerObj.AddComponent<MainRideController>();
            SerializedObject so = new SerializedObject(controller);
            so.FindProperty("_themeV1Stylized").objectReferenceValue = themeV1;
            so.FindProperty("_themeV2Photoreal").objectReferenceValue = themeV2;
            so.FindProperty("_mainCamera").objectReferenceValue = cam;
            so.FindProperty("_directionalLight").objectReferenceValue = sun;
            so.FindProperty("_globalVolume").objectReferenceValue = globalVolume;
            so.FindProperty("_hudOverlayText").objectReferenceValue = tmp;
            so.FindProperty("_pelotonSize").intValue = 100;
            so.FindProperty("_mockInitialWatts").floatValue = 250.0f;
            so.FindProperty("_startInThemeV2").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            EnsureFolder(ScenesRoot);
            EditorSceneManager.SaveScene(scene, MainRideScenePath);

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(MainRideScenePath, true),
                new EditorBuildSettingsScene(ScenesRoot + "/Sandbox_Phase01.unity", true)
            };
        }

        private enum PbrTexKind
        {
            AsphaltAlbedo,
            AsphaltNormal,
            CobbleAlbedo,
            CobbleNormal,
            GravelAlbedo,
            WaterNormal
        }

        private static void BuildSwayingGrassMaterial(string assetPath)
        {
            Shader grassShader = Shader.Find("VELO/URP/SwayingGrass") ?? Shader.Find("Universal Render Pipeline/Lit");
            if (grassShader == null) return;
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(grassShader);
                AssetDatabase.CreateAsset(mat, assetPath);
            }
            else
            {
                mat.shader = grassShader;
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(0.30f, 0.46f, 0.18f, 1f));
            if (mat.HasProperty("_TipColor")) mat.SetColor("_TipColor", new Color(0.62f, 0.76f, 0.30f, 1f));
            if (mat.HasProperty("_WindStrength")) mat.SetFloat("_WindStrength", 0.14f);
            if (mat.HasProperty("_WindSpeed")) mat.SetFloat("_WindSpeed", 2.1f);
            EditorUtility.SetDirty(mat);
        }

        private static void EnsureUrpSsaoFeatureEnabled()
        {
            UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/_Project/Settings/VeloURPRenderer.asset");
            if (rendererData == null) return;

            for (int i = 0; i < rendererData.rendererFeatures.Count; i++)
            {
                if (rendererData.rendererFeatures[i] != null && rendererData.rendererFeatures[i].GetType().Name.Contains("ScreenSpaceAmbientOcclusion"))
                {
                    rendererData.rendererFeatures[i].SetActive(true);
                    EditorUtility.SetDirty(rendererData);
                    return;
                }
            }

            System.Type ssaoType = typeof(UniversalRendererData).Assembly.GetType("UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion");
            if (ssaoType == null) return;

            ScriptableRendererFeature ssao = ScriptableObject.CreateInstance(ssaoType) as ScriptableRendererFeature;
            if (ssao == null) return;
            ssao.name = "Velo_SSAO";
            ssao.SetActive(true);

            AssetDatabase.AddObjectToAsset(ssao, rendererData);
            SerializedObject so = new SerializedObject(rendererData);
            SerializedProperty listProp = so.FindProperty("m_RendererFeatures");
            int idx = listProp.arraySize;
            listProp.InsertArrayElementAtIndex(idx);
            listProp.GetArrayElementAtIndex(idx).objectReferenceValue = ssao;
            so.ApplyModifiedPropertiesWithoutUndo();

            // Configure crisp subtle SSAO settings so curbs, buildings, trees & wheels look grounded at 60 FPS
            SerializedObject ssaoSo = new SerializedObject(ssao);
            SerializedProperty settingsProp = ssaoSo.FindProperty("m_Settings");
            if (settingsProp != null)
            {
                SerializedProperty intensity = settingsProp.FindPropertyRelative("Intensity");
                if (intensity != null) intensity.floatValue = 0.42f;
                SerializedProperty radius = settingsProp.FindPropertyRelative("Radius");
                if (radius != null) radius.floatValue = 0.85f;
                SerializedProperty directLight = settingsProp.FindPropertyRelative("DirectLightingStrength");
                if (directLight != null) directLight.floatValue = 0.20f;
            }
            ssaoSo.ApplyModifiedPropertiesWithoutUndo();
            rendererData.SetDirty();
            EditorUtility.SetDirty(rendererData);
        }

        private static Texture2D CompositeRoadMarkingsOntoAsphalt(Texture2D sourceAsphalt, string outAssetPath)
        {
            if (sourceAsphalt == null) return null;

            string srcPath = AssetDatabase.GetAssetPath(sourceAsphalt);
            TextureImporter srcImp = AssetImporter.GetAtPath(srcPath) as TextureImporter;
            bool prevReadable = srcImp != null && srcImp.isReadable;
            if (srcImp != null && !prevReadable)
            {
                srcImp.isReadable = true;
                srcImp.SaveAndReimport();
                sourceAsphalt = AssetDatabase.LoadAssetAtPath<Texture2D>(srcPath);
            }

            const int size = 512;
            Texture2D marked = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true);
            Color[] pixels = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    Color baseCol = sourceAsphalt.GetPixelBilinear(u, v);

                    // Darken asphalt slightly for rich wet/sunlit tarmac contrast
                    baseCol.r *= 0.72f;
                    baseCol.g *= 0.73f;
                    baseCol.b *= 0.76f;

                    // Subtle dark shoulder verge right outside road lines + crisp white edges & dashed Tour-de-France centerline
                    bool isLeftEdge = u >= 0.035f && u <= 0.062f;
                    bool isRightEdge = u >= 0.938f && u <= 0.965f;
                    bool isCenterDash = Mathf.Abs(u - 0.5f) <= 0.013f && (v % 0.5f) < 0.24f;
                    bool isShoulder = u < 0.035f || u > 0.965f;

                    if (isLeftEdge || isRightEdge || isCenterDash)
                    {
                        // Slightly weathered realistic road paint
                        float wear = 0.86f + 0.12f * Mathf.PerlinNoise(u * 60f, v * 60f);
                        baseCol = Color.Lerp(baseCol, new Color(0.92f * wear, 0.92f * wear, 0.88f * wear, 1f), 0.90f);
                    }
                    else if (isShoulder)
                    {
                        // Clean dark charcoal tarmac outer edge (no weird greenish band inside urban/mountain roads!)
                        baseCol = Color.Lerp(baseCol, new Color(0.20f, 0.21f, 0.23f, 1f), 0.70f);
                    }

                    pixels[y * size + x] = baseCol;
                }
            }

            marked.SetPixels(pixels);
            marked.Apply();

            string fullOut = Path.Combine(Directory.GetCurrentDirectory(), outAssetPath);
            File.WriteAllBytes(fullOut, marked.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(marked);

            if (srcImp != null && !prevReadable)
            {
                srcImp.isReadable = false;
                srcImp.SaveAndReimport();
            }

            AssetDatabase.ImportAsset(outAssetPath, ImportAssetOptions.ForceUpdate);
            TextureImporter outImp = AssetImporter.GetAtPath(outAssetPath) as TextureImporter;
            if (outImp != null)
            {
                outImp.textureType = TextureImporterType.Default;
                outImp.wrapMode = TextureWrapMode.Repeat;
                outImp.mipmapEnabled = true;
                outImp.anisoLevel = 8;
                outImp.maxTextureSize = 512;
                outImp.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(outAssetPath);
        }

        private static Texture2D LoadOrFallbackTexture(string cc0AssetPath, string fallbackAssetPath, PbrTexKind fallbackKind, bool isNormal)
        {
            string fullCc0 = Path.Combine(Directory.GetCurrentDirectory(), cc0AssetPath);
            if (File.Exists(fullCc0))
            {
                AssetDatabase.ImportAsset(cc0AssetPath, ImportAssetOptions.ForceUpdate);
                TextureImporter importer = AssetImporter.GetAtPath(cc0AssetPath) as TextureImporter;
                if (importer != null)
                {
                    importer.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                    importer.wrapMode = TextureWrapMode.Repeat;
                    importer.mipmapEnabled = true;
                    importer.anisoLevel = 8;
                    importer.maxTextureSize = 1024;
                    importer.SaveAndReimport();
                }
                Texture2D loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(cc0AssetPath);
                if (loaded != null) return loaded;
            }

            return GeneratePbrTexture(fallbackAssetPath, fallbackKind, isNormal);
        }

        private static Texture2D GeneratePbrTexture(string assetPath, PbrTexKind kind, bool isNormal)
        {
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true, linear: isNormal);
            Color[] pixels = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float noise = Mathf.PerlinNoise(u * 18.0f + 1.3f, v * 18.0f + 4.7f);
                    float fine = Mathf.PerlinNoise(u * 48.0f, v * 48.0f);

                    Color c;
                    switch (kind)
                    {
                        case PbrTexKind.AsphaltAlbedo:
                            float baseVal = 0.16f + noise * 0.07f + fine * 0.04f;
                            bool isEdge = u < 0.05f || u > 0.95f;
                            bool isCenterDash = Mathf.Abs(u - 0.5f) < 0.015f && (v % 0.5f) < 0.25f;
                            c = (isEdge || isCenterDash)
                                ? new Color(0.88f, 0.88f, 0.85f, 1.0f)
                                : new Color(baseVal, baseVal, baseVal * 1.04f, 1.0f);
                            break;
                        case PbrTexKind.CobbleAlbedo:
                            float brickX = (x / 16) % 2 == 0 ? 0.0f : 8.0f;
                            bool mortar = ((x + (int)brickX) % 16 < 2) || (y % 12 < 2);
                            float stone = 0.34f + noise * 0.16f;
                            c = mortar ? new Color(0.18f, 0.16f, 0.14f, 1.0f) : new Color(stone, stone * 0.95f, stone * 0.88f, 1.0f);
                            break;
                        case PbrTexKind.GravelAlbedo:
                            float g = 0.45f + noise * 0.18f + (fine - 0.5f) * 0.14f;
                            c = new Color(g * 1.05f, g * 0.95f, g * 0.78f, 1.0f);
                            break;
                        case PbrTexKind.WaterNormal:
                            float wx = 0.5f + Mathf.Sin(u * Mathf.PI * 6.0f + noise * 2.0f) * 0.15f;
                            float wy = 0.5f + Mathf.Cos(v * Mathf.PI * 6.0f + fine * 2.0f) * 0.15f;
                            c = new Color(wx, wy, 1.0f, 1.0f);
                            break;
                        default:
                            float nx = 0.5f + (fine - 0.5f) * 0.35f;
                            float ny = 0.5f + (noise - 0.5f) * 0.35f;
                            c = new Color(nx, ny, 1.0f, 1.0f);
                            break;
                    }
                    pixels[y * size + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply();

            byte[] png = tex.EncodeToPNG();
            string fullPath = Path.Combine(Directory.GetCurrentDirectory(), assetPath);
            File.WriteAllBytes(fullPath, png);
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.mipmapEnabled = true;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Material CreateOrLoadPbrMaterial(
            string path,
            Shader shader,
            AssetId id,
            Texture2D asphaltAlbedo,
            Texture2D asphaltNormal,
            Texture2D cobbleAlbedo,
            Texture2D cobbleNormal,
            Texture2D gravelAlbedo,
            Texture2D gravelNormal,
            Texture2D waterNormal)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            mat.enableInstancing = true;

            Color tint = GetPhotorealTint(id);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);

            float metallic = 0.05f;
            float smoothness = 0.30f;

            switch (id)
            {
                case AssetId.Road_Asphalt:
                case AssetId.Road_Bridge:
                case AssetId.Road_Tunnel:
                    AssignTexture(mat, "_BaseMap", asphaltAlbedo);
                    AssignTexture(mat, "_BumpMap", asphaltNormal);
                    if (mat.HasProperty("_BaseMap")) mat.SetTextureScale("_BaseMap", new Vector2(1.2f, 1.2f));
                    if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 0.75f);
                    smoothness = 0.24f;
                    break;
                case AssetId.Road_Cobblestone:
                    AssignTexture(mat, "_BaseMap", cobbleAlbedo);
                    AssignTexture(mat, "_BumpMap", cobbleNormal);
                    if (mat.HasProperty("_BaseMap")) mat.SetTextureScale("_BaseMap", new Vector2(1.5f, 1.5f));
                    if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.0f);
                    smoothness = 0.22f;
                    break;
                case AssetId.Road_Gravel:
                    AssignTexture(mat, "_BaseMap", gravelAlbedo);
                    AssignTexture(mat, "_BumpMap", gravelNormal);
                    if (mat.HasProperty("_BaseMap")) mat.SetTextureScale("_BaseMap", new Vector2(1.5f, 1.5f));
                    smoothness = 0.14f;
                    break;
                case AssetId.Env_Water_Surface:
                    AssignTexture(mat, "_BumpMap", waterNormal);
                    metallic = 0.15f;
                    smoothness = 0.92f;
                    break;
                case AssetId.Bike_Frame_Aero:
                case AssetId.Bike_Frame_Climber:
                case AssetId.Bike_Wheel_Deep:
                case AssetId.Bike_Wheel_Standard:
                    metallic = 0.72f;
                    smoothness = 0.80f;
                    break;
                case AssetId.Arch_Interval:
                case AssetId.Arch_Sprint:
                case AssetId.Arch_KOM:
                case AssetId.Arch_StartFinish:
                    mat.EnableKeyword("_EMISSION");
                    if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", tint * 0.75f);
                    smoothness = 0.65f;
                    break;
            }

            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void AssignTexture(Material mat, string prop, Texture2D tex)
        {
            if (tex != null && mat.HasProperty(prop))
            {
                mat.SetTexture(prop, tex);
            }
        }

        private static Color GetPhotorealTint(AssetId id)
        {
            switch (id)
            {
                case AssetId.Road_Asphalt: return new Color(0.86f, 0.87f, 0.90f, 1.0f);
                case AssetId.Road_Cobblestone: return Color.white;
                case AssetId.Road_Gravel: return Color.white;
                case AssetId.Road_Bridge: return new Color(0.84f, 0.83f, 0.80f, 1.0f);
                case AssetId.Road_Tunnel: return new Color(0.45f, 0.45f, 0.48f, 1.0f);
                case AssetId.Env_Tree_Pine: return new Color(0.14f, 0.30f, 0.15f, 1.0f);
                case AssetId.Env_Tree_Oak: return new Color(0.24f, 0.44f, 0.16f, 1.0f);
                case AssetId.Env_Rock_Alpine: return new Color(0.48f, 0.49f, 0.52f, 1.0f);
                case AssetId.Env_Building_Rural: return new Color(0.76f, 0.66f, 0.54f, 1.0f);
                case AssetId.Env_Building_Urban: return new Color(0.66f, 0.68f, 0.72f, 1.0f);
                case AssetId.Env_Water_Surface: return new Color(0.10f, 0.38f, 0.58f, 0.92f);
                case AssetId.Env_Guardrail: return new Color(0.72f, 0.74f, 0.77f, 1.0f);
                case AssetId.Env_Spectator: return new Color(0.86f, 0.34f, 0.22f, 1.0f);
                case AssetId.Bike_Frame_Aero: return new Color(0.10f, 0.12f, 0.16f, 1.0f);
                case AssetId.Bike_Frame_Climber: return new Color(0.78f, 0.14f, 0.18f, 1.0f);
                case AssetId.Avatar_Rider: return new Color(0.98f, 0.38f, 0.10f, 1.0f);
                case AssetId.Arch_Interval: return new Color(0.10f, 0.80f, 0.95f, 1.0f);
                case AssetId.Arch_Sprint: return new Color(0.12f, 0.84f, 0.32f, 1.0f);
                case AssetId.Arch_KOM: return new Color(0.94f, 0.18f, 0.22f, 1.0f);
                case AssetId.Arch_StartFinish: return new Color(0.98f, 0.80f, 0.14f, 1.0f);
                default: return Color.white;
            }
        }

        // =====================================================================
        // V4 MULTI-SUBMESH PHOTO-TEXTURED PBR PROPS (REAL CC0 FOLIAGE & ARCHITECTURE)
        // =====================================================================

        private static Texture2D LoadOptionalTexture(string assetPath, bool isNormal)
        {
            if (!File.Exists(assetPath)) return null;
            TextureImporter imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp != null)
            {
                bool dirty = false;
                TextureImporterType targetType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                if (imp.textureType != targetType) { imp.textureType = targetType; dirty = true; }
                if (imp.maxTextureSize > 1024) { imp.maxTextureSize = 1024; dirty = true; }
                if (dirty) imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static Texture2D ComposeRgbaAlphaTexture(string rgbAssetPath, string alphaAssetPath, string outRgbaPath)
        {
            if (File.Exists(outRgbaPath))
            {
                TextureImporter outImp = AssetImporter.GetAtPath(outRgbaPath) as TextureImporter;
                if (outImp != null && (!outImp.alphaIsTransparency || outImp.maxTextureSize > 1024))
                {
                    outImp.alphaIsTransparency = true;
                    outImp.maxTextureSize = 1024;
                    outImp.SaveAndReimport();
                }
                Texture2D existing = AssetDatabase.LoadAssetAtPath<Texture2D>(outRgbaPath);
                if (existing != null) return existing;
            }

            if (!File.Exists(rgbAssetPath) || !File.Exists(alphaAssetPath))
            {
                return null;
            }

            try
            {
                byte[] rgbBytes = File.ReadAllBytes(rgbAssetPath);
                byte[] alphaBytes = File.ReadAllBytes(alphaAssetPath);
                Texture2D rgbTex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                Texture2D alphaTex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                if (!ImageConversion.LoadImage(rgbTex, rgbBytes, markNonReadable: false)
                    || !ImageConversion.LoadImage(alphaTex, alphaBytes, markNonReadable: false))
                {
                    UnityEngine.Object.DestroyImmediate(rgbTex);
                    UnityEngine.Object.DestroyImmediate(alphaTex);
                    return null;
                }

                int w = Mathf.Min(1024, rgbTex.width);
                int h = Mathf.Min(1024, rgbTex.height);
                Texture2D composed = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
                Color32[] dst = new Color32[w * h];

                for (int y = 0; y < h; y++)
                {
                    float v = (y + 0.5f) / h;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        Color c = rgbTex.GetPixelBilinear(u, v);
                        Color a = alphaTex.GetPixelBilinear(u, v);
                        float alphaVal = a.r * 0.299f + a.g * 0.587f + a.b * 0.114f;
                        dst[row + x] = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(alphaVal * 255f), 0, 255));
                    }
                }

                composed.SetPixels32(dst);
                composed.Apply(false, false);
                File.WriteAllBytes(outRgbaPath, composed.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(rgbTex);
                UnityEngine.Object.DestroyImmediate(alphaTex);
                UnityEngine.Object.DestroyImmediate(composed);

                AssetDatabase.ImportAsset(outRgbaPath, ImportAssetOptions.ForceSynchronousImport);
                TextureImporter imp = AssetImporter.GetAtPath(outRgbaPath) as TextureImporter;
                if (imp != null)
                {
                    imp.textureType = TextureImporterType.Default;
                    imp.alphaIsTransparency = true;
                    imp.maxTextureSize = 1024;
                    imp.wrapMode = TextureWrapMode.Clamp;
                    imp.SaveAndReimport();
                }
                return AssetDatabase.LoadAssetAtPath<Texture2D>(outRgbaPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VELO] Alpha foliage compose failed for {outRgbaPath}: {ex.Message}");
                return null;
            }
        }

        private static Material CreateTexturedPropSubMat(
            string matPath,
            Shader urpLit,
            Color tint,
            Texture2D albedo,
            Texture2D normal,
            float metallic,
            float smoothness,
            bool alphaClipDoubleSided)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, matPath);
            }
            else
            {
                mat.shader = urpLit;
            }

            mat.enableInstancing = true;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            AssignTexture(mat, "_BaseMap", albedo);
            AssignTexture(mat, "_MainTex", albedo);
            if (normal != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normal);
                mat.EnableKeyword("_NORMALMAP");
                if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.0f);
            }
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

            if (alphaClipDoubleSided)
            {
                mat.EnableKeyword("_ALPHATEST_ON");
                if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 1.0f);
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.38f);
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0.0f);
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            }
            else
            {
                mat.DisableKeyword("_ALPHATEST_ON");
                if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0.0f);
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 2.0f);
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            }

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static List<(Mesh varMesh, Material[] varMats)> BuildBuiltInPhotorealVariants(
            string meshDir,
            string matDir,
            AssetId id,
            Shader urpLit,
            Material fallbackMat,
            Texture2D pineBarkAlb, Texture2D pineBarkNorm,
            Texture2D pineFoliageRgba, Texture2D pineTwigNorm,
            Texture2D oakFoliageRgba, Texture2D oakLeavesNorm,
            Texture2D chaletWoodAlb, Texture2D chaletWoodNorm,
            Texture2D roofTilesAlb, Texture2D roofTilesNorm,
            Texture2D urbanFacadeAlb, Texture2D urbanFacadeNorm)
        {
            List<(Mesh, Material[])> variants = new List<(Mesh, Material[])>(4);

            // 3 distinct Photoreal Conifer species with SpeedTree-style Spherical Canopy Normals
            if (id == AssetId.Env_Tree_Pine && pineFoliageRgba != null)
            {
                Color[] needleTints =
                {
                    new Color(0.86f, 0.96f, 0.84f, 1f), // Variant 0: Tall Alpine Spruce
                    new Color(0.76f, 0.88f, 0.84f, 1f), // Variant 1: Broad Scots Pine (blue-green)
                    new Color(0.94f, 1.00f, 0.82f, 1f), // Variant 2: Sunlit Young Fir
                };
                Color[] barkTints =
                {
                    new Color(0.82f, 0.78f, 0.72f, 1f),
                    new Color(0.90f, 0.74f, 0.64f, 1f), // Reddish Scots pine bark
                    new Color(0.76f, 0.73f, 0.68f, 1f),
                };

                for (int v = 0; v < 3; v++)
                {
                    string mPath = v == 0 ? $"{meshDir}/Mesh_V2_{id}.asset" : $"{meshDir}/Mesh_V2_{id}_Var{v}.asset";
                    string pfx = v == 0 ? $"Mat_PBR_{id}" : $"Mat_PBR_{id}_Var{v}";
                    Mesh pineMesh = BuildPhotoTexturedPineVariantMesh(v);
                    pineMesh.name = Path.GetFileNameWithoutExtension(mPath);
                    Material barkMat = CreateTexturedPropSubMat($"{matDir}/{pfx}.mat", urpLit,
                        barkTints[v], pineBarkAlb, pineBarkNorm, 0.02f, 0.14f, alphaClipDoubleSided: false);
                    Material needlesMat = CreateTexturedPropSubMat($"{matDir}/{pfx}_Sub1.mat", urpLit,
                        needleTints[v], pineFoliageRgba, pineTwigNorm, 0.02f, 0.22f, alphaClipDoubleSided: true);
                    variants.Add((VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(pineMesh, mPath), new[] { barkMat, needlesMat }));
                }
                return variants;
            }

            // 4 distinct Photoreal Broadleaf species (Grand Oak, Tall Beech, Silver Birch, Warm Sun-Kissed Oak)
            if (id == AssetId.Env_Tree_Oak && oakFoliageRgba != null)
            {
                Color[] leafTints =
                {
                    new Color(0.84f, 0.95f, 0.78f, 1f), // Variant 0: Grand Summer Oak
                    new Color(0.74f, 0.88f, 0.70f, 1f), // Variant 1: Deep European Beech
                    new Color(0.92f, 0.98f, 0.74f, 1f), // Variant 2: Bright Silver Birch / Poplar
                    new Color(0.98f, 0.90f, 0.64f, 1f), // Variant 3: Warm Sun-Kissed Olive/Golden Oak
                };
                Color[] barkTints =
                {
                    new Color(0.76f, 0.72f, 0.66f, 1f),
                    new Color(0.70f, 0.70f, 0.68f, 1f),
                    new Color(0.95f, 0.94f, 0.90f, 1f), // Pale silver birch trunk!
                    new Color(0.74f, 0.68f, 0.60f, 1f),
                };

                for (int v = 0; v < 4; v++)
                {
                    string mPath = v == 0 ? $"{meshDir}/Mesh_V2_{id}.asset" : $"{meshDir}/Mesh_V2_{id}_Var{v}.asset";
                    string pfx = v == 0 ? $"Mat_PBR_{id}" : $"Mat_PBR_{id}_Var{v}";
                    Mesh oakMesh = BuildPhotoTexturedOakVariantMesh(v);
                    oakMesh.name = Path.GetFileNameWithoutExtension(mPath);
                    Material barkMat = CreateTexturedPropSubMat($"{matDir}/{pfx}.mat", urpLit,
                        barkTints[v], pineBarkAlb, pineBarkNorm, 0.02f, 0.14f, alphaClipDoubleSided: false);
                    Material leavesMat = CreateTexturedPropSubMat($"{matDir}/{pfx}_Sub1.mat", urpLit,
                        leafTints[v], oakFoliageRgba, oakLeavesNorm, 0.02f, 0.24f, alphaClipDoubleSided: true);
                    variants.Add((VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(oakMesh, mPath), new[] { barkMat, leavesMat }));
                }
                return variants;
            }

            // 4 colorful articulated cheering Tour de France Spectators!
            if (id == AssetId.Env_Spectator)
            {
                Color[] jerseyColors =
                {
                    new Color(0.98f, 0.80f, 0.12f, 1f), // Maillot Jaune fan
                    new Color(0.14f, 0.44f, 0.86f, 1f), // French Royal Blue jacket
                    new Color(0.86f, 0.20f, 0.18f, 1f), // Corsa Red cycling fan
                    new Color(0.16f, 0.66f, 0.34f, 1f), // Maillot Vert fan
                };
                Color[] pantsColors =
                {
                    new Color(0.18f, 0.22f, 0.30f, 1f),
                    new Color(0.24f, 0.24f, 0.26f, 1f),
                    new Color(0.16f, 0.26f, 0.38f, 1f),
                    new Color(0.28f, 0.24f, 0.20f, 1f),
                };

                for (int v = 0; v < 4; v++)
                {
                    string mPath = v == 0 ? $"{meshDir}/Mesh_V2_{id}.asset" : $"{meshDir}/Mesh_V2_{id}_Var{v}.asset";
                    string pfx = v == 0 ? $"Mat_PBR_{id}" : $"Mat_PBR_{id}_Var{v}";
                    Mesh fanMesh = BuildArticulatedSpectatorMesh(v);
                    fanMesh.name = Path.GetFileNameWithoutExtension(mPath);
                    Material jerseyMat = CreateTexturedPropSubMat($"{matDir}/{pfx}.mat", urpLit, jerseyColors[v], null, null, 0.02f, 0.25f, false);
                    Material pantsMat = CreateTexturedPropSubMat($"{matDir}/{pfx}_Sub1.mat", urpLit, pantsColors[v], null, null, 0.02f, 0.18f, false);
                    Material skinMat = CreateTexturedPropSubMat($"{matDir}/{pfx}_Sub2.mat", urpLit, new Color(0.88f, 0.72f, 0.60f, 1f), null, null, 0.0f, 0.28f, false);
                    variants.Add((VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(fanMesh, mPath), new[] { jerseyMat, pantsMat, skinMat }));
                }
                return variants;
            }

            string primaryMeshPath = $"{meshDir}/Mesh_V2_{id}.asset";
            Mesh singleMesh = CreateOrRebuildPhotorealPropMeshAndMaterials(
                primaryMeshPath, matDir, id, urpLit, fallbackMat,
                pineBarkAlb, pineBarkNorm, pineFoliageRgba, pineTwigNorm,
                oakFoliageRgba, oakLeavesNorm, chaletWoodAlb, chaletWoodNorm,
                roofTilesAlb, roofTilesNorm, urbanFacadeAlb, urbanFacadeNorm,
                out Material[] singleMats);
            variants.Add((singleMesh, singleMats));
            return variants;
        }

        private static Mesh BuildPhotoTexturedPineVariantMesh(int variantIdx)
        {
            GameObject cylGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Mesh trunkBase = UnityEngine.Object.Instantiate(cylGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cylGo);

            Vector3[] tv = trunkBase.vertices;
            for (int i = 0; i < tv.Length; i++)
            {
                float t = Mathf.Clamp01((tv[i].y + 1f) * 0.5f);
                float taper = Mathf.Lerp(1.0f, 0.12f, t);
                tv[i] = new Vector3(tv[i].x * taper, (tv[i].y + 1f) * 0.5f, tv[i].z * taper);
            }
            trunkBase.vertices = tv;
            trunkBase.RecalculateNormals();

            float totalH = variantIdx == 0 ? 11.2f : (variantIdx == 1 ? 9.8f : 8.2f);
            float startY = variantIdx == 1 ? 3.8f : (variantIdx == 2 ? 1.1f : 1.7f);
            float baseCardW = variantIdx == 1 ? 3.3f : (variantIdx == 2 ? 2.4f : 2.9f);
            int tiers = variantIdx == 0 ? 8 : (variantIdx == 1 ? 6 : 7);

            Mesh card = BuildQuadCardMesh();
            List<CombineInstance> trunkParts = new List<CombineInstance>
            {
                new CombineInstance { mesh = trunkBase, transform = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(0.46f, totalH * 0.94f, 0.46f)) }
            };

            List<CombineInstance> foliageParts = new List<CombineInstance>(64);
            for (int tier = 0; tier < tiers; tier++)
            {
                float t = tier / (float)Mathf.Max(1, tiers - 1);
                float y = Mathf.Lerp(startY, totalH - 1.2f, t);
                float profile = variantIdx == 1 ? (1.0f - t * 0.55f) : (1.0f - t * 0.72f);
                float cardW = baseCardW * profile;
                float cardLen = cardW * 1.05f;
                int branches = tier < tiers - 2 ? 6 : 4;
                float yawOffset = tier * 37.0f + variantIdx * 29.0f;

                for (int b = 0; b < branches; b++)
                {
                    float yaw = yawOffset + (360.0f / branches) * b;
                    Quaternion qOut = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(76f - t * 24f, 0f, 0f);
                    Quaternion qCross = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(68f - t * 20f, 0f, 40f);
                    Vector3 anchor = new Vector3(0f, y, 0f);
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor, qOut, new Vector3(cardW, cardLen, 1f)) });
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor + new Vector3(0f, 0.25f, 0f), qCross, new Vector3(cardW * 0.85f, cardLen * 0.9f, 1f)) });
                }
            }
            foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(new Vector3(0f, totalH - 1.5f, 0f), Quaternion.Euler(0f, 0f, 0f), new Vector3(1.2f, 2.2f, 1f)) });
            foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(new Vector3(0f, totalH - 1.5f, 0f), Quaternion.Euler(0f, 90f, 0f), new Vector3(1.2f, 2.2f, 1f)) });

            Mesh result = CombineSubmeshGroupsWithSphericalFoliage(trunkParts, foliageParts, new Vector3(0f, (startY + totalH) * 0.5f, 0f));
            UnityEngine.Object.DestroyImmediate(trunkBase);
            UnityEngine.Object.DestroyImmediate(card);
            return result;
        }

        private static Mesh BuildPhotoTexturedOakVariantMesh(int variantIdx)
        {
            GameObject cylGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Mesh cyl = UnityEngine.Object.Instantiate(cylGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cylGo);
            Mesh card = BuildQuadCardMesh();

            float trunkH = variantIdx == 2 ? 3.2f : (variantIdx == 1 ? 2.6f : 2.1f);
            float trunkR = variantIdx == 2 ? 0.36f : 0.60f;
            float spread = variantIdx == 2 ? 0.72f : (variantIdx == 1 ? 0.92f : 1.12f);
            float crownBoostY = variantIdx == 2 ? 1.5f : (variantIdx == 1 ? 0.9f : 0.0f);

            List<CombineInstance> trunkParts = new List<CombineInstance>
            {
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0f, trunkH, 0f), Quaternion.identity, new Vector3(trunkR, trunkH, trunkR)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0.65f * spread, trunkH + 1.6f, 0.35f * spread), Quaternion.Euler(22f, 0f, -34f), new Vector3(trunkR * 0.46f, 1.3f, trunkR * 0.46f)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(-0.65f * spread, trunkH + 1.7f, -0.30f * spread), Quaternion.Euler(-20f, 0f, 32f), new Vector3(trunkR * 0.44f, 1.25f, trunkR * 0.44f)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0.10f * spread, trunkH + 1.9f, -0.65f * spread), Quaternion.Euler(-34f, 0f, -8f), new Vector3(trunkR * 0.40f, 1.2f, trunkR * 0.40f)) }
            };

            List<CombineInstance> foliageParts = new List<CombineInstance>(56);
            Vector3[] clusterCenters =
            {
                new Vector3(0.0f, 5.9f + crownBoostY, 0.0f),
                new Vector3(1.85f * spread, 5.0f + crownBoostY, 0.85f * spread),
                new Vector3(-1.75f * spread, 5.1f + crownBoostY, -0.75f * spread),
                new Vector3(0.95f * spread, 5.2f + crownBoostY, -1.65f * spread),
                new Vector3(-1.20f * spread, 4.9f + crownBoostY, 1.50f * spread),
                new Vector3(0.25f * spread, 7.1f + crownBoostY * 1.15f, 0.30f * spread),
                new Vector3(-0.70f * spread, 6.6f + crownBoostY * 1.10f, -0.55f * spread),
                new Vector3(0.85f * spread, 6.4f + crownBoostY * 1.05f, 0.90f * spread),
            };

            for (int c = 0; c < clusterCenters.Length; c++)
            {
                Vector3 ctr = clusterCenters[c];
                float sz = (c == 0 || c == 5) ? 3.55f : 2.85f;
                if (variantIdx == 2) sz *= 0.85f; // Airy birch crown
                for (int k = 0; k < 5; k++)
                {
                    float yaw = k * 36.0f + c * 27.0f + variantIdx * 41.0f;
                    float pitch = (k % 2 == 0) ? 20.0f : -26.0f;
                    Quaternion rot = Quaternion.Euler(pitch, yaw, (k - 2) * 14f);
                    Vector3 anchor = ctr - new Vector3(0f, sz * 0.48f, 0f);
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor, rot, new Vector3(sz, sz, 1f)) });
                }
            }

            Mesh result = CombineSubmeshGroupsWithSphericalFoliage(trunkParts, foliageParts, new Vector3(0f, 5.4f + crownBoostY, 0f));
            UnityEngine.Object.DestroyImmediate(cyl);
            UnityEngine.Object.DestroyImmediate(card);
            return result;
        }

        private static Mesh CombineSubmeshGroupsWithSphericalFoliage(
            List<CombineInstance> trunkParts,
            List<CombineInstance> foliageParts,
            Vector3 canopyCenter)
        {
            Mesh trunkMesh = new Mesh();
            trunkMesh.CombineMeshes(trunkParts.ToArray(), mergeSubMeshes: true, useMatrices: true);
            trunkMesh.RecalculateNormals();

            Mesh foliageMesh = new Mesh();
            foliageMesh.CombineMeshes(foliageParts.ToArray(), mergeSubMeshes: true, useMatrices: true);

            // SpeedTree-style Spherical Canopy Normals: wraps sunlight smoothly around the 3D volume of the tree!
            Vector3[] fv = foliageMesh.vertices;
            Vector3[] fn = new Vector3[fv.Length];
            for (int i = 0; i < fv.Length; i++)
            {
                Vector3 radial = (fv[i] - canopyCenter).normalized;
                fn[i] = Vector3.Normalize(radial * 0.78f + Vector3.up * 0.35f);
            }
            foliageMesh.normals = fn;

            CombineInstance[] subs =
            {
                new CombineInstance { mesh = trunkMesh, subMeshIndex = 0, transform = Matrix4x4.identity },
                new CombineInstance { mesh = foliageMesh, subMeshIndex = 0, transform = Matrix4x4.identity }
            };
            Mesh finalMesh = new Mesh();
            finalMesh.CombineMeshes(subs, mergeSubMeshes: false, useMatrices: false);
            finalMesh.RecalculateTangents();
            finalMesh.RecalculateBounds();

            UnityEngine.Object.DestroyImmediate(trunkMesh);
            UnityEngine.Object.DestroyImmediate(foliageMesh);
            return finalMesh;
        }

        private static Mesh BuildArticulatedSpectatorMesh(int variantIdx)
        {
            GameObject capGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            Mesh cap = UnityEngine.Object.Instantiate(capGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(capGo);
            GameObject sphGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh sph = UnityEngine.Object.Instantiate(sphGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(sphGo);

            // Submesh 0: Jersey torso + cheering arms + cap; Submesh 1: Legs/trousers; Submesh 2: Head + hands
            List<CombineInstance> jersey = new List<CombineInstance>(5);
            List<CombineInstance> pants = new List<CombineInstance>(2);
            List<CombineInstance> skin = new List<CombineInstance>(3);

            // Legs
            pants.Add(new CombineInstance { mesh = cap, transform = Matrix4x4.TRS(new Vector3(-0.11f, 0.42f, 0f), Quaternion.identity, new Vector3(0.15f, 0.42f, 0.15f)) });
            pants.Add(new CombineInstance { mesh = cap, transform = Matrix4x4.TRS(new Vector3( 0.11f, 0.42f, 0f), Quaternion.identity, new Vector3(0.15f, 0.42f, 0.15f)) });

            // Torso + cheering raised arms (varied poses per variant!)
            jersey.Add(new CombineInstance { mesh = cap, transform = Matrix4x4.TRS(new Vector3(0f, 1.12f, 0f), Quaternion.identity, new Vector3(0.38f, 0.34f, 0.24f)) });
            float leftArmAngle = variantIdx % 2 == 0 ? 142f : 158f;
            float rightArmAngle = variantIdx == 1 ? 35f : -148f;
            jersey.Add(new CombineInstance { mesh = cap, transform = Matrix4x4.TRS(new Vector3(-0.28f, 1.48f, 0.08f), Quaternion.Euler(18f, 0f, leftArmAngle), new Vector3(0.11f, 0.26f, 0.11f)) });
            jersey.Add(new CombineInstance { mesh = cap, transform = Matrix4x4.TRS(new Vector3( 0.28f, 1.46f, 0.08f), Quaternion.Euler(18f, 0f, rightArmAngle), new Vector3(0.11f, 0.26f, 0.11f)) });
            // Cap crown
            jersey.Add(new CombineInstance { mesh = sph, transform = Matrix4x4.TRS(new Vector3(0f, 1.72f, 0.02f), Quaternion.identity, new Vector3(0.24f, 0.14f, 0.27f)) });

            // Head + raised hands
            skin.Add(new CombineInstance { mesh = sph, transform = Matrix4x4.TRS(new Vector3(0f, 1.64f, 0f), Quaternion.identity, new Vector3(0.22f, 0.25f, 0.22f)) });
            skin.Add(new CombineInstance { mesh = sph, transform = Matrix4x4.TRS(new Vector3(-0.36f, 1.72f, 0.14f), Quaternion.identity, new Vector3(0.09f, 0.09f, 0.09f)) });
            skin.Add(new CombineInstance { mesh = sph, transform = Matrix4x4.TRS(new Vector3( 0.36f, 1.70f, 0.14f), Quaternion.identity, new Vector3(0.09f, 0.09f, 0.09f)) });

            Mesh finalMesh = CombineSubmeshGroups(new List<List<CombineInstance>> { jersey, pants, skin });
            UnityEngine.Object.DestroyImmediate(cap);
            UnityEngine.Object.DestroyImmediate(sph);
            return finalMesh;
        }

        private static Mesh CreateOrRebuildPhotorealPropMeshAndMaterials(
            string meshPath,
            string matDir,
            AssetId id,
            Shader urpLit,
            Material fallbackMat,
            Texture2D pineBarkAlb, Texture2D pineBarkNorm,
            Texture2D pineFoliageRgba, Texture2D pineTwigNorm,
            Texture2D oakFoliageRgba, Texture2D oakLeavesNorm,
            Texture2D chaletWoodAlb, Texture2D chaletWoodNorm,
            Texture2D roofTilesAlb, Texture2D roofTilesNorm,
            Texture2D urbanFacadeAlb, Texture2D urbanFacadeNorm,
            out Material[] outMaterials)
        {
            if (id == AssetId.Env_Tree_Pine && pineFoliageRgba != null)
            {
                Mesh pineMesh = BuildPhotoTexturedPineMesh();
                pineMesh.name = $"Mesh_V2_{id}";
                Material barkMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}.mat", urpLit,
                    pineBarkAlb != null ? Color.white : new Color(0.32f, 0.22f, 0.14f, 1f),
                    pineBarkAlb, pineBarkNorm, 0.02f, 0.14f, alphaClipDoubleSided: false);
                Material needleMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub1.mat", urpLit,
                    new Color(0.88f, 0.96f, 0.86f, 1f),
                    pineFoliageRgba, pineTwigNorm, 0.02f, 0.20f, alphaClipDoubleSided: true);
                outMaterials = new[] { barkMat, needleMat };
                return VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(pineMesh, meshPath);
            }

            if (id == AssetId.Env_Tree_Oak && oakFoliageRgba != null)
            {
                Mesh oakMesh = BuildPhotoTexturedOakMesh();
                oakMesh.name = $"Mesh_V2_{id}";
                Material barkMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}.mat", urpLit,
                    pineBarkAlb != null ? new Color(0.85f, 0.80f, 0.72f, 1f) : new Color(0.35f, 0.25f, 0.16f, 1f),
                    pineBarkAlb, pineBarkNorm, 0.02f, 0.14f, alphaClipDoubleSided: false);
                Material leavesMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub1.mat", urpLit,
                    new Color(0.92f, 0.98f, 0.88f, 1f),
                    oakFoliageRgba, oakLeavesNorm, 0.02f, 0.22f, alphaClipDoubleSided: true);
                outMaterials = new[] { barkMat, leavesMat };
                return VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(oakMesh, meshPath);
            }

            if (id == AssetId.Env_Building_Rural)
            {
                Mesh chaletMesh = BuildPhotoTexturedChaletMesh();
                chaletMesh.name = $"Mesh_V2_{id}";
                Material wallMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}.mat", urpLit,
                    chaletWoodAlb != null ? new Color(0.94f, 0.90f, 0.84f, 1f) : new Color(0.68f, 0.52f, 0.36f, 1f),
                    chaletWoodAlb, chaletWoodNorm, 0.04f, 0.22f, alphaClipDoubleSided: false);
                Material roofMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub1.mat", urpLit,
                    roofTilesAlb != null ? Color.white : new Color(0.48f, 0.22f, 0.16f, 1f),
                    roofTilesAlb, roofTilesNorm, 0.08f, 0.28f, alphaClipDoubleSided: false);
                Material glassMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub2.mat", urpLit,
                    new Color(0.14f, 0.22f, 0.30f, 1f), null, null, 0.35f, 0.88f, alphaClipDoubleSided: false);
                outMaterials = new[] { wallMat, roofMat, glassMat };
                return VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(chaletMesh, meshPath);
            }

            if (id == AssetId.Env_Building_Urban)
            {
                Mesh urbanMesh = BuildPhotoTexturedUrbanBuildingMesh();
                urbanMesh.name = $"Mesh_V2_{id}";
                Material facadeMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}.mat", urpLit,
                    urbanFacadeAlb != null ? new Color(0.92f, 0.91f, 0.88f, 1f) : new Color(0.74f, 0.73f, 0.70f, 1f),
                    urbanFacadeAlb, urbanFacadeNorm, 0.06f, 0.25f, alphaClipDoubleSided: false);
                Material glassMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub1.mat", urpLit,
                    new Color(0.12f, 0.22f, 0.34f, 1f), null, null, 0.45f, 0.92f, alphaClipDoubleSided: false);
                Material trimMat = CreateTexturedPropSubMat($"{matDir}/Mat_PBR_{id}_Sub2.mat", urpLit,
                    new Color(0.32f, 0.34f, 0.38f, 1f), null, null, 0.15f, 0.35f, alphaClipDoubleSided: false);
                outMaterials = new[] { facadeMat, glassMat, trimMat };
                return VeloCustomAssetReplacer.SaveOrUpdateMeshAsset(urbanMesh, meshPath);
            }

            outMaterials = new[] { fallbackMat };
            return CreateOrRebuildSculptedPropMesh(meshPath, id);
        }

        private static Mesh BuildQuadCardMesh()
        {
            Mesh q = new Mesh();
            q.vertices = new[]
            {
                new Vector3(-0.5f, 0f, 0f),
                new Vector3( 0.5f, 0f, 0f),
                new Vector3( 0.5f, 1f, 0f),
                new Vector3(-0.5f, 1f, 0f)
            };
            q.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            q.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            q.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            return q;
        }

        private static Mesh CombineSubmeshGroups(List<List<CombineInstance>> groups)
        {
            List<Mesh> tmp = new List<Mesh>(groups.Count);
            CombineInstance[] subs = new CombineInstance[groups.Count];
            for (int g = 0; g < groups.Count; g++)
            {
                Mesh gm = new Mesh();
                gm.CombineMeshes(groups[g].ToArray(), mergeSubMeshes: true, useMatrices: true);
                tmp.Add(gm);
                subs[g] = new CombineInstance { mesh = gm, subMeshIndex = 0, transform = Matrix4x4.identity };
            }
            Mesh finalMesh = new Mesh();
            finalMesh.CombineMeshes(subs, mergeSubMeshes: false, useMatrices: false);
            finalMesh.RecalculateNormals();
            finalMesh.RecalculateTangents();
            finalMesh.RecalculateBounds();
            for (int i = 0; i < tmp.Count; i++) UnityEngine.Object.DestroyImmediate(tmp[i]);
            return finalMesh;
        }

        private static Mesh BuildPhotoTexturedPineMesh()
        {
            GameObject cylGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Mesh trunkBase = UnityEngine.Object.Instantiate(cylGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cylGo);

            // Taper trunk cleanly from base to top
            Vector3[] tv = trunkBase.vertices;
            for (int i = 0; i < tv.Length; i++)
            {
                float t = Mathf.Clamp01((tv[i].y + 1f) * 0.5f);
                float taper = Mathf.Lerp(1.0f, 0.14f, t);
                tv[i] = new Vector3(tv[i].x * taper, (tv[i].y + 1f) * 0.5f, tv[i].z * taper);
            }
            trunkBase.vertices = tv;
            trunkBase.RecalculateNormals();

            Mesh card = BuildQuadCardMesh();
            List<CombineInstance> trunkParts = new List<CombineInstance>
            {
                new CombineInstance { mesh = trunkBase, transform = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(0.46f, 10.2f, 0.46f)) }
            };

            // 7 height tiers of outward-drooping crossed real pine bough cards (38 cards total -> lush 360 deg silhouette!)
            List<CombineInstance> foliageParts = new List<CombineInstance>(48);
            for (int tier = 0; tier < 7; tier++)
            {
                float t = tier / 6.0f;
                float y = Mathf.Lerp(1.8f, 9.4f, t);
                float cardW = Mathf.Lerp(2.8f, 0.9f, t);
                float cardLen = Mathf.Lerp(2.9f, 1.1f, t);
                int branches = tier < 4 ? 6 : 4;
                float yawOffset = tier * 33.0f;

                for (int b = 0; b < branches; b++)
                {
                    float yaw = yawOffset + (360.0f / branches) * b;
                    Quaternion qOut = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(74f - t * 22f, 0f, 0f);
                    Quaternion qCross = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(68f - t * 20f, 0f, 38f);
                    Vector3 anchor = new Vector3(0f, y, 0f);
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor, qOut, new Vector3(cardW, cardLen, 1f)) });
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor + new Vector3(0f, 0.25f, 0f), qCross, new Vector3(cardW * 0.85f, cardLen * 0.9f, 1f)) });
                }
            }
            // Top leader spire crossed cards
            foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(new Vector3(0f, 9.2f, 0f), Quaternion.Euler(0f, 0f, 0f), new Vector3(1.1f, 2.1f, 1f)) });
            foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(new Vector3(0f, 9.2f, 0f), Quaternion.Euler(0f, 90f, 0f), new Vector3(1.1f, 2.1f, 1f)) });

            Mesh result = CombineSubmeshGroups(new List<List<CombineInstance>> { trunkParts, foliageParts });
            UnityEngine.Object.DestroyImmediate(trunkBase);
            UnityEngine.Object.DestroyImmediate(card);
            return result;
        }

        private static Mesh BuildPhotoTexturedOakMesh()
        {
            GameObject cylGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Mesh cyl = UnityEngine.Object.Instantiate(cylGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cylGo);
            Mesh card = BuildQuadCardMesh();

            List<CombineInstance> trunkParts = new List<CombineInstance>
            {
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0f, 2.1f, 0f), Quaternion.identity, new Vector3(0.62f, 2.1f, 0.62f)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0.65f, 3.8f, 0.35f), Quaternion.Euler(22f, 0f, -34f), new Vector3(0.28f, 1.3f, 0.28f)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(-0.65f, 3.9f, -0.30f), Quaternion.Euler(-20f, 0f, 32f), new Vector3(0.26f, 1.25f, 0.26f)) },
                new CombineInstance { mesh = cyl, transform = Matrix4x4.TRS(new Vector3(0.10f, 4.1f, -0.65f), Quaternion.Euler(-34f, 0f, -8f), new Vector3(0.24f, 1.2f, 0.24f)) }
            };

            // Volumetric multi-angle leaf cards forming a natural rounded broadleaf canopy
            List<CombineInstance> foliageParts = new List<CombineInstance>(42);
            Vector3[] clusterCenters =
            {
                new Vector3(0.0f, 5.8f, 0.0f),
                new Vector3(1.7f, 4.9f, 0.8f),
                new Vector3(-1.6f, 5.0f, -0.7f),
                new Vector3(0.9f, 5.1f, -1.5f),
                new Vector3(-1.1f, 4.8f, 1.4f),
                new Vector3(0.2f, 6.7f, 0.3f),
                new Vector3(-0.6f, 6.2f, -0.5f)
            };

            for (int c = 0; c < clusterCenters.Length; c++)
            {
                Vector3 ctr = clusterCenters[c];
                float sz = (c == 0 || c == 5) ? 3.4f : 2.7f;
                for (int k = 0; k < 5; k++)
                {
                    float yaw = k * 36.0f + c * 23.0f;
                    float pitch = (k % 2 == 0) ? 18.0f : -24.0f;
                    Quaternion rot = Quaternion.Euler(pitch, yaw, (k - 2) * 12f);
                    Vector3 anchor = ctr - new Vector3(0f, sz * 0.48f, 0f);
                    foliageParts.Add(new CombineInstance { mesh = card, transform = Matrix4x4.TRS(anchor, rot, new Vector3(sz, sz, 1f)) });
                }
            }

            Mesh result = CombineSubmeshGroups(new List<List<CombineInstance>> { trunkParts, foliageParts });
            UnityEngine.Object.DestroyImmediate(cyl);
            UnityEngine.Object.DestroyImmediate(card);
            return result;
        }

        private static Mesh BuildPhotoTexturedChaletMesh()
        {
            GameObject cubeGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cube = UnityEngine.Object.Instantiate(cubeGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cubeGo);

            List<CombineInstance> walls = new List<CombineInstance>
            {
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 2.5f, 0f), Quaternion.identity, new Vector3(7.0f, 5.0f, 5.8f)) },
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 2.7f, 3.15f), Quaternion.identity, new Vector3(5.6f, 0.25f, 0.85f)) } // Wooden balcony
            };
            List<CombineInstance> roof = new List<CombineInstance>
            {
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(-1.95f, 6.0f, 0f), Quaternion.Euler(0f, 0f, 28f), new Vector3(4.8f, 0.34f, 6.8f)) },
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3( 1.95f, 6.0f, 0f), Quaternion.Euler(0f, 0f, -28f), new Vector3(4.8f, 0.34f, 6.8f)) },
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3( 1.7f, 7.1f, 1.1f), Quaternion.identity, new Vector3(0.75f, 1.6f, 0.75f)) }
            };
            List<CombineInstance> windows = new List<CombineInstance>();
            // Front & back chalet windows (2 floors) + front door
            for (int side = -1; side <= 1; side += 2)
            {
                float z = side * 2.94f;
                for (int wx = -1; wx <= 1; wx++)
                {
                    windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(wx * 2.1f, 3.6f, z), Quaternion.identity, new Vector3(1.1f, 1.15f, 0.12f)) });
                    if (wx != 0 || side < 0)
                    {
                        windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(wx * 2.1f, 1.5f, z), Quaternion.identity, new Vector3(1.1f, 1.15f, 0.12f)) });
                    }
                }
            }
            windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 1.1f, 2.94f), Quaternion.identity, new Vector3(1.1f, 2.2f, 0.14f)) });

            Mesh result = CombineSubmeshGroups(new List<List<CombineInstance>> { walls, roof, windows });
            UnityEngine.Object.DestroyImmediate(cube);
            return result;
        }

        private static Mesh BuildPhotoTexturedUrbanBuildingMesh()
        {
            GameObject cubeGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cube = UnityEngine.Object.Instantiate(cubeGo.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(cubeGo);

            List<CombineInstance> facade = new List<CombineInstance>
            {
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 7.2f, 0f), Quaternion.identity, new Vector3(9.0f, 14.4f, 7.6f)) }
            };
            List<CombineInstance> windows = new List<CombineInstance>(48);
            // 4 floors of reflective urban windows on front, back, left & right facades
            for (int floor = 0; floor < 4; floor++)
            {
                float y = 2.6f + floor * 3.1f;
                for (int col = -1; col <= 1; col++)
                {
                    float x = col * 2.5f;
                    windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(x, y,  3.84f), Quaternion.identity, new Vector3(1.45f, 1.75f, 0.12f)) });
                    windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(x, y, -3.84f), Quaternion.identity, new Vector3(1.45f, 1.75f, 0.12f)) });
                }
                for (int sideCol = -1; sideCol <= 1; sideCol += 2)
                {
                    float z = sideCol * 1.85f;
                    windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3( 4.54f, y, z), Quaternion.identity, new Vector3(0.12f, 1.75f, 1.45f)) });
                    windows.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(-4.54f, y, z), Quaternion.identity, new Vector3(0.12f, 1.75f, 1.45f)) });
                }
            }
            List<CombineInstance> trim = new List<CombineInstance>
            {
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 0.45f, 0f), Quaternion.identity, new Vector3(9.3f, 0.9f, 7.9f)) },
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(0f, 14.55f, 0f), Quaternion.identity, new Vector3(9.5f, 0.45f, 8.1f)) },
                new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(new Vector3(-1.4f, 15.6f, 0.5f), Quaternion.identity, new Vector3(3.6f, 1.7f, 3.1f)) }
            };

            Mesh result = CombineSubmeshGroups(new List<List<CombineInstance>> { facade, windows, trim });
            UnityEngine.Object.DestroyImmediate(cube);
            return result;
        }

        // =====================================================================
        // V3 SCULPTED COMBINED PROP MESHES (FALLBACK)
        // =====================================================================

        private static Mesh CreateOrRebuildSculptedPropMesh(string path, AssetId id)
        {
            Mesh built = BuildSculptedMeshGeometry(id);
            built.name = $"Mesh_V2_{id}";

            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                existing.Clear();
                existing.vertices = built.vertices;
                existing.normals = built.normals;
                existing.uv = built.uv;
                existing.triangles = built.triangles;
                existing.RecalculateBounds();
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(built);
                return existing;
            }

            AssetDatabase.CreateAsset(built, path);
            return built;
        }

        private static Mesh BuildSculptedMeshGeometry(AssetId id)
        {
            List<CombineInstance> parts = new List<CombineInstance>(8);
            List<Mesh> tempMeshes = new List<Mesh>(8);

            void AddPart(PrimitiveType prim, Vector3 pos, Vector3 scale, Quaternion rot, Action<Vector3[]> deform = null)
            {
                GameObject go = GameObject.CreatePrimitive(prim);
                Mesh m = UnityEngine.Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);
                UnityEngine.Object.DestroyImmediate(go);
                if (deform != null)
                {
                    Vector3[] verts = m.vertices;
                    deform(verts);
                    m.vertices = verts;
                    m.RecalculateNormals();
                }
                tempMeshes.Add(m);
                parts.Add(new CombineInstance
                {
                    mesh = m,
                    transform = Matrix4x4.TRS(pos, rot, scale)
                });
            }

            switch (id)
            {
                case AssetId.Env_Tree_Pine:
                    // Trunk + 4 stacked sculpted conifer tiers
                    AddPart(PrimitiveType.Cylinder, new Vector3(0f, 1.4f, 0f), new Vector3(0.45f, 1.4f, 0.45f), Quaternion.identity);
                    for (int tier = 0; tier < 4; tier++)
                    {
                        float yBase = 2.0f + tier * 1.9f;
                        float rad = 2.5f - tier * 0.48f;
                        float h = 2.6f - tier * 0.25f;
                        AddPart(PrimitiveType.Cylinder, new Vector3(0f, yBase + h * 0.5f, 0f), new Vector3(rad, h * 0.5f, rad), Quaternion.identity,
                            verts =>
                            {
                                for (int k = 0; k < verts.Length; k++)
                                {
                                    Vector3 v = verts[k];
                                    float t = Mathf.Clamp01((v.y + 1f) * 0.5f);
                                    float s = Mathf.Lerp(1.0f, 0.04f, t);
                                    float ang = Mathf.Atan2(v.z, v.x);
                                    float branchWave = 1.0f + 0.14f * Mathf.Sin(ang * 7.0f + tier * 1.3f) * (1.0f - t);
                                    verts[k] = new Vector3(v.x * s * branchWave, v.y, v.z * s * branchWave);
                                }
                            });
                    }
                    break;

                case AssetId.Env_Tree_Oak:
                    // Trunk + 3 organic leafy crown clusters
                    AddPart(PrimitiveType.Cylinder, new Vector3(0f, 1.7f, 0f), new Vector3(0.65f, 1.7f, 0.65f), Quaternion.identity);
                    AddPart(PrimitiveType.Sphere, new Vector3(0f, 4.6f, 0f), new Vector3(3.8f, 3.0f, 3.8f), Quaternion.identity);
                    AddPart(PrimitiveType.Sphere, new Vector3(1.4f, 4.1f, 0.9f), new Vector3(2.6f, 2.2f, 2.6f), Quaternion.identity);
                    AddPart(PrimitiveType.Sphere, new Vector3(-1.3f, 4.2f, -0.8f), new Vector3(2.5f, 2.1f, 2.5f), Quaternion.identity);
                    break;

                case AssetId.Env_Rock_Alpine:
                    AddPart(PrimitiveType.Sphere, new Vector3(0f, 0.7f, 0f), new Vector3(2.6f, 1.6f, 2.2f), Quaternion.identity,
                        verts =>
                        {
                            for (int k = 0; k < verts.Length; k++)
                            {
                                Vector3 v = verts[k];
                                float f = 0.82f + 0.34f * Mathf.PerlinNoise(v.x * 2.4f + 3.1f, v.z * 2.4f + v.y * 1.7f + 7.2f);
                                verts[k] = v * f;
                            }
                        });
                    break;

                case AssetId.Env_Building_Rural:
                    // Alpine chalet walls + pitched overhanging gable roof + chimney
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 2.6f, 0f), new Vector3(6.8f, 5.2f, 5.6f), Quaternion.identity);
                    AddPart(PrimitiveType.Cube, new Vector3(-1.9f, 6.2f, 0f), new Vector3(4.5f, 0.35f, 6.4f), Quaternion.Euler(0f, 0f, 28f));
                    AddPart(PrimitiveType.Cube, new Vector3(1.9f, 6.2f, 0f), new Vector3(4.5f, 0.35f, 6.4f), Quaternion.Euler(0f, 0f, -28f));
                    AddPart(PrimitiveType.Cube, new Vector3(1.6f, 7.2f, 1.2f), new Vector3(0.75f, 1.6f, 0.75f), Quaternion.identity);
                    break;

                case AssetId.Env_Building_Urban:
                    // Multi-story block + cornice + rooftop penthouse
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 5.0f, 0f), new Vector3(7.4f, 10.0f, 6.2f), Quaternion.identity);
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 10.15f, 0f), new Vector3(7.9f, 0.45f, 6.7f), Quaternion.identity);
                    AddPart(PrimitiveType.Cube, new Vector3(-1.2f, 11.1f, 0.4f), new Vector3(3.2f, 1.5f, 2.8f), Quaternion.identity);
                    break;

                case AssetId.Env_Guardrail:
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 0.65f, 0f), new Vector3(0.14f, 0.28f, 3.0f), Quaternion.identity);
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 0.40f, -1.2f), new Vector3(0.16f, 0.80f, 0.16f), Quaternion.identity);
                    AddPart(PrimitiveType.Cube, new Vector3(0f, 0.40f, 1.2f), new Vector3(0.16f, 0.80f, 0.16f), Quaternion.identity);
                    break;

                case AssetId.Env_Spectator:
                    AddPart(PrimitiveType.Capsule, new Vector3(0f, 0.9f, 0f), new Vector3(0.45f, 0.65f, 0.35f), Quaternion.identity);
                    AddPart(PrimitiveType.Sphere, new Vector3(0f, 1.68f, 0f), new Vector3(0.28f, 0.28f, 0.28f), Quaternion.identity);
                    break;

                default:
                    AddPart(PrimitiveType.Cube, Vector3.zero, Vector3.one, Quaternion.identity);
                    break;
            }

            Mesh combined = new Mesh();
            combined.CombineMeshes(parts.ToArray(), mergeSubMeshes: true, useMatrices: true);
            combined.RecalculateNormals();
            combined.RecalculateBounds();

            for (int i = 0; i < tempMeshes.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(tempMeshes[i]);
            }
            return combined;
        }

        // =====================================================================
        // V3 ARTICULATED ROAD BIKE + ANIMATED CYCLIST PREFAB & PRO ARCHES
        // =====================================================================

        private static GameObject CreateDetailedPrefab(string path, AssetId id, Material mat, RiderRigMaterials rigMats, string matPath, Shader urpLit)
        {
            GameObject root = new GameObject($"Prefab_V2_{id}");
            if (id == AssetId.Avatar_Rider)
            {
                root.AddComponent<RiderVisualObserver>();
                BuildArticulatedRoadBikeAndCyclist(root.transform, rigMats, matPath, urpLit);
            }
            else if (id == AssetId.Arch_Interval || id == AssetId.Arch_Sprint || id == AssetId.Arch_KOM || id == AssetId.Arch_StartFinish)
            {
                // Pro race gantry arch (truss pillars + glowing overhead banner + side flags)
                CreateChildPart(root.transform, "LeftPillar", PrimitiveType.Cylinder, new Vector3(-4.3f, 2.9f, 0f), new Vector3(0.32f, 2.9f, 0.32f), rigMats.AlloyMetallic);
                CreateChildPart(root.transform, "RightPillar", PrimitiveType.Cylinder, new Vector3(4.3f, 2.9f, 0f), new Vector3(0.32f, 2.9f, 0.32f), rigMats.AlloyMetallic);
                CreateChildPart(root.transform, "LeftBase", PrimitiveType.Cube, new Vector3(-4.3f, 0.35f, 0f), new Vector3(0.85f, 0.7f, 1.1f), mat);
                CreateChildPart(root.transform, "RightBase", PrimitiveType.Cube, new Vector3(4.3f, 0.35f, 0f), new Vector3(0.85f, 0.7f, 1.1f), mat);
                CreateChildPart(root.transform, "TopBanner", PrimitiveType.Cube, new Vector3(0f, 5.5f, 0f), new Vector3(9.4f, 1.05f, 0.45f), mat);
                CreateChildPart(root.transform, "TopTrim", PrimitiveType.Cube, new Vector3(0f, 6.08f, 0f), new Vector3(9.6f, 0.14f, 0.52f), rigMats.AlloyMetallic);
            }
            else
            {
                CreateChildPart(root.transform, "Visual", PrimitiveType.Cube, Vector3.zero, Vector3.one, mat);
            }

            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
            return saved;
        }

        private static void BuildArticulatedRoadBikeAndCyclist(Transform root, RiderRigMaterials m, string matPath, Shader urpLit)
        {
            // BikeBodyPivot rocks left/right when climbing out of the saddle
            Transform bikePivot = CreateEmptyChild(root, "BikeBodyPivot", Vector3.zero);

            GameObject customBikePrefab = VeloCustomAssetReplacer.TryLoadCustomBikeModel(out string customBikePath);
            GameObject customCyclistPrefab = VeloCustomAssetReplacer.TryLoadCustomCyclistModel(out string customCyclistPath);

            if (customBikePrefab != null)
            {
                AttachCustomBikeModel(bikePivot, customBikePrefab, customBikePath, matPath, urpLit, m);
            }
            else
            {
                // --- 1. Wheels (spinning around local X axis!) ---
                Transform frontWheelSpin = CreateEmptyChild(bikePivot, "FrontWheelSpin", new Vector3(0f, 0.34f, 0.54f));
                BuildWheelVisual(frontWheelSpin, m);

                Transform rearWheelSpin = CreateEmptyChild(bikePivot, "RearWheelSpin", new Vector3(0f, 0.34f, -0.52f));
                BuildWheelVisual(rearWheelSpin, m);

                // --- 2. Carbon Aero Road Bike Frame (classic diamond geometry) ---
                CreateChildPart(bikePivot, "DownTube", PrimitiveType.Cylinder, new Vector3(0f, 0.56f, 0.18f), new Vector3(0.048f, 0.34f, 0.048f), m.CarbonFrame, Quaternion.Euler(46f, 0f, 0f));
                CreateChildPart(bikePivot, "TopTube", PrimitiveType.Cylinder, new Vector3(0f, 0.80f, 0.09f), new Vector3(0.042f, 0.28f, 0.042f), m.CarbonFrame, Quaternion.Euler(86f, 0f, 0f));
                CreateChildPart(bikePivot, "SeatTube", PrimitiveType.Cylinder, new Vector3(0f, 0.62f, -0.14f), new Vector3(0.044f, 0.33f, 0.044f), m.CarbonFrame, Quaternion.Euler(-16f, 0f, 0f));
                CreateChildPart(bikePivot, "ChainstayL", PrimitiveType.Cylinder, new Vector3(-0.04f, 0.34f, -0.28f), new Vector3(0.024f, 0.24f, 0.024f), m.CarbonFrame, Quaternion.Euler(90f, 0f, 0f));
                CreateChildPart(bikePivot, "ChainstayR", PrimitiveType.Cylinder, new Vector3(0.04f, 0.34f, -0.28f), new Vector3(0.024f, 0.24f, 0.024f), m.CarbonFrame, Quaternion.Euler(90f, 0f, 0f));
                CreateChildPart(bikePivot, "SeatstayL", PrimitiveType.Cylinder, new Vector3(-0.04f, 0.56f, -0.34f), new Vector3(0.020f, 0.28f, 0.020f), m.CarbonFrame, Quaternion.Euler(36f, 0f, 0f));
                CreateChildPart(bikePivot, "SeatstayR", PrimitiveType.Cylinder, new Vector3(0.04f, 0.56f, -0.34f), new Vector3(0.020f, 0.28f, 0.020f), m.CarbonFrame, Quaternion.Euler(36f, 0f, 0f));
                CreateChildPart(bikePivot, "HeadTube", PrimitiveType.Cylinder, new Vector3(0f, 0.78f, 0.39f), new Vector3(0.048f, 0.11f, 0.048f), m.CarbonFrame, Quaternion.Euler(-18f, 0f, 0f));
                CreateChildPart(bikePivot, "ForkL", PrimitiveType.Cylinder, new Vector3(-0.045f, 0.54f, 0.47f), new Vector3(0.026f, 0.22f, 0.026f), m.CarbonFrame, Quaternion.Euler(-18f, 0f, 0f));
                CreateChildPart(bikePivot, "ForkR", PrimitiveType.Cylinder, new Vector3(0.045f, 0.54f, 0.47f), new Vector3(0.026f, 0.22f, 0.026f), m.CarbonFrame, Quaternion.Euler(-18f, 0f, 0f));

                CreateChildPart(bikePivot, "Stem", PrimitiveType.Cube, new Vector3(0f, 0.89f, 0.44f), new Vector3(0.04f, 0.04f, 0.14f), m.CarbonFrame);
                CreateChildPart(bikePivot, "HandlebarTop", PrimitiveType.Cylinder, new Vector3(0f, 0.90f, 0.50f), new Vector3(0.032f, 0.21f, 0.032f), m.CarbonFrame, Quaternion.Euler(0f, 0f, 90f));
                CreateChildPart(bikePivot, "DropHoodL", PrimitiveType.Cube, new Vector3(-0.20f, 0.86f, 0.56f), new Vector3(0.04f, 0.11f, 0.08f), m.TireRubber);
                CreateChildPart(bikePivot, "DropHoodR", PrimitiveType.Cube, new Vector3(0.20f, 0.86f, 0.56f), new Vector3(0.04f, 0.11f, 0.08f), m.TireRubber);
                CreateChildPart(bikePivot, "Saddle", PrimitiveType.Cube, new Vector3(0f, 0.96f, -0.22f), new Vector3(0.14f, 0.045f, 0.28f), m.TireRubber);
                CreateChildPart(bikePivot, "TailLight", PrimitiveType.Sphere, new Vector3(0f, 0.88f, -0.33f), new Vector3(0.055f, 0.055f, 0.055f), m.TailLightRed);
                // Pro water bottle (bidon) mounted on downtube cage
                CreateChildPart(bikePivot, "WaterBottle", PrimitiveType.Cylinder, new Vector3(0f, 0.56f, 0.08f), new Vector3(0.072f, 0.115f, 0.072f), m.AeroHelmet, Quaternion.Euler(46f, 0f, 0f));
                CreateChildPart(bikePivot, "WaterBottleCap", PrimitiveType.Cylinder, new Vector3(0f, 0.64f, 0.16f), new Vector3(0.068f, 0.028f, 0.068f), m.CarbonFrame, Quaternion.Euler(46f, 0f, 0f));
                // Subtle road-contact AO shadow disc right under the tires so bike feels 100% grounded
                CreateChildPart(bikePivot, "ContactShadow", PrimitiveType.Cylinder, new Vector3(0f, 0.008f, 0.01f), new Vector3(0.46f, 0.004f, 1.56f), m.TireRubber);

                // --- 3. Spinning Crankset & Chainring ---
                Transform crankPivot = CreateEmptyChild(bikePivot, "CrankPivot", new Vector3(0f, 0.34f, -0.05f));
                CreateChildPart(crankPivot, "Chainring", PrimitiveType.Cylinder, new Vector3(0.05f, 0f, 0f), new Vector3(0.22f, 0.012f, 0.22f), m.AlloyMetallic, Quaternion.Euler(0f, 0f, 90f));
                CreateChildPart(crankPivot, "CrankArmL", PrimitiveType.Cube, new Vector3(-0.08f, -0.085f, 0f), new Vector3(0.022f, 0.18f, 0.035f), m.AlloyMetallic);
                CreateChildPart(crankPivot, "CrankArmR", PrimitiveType.Cube, new Vector3(0.08f, 0.085f, 0f), new Vector3(0.022f, 0.18f, 0.035f), m.AlloyMetallic);
            }

            if (customCyclistPrefab != null)
            {
                AttachCustomCyclistModel(bikePivot, customCyclistPrefab, customCyclistPath, matPath, urpLit);
            }
            else
            {
                // --- 4. Pro Articulated Tour-de-France Cyclist (Zero torso gap, sleeves, back pockets, dossard, socks & aero helmet) ---
                Transform hips = CreateEmptyChild(bikePivot, "RiderHips", new Vector3(0f, 1.00f, -0.20f));
                CreateChildPart(hips, "Pelvis", PrimitiveType.Sphere, new Vector3(0f, 0.02f, 0f), new Vector3(0.32f, 0.24f, 0.26f), m.BibShorts);
                // Connected lower-back / lumbar bridge anchored directly to hips -> eliminates any floating torso gap!
                CreateChildPart(hips, "LowerBackBridge", PrimitiveType.Capsule, new Vector3(0f, 0.10f, 0.04f), new Vector3(0.28f, 0.16f, 0.22f), m.BibShorts, Quaternion.Euler(30f, 0f, 0f));

                BuildArticulatedLegRig(hips, "Left", -0.11f, m);
                BuildArticulatedLegRig(hips, "Right", 0.11f, m);

                // Pivot directly at hip/lumbar joint so Seated -> Out-of-Saddle -> Supertuck never separates torso from pelvis!
                Transform upperBody = CreateEmptyChild(bikePivot, "RiderUpperBody", new Vector3(0f, 1.01f, -0.19f));
                upperBody.localRotation = Quaternion.Euler(34f, 0f, 0f);
                CreateChildPart(upperBody, "JerseyWaist", PrimitiveType.Capsule, new Vector3(0f, 0.14f, 0f), new Vector3(0.31f, 0.20f, 0.23f), m.JerseyPro);
                CreateChildPart(upperBody, "JerseyTorso", PrimitiveType.Capsule, new Vector3(0f, 0.30f, 0.01f), new Vector3(0.35f, 0.28f, 0.24f), m.JerseyPro);
                CreateChildPart(upperBody, "JerseyShoulders", PrimitiveType.Sphere, new Vector3(0f, 0.50f, 0.02f), new Vector3(0.43f, 0.17f, 0.21f), m.JerseyPro);
                // Back pockets + white Tour-de-France race number plate (dossard) visible from 3rd-person camera!
                CreateChildPart(upperBody, "BackPockets", PrimitiveType.Cube, new Vector3(0f, 0.16f, -0.115f), new Vector3(0.24f, 0.11f, 0.04f), m.BibShorts);
                CreateChildPart(upperBody, "RaceDossard", PrimitiveType.Cube, new Vector3(0f, 0.29f, -0.122f), new Vector3(0.15f, 0.11f, 0.015f), m.AeroHelmet);

                // Short jersey sleeves + articulated forearms + cycling gloves gripping the drop hoods
                CreateChildPart(upperBody, "JerseySleeveL", PrimitiveType.Capsule, new Vector3(-0.20f, 0.41f, 0.11f), new Vector3(0.11f, 0.14f, 0.11f), m.JerseyPro, Quaternion.Euler(62f, 0f, 0f));
                CreateChildPart(upperBody, "JerseySleeveR", PrimitiveType.Capsule, new Vector3(0.20f, 0.41f, 0.11f), new Vector3(0.11f, 0.14f, 0.11f), m.JerseyPro, Quaternion.Euler(62f, 0f, 0f));
                CreateChildPart(upperBody, "ArmL", PrimitiveType.Capsule, new Vector3(-0.20f, 0.28f, 0.28f), new Vector3(0.088f, 0.26f, 0.088f), m.SkinTone, Quaternion.Euler(62f, 0f, 0f));
                CreateChildPart(upperBody, "ArmR", PrimitiveType.Capsule, new Vector3(0.20f, 0.28f, 0.28f), new Vector3(0.088f, 0.26f, 0.088f), m.SkinTone, Quaternion.Euler(62f, 0f, 0f));
                CreateChildPart(upperBody, "GloveL", PrimitiveType.Sphere, new Vector3(-0.20f, 0.15f, 0.45f), new Vector3(0.085f, 0.085f, 0.10f), m.BibShorts);
                CreateChildPart(upperBody, "GloveR", PrimitiveType.Sphere, new Vector3(0.20f, 0.15f, 0.45f), new Vector3(0.085f, 0.085f, 0.10f), m.BibShorts);

                // Neck + Head + Pro Aero Helmet with dark aerodynamic tail vent + wrap-around sunglasses
                CreateChildPart(upperBody, "Neck", PrimitiveType.Cylinder, new Vector3(0f, 0.56f, 0.05f), new Vector3(0.10f, 0.06f, 0.10f), m.SkinTone);
                CreateChildPart(upperBody, "Head", PrimitiveType.Sphere, new Vector3(0f, 0.64f, 0.06f), new Vector3(0.20f, 0.22f, 0.22f), m.SkinTone);
                CreateChildPart(upperBody, "AeroHelmet", PrimitiveType.Sphere, new Vector3(0f, 0.70f, 0.03f), new Vector3(0.23f, 0.18f, 0.35f), m.AeroHelmet, Quaternion.Euler(-14f, 0f, 0f));
                CreateChildPart(upperBody, "HelmetAccent", PrimitiveType.Cube, new Vector3(0f, 0.72f, 0.01f), new Vector3(0.07f, 0.11f, 0.31f), m.JerseyPro, Quaternion.Euler(-14f, 0f, 0f));
                CreateChildPart(upperBody, "Sunglasses", PrimitiveType.Cube, new Vector3(0f, 0.65f, 0.16f), new Vector3(0.17f, 0.055f, 0.04f), m.CarbonFrame);
            }
        }

        private static void AttachCustomBikeModel(Transform bikePivot, GameObject customBikePrefab, string modelPath, string matPath, Shader urpLit, RiderRigMaterials m)
        {
            GameObject inst = UnityEngine.Object.Instantiate(customBikePrefab);
            inst.name = "CustomBike3D";
            inst.transform.SetParent(bikePivot, false);
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;
            inst.transform.localScale = Vector3.one;

            VeloCustomAssetReplacer.ConvertHierarchyMaterialsToUrp(inst, modelPath, matPath, "Bike", urpLit);

            Bounds b = VeloCustomAssetReplacer.ComputeHierarchyBounds(inst);
            // Align long axis along +Z (forward)
            if (b.size.x > b.size.z * 1.2f)
            {
                inst.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
                b = VeloCustomAssetReplacer.ComputeHierarchyBounds(inst);
            }

            float length = Mathf.Max(b.size.z, 0.1f);
            float scale = 1.72f / length; // Real 700c road bike length = 1.72 m
            inst.transform.localScale = Vector3.one * scale;
            b = VeloCustomAssetReplacer.ComputeHierarchyBounds(inst);
            inst.transform.localPosition = new Vector3(-b.center.x, -b.min.y, -b.center.z);

            // Auto-wire wheels by name so RiderVisualObserver spins them at real speed!
            Transform[] children = inst.GetComponentsInChildren<Transform>(includeInactive: true);
            bool foundFront = false, foundRear = false;
            for (int i = 0; i < children.Length; i++)
            {
                string n = children[i].name.ToLowerInvariant();
                bool isWheel = n.Contains("wheel") || n.Contains("roue") || n.Contains("tire") || n.Contains("pneu");
                if (!isWheel) continue;
                if (!foundFront && (n.Contains("front") || n.Contains("avant") || n.Contains("_f")))
                {
                    children[i].name = "FrontWheelSpin";
                    foundFront = true;
                }
                else if (!foundRear && (n.Contains("rear") || n.Contains("back") || n.Contains("arriere") || n.Contains("_r")))
                {
                    children[i].name = "RearWheelSpin";
                    foundRear = true;
                }
            }

            // Always provide a rear tail light for braking/night visibility
            CreateChildPart(bikePivot, "TailLight", PrimitiveType.Sphere, new Vector3(0f, 0.88f, -0.42f), new Vector3(0.055f, 0.055f, 0.055f), m.TailLightRed);
            Debug.Log($"[VELO CustomModels] Vélo 3D remplacé par '{modelPath}' (longueur normalisée 1.72 m, roues détectées: front={foundFront}, rear={foundRear}).");
        }

        private static void AttachCustomCyclistModel(Transform bikePivot, GameObject customCyclistPrefab, string modelPath, string matPath, Shader urpLit)
        {
            Transform riderHolder = CreateEmptyChild(bikePivot, "RiderUpperBody", new Vector3(0f, 0.35f, -0.14f));
            GameObject inst = UnityEngine.Object.Instantiate(customCyclistPrefab);
            inst.name = "CustomCyclist3D";
            inst.transform.SetParent(riderHolder, false);
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;
            inst.transform.localScale = Vector3.one;

            VeloCustomAssetReplacer.ConvertHierarchyMaterialsToUrp(inst, modelPath, matPath, "Cyclist", urpLit);

            Bounds b = VeloCustomAssetReplacer.ComputeHierarchyBounds(inst);
            float height = Mathf.Max(b.size.y, 0.1f);
            float scale = 1.68f / height; // Realistic adult cyclist height
            inst.transform.localScale = Vector3.one * scale;
            b = VeloCustomAssetReplacer.ComputeHierarchyBounds(inst);
            inst.transform.localPosition = new Vector3(-b.center.x, -b.min.y, -b.center.z);

            Debug.Log($"[VELO CustomModels] Cycliste humain 3D remplacé par '{modelPath}' (hauteur normalisée 1.68 m).");
        }

        private static void BuildWheelVisual(Transform wheelSpinRoot, RiderRigMaterials m)
        {
            // Outer tire + deep-section carbon rim + hub + 4 visual cross-spokes so rotation is super visible!
            CreateChildPart(wheelSpinRoot, "Tire", PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.68f, 0.018f, 0.68f), m.TireRubber, Quaternion.Euler(0f, 0f, 90f));
            CreateChildPart(wheelSpinRoot, "CarbonRim", PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.62f, 0.022f, 0.62f), m.WheelRim, Quaternion.Euler(0f, 0f, 90f));
            CreateChildPart(wheelSpinRoot, "Hub", PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.09f, 0.06f, 0.09f), m.AlloyMetallic, Quaternion.Euler(0f, 0f, 90f));
            CreateChildPart(wheelSpinRoot, "SpokeA", PrimitiveType.Cube, Vector3.zero, new Vector3(0.012f, 0.60f, 0.022f), m.AlloyMetallic);
            CreateChildPart(wheelSpinRoot, "SpokeB", PrimitiveType.Cube, Vector3.zero, new Vector3(0.012f, 0.022f, 0.60f), m.AlloyMetallic);
        }

        private static void BuildArticulatedLegRig(Transform hips, string side, float xOffset, RiderRigMaterials m)
        {
            Transform thighPivot = CreateEmptyChild(hips, $"{side}ThighPivot", new Vector3(xOffset, -0.02f, 0.02f));
            CreateChildPart(thighPivot, $"{side}Thigh", PrimitiveType.Capsule, new Vector3(0f, -0.20f, 0f), new Vector3(0.125f, 0.21f, 0.125f), m.BibShorts);

            Transform shinPivot = CreateEmptyChild(thighPivot, $"{side}ShinPivot", new Vector3(0f, -0.40f, 0f));
            CreateChildPart(shinPivot, $"{side}Shin", PrimitiveType.Capsule, new Vector3(0f, -0.18f, 0f), new Vector3(0.095f, 0.19f, 0.095f), m.SkinTone);
            // Pro high white cycling socks + sleek road cycling shoes
            CreateChildPart(shinPivot, $"{side}Sock", PrimitiveType.Cylinder, new Vector3(0f, -0.33f, 0f), new Vector3(0.092f, 0.08f, 0.092f), m.AeroHelmet);
            CreateChildPart(shinPivot, $"{side}Shoe", PrimitiveType.Cube, new Vector3(0f, -0.41f, 0.06f), new Vector3(0.095f, 0.075f, 0.24f), m.AeroHelmet);
        }

        private static Transform CreateEmptyChild(Transform parent, string name, Vector3 localPos)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            return go.transform;
        }

        private static void CreateChildPart(
            Transform parent,
            string name,
            PrimitiveType primitive,
            Vector3 localPos,
            Vector3 localScale,
            Material mat,
            Quaternion? localRot = null)
        {
            GameObject child = GameObject.CreatePrimitive(primitive);
            child.name = name;
            Collider col = child.GetComponent<Collider>();
            if (col != null)
            {
                UnityEngine.Object.DestroyImmediate(col);
            }
            child.transform.SetParent(parent, false);
            child.transform.localPosition = localPos;
            child.transform.localScale = localScale;
            if (localRot.HasValue)
            {
                child.transform.localRotation = localRot.Value;
            }
            MeshRenderer mr = child.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = mat;
            }
        }

        private static AddressableAssetGroup GetOrCreateOptionalPackGroup(AddressableAssetSettings settings, string groupName)
        {
            AddressableAssetGroup group = settings.FindGroup(groupName);
            if (group == null)
            {
                group = settings.CreateGroup(groupName, setAsDefaultGroup: false, readOnly: false, postEvent: false, schemasToCopy: null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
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

        private static T CreateOrLoadAsset<T>(string path) where T : ScriptableObject
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }
            return asset;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }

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
