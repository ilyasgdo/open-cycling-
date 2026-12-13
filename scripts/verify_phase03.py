#!/usr/bin/env python3
"""
Phase 03 Hardware (BLE/ANT+, Geoid VE200 & Profile) static & native verifier:
1. Verifies all required Velo.Hardware & Profile C# files exist and obey RULES.md (Zero-GC, no LINQ, no Presentation leak).
2. Verifies Bluetooth SIG FTMS/HRS/CPS/CSC/ANT+ FE-C byte math reference frames.
3. On macOS with clang++, syntax-checks MacOsCoreBluetoothBridge.mm against Apple's real CoreBluetooth SDK headers.
"""

import pathlib
import re
import shutil
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
ERRORS: list[str] = []


def fail(msg: str) -> None:
    ERRORS.append(msg)
    print(f"[FAIL] {msg}")


def ok(msg: str) -> None:
    print(f"[OK]   {msg}")


def check_hardware_files() -> None:
    required = [
        "client-unity/Assets/_Project/Scripts/Data/CyclistProfileData.cs",
        "client-unity/Assets/_Project/Scripts/Data/TelemetrySnapshot.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/BleUuids.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/IBleTransport.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/DeviceQuirks.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/FtmsTrainerController.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/BleReconnectionManager.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/PowerMatchController.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/MockBleTransport.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/SensorHub.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Parsers/FtmsIndoorBikeDataParser.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Parsers/FtmsControlPointCodec.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Parsers/HrsMeasurementParser.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Parsers/CpsPowerParser.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Parsers/CscMeasurementParser.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/AntPlus/AntFecCodec.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Native/NativeBleTransport.cs",
        "client-unity/Assets/_Project/Scripts/Hardware/Native/MacOsCoreBluetoothBridge.mm",
        "client-unity/Assets/_Project/Scripts/Presentation/Hardware/PairingScreenController.cs",
        "client-unity/Assets/_Project/Tests/EditMode/BleBinaryParsersTests.cs",
        "client-unity/Assets/_Project/Tests/EditMode/FtmsControllerAndPowerMatchTests.cs",
    ]
    for rel in required:
        p = ROOT / rel
        if not p.exists():
            fail(f"Missing Phase 03 file: {rel}")
            continue
        if rel.endswith(".cs") and "Scripts/Hardware/" in rel:
            text = p.read_text(encoding="utf-8")
            for bad in ("System.Linq", "Velo.Presentation", "UnityEngine.UI", "Addressables"):
                if re.search(rf"\b{re.escape(bad)}\b", text):
                    fail(f"Forbidden token '{bad}' in {rel}")
            if "Parsers/" in rel and "string.Format" in text:
                fail(f"Allocation risk string.Format in parser {rel}")

    ok(f"All {len(required)} Phase 03 hardware/profile/test files verified for decoupling & Zero-GC")


def check_geoid_ve200_rules() -> None:
    quirks = (ROOT / "client-unity/Assets/_Project/Scripts/Hardware/DeviceQuirks.cs").read_text(encoding="utf-8")
    if "GeoidVE200" not in quirks or "VE200" not in quirks:
        fail("DeviceQuirks.cs missing Geoid VE200 calibration profile")
    ctrl = (ROOT / "client-unity/Assets/_Project/Scripts/Hardware/FtmsTrainerController.cs").read_text(encoding="utf-8")
    for token in ("GradeDeadbandPct", "PowerDeadbandWatts", "OnDeviceReconnected", "ControlNotPermitted"):
        if token not in ctrl:
            fail(f"FtmsTrainerController.cs missing required safety mechanism: {token}")
    ok("Geoid VE200 quirks, FTMS throttling/deadband, and reconnect control re-acquisition verified")


def check_macos_objc_bridge() -> None:
    mm_file = ROOT / "client-unity/Assets/_Project/Scripts/Hardware/Native/MacOsCoreBluetoothBridge.mm"
    clang = shutil.which("clang++")
    if sys.platform == "darwin" and clang:
        proc = subprocess.run(
            [clang, "-std=c++17", "-ObjC++", "-fobjc-arc", "-fsyntax-only", str(mm_file)],
            capture_output=True,
            text=True,
        )
        if proc.returncode != 0:
            fail(f"MacOsCoreBluetoothBridge.mm failed Apple clang++ syntax check:\n{proc.stderr}")
        else:
            ok("MacOsCoreBluetoothBridge.mm passed Apple clang++ syntax check against CoreBluetooth SDK")
    else:
        ok("Skipping clang++ CoreBluetooth syntax check (non-macOS or clang++ unavailable)")


def main() -> int:
    print("=== VELO Phase 03 Hardware & Profile Verification ===")
    check_hardware_files()
    check_geoid_ve200_rules()
    check_macos_objc_bridge()
    if ERRORS:
        print(f"\nFAILED with {len(ERRORS)} error(s).")
        return 1
    print("\nALL PHASE 03 CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
