#!/usr/bin/env python3
"""Static architectural, JSON schema, and Zero-GC guardrails for Phase 07."""

import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent.parent

REQUIRED_FILES = [
    "shared/gear_catalog.json",
    "shared/segments.json",
    "server-rust/crates/velo-bots/src/lib.rs",
    "server-rust/crates/velo-server/src/segments.rs",
    "server-rust/crates/velo-server/src/events.rs",
    "client-unity/Assets/_Project/Scripts/Data/Gamification/GamificationModels.cs",
    "client-unity/Assets/_Project/Scripts/Simulation/Gamification/SegmentTimerEngine.cs",
    "client-unity/Assets/_Project/Scripts/Simulation/Gamification/ProgressionAndGarageService.cs",
    "client-unity/Assets/_Project/Scripts/Presentation/Gamification/SegmentAndPacerVisualController.cs",
    "client-unity/Assets/_Project/Tests/EditMode/GamificationAndGarageTests.cs",
]

RUST_PROD_FILES = [
    "server-rust/crates/velo-bots/src/lib.rs",
    "server-rust/crates/velo-server/src/segments.rs",
    "server-rust/crates/velo-server/src/events.rs",
]

CS_HOT_FILES = [
    "client-unity/Assets/_Project/Scripts/Data/Gamification/GamificationModels.cs",
    "client-unity/Assets/_Project/Scripts/Simulation/Gamification/SegmentTimerEngine.cs",
    "client-unity/Assets/_Project/Scripts/Simulation/Gamification/ProgressionAndGarageService.cs",
    "client-unity/Assets/_Project/Scripts/Presentation/Gamification/SegmentAndPacerVisualController.cs",
]


def main() -> int:
    errors: list[str] = []

    for rel in REQUIRED_FILES:
        if not (ROOT / rel).is_file():
            errors.append(f"Missing required Phase 07 file: {rel}")

    # Validate shared JSON catalogs
    gear_path = ROOT / "shared/gear_catalog.json"
    if gear_path.is_file():
        gear = json.loads(gear_path.read_text(encoding="utf-8"))
        items = gear.get("items", [])
        if len(items) < 6:
            errors.append(f"Expected >= 6 gear items in gear_catalog.json, got {len(items)}")

    seg_path = ROOT / "shared/segments.json"
    if seg_path.is_file():
        segs = json.loads(seg_path.read_text(encoding="utf-8"))
        if len(segs.get("segments", [])) < 3:
            errors.append("Expected >= 3 reference segments in segments.json")

    # Zero unwrap/expect/panic/unsafe in Rust prod code
    for rel in RUST_PROD_FILES:
        path = ROOT / rel
        if not path.is_file():
            continue
        prod = path.read_text(encoding="utf-8").split("#[cfg(test)]")[0]
        for bad in [".unwrap()", ".expect(", "panic!(", "unsafe {"]:
            if bad in prod:
                errors.append(f"Forbidden Rust prod construct `{bad}` in {rel}")

    # Zero LINQ / string.Format / UnityEngine in Data
    for rel in CS_HOT_FILES:
        path = ROOT / rel
        if not path.is_file():
            continue
        txt = path.read_text(encoding="utf-8")
        if "using System.Linq;" in txt:
            errors.append(f"Forbidden LINQ in {rel}")
        if "string.Format(" in txt:
            errors.append(f"Forbidden string.Format in {rel}")
        if rel.startswith("client-unity/Assets/_Project/Scripts/Data/") and "using UnityEngine" in txt:
            errors.append(f"Velo.Core.Data must not reference UnityEngine: {rel}")

    if errors:
        print("Phase 07 verification FAILED:")
        for e in errors:
            print(f"  - {e}")
        return 1

    print(f"Phase 07 static verification PASSED ({len(REQUIRED_FILES)} files, gear & segment JSON valid, 0 Rust unwrap/panic, 0 C# hot-path LINQ).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
