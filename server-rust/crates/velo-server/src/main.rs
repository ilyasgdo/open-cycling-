//! Authoritative multiplayer server binary (`velo-server`).

use std::sync::Arc;

use anyhow::Result;
use tokio::sync::Mutex;
use tracing::info;
use velo_physics::PhysicsConstants;
use velo_protocol::PROTOCOL_VERSION;
use velo_server::metrics::ServerMetrics;
use velo_server::route_profile::RouteProfile;
use velo_server::transport::{start_server, ServerConfig};
use velo_server::world::AuthoritativeWorld;

#[tokio::main]
async fn main() -> Result<()> {
    tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("info")),
        )
        .init();

    let raw_constants = include_str!("../../../../shared/physics_constants.json");
    let constants = PhysicsConstants::from_json_str(raw_constants)?;

    let config = ServerConfig {
        udp_bind: std::env::var("VELO_UDP_BIND").unwrap_or_else(|_| "0.0.0.0:7777".to_owned()),
        tcp_bind: std::env::var("VELO_TCP_BIND").unwrap_or_else(|_| "0.0.0.0:7778".to_owned()),
        metrics_bind: std::env::var("VELO_METRICS_BIND")
            .unwrap_or_else(|_| "0.0.0.0:9090".to_owned()),
        route_id: std::env::var("VELO_ROUTE_ID")
            .ok()
            .and_then(|v| v.parse().ok())
            .unwrap_or(1),
    };

    let route = RouteProfile::preset(config.route_id);
    let metrics = Arc::new(ServerMetrics::default());
    let mut auth_world = AuthoritativeWorld::new(constants, route, metrics);
    let pacer_ids = auth_world.spawn_default_robopacers();
    let world = Arc::new(Mutex::new(auth_world));

    let (bound, shutdown) = start_server(config, world).await?;
    info!(
        protocol_version = PROTOCOL_VERSION,
        robopacers = pacer_ids.len(),
        udp = %bound.udp_addr,
        tcp = %bound.tcp_addr,
        metrics = %bound.metrics_addr,
        "VELO authoritative server running with permanent RoboPacers (Ctrl+C to stop)"
    );

    tokio::signal::ctrl_c().await?;
    let _ = shutdown.send(true);
    info!("VELO authoritative server stopped cleanly");
    Ok(())
}
