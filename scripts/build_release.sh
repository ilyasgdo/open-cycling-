#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="${ROOT_DIR}/dist"
mkdir -p "${DIST_DIR}"

echo "=== 1. Syncing shared routes/workouts/catalogs into StreamingAssets ==="
mkdir -p "${ROOT_DIR}/client-unity/Assets/StreamingAssets/shared/routes" \
         "${ROOT_DIR}/client-unity/Assets/StreamingAssets/shared/workouts"
cp -f "${ROOT_DIR}"/shared/routes/*.gpx "${ROOT_DIR}/client-unity/Assets/StreamingAssets/shared/routes/"
cp -f "${ROOT_DIR}"/shared/workouts/*.zwo "${ROOT_DIR}/client-unity/Assets/StreamingAssets/shared/workouts/"
cp -f "${ROOT_DIR}"/shared/*.json "${ROOT_DIR}/client-unity/Assets/StreamingAssets/shared/"

echo "=== 2. Building macOS Native BLE Plugin (VeloBleMacOS.bundle) ==="
if [[ "$(uname -s)" == "Darwin" ]]; then
  bash "${ROOT_DIR}/scripts/build_macos_ble.sh"
fi

echo "=== 3. Building Rust Release Binaries (velo-server & velo-loadgen) ==="
export PATH="${HOME}/.cargo/bin:${PATH}"
(
  cd "${ROOT_DIR}/server-rust"
  cargo fmt --all -- --check
  cargo clippy --workspace --all-targets -- -D warnings
  cargo test --workspace
  cargo build --release --bin velo-server --bin velo-loadgen
  cp target/release/velo-server "${DIST_DIR}/velo-server"
  cp target/release/velo-loadgen "${DIST_DIR}/velo-loadgen"
)

echo "=== 4. Running Static Architectural Guardrails (Phases 01–08) ==="
for i in 01 02 03 04 05 06 07 08; do
  python3 "${ROOT_DIR}/scripts/verify_phase${i}.py"
done

echo "=== 5. Updating V3 Photoreal Landscape Assets & Building macOS/Windows Apps ==="
if [[ "${BUILD_UNITY_PLAYER:-1}" == "1" ]]; then
  export HOME="${HOME:-/Users/ilyas}"
  export XDG_CACHE_HOME="${HOME}/Library/Caches"
  export STEVEDORE_CACHE_FOLDER="${HOME}/Library/Caches/com.unity3d.stevedore"

  /Users/ilyas/.unity/bin/unity run "${ROOT_DIR}/client-unity" \
    --no-tail --non-interactive --timeout 240 --log-file /tmp/velo_theme_rebuild.log \
    -- -executeMethod Velo.Editor.VeloPhase08SetupMenu.RunBatchSetup -nographics

  /Users/ilyas/.unity/bin/unity run "${ROOT_DIR}/client-unity" \
    --no-tail --non-interactive --timeout 360 --log-file /tmp/velo_macos_build.log \
    -- -executeMethod Velo.Editor.VeloMacOsAppBuilder.BuildMacOsApp -nographics

  APP="${DIST_DIR}/VELO.app"
  PLIST="${APP}/Contents/Info.plist"
  mkdir -p "${APP}/Contents/PlugIns"
  if [[ ! -d "${APP}/Contents/PlugIns/VeloBleMacOS.bundle" ]]; then
    cp -R "${ROOT_DIR}/client-unity/Assets/Plugins/macOS/VeloBleMacOS.bundle" "${APP}/Contents/PlugIns/"
  fi
  /usr/libexec/PlistBuddy -c "Delete :NSBluetoothAlwaysUsageDescription" "${PLIST}" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :NSBluetoothAlwaysUsageDescription string 'VELO utilise Bluetooth pour connecter ton home-trainer (Geoid VE200), capteur de puissance et ceinture cardio.'" "${PLIST}"
  /usr/libexec/PlistBuddy -c "Delete :NSBluetoothPeripheralUsageDescription" "${PLIST}" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :NSBluetoothPeripheralUsageDescription string 'VELO utilise Bluetooth pour communiquer avec les capteurs cyclistes FTMS/CPS/HRS/CSC.'" "${PLIST}"
  /usr/libexec/PlistBuddy -c "Delete :NSLocalNetworkUsageDescription" "${PLIST}" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :NSLocalNetworkUsageDescription string 'VELO utilise le réseau Wi-Fi local pour le multijoueur LAN et la télécommande smartphone Companion.'" "${PLIST}"

  echo "=== 6. Embedding High-Res macOS App Icon (VELO.icns) & Signing ==="
  python3 "${ROOT_DIR}/scripts/generate_macos_icon.py"
  cp -f "${ROOT_DIR}/scripts/assets/VELO.icns" "${APP}/Contents/Resources/VELO.icns"
  /usr/libexec/PlistBuddy -c "Delete :CFBundleIconFile" "${PLIST}" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :CFBundleIconFile string 'VELO.icns'" "${PLIST}"
  codesign --force --deep --sign - "${APP}"

  echo "=== 7. Packaging macOS Drag-and-Drop Installer (dist/VELO-Installer.dmg) ==="
  DMG_STAGE="/tmp/velo_dmg_stage"
  DMG_OUT="${DIST_DIR}/VELO-Installer.dmg"
  rm -rf "${DMG_STAGE}" "${DMG_OUT}"
  mkdir -p "${DMG_STAGE}"
  cp -R "${APP}" "${DMG_STAGE}/VELO.app"
  ln -s /Applications "${DMG_STAGE}/Applications"
  cp -f "${ROOT_DIR}/docs/COMMENT_LANCER_ET_PARTAGER.md" "${DMG_STAGE}/COMMENT_LANCER.md"
  cp -f "${ROOT_DIR}/docs/HEBERGER_SERVEUR.md" "${DMG_STAGE}/HEBERGER_SERVEUR.md"
  hdiutil create -volname "VELO Cycling Simulator" -srcfolder "${DMG_STAGE}" -ov -format UDZO "${DMG_OUT}" >/dev/null
  rm -rf "${DMG_STAGE}"
  ls -lh "${DMG_OUT}"

  if [[ -d "/Applications/Unity/Hub/Editor/6000.6.11f1/PlaybackEngines/WindowsStandaloneSupport" ]]; then
    echo "=== 8. Building Distributable Windows x64 App (dist/VELO-Windows-x64.zip) ==="
    /Users/ilyas/.unity/bin/unity run "${ROOT_DIR}/client-unity" \
      --no-tail --non-interactive --timeout 420 --log-file /tmp/velo_windows_build.log \
      -- -executeMethod Velo.Editor.VeloMacOsAppBuilder.BuildWindows64App -nographics

    WIN_DIR="${DIST_DIR}/VELO-Windows-x64"
    rm -rf "${WIN_DIR}/VELO_BackUpThisFolder_ButDontShipItWithYourGame"
    cp -f "${ROOT_DIR}/docs/COMMENT_LANCER_ET_PARTAGER.md" "${WIN_DIR}/COMMENT_LANCER.md"
    cp -f "${ROOT_DIR}/docs/HEBERGER_SERVEUR.md" "${WIN_DIR}/HEBERGER_SERVEUR.md"
    rm -f "${DIST_DIR}/VELO-Windows-x64.zip"
    (cd "${DIST_DIR}" && zip -qr "VELO-Windows-x64.zip" "VELO-Windows-x64")
    ls -lh "${DIST_DIR}/VELO-Windows-x64.zip"
  else
    echo "[INFO] WindowsStandaloneSupport not installed yet — skipping Windows x64 player build."
  fi
fi

echo "=== 9. Packaging Turnkey Self-Hosted Multiplayer Server Kit (dist/VELO-Server-SelfHost.zip) ==="
SRV_STAGE="${DIST_DIR}/VELO-Server-SelfHost"
rm -rf "${SRV_STAGE}" "${DIST_DIR}/VELO-Server-SelfHost.zip"
mkdir -p "${SRV_STAGE}"
cp -f "${DIST_DIR}/velo-server" "${SRV_STAGE}/velo-server"
cp -f "${ROOT_DIR}/host_server.sh" "${SRV_STAGE}/host_server.sh"
cp -f "${ROOT_DIR}/host_server.command" "${SRV_STAGE}/host_server.command"
cp -f "${ROOT_DIR}/docs/HEBERGER_SERVEUR.md" "${SRV_STAGE}/HEBERGER_SERVEUR.md"
mkdir -p "${SRV_STAGE}/docker-vps"
cp -f "${ROOT_DIR}/server-rust/Dockerfile" "${SRV_STAGE}/docker-vps/"
cp -f "${ROOT_DIR}/server-rust/docker-compose.yml" "${SRV_STAGE}/docker-vps/"
cp -f "${ROOT_DIR}/server-rust/Cargo.toml" "${ROOT_DIR}/server-rust/Cargo.lock" "${SRV_STAGE}/docker-vps/"
cp -R "${ROOT_DIR}/server-rust/crates" "${SRV_STAGE}/docker-vps/"
(cd "${DIST_DIR}" && zip -qr "VELO-Server-SelfHost.zip" "VELO-Server-SelfHost")
ls -lh "${DIST_DIR}/VELO-Server-SelfHost.zip"

echo "=== Release packaging complete: ${DIST_DIR} ==="
