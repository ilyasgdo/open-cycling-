using System;
using Unity.Mathematics;
using Velo.Core.Data;
using Velo.Core.Data.Gamification;

namespace Velo.Core.Simulation.Gamification
{
    /// <summary>
    /// Manages XP/Level progression, effort-driven Virtual Currency, Virtual Garage purchases/equipping
    /// (with real physics impact on mass & CdA + visual AssetId bindings), and Starting Pen state.
    /// Ride-time XP/currency updates are strictly 0 B GC Alloc.
    /// </summary>
    public sealed class ProgressionAndGarageService
    {
        public const double XpPerKilometer = 20.0;
        public const double XpPer10mElevationGain = 2.0;
        public const double CurrencyPerKilojoule = 12.0;

        private readonly GearItemDefinition[] _catalog;
        private readonly RiderProgressionData _progression;
        private PacerBubbleState _pacerBubble;
        private double _fractionalCurrency;
        private StartingPenState _startingPen;

        public RiderProgressionData Progression => _progression;
        public PacerBubbleState PacerBubble => _pacerBubble;
        public StartingPenState StartingPen => _startingPen;
        public int CatalogCount => _catalog.Length;
        public bool LeveledUpLastTick { get; private set; }

        public ProgressionAndGarageService(RiderProgressionData progression = null, GearItemDefinition[] catalog = null)
        {
            _progression = progression ?? new RiderProgressionData();
            _catalog = catalog ?? BuiltInGearCatalog.CreateDefaultItems();
            _pacerBubble = new PacerBubbleState { XpMultiplier = 1.0f };
        }

        public GearItemDefinition GetCatalogItem(int index) => _catalog[index];

        public GearItemDefinition FindGearById(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            for (int i = 0; i < _catalog.Length; i++)
            {
                if (string.Equals(_catalog[i].Id, id, StringComparison.Ordinal))
                {
                    return _catalog[i];
                }
            }
            return null;
        }

        public bool OwnsGear(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            for (int i = 0; i < _progression.OwnedGearIds.Count; i++)
            {
                if (string.Equals(_progression.OwnedGearIds[i], id, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Zero-GC per-frame/per-tick accumulator for ride distance, elevation gain, effort kJ,
        /// and optional RoboPacer XP multiplier bubble.
        /// </summary>
        public void RecordRideSlice(
            double deltaDistanceMeters,
            double deltaElevationGainMeters,
            double powerWatts,
            double dtSeconds,
            bool hasNearbyPacer,
            double signedDeltaToPacerMeters)
        {
            LeveledUpLastTick = false;
            if (dtSeconds <= 0.0)
            {
                return;
            }

            float multiplier = hasNearbyPacer
                ? _pacerBubble.Update(signedDeltaToPacerMeters, dtSeconds)
                : 1.0f;

            double km = math.max(0.0, deltaDistanceMeters) * 0.001;
            double climbUnits = math.max(0.0, deltaElevationGainMeters) * 0.1;
            double xpGain = (km * XpPerKilometer + climbUnits * XpPer10mElevationGain) * multiplier;
            _progression.TotalXp += xpGain;
            LeveledUpLastTick = _progression.RecalculateLevel();

            // Effort-driven virtual currency: proportional to real kJ + climbing bonus + pacer multiplier
            double kj = math.max(0.0, powerWatts) * dtSeconds * 0.001;
            double climbCurrencyBonus = math.max(0.0, deltaElevationGainMeters) * 1.5;
            _fractionalCurrency += (kj * CurrencyPerKilojoule + climbCurrencyBonus) * multiplier;
            if (_fractionalCurrency >= 1.0)
            {
                long whole = (long)math.floor(_fractionalCurrency);
                _progression.VirtualCurrency += whole;
                _fractionalCurrency -= whole;
            }
        }

        public void AwardWorkoutCompletionBonus(double workoutTss)
        {
            double bonusXp = math.clamp(workoutTss * 4.0, 50.0, 600.0);
            _progression.TotalXp += bonusXp;
            LeveledUpLastTick = _progression.RecalculateLevel();
        }

        public bool TryPurchaseGear(string gearId)
        {
            GearItemDefinition item = FindGearById(gearId);
            if (item == null || OwnsGear(gearId))
            {
                return false;
            }

            if (_progression.Level < item.RequiredLevel || _progression.VirtualCurrency < item.CostCurrency)
            {
                return false;
            }

            _progression.VirtualCurrency -= item.CostCurrency;
            _progression.OwnedGearIds.Add(item.Id);
            return true;
        }

        public bool TryEquipGear(string gearId)
        {
            GearItemDefinition item = FindGearById(gearId);
            if (item == null || !OwnsGear(gearId))
            {
                return false;
            }

            switch (item.Slot)
            {
                case GearSlot.Frame:
                    _progression.EquippedFrameId = item.Id;
                    break;
                case GearSlot.Wheelset:
                    _progression.EquippedWheelsetId = item.Id;
                    break;
                case GearSlot.Helmet:
                    _progression.EquippedHelmetId = item.Id;
                    break;
                case GearSlot.Jersey:
                    _progression.EquippedJerseyId = item.Id;
                    break;
            }
            return true;
        }

        /// <summary>
        /// Builds combined `EquippedGearStats` (visual AssetIds + physical mass/CdA) for `CyclistPhysicsSolver`.
        /// </summary>
        public EquippedGearStats BuildEquippedGearStats(out bool isTimeTrialBike)
        {
            GearItemDefinition frame = FindGearById(_progression.EquippedFrameId) ?? _catalog[0];
            GearItemDefinition wheels = FindGearById(_progression.EquippedWheelsetId) ?? FindGearById("wheels_standard_alloy");
            GearItemDefinition helmet = FindGearById(_progression.EquippedHelmetId);
            GearItemDefinition jersey = FindGearById(_progression.EquippedJerseyId);

            float frameMass = frame != null ? frame.MassKg : 6.4f;
            float wheelMass = wheels != null ? wheels.MassKg : 1.85f;
            float helmetMass = helmet != null ? helmet.MassKg : 0.0f;

            float combinedCdA = (frame != null ? frame.CdAM2 : 0.270f)
                + (wheels != null ? wheels.CdAM2 : 0.055f)
                + (helmet != null ? helmet.CdAM2 : 0.0f)
                + (jersey != null ? jersey.CdAM2 : 0.0f);

            isTimeTrialBike = frame != null && frame.IsTimeTrial;

            return new EquippedGearStats
            {
                FrameId = frame != null ? frame.Id : "frame_climber_starter",
                WheelsetId = wheels != null ? wheels.Id : "wheels_standard_alloy",
                FrameAssetId = frame != null ? frame.VisualAssetId : AssetId.Bike_Frame_Climber,
                WheelAssetId = wheels != null ? wheels.VisualAssetId : AssetId.Bike_Wheel_Standard,
                FrameMassKg = frameMass + helmetMass,
                WheelsetMassKg = wheelMass,
                CombinedCdA = math.max(0.18f, combinedCdA)
            };
        }

        public void EnterStartingPen(in EventScheduleEntry entry, float riderFtp, float riderWeightKg, double currentServerTimeSec, int staggerIndex = 0)
        {
            PowerCategory assigned = EventCategoryClassifier.EnforceCategory(
                PowerCategory.Open,
                riderFtp,
                riderWeightKg,
                entry.EnforceCategories);

            double releaseTime = entry.Mode == EventMode.TimeTrial
                ? entry.StartServerTimeSec + staggerIndex * math.max(15, entry.StaggerIntervalSeconds)
                : entry.StartServerTimeSec;

            double remaining = math.max(0.0, releaseTime - currentServerTimeSec);
            _startingPen = new StartingPenState
            {
                IsInPen = remaining > 0.0,
                IsReleased = remaining <= 0.0,
                EventId = entry.EventId,
                AssignedCategory = assigned,
                CountdownSeconds = remaining,
                IsDraftingDisabled = entry.Mode == EventMode.TimeTrial,
                IsRubberbandingActive = entry.Mode == EventMode.GroupRubberband
            };
        }

        /// <summary>
        /// Updates starting pen countdown. While held in pen, virtual speed is locked to 0
        /// (rider can warm up freely on trainer) until simultaneous server release.
        /// Guaranteed 0 B GC Alloc.
        /// </summary>
        public void UpdateStartingPen(double dtSeconds)
        {
            if (!_startingPen.IsInPen)
            {
                return;
            }

            _startingPen.CountdownSeconds = math.max(0.0, _startingPen.CountdownSeconds - math.max(0.0, dtSeconds));
            if (_startingPen.CountdownSeconds <= 0.0)
            {
                _startingPen.IsInPen = false;
                _startingPen.IsReleased = true;
            }
        }
    }
}
