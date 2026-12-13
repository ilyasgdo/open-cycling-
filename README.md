# VELO — Simulateur de Cyclisme Indoor 3D Modulaire & Multijoueur

Ce dépôt contient l'organisation complète du développement de **VELO**, un simulateur de cyclisme indoor nouvelle génération combinant un client **Unity URP** hautement optimisé (Zero-GC, Jobs/Burst, GPU Instancing, Addressables swappables Low-Poly → Photoréaliste), un pipeline **Map-to-3D** à partir de données géographiques réelles (OSM + DEM), une intégration matérielle native **BLE/ANT+ (FTMS)** (ex. Geoid VE200), et un backend multijoueur autoritaire en **Rust**.

---

## Cartographie de la documentation

| Document | Rôle | Quand le consulter |
| :--- | :--- | :--- |
| [SPEC.md](SPEC.md) | **Spécification maître** technique et fonctionnelle | Référence produit complète pour toute décision fonctionnelle |
| [RULES.md](RULES.md) | **Règles d'ingénierie, d'architecture et de travail IA** | **Obligatoire avant toute ligne de code** (invariants, Zero-GC, Git, DoD) |
| [MVP.md](MVP.md) | **Définition exhaustive du MVP** | Périmètre strict du premier livrable jouable de bout en bout |
| [docs/plan/00-roadmap-overview.md](docs/plan/00-roadmap-overview.md) | **Roadmap maître, jalons & tableau de suivi global** | Vue macro des dépendances, jalons MVP → V1 → V2 et suivi global |

### Plan de développement par étapes

Chaque fichier de phase détaille les objectifs, les livrables techniques, les tâches cochables (`[ ]`), et se termine obligatoirement par une section **Vérification, Validation (Go/No-Go) & Feedback** à compléter avant de passer à la phase suivante.

| Phase | Fichier | Domaine | Inclus dans MVP ? |
| :---: | :--- | :--- | :---: |
| **01** | [01-foundation-architecture.md](docs/plan/01-foundation-architecture.md) | Socle Unity URP, découplage Sim/Rendu, Addressables, Pooling, CI | Oui (100%) |
| **02** | [02-physics-and-drafting.md](docs/plan/02-physics-and-drafting.md) | Moteur physique déterministe 60 Hz, Jobs/Burst, Drafting & peloton | Oui (noyau + drafting v1) |
| **03** | [03-hardware-ble-ant-profile.md](docs/plan/03-hardware-ble-ant-profile.md) | BLE natif (FTMS, CPS, HRS, CSC), ANT+ FE-C, Geoid VE200, profil cycliste | Oui (BLE FTMS + profil) |
| **04** | [04-map-to-3d-procedural.md](docs/plan/04-map-to-3d-procedural.md) | Map-to-3D : carte 2D, GPX/FIT, DEM, Overpass OSM, Splines, extrusion & biomes | Oui (GPX + extrusion + biomes v1) |
| **05** | [05-workouts-telemetry-export.md](docs/plan/05-workouts-telemetry-export.md) | Workouts (.zwo/.mrc/.erg), mode ERG, arches, calendrier, HUD, export .fit & Strava | Oui (HUD + .zwo ERG + .fit) |
| **06** | [06-rust-multiplayer-server.md](docs/plan/06-rust-multiplayer-server.md) | Serveur autoritaire Rust (Tokio + QUIC/UDP), AoI (50–100 sur 5000+), interpolation | Partiel (connexion & sync de base en MVP+) |
| **07** | [07-bots-events-gamification.md](docs/plan/07-bots-events-gamification.md) | RoboPacers, IA tactique, segments KOM/Sprint, courses/événements, XP & garage | Partiel (1 RoboPacer + 1 segment en MVP) |
| **08** | [08-v2-photoreal-polish-qa.md](docs/plan/08-v2-photoreal-polish-qa.md) | Swap Thème v2 Photoréaliste, profiling multiplateforme, QA finale & release | Post-V1 (Thème v2) |

---

## Protocole d'exécution (Humain & Agent IA)

1. **Lire [RULES.md](RULES.md)** avant d'entamer toute tâche.
2. **Suivre l'ordre des jalons** défini dans [MVP.md](MVP.md) et [00-roadmap-overview.md](docs/plan/00-roadmap-overview.md).
3. **Ne jamais valider une étape sans preuve** : à la fin de chaque phase, exécuter la section *Vérification*, cocher les critères de *Validation (Go/No-Go)* et remplir le *Journal de Feedback* directement dans le fichier de la phase (et reporter le statut dans [00-roadmap-overview.md](docs/plan/00-roadmap-overview.md)).
4. **En cas d'écart ou de blocage**, documenter la décision technique dans le feedback de la phase concernée avant de poursuivre.
