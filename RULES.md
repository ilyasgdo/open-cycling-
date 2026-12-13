# RULES.md — Règles d'Ingénierie, d'Architecture & Protocole de Développement

> **Règle d'or** : Tout contributeur (humain ou agent IA) **DOIT** respecter intégralement ces règles. Toute dérogation doit être documentée et approuvée explicitement dans le feedback de la phase concernée.

---

## 1. Invariants d'Architecture (Non négociables)

### 1.1 Séparation stricte Simulation / Rendu (Unity)
- **Assemblages C# isolés (`.asmdef`)** :
  - `Velo.Core.Simulation` : **ZÉRO référence** à `UnityEngine.UI`, `UnityEngine.Rendering`, `GameObject`, `Transform`, `MonoBehaviour` ou `Addressables`. Uniquement C# pur, `Unity.Mathematics`, `Unity.Collections`, `Unity.Burst`, `Unity.Jobs`.
  - `Velo.Core.Data` : Modèles de données purs, sérialisation, parseurs (`.gpx`, `.zwo`, `.mrc`, `.erg`, `.fit`), constantes physiques.
  - `Velo.Hardware` : Couche d'abstraction BLE / ANT+ et implémentations natives + simulateur Mock.
  - `Velo.Network` : Client réseau, protocole binaire, prédiction, jitter buffer.
  - `Velo.Procedural` : Pipeline Map-to-3D (géométrie spline, maillages route/terrain, placement biomes).
  - `Velo.Presentation` : Observateurs 3D, Addressables, pooling visuel, caméras, animations avatars, HUD.
- **Sens unique des dépendances** : `Presentation` → `Simulation` / `Data`. Jamais l'inverse.
- **Testabilité headless** : 100 % du moteur physique, du drafting, des parseurs et de la logique workout doivent tourner en tests unitaires rapides sans scène 3D chargée.

### 1.2 Abstraction totale des Assets (Swap Thème v1 ↔ v2)
- **Interdiction absolue** de référencer un prefab, un matériau, une texture ou un mesh directement dans le code métier ou procédural.
- Tout spawn ou assignation visuelle passe par `IAssetCatalog` + identifiant logique (`AssetId`) résolu via le `ThemeCatalogSO` actif (Unity Addressables).
- Toute ressource Addressable chargée dynamiquement doit avoir un cycle de vie explicite (`LoadAssetAsync` / `Release`) pour éviter toute fuite mémoire.
- **Test d'invariance de thème** : La création d'un thème de test minimal (`Theme_Debug_Primitive`) doit permettre de lancer le jeu complet sans aucune erreur de référence.

### 1.3 Performance & Zero-GC (Client Unity)
- **0 octet alloué sur le tas managé (`GC Alloc = 0 B`)** dans toutes les boucles chaudes : `Update()`, `FixedUpdate()`, `LateUpdate()`, callbacks réseau et callbacks BLE fréquents.
- Interdictions dans les boucles chaudes :
  - Pas de LINQ (`Where`, `Select`, `OrderBy`, `ToList`).
  - Pas de concaténation de `string` (`+`, `string.Format`, interpolation `$"..."`) pour le HUD → utiliser `StringBuilder` préalloué ou buffers `char[]` / `TMP_Text.SetCharArray`.
  - Pas de `new List<>()`, `new Dictionary<>()`, boxing d'`enum` ou `struct`, closures capturant des variables.
  - Pas de `Instantiate()` / `Destroy()` en cours de session → utiliser exclusivement `ObjectPool<T>` préchauffé.
- **Calculs de masse (splines, drafting, interpolation peloton)** : obligatoirement écrits en **Unity Jobs + `[BurstCompile]`** sur `NativeArray` / `NativeSlice`.
- **Végétation, décors répétitifs, spectateurs** : obligatoirement rendus via **`Graphics.RenderMeshInstanced`** (ou BatchRendererGroup) avec matrices pré-calculées par tuile.
- **Budgets cibles (Thème v1 Low-Poly)** :
  - Framerate : ≥ **60 FPS** constant (1080p) sur MacBook Air M1 / PC GPU intégré / iPad récent avec **100 avatars visibles**.
  - Draw calls : < **150** en scène complète.
  - RAM client : < **1.5 Go** (mobile/tablette) / < **2.5 Go** (desktop).

### 1.4 Déterminisme & Parité Physique (Client C# ↔ Serveur Rust)
- La physique utilise un **pas de temps fixe** : `FIXED_DT = 1.0 / 60.0` (60 Hz) côté client et côté serveur.
- Les constantes physiques (`G = 9.80665`, `RHO_SEA_LEVEL = 1.225`, `DRIVETRAIN_EFFICIENCY = 0.975`, table des `C_rr` par type de surface) sont définies dans un **fichier de configuration partagé** (ex. `shared/physics_constants.json`) et validées par des **tests de parité croisée** (même entrée → écart vitesse C# vs Rust `< 0.01 m/s` après 60 s).
- Interdiction d'utiliser `Time.deltaTime` dans les équations physiques ; utiliser exclusivement `FIXED_DT` dans l'accumulateur fixe, et le facteur d'interpolation visuelle `alpha` uniquement dans la couche `Presentation`.

---

## 2. Règles spécifiques au Backend Rust

- **Aucune panique en production** : interdiction de `.unwrap()` et `.expect()` dans le code serveur runtime (sauf tests unitaires). Utiliser `Result<T, E>` avec `thiserror` / `anyhow` et journalisation structurée (`tracing`).
- **Zéro allocation inutile dans la boucle de tick** : réutiliser les buffers de sérialisation (`BytesMut`), les vecteurs de voisinage AoI et les tables pré-allouées.
- **Sécurité & Autorité** :
  - Ne jamais faire confiance à la position ou vitesse envoyée par le client.
  - Tout paquet réseau malformé, hors plage ou dépassant les limites de débit (rate-limiting) est rejeté proprement sans impacter les autres clients.
  - Aucun secret (clés Strava, JWT secret, certificats TLS) commité dans le dépôt → variables d'environnement uniquement (`.env.example` fourni).
- **Qualité Rust** : `cargo fmt --check`, `cargo clippy -- -D warnings`, et `cargo test` doivent passer à 100 % avant tout commit de jalon.

---

## 3. Règles spécifiques Matériel (BLE / ANT+) & Données Externes

- **Protection matérielle** :
  - Throttling des commandes FTMS `0x2AD9` : ne jamais envoyer plus de **2 à 4 commandes/seconde** au home-trainer (ex. Geoid VE200) afin d'éviter la saturation de la pile BLE du trainer.
  - Ne renvoyer une commande SIM/ERG que si la pente varie de `>= 0.1 %` ou la puissance cible de `>= 1 W` (ou heartbeat toutes les 2 s).
  - Bornage de sécurité : pente envoyée clampée (par défaut `[-10 %, +20 %]` ajustable selon les capacités reportées par `Supported Inclination Range` / `Supported Resistance Level`).
- **Respect des API externes (OSM / DEM / Strava)** :
  - Respecter strictement les limites de requêtes (rate limits, `User-Agent` explicite, backoff exponentiel).
  - Mettre en cache localement (disque) toutes les tuiles DEM et réponses Overpass par parcours pour éviter les appels redondants.
- **Vie privée & Données utilisateur** :
  - Tokens OAuth Strava stockés de manière sécurisée (Keychain macOS / Credential Manager Windows / Keystore mobile).

---

## 4. Standards de Code, Dépôt & Documentation

### 4.1 Structure recommandée du monorepo
```text
velo/
├── README.md
├── SPEC.md
├── RULES.md
├── MVP.md
├── docs/
│   └── plan/                  # Fichiers de phases 00 à 08
├── shared/
│   ├── physics_constants.json # Constantes partagées C# <-> Rust
│   └── protocol/              # Spécification des paquets binaires & schémas
├── client-unity/              # Projet Unity URP
│   └── Assets/_Project/
│       ├── Scripts/
│       │   ├── Simulation/    # Velo.Core.Simulation (.asmdef)
│       │   ├── Data/          # Velo.Core.Data (.asmdef)
│       │   ├── Hardware/      # Velo.Hardware (.asmdef)
│       │   ├── Network/       # Velo.Network (.asmdef)
│       │   ├── Procedural/    # Velo.Procedural (.asmdef)
│       │   └── Presentation/  # Velo.Presentation (.asmdef)
│       ├── Addressables/
│       │   ├── Theme_v1_Stylized/
│       │   └── Theme_v2_Photoreal/
│       └── Tests/
│           ├── EditMode/
│           └── PlayMode/
└── server-rust/               # Workspace Cargo Rust
    ├── crates/
    │   ├── velo-protocol/     # Types & sérialisation binaire
    │   ├── velo-physics/      # Moteur physique paritaire
    │   ├── velo-aoi/          # Partitionnement spatial & filtrage AoI
    │   ├── velo-bots/         # RoboPacers & IA serveur
    │   └── velo-server/       # Binaire Tokio + QUIC/UDP + API
    └── tests/
```

### 4.2 Conventions de nommage & Style
- **C# (Unity)** : PascalCase pour classes/méthodes/propriétés, `_camelCase` pour champs privés, `I` préfixe pour interfaces, `SO` suffixe pour ScriptableObjects, `Job` suffixe pour IJob/IJobParallelFor.
- **Rust** : Standard `rustfmt` (`snake_case` fonctions/modules, `UpperCamelCase` structs/enums/traits, `SCREAMING_SNAKE_CASE` constantes).
- **Commits Git** : Conventional Commits (`feat(physics): ...`, `fix(ble): ...`, `perf(rendering): ...`, `docs(plan): ...`, `test(server): ...`).
- **Branches** : `main` (toujours compilable et testée), `phase/01-foundation`, `feat/<scope>-<nom>`, `fix/<scope>-<nom>`.

---

## 5. Définition de "Fait" (Definition of Done — DoD)

Une tâche ou une phase n'est **JAMAIS** considérée terminée tant que les 6 conditions suivantes ne sont pas réunies :

1. **Code conforme** : respect des règles d'assemblages (`.asmdef`), Zero-GC, pas d'assets en dur, pas de `.unwrap()` en prod Rust.
2. **Compilation propre** : 0 erreur et 0 warning critique (Unity + `cargo clippy -- -D warnings`).
3. **Tests verts** : tests unitaires (EditMode / `cargo test`) et tests d'intégration/PlayMode de la phase exécutés et passants.
4. **Vérification de performance** : mesure réelle effectuée (Profiler Unity GC Alloc / FPS / Draw calls ou benchmark `criterion` Rust).
5. **Critères de Validation (Go/No-Go)** : tous les points bloquants de la fin du fichier de phase validés.
6. **Feedback rédigé** : section *Journal de Feedback & Rétrospective* complétée dans le fichier de la phase avec les preuves, écarts éventuels et statut mis à jour dans [00-roadmap-overview.md](docs/plan/00-roadmap-overview.md).

---

## 6. Protocole de Travail pour l'Agent IA

Lorsqu'un agent IA exécute une étape du plan :
1. **Avant de coder** : lire `RULES.md`, le fichier de la phase active, et vérifier que les prérequis de la phase précédente sont marqués `VALIDÉ`.
2. **Découpage incrémental** : travailler tâche par tâche (`[ ]` → `[x]`) avec des tests écrits en parallèle du code.
3. **Vérification systématique** : lancer les commandes de build/test/lint après chaque sous-module. Ne jamais affirmer qu'un test passe sans l'avoir exécuté.
4. **Fin de phase obligatoire** :
   - Exécuter l'intégralité de la checklist de **Vérification**.
   - Évaluer chaque critère de **Validation (Go/No-Go)**.
   - Rédiger un **Feedback honnête et factuel** (ce qui a été réalisé, commandes exécutées, résultats chiffrés, problèmes rencontrés, dette technique créée).
   - Ne pas passer silencieusement à la phase suivante si un critère Go/No-Go est en échec : signaler le blocage à l'utilisateur.
