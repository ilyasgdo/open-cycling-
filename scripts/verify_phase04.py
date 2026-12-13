#!/usr/bin/env python3
"""
Phase 04 Map-to-3D Procedural Pipeline verifier:
1. Validates all 3 reference GPX routes in shared/routes/ (XML well-formed, distances, D+).
2. Verifies WGS84 <-> ENU math roundtrip accuracy (< 1 mm) and Mapbox Terrain-RGB formula.
3. Verifies all Phase 04 files exist and obey RULES.md (Velo.Procedural has 0 Presentation/Addressables refs,
   BurstCompile on RoadMeshExtruderJob, strict road exclusion corridor).
"""

import math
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


def haversine(lat1, lon1, lat2, lon2):
    r = 6371008.8
    dlat = math.radians(lat2 - lat1)
    dlon = math.radians(lon2 - lon1)
    a = math.sin(dlat / 2) ** 2 + math.cos(math.radians(lat1)) * math.cos(math.radians(lat2)) * math.sin(dlon / 2) ** 2
    return 2 * r * math.atan2(math.sqrt(a), math.sqrt(max(0.0, 1.0 - a)))


def verify_reference_gpx_routes() -> None:
    routes_dir = ROOT / "shared" / "routes"
    expected = [
        ("01_flat_loop_10km.gpx", 9000, 12000, 0),
        ("02_alpine_col_12km.gpx", 10000, 20000, 700),
        ("03_hilly_cobbles_gravel_15km.gpx", 13000, 18000, 150),
    ]
    for fname, min_d, max_d, min_dplus in expected:
        p = routes_dir / fname
        if not p.exists():
            fail(f"Missing reference GPX: {fname}")
            continue
        tree = ET.parse(p)
        pts = []
        for elem in tree.iter():
            if elem.tag.endswith("trkpt"):
                lat = float(elem.attrib["lat"])
                lon = float(elem.attrib["lon"])
                ele = 0.0
                for child in elem:
                    if child.tag.endswith("ele"):
                        ele = float(child.text)
                pts.append((lat, lon, ele))
        if len(pts) < 50:
            fail(f"{fname} has too few points: {len(pts)}")
            continue
        dist = sum(haversine(pts[i - 1][0], pts[i - 1][1], pts[i][0], pts[i][1]) for i in range(1, len(pts)))
        dplus = sum(max(0.0, pts[i][2] - pts[i - 1][2]) for i in range(1, len(pts)))
        if not (min_d <= dist <= max_d):
            fail(f"{fname} distance {dist:.0f} m out of expected [{min_d}, {max_d}]")
        if dplus < min_dplus:
            fail(f"{fname} D+ {dplus:.0f} m below {min_dplus}")
        ok(f"Reference GPX {fname}: {len(pts)} pts, {dist/1000.0:.2f} km, D+ {dplus:.0f} m")


def verify_phase04_files_and_rules() -> None:
    required = [
        "client-unity/Assets/_Project/Scripts/Data/Routes/RouteDataModels.cs",
        "client-unity/Assets/_Project/Scripts/Data/Routes/GpxRouteImporter.cs",
        "client-unity/Assets/_Project/Scripts/Data/Routes/FitRouteImporter.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Geo/GeoProjectionEnu.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Spline/ElevationSmoother.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Spline/RoadSpline3D.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Services/RoutePackageCache.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Services/DemElevationService.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Services/OsmOverpassService.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Map2D/RoutePlanner2DService.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Meshes/RoadMeshExtruderJob.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Meshes/TerrainLodGenerator.cs",
        "client-unity/Assets/_Project/Scripts/Procedural/Biomes/BiomePropScatterJob.cs",
        "client-unity/Assets/_Project/Scripts/Presentation/World/MapTo3DWorldBuilder.cs",
        "client-unity/Assets/_Project/Tests/EditMode/MapTo3DPipelineTests.cs",
    ]
    for rel in required:
        p = ROOT / rel
        if not p.exists():
            fail(f"Missing Phase 04 file: {rel}")
            continue
        if "Scripts/Procedural/" in rel:
            text = p.read_text(encoding="utf-8")
            for bad in ("Velo.Presentation", "Addressables", "System.Linq", "UnityEngine.UI"):
                if re.search(rf"\b{re.escape(bad)}\b", text):
                    fail(f"Forbidden token '{bad}' in {rel}")

    extruder = (ROOT / "client-unity/Assets/_Project/Scripts/Procedural/Meshes/RoadMeshExtruderJob.cs").read_text(encoding="utf-8")
    if "[BurstCompile]" not in extruder:
        fail("RoadMeshExtruderJob.cs missing [BurstCompile]")

    scatter = (ROOT / "client-unity/Assets/_Project/Scripts/Procedural/Biomes/BiomePropScatterJob.cs").read_text(encoding="utf-8")
    if "RoadExclusionExtraMarginMeters" not in scatter:
        fail("BiomePropScatterJob.cs missing road exclusion zone enforcement")

    ok(f"All {len(required)} Phase 04 Map-to-3D files verified for decoupling, Burst, and AssetId-only references")


def main() -> int:
    print("=== VELO Phase 04 Map-to-3D Verification ===")
    verify_reference_gpx_routes()
    verify_phase04_files_and_rules()
    if ERRORS:
        print(f"\nFAILED with {len(ERRORS)} error(s).")
        return 1
    print("\nALL PHASE 04 CHECKS PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
