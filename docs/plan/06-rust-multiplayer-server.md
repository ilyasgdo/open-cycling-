# Phase 06 — Architecture Réseau Autoritaire en Rust & Multijoueur Massif

> **Référence SPEC** : Section 6  
> **Jalon associé** : M5 (Multijoueur & Pacers)  
> **Prérequis** : Phase 02 `✅ Validé`, Phase 04 `✅ Validé` (splines de parcours)

---

## 1. Objectif de la phase

Construire un **serveur multijoueur temps réel haute performance en Rust** (Tokio + UDP/QUIC ou WebSockets binaires) capable d'héberger **5 000+ cyclistes simultanés** sur un même monde tout en garantissant :
- une **validation physique autoritaire** (anti-triche et filtrage des pics capteurs aberrants),
- un **partitionnement spatial (Area of Interest — AoI)** ne transmettant à chaque client que les **50 à 100 coureurs les plus proches**,
- une **fluidité visuelle irréprochable** côté Unity à 4–5 Hz réseau grâce à la prédiction locale, au **jitter buffer** et à l'**interpolation cubique (Hermite spline)**.

---

## 2. Livrables attendus

1. Crate `velo-protocol` + spécification `shared/protocol/v1.md` (protocole binaire compact versionné, < 48 octets/état joueur).
2. Crate `velo-physics` en Rust avec **parité vérifiée** contre le moteur C# sur `shared/physics_test_vectors.json` (`< 0.01 m/s`).
3. Crate `velo-aoi` implémentant le partitionnement spatial par segments de spline et le filtrage prioritaire des 50–100 voisins.
4. Binaire `velo-server` (`tokio` UDP datagrams + TCP reliable stream + HTTP `/metrics`), gestion des mondes/sessions, validation autoritaire, rate-limiting et métriques.
5. Module client Unity `Velo.Network` : client binaire Zero-GC, prédiction locale + réconciliation douce, jitter buffer adaptatif et interpolation Hermite (Jobs + Burst).
6. Outil de test de charge (`velo-loadgen`) simulant **5 000 joueurs** pour prouver la tenue en charge.

---

## 3. Tâches détaillées à réaliser

### 3.1 Protocole Binaire Compact & Transport Rust `[MVP]`
- [x] Rédiger `shared/protocol/v1.md` spécifiant l'en-tête (magic `"VL"`, version `1`, `packet_type`, `flags`, `seq`, `server_tick`) et les messages :
  - `ClientHello` / `ServerWelcome` (auth token, `route_id`, `rider_id` assigné, horloge serveur pour sync NTP-like).
  - `ClientInputTick` (envoyé à 4–5 Hz) : **34 octets** au total (`14 B` en-tête + `20 B` payload < 48 B).
  - `WorldSnapshot` (envoyé à 4–5 Hz) : `server_tick`, `ack_seq`, état autoritaire local + **N ≤ 100 voisins** (`16 B`/voisin → **1 643 octets** pour 100 voisins < 2 Ko).
  - Messages fiables séparés : `RiderMetadataBatch` (delta AoI uniquement), `SegmentEvent`, `EventStartSync`.
- [x] Implémenter `velo-protocol` (encodage/décodage sur slices sans allocation + fuzzing 2 000 paquets malformés) et son miroir exact en C# (`Velo.Network.Protocol.VeloProtocolV1`) en `ReadOnlySpan<byte>` / `Span<byte>` Zero-GC.
- [x] Mettre en place le transport dans `velo-server` :
  - **UDP (`tokio::net::UdpSocket`)** non fiable pour `ClientInputTick`/`WorldSnapshot` (latence minimale, sans head-of-line blocking) + **TCP fiable framé (`u16 LE`)** pour handshake/métadonnées/événements (interopérabilité directe .NET Standard 2.1 Unity multiplateforme sans dépendance native externe).
  - `[V1]` Architecture découplée prête pour fallback WebSocket binaire (`tokio-tungstenite`) / QUIC (`quinn`).

### 3.2 Parité Physique Rust & Validation Autoritaire `[MVP]` / `[V1]`
- [x] `[MVP]` Solveur physique dans `velo-physics` lisant `shared/physics_constants.json`.
- [x] `[MVP]` Tests automatisés sur `shared/physics_test_vectors.json` : écart C# ↔ Rust `< 0.01 m/s` après 60 s (`2/2 PASS`).
- [x] `[MVP]` Validation autoritaire côté serveur (`velo-server/src/route_profile.rs`, `anti_cheat.rs`, `world.rs`) :
  - Profil mathématique pur pente/surface/courbure de la spline (`RouteProfile`, 0 asset 3D).
  - Filtrage des pics capteurs aberrants (spike BLE à 5 000 W lissé/clampé).
  - Détection de triche (puissance > 25 W/kg ou > 2 200 W, rate-limiting paquets, rejet des téléportations).
  - Calcul autoritaire de `(s, d, v)` sur le serveur en 12 sous-pas de 60 Hz par tick 5 Hz.
- [x] `[V1]` Détection statistique CP/W' (fenêtres glissantes 15 s / 60 s / 300 s → bit `RIDER_FLAG_SOFT_FLAGGED` sans crash).

### 3.3 Partitionnement Spatial (Area of Interest — AoI) `[MVP]` / `[V1]`
- [x] `[MVP]` Implémenter `SplineSpatialIndex` dans `velo-aoi` :
  - Buckets de 50 m le long de $s$ avec gestion circulaire aux raccords de boucle.
  - Reconstruction $O(N)$ par tick sans réallocation (capacités pré-allouées).
  - `query_neighbors_into` : Priorité 1 cône de drafting ($[-5\text{ m}, +25\text{ m}]$), Priorité 2 même événement / RoboPacer / amis (< 250 m), Priorité 3 proximité croissante jusqu'au plafond `50..=100`.
- [x] `[MVP]` `MetadataDeltaTracker` : diff sur `HashSet<RiderId>` n'émettant les métadonnées qu'à l'entrée/ré-entrée dans l'AoI.
- [x] `[V1]` Parallélisation multi-cœurs (`std::thread::scope`) dans `AuthoritativeWorld` : **5 000 joueurs (AoI = 100)** calculés et sérialisés en **p99 = 4.427 ms** (budget 200 ms à 5 Hz, cible V1 < 80 ms).

### 3.4 Client Unity : Prédiction, Réconciliation & Interpolation Hermite `[MVP]`
- [x] Implémenter `NetworkClient` (thread UDP/TCP asynchrone + `SpscRingBuffer` lock-free pré-alloué, **0 B GC Alloc**) et `SimulatedNetworkTransport` (simulation RTT 100 ms + jitter 30 ms + 3 % perte).
- [x] Implémenter `LocalRiderReconciler` (Prédiction Locale + Réconciliation Douce : `< 0.2 m` ignoré, `0.2..5.0 m` convergence exponentielle 0.5 s, `> 5.0 m` resync directe).
- [x] Implémenter `RemoteRiderInterpolationJob` (**Jobs + Burst**) et `MultiplayerWorldView` (`ISimulationReadView`) :
  - Buffer circulaire de 6 snapshots par avatar distant (délai adaptatif 200–250 ms).
  - Évaluation spline cubique d'Hermite ($H_{00}, H_{10}, H_{01}, H_{11}$ + dérivée analytique $C^1$ en vitesse) avec gestion circulaire de boucle.
  - Extrapolation bornée (< 400 ms) sur perte de paquets + fade-out propre et éviction après timeout.
  - Liaison directe Zero-GC avec `RiderVisualPool` (Phase 01).

### 3.5 Test de Charge Massif & Observabilité `[MVP]` / `[V1]`
- [x] `[MVP]` Développer `velo-loadgen` (modes `engine` et `network`).
- [x] `[MVP]` / `[V1]` Benchmarker 500 clients (MVP) et **5 000 clients simultanés** (AoI = 100) en release.
- [x] `[V1]` Exposer les métriques Prometheus (`/metrics`) et le `server-rust/Dockerfile` multi-stage.

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] `cargo fmt --all -- --check`, `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace` : **12 / 12 PASS**, 0 warning, 0 `.unwrap()`/`.expect()`/`panic!`/`unsafe` en code prod.
- [x] Test de parité physique C# ↔ Rust vert (`écart < 0.01 m/s` sur tous les vecteurs de `physics_test_vectors.json`).
- [x] Test anti-triche : un client modifié envoyant 5 000 W et une position téléportée à 9 km est clampé/rejeté et `soft_flagged` sans impacter les autres coureurs (`authoritative_world_rejects_cheater_teleport_and_clamps_5000w` PASS).
- [x] **Test de charge `velo-loadgen --release`** :
  - [x] MVP : 500 clients simultanés (AoI = 100), tick serveur `p50 = 1.655 ms`, **`p99 = 3.459 ms`** (`< 10 ms`), `3.9 Mo` RAM.
  - [x] `[V1]` 5 000 clients simultanés (AoI = 100), tick serveur `p50 = 3.601 ms`, **`p99 = 4.427 ms`** (`< 80 ms`), `14.5 Mo` RAM, bande passante **`8.02 Ko/s` down / `0.17 Ko/s` up** (`< 20 Ko/s`).
  - [x] Loopback réseau réel TCP+UDP (100 clients × 10 ticks) : `1 000 / 1 000` snapshots reçus, `p99 = 1.483 ms`.
- [x] **Tests Unity `6000.6.11f1` EditMode (55/55 PASS) & PlayMode (3/3 PASS)** :
  - [x] Filtrage strict AoI (50–100 voisins) & compatibilité binaire C# ↔ Rust (`34 B` input, `1 643 B` snapshot 100 voisins, `0 B GC Alloc`).
  - [x] Interpolation Hermite $C^1$ fluide (`0` glitch arrière) sous simulation **100 ms RTT + 30 ms jitter + 3 % perte de paquets**.
  - [x] `MultiplayerPlayModeTests` : 81 avatars poolés (local + 80 voisins AoI) en **`0.031 ms/frame`** (> 60 FPS) et **`GC.Alloc = 0 B/frame`**.

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Parité physique C# ↔ Rust validée (`< 0.01 m/s`) | **OUI** | `cargo test -p velo-physics` 2/2 PASS + Unity `CyclistPhysicsTests` 12/12 PASS |
| 2 | Serveur autoritaire rejette/corrige les données aberrantes sans crash | **OUI** | `velo-server` 4/4 PASS (5 000 W clampé, téléportation 9 km rejetée, rate-limit, fuzzing 2 000 paquets) |
| 3 | AoI filtre strictement à 50–100 voisins sur foule de 500+ (5 000+ en V1) | **OUI** | `velo-aoi` 2/2 PASS + `velo-loadgen --riders 5000 --aoi 100` (`p99 = 4.427 ms`, `14.5 Mo` RAM) |
| 4 | Interpolation Hermite fluide sous jitter/perte de paquets simulés | **OUI** | Unity `HermiteInterpolation_IsC1Smooth_Under100msRtt30msJitter3PctLoss_AndZeroGc` PASS (`0` glitch, fade-out propre) |
| 5 | Client Unity 60+ FPS et `0 B GC Alloc` connecté au serveur avec 50+ voisins | **OUI** | Unity PlayMode `MultiplayerPoolSync_80NeighborsUnderDegradedNetwork_Runs60FpsZeroGc` : `0.031 ms/frame`, `0 B GC Alloc` |

### 4.3 Journal de Feedback & Rétrospective de la Phase 06
- **Statut de la phase** : ✅ Validé
- **Date de complétion** : 2026-12-02
- **Ce qui a été réalisé** :
  - **Transport** : Canal double **UDP** (datagrams 5 Hz non fiables sans HOL blocking : `ClientInputTick` = 34 B, `WorldSnapshot` = 1 643 B pour 100 voisins) + **TCP fiable framé `u16 LE`** (handshake `ClientHello`/`ServerWelcome`, `RiderMetadataBatch` delta AoI, `SegmentEvent`, `EventStartSync`) + HTTP `/metrics` Prometheus + `Dockerfile`.
  - **AoI** : `SplineSpatialIndex` en buckets circulaires de 50 m ($O(N)$ sans réallocation par tick) + priorités drafting / événement / RoboPacer / amis / proximité + parallélisation multi-cœurs `std::thread::scope`.
  - **Client Unity** : `VeloProtocolV1` Zero-GC, `NetworkClient` + `SpscRingBuffer` lock-free, `LocalRiderReconciler`, `RemoteRiderInterpolationJob` (`[BurstCompile]`), et `MultiplayerWorldView` branché directement sur `RiderVisualPool`.
- **Métriques mesurées (Load Test — Release Apple Silicon)** :
  - Nombre max de clients simulés : **5 000 simultanés** (AoI = 100)
  - Temps de tick serveur (p50 / p99) : **1.655 ms / 3.459 ms** (500 clients) · **3.601 ms / 4.427 ms** (5 000 clients)
  - RAM serveur pour N clients : **3.9 Mo** (500 clients) · **14.5 Mo** (5 000 clients)
  - Bande passante moyenne par client (down / up) : **8.02 Ko/s** down / **0.17 Ko/s** up (cible < 20 Ko/s)
- **Comportement sous réseau dégradé (100 ms RTT, 30 ms jitter, 3 % loss)** :
  - Buffer circulaire 6 slots + délai de rendu adaptatif (220–250 ms) + spline cubique Hermite $C^1$ éliminent tout saccadement ou retour arrière (`0` glitch sur 240 frames) ; extrapolation bornée (< 400 ms) et fade-out propre sur déconnexion prolongée.
- **Bugs / Dettes identifiés** :
  - Fallback WebSocket binaire (`tokio-tungstenite`) / QUIC (`quinn`) à ajouter en production si déploiement derrière pare-feux d'entreprise bloquant UDP.
- **Action suivante** : Mettre à jour [00-roadmap-overview.md](00-roadmap-overview.md) puis démarrer la [Phase 07](07-bots-events-gamification.md).
