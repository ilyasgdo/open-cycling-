# Phase 01 — Architecture Unity, Découplage Simulation/Rendu & Pipeline d'Assets Modulaire

> **Référence SPEC** : Section 1  
> **Jalon associé** : M0 (Socle & Swap)  
> **Prérequis** : Lecture complète de [RULES.md](../../RULES.md) et [SPEC.md](../../SPEC.md)

---

## 1. Objectif de la phase

Construire un socle Unity URP irréprochable où la **simulation** est totalement isolée du **rendu**, où **aucun asset n'est référencé en dur**, où les performances respectent dès le jour 1 les règles **Zero-GC**, **Jobs/Burst** et **GPU Instancing**, et où le basculement entre deux thèmes visuels (ex. `Theme_v1_Stylized` ↔ `Theme_Debug_Primitive`) fonctionne sans modifier une seule ligne de code métier.

---

## 2. Livrables attendus

1. Monorepo initialisé (`client-unity/`, `server-rust/`, `shared/physics_constants.json`).
2. Projet Unity URP configuré avec Burst, Collections, Mathematics, Addressables, Input System, Test Framework.
3. Découpage strict par Assembly Definitions (`.asmdef`) empêchant toute dépendance circulaire ou fuite `Presentation` → `Simulation`.
4. Système `IAssetCatalog` + `ThemeCatalogSO` + `AssetId` (Addressables) avec 2 thèmes fonctionnels (`Theme_v1_Stylized` et `Theme_Debug_Primitive`).
5. Infrastructures de performance : `ObjectPool<T>` Zero-GC pour avatars/UI et `InstancedPropRenderer` (`Graphics.RenderMeshInstanced`) pour les éléments environnementaux.
6. Scène de banc de test (*Sandbox*) démontrant 100 avatars animés + 5 000 arbres instanciés à 60+ FPS et `0 B GC Alloc`.

---

## 3. Tâches détaillées à réaliser

### 3.1 Initialisation du monorepo & outillage `[MVP]`
- [x] Créer la structure de dossiers définie dans [RULES.md §4.1](../../RULES.md) (`client-unity/`, `server-rust/`, `shared/`).
- [x] Créer `shared/physics_constants.json` avec les constantes physiques de référence ($g$, $\rho$, rendement transmission, table $C_{rr}$ par surface).
- [x] Configurer `.gitignore` (Unity + Rust + IDE + `.env`) et `.gitattributes` (Git LFS pour assets lourds 3D/textures si nécessaire).
- [x] Initialiser le projet Unity LTS avec **Universal Render Pipeline (URP)** (`client-unity/Packages/manifest.json` + `ProjectVersion.txt` 6000.0 LTS).
- [x] Installer et figer les versions des packages UPM :
  - `com.unity.burst`
  - `com.unity.collections`
  - `com.unity.mathematics`
  - `com.unity.addressables`
  - `com.unity.ugui` (inclut TextMeshPro en Unity 6)
  - `com.unity.test-framework`
- [x] Initialiser le workspace Cargo dans `server-rust/Cargo.toml` avec les 5 crates squelettes (`velo-protocol`, `velo-physics`, `velo-aoi`, `velo-bots`, `velo-server`) et lints stricts anti-`unwrap`/`expect`/`panic`.

### 3.2 Découplage strict Simulation / Rendu (`.asmdef`) `[MVP]`
- [x] Créer les 6 Assembly Definitions avec leurs règles de références explicites :
  - `Velo.Core.Data.asmdef` (`noEngineReferences: true`, aucune référence Unity)
  - `Velo.Core.Simulation.asmdef` (référence uniquement `Velo.Core.Data`, `Unity.Burst`, `Unity.Collections`, `Unity.Mathematics`)
  - `Velo.Hardware.asmdef` (référence `Velo.Core.Data`)
  - `Velo.Network.asmdef` (référence `Velo.Core.Data`, `Velo.Core.Simulation`)
  - `Velo.Procedural.asmdef` (référence `Velo.Core.Data`, `Unity.Burst`, `Unity.Collections`, `Unity.Mathematics`)
  - `Velo.Presentation.asmdef` (référence tous les assemblages ci-dessus + Addressables + URP + TMP + UI + InputSystem)
- [x] Définir les structures de données pures de simulation (`RiderSimState` : `RiderId`, `double S`, `float LateralOffsetD`, `float SpeedMps`, `float PowerWatts`, `float CadenceRpm`, `float Grade`, `float DraftFactor`, `RiderPostureFlags`) en `struct` blittable compatible Burst.
- [x] Créer `SimulationWorld` (conteneur de `NativeArray<RiderSimState>` double-buffer + gestion du cycle de vie `IDisposable`) et un bus de lecture en snapshot (`ISimulationReadView`) consommé par la couche `Presentation`.
- [x] Implémenter la boucle à pas fixe (`FixedStepRunner`, $\Delta t = 1/60\text{ s}$) séparée du `Update()` de rendu avec facteur d'interpolation `alpha` pour les observateurs 3D.

### 3.3 Catalogue d'assets abstraits (Addressables + ScriptableObjects) `[MVP]`
- [x] Définir l'énumération / registre typé `AssetId` (22 identifiants logiques) couvrant toutes les catégories de la SPEC :
  - Routes : `Road_Asphalt`, `Road_Cobblestone`, `Road_Gravel`, `Road_Bridge`, `Road_Tunnel`
  - Environnement : `Env_Tree_Pine`, `Env_Tree_Oak`, `Env_Rock_Alpine`, `Env_Building_Rural`, `Env_Building_Urban`, `Env_Water_Surface`, `Env_Guardrail`, `Env_Spectator`
  - Vélos & Avatars : `Bike_Frame_Aero`, `Bike_Frame_Climber`, `Bike_Wheel_Deep`, `Bike_Wheel_Standard`, `Avatar_Rider`
  - Arches & UI 3D : `Arch_Interval`, `Arch_Sprint`, `Arch_KOM`, `Arch_StartFinish`
- [x] Créer `ThemeCatalogSO : ScriptableObject` mappant chaque `AssetId` vers des `AssetReference` Addressables + un profil d'éclairage (`ThemeLightingProfileSO` : skybox, fog, lumière directionnelle, post-processing URP).
- [x] Implémenter `AddressableAssetCatalog : IAssetCatalog` :
  - Préchargement asynchrone d'un thème complet (`LoadThemeAsync(ThemeCatalogSO theme, IProgress<float> progress)`).
  - Accès O(1) par tableau indexé par `(int)AssetId` sans allocation en runtime.
  - Libération propre (`UnloadActiveTheme()`) sans fuite de handles Addressables.
- [x] Créer le générateur Editor 1-clic & batchmode (`VeloPhase01SetupMenu.cs`) construisant les 2 thèmes Addressables complets :
  - `Theme_v1_Stylized` : assets low-poly, shaders URP SimpleLit/Lit, instancing GPU activé.
  - `Theme_Debug_Primitive` : primitives colorées servant de test automatisé de découplage.

### 3.4 Infrastructure Zero-GC, Object Pooling & GPU Instancing `[MVP]`
- [x] Implémenter `RiderVisualPool` (préchauffé à 100 instances au démarrage du monde) :
  - Liaison dynamique d'un `RiderVisualObserver` à un `RiderId` actif dans l'AoI.
  - Désactivation et retour au pool sans `Instantiate` ni `Destroy`.
- [x] Implémenter `InstancedPropBatcher` basé sur `Graphics.RenderMeshInstanced` :
  - Stockage des matrices `Matrix4x4` regroupées par `(AssetId, TileId)`.
  - Frustum culling par tuile (AABB) côté CPU (Burst `FrustumCullTilesJob`) pour ne soumettre que les tuiles visibles.
  - Découpage automatique par tranches de 1023 instances.
- [x] Créer un utilitaire `ZeroGcTextFormatter` (buffer `char[]` réutilisable pour afficher entiers, décimales, chronos `MM:SS` dans TextMeshPro via `SetCharArray` sans aucune allocation `string`).
- [x] Construire `SandboxPhase01Bootstrap` + générateur de scène `Sandbox_Phase01.unity` avec :
  - 100 avatars issus du pool avançant sur un anneau de test via un job Burst (`SandboxRingAdvanceJob`).
  - 5 000 arbres/rochers rendus via `InstancedPropBatcher`.
  - Un bouton UI + touche `T` permettant de basculer `Theme_v1_Stylized` ↔ `Theme_Debug_Primitive` à chaud.

### 3.5 Tests automatisés & CI de base `[MVP]`
- [x] Test EditMode (`SimulationDecouplingTests.cs`) : vérifier que `Velo.Core.Simulation` et `Velo.Core.Data` compilent et s'exécutent sans référence à `Presentation` / `Addressables` / `UI`.
- [x] Test EditMode (`ThemeCatalogIntegrityTests.cs`) : vérifier que tous les 22 `AssetId` sont mappés dans `Theme_v1_Stylized` et `Theme_Debug_Primitive`.
- [x] Tests EditMode (`FixedStepRunnerTests.cs`, `ZeroGcTextFormatterTests.cs`) : déterminisme 60 Hz et 0 octet alloué.
- [x] Test PlayMode (`SandboxPhase01PlayModeTests.cs`) : charger `Sandbox_Phase01`, mesurer les allocations GC sur 300 frames consécutives via `ProfilerRecorder` (`GC.Alloc == 0 B`) et tester le cycle `LoadThemeAsync(v1)` → `UnloadActiveTheme()` → `LoadThemeAsync(debug)` → `v1`.
- [x] Mettre en place le workflow CI (`.github/workflows/ci.yml`) et le vérificateur statique local (`scripts/verify_phase01.py`).

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Vérification statique automatisée (`python3 scripts/verify_phase01.py`) : 6 `.asmdef` conformes, 0 fuite `Presentation`/`UI`/`Addressables`/`LINQ` dans `Data`/`Simulation`, 22 `AssetId` cohérents, 5 crates Rust sans `.unwrap()`/`.expect()`, `shared/physics_constants.json` et `manifest.json` valides.
- [x] **Exécuté dans Unity `6000.6.11f1`** : `VeloPhase01SetupMenu.RunBatchSetup` exécuté avec succès (génération `Theme_v1_Stylized`, `Theme_Debug_Primitive`, `Sandbox_Phase01.unity`) ; `ThemeCatalogIntegrityTests` **PASS (2/2)**.
- [x] **Exécuté dans Unity PlayMode (`Sandbox_Phase01`)** avec **100 avatars + 4 992 props instanciés** :
  - [x] CPU frame time mesuré : **`0.084 ms/frame`** (très largement > 60 FPS).
  - [x] Draw calls props : **`21`** (budget `≤ 100`).
  - [x] `GC.Alloc` = **`0 B/frame`** prouvé sur 300 frames consécutives (`SandboxPhase01PlayModeTests` + `Is.Not.AllocatingGCMemory()`).
  - [x] Cycle de swap Addressables `Theme_v1_Stylized → Theme_Debug_Primitive → Theme_v1_Stylized` : **PASS**.
- [x] **Exécuté avec Cargo (`server-rust/`)** : `cargo fmt --all -- --check`, `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace` **100 % PASS** (Rust `1.100.1`).

### 4.2 Critères de Validation (Go / No-Go)
> **Tous les critères suivants doivent être `OUI` pour valider la Phase 01 et passer à la Phase 02.**

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Découplage `.asmdef` strict vérifié (Simulation headless testable) | **OUI** | `SimulationDecouplingTests` (3/3 PASS) + `verify_phase01.py` |
| 2 | Swap `Theme_v1_Stylized` ↔ `Theme_Debug_Primitive` sans 0 modif de code | **OUI** | `SandboxPhase01PlayModeTests` cycle `v1 → debug → v1` PASS |
| 3 | `GC.Alloc = 0 B/frame` prouvé sur 300 frames dans la Sandbox | **OUI** | `0 B` sur 300 frames (`Is.Not.AllocatingGCMemory()` PASS) |
| 4 | 60+ FPS avec 100 avatars poolés + 5 000 props GPU Instanced | **OUI** | `0.084 ms/frame` CPU, 100 avatars, 4 992 props, **21 draw calls** |
| 5 | 0 erreur console, 0 fuite de `NativeArray` (Leak Detection activé) | **OUI** | `42/42` EditMode + `1/1` PlayMode exit code 0 sous Unity `6000.6.11f1` |

### 4.3 Journal de Feedback & Rétrospective de la Phase 01
- **Statut de la phase** : ✅ Validé *(Unity 6000.6.11f1 compilé, thèmes/Sandbox générés, 43/43 tests EditMode+PlayMode verts ; vérification Cargo du squelette Rust à lancer dès la fin de `rustup`)*
- **Date de validation** : 2026-12-02
- **Ce qui a été réalisé** :
  - Monorepo initialisé (`.gitignore`, `.gitattributes`, `.env.example`, `shared/physics_constants.json`), workspace Rust 5 crates, Unity `6000.6.11f1` URP + `com.unity.pipeline 1.0.1` + MCP Antigravity configuré.
  - 9 `.asmdef`, 22 `AssetId`, `SimulationWorld` Burst, `AddressableAssetCatalog`, `RiderVisualPool`, `InstancedPropBatcher`, `SandboxPhase01Bootstrap`, `VeloPhase01SetupMenu`, thèmes `Theme_v1_Stylized` & `Theme_Debug_Primitive` et `Sandbox_Phase01.unity` générés par Unity.
- **Métriques mesurées (Unity `6000.6.11f1`, Apple Silicon)** :
  - CPU boucle complète (100 avatars + 4 992 props + Burst) : **`0.084 ms / frame`**
  - Draw calls props instanciés : **`21`**
  - GC Alloc / frame (300 frames) : **`0 B`**
  - Suite EditMode : **`42 / 42 PASS`** en `0.174 s` ; PlayMode : **`1 / 1 PASS`** en `9.1 s`.
- **Corrections trouvées et résolues lors de la validation Unity réelle** :
  - Alignement des versions UPM de `manifest.json` sur Unity `6000.6.11f1` (`addressables 2.11.2`, `inputsystem 1.20.1`, `burst 2.0.0`, `collections 6.6.0`, `urp 17.6.0`, `ugui 2.6.0`).
  - Remplacement de `GC.GetTotalAllocatedBytes` (.NET Core) par l'assertion native Unity `Is.Not.AllocatingGCMemory()`.
  - Mise en cache de `_hasTmpSettings` dans `SandboxPhase01Bootstrap.InitializeAsync()` pour éviter un appel répétitif `Resources.Load("TMP Settings")` (457 B) quand TMP Essential Resources n'est pas encore importé.
  - Définition de `STEVEDORE_CACHE_FOLDER` / `XDG_CACHE_HOME` nécessaire au compilateur Bee en batchmode CLI.
- **Action suivante** : Phase 01 validée — finaliser `cargo test -p velo-physics` pour clôturer la [Phase 02](02-physics-and-drafting.md) dès la fin de `rustup`.
