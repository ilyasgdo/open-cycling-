# Phase 09+ — Plan d'Amélioration VELO (V2.5 → V3 : Réalisme, Carte Interactive, Profil & Stats Avancées)

> **Objectif** : Transformer la base technique validée (Phases 01–08, `VELO.app` macOS + serveur Rust 5 000+ joueurs) en un simulateur cycliste visuellement bluffant, personnalisable et complet au quotidien sur **Geoid VE200**.  
> **Contrainte architecturale conservée** : Découplage strict (`AssetId` + `IAssetCatalog`), `0 B GC Alloc` sur les hot loops, parité physique C# ↔ Rust `< 0.01 m/s`.

---

## Vue d'ensemble des 6 Chantiers Prioritaires

```mermaid
flowchart LR
    A["1. Profil Cycliste\n(Poids, Taille, FTP, Zones)"] --> B["2. Stats & HUD Pro\n(NP/TSS, Graphe, Profil 3D, Post-Ride)"]
    C["3. Éditeur Carte 2D\n(Tracer -> DEM/OSM -> 3D)"] --> D["4. Assets Photoréalistes\n(Vélos/Avatars animés, Terrain Triplanar, Météo)"]
    B --> E["5. Immersion & Gameplay\n(Caméras, Audio, HoloReplay, Companion)"]
    D --> E
    E --> F["6. Polish Produit macOS\n(Icône, DMG, Strava live, Courses 3D)"]
```

| Priorité | Chantier | Impact Utilisateur | Modules VELO concernés |
| :---: | :--- | :---: | :--- |
| **P0** | **1. Profil Cycliste complet In-Game** (poids, taille, FTP, FC, difficulté trainer) | ⭐⭐⭐⭐⭐ | `CyclistProfileData`, `MainRideController`, `ZwiftStyleMenuUI`, `velo-protocol` |
| **P0** | **2. Carte Interactive → Calcul Terrain 3D** (tracer sur carte + DEM/OSM réels) | ⭐⭐⭐⭐⭐ | `RoutePlanner2DService`, `DemElevationService`, `OsmOverpassService`, `MapTo3DWorldBuilder`, `ZwiftStyleMenuUI` |
| **P0** | **3. Assets & Rendu Vraiment Photoréalistes** (vélos/cyclistes animés, terrain PBR triplanar, végétation LOD, ciel/météo) | ⭐⭐⭐⭐⭐ | `Theme_v2_Photoreal` (Addressables), `RiderVisualObserver`, `TerrainLodGenerator` |
| **P1** | **4. Stats Avancées, HUD Pro & Post-Ride Analytics** (NP/IF/TSS, graphe live, drafting W, Power Curve, PMC, `.fit`/Strava) | ⭐⭐⭐⭐ | `TelemetryHudController`, `TrainingMetricsCalculator`, `ActivityRecorder`, `FitActivityExporter`, `StravaSyncService` |
| **P1** | **5. Immersion, Audio, Caméras & HoloReplay** (vue guidon, son surface/vent, fantôme PR, Workout visuel) | ⭐⭐⭐⭐ | `MainRideController`, `SegmentTimerEngine`, `WorkoutArchRenderer`, nouveau `Velo.Presentation.Audio` |
| **P2** | **6. Companion Web/Mobile, Social & Packaging Pro** (télécommande smartphone Wi-Fi, Ride On, DMG macOS) | ⭐⭐⭐ | `velo-server` (HTTP/WS Companion), `scripts/build_release.sh` |

---

## Chantier 1 — Profil Cycliste Complet In-Game `[P0]`

Actuellement, le profil est fixé à `74 kg / 260 W` dans `MainRideController.cs`. Le modèle `CyclistProfileData.cs` existe déjà mais n'est pas encore éditable ni persisté dans l'UI.

### Fonctionnalités à implémenter
- **Nouvel onglet `PROFIL` dans `ZwiftStyleMenuUI`** (sauvegardé automatiquement en JSON dans `Application.persistentDataPath/velo_profile.json`) :
  - **Identité** : Pseudo, Nationalité / Code pays (`FR`, `BE`, `CH`…), Couleur de maillot par défaut.
  - **Physiologie (impact direct dans la physique 60 Hz & le serveur Rust)** :
    - **Poids (kg)** (`35–160 kg`, précision `0.1 kg`) → recalcule en direct les **W/kg**, la gravité en montée et la catégorie de course A–D.
    - **Taille (cm)** (`130–220 cm`) → ajuste dynamiquement la surface frontale $C_d A$.
    - **FTP (W)** → recalcule les 7 zones Coggan (`Z1–Z7`) et toutes les puissances cibles des Workouts ERG.
    - **FC Max & FC Repos (bpm)** → recalcule les 5 zones cardiaques (`Z1–Z5`).
  - **Réglages Home-Trainer (Geoid VE200)** :
    - **Difficulté Trainer (`0 % → 100 %`)** (ex. `50 %` pour adoucir les pentes > 10 % tout en gardant la vitesse virtuelle réaliste).
    - **Unités** : Métrique (`km/h`, `kg`, `m`) ou Impérial (`mph`, `lbs`, `ft`).
  - **Détection automatique d'augmentation de FTP** en fin de sortie (si meilleure moyenne 20 min × 0.95 > FTP actuel → popup de mise à jour).

---

## Chantier 2 — Tracer un Parcours sur une Carte Interactive & Calcul Automatique du Terrain 3D `[P0]`

Les briques backend de la Phase 04 (`RoutePlanner2DService`, `DemElevationService`, `OsmOverpassService`, `RoadSpline3D`, `TerrainLodGenerator`) existent déjà ; il faut les connecter à une **vraie interface Carte 2D cliquable** dans le jeu et activer les APIs réelles (avec cache disque hors-ligne).

### Fonctionnalités à implémenter
1. **Éditeur de Carte 2D In-Game (onglet `CRÉER UN PARCOURS`)** :
   - Affichage de vraies **tuiles OpenStreetMap / OpenTopoMap** (`UnityWebRequestTexture` + cache local des tuiles) avec **Zoom (+/- / molette)**, **Pan (glisser)** et **Recherche de lieu** (API Nominatim : ex. *"Alpe d'Huez"*, *"Mont Ventoux"*, *"Paris"*).
   - **Placement de points au clic** (`Départ`, `Waypoints`, `Arrivée` + bouton `Fermer en boucle` / `Annuler dernier point` / `Effacer`).
   - **Routage vélo automatique** via **OSRM public / OpenRouteService** : trace la vraie route cyclable entre les points cliqués.
2. **Calcul automatique du relief & des biomes (Map-to-3D réel)** :
   - **Relief réel (DEM)** : téléchargement des tuiles d'élévation **AWS Terrarium / MapTiler Terrain-RGB** sur un couloir de 2 km autour du tracé → calcul immédiat de la **distance**, du **$D^+$ / $D^-$**, de la **pente moyenne/max**, et affichage du **profil altimétrique 2D** avant même de lancer la 3D !
   - **Données terrain OSM (Overpass)** : récupération automatique des surfaces (`asphalt`, `cobblestone`, `gravel`), zones boisées, lacs/rivières, ponts/tunnels et bâtiments.
   - **Bouton `GÉNÉRER EN 3D & ROULER ▶`** : sauvegarde automatique du `RoutePackage` dans ta **bibliothèque "Mes Parcours"** (rechargement < 0.3 s la fois suivante, même hors-ligne !) et chargement direct en 3D.
3. **Import rapide de fichiers `.gpx` / `.fit`** :
   - Sélecteur de fichier natif macOS (ou dossier `Documents/VELO/Routes/`) pour importer n'importe quelle trace Strava / Komoot / Garmin en 1 clic.

---

## Chantier 3 — Assets & Rendu Vraiment Photoréalistes (Thème v2+ / V3) `[P0]`

Actuellement, `Theme_v2_Photoreal` utilise des formes géométriques assemblées et des textures procédurales `128×128`. Grâce à notre découplage `AssetId`, **tout le visuel peut être remplacé sans toucher une ligne de simulation ou de réseau**.

### Améliorations visuelles concrètes
1. **Cycliste & Vélo 3D articulés (FBX / glTF)** :
   - Modèles 3D réalistes pour les 4 cadres du Garage (`Aero`, `Grimpeur`, `TT`, `Gravel`) et les paires de roues (jantes hautes carbone vs basses).
   - **Animations pilotées par la physique (`RiderVisualObserver`)** :
     - Rotation réelle des roues synchronisée sur `SpeedMps / wheelRadius` ;
     - Rotation du pédalier et mouvement des jambes synchronisés sur `CadenceRpm` ;
     - Inclinaison réaliste du vélo en virage (`LeanAngleRad`) ;
     - Transitions d'animation fluides : **Assis**, **En danseuse** (pente ≥ 6 % ou sprint > 550 W), **Position aéro / Supertuck** en descente, **Mains sur les freins** + feu stop léger.
   - **Maillots & casques texturés** : maillot Vert (Sprint), Pois (KOM), Jaune (Tour), halo lumineux cyan sous les **RoboPacers**.
2. **Terrain & Routes PBR Haute Définition (URP Shader Graph)** :
   - **Shader Terrain Triplanar multi-couches** : mélange automatique par altitude et pente (prairie verte en plaine, forêt/terre en sous-bois, **roche alpine** sur pentes > 30°, **neige** au-dessus de 1 900 m) — zéro étirement sur les falaises !
   - **Routes PBR 2K** (Albedo + Normal + Roughness + AO) : grain d'asphalte réaliste, marquages routiers nets, vrais pavés en relief, pistes gravel, bordures/accotements progressifs (transition douce route ↔ herbe).
   - **Eau URP animée** : normales en mouvement, profondeur et reflets du ciel.
3. **Végétation, Bâtiments & Ambiance** :
   - Vrais modèles 3D de **pins alpins, chênes, rochers, chalets, maisons, barrières, arches gonflables/portiques** avec 3 niveaux de LOD + vertex wind shader compatible GPU Instancing (`RenderMeshInstanced`).
   - **Ciel physique HDRI + Cycle Jour/Nuit + Météo dynamique** : aube, plein soleil, coucher de soleil doré, brume matinale, pluie (gouttes + asphalte mouillé réfléchissant), phares avant/arrière la nuit.
   - **Post-Processing URP** (`Volume`) : ACES Tonemapping, Bloom subtil sur les arches lumineuses, SSAO et Brouillard atmosphérique de distance réglables selon le preset `Low → Ultra`.

---

## Chantier 4 — Plus de Statistiques, HUD Pro & Analyses Post-Sortie `[P1]`

Les moteurs de calcul existent déjà (`TrainingMetricsCalculator`, `ActivityRecorder`, `FitActivityExporter`, `StravaSyncService`) — il reste à les exposer richement à l'écran !

### En course (In-Ride HUD enrichi, Zero-GC)
- **Bloc Puissance Pro** : Puissance 3 s (lissage configurable 1 s / 3 s / 10 s), **NP (Normalized Power)**, **Puissance Moyenne**, **W/kg**, **kJ / kcal**, **IF / TSS live**.
- **Indicateur de Drafting temps réel** : affiche `ASPIRATION : -42 W (28 %)` avec une jauge visuelle quand tu es abrité dans un peloton ou derrière un RoboPacer !
- **Graphe de puissance & FC en bas d'écran** (style Zwift) : courbe historique défilante colorée par zones Z1–Z7.
- **Mini-carte 2D + Profil altimétrique 3 km devant** : courbe d'élévation colorée par pourcentage de pente, position des arches **Sprint / KOM** et points colorés des **RoboPacers** & amis.
- **Bandeau Chrono Segment Live** : temps écoulé au centième, écart temps réel vs **Record Personnel (PR)** et **Leader de session**.
- **Timeline Workout ERG (panneau gauche)** : liste des intervalles à venir, barre de progression du bloc en cours, étoiles gagnées, boutons `+1 % / -1 %` biais FTP, `Pause` et `Passer le bloc`.

### Fin de sortie & Historique (Post-Ride & Calendrier)
- **Écran Résumé de Sortie** au clic sur `TERMINER & SAUVEGARDER` :
  - Distance, Temps, $D^+$, Vitesse moy/max, Puissance moy/max/NP, IF, TSS, kJ, XP et Drops gagnés.
  - **Courbe de Puissance (Power Curve / MMP)** : records 5 s, 15 s, 1 min, 5 min, 20 min, 60 min avec badges « Nouveau PR ! ».
  - **Histogramme temps par zones** (Z1–Z7 Puissance & Z1–Z5 FC).
  - **Export 1-clic `.fit`** (dans `~/Documents/VELO/Activities/`) + **Upload direct Strava** (avec OAuth intégré).
- **Onglet `HISTORIQUE & FORME`** : calendrier des sorties passées + **courbe PMC (Fitness CTL / Fatigue ATL / Forme TSB)** sur 90 jours.

---

## Chantier 5 — Immersion, Audio, Caméras & Gameplay `[P1]`

1. **Multi-Caméras (`C` ou bouton HUD)** :
   - `Cam 1` : 3e personne dynamique (défaut)
   - `Cam 2` : 3e personne proche peloton
   - `Cam 3` : **Vue Première Personne (Guidon / Compteur GPS)**
   - `Cam 4` : Vue latérale / cinématique
   - `Cam 5` : Vue hélicoptère / drone
   - `Cam 6` : Rétroviseur / vue arrière peloton
2. **Design Sonore Procédural (Zero-GC)** :
   - Bruit de roulement modulé par la vitesse et la surface (asphalte lisse, vibrations pavés, crissement gravel).
   - Bruit du vent proportionnel à $v^2$ et réduit quand le drafting est actif.
   - Cliquetis de roue libre quand `CadenceRpm == 0` en descente.
   - Bips de décompte Workout (3-2-1), cloche de dernier tour, applaudissements aux arches KOM/Sprint.
3. **HoloReplay (Fantôme PR)** :
   - Rejeu d'un avatar translucide de ton meilleur temps sur chaque segment ou tour pour te motiver à battre ton PR.
4. **Demi-tour (`U`), Téléportation sur un RoboPacer / Ami** :
   - Bouton `Rejoindre` sur un RoboPacer ou un ami connecté qui te téléporte directement dans sa roue (avec 5 s de vitesse d'accompagnement assistée pour s'accrocher au groupe).
5. **Événements & Enclos de départ 3D** :
   - Visuel des barrières de départ qui s'ouvrent à `00:00`, affichage des catégories A–D, mode Contre-la-montre et sorties en groupe avec élastique.

---

## Chantier 6 — Companion Mobile, Multijoueur Avancé & Finition macOS `[P2]`

1. **App Companion Web (sur ton téléphone posé sur le guidon)** :
   - Petit serveur HTTP/WebSocket intégré (sur port `8080`, accessible en scannant un QR Code depuis l'écran VELO).
   - Affiche la **carte 2D live**, les **stats en gros caractères**, et des boutons tactiles : `Changer Caméra`, `Biais FTP ±1%`, `Pause Workout`, `Demi-tour`, `Ride On 👍`, `Capture d'écran`.
2. **Finition Application macOS (`VELO.app`)** :
   - Icône macOS haute résolution (`VELO.icns`) + installeur `.dmg` glisser-déposer vers `/Applications`.
   - Sauvegarde automatique de la fenêtre, raccourcis macOS propres, support des boutons Bluetooth guidon (clavier / Zwift Click / Play).
3. **Persistance Serveur Rust (SQLite / PostgreSQL)** :
   - Sauvegarde permanente des classements All-Time de segments, profils, inventaires Garage et historique de courses.

---

## Ordre d'Exécution Recommandé (Sprints Incrémentaux)

| Sprint | Statut | Contenu | Livrable immédiat jouable dans `VELO.app` |
| :---: | :---: | :--- | :--- |
| **Sprint A** | ✅ Validé | **Profil Cycliste complet** (Poids, Taille, FTP, FC, Difficulté Geoid VE200, sauvegarde JSON `velo_profile.json`) | Ton vrai poids/taille/FTP pilotent la physique 60 Hz, les zones Z1–Z7, les workouts et le serveur Rust |
| **Sprint B** | ✅ Validé | **Stats & HUD Pro + Fin de sortie `.fit` + PMC 90j** (NP/IF/TSS/kJ, drafting W, graphe live, profil altimétrique 3 km, chrono segment, timeline ERG, Power Curve & export `.fit` 1-clic) | Vrai tableau de bord complet style Zwift/Garmin + sauvegarde `.fit` & courbe CTL/ATL/TSB |
| **Sprint C** | ✅ Validé | **Carte 2D Interactive → Relief DEM + OSM → 3D** | Tu traces n'importe quelle route en France/monde sur la carte (OSM/OpenTopoMap + OSRM + AWS Terrarium DEM 30m + Overpass) et tu roules dessus en 3D |
| **Sprint D** | ✅ Validé | **Assets Photoréalistes V3 + Animations + Audio + Caméras** | Vraies textures PBR CC0 Poly Haven + Skybox HDRI + Terrain Triplanar URP + vélo/cycliste articulés animés + météo/nuit + audio procédural Zero-GC + 6 caméras (`C`) |
| **Sprint E** | ✅ Validé | **HoloReplay, Companion Mobile QR Code & Packaging DMG** | Fantôme PR cyan HoloReplay, demi-tour (`U`), téléportation RoboPacer (5 s assistance), télécommande smartphone Wi-Fi par QR Code (`:8080`), icône `VELO.icns` & installeur `dist/VELO-Installer.dmg` |

---

> **Pour démarrer** : indique simplement quel sprint tu veux attaquer en premier (par exemple **"fais Sprint A"**, **"fais Sprint B"**, ou **"fais Sprint C — la carte interactive"**) et on l'implémente + recompile `dist/VELO.app` directement !
