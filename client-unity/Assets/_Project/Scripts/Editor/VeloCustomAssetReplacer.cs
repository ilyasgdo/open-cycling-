using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using Velo.Core.Data;

namespace Velo.Editor
{
    /// <summary>
    /// Drop-in Custom 3D Asset Replacer for VELO.
    /// Drop any .fbx, .obj, .dae, or .prefab into Assets/_Project/CustomModels/<Category>/
    /// and run menu 'VELO/Custom Models/1. Remplacer les Assets 3D depuis CustomModels/'
    /// (or scripts/import_custom_assets.sh):
    /// - Automatically extracts multi-submesh geometry, centers X/Z, grounds minY = 0, normalizes scale in meters
    /// - Converts all Standard/FBX/OBJ materials to URP Lit with GPU Instancing enabled (never magenta!)
    /// - Automatically discovers external PBR textures (*diff*, *albedo*, *basecolor*, *nor*, *normal*)
    /// - Enables Double-Sided Alpha-Clipping for foliage/leaf materials
    /// - Replaces Env props AND/OR the 3D Bike & Human Cyclist avatar seamlessly!
    /// </summary>
    public static class VeloCustomAssetReplacer
    {
        public const string CustomModelsRoot = "Assets/_Project/CustomModels";

        public readonly struct CustomPropResult
        {
            public readonly bool Found;
            public readonly Mesh Mesh;
            public readonly Material[] Materials;
            public readonly string SourceAssetPath;

            public CustomPropResult(bool found, Mesh mesh, Material[] materials, string sourceAssetPath)
            {
                Found = found;
                Mesh = mesh;
                Materials = materials;
                SourceAssetPath = sourceAssetPath;
            }
        }

        public static readonly Dictionary<AssetId, (string folder, float targetHeightMeters)> PropCategoryMap =
            new Dictionary<AssetId, (string, float)>
            {
                { AssetId.Env_Tree_Pine,      ("Trees_Pine",      11.5f) },
                { AssetId.Env_Tree_Oak,       ("Trees_Oak",        9.5f) },
                { AssetId.Env_Rock_Alpine,    ("Rocks",            2.4f) },
                { AssetId.Env_Building_Rural, ("Buildings_Rural",  7.2f) },
                { AssetId.Env_Building_Urban, ("Buildings_Urban", 16.0f) },
                { AssetId.Env_Guardrail,      ("Guardrails",       1.05f) },
                { AssetId.Env_Spectator,      ("Spectators",       1.75f) },
            };

        [MenuItem("VELO/Custom Models/1. Remplacer les Assets 3D depuis CustomModels/")]
        public static void ReplaceAllFromCustomModels()
        {
            EnsureAllCustomModelFolders();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            VeloPhase08SetupMenu.RunBatchSetup();
            Debug.Log("[VELO CustomModels] Tous les modèles 3D de CustomModels/ ont été importés, convertis en URP PBR et injectés dans Theme_v2_Photoreal !");
        }

        [MenuItem("VELO/Custom Models/2. Ouvrir le dossier CustomModels/ dans Finder")]
        public static void RevealCustomModelsFolder()
        {
            EnsureAllCustomModelFolders();
            string fullPath = Path.GetFullPath(CustomModelsRoot);
            EditorUtility.RevealInFinder(fullPath);
        }

        public static void EnsureAllCustomModelFolders()
        {
            string[] folders =
            {
                "Trees_Pine",
                "Trees_Oak",
                "Rocks",
                "Buildings_Rural",
                "Buildings_Urban",
                "Guardrails",
                "Spectators",
                "Bikes",
                "Cyclist",
                "Textures",
            };

            EnsureUnityFolder(CustomModelsRoot);
            for (int i = 0; i < folders.Length; i++)
            {
                EnsureUnityFolder($"{CustomModelsRoot}/{folders[i]}");
            }
        }

        public const int MaxVariantsPerCategory = 16;

        /// <summary>
        /// Checks CustomModels/Textures/ for any user texture override matching `<prefix>.*`
        /// (e.g. asphalt.jpg, cobbles.png, grass.jpg, facade.jpg, roof.jpg, sky.jpg) so textures can be swapped effortlessly!
        /// </summary>
        public static string FindTextureOverridePath(string prefix)
        {
            string fullDir = Path.GetFullPath($"{CustomModelsRoot}/Textures");
            if (!Directory.Exists(fullDir)) return null;

            string[] files = Directory.GetFiles(fullDir, "*.*", SearchOption.TopDirectoryOnly);
            for (int i = 0; i < files.Length; i++)
            {
                string ext = Path.GetExtension(files[i]).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".tga" && ext != ".webp") continue;
                string stem = Path.GetFileNameWithoutExtension(files[i]).ToLowerInvariant();
                if (stem == prefix || stem.StartsWith(prefix + "_", StringComparison.Ordinal))
                {
                    return $"{CustomModelsRoot}/Textures/{Path.GetFileName(files[i])}";
                }
            }
            return null;
        }

        public static Texture2D LoadTextureOverride(string prefix, Texture2D fallback)
        {
            string assetPath = FindTextureOverridePath(prefix);
            if (string.IsNullOrEmpty(assetPath)) return fallback;
            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            return tex != null ? tex : fallback;
        }

        /// <summary>
        /// Scans CustomModels/<Category>/ and imports ALL user-supplied .prefab/.fbx/.obj/.dae models
        /// (up to 16 variants per category!) as normalized, grounded, multi-submesh GPU-instanced
        /// Mesh + URP Material[] variants. Neighboring trees/houses/rocks alternate organically!
        /// </summary>
        public static List<CustomPropResult> TryImportAllCustomProps(
            AssetId id,
            string outMeshDir,
            string outMatDir,
            Shader urpLit)
        {
            List<CustomPropResult> results = new List<CustomPropResult>();
            if (!PropCategoryMap.TryGetValue(id, out var cfg))
            {
                return results;
            }

            string folderPath = $"{CustomModelsRoot}/{cfg.folder}";
            List<string> modelPaths = FindAllModelAssetsInFolder(folderPath, MaxVariantsPerCategory);
            for (int v = 0; v < modelPaths.Count; v++)
            {
                string meshPath = v == 0
                    ? $"{outMeshDir}/Mesh_V2_{id}.asset"
                    : $"{outMeshDir}/Mesh_V2_{id}_Var{v}.asset";
                string matPrefix = v == 0
                    ? $"Mat_PBR_{id}"
                    : $"Mat_PBR_{id}_Var{v}";

                CustomPropResult imported = ImportSingleCustomProp(
                    id,
                    modelPaths[v],
                    cfg.targetHeightMeters,
                    meshPath,
                    outMatDir,
                    matPrefix,
                    urpLit);
                if (imported.Found)
                {
                    results.Add(imported);
                }
            }

            if (results.Count > 1)
            {
                Debug.Log($"[VELO CustomModels] {id} : {results.Count} variantes 3D actives seront mélangées dans le monde !");
            }

            return results;
        }

        /// <summary>
        /// Backwards-compatible helper importing the first custom model in CustomModels/<Category>/.
        /// </summary>
        public static CustomPropResult TryImportCustomProp(
            AssetId id,
            string outMeshPath,
            string outMatDir,
            Shader urpLit)
        {
            if (!PropCategoryMap.TryGetValue(id, out var cfg))
            {
                return default;
            }

            string folderPath = $"{CustomModelsRoot}/{cfg.folder}";
            string modelPath = FindFirstModelAssetInFolder(folderPath);
            if (string.IsNullOrEmpty(modelPath))
            {
                return default;
            }

            return ImportSingleCustomProp(id, modelPath, cfg.targetHeightMeters, outMeshPath, outMatDir, $"Mat_PBR_{id}", urpLit);
        }

        private static CustomPropResult ImportSingleCustomProp(
            AssetId id,
            string modelPath,
            float targetHeightMeters,
            string outMeshPath,
            string outMatDir,
            string matNamePrefix,
            Shader urpLit)
        {
            GameObject sourceAsset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (sourceAsset == null)
            {
                return default;
            }

            EnsureModelReadable(modelPath);
            sourceAsset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (sourceAsset == null) return default;

            GameObject tempInstance = UnityEngine.Object.Instantiate(sourceAsset);
            tempInstance.transform.position = Vector3.zero;
            tempInstance.transform.rotation = Quaternion.identity;
            tempInstance.transform.localScale = Vector3.one;

            try
            {
                MeshFilter[] filters = tempInstance.GetComponentsInChildren<MeshFilter>(includeInactive: true);
                SkinnedMeshRenderer[] skinned = tempInstance.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);

                // Group CombineInstances by unique source material so multi-material models stay crisp
                List<Material> uniqueSourceMats = new List<Material>(8);
                List<List<CombineInstance>> submeshCombines = new List<List<CombineInstance>>(8);
                List<Mesh> bakedTempMeshes = new List<Mesh>(4);

                int GetOrAddMatBucket(Material srcMat)
                {
                    for (int m = 0; m < uniqueSourceMats.Count; m++)
                    {
                        if (uniqueSourceMats[m] == srcMat) return m;
                    }
                    uniqueSourceMats.Add(srcMat);
                    submeshCombines.Add(new List<CombineInstance>(8));
                    return uniqueSourceMats.Count - 1;
                }

                for (int f = 0; f < filters.Length; f++)
                {
                    MeshFilter mf = filters[f];
                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                    if (mf.sharedMesh == null || mr == null) continue;

                    Mesh m = mf.sharedMesh;
                    Material[] mats = mr.sharedMaterials;
                    Matrix4x4 matLocal = tempInstance.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;

                    for (int sub = 0; sub < m.subMeshCount; sub++)
                    {
                        Material sm = (mats != null && sub < mats.Length) ? mats[sub] : null;
                        int bucket = GetOrAddMatBucket(sm);
                        submeshCombines[bucket].Add(new CombineInstance
                        {
                            mesh = m,
                            subMeshIndex = sub,
                            transform = matLocal
                        });
                    }
                }

                for (int s = 0; s < skinned.Length; s++)
                {
                    SkinnedMeshRenderer smr = skinned[s];
                    if (smr.sharedMesh == null) continue;
                    Mesh baked = new Mesh();
                    smr.BakeMesh(baked);
                    bakedTempMeshes.Add(baked);

                    Material[] mats = smr.sharedMaterials;
                    Matrix4x4 matLocal = tempInstance.transform.worldToLocalMatrix * smr.transform.localToWorldMatrix;
                    for (int sub = 0; sub < baked.subMeshCount; sub++)
                    {
                        Material sm = (mats != null && sub < mats.Length) ? mats[sub] : null;
                        int bucket = GetOrAddMatBucket(sm);
                        submeshCombines[bucket].Add(new CombineInstance
                        {
                            mesh = baked,
                            subMeshIndex = sub,
                            transform = matLocal
                        });
                    }
                }

                if (uniqueSourceMats.Count == 0)
                {
                    return default;
                }

                // Step 1: Merge each material bucket into one clean mesh per submesh
                List<Mesh> bucketMeshes = new List<Mesh>(uniqueSourceMats.Count);
                List<CombineInstance> finalSubmeshes = new List<CombineInstance>(uniqueSourceMats.Count);

                for (int b = 0; b < submeshCombines.Count; b++)
                {
                    Mesh bucketMesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    bucketMesh.CombineMeshes(submeshCombines[b].ToArray(), mergeSubMeshes: true, useMatrices: true);
                    bucketMeshes.Add(bucketMesh);
                    finalSubmeshes.Add(new CombineInstance
                    {
                        mesh = bucketMesh,
                        subMeshIndex = 0,
                        transform = Matrix4x4.identity
                    });
                }

                // Step 2: Combine all buckets as distinct submeshes (prefix "Custom_" enables Option B hybrid OSM matching)
                Mesh combined = new Mesh
                {
                    name = "Custom_" + Path.GetFileNameWithoutExtension(outMeshPath),
                    indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
                };
                combined.CombineMeshes(finalSubmeshes.ToArray(), mergeSubMeshes: false, useMatrices: false);
                combined.RecalculateBounds();

                // Step 3: Auto-normalize scale (in meters), center X/Z, and ground minY = 0
                NormalizeAndGroundMesh(combined, targetHeightMeters, id == AssetId.Env_Guardrail);

                // Clean up temporary intermediate meshes
                for (int i = 0; i < bucketMeshes.Count; i++) UnityEngine.Object.DestroyImmediate(bucketMeshes[i]);
                for (int i = 0; i < bakedTempMeshes.Count; i++) UnityEngine.Object.DestroyImmediate(bakedTempMeshes[i]);

                // Persist Mesh asset (updating existing asset in place to keep Addressable GUID stable!)
                Mesh savedMesh = SaveOrUpdateMeshAsset(combined, outMeshPath);

                // Step 4: Convert every source material to URP Lit + GPU Instancing + auto-discovered textures
                string modelDir = Path.GetDirectoryName(modelPath)?.Replace('\\', '/') ?? CustomModelsRoot;
                Material[] urpMats = new Material[uniqueSourceMats.Count];
                for (int m = 0; m < uniqueSourceMats.Count; m++)
                {
                    string matPath = m == 0
                        ? $"{outMatDir}/{matNamePrefix}.mat"
                        : $"{outMatDir}/{matNamePrefix}_Sub{m}.mat";

                    urpMats[m] = ConvertOrCreateUrpMaterial(
                        uniqueSourceMats[m],
                        matPath,
                        modelDir,
                        urpLit,
                        isFoliageCategory: id == AssetId.Env_Tree_Pine || id == AssetId.Env_Tree_Oak);
                }

                Debug.Log($"[VELO CustomModels] {id} <- '{modelPath}' ({savedMesh.vertexCount} verts, {savedMesh.subMeshCount} submeshes, hauteur={targetHeightMeters:F1}m).");
                return new CustomPropResult(true, savedMesh, urpMats, modelPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempInstance);
            }
        }

        /// <summary>
        /// Checks if the user placed a custom 3D Bike (.fbx/.obj/.prefab) in CustomModels/Bikes/.
        /// </summary>
        public static GameObject TryLoadCustomBikeModel(out string modelPath)
        {
            modelPath = FindFirstModelAssetInFolder($"{CustomModelsRoot}/Bikes");
            if (string.IsNullOrEmpty(modelPath)) return null;
            EnsureModelReadable(modelPath);
            return AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        }

        /// <summary>
        /// Checks if the user placed a custom 3D Human/Cyclist (.fbx/.obj/.prefab) in CustomModels/Cyclist/.
        /// </summary>
        public static GameObject TryLoadCustomCyclistModel(out string modelPath)
        {
            modelPath = FindFirstModelAssetInFolder($"{CustomModelsRoot}/Cyclist");
            if (string.IsNullOrEmpty(modelPath)) return null;
            EnsureModelReadable(modelPath);
            return AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        }

        /// <summary>
        /// Converts every Renderer material on an instantiated custom Bike or Cyclist hierarchy to URP Lit
        /// and saves persistent material assets so PrefabUtility.SaveAsPrefabAsset preserves them cleanly.
        /// </summary>
        public static void ConvertHierarchyMaterialsToUrp(GameObject root, string sourceModelPath, string outMatDir, string prefix, Shader urpLit)
        {
            if (root == null) return;
            string modelDir = Path.GetDirectoryName(sourceModelPath)?.Replace('\\', '/') ?? CustomModelsRoot;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: true);
            Dictionary<Material, Material> cache = new Dictionary<Material, Material>();
            int matIdx = 0;

            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer rend = renderers[r];
                Material[] shared = rend.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;

                Material[] replaced = new Material[shared.Length];
                for (int i = 0; i < shared.Length; i++)
                {
                    Material src = shared[i];
                    if (src != null && cache.TryGetValue(src, out Material cached))
                    {
                        replaced[i] = cached;
                        continue;
                    }

                    string matPath = $"{outMatDir}/Mat_Custom_{prefix}_{matIdx++}.mat";
                    Material urp = ConvertOrCreateUrpMaterial(src, matPath, modelDir, urpLit, isFoliageCategory: false);
                    if (src != null) cache[src] = urp;
                    replaced[i] = urp;
                }
                rend.sharedMaterials = replaced;
            }
        }

        /// <summary>
        /// Computes combined world-space Renderer bounds of a hierarchy and normalizes scale + pivot.
        /// </summary>
        public static Bounds ComputeHierarchyBounds(GameObject root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: true);
            Bounds b = new Bounds(root.transform.position, Vector3.zero);
            bool init = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!init)
                {
                    b = renderers[i].bounds;
                    init = true;
                }
                else
                {
                    b.Encapsulate(renderers[i].bounds);
                }
            }
            return b;
        }

        public static string FindFirstModelAssetInFolder(string folderPath)
        {
            List<string> all = FindAllModelAssetsInFolder(folderPath, 1);
            return all.Count > 0 ? all[0] : null;
        }

        public static List<string> FindAllModelAssetsInFolder(string folderPath, int maxCount = MaxVariantsPerCategory)
        {
            List<string> found = new List<string>();
            if (!Directory.Exists(folderPath))
            {
                return found;
            }

            string[] exts = { "*.prefab", "*.fbx", "*.FBX", "*.obj", "*.OBJ", "*.dae", "*.DAE" };
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int e = 0; e < exts.Length; e++)
            {
                string[] files = Directory.GetFiles(folderPath, exts[e], SearchOption.AllDirectories);
                for (int i = 0; i < files.Length; i++)
                {
                    string norm = files[i].Replace('\\', '/');
                    if (seen.Add(norm))
                    {
                        found.Add(norm);
                    }
                }
            }

            found.Sort(StringComparer.OrdinalIgnoreCase);
            if (found.Count > maxCount)
            {
                found.RemoveRange(maxCount, found.Count - maxCount);
            }

            return found;
        }

        private static void EnsureModelReadable(string modelPath)
        {
            ModelImporter importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null) return;

            bool dirty = false;
            if (!importer.isReadable)
            {
                importer.isReadable = true;
                dirty = true;
            }
            if (importer.materialImportMode == ModelImporterMaterialImportMode.None)
            {
                importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                dirty = true;
            }
            if (dirty)
            {
                importer.SaveAndReimport();
            }
        }

        private static void NormalizeAndGroundMesh(Mesh mesh, float targetHeightMeters, bool alignLongAxisAlongZ)
        {
            Bounds b = mesh.bounds;
            Vector3 size = b.size;
            if (size.y < 1e-4f && size.x < 1e-4f && size.z < 1e-4f) return;

            float scale = size.y > 1e-4f ? (targetHeightMeters / size.y) : 1.0f;
            // Guard against ultra-flat meshes (e.g. barrier laying along X/Z)
            if (alignLongAxisAlongZ)
            {
                float maxHoriz = Mathf.Max(size.x, size.z);
                if (maxHoriz > 1e-4f)
                {
                    scale = Mathf.Min(scale, 3.2f / maxHoriz);
                }
            }

            bool rotate90Y = alignLongAxisAlongZ && size.x > size.z * 1.15f;
            Vector3 center = b.center;
            float minY = b.min.y;

            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            bool hasNorms = norms != null && norms.Length == verts.Length;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                float x = (v.x - center.x) * scale;
                float y = (v.y - minY) * scale;
                float z = (v.z - center.z) * scale;
                if (rotate90Y)
                {
                    float tmp = x;
                    x = -z;
                    z = tmp;
                }
                verts[i] = new Vector3(x, y, z);

                if (hasNorms && rotate90Y)
                {
                    Vector3 n = norms[i];
                    norms[i] = new Vector3(-n.z, n.y, n.x);
                }
            }

            mesh.vertices = verts;
            if (hasNorms) mesh.normals = norms;
            else mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
        }

        public static Mesh SaveOrUpdateMeshAsset(Mesh built, string path)
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                existing.Clear();
                existing.indexFormat = built.indexFormat;
                existing.vertices = built.vertices;
                existing.normals = built.normals;
                existing.tangents = built.tangents;
                existing.uv = built.uv;
                existing.subMeshCount = built.subMeshCount;
                for (int s = 0; s < built.subMeshCount; s++)
                {
                    existing.SetTriangles(built.GetTriangles(s), s);
                }
                existing.RecalculateBounds();
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(built);
                return existing;
            }

            AssetDatabase.CreateAsset(built, path);
            return built;
        }

        private static Material ConvertOrCreateUrpMaterial(
            Material source,
            string targetMatPath,
            string searchTexDir,
            Shader urpLit,
            bool isFoliageCategory)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(targetMatPath);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, targetMatPath);
            }
            else
            {
                mat.shader = urpLit;
            }

            mat.enableInstancing = true;

            Color baseColor = Color.white;
            Texture2D albedoTex = null;
            Texture2D normalTex = null;
            float metallic = 0.05f;
            float smoothness = 0.28f;
            string matNameLower = source != null ? source.name.ToLowerInvariant() : string.Empty;

            if (source != null)
            {
                if (source.HasProperty("_BaseColor")) baseColor = source.GetColor("_BaseColor");
                else if (source.HasProperty("_Color")) baseColor = source.GetColor("_Color");

                if (source.HasProperty("_BaseMap")) albedoTex = source.GetTexture("_BaseMap") as Texture2D;
                if (albedoTex == null && source.HasProperty("_MainTex")) albedoTex = source.GetTexture("_MainTex") as Texture2D;
                if (source.HasProperty("_BumpMap")) normalTex = source.GetTexture("_BumpMap") as Texture2D;

                if (source.HasProperty("_Metallic")) metallic = source.GetFloat("_Metallic");
                if (source.HasProperty("_Smoothness")) smoothness = source.GetFloat("_Smoothness");
                else if (source.HasProperty("_Glossiness")) smoothness = source.GetFloat("_Glossiness");
            }

            // Auto-discover external PBR textures inside the dropped folder / textures/ subfolder
            if (albedoTex == null)
            {
                albedoTex = FindTextureByKeywords(searchTexDir, new[] { "diff", "albedo", "basecolor", "base_color", "color", "col" }, isNormal: false);
            }
            if (normalTex == null)
            {
                normalTex = FindTextureByKeywords(searchTexDir, new[] { "nor_gl", "normal", "_nor", "bump" }, isNormal: true);
            }

            if (albedoTex != null)
            {
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", albedoTex);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", albedoTex);
                // Avoid dark FBX diffuse multipliers dimming real photo textures
                if (baseColor.maxColorComponent < 0.25f) baseColor = Color.white;
            }
            if (normalTex != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normalTex);
                mat.EnableKeyword("_NORMALMAP");
                if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.0f);
            }

            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", baseColor);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

            // Detect foliage / alpha-cutout leaves automatically
            string texNameLower = albedoTex != null ? albedoTex.name.ToLowerInvariant() : string.Empty;
            bool isAlphaCutout = (isFoliageCategory && !matNameLower.Contains("bark") && !matNameLower.Contains("trunk"))
                || matNameLower.Contains("leaf") || matNameLower.Contains("leaves") || matNameLower.Contains("twig") || matNameLower.Contains("foliage")
                || texNameLower.Contains("leaf") || texNameLower.Contains("leaves") || texNameLower.Contains("twig") || texNameLower.Contains("foliage");

            if (isAlphaCutout)
            {
                mat.EnableKeyword("_ALPHATEST_ON");
                if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 1.0f);
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.40f);
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0.0f); // Double-sided leaves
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

        private static Texture2D FindTextureByKeywords(string folderPath, string[] keywords, bool isNormal)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return null;

            string[] exts = { "*.png", "*.jpg", "*.jpeg", "*.tga" };
            List<string> files = new List<string>(16);
            for (int e = 0; e < exts.Length; e++)
            {
                files.AddRange(Directory.GetFiles(folderPath, exts[e], SearchOption.AllDirectories));
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);

            for (int k = 0; k < keywords.Length; k++)
            {
                string kw = keywords[k];
                for (int i = 0; i < files.Count; i++)
                {
                    string name = Path.GetFileName(files[i]).ToLowerInvariant();
                    if (name.Contains(kw))
                    {
                        string assetPath = files[i].Replace('\\', '/');
                        ConfigureImportedTexture(assetPath, isNormal);
                        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                    }
                }
            }

            return null;
        }

        private static void ConfigureImportedTexture(string assetPath, bool isNormal)
        {
            TextureImporter imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp == null) return;

            bool dirty = false;
            TextureImporterType wantedType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (imp.textureType != wantedType)
            {
                imp.textureType = wantedType;
                dirty = true;
            }
            if (imp.maxTextureSize > 1024)
            {
                imp.maxTextureSize = 1024;
                dirty = true;
            }
            if (dirty)
            {
                imp.SaveAndReimport();
            }
        }

        private static void EnsureUnityFolder(string folderPath)
        {
            if (AssetDatabase.IsValidFolder(folderPath)) return;
            string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/');
            string leaf = Path.GetFileName(folderPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureUnityFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
