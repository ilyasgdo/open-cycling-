# SPEC.md — Spécification Maître Technique & Fonctionnelle

> **Statut** : Référence Maître v1.0  
> **Projet** : Simulateur de cyclisme indoor 3D modulaire, Map-to-3D & multijoueur massif

---

## 0. Synthèse de la stack technique

| Module | Technologie cible | Contrainte clé |
| :--- | :--- | :--- |
| **Client 3D** | Unity (URP + C#) | Jobs/Burst, GPU Instancing, Object Pooling (Zero-GC) |
| **Pipeline Assets** | Unity Addressables + ScriptableObjects | Architecture découplée pour swap Low-Poly (v1) → Photoréaliste (v2) |
| **Map-to-3D** | API Elevation (DEM) + Overpass (OSM) + Carte 2D | Génération de Splines 3D continues ($C^1/C^2$) + extrusion procédurale |
| **Matériel** | BLE natif (FTMS `0x1826`, CPS `0x1818`, HRS `0x180D`, CSC `0x1816`) + ANT+ FE-C | Contrôle bidirectionnel SIM/ERG précis (référence : Geoid VE200) |
| **Serveur Réseau** | Rust (Tokio + UDP/QUIC ou WebSockets binaires) | Autoritaire, AoI (50–100 joueurs visibles sur 5 000+), sérialisation binaire |
| **Données & Écosystème** | Garmin FIT SDK + API Strava + Parseurs `.zwo`/`.mrc`/`.erg` | Export `.fit` binaire complet, synchronisation OAuth Strava |

---

## 1. Architecture Unity et pipeline 3D modulaire (swap d'assets)

L'architecture doit séparer strictement la simulation de l'affichage afin de démarrer avec un rendu stylisé léger (type Zwift) et de basculer plus tard vers des assets photoréalistes sans réécrire le code métier.

### 1.1 Découplage Simulation / Rendu
- Le cœur du jeu (physique, position sur la route, drafting, réseau) manipule **uniquement des données pures** :
  - Abscisse curviligne $s$ (mètres le long de la spline)
  - Décalage latéral $d$ (mètres depuis l'axe central de la chaussée)
  - Vitesse $v$ (m/s)
  - Puissance $P$ (watts), cadence, fréquence cardiaque, pente $\theta$
- Les objets 3D (GameObjects, Transforms, Animators, MeshRenderers) sont de **simples observateurs** (couche Présentation) lisant un snapshot d'état immuable ou un buffer natif.
- La simulation peut s'exécuter en mode **headless** (sans UnityEngine.Render/MonoBehaviour) pour les tests unitaires déterministes et la parité avec le serveur Rust.

### 1.2 Catalogue d'assets abstraits (Addressables + ScriptableObjects)
- **Aucun prefab, mesh ou matériau n'est référencé en dur** dans le code métier ou procédural.
- Chaque élément visuel possède un **identifiant logique** (`AssetId` enum / clé typée), par exemple :
  - `Road_Asphalt`, `Road_Cobblestone`, `Road_Gravel`, `Road_Bridge`, `Road_Tunnel`
  - `Env_Tree_Pine`, `Env_Tree_Oak`, `Env_Rock_Alpine`, `Env_Building_Rural`, `Env_Building_Urban`, `Env_Water_Surface`, `Env_Guardrail`, `Env_Spectator`
  - `Bike_Frame_Aero`, `Bike_Frame_Climber`, `Bike_Wheel_Deep`, `Avatar_Rider`
  - `UI_Arch_Interval`, `UI_Arch_Sprint`, `UI_Arch_KOM`
- Un `ThemeCatalogSO` (ScriptableObject) mappe chaque identifiant logique vers des `AssetReference` Addressables :
  - **Thème v1 (Stylisé / Low-Poly)** : Shaders URP légers, éclairage directionnel simple, géométrie basse densité pour tourner à **60+ FPS** sur n'importe quel PC/Mac/tablette.
  - **Thème v2 (Photoréaliste)** : Remplacement des prefabs, matériaux PBR, végétation haute densité et profil d'éclairage avancé par **simple changement de profil** de thème actif.

### 1.3 Optimisation maximale
- **Unity Jobs System + Burst Compiler** : Exécution multithreadée (avec `NativeArray` / `NativeList` / `Unity.Mathematics`) des calculs de splines, d'aspiration (drafting) et d'interpolation des pelotons.
- **GPU Instancing (`Graphics.RenderMeshInstanced`)** : Rendu groupé en un nombre minimal de draw calls pour les milliers d'arbres, rochers, poteaux et spectateurs.
- **Zéro allocation mémoire (Zero-GC)** :
  - Object Pooling systématique pour les avatars proches, étiquettes HUD, particules et éléments d'interface.
  - **0 octet alloué** sur le tas managé (GC Alloc = 0 B) dans `Update`, `FixedUpdate` et `LateUpdate`.

---

## 2. Génération procédurale 3D depuis une carte réelle (Map-to-3D)

Le système permet de créer n'importe quel parcours du monde réel et de le transformer automatiquement en environnement 3D roulable.

### 2.1 Sélection et tracé du parcours
- Interface carte 2D interactive (Mapbox / Leaflet / OpenStreetMap) permettant :
  - De poser des points de passage (waypoints) avec routage automatique sur route cyclable (OSRM / Valhalla / GraphHopper).
  - L'import direct de fichiers `.gpx` et `.fit`.
- Prévisualisation du profil altimétrique, distance totale, dénivelé positif ($D^+$), pente max/moyenne et revêtements détectés.

### 2.2 Extraction des données réelles via API
- **Topographie et dénivelé (DEM)** : Récupération de l'altitude précise point par point (API Copernicus / SRTM / Mapbox Terrain-RGB) pour le tracé et une **zone tampon de 2 km** autour de la route.
- **Données vectorielles (OpenStreetMap / Overpass API)** : Extraction des attributs de route et de décor :
  - Revêtement (`surface`: `asphalt`, `cobblestone`, `gravel`, `concrete`, etc.)
  - Largeur de chaussée (`width`, `lanes`, `highway`)
  - Ouvrages (`bridge`, `tunnel`)
  - Environnement (`waterway`, `natural=water`, `natural=wood`, `landuse=forest`, `landuse=residential`, `building`, barrières)
- Mise en cache locale des parcours générés (format paquet de parcours sérialisé) pour éviter de solliciter les APIs à chaque session.

### 2.3 Construction du monde 3D
- Conversion des coordonnées GPS (WGS84 lat/lon/alt) en **repère cartésien local** (projection ENU centrée sur l'origine du parcours pour éviter les imprécisions flottantes).
- Génération d'une **Spline 3D lissée** (Catmull-Rom / Bézier cubique) garantissant une **dérivée de pente continue** (filtrage du bruit DEM) afin d'éviter tout à-coup mécanique sur le home-trainer.
- **Extrusion de la route** : Génération procédurale du maillage de la route le long de la spline avec UV propres, dévers/largeur dynamique et matériaux mappés selon le revêtement réel via le catalogue d'assets.
- **Terrain et biomes** :
  - Génération du relief environnant (maillage adaptatif LOD découpé en tuiles, cousu sans couture avec le talus de la route).
  - Placement procédural des éléments de décor (forêts, bâtiments, barrières, plans d'eau) piloté par les polygones OSM et instancié via les IDs du catalogue modulaire + GPU Instancing.

---

## 3. Connexion matérielle et profil cycliste (Geoid VE200)

### 3.1 Communication capteurs native (BLE + ANT+)
- **Bluetooth Low Energy (BLE) multiplateforme** (Windows, macOS, iOS, Android) via couche d'abstraction native avec :
  - Scan filtré par UUID de services standards.
  - **Reconnexion automatique** transparente en cas de micro-coupure (< 3 s sans interrompre la séance).
  - Simulateur matériel logiciel intégré (Mock Trainer) pour le développement et les tests automatisés sans trainer physique.
- **Profil FTMS (`0x1826` - Fitness Machine Service)** :
  - Lecture haute fréquence (1 à 4 Hz) via `Indoor Bike Data (0x2AD2)` : puissance instantanée (W), cadence (rpm), vitesse roue (km/h).
  - Envoi des commandes via `Fitness Machine Control Point (0x2AD9)` (avec gestion `Request Control 0x00`, `Start/Resume 0x07`, Indications d'acquittement `0x80`) :
    - **Mode SIM (`0x11` Indoor Bike Simulation Parameters)** : envoi en temps réel de la pente exacte (%), du coefficient de roulement ($C_{rr}$), du coefficient aérodynamique ($C_w$) et du vent de face.
    - **Mode ERG (`0x05` Set Target Power)** : imposition d'une puissance cible fixe en watts pendant les entraînements.
  - Validation matérielle prioritaire sur **Geoid VE200** (gestion des latences de réponse, lissage et limites de couple/pente).
- **Profils complémentaires** :
  - **CPS (`0x1818` Cycling Power Service)** : support des capteurs de puissance externes (pédales/pédalier) avec fonction **Power Match** (boucle PID ajustant la cible ERG du trainer selon les watts mesurés par le capteur de puissance externe).
  - **HRS (`0x180D` Heart Rate Service)** : ceintures et brassards cardio.
  - **CSC (`0x1816` Cycling Speed and Cadence)** : capteurs cadence/vitesse dédiés.
  - **ANT+ FE-C** sur ordinateur (Windows/macOS via dongle USB ANT+).

### 3.2 Données physiologiques et matériel virtuel
- **Profil utilisateur** : poids du cycliste ($m_{\text{rider}}$ en kg), taille (cm), FTP (W), FC max, FC repos, zones d'entraînement (puissance Coggan Z1–Z7 et FC Z1–Z5).
- **Matériel virtuel (Garage)** : prise en compte de la masse du vélo ($m_{\text{bike}}$ en kg), du coefficient aérodynamique ($C_d A$ en $\text{m}^2$) du cadre et des roues équipés dans le moteur physique.

---

## 4. Moteur physique déterministe et aspiration (Drafting)

### 4.1 Résolution physique à pas fixe (`FixedUpdate` à 60 Hz, $\Delta t = 1/60\text{ s}$)
- Calcul déterministe de la vitesse virtuelle $v$ en résolvant l'équilibre des forces longitudinales :
  - Force motrice : $F_{\text{drive}} = \frac{\eta \cdot P}{\max(v, v_{\min})}$ (avec rendement de transmission $\eta \approx 0.975$ et gestion de démarrage depuis $v = 0$).
  - Gravité : $F_{\text{grav}} = m_{\text{total}} \cdot g \cdot \sin(\arctan(\text{grade}))$.
  - Frottement de roulement : $F_{\text{roll}} = C_{rr}(\text{surface}) \cdot m_{\text{total}} \cdot g \cdot \cos(\arctan(\text{grade}))$.
  - Traînée aérodynamique : $F_{\text{aero}} = \frac{1}{2} \rho \cdot (C_d A_{\text{eff}}) \cdot (v + v_{\text{wind}})^2 \cdot \text{sign}(v + v_{\text{wind}})$ (avec $\rho$ ajusté à l'altitude si souhaité).
  - Inertie (masse totale + inertie rotationnelle des roues) : $a = \frac{F_{\text{drive}} - F_{\text{grav}} - F_{\text{roll}} - F_{\text{aero}}}{m_{\text{eff}}}$, intégration semi-implicite / RK2 déterministe.
- Comportements cyclistes réalistes :
  - Relances progressives réalistes.
  - **Position aéro (supertuck)** automatique en descente lorsque $v > 57\text{ km/h}$, pente $< -3\%$ et cadence $= 0$ (réduction $C_d A$).
  - **Freinage automatique** dans les virages serrés basé sur le rayon de courbure de la spline et la vitesse limite de sécurité.

### 4.2 Mécanique d'aspiration (Drafting) dynamique
- Exécutée en **Unity Jobs + Burst** sur l'ensemble des coureurs proches (joueurs + bots).
- Détection spatiale des coureurs situés dans un cône frontal :
  - Distance longitudinale : $0.5\text{ m} \le \Delta s \le 12\text{ à }15\text{ m}$ devant.
  - Écart latéral : $|\Delta d| \le 1.5\text{ m}$.
- Calcul du facteur de réduction de traînée :
  - Jusqu'à **25 à 35 %** d'économie de puissance aérodynamique dans la roue directe (décroissance continue avec la distance et le décalage latéral).
  - **Cumul en peloton (blob effect)** : prise en compte de plusieurs coureurs en amont avec plafond réaliste pour reproduire la vitesse supérieure d'un peloton organisé.
- **Placement latéral automatique** : steering doux sur la chaussée pour se glisser naturellement dans la roue d'un coureur plus lent/égal, se décaler pour dépasser proprement sans collision bloquante (pas de blocage rigide entre avatars).

---

## 5. Entraînement, planification et télémétrie

### 5.1 Éditeur et lecteur de séances (Workouts)
- Import/export natif des formats standards **`.zwo`** (Zwift XML), **`.mrc`** (% FTP) et **`.erg`** (watts absolus).
- Créateur visuel d'entraînements :
  - Blocs supportés : échauffement progressif (rampe montante), récupération (rampe descendante), intervalles par blocs (SteadyState), intervalles répétés (IntervalsT), blocs libres (FreeRide en mode SIM), objectifs de cadence (rpm) et messages texte horodatés.
  - Tests FTP intégrés : **Test Rampe** et **Test 20 min** (calcul automatique de la nouvelle FTP en fin de test).
- Exécution en séance :
  - Pilotage automatique du home-trainer en mode **ERG** (ou SIM sur les blocs libres).
  - Ajustement rapide de l'intensité en direct (**±10 %** de biais FTP par pas de 1 %, clavier/UI).
  - Pause, saut de bloc (`Skip`), détection d'étoiles de réussite par bloc.
  - **Arches lumineuses 3D** sur la route matérialisant le début et la fin de chaque intervalle (code couleur par zone de puissance).

### 5.2 Planification et suivi de charge
- Calendrier d'entraînement multi-semaines (assignation de séances, plans structurés, historique des sorties).
- Calcul automatique des métriques physiologiques :
  - Normalized Power (NP), Intensity Factor (IF), Training Stress Score (TSS), kilojoules (kJ).
  - Courbe de forme (CTL / Fitness, ATL / Fatigue, TSB / Form).

### 5.3 HUD télémétrique temps réel (Zero-GC)
- Puissance instantanée et moyennée sur 3 s (W), W/kg (code couleur par zone FTP).
- Cadence (rpm), fréquence cardiaque (bpm + code couleur par zone FC).
- Vitesse (km/h), distance parcourue (km), dénivelé positif ($D^+$ en m), pente actuelle (%), temps écoulé.
- **Profil altimétrique dynamique** à venir (mini-carte + dénivelé des prochains kilomètres avec position des arches/segments).
- **Liste des coureurs proches** (Nearby Riders) : nom, drapeau, écart en secondes, puissance en W/kg, indicateur d'aspiration/événement.

### 5.4 Export et écosystème
- Génération d'un fichier binaire **Garmin `.fit`** complet en fin de séance :
  - Enregistrements 1 Hz : timestamp, coordonnées GPS (réelles du parcours Map-to-3D), altitude, distance, vitesse, puissance, cadence, fréquence cardiaque, température/pente.
  - Messages `lap` (intervalles / tours) et `session` (résumé NP/IF/TSS/D+).
- **Synchronisation Strava** via OAuth 2.0 (upload automatique de l'activité `.fit` en fin de sortie, gestion du refresh token et file de réessai hors-ligne).

---

## 6. Architecture réseau autoritaire en Rust et multijoueur massif

### 6.1 Backend temps réel haute performance en Rust
- Serveur développé en **Rust** (`tokio` + transport binaire compact sur **QUIC/quinn** ou **UDP fiable/non-fiable** avec fallback WebSocket binaire).
- Protocole binaire strictement versionné (en-tête fixe + payload compact sérialisé, ex. `bincode` / `postcard` / encodage bit-packed maison pour < 48 octets par tick joueur).
- **Validation autoritaire** :
  - Le client envoie ses données capteurs brutes (puissance, cadence, FC, inputs de virage/changement d'itinéraire) et son état prédit.
  - Le serveur exécute le même modèle physique (ou valide les bornes de vitesse/accélération) : filtrage des pics aberrants, détection de valeurs physiologiquement impossibles (ex. > 25 W/kg soutenu, téléportation), et fait autorité sur $(s, d, v)$ et les temps de segments/courses.

### 6.2 Partitionnement spatial (Area of Interest — AoI)
- Découpage des cartes en cellules spatiales / **segments de spline indexés** (buckets le long de $s$ par tranche de 50–100 m).
- Filtrage serveur pour chaque client : envoi uniquement des **50 à 100 cyclistes les plus proches** (priorité : joueurs dans le cône de drafting, groupe de course, amis, puis proximité spatiale), même si **5 000+ joueurs** roulent sur le même monde.
- Bande passante client et charge GPU bornées et constantes quelle que soit la population totale.

### 6.3 Fluidité visuelle et résilience réseau
- Fréquence réseau : envoi des états à **4–5 Hz** (toutes les 200–250 ms).
- **Prédiction locale immédiate** (Client-Side Prediction) pour le joueur local + réconciliation douce en cas d'écart serveur (sans téléportation brutale).
- **Interpolation cubique (Hermite spline)** sur $s(t)$ et $d(t)$ avec **tampon de gigue (jitter buffer)** adaptatif (150–250 ms) pour un rendu parfaitement fluide des autres avatars.

---

## 7. Bots, Pacers, segments et gamification

### 7.1 Bots et RoboPacers
- **RoboPacers permanents** : bots serveur roulant 24/7 en boucle à puissance/W/kg calibrée (ex. `1.5 W/kg`, `2.5 W/kg`, `3.5 W/kg`, `4.5 W/kg`) avec modulation légère en côte/descente pour une allure naturelle.
  - Offrent une aspiration constante et un **multiplicateur d'XP** croissant (x1.0 → x1.2 → x1.5 → x2.0 → x2.5) tant que le joueur reste dans la bulle de proximité du pacer.
- **IA de course** : bots dotés de profils tactiques (`Rouleur`, `Grimpeur`, `Sprinteur`) avec jauge d'énergie anaérobie ($W'$), capables de s'abriter dans le peloton, d'attaquer en ascension, de combler un écart et de lancer le sprint final.

### 7.2 Segments et classements
- Définition de segments chronométrés sur les parcours : **Sprints**, **Ascensions KOM/QOM**, **Tours complets (Laps)**.
- Détection précise au franchissement des arches (interpolation sous-frame du temps de passage).
- Classements temps réel : session active (dernière heure), record personnel (PR), record absolu (All-Time).
- Attribution automatique d'un **maillot distinctif virtuel** (vert sprint, à pois KOM, jaune leader) porté par l'avatar du détenteur tant qu'il reste en tête.

### 7.3 Événements et courses
- Enclos de départ synchronisés (compte à rebours, home-trainer bloqué avant le départ puis relâchement synchrone).
- Courses classées par **catégories de puissance** (A, B, C, D selon W/kg FTP / CP).
- **Contre-la-montre individuels (TT)** : départs échelonnés, drafting désactivé.
- **Sorties en groupe (Group Rides)** avec option **élastique (rubberbanding)** maintenant le peloton groupé quel que soit le niveau de puissance des participants.

### 7.4 Progression et garage virtuel
- **XP** gagnée selon la distance, le dénivelé ($D^+$), les bonus de segments, séances terminées et multiplicateur RoboPacer → montée de niveaux.
- **Monnaie virtuelle** générée par l'effort (watts × temps / kJ + bonus côte/pacer).
- **Garage virtuel** : achat et équipement de cadres, paires de roues, casques et tenues. Chaque cadre et roue possède un **poids** et un **$C_d A$** propres qui alimentent directement le moteur physique.
