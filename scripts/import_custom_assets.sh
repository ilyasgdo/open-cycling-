#!/usr/bin/env bash
set -euo pipefail

# Remplace automatiquement les assets 3D de VELO à partir des modèles déposés dans
# client-unity/Assets/_Project/CustomModels/<Categorie>/
# Usage:
#   bash scripts/import_custom_assets.sh          # Met à jour Theme_v2_Photoreal dans Unity
#   bash scripts/import_custom_assets.sh --build  # Met à jour + recompile macOS (.dmg) & Windows (.zip)

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export HOME="${HOME:-/Users/ilyas}"
export XDG_CACHE_HOME="${HOME}/Library/Caches"
export STEVEDORE_CACHE_FOLDER="${HOME}/Library/Caches/com.unity3d.stevedore"

echo "=== 1. Importation & conversion URP PBR des modèles 3D CustomModels/ ==="
/Users/ilyas/.unity/bin/unity run "${ROOT_DIR}/client-unity" \
  --no-tail --non-interactive --timeout 240 --log-file /tmp/velo_custom_import.log \
  -- -executeMethod Velo.Editor.VeloCustomAssetReplacer.ReplaceAllFromCustomModels -nographics

grep -E "\[VELO CustomModels\]" /tmp/velo_custom_import.log || true

if [[ "${1:-}" == "--build" ]]; then
  echo "=== 2. Recompilation complète macOS (.dmg), Windows (.zip) et Serveur ==="
  bash "${ROOT_DIR}/scripts/build_release.sh"
else
  echo ""
  echo "✅ Modèles 3D remplacés dans Theme_v2_Photoreal !"
  echo "   Pour recompiler les apps finales macOS + Windows avec tes nouveaux modèles :"
  echo "   bash scripts/import_custom_assets.sh --build"
fi
