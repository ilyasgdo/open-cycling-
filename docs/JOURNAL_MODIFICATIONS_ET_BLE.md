# VELO — Journal des Modifications, Correctif URP & Connexion Bluetooth In-Game

> **Date** : 2026-12-02  
> **Environnement** : Unity `6000.6.11f1` (Apple Silicon), Rust `1.100.1`, macOS CoreBluetooth (`VeloBleMacOS.bundle`)

---

## 1. Correctif de l'écran rose/magenta (Pipeline de rendu URP)

### Cause racine identifiée
Dans `client-unity/ProjectSettings/GraphicsSettings.asset`, le champ `m_CustomRenderPipeline` valait `{fileID: 0}` (Built-in Render Pipeline actif par défaut). Or tous les matériaux des thèmes (`Theme_v1_Stylized`, `Theme_v2_Photoreal`) et du terrain procédural utilisaient des shaders `Universal Render Pipeline/Lit` et `Universal Render Pipeline/Simple Lit`, ce qui provoquait un rendu rose/magenta (`#FF00FF`) sur tout le monde 3D.

### Correctifs appliqués
1. **Création & assignation du pipeline URP** ([VeloUrpSetupMenu.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Editor/VeloUrpSetupMenu.cs)) :
   - Génération de `Assets/_Project/Settings/VeloURPRenderer.asset` (`UniversalRendererData`) et `Assets/_Project/Settings/VeloURPAsset.asset` (`UniversalRenderPipelineAsset` avec HDR, MSAA 4x, 2 cascades d'ombres 120 m).
   - Assignation dans `GraphicsSettings.defaultRenderPipeline` (`m_CustomRenderPipeline`) **et** dans chaque palier de `QualitySettings` pour empêcher tout retour au Built-in RP lors d'un changement de qualité graphique (`Q`).
   - Ajout de la référence `Unity.RenderPipelines.Core.Runtime` dans `Velo.Editor.asmdef`.
2. **Matériau terrain naturel** ([MapTo3DWorldBuilder.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Presentation/World/MapTo3DWorldBuilder.cs)) :
   - Application d'une teinte verte naturelle de prairie (`RGB 0.24, 0.44, 0.20`) et faible brillance (`Smoothness = 0.12`) sur `Velo_ProceduralTerrain_Mat` afin que la route asphaltée, les ombres, les cyclistes et les arbres ressortent nettement.

### Résultat vérifié visuellement (Unity MCP `capture.game_view`)
- **0 % de magenta** : ciel bleu lumineux, ombres URP douces au sol, route asphaltée, terrain vert, arbres et bâtiments correctement éclairés en **Thème v1** et **Thème v2 Photoréaliste**.

---

## 2. Connexion Bluetooth Réelle In-Game (Geoid VE200, CPS, HRS, CSC) & `0 W` par défaut

### Problème initial
- Le contrôleur de scène démarrait en mode `MockBleTransport` avec `250–333 W` simulés, faisant avancer le vélo tout seul même sans home-trainer connecté.
- Aucun panneau in-game ne permettait de scanner et connecter ses vrais appareils Bluetooth.

### Implémentation réalisée
1. **Démarrage honnête en Bluetooth Réel macOS (`0 W` par défaut)** ([MainRideController.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Presentation/Sandbox/MainRideController.cs)) :
   - En mode interactif (`!Application.isBatchMode`), VELO démarre désormais avec **`NativeBleTransport`** (plugin natif CoreBluetooth `VeloBleMacOS.bundle`).
   - Tant qu'aucun capteur de puissance/home-trainer n'est connecté (et que le Mode Simulateur est sur `OFF`), la puissance reste strictement à **`0 W`**, la cadence à **`0 RPM`**, la FC à **`-- BPM`** et la vitesse du cycliste local à **`0.0 km/h`**.
   - Reconnexion automatique des appareils précédemment enregistrés via `PairedDevicesStore`.
   - Détection automatique du rôle de chaque appareil BLE (`0x1826` → Home-Trainer FTMS / Geoid VE200, `0x1818` → Capteur Puissance CPS, `0x180D` → Cardio HRS, `0x1816` → Cadence CSC).

2. **Écran d'appairage Bluetooth In-Game dans le Menu Zwift** ([ZwiftStyleMenuUI.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs)) :
   - Ouvert au lancement sur l'onglet **`CAPTEURS BLE`** et accessible à tout moment en course via le bouton vert **`CAPTEURS (B)`** (ou la touche **`B`**).
   - **Statut radio temps réel** : affiche `Bluetooth macOS : ALLUMÉ (CoreBluetooth)` en vert dès que la pile native est prête.
   - **4 cartes de slots** : `HOME-TRAINER (FTMS / Geoid VE200)`, `CAPTEUR PUISSANCE (CPS)`, `FRÉQUENCE CARDIAQUE (HRS)`, `CADENCE / VITESSE (CSC)` avec statut temps réel et bouton `DÉCO`.
   - **Liste dynamique `APPAREILS BLUETOOTH DÉTECTÉS`** : bouton **`SCANNER BLUETOOTH`** + lignes cliquables affichant le nom, le type détecté, le signal `RSSI (dBm)` et un bouton **`CONNECTER`**.
   - **Power Match** (`POWER MATCH : OFF / ON`) : asservit le home-trainer sur un capteur de puissance externe (pédales/manivelle).
   - **Mode Simulateur optionnel** (`SIMULATEUR : OFF / ON`) : permet de tester sans vélo physique avec boutons `-25 W` / `+25 W` (et flèches `↑` / `↓`).

---

## 3. Menu Complet à la Zwift & HUD en Course

Implémenté dans [ZwiftStyleMenuUI.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs) en `uGUI` (`LegacyRuntime.ttf` pour un rendu garanti net sans importer TMP Essential Resources) :
- **5 onglets latéraux** : `PARCOURS 3D` (3 tracés GPX réels 10/12/15 km), `ROBOPACERS` (6 pacers 1.5–4.5 W/kg), `WORKOUTS` (SIM, `.zwo`, Test FTP Rampe & 20 min), `CAPTEURS BLE`, `GARAGE VÉLO` (impact réel masse & $C_d A$).
- **Barre supérieure** : Niveau, XP, statut BLE, swap à chaud **`THÈME : V1 STYLISÉ ↔ V2 PHOTORÉAL`**.
- **HUD en course** : bloc Puissance/Zones/W/kg/RPM/BPM, pilule Vitesse/Distance/Chrono/Pente, liste Peloton Proche, boutons rapides **`THÈME (T)`**, **`CAPTEURS (B)`**, **`MENU (ESC)`**, et bandeau d'aide lorsque aucun trainer n'est appairé.

---

## 4. Application macOS Autonome (`dist/VELO.app`), Multijoueur In-Game & Lanceur Complet

### Application macOS complète (`dist/VELO.app` — 82 Mo, Apple Silicon arm64)
- Générateur Editor dédié : [VeloMacOsAppBuilder.cs](file:///Users/ilyas/Documents/test/velo/client-unity/Assets/_Project/Scripts/Editor/VeloMacOsAppBuilder.cs).
- Inclut :
  - Le pipeline URP (`VeloURPAsset.asset`), les packs **Addressables** (`Theme_v1_Stylized`, `Theme_v2_Photoreal`, `Theme_Debug_Primitive`),
  - Les routes GPX, workouts `.zwo` et catalogues JSON copiés dans `Assets/StreamingAssets/shared/`,
  - Le plugin natif **`VeloBleMacOS.bundle`** + **`lib_burst_generated.bundle`** dans `VELO.app/Contents/PlugIns/`,
  - Les clés `NSBluetoothAlwaysUsageDescription` / `NSBluetoothPeripheralUsageDescription` injectées dans `Info.plist` + signature ad-hoc `codesign`.
- Reconstructible en une commande via [build_release.sh](file:///Users/ilyas/Documents/test/velo/scripts/build_release.sh).

### Comment rejoindre une partie Multijoueur (In-Game)
1. **L'hôte démarre tout** via `./start_velo.sh` (ou double-clic sur [start_velo.command](file:///Users/ilyas/Documents/test/velo/start_velo.command)) :
   - Démarre le serveur Rust autoritaire (`velo-server` sur TCP `7778` + UDP `7777` + Prometheus `9090`) avec **6 RoboPacers permanents** déjà en train de rouler.
   - Affiche automatiquement l'adresse IP locale Wi-Fi/LAN du Mac.
   - Lance **`dist/VELO.app`** (option `--unity` pour Unity Editor, option `--both` pour lancer **les deux à la fois** et tester le multijoueur à 2 clients sur le même Mac !).
2. **Dans le jeu**, ouvre l'onglet **`MULTIJOUEUR`** (ou appuie sur la touche **`M`**) :
   - En local : laisse `127.0.0.1` (`TCP 7778` / `UDP 7777`), entre ton pseudo et clique sur **`REJOINDRE LA PARTIE ▶`**.
   - En réseau local (Wi-Fi) ou Internet : entre l'IP de l'hôte (ex. `192.168.1.42`) et clique sur **`REJOINDRE LA PARTIE ▶`**.
   - Clique sur **`QUITTER (SOLO)`** pour revenir en mode Solo à tout moment.

### Rappel des Phases 06–08
- **Phase 06 (Serveur Rust Multijoueur)** : protocole binaire v1 (`34 B` input, `1 643 B` snapshot 100 voisins), AoI spatial `velo-aoi`, serveur autoritaire + anti-triche + `velo-loadgen` (**5 000 clients** en `p99 = 4.427 ms`, `14.5 Mo` RAM), interpolation Hermite Burst côté Unity (`0.034 ms/f`, `0 B GC`).
- **Phase 07 (Bots, Segments, Événements & Garage)** : 6 RoboPacers, IA tactique CP/$W'$ (Rouleur/Grimpeur/Sprinteur), chronométrage segment `< 0.005 s`, maillots Vert/Pois/Jaune, enclos de départ, TT, rubberbanding et Garage physique (vélo Aéro `+2.67 km/h` sur le plat, Grimpeur `+0.27 km/h` en côte 10 %).
- **Phase 08 (Thème v2 Photoréaliste & Packaging)** : pack Addressables `Theme_v2_Photoreal` (22 matériaux PBR, 6 textures PBR, 0 modif code métier), `GraphicsProfileSelector`, [USER_GUIDE.md](file:///Users/ilyas/Documents/test/velo/docs/USER_GUIDE.md) et [OPS_RUNBOOK.md](file:///Users/ilyas/Documents/test/velo/docs/OPS_RUNBOOK.md).

---

## 5. Résumé des Vérifications Automatisées

| Suite | Résultat | Détails clés |
| :--- | :---: | :--- |
| **Garde-fous statiques Phases 01–08** | **8 / 8 PASS** | Architecture découplée, 0 `unwrap`/`panic`/`unsafe` Rust, 0 référence Thème v2 dans la logique métier |
| **Rust (`fmt`, `clippy -D warnings`, `test`)** | **19 / 19 PASS** | Parité physique `< 0.01 m/s`, `velo-loadgen` 5 000 joueurs `p99 = 4.427 ms` |
| **Unity EditMode (`6000.6.11f1`)** | **59 / 59 PASS** | Physique, BLE/Geoid, Map-to-3D, `.zwo`/`.fit`, Hermite, Garage & `0 B GC` |
| **Unity PlayMode (`6000.6.11f1`)** | **4 / 4 PASS** | `MainRide` v1 (`0.102 ms/f`, `0 B GC`) ↔ v2 (`0.113 ms/f`, `0 B GC`) |
| **Vérification visuelle live (Unity MCP)** | **PASS** | `0` erreur console, URP actif (0 magenta), `Bluetooth macOS : ALLUMÉ (CoreBluetooth)`, `0 W` sans trainer |


---

## 7. Sprint A & Sprint B — Profil Cycliste Complet, Stats/HUD Pro, Power Curve, Export `.fit` & Historique PMC (2026-12-03)

### Nouveaux fichiers créés
- [CyclistProfileStore.cs](client-unity/Assets/_Project/Scripts/Presentation/Data/CyclistProfileStore.cs) : persistance JSON atomique du profil cycliste dans `velo_profile.json`.
- [RideHistoryStore.cs](client-unity/Assets/_Project/Scripts/Presentation/Data/RideHistoryStore.cs) : persistance JSON des sorties dans `velo_ride_history.json` + calcul de la courbe **PMC 90 jours (CTL Fitness / ATL Fatigue / TSB Forme)**.
- [LiveRideAnalyticsTracker.cs](client-unity/Assets/_Project/Scripts/Data/Analytics/LiveRideAnalyticsTracker.cs) : moteur d'analytique temps réel **`0 B GC Alloc`** (puissance lissée 1s/3s/10s, NP 30s incrémentale, IF, TSS, kJ/kcal, watts économisés en aspiration/drafting, temps par zones Z1–Z7 & Z1–Z5, tampon circulaire 180 s, Power Curve MMP 5s/15s/1m/5m/20m/60m + détection auto d'augmentation de FTP).
- [HudGraphRenderer.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/HudGraphRenderer.cs) : moteur de rendu graphique procédural `Texture2D` Zero-GC pour le graphe live Puissance/FC, le profil altimétrique 3 km (arches KOM/Sprint + peloton) et la courbe PMC 90 jours.
- [ProfileAndLiveAnalyticsTests.cs](client-unity/Assets/_Project/Tests/EditMode/ProfileAndLiveAnalyticsTests.cs) : 5 tests EditMode (persistance profil, impact CdA/poids, Zero-GC `LiveRideAnalyticsTracker` & formule drafting, Power Curve MMP + détection FTP auto, persistance historique + courbe PMC 90 jours).

### Fichiers mis à jour
- [CyclistProfileData.cs](client-unity/Assets/_Project/Scripts/Data/CyclistProfileData.cs) : ajout `UnitSystem` (Métrique/Impérial), `PowerSmoothingMode` (`1s`/`3s`/`10s`), `JerseyColorHex`, records Power Curve All-Time (`Best5s`…`Best60m`), catégorie de course A–D et helpers $C_d A$ / code pays ISO.
- [MainRideController.cs](client-unity/Assets/_Project/Scripts/Presentation/Sandbox/MainRideController.cs) :
  - Chargement/sauvegarde du profil (`velo_profile.json`) et propagation directe dans la physique 60 Hz (`RiderMassKg`, `BaseCdA`), le multijoueur (`ClientHelloPacket`) et le **home-trainer Geoid VE200** (pente SIM × `TrainerDifficulty`, vrai `crr` de surface, vrai $C_d A$).
  - Intégration Zero-GC de `LiveRideAnalyticsTracker` et `ActivityRecorder` (avec vraies coordonnées WGS84 via `GeoProjectionEnu.EnuToGeo`) dans `ExecuteRideFrame`.
  - Export Garmin `.fit` 1-clic vers `~/Documents/VELO/Activities/VELO_yyyyMMdd_HHmmss.fit` + upload `StravaSyncService` + contrôles Workout ERG live (`-1%`/`+1%`, Pause, Passer) + raccourcis clavier `P` (Profil) et `F` (Fin de sortie & `.fit`).
- [ZwiftStyleMenuUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs) :
  - **Onglet `PROFIL CYCLISTE`** : édition Pseudo, Pays, Poids (`±0.5 kg`), Taille (`±1 cm`), FTP (`±5 W`), FC Max/Repos, Difficulté Trainer (`0% → 100%`), Unités, Lissage Puissance + aperçu live W/kg, Catégorie A–D, $C_d A$ et tableau des 7 zones Coggan Z1–Z7.
  - **Onglet `HISTORIQUE & PMC`** : KPIs cumulés, courbe PMC 90 jours (CTL/ATL/TSB), records All-Time Power Curve et liste des dernières sorties `.fit`.
  - **HUD Pro en course** : Bloc Puissance Pro (1s/3s/10s cliquable + NP/MOY/IF/TSS/kJ + barre zone Z1–Z7), pilule **Aspiration/Drafting live** (`-XX W (-YY %)`), bandeau chrono segment live vs PR/Leader, panneau timeline Workout ERG à gauche, **profil altimétrique 3 km coloré par pente** à droite, **graphe défilant Puissance/FC (3 min)** en bas.
  - **Modale `FIN DE SORTIE`** (`FIN & .FIT (F)`) : KPIs complets, Power Curve MMP avec badges `★ NOUVEAU PR !`, histogramme temps par zones Z1–Z7 / Z1–Z5, bannière détection auto FTP, boutons `EXPORTER .FIT (1-CLIC)` et `UPLOAD STRAVA`.

### Validation Sprint A & B
- Guardrails statiques Phases 01–08 : **8 / 8 PASS**.
- Unity EditMode (`6000.6.11f1`) : **64 / 64 PASS** (dont 5 nouveaux tests Sprint A/B avec preuve `0 B GC Alloc`).
- Unity PlayMode (`6000.6.11f1` sous URP) : **4 / 4 PASS** (`MainRide` Theme v1 ↔ v2 `0 B GC Alloc` maintenu avec Analytics + Recorder actifs).
- Application macOS recompilée : `dist/VELO.app` (Apple Silicon arm64).


---

## 8. Sprint C — Carte 2D Interactive → Relief Réel DEM + Biomes OSM → Monde 3D (2026-12-03)

### Nouveaux fichiers créés
- [WebMercatorMath.cs](client-unity/Assets/_Project/Scripts/Procedural/Geo/WebMercatorMath.cs) : projection Web Mercator exacte (`EPSG:3857`) pour les tuiles cartographiques et les tuiles d'élévation DEM.
- [InteractiveMap2DWidget.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/InteractiveMap2DWidget.cs) : vraie carte interactive glissante 2D in-game (`OpenTopoMap` relief & `OpenStreetMap` standard, tuiles `256×256` cachées sur disque dans `TileCache`, Pan par glisser, Zoom molette/`+`/`-`, clic pour poser des points, tracé orange + marqueurs Départ/Arrivée).
- [RouteCreator2DTabUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/RouteCreator2DTabUI.cs) : onglet complet `CARTE 2D → 3D` (raccourci clavier `K`) avec recherche Nominatim (*Alpe d'Huez*, *Mont Ventoux*, *Paris*…), 5 presets cyclistes 1-clic, outils `Annuler pt` / `Fermer boucle` / `Effacer` / `Calculer relief`, aperçu du profil altimétrique 2D coloré par pente, bouton `GÉNÉRER EN 3D & ROULER ▶` et bouton `IMPORTER UN FICHIER .GPX / .FIT`.
- [CustomRoutesLibrary.cs](client-unity/Assets/_Project/Scripts/Presentation/Data/CustomRoutesLibrary.cs) : bibliothèque **« Mes Parcours »** (sauvegarde JSON complète avec grille DEM & biomes OSM pour rechargement hors-ligne `< 0.3 s`, scan automatique de `~/Documents/VELO/Routes/` et sélecteur Finder natif macOS pour `.gpx` / `.fit`).
- [InteractiveMap2DAndDemTests.cs](client-unity/Assets/_Project/Tests/EditMode/InteractiveMap2DAndDemTests.cs) : 4 tests EditMode (précision Web Mercator, décodage AWS Terrarium RGB, parseur OSRM GeoJSON + boucle + densification, persistance & import GPX `CustomRoutesLibrary`).

### Fichiers mis à jour
- [DemElevationService.cs](client-unity/Assets/_Project/Scripts/Procedural/Services/DemElevationService.cs) : intégration réelle des tuiles **AWS Mapzen Terrarium PNG 30 m** (gratuit, sans clé API, caché sur disque) pour calculer l'altitude réelle des points du tracé ET du terrain 3D environnant sur 2 km (avec repli hors-ligne automatique).
- [RoutePlanner2DService.cs](client-unity/Assets/_Project/Scripts/Procedural/Map2D/RoutePlanner2DService.cs) : vrai parseur **OSRM Cycling GeoJSON** (accrochage automatique aux routes cyclables réelles), vraie recherche **Nominatim OSM**, densification hors-ligne et fermeture de boucle.
- [MapTo3DWorldBuilder.cs](client-unity/Assets/_Project/Scripts/Presentation/World/MapTo3DWorldBuilder.cs) : `BuildFromCustomPackageAsync` & `EnrichTrackPointsWithRealDemAsync` avec cache local et suivi d'avancement.
- [MainRideController.cs](client-unity/Assets/_Project/Scripts/Presentation/Sandbox/MainRideController.cs) & [ZwiftStyleMenuUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs) : ajout de l'onglet **`CARTE 2D → 3D`** (`K`), section **« Mes Parcours Personnalisés »** dans `PARCOURS 3D`, placement adaptatif des arches Sprint/KOM selon la longueur du parcours généré.

### Validation Sprint C
- Guardrails statiques Phases 01–08 : **8 / 8 PASS**.
- Unity EditMode (`6000.6.11f1`) : **68 / 68 PASS**.
- Unity PlayMode (`6000.6.11f1` sous URP) : **4 / 4 PASS** (`0 B GC Alloc` maintenu).
- Application macOS recompilée : `dist/VELO.app` (Apple Silicon arm64).


---

## 9. Sprint D — Assets Photoréalistes V3 (CC0 Poly Haven), Terrain PBR Triplanar, Cycliste Articulé Animé, Météo, Audio Procédural & 6 Caméras (2026-12-03)

### Assets & Shaders URP ajoutés
- **12 textures PBR CC0 photo-scannées (Poly Haven)** téléchargées dans `Assets/_Project/Addressables/Theme_v2_Photoreal/Textures/` :
  - `PH_Asphalt_Albedo/Normal`, `PH_Cobble_Albedo/Normal`, `PH_Gravel_Albedo/Normal`, `PH_Grass_Albedo/Normal`, `PH_Rock_Albedo/Normal`, `PH_Snow_Albedo`, et `PH_AlpineSky_Panorama.jpg` (2048×1024 panoramique).
- [VeloTriplanarTerrain.shader](client-unity/Assets/_Project/Shaders/VeloTriplanarTerrain.shader) & `Assets/_Project/Resources/Velo_TriplanarTerrain_Mat.mat` : shader **URP Triplanar multi-couches** (herbe → forêt → roche alpine sur pentes raides sans étirement UV → neige alpine en altitude + ombres + brouillard URP).
- [VeloAnimatedWater.shader](client-unity/Assets/_Project/Shaders/VeloAnimatedWater.shader) : eau URP animée avec ondulations, Fresnel et reflets solaires.
- **Post-Processing URP** (`PostProcess_Theme_v2_Photoreal.asset`) : ACES Tonemapping, Bloom subtil sur les arches lumineuses, ajustement contraste/saturation et Vignette légère.

### Nouveaux scripts & animations Zero-GC
- [RiderVisualObserver.cs](client-unity/Assets/_Project/Scripts/Presentation/Pooling/RiderVisualObserver.cs) & [VeloPhase08SetupMenu.cs](client-unity/Assets/_Project/Scripts/Editor/VeloPhase08SetupMenu.cs) :
  - Vélo de route carbone + cycliste entièrement articulés (roues à rayons tournant à `SpeedMps / R`, pédalier + cuisses/tibias synchronisés sur `CadenceRpm`, inclinaison en virage, danseuse en montée ≥ 6 % ou sprint ≥ 500 W avec balancement du vélo, position aéro Supertuck, feu arrière).
  - Meshes 3D sculptés multi-niveaux GPU-instanciés : pins alpins à 4 couronnes, chênes, rochers facettés, chalets alpins à toit en pente + cheminée, immeubles urbains, glissières et arches de course lumineuses.
- [RideCameraController.cs](client-unity/Assets/_Project/Scripts/Presentation/Camera/RideCameraController.cs) : **6 caméras (`C`)** (3e personne dynamique, Peloton proche, **Vue Première Personne Guidon**, Moto TV latérale, Hélicoptère/Drone, Rétroviseur arrière).
- [DynamicWeatherAndSkyController.cs](client-unity/Assets/_Project/Scripts/Presentation/World/DynamicWeatherAndSkyController.cs) : **5 ambiances météo & jour/nuit (`G`)** (Soleil Alpin, Brume Matinale, Coucher de Soleil Doré, Pluie Alpine avec gouttes GPU-instanciées 1 draw call, Nuit Étoilée avec phare avant automatique).
- [ProceduralCyclingAudioEngine.cs](client-unity/Assets/_Project/Scripts/Presentation/Audio/ProceduralCyclingAudioEngine.cs) : **audio procédural Zero-GC (`V`)** synthétisant roulement pneus selon surface (asphalte/pavés/gravel), vent $v^2$ atténué en drafting, cliquetis roue libre en descente et bips d'arches/intervalles.
- [SprintDVisualAndCameraTests.cs](client-unity/Assets/_Project/Tests/EditMode/SprintDVisualAndCameraTests.cs) : preuves EditMode `0 B GC Alloc` pour les 6 caméras et les animations articulées.

### Validation Sprint D
- Guardrails statiques Phases 01–08 : **8 / 8 PASS**.
- Unity EditMode (`6000.6.11f1`) : **70 / 70 PASS**.
- Unity PlayMode (`6000.6.11f1` sous URP) : **4 / 4 PASS** (`MainRide.unity` V3 Photoreal `0 B GC Alloc`).
- Application macOS recompilée : `dist/VELO.app` (Apple Silicon arm64).


---

## 10. Sprint E — HoloReplay Fantôme PR, Demi-tour/Téléportation RoboPacer, Companion Mobile Wi-Fi (QR Code) & Installeur macOS `.dmg` (2026-12-03)

### Nouveaux fichiers créés
- [HoloReplayController.cs](client-unity/Assets/_Project/Scripts/Presentation/Gamification/HoloReplayController.cs) : enregistrement Zero-GC (2 Hz) des meilleurs temps PR par segment dans `velo_holoreplays.json` et rejeu temps réel d'un **avatar holographique cyan translucide** avec écart live en mètres (`HOLO PR +/-XX m`).
- [QrCodeMatrixEncoder.cs](client-unity/Assets/_Project/Scripts/Presentation/Companion/QrCodeMatrixEncoder.cs) : encodeur pur C# ISO/IEC 18004 (Versions 1–4, Reed-Solomon EC-L) générant un vrai **QR Code scannable** directement en `Texture2D` sans aucune dépendance externe.
- [CompanionWebServer.cs](client-unity/Assets/_Project/Scripts/Presentation/Companion/CompanionWebServer.cs) : serveur HTTP Wi-Fi embarqué sur le port `8080` (`http://<IP_LAN>:8080`) servant une **Web App mobile tactile** (gros Watts/Wkg/RPM/BPM/pente/NP/TSS/aspiration + boutons tactiles `Ride On 👍`, `Caméra`, `Météo`, `Demi-tour`, `ERG ±1%`, `Pause`, `Son`, `Fin & .FIT`).
- [generate_macos_icon.py](scripts/generate_macos_icon.py) : générateur natif d'icône macOS haute résolution (`VELO.icns`, 672 Ko, toutes tailles Retina `16×16` → `512×512@2x`).
- [SprintECompanionAndHoloReplayTests.cs](client-unity/Assets/_Project/Tests/EditMode/SprintECompanionAndHoloReplayTests.cs) : 3 tests EditMode (matrice QR ISO, serveur HTTP Companion + file de commandes, HoloReplay PR + preuve `0 B GC Alloc`).

### Fichiers mis à jour
- [MainRideController.cs](client-unity/Assets/_Project/Scripts/Presentation/Sandbox/MainRideController.cs) & [ZwiftStyleMenuUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs) :
  - **Demi-tour (`U`)**, **Ride On (`R`)** avec carillon + bannière toast, et **Téléportation dans la roue d'un RoboPacer** (placement `-2.5 m` dans l'aspiration + 5 s d'assistance de vitesse).
  - Bouton **`📱 COMPANION QR`** dans la barre supérieure ouvrant le QR Code scannable + URL Wi-Fi locale.
- [build_release.sh](scripts/build_release.sh) : intégration de l'icône `VELO.icns`, permission `NSLocalNetworkUsageDescription` dans `Info.plist`, signature ad-hoc et création automatique de l'installeur glisser-déposer **`dist/VELO-Installer.dmg`** (contenant `VELO.app`, lien `/Applications` et `GUIDE_UTILISATEUR.md`).

### Validation Complète (V3 Finale — Sprints A à E)
- Guardrails statiques Phases 01–08 : **8 / 8 PASS**.
- Rust (`fmt`, `clippy -D warnings`, `cargo test --workspace`) : **19 / 19 PASS**.
- Unity EditMode (`6000.6.11f1`) : **73 / 73 PASS**.
- Unity PlayMode (`6000.6.11f1` sous URP V3) : **4 / 4 PASS** (`0 B GC Alloc` strict maintenu).
- Livrables macOS générés : `dist/VELO.app` (avec icône `VELO.icns`) + `dist/VELO-Installer.dmg`.


---

## 11. Correctif Carte 2D → 3D (Tuiles CDN rapides, Overpass non-bloquant & Clics fluides) (2026-12-03)

### Causes racines identifiées et corrigées
1. **Serveur de tuiles `a.tile.opentopomap.org` hors ligne / en timeout** : l'onglet `CARTE 2D → 3D` démarrait sur `OpenTopoMap` et n'affichait qu'une grille sombre vide.
   - **Correctif** ([InteractiveMap2DWidget.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/InteractiveMap2DWidget.cs)) : bascule vers **ESRI World Topo** (défaut `CARTE : TOPO`, relief + courbes de niveau, HTTP 200 < 150 ms), **Carto Voyager** (`CARTE : ROUTE`, HTTP 200 < 100 ms) et **OpenStreetMap** (`CARTE : OSM`), avec repli automatique sur Carto en cas d'échec, nettoyage thread-safe de `_inFlightDownloads` et compteur de tuiles chargées dans le pied de carte.
2. **Blocage jusqu'à 75 s sur l'API Overpass lors de la génération 3D** ([OsmOverpassService.cs](client-unity/Assets/_Project/Scripts/Procedural/Services/OsmOverpassService.cs)) : 3 tentatives × 25 s de timeout sans header `Accept: application/json`.
   - **Correctif** : timeout réduit à **5 s**, **1 seule tentative** + parsing JSON déporté sur thread d'arrière-plan (`Task.Run`) avec repli instantané sur les biomes procéduraux → `GÉNÉRER EN 3D & ROULER ▶` termine désormais en **1 à 3 secondes**.
3. **Clics ignorés pendant l'aperçu OSRM/DEM et bouton `ROULER ▶` qui écrasait le tracé 2D** ([RouteCreator2DTabUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/RouteCreator2DTabUI.cs) & [ZwiftStyleMenuUI.cs](client-unity/Assets/_Project/Scripts/Presentation/UI/ZwiftStyleMenuUI.cs)) :
   - **Correctif** : annulation propre des aperçus en cours (`CancellationTokenSource`) à chaque nouveau clic de point, et le bouton principal **`ROULER ▶`** déclenche directement la génération 3D du tracé 2D quand on est sur l'onglet `CARTE 2D → 3D` (et conserve le parcours personnalisé actif quand on rouvre/ferme le menu).


---

## 12. Paysage 3D Enrichi, Kit Serveur Auto-Hébergé & Builds Finaux macOS + Windows (2026-12-03)

### Améliorations Paysage 3D
- [BiomePropScatterJob.cs](client-unity/Assets/_Project/Scripts/Procedural/Biomes/BiomePropScatterJob.cs) : ajout du générateur de corridor panoramique (`GenerateScenicRoadsideLandscape`) peuplant les deux côtés de la route (en respectant strictement la marge d'exclusion routière `roadHalfW + 3.0 m`) de bosquets denses de **pins alpins et chênes**, **rochers granitiques**, **chalets alpins** orientés vers la route et **spectateurs** sur les sections Sprint / KOM / montées > 5.5 %.
- [DemElevationService.cs](client-unity/Assets/_Project/Scripts/Procedural/Services/DemElevationService.cs) : relief synthétique multi-octaves avec prairies vallonnées et **crêtes montagneuses alpines** (+135 m en arrière-plan) pour tous les parcours hors-ligne.
- [VeloTriplanarTerrain.shader](client-unity/Assets/_Project/Shaders/VeloTriplanarTerrain.shader) : double échantillonnage triplanar (zéro répétition proche/loin), variations organiques de prairies chaudes/forêt, contraste micro-détail, **neige alpine dès 240 m de dénivelé local** et perspective atmosphérique bleutée sur les sommets lointains.
- [VeloPhase08SetupMenu.cs](client-unity/Assets/_Project/Scripts/Editor/VeloPhase08SetupMenu.cs) : fusion de **lignes de rive blanches, ligne médiane pointillée et accotements doux** directement sur la photo PBR CC0 d'asphalte (`Tex_Asphalt_Marked_Albedo.png`).

### Hébergement Serveur & Distribution Multiplateforme (macOS + Windows)
- **Auto-hébergement clé en main** :
  - [host_server.sh](host_server.sh) & [host_server.command](host_server.command) : lanceur 1-clic affichant ton **IP Wi-Fi locale**, ton **IP Publique Internet** et les ports `TCP 7778 / UDP 7777`.
  - [docker-compose.yml](server-rust/docker-compose.yml) : déploiement 24/7 en 1 commande (`docker compose up -d --build`) sur n'importe quel VPS Linux / NAS / Docker.
  - [HEBERGER_SERVEUR.md](docs/HEBERGER_SERVEUR.md) : guide complet (Wi-Fi local, Tailscale sans port-forwarding, Box Internet, VPS Docker).
- **Applications finales prêtes à envoyer** :
  - [VeloMacOsAppBuilder.cs](client-unity/Assets/_Project/Scripts/Editor/VeloMacOsAppBuilder.cs) : ajout de `BuildWindows64App()` (`StandaloneWindows64` → `VELO.exe`).
  - [build_release.sh](scripts/build_release.sh) : génère en une seule passe **`dist/VELO-Installer.dmg`** (macOS), **`dist/VELO-Windows-x64.zip`** (Windows 64-bit) et **`dist/VELO-Server-SelfHost.zip`** (kit serveur auto-hébergé).
  - [COMMENT_LANCER_ET_PARTAGER.md](docs/COMMENT_LANCER_ET_PARTAGER.md) : guide pas-à-pas inclus dans chaque archive macOS et Windows.


---

## 15. Réalisme Mondial Satellite + Topologie DEM 30m + Occupation du Sol & Build Windows x64 (`✅ Validé`)

Pour que n'importe quel tracé partout dans le monde (Alpes, Paris, Mont Ventoux, désert, côtes, Tokyo, plateaux, villages ou falaises) reflète fidèlement la géographie réelle — même lorsque Overpass API est saturé — le moteur 3D intègre désormais une fusion **Imagerie Satellite Mondiale + DEM 30m + Classification Biomes + OSM** :

- **Modèle de données (`RouteDataModels.cs`)** :
  - Ajout de `LandcoverClass` (`OpenField`, `Forest`, `Urban`, `RuralBuilding`, `Water`, `BareRock`, `Snow`), de la grille `LandcoverGridData` (96×96 sérialisée en cache local JSON pour rechargement instantané hors-ligne), du calcul de pente réelle `DemHeightGridData.SampleSlopeMagnitude(x, z)` et des bornes de mosaïque satellite (`CachedSatelliteImagePath`, `SatelliteMinX/Z`, `SatelliteSpanX/Z`).
- **Moteur mondial sans clé API (`SatelliteLandcoverService.cs`)** :
  - Télécharge et met en cache les tuiles **ESRI World Imagery** (`World_Imagery/MapServer/tile/{z}/{y}/{x}`), assemble une mosaïque satellite géoréférencée `1024×1024` alignée au mètre près sur le maillage DEM ENU (`TileCache/mosaic_<hash>.jpg`).
  - Classifie chaque cellule avec **(RGB satellite réel + altitude DEM 30m AWS Terrarium + pente réelle + limite des arbres & neige calibrée selon la latitude)** + regroupement urbain 5×5 (`Urban` vs `RuralBuilding`) + fusion vectorielle des polygones OSM Overpass quand disponibles.
- **Shader terrain satellite + détail triplanaire PBR (`VeloTriplanarTerrain.shader` + `MapTo3DWorldBuilder.cs`)** :
  - Drape la vraie imagerie satellite sur le relief 3D tout en injectant le micro-grain photographique triplanaire de près, les strates rocheuses 3D sur les falaises raides (`slope > 25°`), et la neige alpine uniquement au-dessus de la ligne des neiges réelle selon la latitude.
  - Activé automatiquement pour tous les parcours tracés sur la carte 2D, les fichiers GPX/FIT importés et les parcours intégrés (hors mode batchmode CI).
- **Placement 3D fidèle à la réalité (`BiomePropScatterJob.cs`)** :
  - Forêts denses (pins en montagne/haute latitude, chênes en plaine) uniquement sur les zones `Forest` sous la limite des arbres ; immeubles urbains sur `Urban` ; maisons/chalets sur `RuralBuilding` ; éboulis/rochers sur les falaises `BareRock` ; **zéro arbre/bâtiment** sur l'eau (`Water`), la neige (`Snow`) ou les plateaux/déserts ouverts (`OpenField`).
  - Ajout de glissières de sécurité (`Env_Guardrail`) non seulement dans les épingles serrées mais aussi le long des ravins abrupts (`chute DEM >= 4 m` en bord de route).
- **Tests & Validation complète** :
  - Nouveaux tests `GlobalLandcoverAndTopologyTests.cs` : **76/76 Unity EditMode PASS**, **4/4 Unity PlayMode PASS** (`0 B GC Alloc`), **8/8 garde-fous statiques PASS**, **19/19 tests Rust PASS**.
- **Packaging multiplateforme final (`scripts/build_release.sh`)** :
  - Module Unity `Windows Build Support (Mono)` installé → génération complète des 3 livrables prêts à partager :
    - `dist/VELO-Installer.dmg` (macOS Apple Silicon + Bluetooth BLE natif + icône `VELO.icns`)
    - `dist/VELO-Windows-x64.zip` (`VELO.exe` Windows 64-bit)
    - `dist/VELO-Server-SelfHost.zip` (serveur multijoueur auto-hébergé Mac/Linux/Docker VPS)


---

## 16. Modèles 3D Photoréalistes CC0 + Système de Remplacement Auto `CustomModels/` (`✅ Validé`)

Pour combiner **qualité visuelle réaliste immédiate** et **remplacement 1-clic de n'importe quel modèle 3D téléchargé** (arbres, maisons, immeubles, rochers, glissières, vélo, humain/cycliste, spectateurs) :

- **Rendu GPU Instancing Multi-Matériaux Zero-GC (`ThemeCatalogSO.cs`, `AddressableAssetCatalog.cs`, `InstancedPropBatcher.cs`)** :
  - Ajout de `ExtraMaterialRefs` sur `AssetCatalogEntry` et `Material[] Materials` sur `InstancedMeshAsset` : chaque submesh (ex. tronc + feuillage alpha-clippé, ou murs + toit + fenêtres vitrées) est rendu avec son propre matériau PBR via `Graphics.RenderMeshInstanced` en **0 B GC Alloc par frame**.
- **Remplacement automatique glisser-déposer (`VeloCustomAssetReplacer.cs` + `scripts/import_custom_assets.sh`)** :
  - Dossiers dédiés dans `client-unity/Assets/_Project/CustomModels/` (`Trees_Pine/`, `Trees_Oak/`, `Rocks/`, `Buildings_Rural/`, `Buildings_Urban/`, `Guardrails/`, `Spectators/`, `Bikes/`, `Cyclist/`).
  - Accepte `.fbx`, `.obj`, `.dae`, `.prefab` : fusionne automatiquement les sous-maillages par matériau, normalise la hauteur en mètres réels, cale `minY = 0`, convertit tous les matériaux en **URP Lit + GPU Instancing** (zéro rose/magenta), découvre automatiquement les textures `*diff*`/`*albedo*`/`*nor*` du dossier, active le double-sided Alpha-Clip sur les feuillages, et câble automatiquement les roues (`FrontWheelSpin`/`RearWheelSpin`) d'un vélo custom !
  - Menu Unity `VELO → Custom Models → 1. Remplacer les Assets 3D depuis CustomModels/` et script terminal `bash scripts/import_custom_assets.sh --build`.
- **Vrais modèles 3D CC0 & textures photo-scannées Poly Haven pré-installés (`scripts/download_cc0_models.py`, `VeloPhase08SetupMenu.cs`)** :
  - `CustomModels/Rocks/rock_07.fbx` (vrai rocher photo-scanné CC0 + texture PBR 1K).
  - `CustomModels/Guardrails/concrete_road_barrier_02.fbx` (vraie glissière béton photo-scannée CC0 + texture PBR 1K).
  - Arbres V4 multi-matériaux (tronc écorce `PH_PineBark` + vraies branches/feuilles photo-scannées alpha-clippées `PH_PineFoliage_RGBA` & `PH_OakFoliage_RGBA`), chalets bois/tuiles/vitrages (`PH_ChaletWood`, `PH_RoofTiles`), et immeubles urbains 4 étages (`PH_UrbanFacade` + vitrages réfléchissants).


---

## 17. Support Multi-Variantes (jusqu'à 16 modèles 3D par catégorie, 0 B GC Alloc) (`✅ Validé`)

- **Catalogue multi-variantes (`ThemeCatalogSO.cs`, `AddressableAssetCatalog.cs`)** :
  - Ajout de `InstancedMeshVariantEntry` et `ExtraVariants` sur `AssetCatalogEntry`, ainsi que `GetInstancedVariantCount(AssetId)` et `TryGetInstancedVariant(AssetId, int)` sur `IAssetCatalog`.
- **Mixage spatial automatique en GPU Instancing (`InstancedPropBatcher.cs`)** :
  - Pré-découpe déterministe (1 fois au chargement du thème/monde, **0 B GC Alloc par frame**) des matrices d'instances sur toutes les variantes `0..K-1` d'une catégorie via un hash spatial `(X, Z)` afin que les arbres, maisons, immeubles et rochers voisins alternent naturellement sans aucun effet copier-coller.
- **Import automatique de tous les modèles par dossier (`VeloCustomAssetReplacer.cs`, `VeloPhase08SetupMenu.cs`)** :
  - `TryImportAllCustomProps` importe jusqu'à **16 modèles différents** (`.fbx`, `.obj`, `.dae`, `.prefab`, y compris organisés en sous-dossiers avec leurs propres textures) par catégorie dans `CustomModels/<Catégorie>/`.
  - Pré-peuplé avec **3 vrais rochers CC0 photo-scannés distincts** (`CustomModels/Rocks/rock_07/`, `rock_09/`, `boulder_02/`) comme exemple prêt à l'emploi.


---

## 18. Relief 3D Haute Précision & Effet 3D de Montée / Descente (`✅ Validé`)

Pour que le terrain autour de la route soit net, sans fissures et que chaque montée/descente procure un véritable **effet 3D de pente** à l'écran :

- **Caméra cyclisme à perception de pente (`RideCameraController.cs` + `MainRideController.cs`)** :
  - Horizon ancré à la vraie gravité (`Vector3.up`) au lieu de basculer à 1:1 avec la pente ; anticipation de la spline à `+26 m`.
  - En **montée** : la caméra s'abaisse dynamiquement derrière la roue arrière et resserre légèrement le FOV tandis que le regard reste partiellement ancré à l'horizontale → **la route se dresse visuellement vers le haut de l'écran** et les arbres/maisons verticaux servent de repères de pente.
  - En **descente** : la caméra s'élève légèrement et ouvre le FOV pour plonger visuellement dans la vallée.
- **Terrain 3D haute résolution sans coutures (`DemElevationService.cs`, `TerrainLodGenerator.cs`, `RoadSpline3D.cs`, `ElevationSmoother.cs`)** :
  - Grille DEM resserrée à **24 m** (vs 64 m) + préservation des altitudes Terrarium 30 m des `TrackPoints` + sigma de lissage ajusté à `10 m` pour conserver les vrais raidillons.
  - Tuiles terrain LOD0 passées à **48×48** (`5,3 m`/sommet), **normales analytiques continues** entre tuiles (zéro couture d'éclairage), **jupes anti-fissures `-12 m`** sur les 4 bords de chaque tuile (zéro trou entre LOD0/LOD1/LOD2 même sur falaises raides) et micro-relief naturel hors chaussée.
- **Route ancrée dans la pente (`RoadMeshExtruderJob.cs`)** :
  - Section étendue à **6 sommets** avec 2 jupes de soutènement latérales (`-1,65 m` sous les accotements) pour qu'aucune route de montagne ne flotte au-dessus du talus.
- **Volume directionnel du terrain (`VeloTriplanarTerrain.shader`)** :
  - Contraste directionnel de versant renforcé pour faire ressortir crêtes, talus et vallées en 3D sous le soleil.


---

## 19. Refonte UI Moderne "VELO Pro Studio" (Menus Glassmorphism & HUD AAA) (`✅ Validé`)

- **Kit graphique procédural SDF 9-slice (`ProUiThemeKit.cs`)** :
  - Génère 5 sprites 9-slice SDF anti-aliasés (`Card`, `HudGlass`, `Pill`, `Button`, `Input`) avec coins arrondis, bordures verre lumineuses (`glass hairline`) et reflets supérieurs subtils (zéro texture externe requise, libération propre dans `Dispose()`).
  - Typographie système moderne (`Avenir Next` / `SF Pro Display` / `Segoe UI` / `Helvetica Neue`), ombres portées douces et états de survol/clic fluides sur tous les boutons.
- **Dashboard Menu Principal & Modales (`ZwiftStyleMenuUI.cs`, `RouteCreator2DTabUI.cs`)** :
  - Palette *Obsidian Glass & Corsa Orange* unifiée sur les 9 onglets (Parcours, RoboPacers, Workouts ERG, Capteurs BLE, Garage, Multijoueur, Profil, Historique PMC, Carte 2D → 3D), barre d'accent lumineuse orange sur l'onglet actif, badge `VELO PRO SIM`, CTA pilule `ROULER ▶` avec ombre portée, et modales Post-Ride / Companion QR en verre arrondi.
- **HUD de course Pro (style Zwift / MyWhoosh / Wahoo)** :
  - **Carte Puissance Pro (Haut-Gauche)** : Watts géants `44 px` gras + ombre de lisibilité, barre et pilule dynamique **Zone Coggan `Z1–Z7`**, pilule lissage `1s/3s/10s`, 3 colonnes KPI structurées (`W/KG` · `CADENCE` · `CARDIO`), et stats pro (`NP / MOY / IF / TSS / kJ`).
  - **Compteur Central GPS Pro (Haut-Centre)** : 4 colonnes séparées (`VITESSE` `26 px`, `DISTANCE`, `DÉNIVELÉ`, `CHRONO`) + **badge `PENTE` arrondi coloré dynamiquement** selon le % de pente (vert/jaune/orange/rouge/bleu descente).
  - **Vue dégagée & Dock d'Actions Rapides (Bas-Droite)** : seulement 2 pilules en haut à droite (`FIN & .FIT` + `MENU`) et un dock pilule compact en bas à droite (`CAM`, `MÉTÉO`, `SON`, `RIDE ON`, `↺`, `BLE`, `V2`).


---

## 20. Génération Parcours Ultra-Précise (Maisons OSM Exactes + Hauteurs + Largeurs Chaussée + Champs/Forêts + Relief 3D Marqué) (`✅ Validé`)

- **Emplacement exact & vraie hauteur des bâtiments OSM (`RouteDataModels.cs`, `OsmOverpassService.cs`, `OsmOverpassParser.cs`, `OsmBuildingMeshBuilder.cs`)** :
  - Requête Overpass optimisée `out tags geom qt;` sur **3 miroirs redondants** (`overpass-api.de`, `overpass.kumi.systems`, `lz4.overpass-api.de`) extrayant l'empreinte exacte de chaque bâtiment (`OsmBuildingFootprint`), sa vraie hauteur (`height`, `building:levels * 3,1 m`, ou classe `house`/`apartments`/`church`/`barn`/`industrial`), et le type de toiture (en pente vs plate).
  - Extrusion 3D directe des vrais bâtiments sur leur empreinte GPS réelle (`OsmBuildingMeshBuilder.cs`, fondations `-2,5 m` ancrées dans la pente, UVs métriques PBR, 4 draw calls max pour 1 400+ bâtiments).
- **Largeur réelle de chaussée & distinction Forêt vs Champs (`Farmland`)** :
  - `ParseWidthMeters` déduit la vraie largeur depuis `width`, `lanes`, ou la classe OSM (`cycleway` 3,0 m, `track` 3,8 m, `residential` 5,4 m, `tertiary` 6,4 m, `secondary` 7,6 m, `primary` 9,6 m).
  - Ajout de `BiomeKind.Farmland` / `LandcoverClass.Farmland` (`farmland|meadow|pasture|orchard|vineyard|grass`) : les champs & prairies restent dégagés et ouverts, tandis que les forêts (`forest|wood`) reçoivent une couverture dense de pins/chênes.
- **Pente & dénivelé 3D nettement plus marqués tout en gardant une physique 100 % exacte (`RoadSpline3D.cs`, `TerrainLodGenerator.cs`, `DemElevationService.cs`, `ElevationSmoother.cs`, `MapTo3DWorldBuilder.cs`)** :
  - Amplification perceptuelle du relief 3D (`DefaultVisualReliefScale = 1.65×`) sur la route, le terrain et la hauteur sol des bâtiments/arbres (sans déformer les arbres/maisons/vélos) tout en conservant **100 % la vraie pente physique `Grade` et la vraie altitude `AltitudeMeters`** pour les watts, la vitesse, le D+ et le Geoid VE200.
  - DEM Terrarium autorisé jusqu'au zoom `z = 13` (19 m/pixel) + lissage gaussien affiné à `6,5 m` pour préserver les raidillons et bosses courtes.


---

## 21. Correction Bâtiments OSM Exacts (Emplacement, Forme Concave & Hauteur) + Génération 3D des Routes Croisées (`✅ Validé`)

- **Correction des 5 causes racines des bâtiments mal placés ou absents (`OsmOverpassService.cs`, `OsmOverpassParser.cs`, `OsmBuildingMeshBuilder.cs`, `MapTo3DWorldBuilder.cs`, `RouteDataModels.cs`)** :
  - **Endpoints OSM fiables & rapides** : bascule du primaire vers `https://overpass.openstreetmap.fr/api/interpreter` (HTTP 200 ~400 ms), correction du header `Accept: */*` (qui provoquait un rejet HTTP `406 Not Acceptable` sur `overpass-api.de`), ajout d'un fallback officiel **OpenStreetMap API v0.6 JSON** (`https://api.openstreetmap.org/api/0.6/map.json`), et découpage automatique en **tronçons corridor de ~2,5 km** (`BuildCorridorBboxes`, dédupliqués par `way.id`) pour couvrir les longs parcours sans perte de bâtiments.
  - **Parseur JSON structurel par profondeur d'accolades (`OsmOverpassParser.cs`)** : remplace l'ancienne regex cross-ways qui mélangeait la géométrie et les tags de deux bâtiments adjacents (ou s'embrouillait sur `"bounds": {...}`). Supporte à la fois `out tags geom qt;` et `node + way.nodes` (OSM API v0.6).
  - **Hauteur & toitures concaves exactes (`OsmBuildingMeshBuilder.cs`)** : hauteur réelle ancrée sur `avgGroundY + heightM` (plus d'étirement sur les terrains en pente), triangulation **Ear-Clipping 2D** pour les immeubles concaves en L/U/T, et assouplissement du rejet route (seuls les bâtiments dont le centre tombe sur la chaussée sont ignorés, préservant les maisons en bord de trottoir).
  - **Streaming AABB & invalidation automatique du cache v1/v2 (`MapTo3DWorldBuilder.cs`, `MainRideController.cs`)** : `RoutePackage.CurrentSchemaVersion = 3` rafraîchit automatiquement les anciens parcours en cache sans bâtiments exacts, et `UpdateStreaming` utilise désormais la distance XZ à la **boîte englobante AABB** (empêchant la disparition des bâtiments/routes croisées au début et à la fin des parcours > 3,2 km).
- **Génération 3D des routes croisées (`OsmCrossRoad`, `CrossRoadMeshBuilder.cs`, `BiomePropScatterJob.cs`)** :
  - Toutes les routes, rues et chemins carrossables/cyclables qui croisent ou longent le tracé (carrefours, T, ronds-points, ruelles, chemins gravier) sont extrudés en 3D avec leur vraie largeur et surface (`Asphalt`, `Cobblestone`, `Gravel`, ≤ 3 draw calls), collés au relief sculpté et fusionnés sans Z-fighting sous la couronne de la route principale (`-3,8 cm` à l'intersection).
  - Le cycliste reste **100 % guidé sur le `RoadSpline3D` du tracé choisi**.
  - Exclusion automatique des arbres, rochers, spectateurs et glissières de sécurité sur toutes les routes croisées et empreintes de bâtiments exacts (`IsBlockedByCrossRoadOrBuilding`).
- **Validation complète** : 8/8 garde-fous statiques, **83/83 tests EditMode**, **4/4 tests PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 22. Déblocage `VELO Loading...` — Tuiles Vectorielles Mondiales OpenFreeMap MVT (`z=14`) + Grille Spatiale O(1) (`✅ Validé`)

- **Cause racine du blocage sur `VELO Loading...`** :
  1. Les APIs Overpass / OSM 0.6 mettaient jusqu'à **343 secondes** (timeout en cascade sur 3–4 tronçons × 3 miroirs) sur un parcours de 15 km comme la Vallée de Chevreuse, bloquant le démarrage et renvoyant finalement `0` bâtiment.
  2. La vérification d'exclusion des props sur les routes croisées/bâtiments parcourait une liste brute en `O(N × M)` sur le thread principal lors de l'éparpillement de 50 000+ arbres.
- **Migration vers les tuiles vectorielles binaires OpenFreeMap MVT (`MvtVectorTileDecoder.cs`, `OsmOverpassService.cs`, `RouteDataModels.cs`)** :
  - Décodeur Protobuf MVT v2.1 pur C# zéro dépendance (`< 5 ms` par tuile `z=14`) décodant les couches `building` (empreintes exactes + vraie `render_height`), `transportation` (routes principales + routes croisées 3D avec classe, largeur, surface et ponts/tunnels), `landcover`, `landuse`, `water` et `waterway` partout dans le monde.
  - Téléchargement **en parallèle** des tuiles `z=14` le long du tracé avec **cache disque persistant** (`TileCache/mvt_14_x_y.pbf`) et **budget strict de 7,5 s max** (`CancellationTokenSource`), + fallback hors-ligne sécurisé dans `MainRideController.cs` (`LoadGpxWorldAsync` + `Start()`).
  - Passage au `SchemaVersion = 4` pour mettre à jour automatiquement les parcours précédemment mis en cache sans bâtiments.
- **Masque d'exclusion spatial O(1) (`BiomePropScatterJob.cs`)** :
  - Rastérisation des routes croisées et bâtiments exacts dans un masque spatial `HashSet<long>` (cellules de `4 m`) en `< 2 ms`, réduisant le filtrage des arbres/rochers/glissières de plusieurs dizaines de secondes à `< 30 ms`.
- **Validation** : 8/8 garde-fous, 19/19 Rust, **84/84 EditMode** (dont `MvtVectorTileDecoder_DecodesBuildingHeightAndCrossRoad_FromBinaryProtobuf`), **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 23. Upgrade Architectural AAA des Maisons (Option B Hybride : Shaders Façades PBR + Toits 2 Pans/Débords/Cheminées + CustomModels OSM) (`✅ Validé`)

- **Nouveaux Shaders URP PBR (`VeloArchitecturalFacade.shader`, `VeloArchitecturalRoof.shader`, `VeloPhase08SetupMenu.cs`)** :
  - **Façades architecturales détaillées (`VELO/URP/ArchitecturalFacade`)** : fenêtres multi-étages calibrées au mètre (`UV0` métrique) avec vitres sombres réfléchissantes (Fresnel ciel + spéculaire soleil + lueur intérieure aléatoire), cadres & meneaux, **volets bois/peints** (vert sauge, bleu Provence, chêne, ardoise) sur les maisons rurales, **garde-corps & vitrines RDC** sur les immeubles urbains, **portes d'entrée en bois** au rez-de-chaussée, **soubassement pierre naturelle**, corniche et **Ambient Occlusion (AO)** sous les débords de toit et au contact du sol + ombres portées réelles (`ShadowCaster`).
  - **Toitures texturées PBR (`VELO/URP/ArchitecturalRoof`)** : variation réaliste par maison (tuiles terre cuite, vieillies, brunes, ardoise bleu-gris, zinc/gravier urbain) avec micro-relief des rangées de tuiles.
- **Géométrie 3D enrichie (`OsmBuildingMeshBuilder.cs`, `MvtVectorTileDecoder.cs`, `RouteDataModels.cs`)** :
  - **Toits à 2 pans (gabled)** orientés sur l'axe principal des maisons rectangulaires avec **pignons maçonnés**, **débords de toiture de `+0,45 m`**, **cheminées** en briques/pierre sur les maisons rurales, et **murets acrotères (`+0,45 m`)** sur les toits plats urbains.
  - Palette de couleurs architecturales déterministe par maison + lecture de la vraie couleur OSM `colour` (`HexColor`) depuis les tuiles MVT.
- **Option B — Mode Hybride `CustomModels/` (`MapTo3DWorldBuilder.cs`, `VeloCustomAssetReplacer.cs`)** :
  - Tout modèle 3D `.fbx`/`.glb`/`.obj` importé via `scripts/import_custom_assets.sh` est tagué `Custom_*`. Dès qu'au moins 1 maison 3D est présente dans `CustomModels/Buildings_Rural/`, les maisons individuelles OSM sont automatiquement remplacées par vos modèles 3D (jusqu'à 16 variantes en GPU Instancing) à la **position, orientation (axe de la parcelle) et taille exactes**, tandis que les immeubles complexes/mitoyens gardent l'extrusion exacte avec les façades AAA.
- **Validation** : 8/8 garde-fous, 19/19 Rust, **85/85 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 24. Extraction Maximale des Données Réelles (9 Couches MVT + Satellite 2K + Forêts Organiques/Haies + Rivières 3D + Villages/Rues Live HUD) (`✅ Validé`)

- **Extraction complète de 9 couches MVT OpenFreeMap (`RouteDataModels.cs`, `MvtVectorTileDecoder.cs`, `SchemaVersion = 5`)** :
  - `building` (empreintes exactes + hauteurs réelles + couleur OSM `colour`), `transportation` (largeurs/surfaces + routes croisées 3D), `landcover` (`wood`/`forest`, `farmland`/`meadow`), `landuse` & `park` (`BiomeKind.Park` pour parcs/jardins/cimetières), `water` (lacs/étangs, filtrage des piscines privées), **`waterway`** (`OsmWaterway` : rivières, canaux, ruisseaux en 3D), **`place`** (`OsmPlaceMarker` : vrais noms de villages/villes/hameaux), **`poi`** (surélévation automatique des églises, châteaux et mairies), et **`transportation_name`** (`OsmRoadNameMarker` : vrais noms de rues et routes départementales).
- **Satellite 2K & Grille Landcover 7× plus dense (`SatelliteLandcoverService.cs`)** :
  - Passage de `DefaultLandcoverResolution = 96 → 256` et `DefaultMosaicSize = 1024 → 2048` pour des lisières de forêts, bosquets et textures sol nettement plus fidèles.
- **Forêts naturelles, haies bocagères, parcs & berges de rivières (`BiomePropScatterJob.cs`)** :
  - Placement organique par bruit de Perlin (zéro effet grille), arbres plus jeunes en lisière / plus grands au cœur, essences calibrées selon altitude et latitude (~76 % feuillus chênes en plaine, ~86 % conifères > 1 000 m), haies bocagères le long des bordures réelles de champs (`ScatterFarmlandHedgerows`), parcs arborés (`BiomeKind.Park`), et saules/chênes de berge le long des rivières (`ScatterWaterwayRiparianTrees`) avec exclusion spatiale `O(1)` des cours d'eau.
- **Rivières & ruisseaux animés 3D (`WaterwayMeshBuilder.cs`, `MapTo3DWorldBuilder.cs`)** :
  - Extrusion de tous les cours d'eau en rubans d'eau animée URP (1 draw call), passant proprement sous les ponts routiers (`-0,35 m`) sans Z-fighting.
- **Affichage live des villages et noms de routes Zero-GC (`MainRideController.cs`, `ZwiftStyleMenuUI.cs`)** :
  - Pré-formatage des bannières au chargement (`📍 <Village>` / nom de rue actif) affiché sur le HUD et en toast discret à l'entrée de chaque village réel — `0 B GC Alloc` par frame (plus préchauffage complet de l'atlas TMP `0123456789` + labels `v1`/`v2`).
- **Validation** : 8/8 garde-fous, 19/19 Rust, **86/86 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 25. 8 Types Architecturaux de Bâtiments + Sols Terrain Réels + Lits de Rivières Creusés + Voies Ferrées 3D (`✅ Validé`)

- **Classification de 8 catégories de bâtiments (`RouteDataModels.cs`, `MvtVectorTileDecoder.cs`, `SchemaVersion = 6`)** :
  - Croisement des empreintes `building` avec les zones `landuse` (`industrial`, `commercial`, `school`/`university`/`library`, `farmland`, `pitch`), les `poi` (`place_of_worship`, `castle`, `town_hall`, `school`, `restaurant`, `bar`, `shop`, `hotel`) et les dimensions réelles → enum `OsmBuildingCategory` (`House`, `Apartment`, `Commercial`, `Industrial`, `Church`, `Civic`, `Farm`, `Garage`).
- **8 styles de façades & toitures PBR dédiés (`VeloArchitecturalFacade.shader`, `OsmBuildingMeshBuilder.cs`)** :
  - Encodage de la catégorie dans `vertexColor.a` (`(cat + 0.5) / 8.0`) : **Maisons** (volets colorés, porte bois, toits 2 pans + cheminée), **Immeubles** (garde-corps fer forgé, hall vitré, acrotère), **Commerces** (vitrines lumineuses + bandeau/auvent coloré), **Industriel** (bardage tôle nervurée, portes sectionnelles, bandeaux vitrés hauts), **Églises/Monuments** (pierre de taille, baies cintrées gothiques, clocher/flèche ardoise 1,85×), **Civique/Écoles** (pilastres pierre claire, ardoise), **Fermes/Granges** (maçonnerie rustique, portes de grange), **Garages/Dépendances** (porte de garage sans faux étages).
  - En mode hybride Option B (`CustomModels/Buildings_Rural/`), seules les maisons (`House`) sont remplacées par vos modèles 3D, préservant les églises, commerces, usines, fermes et garages exacts.
- **Sols terrain différenciés & lits de rivières creusés (`TerrainLodGenerator.cs`, `VeloTriplanarTerrain.shader`, `WaterwayMeshBuilder.cs`, `SatelliteLandcoverService.cs`)** :
  - Chaque sommet du terrain encode sa vraie nature de sol (`Forest` humus sombre, `Farmland` terre/blé doré, `Urban`/`RuralBuilding` béton/gravier minéral, `Pitch` pelouse sport, `Water` lit gravier) dans `vertexColor`, modulée avec le détail triplanaire organique vs minéral + photo satellite 2K.
  - Creusement réel de **`-0,85 m`** sous les cours d'eau (`BuildRiverbedCarveMap`, fondu propre près des ponts) pour que les rivières 3D coulent dans de vraies berges encaissées (`freeWaterY = terrainY - 0,16 m`).
- **Voies ferrées 3D (`RailwayMeshBuilder.cs`, `MapTo3DWorldBuilder.cs`, `BiomePropScatterJob.cs`)** :
  - Extraction des voies `transportation: class=rail` → extrusion en 2 lots (ballast gravier `Road_Gravel` + double rail acier à écartement standard `1,435 m` `Env_Guardrail`), passages à niveau sans Z-fighting et exclusion spatiale `O(1)` des arbres sur les voies ferrées.
- **Validation** : 8/8 garde-fous, 19/19 Rust, **87/87 EditMode**, **4/4 PlayMode (`0 B GC Alloc`, avec correction définitive du dirtying TMP en batchmode)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 26. Multi-Variantes Végétation & Supporters V5 (Normales Sphériques) + Système de Swap 1-Clic (`✅ Validé`)

- **Arbres multi-espèces photoréalistes à normales sphériques (`VeloPhase08SetupMenu.cs`)** :
  - Ajout de `CombineSubmeshGroupsWithSphericalFoliage` (normales volumétriques sphériques façon *SpeedTree* sur tout le feuillage — fini les cartes plates !).
  - **3 variantes de conifères (`Env_Tree_Pine`)** : Épicéa alpin élancé, Pin sylvestre à tronc rougeâtre & couronne large, Jeune sapin compact.
  - **4 variantes de feuillus (`Env_Tree_Oak`)** : Grand chêne d'été, Hêtre européen profond, Bouleau argenté à tronc clair, Chêne doré ensoleillé — instanciés automatiquement en GPU Instancing sans coût de draw call supplémentaire.
- **4 variantes de supporters Tour de France articulés (`Env_Spectator`)** :
  - Remplacement de la capsule grise par 4 supporters colorés et articulés (jambes, maillots jaune/bleu/rouge/vert, bras levés qui applaudissent, tête & casquette).
- **Système de Swap 1-Clic Modèles 3D + Textures (`scripts/swap_assets.sh`, `VeloCustomAssetReplacer.cs`, `LISEZMOI_CUSTOM_MODELS.md`)** :
  - Ajout du dossier `CustomModels/Textures/` (`asphalt.*`, `cobbles.*`, `gravel.*`, `grass.*`, `rock.*`, `snow.*`, `facade.*`, `roof.*`, `sky.*`) pour remplacer n'importe quelle texture PBR en glissant simplement une image.
  - Script `scripts/swap_assets.sh` (`--status`, `--open`, import direct ou `--build`) affichant en un coup d'œil quels slots utilisent vos modèles perso vs les variantes intégrées VELO.
- **Validation** : 8/8 garde-fous, 19/19 Rust, 87/87 EditMode, 4/4 PlayMode (`0 B GC Alloc`), et reconstruction des livrables macOS / Windows / Serveur.


---

## 27. Mode Hybride Cesium for Unity + Google Photorealistic 3D Tiles (`✅ Validé`)

- **Gestion sécurisée du token Cesium ion (`client-unity/Assets/Resources/cesium_config.json`, `.gitignore`, `CesiumConfigLoader.cs`)** :
  - Création automatique de `Assets/Resources/cesium_config.json` (et ajout dans `.gitignore` à la racine du dépôt) avec chargement dynamique via `Resources.Load<TextAsset>("cesium_config")`.
- **Gestionnaire central & bascule instantanée (`WorldRenderModeManager.cs`, `ICesiumWorldBridge.cs`, `MapTo3DWorldBuilder.cs`, `MainRideController.cs`, `ZwiftStyleMenuUI.cs`)** :
  - Enum `WorldRenderMode { Procedural, CesiumGoogleHybrid }` commutable à la volée dans l'Inspector, via le bouton HUD `3D: PROC (H)` ↔ `3D: GOOGLE (H)`, ou la touche clavier `H`.
  - Séparation de la hiérarchie du monde en `ProceduralRoadRoot` (toujours actif — ruban de route PBR lissé, spline et physique cycliste) et `ProceduralEnvironmentRoot` (terrain procédural, bâtiments OSM, voies ferrées, rivières et végétation — masqué en mode hybride).
  - Ajustement automatique de l'échelle verticale de la route à `1:1` géodésique (`1.0f`) en mode `CesiumGoogleHybrid` (vs `1.65f` en mode `Procedural`) en `< 10 ms`.
- **Pont Cesium for Unity & Google 3D Tiles (`Velo.CesiumBridge.asmdef`, `CesiumForUnityWorldBridge.cs`, `manifest.json`, `scripts/install_cesium_package.sh`)** :
  - Registre officiel Cesium (`https://unity.pkg.cesium.com`) pré-configuré dans `manifest.json`, et assembly optionnel `Velo.CesiumBridge.asmdef` piloté par `versionDefines` (`VELO_HAS_CESIUM` + `VELO_HAS_SPLINES`) qui s'active automatiquement dès l'installation des packages `com.cesium.unity` et `com.unity.splines`.
  - Création dynamique d'un `CesiumGeoreference` aligné sur le premier point GPX (`SetOriginLongitudeLatitudeHeight`) + enfant `Cesium3DTileset` (`FromCesiumIon`, `ionAssetID = 2275207`, `createPhysicsMeshes = true`).
  - Découpage automatique du couloir routier (`RoadCorridorPolygonBuilder.cs` : simplification Douglas-Peucker + polygone tampon fermé sans auto-intersection de `6,5 m` par côté = `13 m` de large) appliqué via `CesiumCartographicPolygon` (`SplineContainer` + `BezierKnot`) et `CesiumPolygonRasterOverlay` (`excludeSelectedTiles = true`).
  - Calage altimétrique automatique géoïde EGM96 → ellipsoïde WGS84 (`SampleHeightMostDetailed` + fallback `Physics.Raycast` vertical sur les colliders Cesium) + slider d'ajustement fin dans l'Inspector (`_manualHeightOffsetMeters`, `-80..+80 m`).
- **Finition visuelle hybride (`RoadMeshExtruderJob.cs`, `WorldRenderModeManager.cs`)** :
  - Bordure d'accotement élargie (`1,85 m`) inclinée vers le bas (`-0,24 m`) avec jupe d'ancrage (`-2,40 m`) pour fondre la route PBR dans la découpe Google 3D Tiles.
  - Harmonisation automatique du Fog atmosphérique, de l'éclairage directionnel et de la colorimétrie en mode hybride (et restauration exacte au retour en mode procédural).
- **Validation** : 8/8 garde-fous, 19/19 Rust, **88/88 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)** avec le package natif `com.cesium.unity 1.27.0` + `com.unity.splines 2.9.2` + modules `unitywebrequesttexture`/`imageconversion` installés et compilés (`materialKey = "Clipping"`, spline `TangentMode.Linear`, `_georeference.Initialize()` avant `SetOriginLongitudeLatitudeHeight`), et reconstruction des livrables macOS / Windows / Serveur embarquant Google 3D Tiles.
- **Correctifs qualité & boucles fermées Google 3D (post-test terrain Paris / Alpe d'Huez)** :
  - `CesiumPolygonRasterOverlay.excludeSelectedTiles = false` + fenêtre locale de couloir non auto-intersectante (`RoadCorridorPolygonBuilder.BuildLocalCorridorWindowEnu`, `-250 m` à `+850 m`) : corrige définitivement la disparition des tuiles Google 3D sur les parcours en boucle fermée (ex. Paris / Place de l'Étoile) et sur les traces > 20 000 points.
  - Streaming HD ciblé octree (`CesiumForUnityWorldBridge.cs`, `WorldRenderModeManager.cs`) : `preloadAncestors = false`, `preloadSiblings = false`, `loadingDescendantLimit = 20`, `maximumScreenSpaceError = 20.0f`, `enableFogCulling = true`, `farClipPlane = 3 500 m`, polygone corridor en sens antihoraire (CCW) conforme `CesiumCartographicPolygon`, découpe `COUPE` désactivée au démarrage initial (activable en 1 clic une fois les tuiles affichées pour éviter le blocage à `56 %`), et compteur de tuiles en direct `G3D XX% (Nt)…` dans le HUD.
  - Bouton HUD **`AUTO`** remet à zéro l'offset manuel (`0 m`) et relance `SampleHeightMostDetailed` sur la position courante du cycliste, avec indicateur jaune `G3D XX% · STREAM…` pendant le téléchargement initial.
  - Route bi-sous-maillage (`RoadMeshExtruderJob.cs`, `MapTo3DWorldBuilder.cs`) : sous-maillage 0 chaussée asphalte (`u=0..1`) + sous-maillage 1 accotement gravier incliné (`Road_Gravel`), supprimant la double ligne blanche sur les accotements.
  - Signe du biais altimétrique corrigé (`medianDelta + 0.90 m` pour placer le bitume PBR nettement au-dessus de la chaussée photogrammétrique Google sans enterrer les roues), glissement automatique de la fenêtre `COUPE` tous les `350 m` au fil du parcours, `maximumSimultaneousTileLoads = 16` (anti-saturation VPN), et mini-barre HUD complète (`G3D % (Nt)`, `SOL -2m`, `SOL +2m`, `AUTO`, `ECO / HD (SSE6)`, `COUPE ON/OFF`).


---

## 28. Mode Procédural Vivant V6 — Ponts 3D, Filtrage Métro/Carrefours & Mobilier Urbain (`✅ Validé`)

- **Suppression des lignes de métro souterraines & tunnels en surface (`MvtVectorTileDecoder.cs`, `RailwayMeshBuilder.cs`, `RouteDataModels.cs`)** :
  - Lecture prioritaire de `brunnel` (`bridge`/`tunnel`) + filtrage strict des tunnels souterrains (`brunnel == "tunnel"`), `class == "transit"`, `subclass` (`subway`, `light_rail`, `tram`, `monorail`, `funicular`) et filtrage géométrique en ville pour nettoyer même les anciens parcours déjà en cache (`CurrentSchemaVersion = 7`).
- **Carrefours propres sans routes qui se confondent (`CrossRoadMeshBuilder.cs`, `RoadSpline3D.cs`)** :
  - Ajout de `FindNearestRoadInfoWithTangent` + découpage/élagage automatique de toute voie secondaire parallèle/doublon dans le corridor du boulevard principal (`dist < halfW + 5,8 m` & `|dot| > 0,68`), encastrement net `-3,2 cm` sous la chaussée principale aux vrais carrefours perpendiculaires, et suppression de la bande verdâtre sur les bords d'asphalte (`VeloPhase08SetupMenu.cs`).
- **Vrais ponts 3D automatiques (`BridgeMeshBuilder.cs`, `MapTo3DWorldBuilder.cs`)** :
  - Détection combinée `brunnel == "bridge"` + chaque traversée de cours d'eau (`OsmWaterway`), générant tablier renforcé (`-0,65 m`), parapets pierre/béton (`+0,90 m`), garde-corps métalliques (`+1,16 m`) et piles de pont descendant à `-9,5 m` dans le lit de la rivière.
- **Vie urbaine & rurale (`UrbanStreetscapeMeshBuilder.cs`, `BiomePropScatterJob.cs`)** :
  - **En ville** : trottoirs 3D surélevés (`+16 cm`, largeur `2,75 m`) avec bordures pierre remplaçant le gravier marron de campagne, lampadaires parisiens tous les `26 m`, potelets de trottoir, bancs publics, alignements d'arbres d'avenue (`24 m`) et piétons/supporters en bord de trottoir.
  - **En campagne/montagne** : balises/bornes kilométriques blanches tous les `44 m`, buissons bas et rochers naturels de bord de route.
- **Double mode conservé** : Mode 1 Procédural Complet (par défaut, 100 % hors ligne sans VPN) + Mode 2 Hybride Cesium Google 3D (bascule instantanée `H`).
- **Validation** : 8/8 garde-fous, 19/19 Rust, **89/89 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 29. Cycliste Pro Tour de France, Peloton Multi-Équipes, Vie Aérienne/Vitesse & HUD Zéro Chevauchement (`✅ Validé`)

- **Avatar Cycliste Pro sans séparation buste/bassin (`VeloPhase08SetupMenu.cs`, `RiderVisualObserver.cs`)** :
  - Correction définitive de l'écart visuel entre le torse orange et le cuissard noir : pivot lombaire `RiderUpperBody` centré directement sur le bassin + `LowerBackBridge` + `JerseyWaist`, synchronisation de la hauteur `RiderHips` en danseuse (`OutOfSaddle`) et en position aéro (`Supertuck`).
  - Ajout des détails pro visibles en 3e personne : **poches dorsales**, **dossard blanc Tour de France**, **manches courtes**, **gants sur cocottes**, **chaussettes hautes blanches**, **bidon sur le cadre**, **bande aéro sur le casque**, **feu LED arrière rouge** et **ombre de contact au sol sous les pneus**.
- **Peloton WorldTour multi-équipes (`RiderVisualObserver.cs`)** :
  - Coloration dynamique par `MaterialPropertyBlock` (`0 B GC Alloc`) attribuant **8 couleurs de maillots d'équipes pro** au peloton (Jaune, Bleu Sky, Rouge, Vert Sprint, Marine, Violet, Céleste, Blanc) tandis que le joueur conserve son maillot signature Orange VELO.
- **Ambiance vivante & sensation de vitesse (`LivingWorldAmbienceController.cs`, `MainRideController.cs`)** :
  - **14 oiseaux animés** planant en cercles thermiques dans le ciel (battement d'ailes fluide, `0 B GC Alloc`).
  - **Filets d'air aérodynamiques** à haute vitesse (`> 36 km/h`) et dans l'aspiration du peloton (`> 14 %`).
- **HUD propre sans chevauchement (`ZwiftStyleMenuUI.cs`)** :
  - Rééquilibrage des cartes haut-gauche (`PowerBoxPro` 312 px) et centre (`CenterTelemetry` 508 px) pour que les badges `Z1..Z7` et `3s` ne soient plus jamais recouverts sur écrans 16:10 (MacBook).
- **Validation** : 8/8 garde-fous, 19/19 Rust, **89/89 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 30. Terrain Photorealiste V6 — Micro-Normales PBR, Pavage Urbain, Strates Rocheuses & Fidélité LOD0 (`✅ Validé`)

- **Shader Terrain URP Photorealiste (`VeloTriplanarTerrain.shader`)** :
  - **Relief micro-normal analytique (`ddx/ddy` bump mapping)** sur 100 % du sol sans texture supplémentaire : touffes d'herbe multi-octaves en prairie/forêt, dalles de pierre parisienne avec joints biseautés (`EvaluateUrbanPaving`) en ville, strates géologiques horizontales & fissures sur les falaises rocheuses, et éclat cristallin + teinte froide en ombre sur la neige alpine.
  - **Occlusion ambiante de crevasse (`creviceAo`)** et **réponse spéculaire physique** différenciée (herbe mate, pierre/roche minérale, neige scintillante).
  - **Fusion satellite adaptative à la distance** : de près (`< 40 m`), les textures PBR triplanaires nettes + pavage restent majoritaires (fini le flou satellite `2 m/pixel` au ras des roues !), puis le drapé satellite réel monte progressivement jusqu'à `82 %` sur les collines et vallées lointaines.
- **Fidélité géométrique & sols réalistes (`TerrainLodGenerator.cs`, `MapTo3DWorldBuilder.cs`)** :
  - Résolution du maillage terrain augmentée près de la route : **LOD0 `48 → 64` (`4,0 m/quad`)** et **LOD1 `20 → 28`** pour épouser plus finement les talus, cols et berges de rivières.
  - Masque automatique `BuildUrbanPlazaMask` autour des immeubles OSM urbains (rayon `18 m`) estampillant le pavage pierre parisien chaud au pied des façades haussmanniennes au lieu de l'herbe vert menthe.
  - Palette de sols européens enrichie (humus forestier profond, prairies naturelles, blés/terres dorées, granit alpin).
- **Validation** : 8/8 garde-fous, 19/19 Rust, **89/89 EditMode**, **4/4 PlayMode (`0 B GC Alloc`)**, et reconstruction des livrables macOS / Windows / Serveur.


---

## 31. Transformation AAA — Monde Vivant, Rendu URP SSAO, Tunnels/Monuments OSM, Convoi Tour de France, Power-Ups, Nameplates 3D & Garage Live

### Objectif
Pousser VELO au niveau d'un jeu de cyclisme AAA complet, immersif et vivant — à la fois sur le plan **visuel/3D** (URP SSAO, ombres 4096px 4 cascades, route mouillée réfléchissante sous la pluie, fenêtres illuminées la nuit, herbes animées au vent, tunnels voûtés, vrais monuments/fontaines/terrasses OSM, signalétique Tour de France), **monde vivant** (voiture d'assistance Mavic jaune avec 2 vélos sur le toit, moto TV caméra, trafic civil en sens inverse, foule & cloches de vache audio) et **boucle de jeu cycliste** (Power-Ups tactiques `ESPACE`, Drops `💧`, classement peloton live `POS X/100`, étiquettes 3D flottantes au-dessus des coureurs, personnalisation maillot & cadre 3D en temps réel dans le Garage), tout en conservant le double mode **Procédural Hors-Ligne + Cesium Google 3D (`H`)** et **`0 B GC Alloc`**.

### Changements techniques majeurs
1. **Rendu URP AAA, SSAO & Shaders dynamiques** :
   - `VeloURPAsset.asset` : activation de la texture de profondeur (`m_RequireDepthTexture: 1`), shadowmap **4096 px**, distance d'ombre **240 m**, **4 cascades**, ombres douces activées.
   - `VeloPhase08SetupMenu.cs` : activation automatique du feature URP **Screen Space Ambient Occlusion (SSAO)** sur `VeloURPRenderer.asset`, génération de `Velo_SwayingGrass_Mat.mat` et câblage de `VELO/URP/PbrRoad` sur `Road_Asphalt`.
   - `VeloPbrRoad.shader` (nouveau) : shader PBR URP pour la route avec micro-grain bitume, traces d'usure de pneus, support des phares/lumières additionnelles et **flaques de pluie / reflets miroirs** pilotés en temps réel par `_VeloRoadWetness`.
   - `VeloArchitecturalFacade.shader` : ajout de `_VeloNightGlow` illuminant chaleureusement les fenêtres et rez-de-chaussée commerciaux au coucher du soleil, sous la pluie et la nuit (piloté par `DynamicWeatherAndSkyController.cs`).
   - `VeloSwayingGrass.shader` (nouveau) : shader double-face d'herbes et fleurs sauvages oscillant au vent avec occlusion racinaire et translucidité.
2. **Données OSM avancées, Tunnels 3D, Monuments 3D, Herbes & Signalétique Tour de France** :
   - `RouteDataModels.cs` (`CurrentSchemaVersion = 8`) & `MvtVectorTileDecoder.cs` : extraction des POI OSM réels (`OsmLandmark` : `Fountain`, `Monument`, `CafeTerrace`, `Tower`, `Viewpoint`) avec déduplication spatiale.
   - `TunnelMeshBuilder.cs` (nouveau) & `RoadSpline3D.cs` : génération de vrais **tunnels voûtés 3D** avec portails d'entrée/sortie et bandeaux LED intérieurs tous les 14 m partout où OSM taggue `brunnel=tunnel` (correction de `ResolveSegmentMeta` pour prioriser le segment le plus spécifique).
   - `OsmLandmarkMeshBuilder.cs` (nouveau) : construction 3D de fontaines à bassins d'eau animée, obélisques/monuments, terrasses de cafés parisiens (tables & parasols), tours/châteaux et belvédères alpins aux coordonnées OSM exactes.
   - `RoadsideGrassMeshBuilder.cs` (nouveau) : herbes 3D et fleurs des champs (1 seul draw call batché, ancré sur le relief DEM, strictement exclu des zones urbaines, eau, roche, ponts, tunnels et carrefours).
   - `RoadSignageMeshBuilder.cs` (nouveau) : **Flamme Rouge (`1 KM`)**, panneaux de décompte (`5 KM`, `3 KM`, `500 M`, `200 M`), panneaux d'alerte col (`>= 6%`) et **barrières Tour de France** sur les zones de départ, d'arrivée (160 m) et sprints intermédiaires.
   - `MapTo3DWorldBuilder.cs` : intégration complète de tous les nouveaux builders sous `_proceduralEnvRoot` (compatibilité totale avec le basculeur `H` Google 3D).
3. **Convoi Tour de France & Trafic Civil Vivant (`0 B GC Alloc`)** :
   - `LivingTrafficAndConvoyController.cs` (nouveau) : **voiture d'assistance neutre Mavic jaune** (break + galerie + 2 vélos sur le toit + roues animées), **moto TV caméra Tour de France** et **6 voitures civiles en sens inverse** recyclées dans une fenêtre glissante autour du cycliste, avec phares/feux arrière intensifiés au coucher du soleil, sous la pluie et la nuit.
4. **Boucle de Jeu AAA — Power-Ups, Nameplates 3D, Drops, Garage 3D Live & Audio Foule** :
   - `CyclingPowerUpSystem.cs` (nouveau) : 4 Power-Ups tactiques (**Casque Aéro**, **Plume Grimpeur**, **Aspiration Pro**, **Sprint Turbo**) octroyés tous les 1,5 km ou au passage d'une arche, déclenchables par **`ESPACE`** ou le bouton HUD dédié ; cumul continu de **Drops (`💧`)** selon les watts, la pente et le drafting ; calcul temps réel du classement peloton (`POS X/N`).
   - `PelotonNameplateOverlay.cs` (nouveau) : étiquettes flottantes 3D projetées au-dessus des 8 coureurs proches (badge coureur/pacer + `W/kg`) avec tables de chaînes pré-allouées garantissant **`0 B GC Alloc`**.
   - `RiderVisualObserver.cs`, `RiderVisualPool.cs` & `ZwiftStyleMenuUI.cs` : **personnalisation live 3D** dans l'onglet Garage (6 maillots WorldTour + 5 peintures de cadre carbone/pro appliqués immédiatement sur l'avatar 3D et sauvegardés dans `velo_profile.json`).
   - `ProceduralCyclingAudioEngine.cs` : ajout de l'ambiance **foule Tour de France + cloches de vache alpines** à l'approche du départ, des arches Sprint/KOM et de l'arrivée, plus une fanfare synthé 3 notes lors des Power-Ups / arches (`0 B GC Alloc` dans le thread DSP).

### Validation
- **8/8** scripts de garde-fous architecturaux (`verify_phase01.py`..`verify_phase08.py`) : PASS.
- **19/19** tests Rust serveur autoritaire : PASS.
- **94/94** tests Unity EditMode (+5 nouveaux tests couvrant Tunnels 3D, 5 archétypes OSM Landmarks, Herbes 3D rurales vs urbaines, Flamme Rouge/Barrières/Signalétique et `CyclingPowerUpSystem`) : PASS.
- **4/4** tests Unity PlayMode (scène complète en direct + swap V1↔V2 + **`0 B GC Alloc`** strict) : PASS.
- Reconstruction complète des livrables finaux (`dist/VELO-Installer.dmg`, `dist/VELO-Windows-x64.zip`, `dist/VELO-Server-SelfHost.zip`).
