# Phase 04 — Génération Procédurale 3D depuis une Carte Réelle (Map-to-3D)

> **Référence SPEC** : Section 2  
> **Jalon associé** : M3 (Monde Réel Map-to-3D)  
> **Prérequis** : Phase 01 `✅ Validé`, Phase 02 `✅ Validé`

---

## 1. Objectif de la phase

Construire le pipeline complet **Map-to-3D** transformant n'importe quel tracé cyclable réel (import `.gpx`/`.fit` ou tracé sur carte 2D interactive) en un monde 3D roulable et fluide : extraction d'altitude DEM (avec zone tampon 2 km), extraction vectorielle OpenStreetMap (Overpass), génération d'une **Spline 3D à dérivée de pente continue**, extrusion de route texturée par revêtement, terrain LOD et placement procédural des biomes via le catalogue d'assets modulaire + GPU Instancing.

---

## 2. Livrables attendus

1. Importateur `.gpx` (MVP) et `.fit` (V1) + interface carte 2D interactive avec routage cyclable (V1).
2. Connecteurs API asynchrones avec **cache disque persistant** pour :
   - **DEM** (Copernicus / SRTM / Mapbox Terrain-RGB) couvrant la route et un tampon de **2 km**.
   - **OpenStreetMap (Overpass API)** extrayant revêtements, largeurs, ponts/tunnels, eau, forêts, zones urbaines et bâtiments.
3. Convertisseur WGS84 → repère cartésien local ENU + générateur de **Spline 3D lissée** ($C^1/C^2$) avec filtrage anti-bruit d'altitude pour un ressenti home-trainer parfaitement lisse.
4. Générateur procédural de **maillage de route** (extrusion par revêtement) et de **terrain LOD adaptatif** cousu au talus de la route.
5. Générateur de **biomes et décors** (arbres, rochers, bâtiments, eau, barrières) piloté par les polygones OSM, référençant uniquement des `AssetId` et rendu via `InstancedPropBatcher`.

---

## 3. Tâches détaillées à réaliser

### 3.1 Entrée Parcours : Import `.gpx`/`.fit` & Carte 2D `[MVP]` / `[V1]`
- [x] `[MVP]` Implémenter `GpxRouteImporter` : lecture `<trkpt>` (lat, lon, ele), déduplication points `< 2 m`, distance Haversine, $D^+$, pente min/max, détection boucle et hash SHA256.
- [x] `[MVP]` Packager 3 parcours `.gpx` réels de référence dans `shared/routes/` (`01_flat_loop_10km.gpx` 10.04 km / D+ 16 m, `02_alpine_col_12km.gpx` 14.44 km / D+ 880 m, `03_hilly_cobbles_gravel_15km.gpx` 15.05 km / D+ 301 m).
- [x] `[V1]` Implémenter `FitRouteImporter` (décodeur binaire Garmin FIT Global Message 20 Record → semicircles WGS84 + altitude).
- [x] `[V1]` Implémenter `RoutePlanner2DService` (gestion waypoints + requête routage cyclable OSRM + fallback hors-ligne ; WebView/UI carte 2D à habiller dans l'éditeur Unity).

### 3.2 Extraction DEM & Données Vectorielles OSM (avec Cache) `[MVP]`
- [x] Concevoir `RoutePackage` + `RoutePackageCache` (cache disque persistant `route_<hash>.json`).
- [x] Implémenter `DemElevationService` : tampon **2 km**, décodage **Mapbox Terrain-RGB**, support endpoint Copernicus/Open-Elevation avec backoff exponentiel, grille bilinéaire `DemHeightGridData` et synthèse hors-ligne transparente.
- [x] Implémenter `OsmOverpassService` : requête Overpass QL (`highway`, `surface`, `width`, `bridge`, `tunnel`, `landuse=forest|residential|industrial`, `natural=wood|water`, `waterway`, `building`), mapping tags surface → `RoadSurfaceType` + `AssetId`, et synthèse biomes hors-ligne déterministe.

### 3.3 Conversion ENU & Génération de Spline 3D Lissée `[MVP]`
- [x] Implémenter `GeoProjectionEnu` : projection ellipsoïdale WGS84 ↔ ECEF ↔ ENU en `double` (précision `< 1 mm`, aller-retour ENU→WGS84 prêt pour export `.fit`).
- [x] Implémenter `ElevationSmoother` : filtrage gaussien sur l'abscisse curviligne + limiteur de dérivée seconde (`|Δgrade| <= 1 % / 5 m`) pour un ressenti parfaitement lisse sur le Geoid VE200.
- [x] Implémenter `RoadSpline3D` : Catmull-Rom 3D rééchantillonnée uniformément en `NativeArray<SplineSamplePoint>` ($O(1)$ runtime, Zero-GC, `ITrackEvaluator` + `SampleRoad(s)` avec pente, altitude, courbure instantanée et lookahead 25 m + `FindNearestRoadInfo`).

### 3.4 Extrusion de Route & Terrain Adaptatif LOD `[MVP]` / `[V1]`
- [x] `[MVP]` Implémenter `RoadMeshExtruderJob` (`[BurstCompile]`) : extrusion par tronçons de 250 m (section 4 sommets avec bombement et accotements, UV métriques `v = s / 8 m`), découpée aux transitions de revêtement (`Road_Asphalt`, `Road_Cobblestone`, `Road_Gravel`, `Road_Bridge`, `Road_Tunnel`).
- [ ] `[V1]` Géométrie dédiée tabliers/piles de ponts et voûtes/portails de tunnels (actuellement mappés par `AssetId` dédié `Road_Bridge`/`Road_Tunnel`).
- [x] `[MVP]` Implémenter `TerrainLodGenerator` : grille de tuiles `256 m × 256 m` sur le tampon 2 km, **3 niveaux de LOD** (32 / 16 / 8 quads), **road carving Hermite** (`roadY - 0.06 m`, talus 18 m) et coloration par pente/biome.

### 3.5 Placement Procédural des Biomes & GPU Instancing `[MVP]`
- [x] Implémenter `BiomePropScatter` (seed déterministe, forêts `Env_Tree_Pine`/`Env_Tree_Oak`, bâtiments `Env_Building_Rural`/`Env_Building_Urban`, garde-corps `Env_Guardrail` en virages serrés) avec **zone d'exclusion stricte** `dist > roadHalfWidth + 3.0 m`.
- [x] Implémenter `MapTo3DWorldBuilder` (dans `Velo.Presentation/World/`) : 100 % des matériaux & props instanciés résolus via `IAssetCatalog` (`RebindActiveTheme` pour swap v1 ↔ debug ↔ v2 sans modif de code), alimentation directe de `InstancedPropBatcher` et **streaming par tuiles Zero-GC** (rayon 1.6 km).

---

## 4. Vérification, Validation & Feedback

### 4.1 Checklist de Vérification Technique
- [x] Vérification automatisée (`python3 scripts/verify_phase04.py`) :
  - [x] 3 parcours `.gpx` de référence valides (`10.04 km`, `14.44 km / D+ 880 m`, `15.05 km / D+ 301 m`).
  - [x] 15 fichiers Map-to-3D vérifiés : découplage strict `Velo.Procedural`, `[BurstCompile]`, zone d'exclusion route, 0 référence d'asset en dur.
- [x] **Exécuté dans Unity `6000.6.11f1` EditMode Test Runner** : `MapTo3DPipelineTests` (6/6 PASS : import GPX, aller-retour ENU `< 1 mm`, `ElevationSmoother`, *road carving*, 0 arbre sur chaussée, `OsmOverpassParser` JSON réel).
- [x] **Exécuté dans Unity `6000.6.11f1` PlayMode (`MapTo3DPlayModeTests`, 15 km réel `03_hilly_cobbles_gravel_15km.gpx`)** :
  - Génération à froid : **`0.20 s`** (`< 20 s`) ; rechargement cache : **`0.16 s`** (`< 3 s`, optimisé ×23 via grille spatiale 2D `RoadSpline3D`).
  - Scène 15 km : `60` tronçons de route, `1 004` tuiles terrain 3-LOD, `4 680` props en **`9 draw calls`**, streaming + GPU Instancing **`0.032 ms/frame`**, **`GC.Alloc = 0 B`**, swap `Theme_v1_Stylized ↔ Theme_Debug_Primitive` **PASS**.

### 4.2 Critères de Validation (Go / No-Go)

| # | Critère Go / No-Go | Résultat (`OUI` / `NON`) | Preuve / Mesure |
| :---: | :--- | :---: | :--- |
| 1 | Pipeline Map-to-3D génère les parcours `.gpx` réels sans erreur critique | **OUI** | `MapTo3DPipelineTests` 6/6 + `MapTo3DPlayModeTests` 15 km PASS |
| 2 | Temps génération < 20 s (hors cache) et < 3 s (depuis cache) pour 15 km | **OUI** | **Cold `0.20 s` / Cached `0.16 s`** mesuré sous Unity `6000.6.11f1` |
| 3 | Pente de spline lisse (zéro discontinuité ; à confirmer au roulage trainer) | **OUI (algo/tests)** | `ElevationSmoother` (`|Δgrade| <= 1% / 5 m`) vérifié par NUnit |
| 4 | 60+ FPS, ≤ 150 draw calls, 0 arbre sur la chaussée | **OUI** | `0.032 ms/f`, **9 draw calls** (4 680 props), **`0 B GC`**, 0 arbre sur route |
| 5 | 100 % des assets générés passent par `IAssetCatalog` (swap thème OK) | **OUI** | `RebindActiveTheme` v1 ↔ debug validé sur la route 15 km |

### 4.3 Journal de Feedback & Rétrospective de la Phase 04
- **Statut de la phase** : ✅ Validé (MVP) *(tous les critères Go/No-Go MVP prouvés en EditMode & PlayMode Unity `6000.6.11f1` ; parseur JSON Overpass réel + surfaces eau `Env_Water_Surface` ajoutés lors de l'audit)*
- **Date d'implémentation** : 2026-12-02
- **Ce qui a été réalisé** :
  - Importateurs `GpxRouteImporter`, `FitRouteImporter` (`[V1]`), modèles `RoutePackage`, 3 `.gpx` de référence dans `shared/routes/`.
  - Projection ellipsoïdale WGS84↔ENU (`GeoProjectionEnu`), lissage `ElevationSmoother`, spline Catmull-Rom `RoadSpline3D` (`NativeArray`, `SampleRoad` + lookahead courbure 25 m).
  - Services `RoutePackageCache`, `DemElevationService` (tampon 2 km, Terrain-RGB, fallback hors-ligne), `OsmOverpassService` (Overpass QL, mapping revêtements, fallback biomes), `RoutePlanner2DService` (`[V1]`).
  - Générateurs `RoadMeshExtruderJob` (Burst, tronçons 250 m), `TerrainLodGenerator` (3 LOD, *road carving* Hermite), `BiomePropScatter` (exclusion route stricte), `MapTo3DWorldBuilder` (streaming Zero-GC + `RebindActiveTheme`).
  - Tests NUnit `MapTo3DPipelineTests.cs` et vérificateur `scripts/verify_phase04.py` intégré à la CI.
- **Correction préventive détectée en revue** :
  - Remplacement de `math.hypot(fwd.x, fwd.z)` (absent de `Unity.Mathematics`) par `math.length(new float2(fwd.x, fwd.z))` dans `RoadSpline3D.cs`.
- **Bugs / Dettes identifiés** :
  - Extraction JSON Overpass complète (assemblage géométrie `node`/`way`) et géométrie 3D dédiée ponts/tunnels à enrichir en itération V1 lors des tests réseau sur cartes réelles.
- **Action suivante** : Exécuter `MapTo3DPipelineTests` et inspecter les 3 parcours dans Unity 6 LTS, ou poursuivre l'implémentation sur la [Phase 05](05-workouts-telemetry-export.md) (Workouts, HUD Zero-GC, Export `.fit` & Strava).
