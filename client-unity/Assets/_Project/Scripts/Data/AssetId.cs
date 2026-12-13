namespace Velo.Core.Data
{
    /// <summary>
    /// Logical identifiers for all visual assets. Business and procedural code
    /// MUST reference only AssetId and never concrete Unity prefabs/materials.
    /// </summary>
    public enum AssetId : int
    {
        // Roads
        Road_Asphalt = 0,
        Road_Cobblestone = 1,
        Road_Gravel = 2,
        Road_Bridge = 3,
        Road_Tunnel = 4,

        // Environment & Biomes
        Env_Tree_Pine = 5,
        Env_Tree_Oak = 6,
        Env_Rock_Alpine = 7,
        Env_Building_Rural = 8,
        Env_Building_Urban = 9,
        Env_Water_Surface = 10,
        Env_Guardrail = 11,
        Env_Spectator = 12,

        // Bikes & Avatars
        Bike_Frame_Aero = 13,
        Bike_Frame_Climber = 14,
        Bike_Wheel_Deep = 15,
        Bike_Wheel_Standard = 16,
        Avatar_Rider = 17,

        // Arches & 3D World UI
        Arch_Interval = 18,
        Arch_Sprint = 19,
        Arch_KOM = 20,
        Arch_StartFinish = 21
    }

    public static class AssetIdMetadata
    {
        public const int Count = 22;

        public static bool IsInstancedProp(AssetId id)
        {
            return id == AssetId.Env_Tree_Pine
                || id == AssetId.Env_Tree_Oak
                || id == AssetId.Env_Rock_Alpine
                || id == AssetId.Env_Building_Rural
                || id == AssetId.Env_Building_Urban
                || id == AssetId.Env_Guardrail
                || id == AssetId.Env_Spectator;
        }

        public static bool IsRoadMaterial(AssetId id)
        {
            return id == AssetId.Road_Asphalt
                || id == AssetId.Road_Cobblestone
                || id == AssetId.Road_Gravel
                || id == AssetId.Road_Bridge
                || id == AssetId.Road_Tunnel
                || id == AssetId.Env_Water_Surface;
        }
    }
}
