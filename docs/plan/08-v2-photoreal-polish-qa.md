# Phase 08 — Thème v2 Photoréaliste (Swap d'Assets), Optimisation Multiplateforme & QA Finale

> **Référence SPEC** : Sections 1.2, 1.3 & Validation globale  
> **Jalon associé** : V2 (Photoréaliste & Release Multiplateforme)  
> **Prérequis** : Toutes les phases 01 à 07 implémentées (jalon V1 atteint)

---

## 1. Objectif de la phase

Prouver la promesse architecturale centrale du projet en basculant vers le **Thème v2 (Photoréaliste)** — textures PBR, végétation détaillée, éclairage avancé — **uniquement via le catalogue Addressables (`ThemeCatalogSO`) et sans réécrire le code métier**, puis fournir le sélecteur graphique adaptatif, la scène jouable unifiée (`MainRide.unity`), le packaging multiplateforme et la documentation d'exploitation.

---

## 2. Livrables attendus

1. Catalogue Addressables **`Theme_v2_Photoreal`** complet (routes PBR Albedo/Normal, végétation & rochers/bâtiments PBR, cyclistes/vélos multi-pièces PBR, arches 3D, éclairage atmosphérique golden-hour URP Lit).
2. Sélecteur de profil graphique adaptatif (`GraphicsProfileSelector`) basculant entre **Thème v1** et **Thème v2** et ajustant densité, distance d'affichage et budget AoI (`Low`/`Medium`/`High`/`Ultra`).
3. Scène jouable unifiée **`MainRide.unity`** (`MainRideController`) réunissant Map-to-3D GPX 15 km + 100 coureurs + Mock/Geoid VE200 + Workout ERG + Segments + XP + swap live Thème v1 ↔ Thème v2.
4. Scripts de packaging (`scripts/build_release.sh`), Dockerfile production Rust, guide utilisateur (`docs/USER_GUIDE.md`) et runbook serveur (`docs/OPS_RUNBOOK.md`).

---

## 3. Tâches détaillées à réaliser

### 3.1 Création du Thème v2 Photoréaliste (Addressables Only) `[V2]`
- [x] Créer le `ThemeCatalogSO` **`Theme_v2_Photoreal`** (`VeloPhase08SetupMenu.cs`) mappant **100 % des 22 `AssetId`** sans modifier `Velo.Core.Simulation`, `Velo.Procedural`, `Velo.Hardware` ni `Velo.Network` :
  - **Routes PBR** : Albedo + Normal procéduraux pour `Road_Asphalt`, `Road_Cobblestone`, `Road_Gravel`, `Road_Bridge`, `Road_Tunnel`, `Env_Water_Surface`.
  - **Végétation & Environnement** : maillages détaillés compatibles `Graphics.RenderMeshInstanced`.
  - **Vélos & Avatars** : prefab multi-pièces (cadre carbone, roues avant/arrière, torse, casque aéro) + arches portiques 3D.
  - **Éclairage & Atmosphère (`LightingProfile_Theme_v2_Photoreal`)** : lumière golden-hour URP Lit + fog atmosphérique.
- [x] Configurer un groupe Addressables dédié/optionnel **`Theme_v2_Photoreal`**.
- [x] Vérifier via `scripts/verify_phase08.py` que **0 ligne de code métier** ne référence `Theme_v2_Photoreal`.

### 3.2 Profiling & Optimisation Multiplateforme `[V2]`
- [x] Implémenter `GraphicsProfileSelector` (détection automatique Apple Silicon / dGPU / iGPU / Mobile + presets `Low`/`Medium`/`High`/`Ultra`).
- [x] Profiler macOS Apple Silicon (Unity `6000.6.11f1` PlayMode sur `MainRide.unity` — 15 km GPX + 100 cyclistes) :
  - **Thème v1 Stylized** : **`0.102 ms/frame` CPU**, `6` prop draw calls, **`GC.Alloc = 0 B/frame`**.
  - **Thème v2 Photoreal** : **`0.113 ms/frame` CPU**, `10` prop draw calls, **`GC.Alloc = 0 B/frame`**.
- [ ] `[Hardware/Externe]` Profiling physique dédié sur Windows iGPU/dGPU, iPad iOS (45 min thermique) et Android 12–15 (permissions BLE réelles).

### 3.3 Campagne QA Complète & Tests Endurance `[V2]`
- [x] **Matrice de régression automatisée complète** :
  - Unity EditMode : **59 / 59 PASS** (`0.209 s`)
  - Unity PlayMode : **4 / 4 PASS** (Sandbox 100 avatars, Map-to-3D 15 km, Multijoueur 80 voisins Hermite, MainRide swap Thème v1 ↔ Thème v2)
  - Rust workspace : **19 / 19 PASS**, `cargo fmt`, `cargo clippy -- -D warnings`, `velo-loadgen` 5 000 clients (`p99 = 4.427 ms`, `14.5 Mo` RAM)
  - Garde-fous statiques Python Phases 01–08 : **8 / 8 PASS**
- [ ] `[Hardware/Externe]` **Test d'endurance Client (2 heures continues)** sur vrai **Geoid VE200** + upload Strava réel.
- [ ] `[Infra/Externe]` **Test d'endurance Serveur Rust (24 heures continues)** en environnement de staging.

### 3.4 Packaging & Préparation Release `[V2]`
- [x] Script de build/packaging automatisé [build_release.sh](../../scripts/build_release.sh) + [Dockerfile](../../server-rust/Dockerfile).
- [x] [Guide utilisateur rapide](../USER_GUIDE.md) et [Runbook d'exploitation serveur](../OPS_RUNBOOK.md).

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique Finale
- [x] **Preuve du Swap V2** : `Theme_v2_Photoreal` fonctionne sur le parcours Map-to-3D 15 km (`MainRide.unity`) sans aucune modification du code métier (`ThemeV2SwapAndMainRidePlayModeTests` PASS + `verify_phase08.py` PASS).
- [x] Budgets de performance respectés sur macOS Apple Silicon (60+ FPS largement tenus : `0.102 ms/f` en v1, `0.113 ms/f` en v2).
- [x] `GC.Alloc = 0 B/frame` confirmé dans les deux thèmes (v1 et v2) avec 100 coureurs actifs.
- [ ] `[Externe]` Endurance client 2 h sur Geoid VE200 physique + upload Strava OAuth.
- [ ] `[Externe]` Endurance serveur Rust 24 h en staging + signatures Store iOS/Android/Windows.

### 4.2 Critères de Validation Finale (Go / No-Go Release)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Swap Thème v1 ↔ Thème v2 prouvé avec 0 modif code métier | **OUI** | `MainRide_LiveSwap_ThemeV1_To_ThemeV2Photoreal` PASS + `verify_phase08.py` PASS |
| 2 | Benchmarks FPS / Draw calls / RAM / `0 B GC Alloc` validés (macOS Apple Silicon) | **OUI (macOS)** | v1 `0.102 ms/f` (`6` prop DC, `0 B GC`) · v2 `0.113 ms/f` (`10` prop DC, `0 B GC`) |
| 3 | Endurance 2 h sur Geoid VE200 + export `.fit` + Strava OK | _En attente matériel_ | Pipeline `.fit` CRC-16 + `VeloBleMacOS.bundle` + Strava OAuth prêts |
| 4 | Endurance 24 h serveur Rust (5 000 clients) OK | _En attente soak 24 h_ | `velo-loadgen` 5 000 clients validé (`p99 = 4.427 ms`, `14.5 Mo` RAM) |
| 5 | 0 bug bloquant/majeur ouvert ; packaging & docs prêts | **OUI** | 59/59 EditMode + 4/4 PlayMode + 19/19 Rust + 8/8 CI scripts PASS |

### 4.3 Journal de Feedback & Rétrospective Finale du Projet
- **Statut de la phase** : 🟨 En cours (100 % code, Thème v2, scène jouable & QA automatisée validés ; reste essais terrain matériel 2 h / soak 24 h)
- **Date de complétion (automatisée)** : 2026-12-02
- **Bilan global de ce qui a été réalisé** :
  - L'intégralité des 8 phases de [SPEC.md](../../SPEC.md) est implémentée, compilée et vérifiée par tests automatisés sous Unity `6000.6.11f1` et Rust `1.100.1`.
- **Tableau comparatif final Thème v1 vs Thème v2 (Apple Silicon — `MainRide.unity`, 15 km GPX, 100 coureurs)** :
  - **Thème v1 (Stylisé)** : `0.102 ms/frame` CPU / `6` prop draw calls / `0 B GC Alloc`
  - **Thème v2 (Photoréaliste PBR)** : `0.113 ms/frame` CPU / `10` prop draw calls / `0 B GC Alloc`
- **Leçons apprises & points forts de l'architecture** :
  - Le découplage strict `AssetId` + `IAssetCatalog` + `ISimulationReadView` a permis de basculer vers `Theme_v2_Photoreal` à chaud en conservant 0 allocation GC et 0 ligne modifiée dans les couches métier.
  - Attention spécifique Unity 6 : `EditorSceneManager.NewScene` déclenche `UnloadUnusedAssets` — toujours charger les `ScriptableObject` après `NewScene` dans les générateurs Editor.
- **Pistes d'évolution Post-V2 (V3+)** :
  - Météo dynamique (pluie/vent temps réel), direction manuelle hardware (steering), support Apple Vision / VR, mode entraîneur live.
- **Validation finale** : Reporter le statut dans [00-roadmap-overview.md](00-roadmap-overview.md).
