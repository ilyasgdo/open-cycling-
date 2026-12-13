# MVP.md — Spécification Exhaustive du MVP (Minimum Viable Product)

> **Objectif du MVP** : Livrer une **tranche verticale complète, roulable, fluide et prouvée sur matériel réel (Geoid VE200)** permettant à un cycliste d'importer un parcours réel (`.gpx`), de rouler dessus en 3D stylisée (Thème v1) avec une physique réaliste et un contrôle SIM/ERG bidirectionnel, de faire une séance structurée (`.zwo`), de drafter un RoboPacer, de voir un autre joueur connecté au serveur Rust, et d'exporter un fichier `.fit` valide.

---

## 1. Philosophie du MVP

Le MVP **n'est pas un prototype jetable**. Il pose les **fondations architecturales définitives** (découplage Sim/Rendu, Addressables swappables, Zero-GC, Jobs/Burst, parité C#/Rust) tout en limitant volontairement la largeur du contenu (nombre d'assets, fonctionnalités sociales avancées, éditeurs complexes) pour atteindre un produit testable sur vélo le plus vite possible.

### Ce qui est **IN-SCOPE** vs **OUT-OF-SCOPE** pour le MVP

| Domaine | IN-SCOPE (MVP Exhaustif) | OUT-OF-SCOPE (Post-MVP : V1 / V2) |
| :--- | :--- | :--- |
| **Architecture Unity** | Découplage `.asmdef` complet, `IAssetCatalog` + Addressables (`Theme_v1_Stylized` + `Theme_Debug_Primitive`), Object Pooling avatars/HUD, GPU Instancing arbres/rochers, Zero-GC strict | `Theme_v2_Photoreal`, effets météo dynamiques, cycle jour/nuit complet avancé |
| **Physique & Drafting** | Moteur 60 Hz déterministe complet (gravité, $C_{rr}$ par surface, traînée aéro, inertie, position aéro descente, freinage virage), drafting Jobs/Burst (cône frontal + réduction $C_d A$ jusqu'à 30% + placement latéral basique) | Modèle de vent latéral complexe (bordures), physique de freinage manuel par manette |
| **Matériel (BLE/ANT+)** | BLE natif macOS & Windows (FTMS `0x1826` SIM + ERG validé sur **Geoid VE200**), HRS `0x180D`, reconnexion auto, Mock Trainer logiciel, profil cycliste (poids, taille, FTP, FC) | BLE iOS/Android (Phase 8 / V1), ANT+ FE-C dongle USB, Power Match CPS `0x1818` avancé (ajouté en fin de Phase 3 / V1) |
| **Map-to-3D** | Import `.gpx` (1 parcours de référence pré-packagé + import libre), récupération altitude DEM (avec cache disque) + lissage Spline $C^1/C^2$, extraction OSM surface/forêt/eau/bâtiments, extrusion route (asphalte/pavé/gravel), terrain LOD de base + instancing végétation | Éditeur de tracé sur carte 2D interactive avec routage OSRM en temps réel (ajouté en V1), ponts/tunnels complexes sur-mesure |
| **Workouts & Télémétrie** | Lecteur de séances `.zwo` (Warmup, SteadyState, IntervalsT, Ramp, FreeRide), pilotage ERG auto + biais ±10 %, arches lumineuses 3D, HUD temps réel Zero-GC (W, 3s W, W/kg, rpm, bpm, km/h, km, $D^+$, pente, mini-profil altimétrique, liste coureurs proches), export `.fit` binaire complet | Éditeur visuel drag-and-drop de séances, formats `.mrc`/`.erg`, calendrier multi-semaines & CTL/ATL/TSB, upload OAuth Strava automatique (V1) |
| **Serveur Rust & Multi** | Serveur Rust Tokio + UDP/QUIC binaire, 1 monde partagé, validation physique serveur de base, AoI simple (rayon/segments jusqu'à 50 joueurs visibles), sync 4–5 Hz, prédiction locale + interpolation Hermite + jitter buffer | Multi-mondes/sharding horizontal multi-serveurs, détection anti-triche statistique avancée, chat vocal/texte |
| **Bots & Gamification** | 2 RoboPacers permanents côté serveur (`2.0 W/kg` et `3.0 W/kg`) avec aspiration, 1 segment chronométré (Sprint ou KOM) avec arche + classement de session, compteur XP & distance de base | IA tactique de course complète, événements/enclos catégories A–D, rubberbanding, boutique/garage complet multi-équipements |

---

## 2. Parcours Utilisateur End-to-End du MVP (Golden Path)

Un testeur doit pouvoir exécuter ce scénario complet sans crash ni contournement :

1. **Configuration Profil** : Renseigner son poids (kg), taille (cm), FTP (W) et FC max ; sauvegardé localement.
2. **Appairage Matériel** : Scanner en BLE, connecter un **Geoid VE200** (FTMS) et une ceinture cardio (HRS) — ou activer le *Mock Trainer* — avec affichage temps réel des watts/cadence/FC.
3. **Sélection de Parcours** : Choisir un parcours `.gpx` réel (ex. une boucle locale de 10–15 km avec du relief) ; le pipeline Map-to-3D génère la spline lissée, la route extrudée, le terrain et la végétation instanciée (ou recharge le cache en < 3 s).
4. **Mode Libre (SIM)** :
   - Pédaler sur la route 3D à 60+ FPS.
   - Ressentir les variations de pente fluides (sans à-coups) sur le Geoid VE200.
   - Rejoindre un **RoboPacer** (`2.5 W/kg`), observer la réduction de traînée (indicateur d'aspiration actif) et le décalage latéral fluide lors d'un dépassement.
   - Croiser au moins 1 autre joueur humain (ou 50 clients simulés en stress test) rendu de manière fluide via le serveur Rust.
   - Franchir l'arche d'un segment chronométré et voir son temps apparaître dans le classement de session.
5. **Mode Entraînement (ERG)** :
   - Charger un fichier `.zwo` (ex. échauffement 3 min + 3×1 min à 110% FTP).
   - Constater le passage automatique du Geoid VE200 en mode ERG, l'affichage des arches lumineuses sur la route et la réaction immédiate au biais ±10 %.
6. **Fin de Séance & Export** :
   - Arrêter la séance, consulter le résumé (distance, $D^+$, puissance moyenne, NP, TSS).
   - Exporter le fichier `.fit` sur disque et vérifier son import sans erreur dans un lecteur standard (Garmin Connect / Strava / FIT File Viewer).
7. **Preuve de Découplage (Swap Thème)** :
   - Basculer la configuration de `Theme_v1_Stylized` vers `Theme_Debug_Primitive` (ou un preset alternatif) et relancer le même parcours : **0 ligne de code modifiée**, fonctionnement identique.

---

## 3. Découpage en Jalons (Milestones) du MVP

| Jalon | Nom | Contenu clé | Phases couvertes | Critère de sortie |
| :---: | :--- | :--- | :--- | :--- |
| **M0** | **Socle & Swap** | Projet Unity URP, `.asmdef`, `IAssetCatalog` Addressables, Pooling, CI, structure Rust | Phase 01 | Scène de test 60 FPS, 0 B GC Alloc, swap 2 thèmes OK |
| **M1** | **Rouler en Solo** | Moteur physique 60 Hz + Mock Trainer + route spline de test + caméra + HUD de base | Phase 02 + socle Phase 05 | Simulation déterministe validée, 60 FPS, physique exacte à ±0.5% |
| **M2** | **Home-Trainer Réel** | BLE natif FTMS `0x1826` (SIM + ERG) + HRS `0x180D` + profil cycliste | Phase 03 (noyau) | 15 min de roulage sur Geoid VE200 sans déconnexion ni à-coup |
| **M3** | **Monde Réel (Map-to-3D)** | Import `.gpx`, DEM + lissage spline, OSM surface/forêt/eau/bâtiments, extrusion & instancing | Phase 04 (noyau) | Parcours `.gpx` réel de 15 km généré et roulable à 60+ FPS |
| **M4** | **Workout & Export** | Parseur `.zwo`, moteur ERG + biais ±10%, arches 3D, HUD complet, export `.fit` | Phase 05 (noyau) | Séance `.zwo` complète exécutée sur trainer + `.fit` validé |
| **M5** | **Multijoueur & Pacers** | Serveur Rust Tokio+QUIC, AoI 50 joueurs, Hermite interpolation, 2 RoboPacers, 1 segment + drafting | Phase 02 (drafting) + Phase 06 + Phase 07 (noyau) | Stress test 200 bots/clients connectés, 50 affichés à 60+ FPS, drafting opérationnel |

---

## 4. Budgets & Métriques d'Acceptation du MVP

| Catégorie | Métrique | Seuil d'acceptation MVP | Méthode de mesure |
| :--- | :--- | :--- | :--- |
| **Performance Client** | Framerate (1080p, Thème v1, 50 avatars) | ≥ **60 FPS** (1% low ≥ 45 FPS) | Unity Profiler sur machine cible |
| **Mémoire / GC** | Allocations managées en session | **0 B / frame** (`Update` & `FixedUpdate`) | Unity Profiler Deep / GC Alloc |
| **Rendu** | Draw calls totaux (scène + forêt instanciée) | ≤ **150 draw calls** | Unity Frame Debugger / Stats |
| **Physique** | Précision équilibre des forces vs calcul analytique | Erreur < **0.5 %** sur vitesse stabilisée | Tests unitaires NUnit + Cargo |
| **Parité C#/Rust** | Écart vitesse C# vs Rust sur 60 s de profil varié | < **0.01 m/s** | Suite de tests croisés CI |
| **Matériel BLE** | Latence commande pente/ERG sur Geoid VE200 | < **500 ms** ; reconnexion auto < **5 s** | Test réel sur home-trainer |
| **Map-to-3D** | Temps de génération (parcours 15 km, hors cache) | < **20 s** ; rechargement depuis cache < **3 s** | Chronométrage intégré |
| **Réseau Rust** | Tick serveur avec 500 bots simulés (AoI = 50) | Temps de tick < **5 ms** (pour 200 ms de budget) | Benchmark Rust + loadgen |
| **Export FIT** | Validité du fichier `.fit` généré | **0 erreur** dans Garmin FIT SDK / FitCSVTool | Validation automatisée |

---

## 5. Checklist de Validation Finale du MVP

- [ ] **M0** validé : Architecture découplée + swap de thème vérifié sans recompilation métier.
- [ ] **M1** validé : Physique déterministe 60 Hz + tests unitaires 100 % verts.
- [ ] **M2** validé : Session réelle Geoid VE200 (mode SIM + mode ERG + reconnexion BLE testée).
- [ ] **M3** validé : Import d'au moins 3 fichiers `.gpx` réels variés (plat, col, vallonné) générés proprement sans artefacts majeurs de spline ou de pente.
- [ ] **M4** validé : Séance `.zwo` complète avec arches 3D + fichier `.fit` exporté et validé par un outil externe.
- [ ] **M5** validé : Serveur Rust stable sur 30 min avec 200 clients simulés + 2 clients réels + 2 RoboPacers + 1 segment chronométré + drafting vérifié.
- [ ] **Zero-GC & 60 FPS** : Capture Profiler archivée prouvant `0 B GC Alloc` en roulage.
- [ ] **Rétrospective MVP** rédigée dans [00-roadmap-overview.md](docs/plan/00-roadmap-overview.md) avant d'ouvrir le chantier V1.
