# VELO — Guide Rapide de Swap d'Assets 3D & Textures (1-Clic)

Vous pouvez remplacer **n'importe quel élément du jeu** (jusqu'à **16 variantes par catégorie**, GPU-instanciées à 0 B GC Alloc) simplement en glissant vos fichiers `.fbx`, `.obj`, `.dae`, `.prefab` ou textures dans les dossiers ci-dessous.

## 1. Dossiers Modèles 3D (`CustomModels/`)

| Dossier | Ce que ça remplace | Déjà fourni par défaut dans VELO |
| :--- | :--- | :--- |
| `Trees_Pine/` | Conifères / sapins (forêts de montagne) | **3 espèces intégrées** (Épicéa, Pin sylvestre, Jeune sapin — normales sphériques) |
| `Trees_Oak/` | Feuillus / haies / parcs / berges | **4 espèces intégrées** (Chêne, Hêtre, Bouleau argenté, Chêne doré — normales sphériques) |
| `Buildings_Rural/` | **Maisons individuelles OSM** (position, angle & taille exacts en mode Hybride !) | Façades PBR AAA + toits 2 pans + débords + cheminées + volets |
| `Buildings_Urban/` | Immeubles urbains (secours hors-ligne) | 8 styles architecturaux PBR AAA (Immeuble, Commerce, Industriel, Église, Civique, Ferme, Garage) |
| `Rocks/` | Rochers / falaises | **3 vrais rochers CC0 Poly Haven déjà importés** |
| `Guardrails/` | Glissières de sécurité | **1 vraie barrière CC0 Poly Haven déjà importée** |
| `Spectators/` | Supporters en bord de route | **4 supporters Tour de France colorés et articulés** |
| `Bikes/` | Votre vélo 3D (orienté vers `+Z`) | Vélo de route carbone articulé V3 |
| `Cyclist/` | Votre cycliste 3D | Cycliste animé V3 |

## 2. Dossier Textures (`CustomModels/Textures/`)

Glissez simplement une image `.jpg` ou `.png` nommée avec l'un de ces préfixes pour remplacer la texture correspondante :
- `asphalt.jpg` (route asphalte)
- `cobbles.jpg` (pavés)
- `gravel.jpg` (gravier / chemins / ballast)
- `grass.jpg`, `rock.jpg`, `snow.jpg` (sol terrain triplanaire)
- `facade.jpg`, `roof.jpg` (grain mur & tuiles des bâtiments OSM)
- `sky.jpg` (ciel panoramique HDRI 360°)

## 3. Appliquer vos changements en 1 commande

```bash
# Voir le tableau de bord de tous vos slots actifs
bash scripts/swap_assets.sh --status

# Ouvrir ce dossier dans Finder
bash scripts/swap_assets.sh --open

# Importer tous vos nouveaux modèles & textures dans Unity
bash scripts/swap_assets.sh

# Importer ET recompiler les apps finales macOS (.dmg) + Windows (.zip)
bash scripts/swap_assets.sh --build
```

> **Conseil performance (60–120 FPS)** : choisissez des modèles **game-ready / low-mid poly** (< 15 000 triangles par maison/arbre, textures 1K–2K). Évitez les scans cinéma > 30 Mo par arbre.
