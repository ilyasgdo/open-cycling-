//! Dual-channel Tokio multiplayer transport:
//! - UDP datagrams for low-latency 5 Hz `ClientInputTick` / `WorldSnapshot` (no HOL blocking)
//! - TCP length-prefixed (`u16 LE`) reliable channel for `ClientHello`/`ServerWelcome`,
//!   `RiderMetadataBatch`, `SegmentEvent`, and `EventStartSync`
//! - HTTP `/metrics` Prometheus endpoint

use std::collections::HashMap;
use std::net::SocketAddr;
use std::sync::Arc;
use std::time::{Duration, Instant};

use anyhow::Result;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream, UdpSocket};
use tokio::sync::{mpsc, Mutex};
use tracing::{info, warn};
use velo_protocol::{
    ClientHello, ClientInputTick, PacketHeader, PacketType, RiderId, RiderMetadataBatch,
    ServerWelcome, PACKET_HEADER_LEN,
};

use crate::world::{AuthoritativeWorld, SERVER_TICK_HZ};

#[derive(Debug, Clone)]
pub struct ServerConfig {
    pub udp_bind: String,
    pub tcp_bind: String,
    pub metrics_bind: String,
    pub route_id: u32,
}

impl Default for ServerConfig {
    fn default() -> Self {
        Self {
            udp_bind: "0.0.0.0:7777".to_owned(),
            tcp_bind: "0.0.0.0:7778".to_owned(),
            metrics_bind: "0.0.0.0:9090".to_owned(),
            route_id: 1,
        }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct BoundAddresses {
    pub udp_addr: SocketAddr,
    pub tcp_addr: SocketAddr,
    pub metrics_addr: SocketAddr,
}

type ReliableSenderMap = Arc<Mutex<HashMap<RiderId, mpsc::Sender<Vec<u8>>>>>;

/// Spawns UDP, TCP reliable, HTTP `/metrics`, and the 5 Hz authoritative world loop.
/// Returns the actual bound local addresses (useful when binding `:0` in tests) and a shutdown trigger.
pub async fn start_server(
    config: ServerConfig,
    world: Arc<Mutex<AuthoritativeWorld>>,
) -> Result<(BoundAddresses, tokio::sync::watch::Sender<bool>)> {
    let udp_socket = Arc::new(UdpSocket::bind(&config.udp_bind).await?);
    let tcp_listener = TcpListener::bind(&config.tcp_bind).await?;
    let metrics_listener = TcpListener::bind(&config.metrics_bind).await?;

    let bound = BoundAddresses {
        udp_addr: udp_socket.local_addr()?,
        tcp_addr: tcp_listener.local_addr()?,
        metrics_addr: metrics_listener.local_addr()?,
    };

    let (shutdown_tx, shutdown_rx) = tokio::sync::watch::channel(false);
    let reliable_clients: ReliableSenderMap = Arc::new(Mutex::new(HashMap::new()));

    // 1. UDP receive task (ClientInputTick)
    {
        let udp_rx_socket = Arc::clone(&udp_socket);
        let world_ref = Arc::clone(&world);
        let mut rx_shutdown = shutdown_rx.clone();
        tokio::spawn(async move {
            let mut buf = [0u8; 2048];
            loop {
                tokio::select! {
                    _ = rx_shutdown.changed() => {
                        if *rx_shutdown.borrow() {
                            break;
                        }
                    }
                    res = udp_rx_socket.recv_from(&mut buf) => {
                        let Ok((len, peer)) = res else {
                            continue;
                        };
                        let packet = &buf[..len];
                        if let Ok(header) = PacketHeader::decode_from(packet) {
                            if header.packet_type == PacketType::ClientInputTick {
                                if let Ok(input) = ClientInputTick::decode_payload(&packet[PACKET_HEADER_LEN..]) {
                                    let mut guard = world_ref.lock().await;
                                    guard.metrics().bandwidth_up_bytes.fetch_add(len as u64, std::sync::atomic::Ordering::Relaxed);
                                    let _ = guard.apply_client_input(header.seq, &input, Some(peer));
                                }
                            }
                        }
                    }
                }
            }
        });
    }

    // 2. TCP reliable channel accept loop (ClientHello/ServerWelcome + Metadata + Events)
    {
        let world_ref = Arc::clone(&world);
        let clients_ref = Arc::clone(&reliable_clients);
        let mut rx_shutdown = shutdown_rx.clone();
        tokio::spawn(async move {
            loop {
                tokio::select! {
                    _ = rx_shutdown.changed() => {
                        if *rx_shutdown.borrow() {
                            break;
                        }
                    }
                    accepted = tcp_listener.accept() => {
                        let Ok((stream, peer)) = accepted else {
                            continue;
                        };
                        let w = Arc::clone(&world_ref);
                        let c = Arc::clone(&clients_ref);
                        tokio::spawn(async move {
                            if let Err(err) = handle_reliable_client(stream, peer, w, c).await {
                                warn!(%peer, error = %err, "reliable client disconnected");
                            }
                        });
                    }
                }
            }
        });
    }

    // 3. Prometheus HTTP `/metrics` listener
    {
        let metrics_ref = {
            let guard = world.lock().await;
            Arc::clone(guard.metrics())
        };
        let mut rx_shutdown = shutdown_rx.clone();
        tokio::spawn(async move {
            loop {
                tokio::select! {
                    _ = rx_shutdown.changed() => {
                        if *rx_shutdown.borrow() {
                            break;
                        }
                    }
                    accepted = metrics_listener.accept() => {
                        let Ok((mut stream, _)) = accepted else {
                            continue;
                        };
                        let m = Arc::clone(&metrics_ref);
                        tokio::spawn(async move {
                            let mut req_buf = [0u8; 512];
                            let _ = stream.read(&mut req_buf).await;
                            let body = m.render_prometheus();
                            let response = format!(
                                "HTTP/1.1 200 OK\r\nContent-Type: text/plain; version=0.0.4\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                                body.len(),
                                body
                            );
                            let _ = stream.write_all(response.as_bytes()).await;
                        });
                    }
                }
            }
        });
    }

    // 4. Authoritative 5 Hz world tick + broadcast loop
    {
        let world_ref = Arc::clone(&world);
        let udp_tx_socket = Arc::clone(&udp_socket);
        let clients_ref = Arc::clone(&reliable_clients);
        let mut rx_shutdown = shutdown_rx.clone();
        tokio::spawn(async move {
            let mut interval =
                tokio::time::interval(Duration::from_millis(1000 / u64::from(SERVER_TICK_HZ)));
            let mut outbound_udp: Vec<(SocketAddr, Vec<u8>)> = Vec::with_capacity(256);
            let mut outbound_meta: Vec<(RiderId, RiderMetadataBatch)> = Vec::with_capacity(64);
            let mut meta_buf = vec![0u8; 8192];

            loop {
                tokio::select! {
                    _ = rx_shutdown.changed() => {
                        if *rx_shutdown.borrow() {
                            break;
                        }
                    }
                    _ = interval.tick() => {
                        let tick_start = Instant::now();
                        let server_tick = {
                            let mut guard = world_ref.lock().await;
                            guard.step_authoritative_tick();
                            guard.collect_network_outbound(&mut outbound_udp, &mut outbound_meta);
                            let elapsed_us = tick_start.elapsed().as_micros() as u64;
                            guard.metrics().record_tick_duration_us(elapsed_us);
                            guard.server_tick()
                        };

                        for (addr, payload) in &outbound_udp {
                            let _ = udp_tx_socket.send_to(payload, addr).await;
                        }

                        if !outbound_meta.is_empty() {
                            let clients_guard = clients_ref.lock().await;
                            for (rider_id, batch) in &outbound_meta {
                                if let Some(tx) = clients_guard.get(rider_id) {
                                    if let Ok(len) = batch.encode_packet(server_tick, server_tick, &mut meta_buf) {
                                        let _ = tx.try_send(meta_buf[..len].to_vec());
                                    }
                                }
                            }
                        }
                    }
                }
            }
        });
    }

    info!(
        udp = %bound.udp_addr,
        tcp = %bound.tcp_addr,
        metrics = %bound.metrics_addr,
        "VELO authoritative server listening"
    );

    Ok((bound, shutdown_tx))
}

async fn handle_reliable_client(
    mut stream: TcpStream,
    _peer: SocketAddr,
    world: Arc<Mutex<AuthoritativeWorld>>,
    reliable_clients: ReliableSenderMap,
) -> Result<()> {
    // Read initial u16 LE length-prefixed ClientHello frame
    let mut len_buf = [0u8; 2];
    stream.read_exact(&mut len_buf).await?;
    let frame_len = u16::from_le_bytes(len_buf) as usize;
    if !(PACKET_HEADER_LEN..=4096).contains(&frame_len) {
        return Ok(());
    }

    let mut frame = vec![0u8; frame_len];
    stream.read_exact(&mut frame).await?;

    let header = PacketHeader::decode_from(&frame)?;
    if header.packet_type != PacketType::ClientHello {
        return Ok(());
    }

    let hello = ClientHello::decode_payload(&frame[PACKET_HEADER_LEN..])?;

    let (rider_id, welcome_bytes) = {
        let mut guard = world.lock().await;
        let rider_id = guard.register_rider(&hello, 0.0, 0.0);
        let aoi_limit = guard
            .get_rider(rider_id)
            .map(|r| r.aoi_limit as u8)
            .unwrap_or(60);
        let welcome = ServerWelcome {
            assigned_rider_id: rider_id,
            route_id: guard.route().route_id,
            track_length_cm: (guard.route().track_length_meters * 100.0).round() as u32,
            server_time_ms: guard.server_time_ms(),
            tick_rate_hz: SERVER_TICK_HZ,
            aoi_limit,
        };
        let mut out = [0u8; 64];
        let written = welcome.encode_packet(1, guard.server_tick(), &mut out)?;
        (rider_id, out[..written].to_vec())
    };

    write_framed(&mut stream, &welcome_bytes).await?;

    let (tx, mut rx) = mpsc::channel::<Vec<u8>>(32);
    {
        let mut clients = reliable_clients.lock().await;
        clients.insert(rider_id, tx);
    }

    let (mut reader, mut writer) = stream.into_split();
    let writer_task = tokio::spawn(async move {
        while let Some(msg) = rx.recv().await {
            if write_framed(&mut writer, &msg).await.is_err() {
                break;
            }
        }
    });

    // Keep reading until peer closes connection
    let mut drain = [0u8; 256];
    loop {
        match reader.read(&mut drain).await {
            Ok(0) | Err(_) => break,
            Ok(_) => {}
        }
    }

    writer_task.abort();
    {
        let mut clients = reliable_clients.lock().await;
        clients.remove(&rider_id);
    }
    {
        let mut guard = world.lock().await;
        guard.remove_rider(rider_id);
    }
    Ok(())
}

async fn write_framed<W: AsyncWriteExt + Unpin>(writer: &mut W, payload: &[u8]) -> Result<()> {
    let len = u16::try_from(payload.len())?;
    writer.write_all(&len.to_le_bytes()).await?;
    writer.write_all(payload).await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::metrics::ServerMetrics;
    use crate::route_profile::RouteProfile;
    use velo_physics::PhysicsConstants;
    use velo_protocol::WorldSnapshot;

    #[tokio::test]
    async fn tcp_handshake_udp_snapshot_and_metrics_end_to_end() -> Result<()> {
        let raw_constants = include_str!("../../../../shared/physics_constants.json");
        let constants = PhysicsConstants::from_json_str(raw_constants)?;

        let world = Arc::new(Mutex::new(AuthoritativeWorld::new(
            constants,
            RouteProfile::preset(1),
            Arc::new(ServerMetrics::default()),
        )));

        let config = ServerConfig {
            udp_bind: "127.0.0.1:0".to_owned(),
            tcp_bind: "127.0.0.1:0".to_owned(),
            metrics_bind: "127.0.0.1:0".to_owned(),
            route_id: 1,
        };

        let (bound, shutdown) = start_server(config, Arc::clone(&world)).await?;

        // 1. Reliable TCP handshake
        let mut tcp = TcpStream::connect(bound.tcp_addr).await?;
        let hello = ClientHello {
            route_id: 1,
            preferred_aoi_limit: 60,
            rider_mass_kg_x10: 750,
            bike_mass_kg_x10: 80,
            base_cda_x1000: 320,
            is_time_trial: false,
            country_code: *b"FR",
            bike_asset_id: 1,
            jersey_asset_id: 2,
            auth_token: "e2e".to_owned(),
            display_name: "RiderOne".to_owned(),
        };
        let mut buf = [0u8; 256];
        let len = hello.encode_packet(1, &mut buf)?;
        write_framed(&mut tcp, &buf[..len]).await?;

        let mut len_hdr = [0u8; 2];
        tcp.read_exact(&mut len_hdr).await?;
        let resp_len = u16::from_le_bytes(len_hdr) as usize;
        let mut resp = vec![0u8; resp_len];
        tcp.read_exact(&mut resp).await?;
        let welcome = ServerWelcome::decode_payload(&resp[PACKET_HEADER_LEN..])?;
        assert_eq!(welcome.assigned_rider_id, RiderId(1));

        // 2. UDP ClientInputTick -> receive WorldSnapshot
        let udp = UdpSocket::bind("127.0.0.1:0").await?;
        let tick = ClientInputTick {
            rider_id: welcome.assigned_rider_id,
            client_time_ms: 200,
            power_watts: 300,
            cadence_rpm: 90,
            heart_rate_bpm: 155,
            rider_flags: 0,
            predicted_s_cm: 100,
            predicted_d_mm: 0,
        };
        let t_len = tick.encode_packet(1, &mut buf)?;
        udp.send_to(&buf[..t_len], bound.udp_addr).await?;

        let mut snap_buf = [0u8; 2048];
        let (n, _) =
            tokio::time::timeout(Duration::from_secs(2), udp.recv_from(&mut snap_buf)).await??;
        let hdr = PacketHeader::decode_from(&snap_buf[..n])?;
        assert_eq!(hdr.packet_type, PacketType::WorldSnapshot);
        let snap = WorldSnapshot::decode_payload(&snap_buf[PACKET_HEADER_LEN..n])?;
        assert_eq!(snap.ack_seq, 1);
        assert_eq!(snap.local_state.rider_id, RiderId(1));

        // 3. Prometheus /metrics check
        let mut metrics_stream = TcpStream::connect(bound.metrics_addr).await?;
        metrics_stream
            .write_all(b"GET /metrics HTTP/1.1\r\nHost: localhost\r\n\r\n")
            .await?;
        let mut body = String::new();
        metrics_stream.read_to_string(&mut body).await?;
        assert!(body.contains("velo_connected_riders 1"));
        assert!(body.contains("velo_tick_duration_p99_ms"));

        let _ = shutdown.send(true);
        Ok(())
    }
}
