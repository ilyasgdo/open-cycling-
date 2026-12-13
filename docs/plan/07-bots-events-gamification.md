# Phase 07 — Bots, RoboPacers, Segments, Événements & Gamification

> **Référence SPEC** : Section 7  
> **Jalon associé** : M5 (Pacers & Segment MVP) puis V1 Complète  
> **Prérequis** : Phases 05 et 06 `✅ Validé`

---

## 1. Objectif de la phase

Donner vie au monde virtuel et maximiser la rétention grâce aux **RoboPacers permanents**, à une **IA tactique de course**, aux **segments chronométrés** (Sprints, KOM/QOM, Tours) avec classements et maillots distinctifs, aux **événements structurés** (départs synchronisés, catégories A–D, CLM, sorties en groupe avec élastique) et à un système de **progression / garage virtuel** ayant un impact réel dans le moteur physique.

---

## 2. Livrables attendus

1. Crate Rust `velo-bots` : **RoboPacers** permanents (`1.5`, `2.0`, `2.5`, `3.0`, `3.5`, `4.5 W/kg`) + bulle de proximité et **multiplicateur d'XP** ; **IA tactique de course** (`Rouleur`, `Grimpeur`, `Sprinteur`) avec gestion de l'énergie $W'$.
2. Système de **Segments & Classements** : détection sous-frame au franchissement d'arches, leaderboards (session / PR / absolu) et **maillots distinctifs virtuels**.
3. Système d'**Événements & Courses** : enclos de départ synchronisés, catégories A–D, Contre-la-montre (sans drafting) et sorties en groupe avec **élastique (*rubberbanding*)**.
4. Système de **Progression & Garage Virtuel** : XP (distance, $D^+$, multiplicateur pacer), monnaie virtuelle, boutique et équipement de cadres/roues/casques/tenues modifiant réellement masse et $C_d A$.

---

## 3. Tâches détaillées à réaliser

### 3.1 RoboPacers Permanents & Multiplicateur d'XP `[MVP]` / `[V1]`
- [x] `[MVP]` / `[V1]` **RoboPacers côté serveur** (`velo-bots` + `velo-server/src/world.rs`) :
  - Spawn automatique des 6 RoboPacers permanents (`1.5`, `2.0`, `2.5`, `3.0`, `3.5`, `4.5 W/kg`).
  - Allure dynamique naturelle (+5–10 % en côte, -5–10 % en descente).
  - Balise visuelle distinctive (`JerseyKind.RoboPacerBeacon` / `SegmentAndPacerVisualController`).
- [x] `[MVP]` **Bulle Pacer & Multiplicateur d'XP** (`PacerBubbleTracker` Rust & `PacerBubbleState` C#) :
  - Zone `[-10 m, +20 m]` autour de $s_{\text{pacer}}$, montée `x1.0 → x1.2 → x1.5 → x2.0 → x2.5` et fenêtre de grâce de 10 s avant décroissance.

### 3.2 IA Tactique de Course `[V1]`
- [x] Modèle d'énergie anaérobie **CP / $W'$** (équation différentielle Skiba avec hystérésis anti-chatter et plafond strict à CP si $W'$ épuisé).
- [x] 3 profils tactiques dans `velo-bots` : **Rouleur**, **Grimpeur**, **Sprinteur** (attaque en bosse ≥ 5 %, sprint maximal dans les 500 derniers mètres).
- [x] `create_tactical_race_bots` & `AuthoritativeWorld::spawn_tactical_bots` pour peupler les courses selon la catégorie A–D.

### 3.3 Segments Chronométrés, Classements & Maillots Distinctifs `[MVP]` / `[V1]`
- [x] `[MVP]` Métadonnées `SegmentDefinition` (`shared/segments.json`, Rust `segments.rs`, C# `GamificationModels.cs`).
- [x] `[MVP]` Détection sous-frame par **interpolation linéaire** entre $s(t-\Delta t)$ et $s(t)$ côté serveur et client (`SegmentTimerEngine`, précision `< 0.005 s`).
- [x] `[MVP]` Arches 3D (`Arch_Sprint`, `Arch_KOM`, `Arch_StartFinish` via `IAssetCatalog` dans `SegmentAndPacerVisualController`) + état chronomètre live (`LiveSegmentTimingState`).
- [x] `[MVP]` / `[V1]` Classement glissant 60 min + PR + All-Time + **Maillots distinctifs** (Vert Sprint, Pois KOM/QOM, Jaune Tour) propagés via `RiderMetadata.jersey_asset_id` et appliqués en Zero-GC via `MaterialPropertyBlock`.

### 3.4 Événements, Courses & Rubberbanding `[V1]`
- [x] `EventManager` serveur (`velo-server/src/events.rs`) et `StartingPenState` / `EventScheduleEntry` client.
- [x] **Enclos de départ synchronisé** : échauffement sur place puis relâchement simultané à `countdown == 0`.
- [x] **Catégories de puissance A–D** (`A ≥ 4.0`, `B 3.2–3.99`, `C 2.5–3.19`, `D < 2.5 W/kg`) avec anti-sandbagging (`enforce_categories`).
- [x] **Contre-la-montre individuel (TT)** : départs échelonnés (15–30 s) et drafting désactivé serveur & client.
- [x] **Rubberbanding** (`compute_rubberband_power_delta_watts`) : maintien en peloton d'un coureur à 1.5 W/kg et d'un coureur à 4.0 W/kg (pédalage > 0.5 W/kg requis).

### 3.5 Progression, Monnaie Virtuelle & Garage Physique `[MVP]` / `[V1]`
- [x] `[MVP]` **XP & Niveaux** (`ProgressionAndGarageService`) : km + $D^+$ + bonus workout + multiplicateur RoboPacer (`0 B GC Alloc`).
- [x] `[V1]` **Monnaie Virtuelle** générée selon les kJ réels + dénivelé + multiplicateur pacer.
- [x] `[V1]` **Garage Virtuel** (`shared/gear_catalog.json`, `BuiltInGearCatalog`, `ProgressionAndGarageService`) : 10 équipements (cadres Aéro/Grimpeur/TT/Gravel, roues Deep/Lightweight/Standard, casque, tenue) modifiant à la fois les visuels (`AssetId`) et la physique 60 Hz (`MassKg`, `CdA`, `IsTimeTrial`).

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Les 6 RoboPacers tournent en continu dans `AuthoritativeWorld`, modulent leur puissance en côte/descente et déclenchent le multiplicateur d'XP `x1.0 → x2.5` avec grâce de 10 s (`velo-bots` 3/3 PASS + Unity `PacerBubbleAndProgression_ScalesXpMultiplierAndCurrency_ZeroGc` PASS).
- [x] Le chronométrage de segment est cohérent entre client et serveur (**précision `< 0.005 s`** < 0.05 s) et met à jour le classement temps réel + maillots distinctifs (`velo-server/segments` PASS + Unity `SegmentTimer_SubFrameAccuracy_Leaderboard_Jerseys_AndZeroGc` PASS).
- [x] `[V1]` Course 30 bots IA (Rouleur / Grimpeur / Sprinteur) + 6 RoboPacers : comportements distincts vérifiés (Grimpeurs > +25 % W/kg en bosse 8 %, Sprinteurs > +50 % W dans les 300 derniers mètres) et réserve $W'$ strictement respectée (`tactical_bots_exhibit_distinct_profiles_and_strictly_obey_w_prime` PASS).
- [x] `[V1]` Enclos de départ synchronisé, enforcement catégories A–D et TT échelonné sans drafting validés côté Rust et Unity.
- [x] `[V1]` *Rubberbanding* : sur 120 s à 60 Hz, un cycliste à `1.5 W/kg` et un cycliste à `4.0 W/kg` restent groupés à `< 25 m` (`rubberbanding_keeps_1_5_wkg_and_4_0_wkg_riders_grouped_together` PASS).
- [x] `[V1]` Impact physique du Garage à puissance égale (`250 W`, 90 s dans `CyclistPhysicsSolver`) :
  - **Plat 0 %** : Vélo Aéro **`39.38 km/h`** vs Vélo Grimpeur **`36.71 km/h`** (**`+2.67 km/h`**).
  - **Côte 10 %** : Vélo Grimpeur **`10.83 km/h`** vs Vélo Aéro **`10.56 km/h`** (**`+0.27 km/h`**).
- [x] Aucune régression de performance : Unity EditMode **59 / 59 PASS** (`0.209 s`), **`GC.Alloc = 0 B`** sur `ProgressionAndGarageService` et `SegmentTimerEngine`, Rust **19 / 19 PASS**, 100 bots IA `< 0.1 ms/tick`.

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | RoboPacers opérationnels 24/7 avec drafting + multiplicateur XP | **OUI** | `velo-bots` 3/3 + `world::robopacers_and_30_tactical_bots` + Unity `PacerBubble` (`x1.0→x2.5`, `0 B GC`) |
| 2 | Segments chronométrés + arches 3D + classement session fonctionnels | **OUI** | Précision `< 0.005 s` (Rust & C#), `SegmentAndPacerVisualController` via `IAssetCatalog` |
| 3 | `[V1]` IA tactique (3 profils) + enclos de départ + TT + rubberbanding validés | **OUI** | `velo-bots` + `velo-server/events` (30 bots CP/$W'$, pen sync, TT sans draft, rubberband `< 25 m`) |
| 4 | `[V1]` Maillots distinctifs synchronisés visuellement en multijoueur | **OUI** | `RiderMetadata.jersey_asset_id` (Vert/Pois/Jaune) + `MaterialPropertyBlock` Zero-GC |
| 5 | `[V1]` Garage virtuel modifie à la fois les visuels (`AssetId`) et la physique | **OUI** | Unity `VirtualGarage_ModifiesVisualAssetIdsAndRealPhysics`: Aéro `+2.67 km/h` plat, Grimpeur `+0.27 km/h` à 10 % |

### 4.3 Journal de Feedback & Rétrospective de la Phase 07
- **Statut de la phase** : ✅ Validé
- **Date de complétion** : 2026-12-02
- **Ce qui a été réalisé** :
  - **Bots** : 6 RoboPacers permanents (`1.5–4.5 W/kg`) + générateur de pelotons tactiques (`Rouleur` / `Grimpeur` / `Sprinteur`) avec modèle Skiba CP/$W'$ et hystérésis anti-chatter.
  - **Segments & Événements** : 3 segments de référence (`shared/segments.json`), chronométrage sous-frame `< 0.005 s`, leaderboards 60 min + PR + All-Time, maillots Vert/Pois/Jaune, enclos de départ, catégories A–D, TT et rubberbanding.
  - **Garage & Progression** : catalogue 10 équipements (`shared/gear_catalog.json`), XP/niveaux, monnaie effort kJ, impact physique et visuel (`AssetId`).
- **Métriques mesurées** :
  - Coût CPU serveur par 100 bots IA : **`< 0.1 ms / tick`** (`cpu_cost_for_100_tactical_bots_is_sub_millisecond` PASS)
  - Précision chrono segment : **`< 0.005 s`** (cible < 0.05 s)
  - Écart vitesse vélo Aéro vs Grimpeur (@ 250 W) : **`+2.67 km/h`** sur le plat (Aéro) · **`+0.27 km/h`** en côte 10 % (Grimpeur)
- **Retour gameplay / équilibrage** :
  - L'ajout d'une hystérésis sur la réserve $W'$ des sprinteurs (engagement > 3 000 J, maintien jusqu'à 400 J) supprime tout micro-sprint erratique une fois épuisé.
- **Bugs / Dettes identifiés** :
  - Persistance PostgreSQL/SQLite des classements All-Time et inventaires joueurs à brancher lors du déploiement backend cloud.
- **Action suivante** : Mettre à jour [00-roadmap-overview.md](00-roadmap-overview.md) puis démarrer la [Phase 08](08-v2-photoreal-polish-qa.md) (V2 Photoréaliste & Release).
