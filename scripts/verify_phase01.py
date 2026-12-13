#!/usr/bin/env python3
"""
Static architectural, decoupling, Zero-GC, and workspace verifier for VELO Phase 01.
Runs without Unity Editor or Rust installed to enforce RULES.md invariants early.
"""

import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
ERRORS: list[str] = []
WARNINGS: list[str] = []


def fail(msg: str) -> None:
    ERRORS.append(msg)
    print(f"[FAIL] {msg}")


def ok(msg: str) -> None:
    print(f"[OK]   {msg}")


def check_physics_constants() -> None:
    path = ROOT / "shared" / "physics_constants.json"
    if not path.exists():
        fail("Missing shared/physics_constants.json")
        return
    data = json.loads(path.read_text(encoding="utf-8"))
    required_keys = [
        "schema_version", "fixed_dt_seconds", "fixed_hz", "gravity_mps2",
        "air_density_sea_level_kgm3", "drivetrain_efficiency", "surfaces", "drafting", "supertuck"
    ]
    for k in required_keys:
        if k not in data:
            fail(f"shared/physics_constants.json missing key: {k}")
    if data.get("fixed_hz") != 60:
        fail("shared/physics_constants.json fixed_hz must be 60")
    for surf in ("asphalt", "cobblestone", "gravel", "dirt"):
        if surf not in data.get("surfaces", {}):
            fail(f"shared/physics_constants.json missing surface: {surf}")
    ok("shared/physics_constants.json schema & values verified")


def check_asmdef_decoupling() -> None:
    scripts_root = ROOT / "client-unity" / "Assets" / "_Project" / "Scripts"
    expected_asmdefs = {
        "Data/Velo.Core.Data.asmdef": {"forbidden": ["Velo.Presentation", "Unity.Addressables", "UnityEngine.UI", "Unity.TextMeshPro"], "no_engine": True},
        "Simulation/Velo.Core.Simulation.asmdef": {"forbidden": ["Velo.Presentation", "Unity.Addressables", "Unity.RenderPipelines.Universal.Runtime", "UnityEngine.UI", "Unity.TextMeshPro"], "no_engine": False},
        "Hardware/Velo.Hardware.asmdef": {"forbidden": ["Velo.Presentation"], "no_engine": False},
        "Network/Velo.Network.asmdef": {"forbidden": ["Velo.Presentation", "Unity.Addressables"], "no_engine": False},
        "Procedural/Velo.Procedural.asmdef": {"forbidden": ["Velo.Presentation", "Unity.Addressables"], "no_engine": False},
        "Presentation/Velo.Presentation.asmdef": {"forbidden": [], "no_engine": False},
    }

    for rel, rules in expected_asmdefs.items():
        p = scripts_root / rel
        if not p.exists():
            fail(f"Missing asmdef: {rel}")
            continue
        cfg = json.loads(p.read_text(encoding="utf-8"))
        refs = cfg.get("references", [])
        for bad in rules["forbidden"]:
            if bad in refs:
                fail(f"{rel} has forbidden reference: {bad}")
        if rules["no_engine"] and not cfg.get("noEngineReferences", False):
            fail(f"{rel} must set noEngineReferences=true")
    ok("All 6 core Unity .asmdef files verified for strict unidirectional decoupling")

    # Source-level decoupling check in Data & Simulation
    for folder in ("Data", "Simulation"):
        for cs in (scripts_root / folder).rglob("*.cs"):
            content = cs.read_text(encoding="utf-8")
            for forbidden_token in ("UnityEngine.UI", "Addressables", "MonoBehaviour", "GameObject", "Transform", "MeshRenderer", "System.Linq"):
                if re.search(rf"\b{re.escape(forbidden_token)}\b", content):
                    fail(f"Forbidden token '{forbidden_token}' found in {cs.relative_to(ROOT)}")
    ok("Velo.Core.Data & Velo.Core.Simulation source files verified free of rendering/UI/LINQ references")


def check_hot_paths_zero_gc() -> None:
    hot_files = [
        ROOT / "client-unity/Assets/_Project/Scripts/Data/ZeroGcTextFormatter.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/FixedStepRunner.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/SimulationWorld.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Presentation/Pooling/RiderVisualObserver.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Presentation/Pooling/RiderVisualPool.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Presentation/Instancing/InstancedPropBatcher.cs",
    ]
    for path in hot_files:
        if not path.exists():
            fail(f"Missing hot-path file: {path.relative_to(ROOT)}")
            continue
        text = path.read_text(encoding="utf-8")
        if re.search(r"\busing\s+System\.Linq\b", text):
            fail(f"LINQ imported in hot-path file: {path.relative_to(ROOT)}")
        if re.search(r"\bstring\.Format\s*\(", text):
            fail(f"string.Format found in hot-path file: {path.relative_to(ROOT)}")
    ok("Hot-path runtime files checked for LINQ / string.Format allocations")


def check_asset_id_enum() -> None:
    path = ROOT / "client-unity/Assets/_Project/Scripts/Data/AssetId.cs"
    text = path.read_text(encoding="utf-8")
    enum_entries = re.findall(r"^\s+([A-Za-z0-9_]+)\s*=\s*(\d+)", text, re.M)
    count_match = re.search(r"public const int Count = (\d+);", text)
    if not count_match:
        fail("AssetIdMetadata.Count constant not found")
        return
    declared_count = int(count_match.group(1))
    if len(enum_entries) != declared_count:
        fail(f"AssetId enum count mismatch: {len(enum_entries)} entries vs Count={declared_count}")
    else:
        ok(f"AssetId enum integrity verified ({declared_count} logical IDs)")


def check_rust_workspace() -> None:
    cargo_toml = ROOT / "server-rust" / "Cargo.toml"
    if not cargo_toml.exists():
        fail("Missing server-rust/Cargo.toml")
        return
    text = cargo_toml.read_text(encoding="utf-8")
    for lint in ('unwrap_used = "deny"', 'expect_used = "deny"', 'panic = "deny"'):
        if lint not in text:
            fail(f"server-rust/Cargo.toml missing required clippy lint: {lint}")

    crates = ["velo-protocol", "velo-physics", "velo-aoi", "velo-bots", "velo-server"]
    for crate in crates:
        crate_dir = ROOT / "server-rust" / "crates" / crate
        if not (crate_dir / "Cargo.toml").exists():
            fail(f"Missing crate Cargo.toml: {crate}")
        for rs in crate_dir.rglob("*.rs"):
            rs_text = rs.read_text(encoding="utf-8")
            # Ensure no .unwrap() or .expect() in production Rust source
            if ".unwrap()" in rs_text or ".expect(" in rs_text:
                fail(f"Forbidden .unwrap()/.expect() found in {rs.relative_to(ROOT)}")
    ok("Rust workspace structure & anti-panic/unwrap rules verified across all 5 crates")


def check_unity_manifest() -> None:
    manifest = ROOT / "client-unity" / "Packages" / "manifest.json"
    if not manifest.exists():
        fail("Missing client-unity/Packages/manifest.json")
        return
    deps = json.loads(manifest.read_text(encoding="utf-8")).get("dependencies", {})
    required_pkgs = [
        "com.unity.render-pipelines.universal",
        "com.unity.burst",
        "com.unity.collections",
        "com.unity.mathematics",
        "com.unity.addressables",
        "com.unity.test-framework",
        "com.unity.ugui",
    ]
    for pkg in required_pkgs:
        if pkg not in deps:
            fail(f"Unity manifest.json missing package: {pkg}")
    ok("Unity URP manifest.json verified with all required UPM packages")


def main() -> int:
    print("=== VELO Phase 01 Static Architectural Verification ===")
    check_physics_constants()
    check_unity_manifest()
    check_asmdef_decoupling()
    check_hot_paths_zero_gc()
    check_asset_id_enum()
    check_rust_workspace()

    if ERRORS:
        print(f"\nFAILED with {len(ERRORS)} error(s).")
        return 1
    print("\nALL STATIC PHASE 01 CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
