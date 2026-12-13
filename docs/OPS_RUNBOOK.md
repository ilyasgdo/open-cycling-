# VELO — Runbook d'Exploitation Serveur Multijoueur Rust (`velo-server`)

## 1. Démarrage local (Release)

```bash
cd server-rust
VELO_UDP_BIND=0.0.0.0:7777 \
VELO_TCP_BIND=0.0.0.0:7778 \
VELO_METRICS_BIND=0.0.0.0:9090 \
VELO_ROUTE_ID=1 \
RUST_LOG=info \
cargo run --release --bin velo-server
```

## 2. Déploiement Production Docker

```bash
docker build -f server-rust/Dockerfile -t velo-server:latest .
docker run -d --name velo-server \
  -p 7777:7777/udp \
  -p 7778:7778/tcp \
  -p 9090:9090/tcp \
  -e VELO_ROUTE_ID=1 \
  -e RUST_LOG=info \
  --restart unless-stopped \
  velo-server:latest
```

## 3. Observabilité & Métriques Prometheus (`/metrics`)

Interroger `http://<host>:9090/metrics` :
- `velo_connected_riders` : nombre de cyclistes (humains + bots) actifs
- `velo_tick_duration_p50_ms` / `velo_tick_duration_p99_ms` : durée des ticks autoritaires 5 Hz (alerter si `p99 > 80 ms`)
- `velo_packets_rejected_total` : paquets rejetés (protocole invalide, rate-limit ou anti-triche)
- `velo_bandwidth_down_bytes_total` / `velo_bandwidth_up_bytes_total` : débit cumulé

## 4. Tests de Charge (`velo-loadgen`)

```bash
cd server-rust
cargo build --release --bin velo-loadgen
./target/release/velo-loadgen --mode engine --riders 5000 --aoi 100 --ticks 50
./target/release/velo-loadgen --mode network --riders 100 --aoi 60 --ticks 10
```

## 5. Résilience & Anti-Triche
- Aucun `unwrap()`, `expect()`, `panic!` ni bloc `unsafe` en code production (enforced par `[workspace.lints]` + Clippy `-D warnings`).
- Les pics BLE aberrants (> 2 200 W ou > 25 W/kg) et téléportations sont clampés/rejetés sans impacter les autres clients ; les profils CP/$W'$ anormaux sont marqués `RIDER_FLAG_SOFT_FLAGGED`.
