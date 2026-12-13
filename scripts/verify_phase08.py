#!/usr/bin/env python3
"""Static architectural & Theme v2 Addressables verification for Phase 08."""

from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent.parent

REQUIRED_FILES = [
    "client-unity/Assets/_Project/Scripts/Presentation/Quality/GraphicsProfileSelector.cs",
    "client-unity/Assets/_Project/Scripts/Presentation/Sandbox/MainRideController.cs",
    "client-unity/Assets/_Project/Scripts/Editor/VeloPhase08SetupMenu.cs",
    "client-unity/Assets/_Project/Tests/PlayMode/ThemeV2SwapAndMainRidePlayModeTests.cs",
    "client-unity/Assets/_Project/Scenes/MainRide.unity",
    "client-unity/Assets/_Project/Addressables/Theme_v2_Photoreal/Catalog_Theme_v2_Photoreal.asset",
    "client-unity/Assets/_Project/Addressables/Theme_v2_Photoreal/LightingProfile_Theme_v2_Photoreal.asset",
    "docs/USER_GUIDE.md",
    "docs/OPS_RUNBOOK.md",
    "scripts/build_release.sh",
]

BUSINESS_DIRS = [
    "client-unity/Assets/_Project/Scripts/Data",
    "client-unity/Assets/_Project/Scripts/Simulation",
    "client-unity/Assets/_Project/Scripts/Hardware",
    "client-unity/Assets/_Project/Scripts/Network",
    "client-unity/Assets/_Project/Scripts/Procedural",
]


def main() -> int:
    errors: list[str] = []

    for rel in REQUIRED_FILES:
        if not (ROOT / rel).is_file():
            errors.append(f"Missing required Phase 08 file: {rel}")

    # Verify Theme_v2_Photoreal maps all 22 PBR materials & procedural textures
    v2_root = ROOT / "client-unity/Assets/_Project/Addressables/Theme_v2_Photoreal"
    if v2_root.is_dir():
        mats = list((v2_root / "Materials").glob("*.mat"))
        texs = list((v2_root / "Textures").glob("*.png"))
        if len(mats) < 22:
            errors.append(f"Theme_v2_Photoreal expected 22 PBR materials, found {len(mats)}")
        if len(texs) < 6:
            errors.append(f"Theme_v2_Photoreal expected >= 6 PBR textures, found {len(texs)}")

    # Prove ZERO references to Theme_v2_Photoreal inside business logic assemblies
    for rel_dir in BUSINESS_DIRS:
        d = ROOT / rel_dir
        if not d.is_dir():
            continue
        for cs in d.rglob("*.cs"):
            txt = cs.read_text(encoding="utf-8")
            if "Theme_v2_Photoreal" in txt or "theme_v2_photoreal" in txt:
                errors.append(f"Business logic must NEVER reference Theme_v2_Photoreal: {cs.relative_to(ROOT)}")

    if errors:
        print("Phase 08 verification FAILED:")
        for e in errors:
            print(f"  - {e}")
        return 1

    print(f"Phase 08 static verification PASSED ({len(REQUIRED_FILES)} files, 22 PBR materials + 6 textures in Theme_v2_Photoreal, 0 business-logic theme coupling).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
