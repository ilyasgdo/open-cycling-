using System;

namespace Velo.Core.Data
{
    public enum PowerZone : byte
    {
        Z1_ActiveRecovery = 1,
        Z2_Endurance = 2,
        Z3_Tempo = 3,
        Z4_LactateThreshold = 4,
        Z5_VO2Max = 5,
        Z6_AnaerobicCapacity = 6,
        Z7_Neuromuscular = 7
    }

    public enum HeartRateZone : byte
    {
        Z1_Recovery = 1,
        Z2_Aerobic = 2,
        Z3_Tempo = 3,
        Z4_Threshold = 4,
        Z5_Maximum = 5
    }

    public enum UnitSystem : byte
    {
        Metric = 0,
        Imperial = 1
    }

    public enum PowerSmoothingMode : byte
    {
        Instant1s = 1,
        ThreeSeconds = 3,
        TenSeconds = 10
    }

    /// <summary>
    /// Cyclist physiological profile persisted locally as versioned JSON (`velo_profile.json`).
    /// Drives 60 Hz physics (weight, height-scaled CdA), trainer difficulty (Geoid VE200),
    /// Coggan power zones (Z1-Z7), heart rate zones (Z1-Z5), race category (A-D), and All-Time MMP PRs.
    /// </summary>
    [Serializable]
    public sealed class CyclistProfileData
    {
        public int SchemaVersion = 2;
        public string DisplayName = "Ilyas";
        public string CountryCode = "FR";
        public string JerseyColorHex = "#FC6619";
        public float WeightKg = 74.0f;
        public float HeightCm = 178.0f;
        public float FtpWatts = 260.0f;
        public int MaxHeartRateBpm = 188;
        public int RestingHeartRateBpm = 52;
        public float TrainerDifficulty = 1.0f; // 0.0 to 1.0 (default 100%)
        public UnitSystem Units = UnitSystem.Metric;
        public PowerSmoothingMode PowerSmoothing = PowerSmoothingMode.ThreeSeconds;

        // Persistent All-Time Mean Maximal Power (Power Curve PRs)
        public float Best5sWatts;
        public float Best15sWatts;
        public float Best1mWatts;
        public float Best5mWatts;
        public float Best20mWatts;
        public float Best60mWatts;

        public void ClampToValidRanges()
        {
            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                DisplayName = "Rider";
            }
            else if (DisplayName.Length > 28)
            {
                DisplayName = DisplayName.Substring(0, 28);
            }

            CountryCode = GetNormalizedCountryCode();
            if (string.IsNullOrWhiteSpace(JerseyColorHex))
            {
                JerseyColorHex = "#FC6619";
            }

            WeightKg = Math.Clamp(WeightKg, 35.0f, 160.0f);
            HeightCm = Math.Clamp(HeightCm, 130.0f, 220.0f);
            FtpWatts = Math.Clamp(FtpWatts, 60.0f, 600.0f);
            MaxHeartRateBpm = Math.Clamp(MaxHeartRateBpm, 120, 225);
            RestingHeartRateBpm = Math.Clamp(RestingHeartRateBpm, 30, MaxHeartRateBpm - 20);
            TrainerDifficulty = Math.Clamp(TrainerDifficulty, 0.0f, 1.0f);

            if (PowerSmoothing != PowerSmoothingMode.Instant1s
                && PowerSmoothing != PowerSmoothingMode.ThreeSeconds
                && PowerSmoothing != PowerSmoothingMode.TenSeconds)
            {
                PowerSmoothing = PowerSmoothingMode.ThreeSeconds;
            }

            Best5sWatts = Math.Max(0.0f, Best5sWatts);
            Best15sWatts = Math.Max(0.0f, Best15sWatts);
            Best1mWatts = Math.Max(0.0f, Best1mWatts);
            Best5mWatts = Math.Max(0.0f, Best5mWatts);
            Best20mWatts = Math.Max(0.0f, Best20mWatts);
            Best60mWatts = Math.Max(0.0f, Best60mWatts);
        }

        public string GetNormalizedCountryCode()
        {
            if (string.IsNullOrWhiteSpace(CountryCode))
            {
                return "FR";
            }

            string trimmed = CountryCode.Trim().ToUpperInvariant();
            if (trimmed.Length < 2)
            {
                return "FR";
            }

            char c0 = (trimmed[0] >= 'A' && trimmed[0] <= 'Z') ? trimmed[0] : 'F';
            char c1 = (trimmed[1] >= 'A' && trimmed[1] <= 'Z') ? trimmed[1] : 'R';
            return new string(new[] { c0, c1 });
        }

        public void GetCountryCodeBytes(out byte c0, out byte c1)
        {
            string code = GetNormalizedCountryCode();
            c0 = (byte)code[0];
            c1 = (byte)code[1];
        }

        public float ComputeWattsPerKg(float powerWatts)
        {
            return WeightKg > 1.0f ? powerWatts / WeightKg : 0.0f;
        }

        public float FtpWattsPerKg => ComputeWattsPerKg(FtpWatts);

        public string GetRaceCategoryLabel()
        {
            float wkg = FtpWattsPerKg;
            if (wkg >= 4.0f) return "A";
            if (wkg >= 3.2f) return "B";
            if (wkg >= 2.5f) return "C";
            return "D";
        }

        public float EstimateHeightCdAFactor()
        {
            return Math.Clamp(1.0f + (HeightCm - 178.0f) * 0.0025f, 0.88f, 1.15f);
        }

        public float EstimateEffectiveCdA(float baseCombinedCdA = 0.32f)
        {
            return Math.Max(0.18f, baseCombinedCdA * EstimateHeightCdAFactor());
        }

        public PowerZone GetPowerZone(float powerWatts)
        {
            if (FtpWatts <= 1.0f) return PowerZone.Z1_ActiveRecovery;
            float ratio = powerWatts / FtpWatts;
            if (ratio < 0.55f) return PowerZone.Z1_ActiveRecovery;
            if (ratio < 0.75f) return PowerZone.Z2_Endurance;
            if (ratio < 0.90f) return PowerZone.Z3_Tempo;
            if (ratio < 1.05f) return PowerZone.Z4_LactateThreshold;
            if (ratio < 1.20f) return PowerZone.Z5_VO2Max;
            if (ratio < 1.50f) return PowerZone.Z6_AnaerobicCapacity;
            return PowerZone.Z7_Neuromuscular;
        }

        public HeartRateZone GetHeartRateZone(float heartRateBpm)
        {
            if (MaxHeartRateBpm <= 0) return HeartRateZone.Z1_Recovery;
            float ratio = heartRateBpm / MaxHeartRateBpm;
            if (ratio < 0.60f) return HeartRateZone.Z1_Recovery;
            if (ratio < 0.70f) return HeartRateZone.Z2_Aerobic;
            if (ratio < 0.80f) return HeartRateZone.Z3_Tempo;
            if (ratio < 0.90f) return HeartRateZone.Z4_Threshold;
            return HeartRateZone.Z5_Maximum;
        }

        public float ConvertSpeedForDisplay(float speedKmh)
        {
            return Units == UnitSystem.Imperial ? speedKmh * 0.621371f : speedKmh;
        }

        public float ConvertDistanceForDisplay(float distanceKm)
        {
            return Units == UnitSystem.Imperial ? distanceKm * 0.621371f : distanceKm;
        }

        public float ConvertElevationForDisplay(float meters)
        {
            return Units == UnitSystem.Imperial ? meters * 3.28084f : meters;
        }

        public string SpeedUnitLabel => Units == UnitSystem.Imperial ? "mph" : "km/h";
        public string DistanceUnitLabel => Units == UnitSystem.Imperial ? "mi" : "km";
        public string ElevationUnitLabel => Units == UnitSystem.Imperial ? "ft" : "m";

        public CyclistProfileData Clone()
        {
            return (CyclistProfileData)MemberwiseClone();
        }
    }

    /// <summary>
    /// Virtual bike frame + wheelset stats equipped in the garage, directly feeding physics.
    /// </summary>
    [Serializable]
    public sealed class EquippedGearStats
    {
        public string FrameId = "frame_standard_road";
        public string WheelsetId = "wheels_standard_alloy";
        public AssetId FrameAssetId = AssetId.Bike_Frame_Climber;
        public AssetId WheelAssetId = AssetId.Bike_Wheel_Standard;
        public float FrameMassKg = 6.2f;
        public float WheelsetMassKg = 1.8f;
        public float CombinedCdA = 0.32f;

        public float TotalBikeMassKg => Math.Max(4.0f, FrameMassKg + WheelsetMassKg);

        public RiderPhysicsParams ToRiderPhysicsParams(CyclistProfileData profile, float preferredLaneD = 1.2f, bool isTimeTrial = false)
        {
            float riderWeight = profile != null ? Math.Clamp(profile.WeightKg, 35.0f, 160.0f) : 75.0f;
            float effectiveCdA = profile != null
                ? profile.EstimateEffectiveCdA(CombinedCdA)
                : Math.Max(0.18f, CombinedCdA);

            return new RiderPhysicsParams
            {
                RiderMassKg = riderWeight,
                BikeMassKg = TotalBikeMassKg,
                BaseCdA = effectiveCdA,
                PreferredLaneD = preferredLaneD,
                IsTimeTrial = isTimeTrial ? (byte)1 : (byte)0
            };
        }
    }
}
