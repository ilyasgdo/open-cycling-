# Phase 05 — Entraînement (Workouts), Planification, HUD Télémétrique & Export (.fit / Strava)

> **Référence SPEC** : Section 5  
> **Jalon associé** : M4 (Workout & Export)  
> **Prérequis** : Phases 02, 03 et 04 `✅ Validé` (noyau MVP)

---

## 1. Objectif de la phase

Fournir un écosystème d'entraînement complet et professionnel : lecture/édition de séances structurées (`.zwo`, `.mrc`, `.erg`), pilotage automatique en mode **ERG** avec biais en direct **±10 %** et **arches lumineuses 3D**, calendrier et métriques de charge (**TSS, IF, CTL/ATL/TSB**), **HUD télémétrique Zero-GC** complet, export binaire **Garmin `.fit`** rigoureux et synchronisation **Strava OAuth**.

---

## 2. Livrables attendus

1. Modèle de données Workout + parseurs/exporteurs natifs **`.zwo`** (MVP), **`.mrc`** et **`.erg`** (V1).
2. Moteur d'exécution de séance (ERG auto, biais FTP ±10 %, FreeRide en SIM, étoiles de réussite, tests FTP Rampe & 20 min, arches lumineuses 3D sur la spline).
3. Créateur visuel d'entraînements et calendrier multi-semaines avec calcul NP / IF / TSS / courbe de forme (V1).
4. HUD télémétrique temps réel **100 % Zero-GC** (puissance 1s/3s, W/kg, cadence, FC par zone, vitesse, distance, $D^+$, profil altimétrique dynamique, liste coureurs proches).
5. Enregistreur de session 1 Hz + export binaire **`.fit`** complet (Garmin FIT SDK) + synchronisation **OAuth 2.0 Strava** (V1).

---

## 3. Tâches détaillées à réaliser

### 3.1 Modèle de Séance & Parseurs `.zwo` / `.mrc` / `.erg` `[MVP]` / `[V1]`
- [x] `[MVP]` Créer `WorkoutDefinition` / `WorkoutBlock` (`Warmup`, `Cooldown`, `SteadyState`, `Ramp`, `FreeRide`, cible cadence, `TextEvent`, estimation IF/TSS) + séance de référence `shared/workouts/01_threshold_intervals.zwo`.
- [x] `[MVP]` Implémenter `ZwoParser` (parseur & sérialiseur XML Zwift complet incluant `IntervalsT` et `textevent`).
- [x] `[V1]` Implémenter `MrcErgParser` (parseur & sérialiseur `.mrc` % FTP et `.erg` watts absolus).

### 3.2 Moteur d'Exécution Workout, Mode ERG & Arches 3D `[MVP]` / `[V1]`
- [x] `[MVP]` Implémenter `WorkoutRunner` (dans `Velo.Core.Simulation`, **Zero-GC** prouvé) : bascule auto ERG ↔ SIM (`FreeRide`), biais FTP **±10 %** (pas 1 %), Pause/Reprise/Skip, étoiles de réussite par bloc, messages texte actifs.
- [x] `[MVP]` Implémenter `WorkoutArchRenderer` (dans `Velo.Presentation`, **Zero-GC** via `MaterialPropertyBlock`) : arche 3D `AssetId.Arch_Interval` via `IAssetCatalog` positionnée dynamiquement à $s_{\text{rider}} + v_{\text{avg}} \cdot t_{\text{remaining}}$ et colorée par zone de puissance.
- [x] `[V1]` Implémenter `FtpTestFactory` : **Test Rampe** (`0.75 × P_max_1min`) et **Test 20 min** (`0.95 × P_avg_20min`).

### 3.3 Éditeur Visuel, Calendrier & Suivi de Charge `[V1]`
- [x] `[V1]` Implémenter `WorkoutEditorModel` (ajout, redimensionnement, réordonnancement, suppression de blocs, aperçu TSS/IF et export `.zwo`/`.mrc`).
- [x] `[V1]` Implémenter `TrainingMetricsCalculator` (NP 30 s puissance 4, IF, TSS, kJ, courbe de forme CTL 42 j / ATL 7 j / TSB) et `TrainingCalendarData`.

### 3.4 HUD Télémétrique Temps Réel (Zero-GC) `[MVP]`
- [x] Implémenter `TelemetryHudController` (dans `Velo.Presentation/Hud/`, **100 % Zero-GC** via `ZeroGcTextFormatter` + buffers préalloués) :
  - Puissance instantanée et moyennée **3 s** (`float[180]`), W/kg, zone couleur Coggan Z1–Z7, cadence, FC + zone couleur Z1–Z5, vitesse, distance, $D^+$, pente, chrono `MM:SS`, bandeau Workout.
  - **Profil altimétrique dynamique 3 km** (`float[64]` préalloué échantillonné sur `RoadSpline3D`).
  - **Liste des 15 coureurs proches (Nearby Riders)** triés par proximité $s$ avec écart en secondes et W/kg (`0 B GC Alloc` prouvé sur 100 coureurs).

### 3.5 Enregistrement Session, Export `.fit` & Synchronisation Strava `[MVP]` / `[V1]`
- [x] `[MVP]` Implémenter `ActivityRecorder` : buffer pré-dimensionné `7200` (2 h à 1 Hz), tours automatiques `ActivityLap`, sauvegarde de secours (**crash recovery**) toutes les 60 s + `TryRecoverFromCheckpoint`.
- [x] `[MVP]` Implémenter `FitActivityExporter` : encodeur binaire Garmin FIT Protocol 2.0 complet (`FileId`, `Event`, `Record` 1 Hz GPS semicircles + altitude/distance/vitesse/puissance/cadence/FC/pente, `Lap`, `Session` NP/IF/TSS/$D^+$, `Activity` + **CRC-16 Garmin**).
- [x] `[V1]` Implémenter `StravaSyncService` : OAuth 2.0 (`BuildAuthorizeUrl`, échange code, refresh token auto), upload multipart `.fit` (`POST /api/v3/uploads`) et file de réessai hors-ligne.

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Tests unitaires Unity `6000.6.11f1` EditMode (**51 / 51 PASS** en `0.173 s`, dont 7/7 Phase 05) : `ZwoParser`, `MrcErgParser`, `FtpTestFactory`, `WorkoutRunner` (ERG ±10 %, FreeRide SIM, étoiles, `0 B GC Alloc`), `TrainingMetricsCalculator` (NP/IF/TSS/CTL/ATL/TSB), `ActivityRecorder` + crash recovery, `FitActivityExporter` + CRC-16 + roundtrip `FitRouteImporter`, `StravaSyncService`.
- [x] **Audit Zero-GC du HUD complet (`TelemetryHudController`)** : 120 ticks complets avec 100 coureurs, 15 voisins triés, puissance 3 s et profil altimétrique 3 km → **`0 B GC Alloc`** (`Is.Not.AllocatingGCMemory()` PASS).
- [x] **Validation binaire `.fit`** : en-tête `.FIT` 14 octets, Header CRC-16, File CRC-16 et décodage GPS/altitude aller-retour vérifiés sans erreur.
- [ ] **Test physique sur Geoid VE200 & upload Strava réel** (à réaliser avec tes identifiants `.env` Strava et ton trainer).

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Séance `.zwo` exécutée de bout en bout en ERG + biais ±10 % + arches 3D | **OUI** | `ZwoParser` + `WorkoutRunner` (`0 B GC`) + `WorkoutArchRenderer` |
| 2 | HUD complet (métriques + profil altimétrique + nearby riders) à `0 B GC Alloc` | **OUI** | `TelemetryHudController_*` PASS sous Unity `6000.6.11f1` (`0 B`) |
| 3 | Fichier `.fit` généré validé (CRC-16 Garmin + GPS/altitude + Laps/Session) | **OUI** | `ActivityRecorder_CrashRecovery_AndBinaryFitExport*` PASS |
| 4 | Crash recovery validé (reprise complète après fermeture brutale) | **OUI** | `WriteCrashRecoveryCheckpoint` + `TryRecoverFromCheckpoint` PASS |
| 5 | `[V1]` Calendrier/TSS + `.mrc`/`.erg` + OAuth Strava implémentés & testés | **OUI (code/tests)** | `MrcErgParser`, `TrainingMetricsCalculator`, `StravaSyncService` PASS |

### 4.3 Journal de Feedback & Rétrospective de la Phase 05
- **Statut de la phase** : ✅ Validé (MVP) *(7/7 tests Phase 05 et 51/51 EditMode verts dès la première compilation sous Unity `6000.6.11f1` ; `0 B GC Alloc` prouvé sur `WorkoutRunner` et `TelemetryHudController`)*
- **Date de validation** : 2026-12-02
- **Ce qui a été réalisé** :
  - Parseurs & sérialiseurs `.zwo`, `.mrc`/`.erg`, `FtpTestFactory`, `WorkoutRunner` (ERG ±10 % + SIM + étoiles), `WorkoutArchRenderer` (`AssetId.Arch_Interval` + `MaterialPropertyBlock`), `WorkoutEditorModel`, `TrainingMetricsCalculator` (NP/IF/TSS/CTL/ATL/TSB), `TelemetryHudController` Zero-GC, `ActivityRecorder` (1 Hz + crash recovery 60 s), `FitActivityExporter` (encodeur binaire Garmin FIT Protocol 2.0 + CRC-16) et `StravaSyncService` (OAuth 2.0 + file hors-ligne).
- **Métriques mesurées** :
  - GC Alloc `WorkoutRunner` (60 ticks) : **`0 B`**
  - GC Alloc `TelemetryHudController` (120 ticks, 100 coureurs, 15 voisins, profil 3 km) : **`0 B`**
  - Suite EditMode totale : **`51 / 51 PASS`** en `0.173 s`.
- **Action suivante** : Mettre à jour [00-roadmap-overview.md](00-roadmap-overview.md) puis démarrer la [Phase 06](06-rust-multiplayer-server.md) (Serveur Autoritaire Rust Tokio + QUIC/UDP, AoI 5 000+ joueurs & Interpolation Hermite).
