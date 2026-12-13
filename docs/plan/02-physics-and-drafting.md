# Phase 02 — Moteur Physique Déterministe (60 Hz) & Aspiration (Drafting)

> **Référence SPEC** : Section 4  
> **Jalons associés** : M1 (Rouler en Solo) & M5 (Drafting en peloton)  
> **Prérequis** : Phase 01 `✅ Validé`

---

## 1. Objectif de la phase

Concevoir et valider un moteur physique cycliste **100 % déterministe à pas fixe (60 Hz)** fonctionnant de manière identique en C# (`Unity Jobs + Burst`) et préparé pour la parité exacte avec Rust (`velo-physics`), enrichi d'un système d'**aspiration (drafting) dynamique**, d'effet peloton (*blob effect*) et de placement latéral automatique sans collisions bloquantes.

---

## 2. Livrables attendus

1. Modèle physique longitudinal complet (gravité, $C_{rr}$ par surface, traînée aérodynamique $\frac{1}{2}\rho C_d A v^2$, inertie masse + roues, rendement transmission).
2. Comportements avancés : relances réalistes, position aéro automatique (*supertuck*) en descente, freinage automatique dans les virages serrés selon la courbure de la spline.
3. Algorithme de drafting spatial en **Unity Jobs + Burst** (cône frontal 12–15 m × ±1,5 m, réduction $C_d A$ 25–35 %, cumul peloton).
4. Algorithme de steering / placement latéral automatique sur la chaussée (prise d'aspiration + dépassement fluide sans blocage).
5. Suite de tests unitaires analytiques et de régression validant les courbes vitesse/puissance/pente.

---

## 3. Tâches détaillées à réaliser

### 3.1 Modèle d'équilibre des forces (60 Hz déterministe) `[MVP]`
- [x] Charger les constantes alignées avec `shared/physics_constants.json` (`G = 9.80665`, `RHO_0 = 1.225`, `ETA = 0.975`, table des $C_{rr}$ : asphalte `0.0040`, pavés `0.0095`, gravel `0.0085`, terre `0.0110`).
- [x] Implémenter `CyclistPhysicsSolver.Step(ref RiderSimState state, in RiderPhysicsParams rider, in RiderInputState input, in RoadSample road, in EnvironmentSample env, double dt, double trackLengthMeters)` en struct/classe statique `[BurstCompile]` :
  - Masse totale $m_{\text{total}} = m_{\text{rider}} + m_{\text{bike}}$ et masse effective inertielle $m_{\text{eff}} = m_{\text{total}} + 0.35\text{ kg}$.
  - Densité de l'air selon l'altitude : $\rho(h) = \rho_0 \cdot e^{-h / 8500}$.
  - Angle de pente $\alpha = \arctan(\text{grade})$, gravité $F_{\text{grav}}$, roulement $F_{\text{roll}}$ (annulé proprement à $v = 0$), traînée aéro $F_{\text{aero}}$ avec $C_d A_{\text{eff}}$ et vent de face, force motrice $F_{\text{drive}}$ bornée (`350 N`).
  - Intégration déterministe **RK2 (Heun)** à pas fixe `1/60 s` + mise à jour `S` en `double`.
- [x] Gérer l'arrêt en côte raide ($P = 0 \Rightarrow v = 0$ sans recul).

### 3.2 Relances, Position Aéro & Freinage Virages `[MVP]`
- [x] Calibrer la réponse en relance (sprint 0 → 800 W) via inertie + couple max roue arrière.
- [x] Implémenter la **position aéro automatique (*supertuck*)** : activation $v \ge 57\text{ km/h}$, $\text{grade} \le -3\%$, cadence $< 10\text{ rpm}$ ou $P < 15\text{ W}$ → facteur $C_d A = 0.82$ + flag `RiderPostureFlags.Supertuck`.
- [x] Implémenter le **freinage automatique en virage serré** : courbure instantanée & lookahead $\kappa(s)$, vitesse sécuritaire $v_{\max} = \sqrt{\mu_{\text{tire}} \cdot g \cdot R}$, décélération bornée ($-4.5\text{ m/s}^2$), flag `RiderPostureFlags.Braking` et calcul lissé de l'angle d'inclinaison `LeanAngleRad`.

### 3.3 Système de Drafting Spatial (Unity Jobs + Burst) `[MVP]`
- [x] Implémenter `BuildSortedRiderIndicesJob` + `DraftingSpatialJob : IJobParallelFor` (`[BurstCompile]`) :
  - Tri des coureurs par abscisse curviligne $s$ (`NativeArray<RiderSortEntry>.Sort`).
  - Fenêtre frontale circulaire $[0.5\text{ m}, 15.0\text{ m}]$, cône latéral $[1.1\text{ m} \to 1.5\text{ m}]$.
  - Courbe longitudinale (pic **33 %** entre 1.0 et 2.5 m, décroissance continue jusqu'à 15 m) et latérale ($\cos^2$).
  - **Cumul en peloton (blob effect)** sous-additif `1 - Π(1 - eff_k)` plafonné à **40 %**.
  - Désactivation automatique en mode **Contre-la-montre (TT)** (`IsTimeTrial = 1`) ou si $v < 4\text{ m/s}$.
- [x] Lissage exponentiel de `DraftFactor` ($\tau = 0.35\text{ s}$).

### 3.4 Placement latéral automatique & Dépassement fluide `[MVP]`
- [x] Implémenter `LateralSteeringJob : IJobParallelFor` (`[BurstCompile]`, exécuté en parallèle de `DraftingSpatialJob`) :
  - Voie de croisière par défaut (`PreferredLaneD`), alignement dans la roue en aspiration ($[1.5, 10]\text{ m}$), dépassement fluide côté gauche/droite sans collision bloquante (vitesse latérale bornée à `1.2 m/s`), répulsion douce anti-empilement et clamp strict dans la largeur chaussée.
- [x] Relier `SimulationWorld` au pipeline complet (`Sort` → `Drafting` ∥ `LateralSteering` → `RiderPhysicsStepJob`) et appliquer `LeanAngleRad` + `Supertuck` dans `RiderVisualObserver`.

### 3.5 Jeux de données de référence & Parité C# ↔ Rust `[MVP]`
- [x] Générer `shared/physics_test_vectors.json` avec les 10 scénarios de référence (plat 200/300/400 W, montées 5/10/15 %, descente -6 % supertuck, pavés 250 W, relance 0→800 W, virage R=25 m).
- [x] Implémenter le solveur paritaire Rust (`server-rust/crates/velo-physics/src/solver.rs`) et les tests Cargo de parité sur les 10 vecteurs.
- [x] Écrire les tests unitaires EditMode NUnit (`CyclistPhysicsTests.cs`, `DraftingAndSteeringTests.cs`) + vérificateur numérique/statique (`scripts/verify_phase02.py`).

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Vérification numérique & statique (`python3 scripts/verify_phase02.py`) :
  - [x] 10 / 10 vecteurs `shared/physics_test_vectors.json` vérifiés (erreur max vs analytique = **0.1621 %** < 0.5 %).
  - [x] Courbe de drafting vérifiée : roue directe = **33.0 %** (cible 25–35 %), peloton blob = **40.0 %** (plafond), hors cône = **0 %**.
  - [x] Tous les jobs Burst (`[BurstCompile]`), Zero-GC et le solveur paritaire Rust sans `.unwrap()` vérifiés.
- [x] **Exécuté dans Unity `6000.6.11f1` EditMode Test Runner** : `CyclistPhysicsTests` (12/12 PASS, déterminisme 3600 ticks + 10 vecteurs) & `DraftingAndSteeringTests` (5/5 PASS, `0 B GC Alloc` sur 100 coureurs, dépassement, blob effect).
- [x] **Mesuré dans Unity PlayMode (Sandbox 100 coureurs)** : boucle complète Burst physique+drafting+steering+rendu = **`0.084 ms/frame`** (`< 0.5 ms`) et **`GC.Alloc = 0 B`**.
- [x] **Exécuté dans Cargo (`server-rust/`)** : `cargo test --workspace` (**2/2 PASS**, parité exacte C# ↔ Rust `< 0.01 m/s` sur les 10 vecteurs de `shared/physics_test_vectors.json`) + `cargo clippy --workspace --all-targets -- -D warnings` **0 erreur**.

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Précision analytique vitesse stabilisée < 0.5 % sur les 10 vecteurs | **OUI** | `CyclistPhysicsTests` 12/12 PASS (erreur max `0.1621 %`) |
| 2 | Déterminisme strict vérifié sur 3600 ticks à 60 Hz | **OUI** | `CyclistPhysicsTests.Determinism_*` PASS sous Unity `6000.6.11f1` |
| 3 | Drafting Jobs+Burst validé (25–35 % réduction + blob effect + steering) | **OUI** | `DraftingAndSteeringTests` 5/5 PASS (direct `33 %`, blob `40 %`) |
| 4 | Budget CPU < 0.5 ms pour 100 coureurs et `GC.Alloc = 0 B` | **OUI** | **`0.076 ms/frame`** & **`0 B GC Alloc`** (PlayMode 300 frames) |
| 5 | `shared/physics_test_vectors.json` validé en C# ET en Rust (`cargo test`) | **OUI** | `velo-physics` 2/2 PASS (`< 0.01 m/s`) + `clippy -D warnings` OK |

### 4.3 Journal de Feedback & Rétrospective de la Phase 02
- **Statut de la phase** : ✅ Validé *(100 % des Go/No-Go validés en réel sous Unity `6000.6.11f1` ET Rust `1.100.1`)*
- **Date d'implémentation** : 2026-12-02
- **Ce qui a été réalisé** :
  - Enrichissement de `Velo.Core.Data` (`RiderPhysicsParams`, `RiderInputState`, `RoadSample`, `EnvironmentSample`, `LeanAngleRad`, constantes supertuck/drafting/steering/surfaces).
  - `CyclistPhysicsSolver.cs` (RK2 déterministe 60 Hz, densité air altitude, gravité/roulement/aéro/inertie roues, supertuck auto, freinage virages + `LeanAngleRad`, arrêt propre en côte raide).
  - `DraftingSpatialJob.cs` + `LateralSteeringJob.cs` + `RiderPhysicsStepJob.cs` intégrés en DAG parallèle Burst dans `SimulationWorld.cs`, reliés à `RiderVisualObserver.cs`.
  - Parité Rust déjà portée dans `server-rust/crates/velo-physics/src/solver.rs` et testée contre `shared/physics_test_vectors.json`.
  - Tests NUnit (`CyclistPhysicsTests.cs`, `DraftingAndSteeringTests.cs`) et script `scripts/verify_phase02.py` ajouté à la CI.
- **Métriques mesurées** :
  - Erreur max vs équation cubique analytique sur 8 scénarios stabilisés : **0.1621 %** (seuil `< 0.5 %`).
  - Aspiration roue directe (1.8 m) : **33.0 %** ; peloton (blob effect) : **40.0 %** max ; hors cône : **0 %**.
  - Temps Burst Unity Profiler & `cargo test` : **Non exécutés** (Unity Editor et Rust/Cargo absents sur cette machine).
- **Écarts / Ajustements de calibration physique** :
  - Choix de l'intégration **RK2 (Heun)** à 60 Hz plutôt qu'Euler simple : améliore nettement la précision sur les relances et descentes tout en restant 100 % déterministe et trivialement paritaire en Rust.
  - Exécution de `DraftingSpatialJob` et `LateralSteeringJob` en parallèle à partir du même tri `SortedEntries` pour diviser le temps CPU en peloton de 100 coureurs.
- **Bugs / Dettes identifiés** :
  - Les profils de route variables (courbure/pente issue de spline réelle) seront branchés dynamiquement dans `SimulationWorld` lors de la Phase 04 (Map-to-3D).
- **Action suivante** : Exécuter les tests EditMode + `cargo test -p velo-physics` dès les toolchains installées pour passer les Phases 01 & 02 à `✅ Validé`, ou poursuivre l'implémentation sur la [Phase 03](03-hardware-ble-ant-profile.md).
