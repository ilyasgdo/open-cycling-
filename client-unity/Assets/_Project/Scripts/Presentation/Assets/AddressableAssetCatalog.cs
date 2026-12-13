using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Velo.Core.Data;

namespace Velo.Presentation.Assets
{
    public readonly struct InstancedMeshAsset
    {
        public readonly Mesh Mesh;
        public readonly Material Material;
        public readonly Material[] Materials;
        public readonly bool CastShadows;

        public bool IsValid => Mesh != null && Material != null;

        public int SubMeshCount => Mesh != null ? Mesh.subMeshCount : 0;

        public Material GetSubMeshMaterial(int subMeshIndex)
        {
            if (Materials != null && subMeshIndex >= 0 && subMeshIndex < Materials.Length && Materials[subMeshIndex] != null)
            {
                return Materials[subMeshIndex];
            }
            return Material;
        }

        public InstancedMeshAsset(Mesh mesh, Material material, bool castShadows, Material[] allMaterials = null)
        {
            Mesh = mesh;
            Material = material;
            Materials = (allMaterials != null && allMaterials.Length > 0) ? allMaterials : new[] { material };
            CastShadows = castShadows;
        }
    }

    public interface IAssetCatalog : IDisposable
    {
        ThemeCatalogSO ActiveTheme { get; }
        bool IsThemeLoaded { get; }

        Task LoadThemeAsync(ThemeCatalogSO theme, IProgress<float> progress = null);
        void UnloadActiveTheme();

        GameObject GetPrefab(AssetId id);
        Material GetMaterial(AssetId id);
        bool TryGetInstancedAsset(AssetId id, out InstancedMeshAsset asset);
        int GetInstancedVariantCount(AssetId id);
        bool TryGetInstancedVariant(AssetId id, int variantIndex, out InstancedMeshAsset asset);
        ThemeLightingProfileSO GetLightingProfile();
    }

    /// <summary>
    /// Addressables-backed runtime asset catalog providing O(1) zero-GC lookup by AssetId
    /// (including multi-variant meshes per category) and deterministic handle release on theme swap or disposal.
    /// </summary>
    public sealed class AddressableAssetCatalog : IAssetCatalog
    {
        private readonly GameObject[] _prefabs = new GameObject[AssetIdMetadata.Count];
        private readonly Material[] _materials = new Material[AssetIdMetadata.Count];
        private readonly InstancedMeshAsset[] _instanced = new InstancedMeshAsset[AssetIdMetadata.Count];
        private readonly InstancedMeshAsset[][] _instancedVariants = new InstancedMeshAsset[AssetIdMetadata.Count][];
        private readonly List<AsyncOperationHandle> _ownedHandles = new List<AsyncOperationHandle>(AssetIdMetadata.Count * 4);

        private ThemeCatalogSO _activeTheme;
        private bool _isThemeLoaded;
        private bool _disposed;

        public ThemeCatalogSO ActiveTheme => _activeTheme;
        public bool IsThemeLoaded => _isThemeLoaded;

        public async Task LoadThemeAsync(ThemeCatalogSO theme, IProgress<float> progress = null)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AddressableAssetCatalog));
            }

            if (theme == null)
            {
                throw new ArgumentNullException(nameof(theme));
            }

            UnloadActiveTheme();

            int totalEntries = theme.Entries != null ? theme.Entries.Count : 0;
            if (totalEntries == 0)
            {
                _activeTheme = theme;
                _isThemeLoaded = true;
                progress?.Report(1.0f);
                return;
            }

            try
            {
                for (int i = 0; i < totalEntries; i++)
                {
                    AssetCatalogEntry entry = theme.Entries[i];
                    int idx = (int)entry.Id;
                    if (idx < 0 || idx >= AssetIdMetadata.Count)
                    {
                        continue;
                    }

                    switch (entry.Kind)
                    {
                        case AssetEntryKind.Prefab:
                        {
                            if (entry.PrefabRef != null && entry.PrefabRef.RuntimeKeyIsValid())
                            {
                                AsyncOperationHandle<GameObject> handle = Addressables.LoadAssetAsync<GameObject>(entry.PrefabRef);
                                _ownedHandles.Add(handle);
                                GameObject prefab = await handle.Task;
                                if (handle.Status == AsyncOperationStatus.Succeeded)
                                {
                                    _prefabs[idx] = prefab;
                                }
                            }
                            break;
                        }
                        case AssetEntryKind.Material:
                        {
                            if (entry.MaterialRef != null && entry.MaterialRef.RuntimeKeyIsValid())
                            {
                                AsyncOperationHandle<Material> handle = Addressables.LoadAssetAsync<Material>(entry.MaterialRef);
                                _ownedHandles.Add(handle);
                                Material mat = await handle.Task;
                                if (handle.Status == AsyncOperationStatus.Succeeded)
                                {
                                    _materials[idx] = mat;
                                }
                            }
                            break;
                        }
                        case AssetEntryKind.InstancedMesh:
                        {
                            Mesh mesh = null;
                            Material mat = null;

                            if (entry.MeshRef != null && entry.MeshRef.RuntimeKeyIsValid())
                            {
                                AsyncOperationHandle<Mesh> meshHandle = Addressables.LoadAssetAsync<Mesh>(entry.MeshRef);
                                _ownedHandles.Add(meshHandle);
                                mesh = await meshHandle.Task;
                            }

                            if (entry.MaterialRef != null && entry.MaterialRef.RuntimeKeyIsValid())
                            {
                                AsyncOperationHandle<Material> matHandle = Addressables.LoadAssetAsync<Material>(entry.MaterialRef);
                                _ownedHandles.Add(matHandle);
                                mat = await matHandle.Task;
                            }

                            Material[] allMats = null;
                            if (mat != null && entry.ExtraMaterialRefs != null && entry.ExtraMaterialRefs.Count > 0)
                            {
                                allMats = new Material[1 + entry.ExtraMaterialRefs.Count];
                                allMats[0] = mat;
                                for (int em = 0; em < entry.ExtraMaterialRefs.Count; em++)
                                {
                                    AssetReferenceMaterial extraRef = entry.ExtraMaterialRefs[em];
                                    if (extraRef != null && extraRef.RuntimeKeyIsValid())
                                    {
                                        AsyncOperationHandle<Material> extraHandle = Addressables.LoadAssetAsync<Material>(extraRef);
                                        _ownedHandles.Add(extraHandle);
                                        Material loadedExtra = await extraHandle.Task;
                                        allMats[1 + em] = loadedExtra != null ? loadedExtra : mat;
                                    }
                                    else
                                    {
                                        allMats[1 + em] = mat;
                                    }
                                }
                            }

                            if (mesh != null && mat != null)
                            {
                                InstancedMeshAsset primaryVariant = new InstancedMeshAsset(mesh, mat, entry.CastShadows, allMats);
                                _instanced[idx] = primaryVariant;
                                _materials[idx] = mat;

                                int extraCount = entry.ExtraVariants != null ? entry.ExtraVariants.Count : 0;
                                if (extraCount > 0)
                                {
                                    List<InstancedMeshAsset> variantList = new List<InstancedMeshAsset>(1 + extraCount) { primaryVariant };
                                    for (int v = 0; v < extraCount; v++)
                                    {
                                        InstancedMeshVariantEntry ve = entry.ExtraVariants[v];
                                        Mesh vMesh = null;
                                        Material vMat = null;

                                        if (ve.MeshRef != null && ve.MeshRef.RuntimeKeyIsValid())
                                        {
                                            AsyncOperationHandle<Mesh> vmh = Addressables.LoadAssetAsync<Mesh>(ve.MeshRef);
                                            _ownedHandles.Add(vmh);
                                            vMesh = await vmh.Task;
                                        }
                                        if (ve.MaterialRef != null && ve.MaterialRef.RuntimeKeyIsValid())
                                        {
                                            AsyncOperationHandle<Material> vmth = Addressables.LoadAssetAsync<Material>(ve.MaterialRef);
                                            _ownedHandles.Add(vmth);
                                            vMat = await vmth.Task;
                                        }

                                        Material[] vAllMats = null;
                                        if (vMat != null && ve.ExtraMaterialRefs != null && ve.ExtraMaterialRefs.Count > 0)
                                        {
                                            vAllMats = new Material[1 + ve.ExtraMaterialRefs.Count];
                                            vAllMats[0] = vMat;
                                            for (int em = 0; em < ve.ExtraMaterialRefs.Count; em++)
                                            {
                                                AssetReferenceMaterial extraRef = ve.ExtraMaterialRefs[em];
                                                if (extraRef != null && extraRef.RuntimeKeyIsValid())
                                                {
                                                    AsyncOperationHandle<Material> eh = Addressables.LoadAssetAsync<Material>(extraRef);
                                                    _ownedHandles.Add(eh);
                                                    Material loaded = await eh.Task;
                                                    vAllMats[1 + em] = loaded != null ? loaded : vMat;
                                                }
                                                else
                                                {
                                                    vAllMats[1 + em] = vMat;
                                                }
                                            }
                                        }

                                        if (vMesh != null && vMat != null)
                                        {
                                            variantList.Add(new InstancedMeshAsset(vMesh, vMat, entry.CastShadows, vAllMats));
                                        }
                                    }

                                    _instancedVariants[idx] = variantList.ToArray();
                                }
                                else
                                {
                                    _instancedVariants[idx] = new[] { primaryVariant };
                                }
                            }
                            break;
                        }
                    }

                    progress?.Report((float)(i + 1) / totalEntries);
                }

                _activeTheme = theme;
                _isThemeLoaded = true;
            }
            catch
            {
                UnloadActiveTheme();
                throw;
            }
        }

        public void UnloadActiveTheme()
        {
            for (int i = 0; i < AssetIdMetadata.Count; i++)
            {
                _prefabs[i] = null;
                _materials[i] = null;
                _instanced[i] = default;
                _instancedVariants[i] = null;
            }

            for (int i = 0; i < _ownedHandles.Count; i++)
            {
                AsyncOperationHandle handle = _ownedHandles[i];
                if (handle.IsValid())
                {
                    Addressables.Release(handle);
                }
            }

            _ownedHandles.Clear();
            _activeTheme = null;
            _isThemeLoaded = false;
        }

        public GameObject GetPrefab(AssetId id)
        {
            int idx = (int)id;
            return (idx >= 0 && idx < AssetIdMetadata.Count) ? _prefabs[idx] : null;
        }

        public Material GetMaterial(AssetId id)
        {
            int idx = (int)id;
            return (idx >= 0 && idx < AssetIdMetadata.Count) ? _materials[idx] : null;
        }

        public bool TryGetInstancedAsset(AssetId id, out InstancedMeshAsset asset)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < AssetIdMetadata.Count && _instanced[idx].IsValid)
            {
                asset = _instanced[idx];
                return true;
            }

            asset = default;
            return false;
        }

        public int GetInstancedVariantCount(AssetId id)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < AssetIdMetadata.Count)
            {
                if (_instancedVariants[idx] != null && _instancedVariants[idx].Length > 0)
                {
                    return _instancedVariants[idx].Length;
                }
                if (_instanced[idx].IsValid)
                {
                    return 1;
                }
            }
            return 0;
        }

        public bool TryGetInstancedVariant(AssetId id, int variantIndex, out InstancedMeshAsset asset)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < AssetIdMetadata.Count)
            {
                InstancedMeshAsset[] arr = _instancedVariants[idx];
                if (arr != null && arr.Length > 0)
                {
                    int safe = variantIndex >= 0 ? (variantIndex % arr.Length) : 0;
                    if (arr[safe].IsValid)
                    {
                        asset = arr[safe];
                        return true;
                    }
                }
                if (_instanced[idx].IsValid)
                {
                    asset = _instanced[idx];
                    return true;
                }
            }

            asset = default;
            return false;
        }

        public ThemeLightingProfileSO GetLightingProfile()
        {
            return _activeTheme != null ? _activeTheme.LightingProfile : null;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            UnloadActiveTheme();
            _disposed = true;
        }
    }
}
