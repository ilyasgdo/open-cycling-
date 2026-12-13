using System;
using Unity.Mathematics;
using UnityEngine;

namespace Velo.Presentation.Gamification
{
    public enum CyclingPowerUpKind : byte
    {
        None = 0,
        AeroHelmet = 1,
        FeatherClimb = 2,
        DraftTruck = 3,
        SprintSurge = 4
    }

    /// <summary>
    /// AAA Cycling Game Mechanics Controller (strictly 0 B GC Alloc during riding):
    /// - Tactical Power-Ups (Aero Helmet, Feather Climb, Draft Truck, Sprint Surge) earned every 1.5 km
    ///   or when crossing Sprint / KOM arches, activated via SPACE or the in-ride HUD pill.
    /// - Live Drops currency (`💧`) earned continuously from Watts, gradient bonus, and drafting.
    /// - Live Peloton Race Position (`POS X / N`) and toast alerts (zero-GC pre-allocated strings).
    /// </summary>
    public sealed class CyclingPowerUpSystem
    {
        private const double DistanceBetweenGrantsMeters = 1500.0;

        private CyclingPowerUpKind _heldPowerUp = CyclingPowerUpKind.AeroHelmet;
        private CyclingPowerUpKind _activePowerUp = CyclingPowerUpKind.None;
        private float _activeDurationSeconds;
        private float _activeRemainingSeconds;

        private double _nextGrantDistanceMeters = DistanceBetweenGrantsMeters;
        private int _grantCounter = 1;

        private double _dropsAccumulator;
        private int _lastDropsMilestone = 500;

        private string _toastText = string.Empty;
        private float _toastTimerSeconds;

        public CyclingPowerUpKind HeldPowerUp => _heldPowerUp;
        public CyclingPowerUpKind ActivePowerUp => _activePowerUp;
        public float ActiveRemainingSeconds => _activeRemainingSeconds;
        public float ActiveProgress01 => _activeDurationSeconds > 0.01f
            ? math.clamp(_activeRemainingSeconds / _activeDurationSeconds, 0f, 1f)
            : 0f;
        public int TotalDrops => (int)_dropsAccumulator;
        public string ActiveToastText => _toastTimerSeconds > 0f ? _toastText : string.Empty;
        public bool HasActiveToast => _toastTimerSeconds > 0f && !string.IsNullOrEmpty(_toastText);

        /// <summary>Extra aerodynamic / climb / sprint virtual watts bonus applied when a power-up is active.</summary>
        public float ActiveBonusWatts { get; private set; }

        /// <summary>Multiplier on peloton draft savings (1.0 normal, 1.5 with Draft Truck).</summary>
        public float ActiveDraftMultiplier { get; private set; } = 1.0f;

        /// <summary>Effective aerodynamic CdA scale (1.0 normal, 0.80 with Aero Helmet).</summary>
        public float ActiveAeroCdaMultiplier { get; private set; } = 1.0f;

        /// <summary>Effective climber mass scale (1.0 normal, 0.90 with Feather).</summary>
        public float ActiveMassMultiplier { get; private set; } = 1.0f;

        public void ResetForNewRide(int initialDrops = 0)
        {
            _heldPowerUp = CyclingPowerUpKind.AeroHelmet;
            _activePowerUp = CyclingPowerUpKind.None;
            _activeDurationSeconds = 0f;
            _activeRemainingSeconds = 0f;
            _nextGrantDistanceMeters = DistanceBetweenGrantsMeters;
            _grantCounter = 1;
            _dropsAccumulator = Math.Max(0, initialDrops);
            _lastDropsMilestone = ((int)_dropsAccumulator / 500 + 1) * 500;
            _toastText = string.Empty;
            _toastTimerSeconds = 0f;
            RecomputeModifiers(0f);
        }

        public void TickZeroGc(double rideDistanceMeters, float watts, float grade, float draftSavingPct, float dt)
        {
            if (dt <= 0f) return;

            // 1. Earn Drops continuously from effort, climb gradient multiplier, and peloton slipstream
            if (watts > 15f)
            {
                float climbMult = 1.0f + math.max(0f, grade) * 8.5f;
                float draftMult = draftSavingPct > 0.08f ? 1.15f : 1.0f;
                _dropsAccumulator += watts * climbMult * draftMult * dt * 0.14f;

                if ((int)_dropsAccumulator >= _lastDropsMilestone)
                {
                    _lastDropsMilestone += 500;
                    ShowToast("💧 +500 DROPS GAGNÉS · BONUS EFFORT !", 2.8f);
                }
            }

            // 2. Grant a new tactical power-up every 1.5 km if slot is empty
            if (rideDistanceMeters >= _nextGrantDistanceMeters)
            {
                _nextGrantDistanceMeters = rideDistanceMeters + DistanceBetweenGrantsMeters;
                if (_heldPowerUp == CyclingPowerUpKind.None)
                {
                    GrantNextPowerUp(grade);
                }
            }

            // 3. Countdown active power-up
            if (_activePowerUp != CyclingPowerUpKind.None)
            {
                _activeRemainingSeconds -= dt;
                if (_activeRemainingSeconds <= 0f)
                {
                    _activePowerUp = CyclingPowerUpKind.None;
                    _activeRemainingSeconds = 0f;
                    _activeDurationSeconds = 0f;
                }
            }

            if (_toastTimerSeconds > 0f)
            {
                _toastTimerSeconds = math.max(0f, _toastTimerSeconds - dt);
            }

            RecomputeModifiers(grade);
        }

        public void NotifyArchCrossed(float currentGrade)
        {
            _dropsAccumulator += 120.0;
            if (_heldPowerUp == CyclingPowerUpKind.None)
            {
                GrantNextPowerUp(currentGrade);
            }
            else
            {
                ShowToast("🏁 ARCHE FRANCHIE · +120 DROPS !", 2.6f);
            }
        }

        public bool TryActivate()
        {
            if (_heldPowerUp == CyclingPowerUpKind.None) return false;

            _activePowerUp = _heldPowerUp;
            _heldPowerUp = CyclingPowerUpKind.None;

            switch (_activePowerUp)
            {
                case CyclingPowerUpKind.AeroHelmet:
                    _activeDurationSeconds = 15f;
                    ShowToast("⚡ CASQUE AÉRO ACTIVÉ (-20% DRAG · 15s)", 3.2f);
                    break;
                case CyclingPowerUpKind.FeatherClimb:
                    _activeDurationSeconds = 15f;
                    ShowToast("🪶 PLUME GRIMPEUR ACTIVÉE (-10% POIDS · 15s)", 3.2f);
                    break;
                case CyclingPowerUpKind.DraftTruck:
                    _activeDurationSeconds = 20f;
                    ShowToast("🚚 ASPIRATION PRO ACTIVÉE (+50% DRAFT · 20s)", 3.2f);
                    break;
                case CyclingPowerUpKind.SprintSurge:
                    _activeDurationSeconds = 10f;
                    ShowToast("🔥 SPRINT TURBO ACTIVÉ (+55W · 10s)", 3.2f);
                    break;
            }

            _activeRemainingSeconds = _activeDurationSeconds;
            RecomputeModifiers(0.04f);
            return true;
        }

        public string GetHudActionLabel()
        {
            if (_activePowerUp != CyclingPowerUpKind.None)
            {
                switch (_activePowerUp)
                {
                    case CyclingPowerUpKind.AeroHelmet: return "⚡ AÉRO ACTIF";
                    case CyclingPowerUpKind.FeatherClimb: return "🪶 PLUME ACTIVE";
                    case CyclingPowerUpKind.DraftTruck: return "🚚 DRAFT ACTIF";
                    case CyclingPowerUpKind.SprintSurge: return "🔥 SPRINT ACTIF";
                }
            }

            switch (_heldPowerUp)
            {
                case CyclingPowerUpKind.AeroHelmet: return "⚡ AÉRO (ESPACE)";
                case CyclingPowerUpKind.FeatherClimb: return "🪶 PLUME (ESPACE)";
                case CyclingPowerUpKind.DraftTruck: return "🚚 DRAFT (ESPACE)";
                case CyclingPowerUpKind.SprintSurge: return "🔥 SPRINT (ESPACE)";
                default: return "⚡ BONUS 1.5 KM";
            }
        }

        public void ShowToast(string message, float durationSeconds = 3.0f)
        {
            if (string.IsNullOrEmpty(message)) return;
            _toastText = message;
            _toastTimerSeconds = durationSeconds;
        }

        /// <summary>
        /// Computes live peloton race rank (1 = leader) and total active riders with strictly 0 B GC Alloc.
        /// </summary>
        public static void ComputeLiveRaceStanding(
            double localS,
            uint localRiderId,
            Unity.Collections.NativeArray<Velo.Core.Data.RiderSimState>.ReadOnly riders,
            int activeCount,
            out int rank,
            out int totalRiders,
            out double gapToLeaderMeters)
        {
            totalRiders = activeCount > 0 ? activeCount : 1;
            int ahead = 0;
            double maxS = localS;
            for (int i = 0; i < activeCount; i++)
            {
                Velo.Core.Data.RiderSimState r = riders[i];
                if (r.S > maxS) maxS = r.S;
                if (r.RiderId != localRiderId && r.S > localS + 0.2)
                {
                    ahead++;
                }
            }
            rank = ahead + 1;
            gapToLeaderMeters = Math.Max(0.0, maxS - localS);
        }

        private void GrantNextPowerUp(float currentGrade)
        {
            // Smart context-aware selection: Feather on steep climbs, else rotate
            if (currentGrade >= 0.045f)
            {
                _heldPowerUp = CyclingPowerUpKind.FeatherClimb;
            }
            else
            {
                int idx = (_grantCounter++ % 4) + 1;
                _heldPowerUp = (CyclingPowerUpKind)idx;
            }

            switch (_heldPowerUp)
            {
                case CyclingPowerUpKind.AeroHelmet:
                    ShowToast("🎁 BONUS PRÊT : CASQUE AÉRO [ESPACE]", 3.0f);
                    break;
                case CyclingPowerUpKind.FeatherClimb:
                    ShowToast("🎁 BONUS PRÊT : PLUME GRIMPEUR [ESPACE]", 3.0f);
                    break;
                case CyclingPowerUpKind.DraftTruck:
                    ShowToast("🎁 BONUS PRÊT : ASPIRATION PRO [ESPACE]", 3.0f);
                    break;
                case CyclingPowerUpKind.SprintSurge:
                    ShowToast("🎁 BONUS PRÊT : SPRINT TURBO [ESPACE]", 3.0f);
                    break;
            }
        }

        private void RecomputeModifiers(float grade)
        {
            ActiveBonusWatts = 0f;
            ActiveDraftMultiplier = 1.0f;
            ActiveAeroCdaMultiplier = 1.0f;
            ActiveMassMultiplier = 1.0f;

            switch (_activePowerUp)
            {
                case CyclingPowerUpKind.AeroHelmet:
                    ActiveAeroCdaMultiplier = 0.80f;
                    ActiveBonusWatts = 30f;
                    break;
                case CyclingPowerUpKind.FeatherClimb:
                    ActiveMassMultiplier = 0.90f;
                    ActiveBonusWatts = grade > 0.015f ? 32f : 16f;
                    break;
                case CyclingPowerUpKind.DraftTruck:
                    ActiveDraftMultiplier = 1.50f;
                    ActiveBonusWatts = 14f;
                    break;
                case CyclingPowerUpKind.SprintSurge:
                    ActiveBonusWatts = 55f;
                    break;
            }
        }
    }
}
