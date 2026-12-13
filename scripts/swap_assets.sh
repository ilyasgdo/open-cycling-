#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CUSTOM_DIR="$ROOT_DIR/client-unity/Assets/_Project/CustomModels"

mkdir -p \
  "$CUSTOM_DIR/Trees_Pine" \
  "$CUSTOM_DIR/Trees_Oak" \
  "$CUSTOM_DIR/Buildings_Rural" \
  "$CUSTOM_DIR/Buildings_Urban" \
  "$CUSTOM_DIR/Rocks" \
  "$CUSTOM_DIR/Guardrails" \
  "$CUSTOM_DIR/Spectators" \
  "$CUSTOM_DIR/Bikes" \
  "$CUSTOM_DIR/Cyclist" \
  "$CUSTOM_DIR/Textures"

print_status() {
  echo "====================================================================="
  echo "  VELO — Tableau de bord des Assets 3D & Textures (Swap 1-Clic)"
  echo "  Dossier : $CUSTOM_DIR"
  echo "====================================================================="
  python3 - "$CUSTOM_DIR" <<'PY'
import os, sys

root = sys.argv[1]
categories = [
    ("Trees_Pine",      "Conifères / Sapins",      "3 variantes intégrées VELO (normales sphériques)"),
    ("Trees_Oak",       "Feuillus / Chênes",       "4 variantes intégrées VELO (Chêne/Hêtre/Bouleau/Doré)"),
    ("Buildings_Rural", "Maisons villages (OSM)",  "Façades PBR AAA + toits 2 pans + cheminées"),
    ("Buildings_Urban", "Immeubles villes (OSM)",  "8 styles architecturaux PBR AAA"),
    ("Rocks",           "Rochers / Falaises",      "Rochers alpins"),
    ("Guardrails",      "Glissières / Barrières",  "Glissières PBR"),
    ("Spectators",      "Spectateurs bord route",  "4 supporters Tour de France articulés"),
    ("Bikes",           "Vélo du joueur",          "Vélo route carbone articulé V3"),
    ("Cyclist",         "Cycliste 3D",             "Cycliste animé V3"),
]

model_exts = {".fbx", ".obj", ".dae", ".prefab", ".blend", ".glb", ".gltf"}
tex_exts = {".png", ".jpg", ".jpeg", ".tga", ".webp"}

for folder, label, fallback in categories:
    p = os.path.join(root, folder)
    found = []
    if os.path.isdir(p):
        for dp, _, files in os.walk(p):
            for f in sorted(files):
                if os.path.splitext(f)[1].lower() in model_exts:
                    found.append(f)
    if found:
        status = f"PERSO ({len(found)} modèle(s): {', '.join(found[:3])}{'...' if len(found)>3 else ''})"
    else:
        status = f"INTÉGRÉ ({fallback})"
    print(f"  [{folder:15s}] {label:24s} -> {status}")

tex_dir = os.path.join(root, "Textures")
tex_files = [f for f in sorted(os.listdir(tex_dir)) if os.path.splitext(f)[1].lower() in tex_exts] if os.path.isdir(tex_dir) else []
if tex_files:
    print(f"  [{'Textures':15s}] {'Overrides textures PBR':24s} -> PERSO ({', '.join(tex_files[:5])})")
else:
    print(f"  [{'Textures':15s}] {'Overrides textures PBR':24s} -> INTÉGRÉ (Poly Haven CC0 1K/2K)")
PY
  echo "====================================================================="
  echo "  Commandes :"
  echo "    bash scripts/swap_assets.sh --open    -> Ouvrir CustomModels/ dans Finder"
  echo "    bash scripts/swap_assets.sh --status  -> Voir quels assets sont actifs"
  echo "    bash scripts/swap_assets.sh           -> Importer vos modèles/textures dans Unity"
  echo "    bash scripts/swap_assets.sh --build   -> Importer + recompiler macOS & Windows"
  echo "====================================================================="
}

MODE="${1:-import}"

if [[ "$MODE" == "--status" ]]; then
  print_status
  exit 0
fi

if [[ "$MODE" == "--open" ]]; then
  print_status
  open "$CUSTOM_DIR"
  exit 0
fi

print_status
echo ""
echo ">>> Import automatique dans Unity (conversion URP PBR + GPU Instancing + recalage)..."
bash "$ROOT_DIR/scripts/import_custom_assets.sh"

if [[ "$MODE" == "--build" ]]; then
  echo ""
  echo ">>> Reconstruction complète des applications macOS (.dmg) & Windows (.zip)..."
  bash "$ROOT_DIR/scripts/build_release.sh"
fi
