//! Binary protocol v1 for VELO authoritative multiplayer networking.
//!
//! Specification: `shared/protocol/v1.md`.
//! All hot-path encoders/decoders operate directly on `&mut [u8]` / `&[u8]` slices
//! without heap allocations and strictly without `unwrap`, `expect`, `panic`, or `unsafe`.

use serde::{Deserialize, Serialize};
use thiserror::Error;

pub const PROTOCOL_MAGIC: [u8; 2] = [0x56, 0x4C]; // "VL"
pub const PROTOCOL_VERSION: u16 = 1;
pub const PACKET_HEADER_LEN: usize = 14;
pub const COMPACT_RIDER_STATE_LEN: usize = 16;
pub const CLIENT_INPUT_TICK_PAYLOAD_LEN: usize = 20;
pub const SERVER_WELCOME_PAYLOAD_LEN: usize = 22;
pub const SEGMENT_EVENT_PAYLOAD_LEN: usize = 15;
pub const EVENT_START_SYNC_PAYLOAD_LEN: usize = 10;
pub const MAX_NEIGHBORS_PER_SNAPSHOT: usize = 100;
pub const MAX_AUTH_TOKEN_LEN: usize = 64;
pub const MAX_DISPLAY_NAME_LEN: usize = 32;
pub const MAX_SNAPSHOT_PACKET_LEN: usize =
    PACKET_HEADER_LEN + 13 + COMPACT_RIDER_STATE_LEN * (MAX_NEIGHBORS_PER_SNAPSHOT + 1);

pub const FLAG_RELIABLE: u8 = 1 << 0;
pub const FLAG_COMPRESSED: u8 = 1 << 1;

pub const RIDER_FLAG_SOFT_FLAGGED: u8 = 1 << 4;

#[derive(Debug, Error, PartialEq, Eq)]
pub enum ProtocolError {
    #[error("invalid protocol magic bytes")]
    InvalidMagic,
    #[error("unsupported protocol version: {0}")]
    UnsupportedVersion(u16),
    #[error("unknown packet type: {0}")]
    UnknownPacketType(u8),
    #[error("packet buffer too short: expected at least {expected} bytes, got {actual}")]
    BufferTooShort { expected: usize, actual: usize },
    #[error("neighbor count {0} exceeds protocol maximum ({MAX_NEIGHBORS_PER_SNAPSHOT})")]
    TooManyNeighbors(usize),
    #[error("string field length {len} exceeds maximum {max}")]
    StringTooLong { len: usize, max: usize },
    #[error("invalid UTF-8 string in protocol payload")]
    InvalidUtf8,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum PacketType {
    ClientHello = 1,
    ServerWelcome = 2,
    ClientInputTick = 3,
    WorldSnapshot = 4,
    RiderMetadataBatch = 5,
    SegmentEvent = 6,
    EventStartSync = 7,
}

impl PacketType {
    pub fn from_u8(raw: u8) -> Result<Self, ProtocolError> {
        match raw {
            1 => Ok(Self::ClientHello),
            2 => Ok(Self::ServerWelcome),
            3 => Ok(Self::ClientInputTick),
            4 => Ok(Self::WorldSnapshot),
            5 => Ok(Self::RiderMetadataBatch),
            6 => Ok(Self::SegmentEvent),
            7 => Ok(Self::EventStartSync),
            other => Err(ProtocolError::UnknownPacketType(other)),
        }
    }
}

#[derive(
    Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Default, Serialize, Deserialize,
)]
pub struct RiderId(pub u32);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct PacketHeader {
    pub version: u16,
    pub packet_type: PacketType,
    pub flags: u8,
    pub seq: u32,
    pub server_tick: u32,
}

impl PacketHeader {
    pub fn new(packet_type: PacketType, flags: u8, seq: u32, server_tick: u32) -> Self {
        Self {
            version: PROTOCOL_VERSION,
            packet_type,
            flags,
            seq,
            server_tick,
        }
    }

    pub fn encode_into(&self, dst: &mut [u8]) -> Result<usize, ProtocolError> {
        if dst.len() < PACKET_HEADER_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: PACKET_HEADER_LEN,
                actual: dst.len(),
            });
        }

        dst[0] = PROTOCOL_MAGIC[0];
        dst[1] = PROTOCOL_MAGIC[1];
        write_u16_le(dst, 2, self.version);
        dst[4] = self.packet_type as u8;
        dst[5] = self.flags;
        write_u32_le(dst, 6, self.seq);
        write_u32_le(dst, 10, self.server_tick);
        Ok(PACKET_HEADER_LEN)
    }

    pub fn decode_from(src: &[u8]) -> Result<Self, ProtocolError> {
        if src.len() < PACKET_HEADER_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: PACKET_HEADER_LEN,
                actual: src.len(),
            });
        }
        if src[0] != PROTOCOL_MAGIC[0] || src[1] != PROTOCOL_MAGIC[1] {
            return Err(ProtocolError::InvalidMagic);
        }

        let version = read_u16_le(src, 2)?;
        if version != PROTOCOL_VERSION {
            return Err(ProtocolError::UnsupportedVersion(version));
        }

        let packet_type = PacketType::from_u8(src[4])?;
        let flags = src[5];
        let seq = read_u32_le(src, 6)?;
        let server_tick = read_u32_le(src, 10)?;

        Ok(Self {
            version,
            packet_type,
            flags,
            seq,
            server_tick,
        })
    }
}

/// Quantized 16-byte rider state transmitted in `WorldSnapshot`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct CompactRiderState {
    pub rider_id: RiderId,
    /// Curvilinear distance along route in centimeters (0..42_949 km).
    pub s_cm: u32,
    /// Lateral road offset in millimeters (-32.768 m..+32.767 m).
    pub d_mm: i16,
    /// Forward speed in cm/s (0.00..655.35 m/s).
    pub speed_cmps: u16,
    /// Power output in watts.
    pub power_watts: u16,
    /// Cadence in RPM.
    pub cadence_rpm: u8,
    /// Posture + server status bitmask.
    pub posture_flags: u8,
}

impl CompactRiderState {
    pub fn from_metric(
        rider_id: RiderId,
        s_meters: f64,
        d_meters: f32,
        speed_mps: f32,
        power_watts: u16,
        cadence_rpm: u8,
        posture_flags: u8,
    ) -> Self {
        let s_cm = (s_meters.max(0.0) * 100.0)
            .round()
            .clamp(0.0, u32::MAX as f64) as u32;
        let d_mm = (d_meters * 1000.0)
            .round()
            .clamp(i16::MIN as f32, i16::MAX as f32) as i16;
        let speed_cmps = (speed_mps.max(0.0) * 100.0)
            .round()
            .clamp(0.0, u16::MAX as f32) as u16;

        Self {
            rider_id,
            s_cm,
            d_mm,
            speed_cmps,
            power_watts,
            cadence_rpm,
            posture_flags,
        }
    }

    pub fn s_meters(self) -> f64 {
        (self.s_cm as f64) * 0.01
    }

    pub fn d_meters(self) -> f32 {
        (self.d_mm as f32) * 0.001
    }

    pub fn speed_mps(self) -> f32 {
        (self.speed_cmps as f32) * 0.01
    }

    pub fn encode_into(&self, dst: &mut [u8]) -> Result<usize, ProtocolError> {
        if dst.len() < COMPACT_RIDER_STATE_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: COMPACT_RIDER_STATE_LEN,
                actual: dst.len(),
            });
        }

        write_u32_le(dst, 0, self.rider_id.0);
        write_u32_le(dst, 4, self.s_cm);
        write_i16_le(dst, 8, self.d_mm);
        write_u16_le(dst, 10, self.speed_cmps);
        write_u16_le(dst, 12, self.power_watts);
        dst[14] = self.cadence_rpm;
        dst[15] = self.posture_flags;
        Ok(COMPACT_RIDER_STATE_LEN)
    }

    pub fn decode_from(src: &[u8]) -> Result<Self, ProtocolError> {
        if src.len() < COMPACT_RIDER_STATE_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: COMPACT_RIDER_STATE_LEN,
                actual: src.len(),
            });
        }

        Ok(Self {
            rider_id: RiderId(read_u32_le(src, 0)?),
            s_cm: read_u32_le(src, 4)?,
            d_mm: read_i16_le(src, 8)?,
            speed_cmps: read_u16_le(src, 10)?,
            power_watts: read_u16_le(src, 12)?,
            cadence_rpm: src[14],
            posture_flags: src[15],
        })
    }
}

/// Phase 01 backwards-compatible alias struct for higher-level snapshots.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct RiderSimSnapshot {
    pub rider_id: RiderId,
    pub s_meters: f64,
    pub lateral_offset_d: f32,
    pub speed_mps: f32,
    pub power_watts: u16,
    pub cadence_rpm: u8,
    pub posture_flags: u8,
}

impl From<CompactRiderState> for RiderSimSnapshot {
    fn from(value: CompactRiderState) -> Self {
        Self {
            rider_id: value.rider_id,
            s_meters: value.s_meters(),
            lateral_offset_d: value.d_meters(),
            speed_mps: value.speed_mps(),
            power_watts: value.power_watts,
            cadence_rpm: value.cadence_rpm,
            posture_flags: value.posture_flags,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ClientHello {
    pub route_id: u32,
    pub preferred_aoi_limit: u8,
    pub rider_mass_kg_x10: u16,
    pub bike_mass_kg_x10: u16,
    pub base_cda_x1000: u16,
    pub is_time_trial: bool,
    pub country_code: [u8; 2],
    pub bike_asset_id: u16,
    pub jersey_asset_id: u16,
    pub auth_token: String,
    pub display_name: String,
}

impl ClientHello {
    pub fn encode_packet(&self, seq: u32, dst: &mut [u8]) -> Result<usize, ProtocolError> {
        let token_bytes = self.auth_token.as_bytes();
        let name_bytes = self.display_name.as_bytes();
        if token_bytes.len() > MAX_AUTH_TOKEN_LEN {
            return Err(ProtocolError::StringTooLong {
                len: token_bytes.len(),
                max: MAX_AUTH_TOKEN_LEN,
            });
        }
        if name_bytes.len() > MAX_DISPLAY_NAME_LEN {
            return Err(ProtocolError::StringTooLong {
                len: name_bytes.len(),
                max: MAX_DISPLAY_NAME_LEN,
            });
        }

        let total = PACKET_HEADER_LEN + 20 + token_bytes.len() + name_bytes.len();
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::ClientHello, FLAG_RELIABLE, seq, 0);
        header.encode_into(dst)?;

        let mut offset = PACKET_HEADER_LEN;
        write_u32_le(dst, offset, self.route_id);
        offset += 4;
        dst[offset] = self.preferred_aoi_limit;
        offset += 1;
        write_u16_le(dst, offset, self.rider_mass_kg_x10);
        offset += 2;
        write_u16_le(dst, offset, self.bike_mass_kg_x10);
        offset += 2;
        write_u16_le(dst, offset, self.base_cda_x1000);
        offset += 2;
        dst[offset] = u8::from(self.is_time_trial);
        offset += 1;
        dst[offset] = self.country_code[0];
        dst[offset + 1] = self.country_code[1];
        offset += 2;
        write_u16_le(dst, offset, self.bike_asset_id);
        offset += 2;
        write_u16_le(dst, offset, self.jersey_asset_id);
        offset += 2;

        dst[offset] = token_bytes.len() as u8;
        offset += 1;
        dst[offset..offset + token_bytes.len()].copy_from_slice(token_bytes);
        offset += token_bytes.len();

        dst[offset] = name_bytes.len() as u8;
        offset += 1;
        dst[offset..offset + name_bytes.len()].copy_from_slice(name_bytes);
        offset += name_bytes.len();

        Ok(offset)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.len() < 20 {
            return Err(ProtocolError::BufferTooShort {
                expected: 20,
                actual: payload.len(),
            });
        }

        let mut offset = 0;
        let route_id = read_u32_le(payload, offset)?;
        offset += 4;
        let preferred_aoi_limit = payload[offset];
        offset += 1;
        let rider_mass_kg_x10 = read_u16_le(payload, offset)?;
        offset += 2;
        let bike_mass_kg_x10 = read_u16_le(payload, offset)?;
        offset += 2;
        let base_cda_x1000 = read_u16_le(payload, offset)?;
        offset += 2;
        let is_time_trial = payload[offset] != 0;
        offset += 1;
        let country_code = [payload[offset], payload[offset + 1]];
        offset += 2;
        let bike_asset_id = read_u16_le(payload, offset)?;
        offset += 2;
        let jersey_asset_id = read_u16_le(payload, offset)?;
        offset += 2;

        let token_len = payload[offset] as usize;
        offset += 1;
        if token_len > MAX_AUTH_TOKEN_LEN {
            return Err(ProtocolError::StringTooLong {
                len: token_len,
                max: MAX_AUTH_TOKEN_LEN,
            });
        }
        if payload.len() < offset + token_len + 1 {
            return Err(ProtocolError::BufferTooShort {
                expected: offset + token_len + 1,
                actual: payload.len(),
            });
        }
        let auth_token = std::str::from_utf8(&payload[offset..offset + token_len])
            .map_err(|_| ProtocolError::InvalidUtf8)?
            .to_owned();
        offset += token_len;

        let name_len = payload[offset] as usize;
        offset += 1;
        if name_len > MAX_DISPLAY_NAME_LEN {
            return Err(ProtocolError::StringTooLong {
                len: name_len,
                max: MAX_DISPLAY_NAME_LEN,
            });
        }
        if payload.len() < offset + name_len {
            return Err(ProtocolError::BufferTooShort {
                expected: offset + name_len,
                actual: payload.len(),
            });
        }
        let display_name = std::str::from_utf8(&payload[offset..offset + name_len])
            .map_err(|_| ProtocolError::InvalidUtf8)?
            .to_owned();

        Ok(Self {
            route_id,
            preferred_aoi_limit,
            rider_mass_kg_x10,
            bike_mass_kg_x10,
            base_cda_x1000,
            is_time_trial,
            country_code,
            bike_asset_id,
            jersey_asset_id,
            auth_token,
            display_name,
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ServerWelcome {
    pub assigned_rider_id: RiderId,
    pub route_id: u32,
    pub track_length_cm: u32,
    pub server_time_ms: u64,
    pub tick_rate_hz: u8,
    pub aoi_limit: u8,
}

impl ServerWelcome {
    pub fn encode_packet(
        &self,
        seq: u32,
        server_tick: u32,
        dst: &mut [u8],
    ) -> Result<usize, ProtocolError> {
        let total = PACKET_HEADER_LEN + SERVER_WELCOME_PAYLOAD_LEN;
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::ServerWelcome, FLAG_RELIABLE, seq, server_tick);
        header.encode_into(dst)?;

        let o = PACKET_HEADER_LEN;
        write_u32_le(dst, o, self.assigned_rider_id.0);
        write_u32_le(dst, o + 4, self.route_id);
        write_u32_le(dst, o + 8, self.track_length_cm);
        write_u64_le(dst, o + 12, self.server_time_ms);
        dst[o + 20] = self.tick_rate_hz;
        dst[o + 21] = self.aoi_limit;
        Ok(total)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.len() < SERVER_WELCOME_PAYLOAD_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: SERVER_WELCOME_PAYLOAD_LEN,
                actual: payload.len(),
            });
        }

        Ok(Self {
            assigned_rider_id: RiderId(read_u32_le(payload, 0)?),
            route_id: read_u32_le(payload, 4)?,
            track_length_cm: read_u32_le(payload, 8)?,
            server_time_ms: read_u64_le(payload, 12)?,
            tick_rate_hz: payload[20],
            aoi_limit: payload[21],
        })
    }
}

/// Unreliable high-frequency (4-5 Hz) client input packet: 14 B header + 20 B payload = 34 B total.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ClientInputTick {
    pub rider_id: RiderId,
    pub client_time_ms: u32,
    pub power_watts: u16,
    pub cadence_rpm: u8,
    pub heart_rate_bpm: u8,
    pub rider_flags: u8,
    pub predicted_s_cm: u32,
    pub predicted_d_mm: i16,
}

impl ClientInputTick {
    pub fn encode_packet(&self, seq: u32, dst: &mut [u8]) -> Result<usize, ProtocolError> {
        let total = PACKET_HEADER_LEN + CLIENT_INPUT_TICK_PAYLOAD_LEN;
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::ClientInputTick, 0, seq, 0);
        header.encode_into(dst)?;

        let o = PACKET_HEADER_LEN;
        write_u32_le(dst, o, self.rider_id.0);
        write_u32_le(dst, o + 4, self.client_time_ms);
        write_u16_le(dst, o + 8, self.power_watts);
        dst[o + 10] = self.cadence_rpm;
        dst[o + 11] = self.heart_rate_bpm;
        dst[o + 12] = self.rider_flags;
        write_u32_le(dst, o + 13, self.predicted_s_cm);
        write_i16_le(dst, o + 17, self.predicted_d_mm);
        dst[o + 19] = 0;
        Ok(total)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.len() < CLIENT_INPUT_TICK_PAYLOAD_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: CLIENT_INPUT_TICK_PAYLOAD_LEN,
                actual: payload.len(),
            });
        }

        Ok(Self {
            rider_id: RiderId(read_u32_le(payload, 0)?),
            client_time_ms: read_u32_le(payload, 4)?,
            power_watts: read_u16_le(payload, 8)?,
            cadence_rpm: payload[10],
            heart_rate_bpm: payload[11],
            rider_flags: payload[12],
            predicted_s_cm: read_u32_le(payload, 13)?,
            predicted_d_mm: read_i16_le(payload, 17)?,
        })
    }
}

/// Zero-allocation slice-backed encoder/decoder for `WorldSnapshot`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WorldSnapshot {
    pub ack_seq: u32,
    pub server_time_ms: u64,
    pub local_state: CompactRiderState,
    pub neighbors: Vec<CompactRiderState>,
}

impl WorldSnapshot {
    pub fn encode_slice_packet(
        seq: u32,
        server_tick: u32,
        ack_seq: u32,
        server_time_ms: u64,
        local_state: &CompactRiderState,
        neighbors: &[CompactRiderState],
        dst: &mut [u8],
    ) -> Result<usize, ProtocolError> {
        if neighbors.len() > MAX_NEIGHBORS_PER_SNAPSHOT {
            return Err(ProtocolError::TooManyNeighbors(neighbors.len()));
        }

        let total = PACKET_HEADER_LEN
            + 12
            + COMPACT_RIDER_STATE_LEN
            + 1
            + neighbors.len() * COMPACT_RIDER_STATE_LEN;
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::WorldSnapshot, 0, seq, server_tick);
        header.encode_into(dst)?;

        let mut o = PACKET_HEADER_LEN;
        write_u32_le(dst, o, ack_seq);
        o += 4;
        write_u64_le(dst, o, server_time_ms);
        o += 8;
        o += local_state.encode_into(&mut dst[o..])?;
        dst[o] = neighbors.len() as u8;
        o += 1;

        for neighbor in neighbors {
            o += neighbor.encode_into(&mut dst[o..])?;
        }

        Ok(o)
    }

    pub fn decode_payload_into(
        payload: &[u8],
        neighbors_out: &mut Vec<CompactRiderState>,
    ) -> Result<(u32, u64, CompactRiderState), ProtocolError> {
        let min_len = 12 + COMPACT_RIDER_STATE_LEN + 1;
        if payload.len() < min_len {
            return Err(ProtocolError::BufferTooShort {
                expected: min_len,
                actual: payload.len(),
            });
        }

        let ack_seq = read_u32_le(payload, 0)?;
        let server_time_ms = read_u64_le(payload, 4)?;
        let local_state =
            CompactRiderState::decode_from(&payload[12..12 + COMPACT_RIDER_STATE_LEN])?;
        let count_offset = 12 + COMPACT_RIDER_STATE_LEN;
        let neighbor_count = payload[count_offset] as usize;
        if neighbor_count > MAX_NEIGHBORS_PER_SNAPSHOT {
            return Err(ProtocolError::TooManyNeighbors(neighbor_count));
        }

        let expected = count_offset + 1 + neighbor_count * COMPACT_RIDER_STATE_LEN;
        if payload.len() < expected {
            return Err(ProtocolError::BufferTooShort {
                expected,
                actual: payload.len(),
            });
        }

        neighbors_out.clear();
        let mut o = count_offset + 1;
        for _ in 0..neighbor_count {
            let state = CompactRiderState::decode_from(&payload[o..o + COMPACT_RIDER_STATE_LEN])?;
            neighbors_out.push(state);
            o += COMPACT_RIDER_STATE_LEN;
        }

        Ok((ack_seq, server_time_ms, local_state))
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        let mut neighbors = Vec::new();
        let (ack_seq, server_time_ms, local_state) =
            Self::decode_payload_into(payload, &mut neighbors)?;
        Ok(Self {
            ack_seq,
            server_time_ms,
            local_state,
            neighbors,
        })
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RiderMetadata {
    pub rider_id: RiderId,
    pub country_code: [u8; 2],
    pub bike_asset_id: u16,
    pub jersey_asset_id: u16,
    pub display_name: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct RiderMetadataBatch {
    pub entries: Vec<RiderMetadata>,
}

impl RiderMetadataBatch {
    pub fn encode_packet(
        &self,
        seq: u32,
        server_tick: u32,
        dst: &mut [u8],
    ) -> Result<usize, ProtocolError> {
        if self.entries.len() > u8::MAX as usize {
            return Err(ProtocolError::TooManyNeighbors(self.entries.len()));
        }

        let mut required = PACKET_HEADER_LEN + 1;
        for entry in &self.entries {
            let name_len = entry.display_name.len();
            if name_len > MAX_DISPLAY_NAME_LEN {
                return Err(ProtocolError::StringTooLong {
                    len: name_len,
                    max: MAX_DISPLAY_NAME_LEN,
                });
            }
            required += 11 + name_len;
        }

        if dst.len() < required {
            return Err(ProtocolError::BufferTooShort {
                expected: required,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(
            PacketType::RiderMetadataBatch,
            FLAG_RELIABLE,
            seq,
            server_tick,
        );
        header.encode_into(dst)?;

        let mut o = PACKET_HEADER_LEN;
        dst[o] = self.entries.len() as u8;
        o += 1;

        for entry in &self.entries {
            write_u32_le(dst, o, entry.rider_id.0);
            o += 4;
            dst[o] = entry.country_code[0];
            dst[o + 1] = entry.country_code[1];
            o += 2;
            write_u16_le(dst, o, entry.bike_asset_id);
            o += 2;
            write_u16_le(dst, o, entry.jersey_asset_id);
            o += 2;
            let bytes = entry.display_name.as_bytes();
            dst[o] = bytes.len() as u8;
            o += 1;
            dst[o..o + bytes.len()].copy_from_slice(bytes);
            o += bytes.len();
        }

        Ok(o)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.is_empty() {
            return Err(ProtocolError::BufferTooShort {
                expected: 1,
                actual: 0,
            });
        }

        let count = payload[0] as usize;
        let mut o = 1;
        let mut entries = Vec::with_capacity(count);

        for _ in 0..count {
            if payload.len() < o + 11 {
                return Err(ProtocolError::BufferTooShort {
                    expected: o + 11,
                    actual: payload.len(),
                });
            }
            let rider_id = RiderId(read_u32_le(payload, o)?);
            o += 4;
            let country_code = [payload[o], payload[o + 1]];
            o += 2;
            let bike_asset_id = read_u16_le(payload, o)?;
            o += 2;
            let jersey_asset_id = read_u16_le(payload, o)?;
            o += 2;
            let name_len = payload[o] as usize;
            o += 1;
            if name_len > MAX_DISPLAY_NAME_LEN {
                return Err(ProtocolError::StringTooLong {
                    len: name_len,
                    max: MAX_DISPLAY_NAME_LEN,
                });
            }
            if payload.len() < o + name_len {
                return Err(ProtocolError::BufferTooShort {
                    expected: o + name_len,
                    actual: payload.len(),
                });
            }
            let display_name = std::str::from_utf8(&payload[o..o + name_len])
                .map_err(|_| ProtocolError::InvalidUtf8)?
                .to_owned();
            o += name_len;

            entries.push(RiderMetadata {
                rider_id,
                country_code,
                bike_asset_id,
                jersey_asset_id,
                display_name,
            });
        }

        Ok(Self { entries })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SegmentEvent {
    pub rider_id: RiderId,
    pub segment_id: u32,
    pub event_kind: u8,
    pub elapsed_ms: u32,
    pub avg_power_watts: u16,
}

impl SegmentEvent {
    pub fn encode_packet(
        &self,
        seq: u32,
        server_tick: u32,
        dst: &mut [u8],
    ) -> Result<usize, ProtocolError> {
        let total = PACKET_HEADER_LEN + SEGMENT_EVENT_PAYLOAD_LEN;
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::SegmentEvent, FLAG_RELIABLE, seq, server_tick);
        header.encode_into(dst)?;

        let o = PACKET_HEADER_LEN;
        write_u32_le(dst, o, self.rider_id.0);
        write_u32_le(dst, o + 4, self.segment_id);
        dst[o + 8] = self.event_kind;
        write_u32_le(dst, o + 9, self.elapsed_ms);
        write_u16_le(dst, o + 13, self.avg_power_watts);
        Ok(total)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.len() < SEGMENT_EVENT_PAYLOAD_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: SEGMENT_EVENT_PAYLOAD_LEN,
                actual: payload.len(),
            });
        }

        Ok(Self {
            rider_id: RiderId(read_u32_le(payload, 0)?),
            segment_id: read_u32_le(payload, 4)?,
            event_kind: payload[8],
            elapsed_ms: read_u32_le(payload, 9)?,
            avg_power_watts: read_u16_le(payload, 13)?,
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct EventStartSync {
    pub event_id: u32,
    pub countdown_ms: u32,
    pub category: u8,
    pub flags: u8,
}

impl EventStartSync {
    pub fn encode_packet(
        &self,
        seq: u32,
        server_tick: u32,
        dst: &mut [u8],
    ) -> Result<usize, ProtocolError> {
        let total = PACKET_HEADER_LEN + EVENT_START_SYNC_PAYLOAD_LEN;
        if dst.len() < total {
            return Err(ProtocolError::BufferTooShort {
                expected: total,
                actual: dst.len(),
            });
        }

        let header = PacketHeader::new(PacketType::EventStartSync, FLAG_RELIABLE, seq, server_tick);
        header.encode_into(dst)?;

        let o = PACKET_HEADER_LEN;
        write_u32_le(dst, o, self.event_id);
        write_u32_le(dst, o + 4, self.countdown_ms);
        dst[o + 8] = self.category;
        dst[o + 9] = self.flags;
        Ok(total)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, ProtocolError> {
        if payload.len() < EVENT_START_SYNC_PAYLOAD_LEN {
            return Err(ProtocolError::BufferTooShort {
                expected: EVENT_START_SYNC_PAYLOAD_LEN,
                actual: payload.len(),
            });
        }

        Ok(Self {
            event_id: read_u32_le(payload, 0)?,
            countdown_ms: read_u32_le(payload, 4)?,
            category: payload[8],
            flags: payload[9],
        })
    }
}

#[inline]
fn write_u16_le(dst: &mut [u8], offset: usize, value: u16) {
    let bytes = value.to_le_bytes();
    dst[offset] = bytes[0];
    dst[offset + 1] = bytes[1];
}

#[inline]
fn write_i16_le(dst: &mut [u8], offset: usize, value: i16) {
    let bytes = value.to_le_bytes();
    dst[offset] = bytes[0];
    dst[offset + 1] = bytes[1];
}

#[inline]
fn write_u32_le(dst: &mut [u8], offset: usize, value: u32) {
    let bytes = value.to_le_bytes();
    dst[offset..offset + 4].copy_from_slice(&bytes);
}

#[inline]
fn write_u64_le(dst: &mut [u8], offset: usize, value: u64) {
    let bytes = value.to_le_bytes();
    dst[offset..offset + 8].copy_from_slice(&bytes);
}

#[inline]
fn read_u16_le(src: &[u8], offset: usize) -> Result<u16, ProtocolError> {
    let slice = src
        .get(offset..offset + 2)
        .ok_or(ProtocolError::BufferTooShort {
            expected: offset + 2,
            actual: src.len(),
        })?;
    Ok(u16::from_le_bytes([slice[0], slice[1]]))
}

#[inline]
fn read_i16_le(src: &[u8], offset: usize) -> Result<i16, ProtocolError> {
    let slice = src
        .get(offset..offset + 2)
        .ok_or(ProtocolError::BufferTooShort {
            expected: offset + 2,
            actual: src.len(),
        })?;
    Ok(i16::from_le_bytes([slice[0], slice[1]]))
}

#[inline]
fn read_u32_le(src: &[u8], offset: usize) -> Result<u32, ProtocolError> {
    let slice = src
        .get(offset..offset + 4)
        .ok_or(ProtocolError::BufferTooShort {
            expected: offset + 4,
            actual: src.len(),
        })?;
    Ok(u32::from_le_bytes([slice[0], slice[1], slice[2], slice[3]]))
}

#[inline]
fn read_u64_le(src: &[u8], offset: usize) -> Result<u64, ProtocolError> {
    let slice = src
        .get(offset..offset + 8)
        .ok_or(ProtocolError::BufferTooShort {
            expected: offset + 8,
            actual: src.len(),
        })?;
    Ok(u64::from_le_bytes([
        slice[0], slice[1], slice[2], slice[3], slice[4], slice[5], slice[6], slice[7],
    ]))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn client_input_tick_is_compact_and_roundtrips() -> Result<(), ProtocolError> {
        let tick = ClientInputTick {
            rider_id: RiderId(42),
            client_time_ms: 123_456,
            power_watts: 315,
            cadence_rpm: 92,
            heart_rate_bpm: 164,
            rider_flags: 0x05,
            predicted_s_cm: 1_234_567,
            predicted_d_mm: -1_250,
        };

        let mut buf = [0u8; 64];
        let written = tick.encode_packet(77, &mut buf)?;

        assert_eq!(written, 34);
        assert!(
            written < 48,
            "ClientInputTick must stay strictly < 48 bytes"
        );

        let header = PacketHeader::decode_from(&buf[..written])?;
        assert_eq!(
            header,
            PacketHeader::new(PacketType::ClientInputTick, 0, 77, 0)
        );

        let decoded = ClientInputTick::decode_payload(&buf[PACKET_HEADER_LEN..written])?;
        assert_eq!(decoded, tick);
        Ok(())
    }

    #[test]
    fn world_snapshot_100_neighbors_fits_under_2kb_and_roundtrips() -> Result<(), ProtocolError> {
        let local =
            CompactRiderState::from_metric(RiderId(1), 4321.55, -0.75, 11.42, 285, 90, 0x08);
        let mut neighbors = Vec::with_capacity(MAX_NEIGHBORS_PER_SNAPSHOT);
        for i in 0..MAX_NEIGHBORS_PER_SNAPSHOT {
            neighbors.push(CompactRiderState::from_metric(
                RiderId((i as u32) + 2),
                4300.0 + (i as f64) * 0.5,
                ((i % 5) as f32 - 2.0) * 0.5,
                11.0 + (i % 7) as f32 * 0.1,
                250 + (i as u16),
                88,
                0x08,
            ));
        }

        let mut buf = vec![0u8; MAX_SNAPSHOT_PACKET_LEN];
        let written = WorldSnapshot::encode_slice_packet(
            99,
            512,
            88,
            987_654_321,
            &local,
            &neighbors,
            &mut buf,
        )?;

        assert_eq!(written, 1643);
        assert!(written < 2048, "100-neighbor snapshot must stay < 2 KB");

        let header = PacketHeader::decode_from(&buf[..written])?;
        assert_eq!(
            header,
            PacketHeader::new(PacketType::WorldSnapshot, 0, 99, 512)
        );

        let mut decoded_neighbors = Vec::with_capacity(MAX_NEIGHBORS_PER_SNAPSHOT);
        let res = WorldSnapshot::decode_payload_into(
            &buf[PACKET_HEADER_LEN..written],
            &mut decoded_neighbors,
        )?;
        assert_eq!(res, (88, 987_654_321, local));
        assert_eq!(decoded_neighbors, neighbors);
        Ok(())
    }

    #[test]
    fn reliable_messages_roundtrip() -> Result<(), ProtocolError> {
        let hello = ClientHello {
            route_id: 3,
            preferred_aoi_limit: 80,
            rider_mass_kg_x10: 745,
            bike_mass_kg_x10: 78,
            base_cda_x1000: 320,
            is_time_trial: false,
            country_code: *b"FR",
            bike_asset_id: 101,
            jersey_asset_id: 204,
            auth_token: "dev-token-123".to_owned(),
            display_name: "Ilyas".to_owned(),
        };
        let mut buf = [0u8; 256];
        let len = hello.encode_packet(1, &mut buf)?;
        assert_eq!(
            ClientHello::decode_payload(&buf[PACKET_HEADER_LEN..len])?,
            hello
        );

        let welcome = ServerWelcome {
            assigned_rider_id: RiderId(1001),
            route_id: 3,
            track_length_cm: 1_500_000,
            server_time_ms: 42_000,
            tick_rate_hz: 5,
            aoi_limit: 80,
        };
        let len = welcome.encode_packet(2, 10, &mut buf)?;
        assert_eq!(
            ServerWelcome::decode_payload(&buf[PACKET_HEADER_LEN..len])?,
            welcome
        );

        let meta = RiderMetadataBatch {
            entries: vec![RiderMetadata {
                rider_id: RiderId(5),
                country_code: *b"BE",
                bike_asset_id: 102,
                jersey_asset_id: 205,
                display_name: "Eddy".to_owned(),
            }],
        };
        let len = meta.encode_packet(3, 11, &mut buf)?;
        assert_eq!(
            RiderMetadataBatch::decode_payload(&buf[PACKET_HEADER_LEN..len])?,
            meta
        );

        let seg = SegmentEvent {
            rider_id: RiderId(5),
            segment_id: 9,
            event_kind: 2,
            elapsed_ms: 194_500,
            avg_power_watts: 390,
        };
        let len = seg.encode_packet(4, 12, &mut buf)?;
        assert_eq!(
            SegmentEvent::decode_payload(&buf[PACKET_HEADER_LEN..len])?,
            seg
        );

        let ev = EventStartSync {
            event_id: 88,
            countdown_ms: 15_000,
            category: 2,
            flags: 0x01,
        };
        let len = ev.encode_packet(5, 13, &mut buf)?;
        assert_eq!(
            EventStartSync::decode_payload(&buf[PACKET_HEADER_LEN..len])?,
            ev
        );
        Ok(())
    }

    #[test]
    fn malformed_and_fuzzed_packets_never_panic() {
        let mut seed: u64 = 0x9E37_79B9_7F4A_7C15;
        let mut scratch = [0u8; 256];
        let mut neighbors = Vec::new();

        for iter in 0..2000u32 {
            let len = (iter as usize) % scratch.len();
            for byte in scratch.iter_mut().take(len) {
                seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1);
                *byte = (seed >> 56) as u8;
            }
            if iter % 5 == 0 && len >= PACKET_HEADER_LEN {
                scratch[0] = PROTOCOL_MAGIC[0];
                scratch[1] = PROTOCOL_MAGIC[1];
                scratch[2] = 1;
                scratch[3] = 0;
                scratch[4] = ((iter % 7) + 1) as u8;
            }

            let slice = &scratch[..len];
            if let Ok(header) = PacketHeader::decode_from(slice) {
                let payload = &slice[PACKET_HEADER_LEN..];
                let _ = match header.packet_type {
                    PacketType::ClientHello => ClientHello::decode_payload(payload).map(|_| ()),
                    PacketType::ServerWelcome => ServerWelcome::decode_payload(payload).map(|_| ()),
                    PacketType::ClientInputTick => {
                        ClientInputTick::decode_payload(payload).map(|_| ())
                    }
                    PacketType::WorldSnapshot => {
                        WorldSnapshot::decode_payload_into(payload, &mut neighbors).map(|_| ())
                    }
                    PacketType::RiderMetadataBatch => {
                        RiderMetadataBatch::decode_payload(payload).map(|_| ())
                    }
                    PacketType::SegmentEvent => SegmentEvent::decode_payload(payload).map(|_| ()),
                    PacketType::EventStartSync => {
                        EventStartSync::decode_payload(payload).map(|_| ())
                    }
                };
            }
        }
    }
}
