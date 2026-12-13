# Multi-stage production Dockerfile for VELO authoritative Rust multiplayer server
FROM rust:1.85-slim AS builder

WORKDIR /build
COPY shared/physics_constants.json /build/shared/physics_constants.json
COPY shared/physics_test_vectors.json /build/shared/physics_test_vectors.json
COPY server-rust /build/server-rust

WORKDIR /build/server-rust
RUN cargo build --release --bin velo-server

FROM debian:bookworm-slim AS runtime
RUN useradd --system --uid 10001 velo
WORKDIR /app
COPY --from=builder /build/server-rust/target/release/velo-server /app/velo-server
USER velo

ENV VELO_UDP_BIND=0.0.0.0:7777 \
    VELO_TCP_BIND=0.0.0.0:7778 \
    VELO_METRICS_BIND=0.0.0.0:9090 \
    VELO_ROUTE_ID=1 \
    RUST_LOG=info

EXPOSE 7777/udp 7778/tcp 9090/tcp
ENTRYPOINT ["/app/velo-server"]
