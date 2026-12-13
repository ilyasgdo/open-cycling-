using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using Velo.Core.Data;
using Velo.Presentation.Assets;

namespace Velo.Tests.EditMode
{
    public sealed class ThemeCatalogIntegrityTests
    {
        private const string ThemeV1Path = "Assets/_Project/Addressables/Theme_v1_Stylized/Catalog_Theme_v1_Stylized.asset";
        private const string ThemeDebugPath = "Assets/_Project/Addressables/Theme_Debug_Primitive/Catalog_Theme_Debug_Primitive.asset";
        private const string ThemeV2Path = "Assets/_Project/Addressables/Theme_v2_Photoreal/Catalog_Theme_v2_Photoreal.asset";

        [Test]
        public void ThemeV1Stylized_MapsAllRequiredAssetIds()
        {
            AssertCatalogIsComplete(ThemeV1Path);
        }

        [Test]
        public void ThemeDebugPrimitive_MapsAllRequiredAssetIds()
        {
            AssertCatalogIsComplete(ThemeDebugPath);
        }

        [Test]
        public void ThemeV2Photoreal_MapsAllRequiredAssetIds_AndMultiVariants()
        {
            AssertCatalogIsComplete(ThemeV2Path);
            ThemeCatalogSO v2 = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(ThemeV2Path);
            int rockExtraVariants = 0;
            for (int i = 0; i < v2.Entries.Count; i++)
            {
                if (v2.Entries[i].Id == AssetId.Env_Rock_Alpine && v2.Entries[i].ExtraVariants != null)
                {
                    rockExtraVariants = v2.Entries[i].ExtraVariants.Count;
                    break;
                }
            }
            Assert.GreaterOrEqual(rockExtraVariants, 2, "Expected >= 3 total CC0 rock variants (primary + >= 2 extra variants) in Theme_v2_Photoreal.");
        }

        private static void AssertCatalogIsComplete(string assetPath)
        {
            ThemeCatalogSO catalog = AssetDatabase.LoadAssetAtPath<ThemeCatalogSO>(assetPath);
            Assert.IsNotNull(
                catalog,
                $"Theme catalog not found at {assetPath}. Run menu 'VELO/Phase 01/Generate Themes & Sandbox Scene' first.");

            Assert.IsNotNull(catalog.LightingProfile, $"{catalog.ThemeId} is missing a ThemeLightingProfileSO.");

            List<AssetId> missing = new List<AssetId>();
            List<AssetId> duplicates = new List<AssetId>();
            bool ok = catalog.ValidateCompleteness(missing, duplicates);

            Assert.IsTrue(
                ok,
                $"{catalog.ThemeId} incomplete. Missing: [{string.Join(", ", missing)}], Duplicates: [{string.Join(", ", duplicates)}]");
        }
    }
}
