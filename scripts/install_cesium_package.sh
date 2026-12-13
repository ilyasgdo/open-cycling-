#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MANIFEST="$ROOT_DIR/client-unity/Packages/manifest.json"
TARBALL_ARG="${1:-}"

if [[ -n "$TARBALL_ARG" ]]; then
  if [[ ! -f "$TARBALL_ARG" ]]; then
    echo "[ERR] Fichier tarball introuvable : $TARBALL_ARG"
    exit 1
  fi
  ABS_TGZ="$(cd "$(dirname "$TARBALL_ARG")" && pwd)/$(basename "$TARBALL_ARG")"
  echo ">>> Installation de Cesium for Unity depuis le tarball local : $ABS_TGZ"
  python3 - "$MANIFEST" "file:$ABS_TGZ" <<'PY'
import json, sys
p, val = sys.argv[1], sys.argv[2]
d = json.load(open(p, "r", encoding="utf-8"))
d.setdefault("dependencies", {})["com.cesium.unity"] = val
d["dependencies"]["com.unity.splines"] = "2.9.2"
json.dump(d, open(p, "w", encoding="utf-8"), indent=2)
print("[OK] manifest.json mis à jour avec com.cesium.unity + com.unity.splines")
PY
else
  echo ">>> Activation de com.cesium.unity (1.27.0) + com.unity.splines (2.8.1) via le registre officiel Cesium..."
  python3 - "$MANIFEST" <<'PY'
import json, sys
p = sys.argv[1]
d = json.load(open(p, "r", encoding="utf-8"))
d.setdefault("dependencies", {})["com.cesium.unity"] = "1.27.0"
d["dependencies"]["com.unity.splines"] = "2.9.2"
json.dump(d, open(p, "w", encoding="utf-8"), indent=2)
print("[OK] manifest.json mis à jour (ouvre Unity ou lance scripts/build_release.sh pour télécharger et activer automatiquement Velo.CesiumBridge !)")
PY
fi
