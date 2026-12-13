#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export PATH="${HOME}/.cargo/bin:${HOME}/.unity/bin:${PATH}"
export HOME="${HOME:-/Users/ilyas}"
export XDG_CACHE_HOME="${HOME}/Library/Caches"
export STEVEDORE_CACHE_FOLDER="${HOME}/Library/Caches/com.unity3d.stevedore"

RUN_TESTS=0
SERVER_ONLY=0
LAUNCH_MODE="auto" # auto (VELO.app if built else Unity), app, unity, both
ROUTE_ID="${VELO_ROUTE_ID:-3}"

for arg in "$@"; do
  case "$arg" in
    --test) RUN_TESTS=1 ;;
    --server-only) SERVER_ONLY=1 ;;
    --app) LAUNCH_MODE="app" ;;
    --unity) LAUNCH_MODE="unity" ;;
    --both) LAUNCH_MODE="both" ;;
    --route=*) ROUTE_ID="${arg#--route=}" ;;
    -h|--help)
      echo "Usage: ./start_velo.sh [options]"
      echo "  (par défaut)    Démarre le serveur Rust + lance l'app macOS dist/VELO.app (ou Unity)"
      echo "  --unity         Démarre le serveur Rust + ouvre Unity Editor"
      echo "  --both          Démarre le serveur Rust + lance VELO.app ET Unity Editor (test multi 2 clients !)"
      echo "  --server-only   Démarre uniquement le serveur multijoueur Rust"
      echo "  --test          Exécute les vérifications statiques + tests Rust avant lancement"
      echo "  --route=<1|2|3> Choisit le parcours serveur (1=Plat 10km, 2=Col 12km, 3=Vallonné 15km)"
      exit 0
      ;;
  esac
done

SERVER_PID=""
SERVER_LOG="/tmp/velo-server.log"

cleanup() {
  echo ""
  echo ">>> Arrêt de VELO..."
  if [[ -n "${SERVER_PID}" ]] && kill -0 "${SERVER_PID}" 2>/dev/null; then
    kill "${SERVER_PID}" 2>/dev/null || true
    wait "${SERVER_PID}" 2>/dev/null || true
    echo "    Serveur Rust arrêté proprement."
  fi
}
trap cleanup INT TERM EXIT

LAN_IP=""
if [[ "$(uname -s)" == "Darwin" ]]; then
  LAN_IP="$(ipconfig getifaddr en0 2>/dev/null || ipconfig getifaddr en1 2>/dev/null || echo "")"
fi

echo "================================================================="
echo "  VELO — Lanceur Complet (Serveur Rust + App macOS / Unity)"
echo "================================================================="

# 1. Optionnel : tests rapides avant lancement
if [[ "${RUN_TESTS}" == "1" ]]; then
  echo "[1/4] Vérification statique (Phases 01–08) & tests Rust..."
  for i in 01 02 03 04 05 06 07 08; do
    python3 "${ROOT_DIR}/scripts/verify_phase${i}.py" >/dev/null
  done
  (cd "${ROOT_DIR}/server-rust" && cargo test --workspace --quiet)
  echo "      OK : tous les tests sont verts."
fi

# 2. Plugin natif macOS CoreBluetooth (Geoid VE200)
if [[ "$(uname -s)" == "Darwin" ]]; then
  BUNDLE_BIN="${ROOT_DIR}/client-unity/Assets/Plugins/macOS/VeloBleMacOS.bundle/Contents/MacOS/VeloBleMacOS"
  if [[ ! -f "${BUNDLE_BIN}" ]]; then
    echo "[2/4] Compilation du plugin Bluetooth macOS (Geoid VE200)..."
    bash "${ROOT_DIR}/scripts/build_macos_ble.sh"
  else
    echo "[2/4] Plugin Bluetooth macOS prêt (VeloBleMacOS.bundle)."
  fi
fi

# 3. Build & démarrage du serveur multijoueur Rust (avec 6 RoboPacers permanents)
SERVER_BIN="${ROOT_DIR}/server-rust/target/release/velo-server"
if [[ ! -x "${SERVER_BIN}" ]]; then
  echo "[3/4] Compilation du serveur Rust en mode release..."
  (cd "${ROOT_DIR}/server-rust" && cargo build --release --bin velo-server)
fi

if lsof -iTCP:7778 -sTCP:LISTEN >/dev/null 2>&1; then
  echo "[3/4] Serveur Rust déjà actif sur les ports 7777 (UDP) / 7778 (TCP) / 9090 (Metrics)."
else
  echo "[3/4] Démarrage du serveur multijoueur Rust (route_id=${ROUTE_ID}, 6 RoboPacers)..."
  VELO_UDP_BIND="0.0.0.0:7777" \
  VELO_TCP_BIND="0.0.0.0:7778" \
  VELO_METRICS_BIND="0.0.0.0:9090" \
  VELO_ROUTE_ID="${ROUTE_ID}" \
  RUST_LOG="info" \
  "${SERVER_BIN}" > "${SERVER_LOG}" 2>&1 &
  SERVER_PID=$!

  for _ in $(seq 1 25); do
    if curl -fsS http://127.0.0.1:9090/metrics >/dev/null 2>&1; then
      break
    fi
    sleep 0.2
  done
  echo "      Serveur Rust en ligne (PID ${SERVER_PID}) — logs : ${SERVER_LOG}"
fi

# 4. Lancement de l'application macOS VELO.app et/ou de Unity Editor
APP_PATH="${ROOT_DIR}/dist/VELO.app"
if [[ "${SERVER_ONLY}" == "0" ]]; then
  if [[ "${LAUNCH_MODE}" == "auto" ]]; then
    if [[ -d "${APP_PATH}" ]]; then
      LAUNCH_MODE="app"
    else
      LAUNCH_MODE="unity"
    fi
  fi

  if [[ "${LAUNCH_MODE}" == "app" || "${LAUNCH_MODE}" == "both" ]]; then
    if [[ -d "${APP_PATH}" ]]; then
      echo "[4/4] Lancement de l'application macOS autonome : dist/VELO.app"
      open "${APP_PATH}"
    else
      echo "[4/4] dist/VELO.app introuvable — lance d'abord BUILD_UNITY_PLAYER=1 ./scripts/build_release.sh"
    fi
  fi

  if [[ "${LAUNCH_MODE}" == "unity" || "${LAUNCH_MODE}" == "both" ]]; then
    if pgrep -f "Unity.app/Contents/MacOS/Unity.*client-unity" >/dev/null 2>&1; then
      echo "[4/4] Unity Editor est déjà ouvert sur client-unity."
    else
      echo "[4/4] Ouverture de Unity Editor sur client-unity..."
      unity open "${ROOT_DIR}/client-unity" >/dev/null 2>&1 || true
    fi
  fi
fi

echo ""
echo "================================================================="
echo "  VELO est prêt !"
echo "  - Serveur local      : 127.0.0.1 (TCP 7778 / UDP 7777)"
if [[ -n "${LAN_IP}" ]]; then
echo "  - IP Wi-Fi / LAN     : ${LAN_IP} (à donner à tes amis sur le même Wi-Fi)"
fi
echo "  - Métriques live     : http://127.0.0.1:9090/metrics"
echo "  - App macOS autonome : ${APP_PATH}"
echo ""
echo "  Comment rejoindre la partie dans le jeu :"
echo "    1. Ouvre l'onglet MULTIJOUEUR (ou touche [M])"
echo "    2. Laisse 127.0.0.1 (ou tape l'IP de l'hôte) et clique sur REJOINDRE LA PARTIE ▶"
echo ""
echo "  Raccourcis clavier en jeu :"
echo "    [B]     Appairage Bluetooth (Geoid VE200 / Simulateur)"
echo "    [M]     Multijoueur (Rejoindre / Quitter une partie)"
echo "    [T]     Swap Thème v1 (Stylisé) <-> Thème v2 (Photoréaliste)"
echo "    [ESC]   Ouvrir / fermer le Menu Zwift"
echo "================================================================="
echo "Appuie sur Ctrl+C ici pour arrêter le serveur Rust."

if [[ -n "${SERVER_PID}" ]]; then
  wait "${SERVER_PID}"
fi
