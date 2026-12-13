#!/usr/bin/env python3
"""Static architectural, protocol parity, and Zero-GC guardrails for Phase 06."""

from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parent.parent

REQUIRED_FILES = [
    "shared/protocol/v1.md",
    "server-rust/Dockerfile",
    "server-rust/crates/velo-protocol/src/lib.rs",
    "server-rust/crates/velo-aoi/src/lib.rs",
    "server-rust/crates/velo-server/src/lib.rs",
    "server-rust/crates/velo-server/src/main.rs",
    "server-rust/crates/velo-server/src/route_profile.rs",
    "server-rust/crates/velo-server/src/anti_cheat.rs",
    "server-rust/crates/velo-server/src/metrics.rs",
    "server-rust/crates/velo-server/src/world.rs",
    "server-rust/crates/velo-server/src/transport.rs",
    "server-rust/crates/velo-loadgen/Cargo.toml",
    "server-rust/crates/velo-loadgen/src/main.rs",
    "client-unity/Assets/_Project/Scripts/Network/IMultiplayerTransport.cs",
    "client-unity/Assets/_Project/Scripts/Network/Protocol/VeloProtocolV1.cs",
    "client-unity/Assets/_Project/Scripts/Network/Transport/SpscRingBuffer.cs",
    "client-unity/Assets/_Project/Scripts/Network/Transport/NetworkClient.cs",
    "client-unity/Assets/_Project/Scripts/Network/Transport/SimulatedNetworkTransport.cs",
    "client-unity/Assets/_Project/Scripts/Network/Reconciliation/LocalRiderReconciler.cs",
    "client-unity/Assets/_Project/Scripts/Network/Interpolation/RemoteRiderInterpolationJob.cs",
    "client-unity/Assets/_Project/Scripts/Network/Interpolation/MultiplayerWorldView.cs",
    "client-unity/Assets/_Project/Tests/EditMode/MultiplayerProtocolAndInterpolationTests.cs",
    "client-unity/Assets/_Project/Tests/PlayMode/MultiplayerPlayModeTests.cs",
]

RUST_PROD_FILES = [
    "server-rust/crates/velo-protocol/src/lib.rs",
    "server-rust/crates/velo-aoi/src/lib.rs",
    "server-rust/crates/velo-server/src/route_profile.rs",
    "server-rust/crates/velo-server/src/anti_cheat.rs",
    "server-rust/crates/velo-server/src/metrics.rs",
    "server-rust/crates/velo-server/src/world.rs",
    "server-rust/crates/velo-server/src/transport.rs",
    "server-rust/crates/velo-server/src/main.rs",
    "server-rust/crates/velo-loadgen/src/main.rs",
]

CS_HOT_LOOP_FILES = [
    "client-unity/Assets/_Project/Scripts/Network/Protocol/VeloProtocolV1.cs",
    "client-unity/Assets/_Project/Scripts/Network/Reconciliation/LocalRiderReconciler.cs",
    "client-unity/Assets/_Project/Scripts/Network/Interpolation/RemoteRiderInterpolationJob.cs",
    "client-unity/Assets/_Project/Scripts/Network/Interpolation/MultiplayerWorldView.cs",
]


def main() -> int:
    errors: list[str] = []

    for rel in REQUIRED_FILES:
        if not (ROOT / rel).is_file():
            errors.append(f"Missing required Phase 06 file: {rel}")

    # Verify zero unwrap/expect/panic/unsafe in Rust production code (before #[cfg(test)])
    for rel in RUST_PROD_FILES:
        path = ROOT / rel
        if not path.is_file():
            continue
        text = path.read_text(encoding="utf-8")
        prod_part = text.split("#[cfg(test)]")[0]
        for forbidden in [".unwrap()", ".expect(", "panic!(", "unsafe {"]:
            if forbidden in prod_part:
                errors.append(f"Forbidden Rust prod construct `{forbidden}` in {rel}")

    # Verify zero LINQ or string.Format in C# network hot loops
    for rel in CS_HOT_LOOP_FILES:
        path = ROOT / rel
        if not path.is_file():
            continue
        text = path.read_text(encoding="utf-8")
        if "using System.Linq;" in text:
            errors.append(f"Forbidden LINQ in hot-path C# file: {rel}")
        if "string.Format(" in text:
            errors.append(f"Forbidden string.Format in hot-path C# file: {rel}")
        if re.search(r"Velo\.Presentation", text):
            errors.append(f"Velo.Network must never depend on Velo.Presentation: {rel}")

    # Verify BurstCompile on RemoteRiderInterpolationJob
    interp_path = ROOT / "client-unity/Assets/_Project/Scripts/Network/Interpolation/RemoteRiderInterpolationJob.cs"
    if interp_path.is_file():
        interp_text = interp_path.read_text(encoding="utf-8")
        if "[BurstCompile]" not in interp_text or "IJobParallelFor" not in interp_text:
            errors.append("RemoteRiderInterpolationJob must be [BurstCompile] IJobParallelFor")

    if errors:
        print("Phase 06 verification FAILED:")
        for e in errors:
            print(f"  - {e}")
        return 1

    print(f"Phase 06 static verification PASSED ({len(REQUIRED_FILES)} files checked, 0 Rust unwrap/panic/unsafe, 0 C# hot-path LINQ/Presentation deps).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
