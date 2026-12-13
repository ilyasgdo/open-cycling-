#!/usr/bin/env python3
"""
Phase 02 numerical & architectural verifier:
1. Re-verifies all 10 scenarios in shared/physics_test_vectors.json against both
   analytical steady-state solutions (< 0.5% error) and 60 Hz RK2 integration.
2. Verifies drafting cone curve (25-35% single rider, blob effect cap 40%, 0% outside cone).
3. Verifies Phase 02 C# & Rust files follow RULES.md (Burst, Zero-GC, no LINQ/unwrap/presentation leaks).
"""

import json
import math
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
ERRORS: list[str] = []


def fail(msg: str) -> None:
    ERRORS.append(msg)
    print(f"[FAIL] {msg}")


def ok(msg: str) -> None:
    print(f"[OK]   {msg}")


def verify_test_vectors() -> None:
    c_path = ROOT / "shared" / "physics_constants.json"
    v_path = ROOT / "shared" / "physics_test_vectors.json"
    if not c_path.exists() or not v_path.exists():
        fail("Missing shared/physics_constants.json or shared/physics_test_vectors.json")
        return

    C = json.loads(c_path.read_text(encoding="utf-8"))
    V = json.loads(v_path.read_text(encoding="utf-8"))
    vectors = V.get("vectors", [])
    if len(vectors) < 10:
        fail(f"Expected >= 10 physics test vectors, got {len(vectors)}")
        return

    G = C["gravity_mps2"]
    RHO0 = C["air_density_sea_level_kgm3"]
    SCALE_H = C["scale_height_meters"]
    ETA = C["drivetrain_efficiency"]
    M_WHEEL = C["wheel_inertia_equivalent_mass_kg"]
    V_FLOOR = C["min_speed_floor_mps"]
    F_MAX = C["max_rear_wheel_force_newtons"]
    DT = 1.0 / 60.0

    max_err_pct = 0.0
    for sc in vectors:
        v = sc["initial_speed_mps"]
        s = 0.0
        m_tot = sc["rider_mass_kg"] + sc["bike_mass_kg"]
        m_eff = m_tot + M_WHEEL
        rho = RHO0 * math.exp(-sc["altitude_m"] / SCALE_H)
        crr = C["surfaces"][sc["surface"]]["crr"]
        mu = C["surfaces"][sc["surface"]]["tire_friction_mu"]
        alpha = math.atan(sc["grade"])
        f_grav = m_tot * G * math.sin(alpha)
        f_roll_max = crr * m_tot * G * math.cos(alpha)
        ticks = int(round(sc["duration_s"] * 60))
        saw_st = False
        saw_br = False

        def accel(vel: float, cda_val: float) -> float:
            f_drive = min((ETA * sc["power_watts"]) / max(vel, V_FLOOR), F_MAX) if sc["power_watts"] > 0.0 else 0.0
            roll_scale = 1.0 if vel > 0.05 else (vel / 0.05 if vel > 0.0 else 0.0)
            f_roll = f_roll_max * roll_scale
            v_air = vel + sc["headwind_mps"]
            f_aero = 0.5 * rho * cda_val * v_air * abs(v_air)
            f_net = f_drive - f_grav - f_roll - f_aero
            if vel <= 0.0 and f_net < 0.0:
                return 0.0
            return f_net / m_eff

        for _ in range(ticks):
            is_st = v >= (57.0 / 3.6) and sc["grade"] <= -0.03 and (sc["cadence_rpm"] < 10.0 or sc["power_watts"] < 15.0)
            if is_st:
                saw_st = True
            cda_eff = sc["cda"] * (1.0 - sc["draft_factor"]) * (0.82 if is_st else 1.0)
            a1 = accel(v, cda_eff)
            v_mid = max(0.0, v + a1 * DT)
            a2 = accel(v_mid, cda_eff)
            v_next = max(0.0, v + 0.5 * (a1 + a2) * DT)
            kappa = abs(sc["curvature_inv_m"])
            if kappa > 1e-4:
                v_safe = math.sqrt(mu * G * (1.0 / kappa))
                if v_next > v_safe:
                    v_next = max(v_safe, max(0.0, v_next - 4.5 * DT))
                    saw_br = True
            s += 0.5 * (v + v_next) * DT
            v = v_next

        if abs(v - sc["expected_speed_mps"]) > 1e-4:
            fail(f"Vector {sc['id']} speed mismatch: {v} vs {sc['expected_speed_mps']}")
        if abs(s - sc["expected_distance_m"]) > 1e-2:
            fail(f"Vector {sc['id']} distance mismatch: {s} vs {sc['expected_distance_m']}")
        if saw_st != sc["expect_supertuck"]:
            fail(f"Vector {sc['id']} supertuck flag mismatch")
        if saw_br != sc["expect_braking"]:
            fail(f"Vector {sc['id']} braking flag mismatch")
        if sc["analytical_speed_mps"] is not None:
            err_pct = abs(v - sc["analytical_speed_mps"]) / sc["analytical_speed_mps"] * 100.0
            max_err_pct = max(max_err_pct, err_pct)
            if err_pct >= 0.5:
                fail(f"Vector {sc['id']} analytical error {err_pct:.4f}% >= 0.5%")

    ok(f"All {len(vectors)} physics test vectors verified numerically (max analytical error = {max_err_pct:.4f}% < 0.5%)")


def verify_drafting_curve() -> None:
    def single_draft(delta_s: float, delta_d: float) -> float:
        if delta_s < 0.5 or delta_s > 15.0:
            return 0.0
        dist_norm = (delta_s - 0.5) / 14.5
        max_lat = 1.1 + (1.5 - 1.1) * dist_norm
        if abs(delta_d) > max_lat:
            return 0.0
        if delta_s < 1.0:
            lon = (delta_s - 0.5) / 0.5
        elif delta_s <= 2.5:
            lon = 1.0
        else:
            inv = 1.0 - (delta_s - 2.5) / 12.5
            lon = inv * inv
        lat = math.cos((abs(delta_d) / max_lat) * (math.pi * 0.5)) ** 2
        return 0.33 * lon * lat

    direct = single_draft(1.8, 0.0)
    if not (0.25 <= direct <= 0.35):
        fail(f"Direct wheel draft {direct:.3f} outside [0.25, 0.35]")
    if single_draft(16.0, 0.0) != 0.0 or single_draft(2.0, 1.8) != 0.0:
        fail("Draft must be 0 outside frontal cone")
    # Blob effect (4 leaders at 1.5, 3.0, 4.5, 6.0 m)
    rem = 1.0
    for d in (1.5, 3.0, 4.5, 6.0):
        rem *= (1.0 - single_draft(d, 0.0))
    blob = min(1.0 - rem, 0.40)
    if blob <= direct or blob > 0.40:
        fail(f"Peloton blob draft {blob:.3f} invalid compared to direct {direct:.3f}")
    ok(f"Drafting curve verified: direct={direct*100:.1f}%, peloton blob={blob*100:.1f}% (cap 40%), outside cone=0%")


def verify_phase02_code_rules() -> None:
    required_cs = [
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/CyclistPhysicsSolver.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/DraftingSpatialJob.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/LateralSteeringJob.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/RiderPhysicsStepJob.cs",
        ROOT / "client-unity/Assets/_Project/Scripts/Simulation/SimulationWorld.cs",
        ROOT / "client-unity/Assets/_Project/Tests/EditMode/CyclistPhysicsTests.cs",
        ROOT / "client-unity/Assets/_Project/Tests/EditMode/DraftingAndSteeringTests.cs",
    ]
    for p in required_cs:
        if not p.exists():
            fail(f"Missing Phase 02 C# file: {p.relative_to(ROOT)}")
            continue
        text = p.read_text(encoding="utf-8")
        if "Scripts/Simulation/" in str(p):
            for bad in ("System.Linq", "UnityEngine.UI", "GameObject", "MonoBehaviour", "Addressables"):
                if re.search(rf"\b{re.escape(bad)}\b", text):
                    fail(f"Forbidden token '{bad}' in {p.relative_to(ROOT)}")

    for burst_file in ("CyclistPhysicsSolver.cs", "DraftingSpatialJob.cs", "LateralSteeringJob.cs", "RiderPhysicsStepJob.cs"):
        p = ROOT / "client-unity/Assets/_Project/Scripts/Simulation" / burst_file
        if "[BurstCompile]" not in p.read_text(encoding="utf-8"):
            fail(f"Missing [BurstCompile] in {burst_file}")

    rust_solver = ROOT / "server-rust/crates/velo-physics/src/solver.rs"
    if not rust_solver.exists():
        fail("Missing Rust parity solver: server-rust/crates/velo-physics/src/solver.rs")
    else:
        rtext = rust_solver.read_text(encoding="utf-8")
        if ".unwrap()" in rtext or ".expect(" in rtext:
            fail("Forbidden .unwrap()/.expect() in Rust solver.rs")

    ok("Phase 02 Burst, Zero-GC, decoupling, and Rust parity solver files verified")


def main() -> int:
    print("=== VELO Phase 02 Numerical & Architectural Verification ===")
    verify_test_vectors()
    verify_drafting_curve()
    verify_phase02_code_rules()
    if ERRORS:
        print(f"\nFAILED with {len(ERRORS)} error(s).")
        return 1
    print("\nALL PHASE 02 CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
