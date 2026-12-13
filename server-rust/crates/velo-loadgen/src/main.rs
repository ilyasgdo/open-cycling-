//! Massive multiplayer load generator (`velo-loadgen`) for VELO.
//!
//! Benchmarks 500 (MVP) and 5 000+ (V1) simultaneous cyclists running 60 Hz physics substeps,
//! anti-cheat sanitization, O(N) spatial AoI partitioning (50..=100 neighbors),
//! and compact binary protocol encoding/decoding.

use std::process::Command;
use std::sync::Arc;
use std::time::{Duration, Instant};

use anyhow::Result;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpStream, UdpSocket};
use tokio::sync::Mutex;
use velo_physics::PhysicsConstants;
use velo_protocol::{
    ClientHello, ClientInputTick, PacketHeader, PacketType, RiderId, ServerWelcome,
    CLIENT_INPUT_TICK_PAYLOAD_LEN, PACKET_HEADER_LEN,
};
use velo_server::metrics::ServerMetrics;
use velo_server::route_profile::RouteProfile;
use velo_server::transport::{start_server, ServerConfig};
use velo_server::world::{AuthoritativeWorld, SERVER_TICK_HZ};

#[derive(Debug)]
struct LoadGenArgs {
    riders: usize,
    ticks: usize,
    aoi_limit: u8,
    mode: String,
}

impl LoadGenArgs {
    fn parse() -> Self {
        let mut riders = 500usize;
        let mut ticks = 50usize;
        let mut aoi_limit = 100u8;
        let mut mode = "engine".to_owned();

        let args: Vec<String> = std::env::args().collect();
        let mut i = 1;
        while i < args.len() {
            match args[i].as_str() {
                "--riders" => {
                    if let Some(val) = args.get(i + 1).and_then(|s| s.parse().ok()) {
                        riders = val;
                        i += 1;
                    }
                }
                "--ticks" => {
                    if let Some(val) = args.get(i + 1).and_then(|s| s.parse().ok()) {
                        ticks = val;
                        i += 1;
                    }
                }
                "--aoi" => {
                    if let Some(val) = args.get(i + 1).and_then(|s| s.parse().ok()) {
                        aoi_limit = val;
                        i += 1;
                    }
                }
                "--mode" => {
                    if let Some(val) = args.get(i + 1) {
                        mode = val.clone();
                        i += 1;
                    }
                }
                _ => {}
            }
            i += 1;
        }

        Self {
            riders: riders.max(1),
            ticks: ticks.max(1),
            aoi_limit: aoi_limit.clamp(50, 100),
            mode,
        }
    }
}

#[tokio::main]
async fn main() -> Result<()> {
    let args = LoadGenArgs::parse();
    let raw_constants = include_str!("../../../../shared/physics_constants.json");
    let constants = PhysicsConstants::from_json_str(raw_constants)?;

    if args.mode == "network" {
        run_network_loopback_benchmark(constants, &args).await?;
    } else {
        run_engine_benchmark(constants, &args)?;
    }

    Ok(())
}

fn run_engine_benchmark(constants: PhysicsConstants, args: &LoadGenArgs) -> Result<()> {
    let route = RouteProfile::preset(3); // 15 km hilly cobbles/gravel
    let metrics = Arc::new(ServerMetrics::default());
    let mut world = AuthoritativeWorld::new(constants, route, Arc::clone(&metrics));

    let mut rider_ids = Vec::with_capacity(args.riders);
    for i in 0..args.riders {
        let hello = ClientHello {
            route_id: 3,
            preferred_aoi_limit: args.aoi_limit,
            rider_mass_kg_x10: 680 + ((i % 15) as u16) * 10,
            bike_mass_kg_x10: 78,
            base_cda_x1000: 320,
            is_time_trial: false,
            country_code: *b"FR",
            bike_asset_id: 101,
            jersey_asset_id: 201,
            auth_token: "loadgen".to_owned(),
            display_name: format!("Bot_{i:04}"),
        };
        let initial_s = ((i as f64) * 2.9) % 15_000.0;
        let lateral_d = ((i % 5) as f32 - 2.0) * 0.7;
        let id = world.register_rider(&hello, initial_s, lateral_d);
        rider_ids.push(id);
    }

    let mut tick_durations_us = Vec::with_capacity(args.ticks);
    let mut total_down_bytes: u64 = 0;
    let mut total_up_bytes: u64 = 0;
    let mut input_wire_buf = [0u8; 64];

    for tick in 1..=(args.ticks as u32) {
        let tick_start = Instant::now();

        // Simulate realistic 5 Hz binary ClientInputTick reception + decode + anti-cheat
        for (idx, &rider_id) in rider_ids.iter().enumerate() {
            let input = ClientInputTick {
                rider_id,
                client_time_ms: tick * 200,
                power_watts: 220 + ((idx + tick as usize) % 140) as u16,
                cadence_rpm: 85 + ((idx % 15) as u8),
                heart_rate_bpm: 145 + ((idx % 25) as u8),
                rider_flags: 0,
                predicted_s_cm: ((((idx as f64) * 2.9) + f64::from(tick) * 2.0) * 100.0) as u32,
                predicted_d_mm: (((idx % 5) as i16) - 2) * 700,
            };
            let wire_len = input.encode_packet(tick, &mut input_wire_buf)?;
            let _hdr = PacketHeader::decode_from(&input_wire_buf[..wire_len])?;
            let decoded =
                ClientInputTick::decode_payload(&input_wire_buf[PACKET_HEADER_LEN..wire_len])?;
            let _ = world.apply_client_input(tick, &decoded, None);
            total_up_bytes += wire_len as u64;
        }

        // Authoritative physics + spatial AoI rebuild
        world.step_authoritative_tick();

        // AoI query (50..=100) + compact binary WorldSnapshot serialization for every rider
        let stats = world.serialize_all_snapshots_parallel();
        total_down_bytes += stats.total_snapshot_bytes as u64;

        let elapsed_us = tick_start.elapsed().as_micros() as u64;
        metrics.record_tick_duration_us(elapsed_us);
        tick_durations_us.push(elapsed_us);
    }

    tick_durations_us.sort_unstable();
    let p50_ms = (tick_durations_us[(tick_durations_us.len() - 1) / 2] as f64) / 1000.0;
    let p99_ms = (tick_durations_us[((tick_durations_us.len() - 1) * 99) / 100] as f64) / 1000.0;

    let sim_seconds = (args.ticks as f64) / f64::from(SERVER_TICK_HZ);
    let down_kbps_per_client =
        (total_down_bytes as f64) / (args.riders as f64) / sim_seconds / 1024.0;
    let up_kbps_per_client = (total_up_bytes as f64) / (args.riders as f64) / sim_seconds / 1024.0;
    let rss_mb = current_process_rss_mb();

    println!(
        "LOADGEN_RESULT mode=engine riders={} aoi={} ticks={} p50_ms={:.3} p99_ms={:.3} down_kbs={:.2} up_kbs={:.2} rss_mb={:.1} input_pkt_bytes={}",
        args.riders,
        args.aoi_limit,
        args.ticks,
        p50_ms,
        p99_ms,
        down_kbps_per_client,
        up_kbps_per_client,
        rss_mb,
        PACKET_HEADER_LEN + CLIENT_INPUT_TICK_PAYLOAD_LEN
    );

    Ok(())
}

async fn run_network_loopback_benchmark(
    constants: PhysicsConstants,
    args: &LoadGenArgs,
) -> Result<()> {
    let metrics = Arc::new(ServerMetrics::default());
    let world = Arc::new(Mutex::new(AuthoritativeWorld::new(
        constants,
        RouteProfile::preset(1),
        Arc::clone(&metrics),
    )));

    let config = ServerConfig {
        udp_bind: "127.0.0.1:0".to_owned(),
        tcp_bind: "127.0.0.1:0".to_owned(),
        metrics_bind: "127.0.0.1:0".to_owned(),
        route_id: 1,
    };

    let (bound, shutdown) = start_server(config, Arc::clone(&world)).await?;
    let mut handles = Vec::with_capacity(args.riders);

    for i in 0..args.riders {
        let tcp_addr = bound.tcp_addr;
        let udp_addr = bound.udp_addr;
        let aoi = args.aoi_limit;
        let ticks = args.ticks.min(10);
        handles.push(tokio::spawn(async move {
            let Ok(mut tcp) = TcpStream::connect(tcp_addr).await else {
                return 0usize;
            };
            let hello = ClientHello {
                route_id: 1,
                preferred_aoi_limit: aoi,
                rider_mass_kg_x10: 740,
                bike_mass_kg_x10: 78,
                base_cda_x1000: 320,
                is_time_trial: false,
                country_code: *b"FR",
                bike_asset_id: 100,
                jersey_asset_id: 200,
                auth_token: "net-load".to_owned(),
                display_name: format!("NetBot_{i:03}"),
            };
            let mut buf = [0u8; 256];
            let Ok(len) = hello.encode_packet(1, &mut buf) else {
                return 0;
            };
            let Ok(frame_len) = u16::try_from(len) else {
                return 0;
            };
            if tcp.write_all(&frame_len.to_le_bytes()).await.is_err()
                || tcp.write_all(&buf[..len]).await.is_err()
            {
                return 0;
            }
            let mut resp_len_buf = [0u8; 2];
            if tcp.read_exact(&mut resp_len_buf).await.is_err() {
                return 0;
            }
            let resp_len = u16::from_le_bytes(resp_len_buf) as usize;
            let mut resp = vec![0u8; resp_len];
            if tcp.read_exact(&mut resp).await.is_err() {
                return 0;
            }
            let Ok(welcome) = ServerWelcome::decode_payload(&resp[PACKET_HEADER_LEN..]) else {
                return 0;
            };

            let Ok(udp) = UdpSocket::bind("127.0.0.1:0").await else {
                return 0;
            };
            let mut received_snapshots = 0usize;
            let mut snap_buf = [0u8; 2048];

            for seq in 1..=(ticks as u32) {
                let tick = ClientInputTick {
                    rider_id: RiderId(welcome.assigned_rider_id.0),
                    client_time_ms: seq * 200,
                    power_watts: 260,
                    cadence_rpm: 90,
                    heart_rate_bpm: 150,
                    rider_flags: 0,
                    predicted_s_cm: seq * 200,
                    predicted_d_mm: 0,
                };
                if let Ok(t_len) = tick.encode_packet(seq, &mut buf) {
                    let _ = udp.send_to(&buf[..t_len], udp_addr).await;
                }
                if let Ok(Ok((n, _))) =
                    tokio::time::timeout(Duration::from_millis(350), udp.recv_from(&mut snap_buf))
                        .await
                {
                    if let Ok(hdr) = PacketHeader::decode_from(&snap_buf[..n]) {
                        if hdr.packet_type == PacketType::WorldSnapshot {
                            received_snapshots += 1;
                        }
                    }
                }
            }
            received_snapshots
        }));
    }

    let mut total_snaps = 0usize;
    for h in handles {
        if let Ok(n) = h.await {
            total_snaps += n;
        }
    }

    let (p50_ms, p99_ms) = metrics.tick_percentiles_ms();
    let rss_mb = current_process_rss_mb();
    let _ = shutdown.send(true);

    println!(
        "LOADGEN_RESULT mode=network riders={} aoi={} received_snapshots={} p50_ms={:.3} p99_ms={:.3} rss_mb={:.1}",
        args.riders, args.aoi_limit, total_snaps, p50_ms, p99_ms, rss_mb
    );
    Ok(())
}

fn current_process_rss_mb() -> f64 {
    let pid = std::process::id().to_string();
    let output = Command::new("ps").args(["-o", "rss=", "-p", &pid]).output();
    match output {
        Ok(out) => {
            let txt = String::from_utf8_lossy(&out.stdout);
            let kb: f64 = txt.trim().parse().unwrap_or(0.0);
            kb / 1024.0
        }
        Err(_) => 0.0,
    }
}
