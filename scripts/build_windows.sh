#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="${ROOT_DIR}/dist"
mkdir -p "${DIST_DIR}"

if [[ ! -d "/Applications/Unity/Hub/Editor/6000.6.11f1/PlaybackEngines/WindowsStandaloneSupport" ]]; then
  echo "Erreur : WindowsStandaloneSupport n'est pas encore installé."
  echo "Lance : unity install-modules --editor-version 6000.6.11f1 -m windows-mono -y --accept-eula"
  exit 1
fi

export HOME="${HOME:-/Users/ilyas}"
export XDG_CACHE_HOME="${HOME}/Library/Caches"
export STEVEDORE_CACHE_FOLDER="${HOME}/Library/Caches/com.unity3d.stevedore"

echo "=== Building Distributable Windows x64 App (dist/VELO-Windows-x64/VELO.exe) ==="
/Users/ilyas/.unity/bin/unity run "${ROOT_DIR}/client-unity" \
  --no-tail --non-interactive --timeout 420 --log-file /tmp/velo_windows_build.log \
  -- -executeMethod Velo.Editor.VeloMacOsAppBuilder.BuildWindows64App -nographics

WIN_DIR="${DIST_DIR}/VELO-Windows-x64"
cp -f "${ROOT_DIR}/docs/COMMENT_LANCER_ET_PARTAGER.md" "${WIN_DIR}/COMMENT_LANCER.md"
cp -f "${ROOT_DIR}/docs/HEBERGER_SERVEUR.md" "${WIN_DIR}/HEBERGER_SERVEUR.md"
rm -f "${DIST_DIR}/VELO-Windows-x64.zip"
(cd "${DIST_DIR}" && zip -qr "VELO-Windows-x64.zip" "VELO-Windows-x64")
ls -lh "${DIST_DIR}/VELO-Windows-x64.zip"
echo "=== Windows x64 build ready: ${DIST_DIR}/VELO-Windows-x64.zip ==="
