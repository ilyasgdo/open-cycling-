using System;
using System.Collections.Generic;

namespace Velo.Core.Data.Gamification
{
    public enum SegmentType : byte
    {
        Sprint = 0,
        KOM_QOM = 1,
        Lap = 2
    }

    public enum JerseyKind : ushort
    {
        None = 0,
        RoboPacerBeacon = 300,
        GreenSprint = 301,
        PolkaDotKom = 302,
        YellowLap = 303
    }

    public enum PowerCategory : byte
    {
        Open = 0,
        A = 1,
        B = 2,
        C = 3,
        D = 4
    }

    public enum EventMode : byte
    {
        Race = 0,
        TimeTrial = 1,
        GroupRubberband = 2
    }

    public enum GearSlot : byte
    {
        Frame = 0,
        Wheelset = 1,
        Helmet = 2,
        Jersey = 3
    }

    [Serializable]
    public struct SegmentDefinition
    {
        public uint Id;
        public uint RouteId;
        public string Name;
        public SegmentType Type;
        public double StartS;
        public double EndS;
        public bool ForwardDirection;

        public AssetId ArchAssetId
        {
            get
            {
                switch (Type)
                {
                    case SegmentType.Sprint: return AssetId.Arch_Sprint;
                    case SegmentType.KOM_QOM: return AssetId.Arch_KOM;
                    default: return AssetId.Arch_StartFinish;
                }
            }
        }

        public JerseyKind RewardJersey
        {
            get
            {
                switch (Type)
                {
                    case SegmentType.Sprint: return JerseyKind.GreenSprint;
                    case SegmentType.KOM_QOM: return JerseyKind.PolkaDotKom;
                    default: return JerseyKind.YellowLap;
                }
            }
        }
    }

    public struct SegmentEffortRecord
    {
        public uint RiderId;
        public uint SegmentId;
        public double ElapsedSeconds;
        public ushort AvgPowerWatts;
        public double CompletedAtSec;
    }

    public struct LiveSegmentTimingState
    {
        public bool IsActive;
        public uint SegmentId;
        public SegmentType Type;
        public double ElapsedSeconds;
        public double PersonalBestSeconds;
        public double LeaderSeconds;
        public double DeltaVsPersonalBestSec => PersonalBestSeconds > 0.0 ? ElapsedSeconds - PersonalBestSeconds : 0.0;
    }

    public struct EventScheduleEntry
    {
        public uint EventId;
        public string Title;
        public uint RouteId;
        public EventMode Mode;
        public double StartServerTimeSec;
        public bool EnforceCategories;
        public int StaggerIntervalSeconds;
    }

    public struct StartingPenState
    {
        public bool IsInPen;
        public bool IsReleased;
        public uint EventId;
        public PowerCategory AssignedCategory;
        public double CountdownSeconds;
        public bool IsDraftingDisabled;
        public bool IsRubberbandingActive;
    }

    public static class EventCategoryClassifier
    {
        public static PowerCategory Classify(float ftpWatts, float weightKg)
        {
            float wkg = weightKg > 1.0f ? ftpWatts / weightKg : 0.0f;
            if (wkg >= 4.0f) return PowerCategory.A;
            if (wkg >= 3.2f) return PowerCategory.B;
            if (wkg >= 2.5f) return PowerCategory.C;
            return PowerCategory.D;
        }

        public static PowerCategory EnforceCategory(PowerCategory requested, float ftpWatts, float weightKg, bool enforce)
        {
            if (!enforce)
            {
                return requested;
            }

            PowerCategory natural = Classify(ftpWatts, weightKg);
            // Lower numeric value = higher category (A=1 > B=2 > C=3 > D=4)
            if (requested == PowerCategory.Open || (byte)requested > (byte)natural)
            {
                return natural;
            }
            return requested;
        }
    }

    /// <summary>
    /// Tracks rider proximity to a RoboPacer (`[-10 m, +20 m]`) and computes progressive
    /// XP multiplier (`x1.0 -> x1.2 -> x1.5 -> x2.0 -> x2.5`) with a 10 s grace window.
    /// Zero GC allocations.
    /// </summary>
    public struct PacerBubbleState
    {
        public const double BehindLimitMeters = -10.0;
        public const double AheadLimitMeters = 20.0;
        public const double GraceDurationSeconds = 10.0;

        public double TimeInBubbleSec;
        public double TimeOutsideGraceSec;
        public bool IsInsideBubble;
        public float XpMultiplier;

        public float Update(double signedDeltaToPacerMeters, double dtSeconds)
        {
            double dt = dtSeconds > 0.0 ? dtSeconds : 0.0;
            bool inside = signedDeltaToPacerMeters >= BehindLimitMeters && signedDeltaToPacerMeters <= AheadLimitMeters;
            IsInsideBubble = inside;

            if (inside)
            {
                TimeOutsideGraceSec = 0.0;
                TimeInBubbleSec += dt;
            }
            else
            {
                TimeOutsideGraceSec += dt;
                if (TimeOutsideGraceSec > GraceDurationSeconds)
                {
                    TimeInBubbleSec = Math.Max(0.0, TimeInBubbleSec - dt * 4.0);
                }
            }

            if (TimeInBubbleSec >= 240.0) XpMultiplier = 2.5f;
            else if (TimeInBubbleSec >= 150.0) XpMultiplier = 2.0f;
            else if (TimeInBubbleSec >= 90.0) XpMultiplier = 1.5f;
            else if (TimeInBubbleSec >= 30.0) XpMultiplier = 1.2f;
            else XpMultiplier = 1.0f;

            return XpMultiplier;
        }
    }

    [Serializable]
    public sealed class GearItemDefinition
    {
        public string Id;
        public string Name;
        public GearSlot Slot;
        public AssetId VisualAssetId;
        public int RequiredLevel;
        public int CostCurrency;
        public float MassKg;
        public float CdAM2;
        public float CrrDelta;
        public bool IsTimeTrial;
    }

    [Serializable]
    public sealed class RiderProgressionData
    {
        public int SchemaVersion = 1;
        public int Level = 1;
        public double TotalXp = 0.0;
        public long VirtualCurrency = 0;
        public List<string> OwnedGearIds = new List<string>
        {
            "frame_climber_starter",
            "wheels_standard_alloy"
        };
        public string EquippedFrameId = "frame_climber_starter";
        public string EquippedWheelsetId = "wheels_standard_alloy";
        public string EquippedHelmetId = string.Empty;
        public string EquippedJerseyId = string.Empty;

        public static double XpRequiredForLevel(int level)
        {
            if (level <= 1) return 0.0;
            // Smooth quadratic progression curve: L2=1000, L3=2500, L5=7000, L10=27000
            double n = level - 1;
            return 1000.0 * n + 250.0 * n * (n - 1.0);
        }

        public bool RecalculateLevel()
        {
            int oldLevel = Level;
            int lvl = 1;
            while (lvl < 100 && TotalXp >= XpRequiredForLevel(lvl + 1))
            {
                lvl++;
            }
            Level = lvl;
            return Level > oldLevel;
        }

        public float NormalizedLevelProgress()
        {
            double cur = XpRequiredForLevel(Level);
            double nxt = XpRequiredForLevel(Level + 1);
            double span = Math.Max(1.0, nxt - cur);
            return (float)Math.Clamp((TotalXp - cur) / span, 0.0, 1.0);
        }
    }

    public static class BuiltInGearCatalog
    {
        public static GearItemDefinition[] CreateDefaultItems()
        {
            return new[]
            {
                new GearItemDefinition
                {
                    Id = "frame_climber_starter",
                    Name = "Velo Carbon Starter",
                    Slot = GearSlot.Frame,
                    VisualAssetId = AssetId.Bike_Frame_Climber,
                    RequiredLevel = 1,
                    CostCurrency = 0,
                    MassKg = 6.4f,
                    CdAM2 = 0.270f
                },
                new GearItemDefinition
                {
                    Id = "frame_climber_feather",
                    Name = "Velo Alpe Featherlight SL",
                    Slot = GearSlot.Frame,
                    VisualAssetId = AssetId.Bike_Frame_Climber,
                    RequiredLevel = 5,
                    CostCurrency = 45000,
                    MassKg = 4.9f,
                    CdAM2 = 0.275f
                },
                new GearItemDefinition
                {
                    Id = "frame_aero_blade",
                    Name = "Velo Aero Blade RS",
                    Slot = GearSlot.Frame,
                    VisualAssetId = AssetId.Bike_Frame_Aero,
                    RequiredLevel = 4,
                    CostCurrency = 42000,
                    MassKg = 6.8f,
                    CdAM2 = 0.228f
                },
                new GearItemDefinition
                {
                    Id = "frame_tt_chrono",
                    Name = "Velo Chrono TT Pro",
                    Slot = GearSlot.Frame,
                    VisualAssetId = AssetId.Bike_Frame_Aero,
                    RequiredLevel = 8,
                    CostCurrency = 75000,
                    MassKg = 7.1f,
                    CdAM2 = 0.198f,
                    IsTimeTrial = true
                },
                new GearItemDefinition
                {
                    Id = "frame_gravel_explorer",
                    Name = "Velo Terra Gravel",
                    Slot = GearSlot.Frame,
                    VisualAssetId = AssetId.Bike_Frame_Climber,
                    RequiredLevel = 3,
                    CostCurrency = 30000,
                    MassKg = 7.4f,
                    CdAM2 = 0.295f,
                    CrrDelta = -0.0012f
                },
                new GearItemDefinition
                {
                    Id = "wheels_standard_alloy",
                    Name = "Alloy Training 30mm",
                    Slot = GearSlot.Wheelset,
                    VisualAssetId = AssetId.Bike_Wheel_Standard,
                    RequiredLevel = 1,
                    CostCurrency = 0,
                    MassKg = 1.85f,
                    CdAM2 = 0.055f
                },
                new GearItemDefinition
                {
                    Id = "wheels_lightweight_climb",
                    Name = "Summit Carbon 28mm",
                    Slot = GearSlot.Wheelset,
                    VisualAssetId = AssetId.Bike_Wheel_Standard,
                    RequiredLevel = 5,
                    CostCurrency = 35000,
                    MassKg = 1.15f,
                    CdAM2 = 0.052f
                },
                new GearItemDefinition
                {
                    Id = "wheels_deep_aero80",
                    Name = "Vortex Aero 80mm Carbon",
                    Slot = GearSlot.Wheelset,
                    VisualAssetId = AssetId.Bike_Wheel_Deep,
                    RequiredLevel = 4,
                    CostCurrency = 38000,
                    MassKg = 1.75f,
                    CdAM2 = 0.032f
                },
                new GearItemDefinition
                {
                    Id = "helmet_aero_pro",
                    Name = "Aero Shell Helmet",
                    Slot = GearSlot.Helmet,
                    VisualAssetId = AssetId.Avatar_Rider,
                    RequiredLevel = 2,
                    CostCurrency = 12000,
                    MassKg = 0.25f,
                    CdAM2 = -0.008f
                },
                new GearItemDefinition
                {
                    Id = "kit_velo_pro",
                    Name = "VELO Factory Skinsuit",
                    Slot = GearSlot.Jersey,
                    VisualAssetId = AssetId.Avatar_Rider,
                    RequiredLevel = 2,
                    CostCurrency = 10000,
                    MassKg = 0.0f,
                    CdAM2 = -0.005f
                }
            };
        }
    }
}
