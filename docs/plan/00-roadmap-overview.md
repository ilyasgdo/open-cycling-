# 00 — Roadmap Maître, Dépendances & Tableau de Validation

Ce document orchestre l'ordre d'exécution des **8 phases** du projet VELO, relie les jalons **MVP → V1 → V2**, et centralise le statut de validation et de feedback de chaque étape.

---

## 1. Graphe des dépendances entre phases

```mermaid
flowchart TD
    P01["Phase 01: Socle Unity, Découplage, Addressables & CI"]
    P02["Phase 02: Physique 60Hz & Drafting (Jobs/Burst)"]
    P03["Phase 03: Matériel BLE/ANT+ (Geoid VE200) & Profil"]
    P04["Phase 04: Map-to-3D (DEM, OSM, Splines, Biomes)"]
    P05["Phase 05: Workouts, HUD Zero-GC, FIT & Strava"]
    P06["Phase 06: Serveur Autoritaire Rust, AoI & Multi"]
    P07["Phase 07: Bots, RoboPacers, Segments, Courses & Garage"]
    P08["Phase 08: Thème v2 Photoréaliste, Profiling & QA"]

    P01 --> P02
    P01 --> P03
    P01 --> P04
    P02 --> P05
    P03 --> P05
    P04 --> P05
    P02 --> P06
    P04 --> P06
    P06 --> P07
    P05 --> P07
    P01 --> P08
    P04 --> P08
    P07 --> P08
```

---

## 2. Stratégie de livraison en 3 vagues

### Vague 1 — MVP Jouable de bout en bout (Jalons M0 → M5)
Prioriser uniquement les tâches étiquetées **`[MVP]`** dans les phases 01 à 07 :
1. **Phase 01 (`[MVP]`)** : Socle complet, `.asmdef`, Addressables + swap de thème, Pooling, GPU Instancing de base.
2. **Phase 02 (`[MVP]`)** : Physique 60 Hz déterministe + drafting v1 en Jobs/Burst.
3. **Phase 03 (`[MVP]`)** : BLE macOS/Windows (FTMS `0x1826` SIM/ERG sur Geoid VE200 + HRS `0x180D`), Mock Trainer, profil cycliste.
4. **Phase 04 (`[MVP]`)** : Import `.gpx`, DEM + lissage spline $C^1/C^2$, OSM surface/forêt/eau/bâtiments, extrusion route + terrain LOD + instancing.
5. **Phase 05 (`[MVP]`)** : Lecteur `.zwo`, mode ERG + biais ±10 %, arches 3D, HUD Zero-GC complet, export `.fit`.
6. **Phase 06 (`[MVP]`)** : Serveur Rust Tokio + QUIC/UDP, validation de base, AoI 50 joueurs, prédiction + Hermite interpolation.
7. **Phase 07 (`[MVP]`)** : 2 RoboPacers permanents + 1 segment chronométré + XP de base.

> **Point de contrôle obligatoire** : Valider la checklist complète dans [MVP.md](../../MVP.md) avant de passer en Vague 2.

### Vague 2 — Version V1 Complète (Tâches étiquetées `[V1]`)
Compléter toutes les fonctionnalités produit :
- **Phase 03 (`[V1]`)** : CPS `0x1818` + Power Match PID, CSC `0x1816`, ANT+ FE-C, BLE iOS/Android.
- **Phase 04 (`[V1]`)** : Interface carte 2D interactive (Mapbox/Leaflet/OSM) avec routage vélo, import `.fit`, ponts/tunnels avancés.
- **Phase 05 (`[V1]`)** : Parseurs `.mrc`/`.erg`, éditeur visuel de workouts, tests FTP (Rampe & 20 min), calendrier & courbe de forme (CTL/ATL/TSB), synchronisation OAuth Strava.
- **Phase 06 (`[V1]`)** : Scalabilité 5 000+ joueurs, anti-triche avancé, monitoring Prometheus/Grafana, résilience reconnexion.
- **Phase 07 (`[V1]`)** : IA tactique de course (rouleur/grimpeur/sprinteur), maillots distinctifs, événements/enclos catégories A–D, CLM, rubberbanding, garage virtuel complet (poids/$C_d A$ réels).

### Vague 3 — Version V2 Photoréaliste & Multiplateforme (Phase 08 `[V2]`)
- Remplacement par **Thème v2 (Photoréaliste)** via Addressables **sans modification du code métier**.
- Profiling GPU/CPU/RAM complet sur PC, Mac, iOS, Android et QA de release.

---

## 3. Tableau de Bord Global — Suivi, Vérification & Validation

> Mettre à jour ce tableau à l'issue de chaque phase après avoir complété la section *Vérification, Validation & Feedback* du fichier de phase correspondant.

| Phase | Fichier | Statut MVP | Statut Complet | Date Validation | Preuves / Notes Feedback |
| :---: | :--- | :---: | :---: | :---: | :--- |
| **01** | [01-foundation-architecture.md](01-foundation-architecture.md) | ✅ Validé | ✅ Validé | 2026-12-02 | Unity `6000.6.11f1` + Rust `1.100.1` : `0.076 ms/f`, 21 draw calls, `0 B GC`, swap v1↔debug OK |
| **02** | [02-physics-and-drafting.md](02-physics-and-drafting.md) | ✅ Validé | ✅ Validé | 2026-12-02 | Unity 17/17 + Rust `velo-physics` 2/2 (parité `< 0.01 m/s`, `0.076 ms/f`, `0 B GC`) |
| **03** | [03-hardware-ble-ant-profile.md](03-hardware-ble-ant-profile.md) | 🟨 En cours | 🟨 En cours | — | Unity 11/11 PASS (parsers Zero-GC, Geoid, Reconnect, PowerMatch, auto-connect) + `VeloBleMacOS.bundle` ; reste essai physique Geoid VE200 |
| **04** | [04-map-to-3d-procedural.md](04-map-to-3d-procedural.md) | ✅ Validé | 🟨 En cours (V1) | 2026-12-02 | Unity 6/6 EditMode + PlayMode 15 km : Cold `0.20 s`, Cached `0.16 s`, 9 draw calls, `0.032 ms/f`, `0 B GC` |
| **05** | [05-workouts-telemetry-export.md](05-workouts-telemetry-export.md) | ✅ Validé | ✅ Validé | 2026-12-02 | Unity 51/51 PASS : `.zwo`/`.mrc`/`.erg`, ERG ±10% & HUD `0 B GC`, `.fit` CRC-16 validé, Strava OAuth |
| **06** | [06-rust-multiplayer-server.md](06-rust-multiplayer-server.md) | ✅ Validé | ✅ Validé | 2026-12-02 | Rust 12/12 + `velo-loadgen` 5 000 joueurs (`p99 = 4.43 ms`, `14.5 Mo`, `8.02 Ko/s`) + Unity 55/55 EditMode & 3/3 PlayMode (`0.031 ms/f`, `0 B GC`) |
| **07** | [07-bots-events-gamification.md](07-bots-events-gamification.md) | ✅ Validé | ✅ Validé | 2026-12-02 | Rust 19/19 (6 RoboPacers, 30 bots CP/$W'$, segments `< 0.005 s`, rubberbanding) + Unity 59/59 PASS (Garage Aéro `+2.67 km/h` plat / Grimpeur `+0.27 km/h` 10 %, `0 B GC`) |
| **08** | [08-v2-photoreal-polish-qa.md](08-v2-photoreal-polish-qa.md) | ➖ N/A (V2) | 🟨 En cours (QA terrain) | 2026-12-02 | `Theme_v2_Photoreal` + `MainRide.unity` validés (PlayMode 4/4 : v1 `0.102 ms/f` / v2 `0.113 ms/f`, `0 B GC`, 0 modif métier) ; reste endurance 2 h Geoid VE200 & soak 24 h |
| **09+** | [09-roadmap-ameliorations-v3.md](09-roadmap-ameliorations-v3.md) | ➖ N/A (V3) | ✅ Validé (Sprints A–E) | 2026-12-03 | Sprints A–E livrés & compilés dans `dist/VELO.app` + `dist/VELO-Installer.dmg` (73/73 EditMode, 4/4 PlayMode `0 B GC`, 19/19 Rust) : Profil JSON, HUD Pro + Power Curve + `.fit` + PMC 90j, Carte 2D OSM/DEM/OSRM → 3D, Assets PBR CC0 Poly Haven + Triplanar + Cycliste animé + 6 caméras + météo + audio, HoloReplay PR + Companion QR Wi-Fi |

Légende : `⬜ À faire` | `🟨 En cours` | `🔴 Bloqué` | `✅ Validé`

---

## 4. Journal de Rétrospective Globale (Jalons Majeurs)

### Rétrospective Jalon MVP (M0 → M5)
- **Date** : _À remplir_
- **Statut Global** : _En attente_
- **Ce qui a bien fonctionné** : _À remplir_
- **Écarts / Compromis pris** : _À remplir_
- **Dettes techniques à résorber avant V1** : _À remplir_

### Rétrospective Jalon V1
- **Date** : _À remplir_
- **Statut Global** : _En attente_
- **Résumé** : _À remplir_

### Rétrospective Jalon V2 (Photoréaliste & Release)
- **Date** : _À remplir_
- **Statut Global** : _En attente_
- **Résumé** : _À remplir_
