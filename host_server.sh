#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROUTE_ID="${VELO_ROUTE_ID:-3}"
TCP_PORT="${VELO_TCP_PORT:-7778}"
UDP_PORT="${VELO_UDP_PORT:-7777}"
METRICS_PORT="${VELO_METRICS_PORT:-9090}"

for arg in "$@"; do
  case "$arg" in
    --route=*) ROUTE_ID="${arg#--route=}" ;;
    --tcp=*)   TCP_PORT="${arg#--tcp=}" ;;
    --udp=*)   UDP_PORT="${arg#--udp=}" ;;
  esac
done

# Find compiled velo-server binary
SERVER_BIN=""
if [[ -x "${ROOT_DIR}/velo-server" ]]; then
  SERVER_BIN="${ROOT_DIR}/velo-server"
elif [[ -x "${ROOT_DIR}/dist/velo-server" ]]; then
  SERVER_BIN="${ROOT_DIR}/dist/velo-server"
elif [[ -x "${ROOT_DIR}/server-rust/target/release/velo-server" ]]; then
  SERVER_BIN="${ROOT_DIR}/server-rust/target/release/velo-server"
else
  echo "Compilation du serveur Rust (première exécution)..."
  export PATH="${HOME}/.cargo/bin:${PATH}"
  (cd "${ROOT_DIR}/server-rust" && cargo build --release --bin velo-server)
  SERVER_BIN="${ROOT_DIR}/server-rust/target/release/velo-server"
fi

# Detect local LAN IP & public Internet IP
LAN_IP="$(ipconfig getifaddr en0 2>/dev/null || ipconfig getifaddr en1 2>/dev/null || hostname -I 2>/dev/null | awk '{print $1}' || echo '127.0.0.1')"
PUBLIC_IP="$(curl -s --max-time 2 https://api.ipify.org 2>/dev/null || echo 'Indisponible (hors-ligne)')"

clear 2>/dev/null || true
echo "=================================================================="
echo "  VELO — HÉBERGEMENT SERVEUR MULTIJOUEUR (5 000+ joueurs + 6 Bots)"
echo "=================================================================="
echo "  Parcours actif  : Route #${ROUTE_ID} (1=Flat 10km, 2=Alpine 12km, 3=Hilly 15km)"
echo "  Ports ouverts   : TCP ${TCP_PORT} (Handshake)  |  UDP ${UDP_PORT} (Temps réel)"
echo "  Métriques HTTP  : http://127.0.0.1:${METRICS_PORT}/metrics"
echo "------------------------------------------------------------------"
echo "  COMMENT REJOINDRE TON SERVEUR DANS VELO (onglet MULTIJOUEUR) :"
echo "  • Sur CE Mac / PC       : IP = 127.0.0.1"
echo "  • Amis sur ton Wi-Fi    : IP = ${LAN_IP}"
echo "  • Amis via Internet     : IP = ${PUBLIC_IP}"
echo "    (Ouvre les ports TCP ${TCP_PORT} + UDP ${UDP_PORT} sur ta Box,"
echo "     OU utilise Tailscale gratuit sans toucher à ta Box !)"
echo "=================================================================="
echo "  Appuie sur Ctrl+C pour arrêter le serveur proprement."
echo ""

exec env \
  VELO_UDP_BIND="0.0.0.0:${UDP_PORT}" \
  VELO_TCP_BIND="0.0.0.0:${TCP_PORT}" \
  VELO_METRICS_BIND="0.0.0.0:${METRICS_PORT}" \
  VELO_ROUTE_ID="${ROUTE_ID}" \
  RUST_LOG="info" \
  "${SERVER_BIN}"
