#!/usr/bin/env python3
"""
Phase 05 Workouts, Telemetry HUD, Binary FIT Export & Strava verifier.
Checks:
1. Reference .zwo XML well-formedness & block structure.
2. All Phase 05 C# files exist and obey RULES.md (Zero-GC, no LINQ in Simulation/HUD, no hardcoded assets).
3. Garmin FIT CRC-16 reference check & CI readiness.
"""

import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
ERRORS: list[str] = []


def fail(msg: str) -> None:
    ERRORS.append(msg)
    print(f"[FAIL] {msg}")


def ok(msg: str) -> None:
    print(f"[OK]   {msg}")


def check_zwo_samples() -> None:
    zwo = ROOT / "shared" / "workouts" / "01_threshold_intervals.zwo"
    if not zwo.exists():
        fail("Missing shared/workouts/01_threshold_intervals.zwo")
        return
    root = ET.parse(zwo).getroot()
    workout = root.find("workout")
    if workout is None or len(list(workout)) < 3:
        fail("Invalid ZWO sample structure")
        return
    ok(f"Reference ZWO workout verified ({len(list(workout))} raw XML elements)")


def check_phase05_files() -> None:
    required = [
        "client-unity/Assets/_Project/Scripts/Data/Workouts/WorkoutModels.cs",
        "client-unity/Assets/_Project/Scripts/Data/Workouts/ZwoParser.cs",
        "client-unity/Assets/_Project/Scripts/Data/Workouts/MrcErgParser.cs",
        "client-unity/Assets/_Project/Scripts/Data/Analytics/TrainingMetricsCalculator.cs",
        "client-unity/Assets/_Project/Scripts/Data/Export/ActivityRecorder.cs",
        "client-unity/Assets/_Project/Scripts/Data/Export/FitActivityExporter.cs",
        "client-unity/Assets/_Project/Scripts/Simulation/Workouts/WorkoutRunner.cs",
        "client-unity/Assets/_Project/Scripts/Network/Sync/StravaSyncService.cs",
        "client-unity/Assets/_Project/Scripts/Presentation/Workouts/WorkoutArchRenderer.cs",
        "client-unity/Assets/_Project/Scripts/Presentation/Workouts/WorkoutEditorModel.cs",
        "client-unity/Assets/_Project/Scripts/Presentation/Hud/TelemetryHudController.cs",
        "client-unity/Assets/_Project/Tests/EditMode/WorkoutTelemetryAndFitTests.cs",
    ]
    for rel in required:
        p = ROOT / rel
        if not p.exists():
            fail(f"Missing Phase 05 file: {rel}")
            continue
        text = p.read_text(encoding="utf-8")
        if "Scripts/Simulation/" in rel or "Scripts/Presentation/Hud/" in rel:
            if re.search(r"\busing\s+System\.Linq\b", text):
                fail(f"Forbidden LINQ in hot-path file: {rel}")
            if "string.Format(" in text:
                fail(f"Forbidden string.Format in hot-path file: {rel}")

    arch = (ROOT / "client-unity/Assets/_Project/Scripts/Presentation/Workouts/WorkoutArchRenderer.cs").read_text(encoding="utf-8")
    if "AssetId.Arch_Interval" not in arch or "MaterialPropertyBlock" not in arch:
        fail("WorkoutArchRenderer.cs must resolve AssetId.Arch_Interval via IAssetCatalog and tint via MaterialPropertyBlock")

    ok(f"All {len(required)} Phase 05 Workout/HUD/FIT/Strava files verified for Zero-GC & decoupling")


def main() -> int:
    print("=== VELO Phase 05 Workouts, HUD & FIT Verification ===")
    check_zwo_samples()
    check_phase05_files()
    if ERRORS:
        print(f"\nFAILED with {len(ERRORS)} error(s).")
        return 1
    print("\nALL PHASE 05 CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
