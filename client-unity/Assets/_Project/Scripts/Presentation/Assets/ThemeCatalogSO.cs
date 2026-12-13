using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Velo.Core.Data;

namespace Velo.Presentation.Assets
{
    public enum AssetEntryKind
    {
        Prefab = 0,
        Material = 1,
        InstancedMesh = 2
    }

    [Serializable]
    public sealed class AssetReferenceMaterial : AssetReferenceT<Material>
    {
        public AssetReferenceMaterial(string guid) : base(guid) { }
    }

    [Serializable]
    public sealed class AssetReferenceMesh : AssetReferenceT<Mesh>
    {
        public AssetReferenceMesh(string guid) : base(guid) { }
    }

    [Serializable]
    public struct InstancedMeshVariantEntry
    {
        public AssetReferenceMesh MeshRef;
        public AssetReferenceMaterial MaterialRef;
        public List<AssetReferenceMaterial> ExtraMaterialRefs;
    }

    [Serializable]
    public struct AssetCatalogEntry
    {
        public AssetId Id;
        public AssetEntryKind Kind;
        public AssetReferenceGameObject PrefabRef;
        public AssetReferenceMaterial MaterialRef;
        public List<AssetReferenceMaterial> ExtraMaterialRefs;
        public AssetReferenceMesh MeshRef;
        public List<InstancedMeshVariantEntry> ExtraVariants;
        public bool CastShadows;
    }

    /// <summary>
    /// Maps every logical AssetId to Unity Addressable references for a given visual theme
    /// (e.g., Theme_v1_Stylized, Theme_Debug_Primitive, Theme_v2_Photoreal).
    /// </summary>
    [CreateAssetMenu(fileName = "ThemeCatalog", menuName = "VELO/Themes/Theme Catalog")]
    public sealed class ThemeCatalogSO : ScriptableObject
    {
        [Header("Identity")]
        public string ThemeId = "theme_v1_stylized";
        public string DisplayName = "Theme v1 (Stylized Low-Poly)";

        [Header("Lighting")]
        public ThemeLightingProfileSO LightingProfile;

        [Header("Asset Mappings")]
        public List<AssetCatalogEntry> Entries = new List<AssetCatalogEntry>();

        /// <summary>
        /// Validates that every logical AssetId has a mapped entry with a valid Addressable GUID.
        /// Used by EditMode integrity tests and Editor tools.
        /// </summary>
        public bool ValidateCompleteness(List<AssetId> missingIds, List<AssetId> duplicateIds)
        {
            missingIds?.Clear();
            duplicateIds?.Clear();

            bool[] seen = new bool[AssetIdMetadata.Count];
            for (int i = 0; i < Entries.Count; i++)
            {
                AssetCatalogEntry entry = Entries[i];
                int idx = (int)entry.Id;
                if (idx < 0 || idx >= AssetIdMetadata.Count)
                {
                    continue;
                }

                if (seen[idx])
                {
                    duplicateIds?.Add(entry.Id);
                    continue;
                }

                if (HasValidReference(in entry))
                {
                    seen[idx] = true;
                }
            }

            bool allPresent = true;
            for (int i = 0; i < AssetIdMetadata.Count; i++)
            {
                if (!seen[i])
                {
                    allPresent = false;
                    missingIds?.Add((AssetId)i);
                }
            }

            return allPresent && (duplicateIds == null || duplicateIds.Count == 0);
        }

        public static bool HasValidReference(in AssetCatalogEntry entry)
        {
            switch (entry.Kind)
            {
                case AssetEntryKind.Prefab:
                    return entry.PrefabRef != null && entry.PrefabRef.RuntimeKeyIsValid();
                case AssetEntryKind.Material:
                    return entry.MaterialRef != null && entry.MaterialRef.RuntimeKeyIsValid();
                case AssetEntryKind.InstancedMesh:
                    return entry.MeshRef != null && entry.MeshRef.RuntimeKeyIsValid()
                        && entry.MaterialRef != null && entry.MaterialRef.RuntimeKeyIsValid();
                default:
                    return false;
            }
        }
    }
}
