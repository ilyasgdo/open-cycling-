#!/usr/bin/env python3
"""Downloads real CC0 game-ready 3D models (FBX) & PBR foliage/architecture textures
from Poly Haven directly into VELO's CustomModels/ and Theme_v2_Photoreal/Textures/.

All downloaded assets are CC0 (Public Domain) via https://polyhaven.com/license.
"""

from __future__ import annotations

import json
import os
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CUSTOM_ROOT = ROOT / "client-unity/Assets/_Project/CustomModels"
TEX_ROOT = ROOT / "client-unity/Assets/_Project/Addressables/Theme_v2_Photoreal/Textures"
USER_AGENT = "VELO-AssetFetcher/1.0 (+https://polyhaven.com)"


def fetch_json(url: str) -> dict:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=20) as resp:
        return json.load(resp)


def download_file(url: str, dest: Path) -> bool:
    dest.parent.mkdir(parents=True, exist_ok=True)
    if dest.exists() and dest.stat().st_size > 1024:
        print(f"  [CACHE] {dest.relative_to(ROOT)}")
        return True
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(req, timeout=45) as resp:
            data = resp.read()
        dest.write_bytes(data)
        print(f"  [OK]    {dest.relative_to(ROOT)} ({len(data) // 1024} KB)")
        return True
    except Exception as exc:
        print(f"  [WARN]  Failed {url}: {exc}")
        return False


def download_polyhaven_fbx(asset_id: str, dest_dir: Path, max_textures: int = 8) -> None:
    print(f"=== Downloading CC0 3D Model: {asset_id} -> {dest_dir.relative_to(ROOT)} ===")
    files = fetch_json(f"https://api.polyhaven.com/files/{asset_id}")
    fbx_node = files.get("fbx", {}).get("1k", {}).get("fbx", {})
    fbx_url = fbx_node.get("url")
    if not fbx_url:
        print(f"  [WARN] No 1k FBX for {asset_id}")
        return

    download_file(fbx_url, dest_dir / f"{asset_id}.fbx")

    # Download diffuse/albedo + normal/roughness PNG/JPG textures (skip heavy EXR files so Unity imports fast)
    includes = fbx_node.get("include", {})
    count = 0
    for rel_path, info in includes.items():
        if count >= max_textures:
            break
        lower = rel_path.lower()
        if lower.endswith(".exr"):
            continue
        url = info.get("url")
        if url:
            download_file(url, dest_dir / rel_path)
            count += 1


def download_polyhaven_model_textures(asset_id: str, wanted_suffixes: dict[str, str]) -> None:
    print(f"=== Downloading CC0 Foliage/Bark PBR Textures from: {asset_id} ===")
    files = fetch_json(f"https://api.polyhaven.com/files/{asset_id}")
    includes = files.get("fbx", {}).get("1k", {}).get("fbx", {}).get("include", {})
    for rel_path, info in includes.items():
        for match_key, out_name in wanted_suffixes.items():
            if match_key in rel_path:
                download_file(info["url"], TEX_ROOT / out_name)


def download_polyhaven_pbr_texture(asset_id: str, prefix: str) -> None:
    print(f"=== Downloading CC0 PBR Material Texture: {asset_id} ===")
    files = fetch_json(f"https://api.polyhaven.com/files/{asset_id}")
    diff_node = files.get("Diffuse", {}).get("1k", {})
    nor_node = files.get("nor_gl", {}).get("1k", {})

    diff_url = (diff_node.get("jpg") or diff_node.get("png") or {}).get("url")
    nor_url = (nor_node.get("png") or nor_node.get("jpg") or {}).get("url")
    if diff_url:
        ext = ".jpg" if diff_url.endswith(".jpg") else ".png"
        download_file(diff_url, TEX_ROOT / f"{prefix}_Albedo{ext}")
    if nor_url:
        ext = ".png" if nor_url.endswith(".png") else ".jpg"
        download_file(nor_url, TEX_ROOT / f"{prefix}_Normal{ext}")


def compose_rgba_alpha(rgb_path: Path, alpha_path: Path, out_rgba_path: Path) -> None:
    if not rgb_path.exists() or not alpha_path.exists():
        return
    try:
        from PIL import Image
    except ImportError:
        print("  [WARN] Pillow not installed; skipping alpha merge")
        return

    rgb = Image.open(rgb_path).convert("RGB")
    alpha = Image.open(alpha_path).convert("L")
    if alpha.size != rgb.size:
        alpha = alpha.resize(rgb.size, Image.Resampling.BILINEAR)
    # Resize to 1024x1024 max for fast GPU instancing
    if rgb.width > 1024 or rgb.height > 1024:
        rgb = rgb.resize((1024, 1024), Image.Resampling.LANCZOS)
        alpha = alpha.resize((1024, 1024), Image.Resampling.BILINEAR)
    rgba = Image.merge("RGBA", (*rgb.split(), alpha))
    rgba.save(out_rgba_path, format="PNG", optimize=True)
    print(f"  [OK]    Composed RGBA Alpha-Clip foliage: {out_rgba_path.relative_to(ROOT)} ({out_rgba_path.stat().st_size // 1024} KB)")


def ensure_custom_model_folders() -> None:
    folders = [
        "Trees_Pine",
        "Trees_Oak",
        "Rocks",
        "Buildings_Rural",
        "Buildings_Urban",
        "Guardrails",
        "Spectators",
        "Bikes",
        "Cyclist",
    ]
    for name in folders:
        (CUSTOM_ROOT / name).mkdir(parents=True, exist_ok=True)


def main() -> int:
    ensure_custom_model_folders()
    TEX_ROOT.mkdir(parents=True, exist_ok=True)

    # 1. Real game-ready CC0 3D FBX models placed in per-model subfolders inside CustomModels/
    #    (Demonstrates multi-variant mixing: up to 16 models per category!)
    download_polyhaven_fbx("rock_07", CUSTOM_ROOT / "Rocks/rock_07")
    download_polyhaven_fbx("rock_09", CUSTOM_ROOT / "Rocks/rock_09")
    download_polyhaven_fbx("namaqualand_boulder_02", CUSTOM_ROOT / "Rocks/boulder_02")
    download_polyhaven_fbx("concrete_road_barrier_02", CUSTOM_ROOT / "Guardrails/barrier_02")

    # 2. Real photo-scanned CC0 bark & foliage cards (with true leaf/needle alpha) for Trees!
    download_polyhaven_model_textures(
        "fir_tree_01",
        {
            "bark_diff_1k.png": "PH_PineBark_Albedo.png",
            "bark_nor_gl_1k.png": "PH_PineBark_Normal.png",
            "twig_diff_1k.png": "PH_PineTwig_RGB.png",
            "twig_alpha_1k.png": "PH_PineTwig_Alpha.png",
            "twig_nor_gl_1k.png": "PH_PineTwig_Normal.png",
        },
    )
    download_polyhaven_model_textures(
        "tree_small_02",
        {
            "leaves_diff_1k.png": "PH_OakLeaves_RGB.png",
            "leaves_alpha_1k.png": "PH_OakLeaves_Alpha.png",
            "leaves_nor_gl_1k.png": "PH_OakLeaves_Normal.png",
        },
    )

    compose_rgba_alpha(
        TEX_ROOT / "PH_PineTwig_RGB.png",
        TEX_ROOT / "PH_PineTwig_Alpha.png",
        TEX_ROOT / "PH_PineFoliage_RGBA.png",
    )
    compose_rgba_alpha(
        TEX_ROOT / "PH_OakLeaves_RGB.png",
        TEX_ROOT / "PH_OakLeaves_Alpha.png",
        TEX_ROOT / "PH_OakFoliage_RGBA.png",
    )

    # 3. Real photo-scanned CC0 architecture textures for Alpine Chalets & Urban Buildings!
    download_polyhaven_pbr_texture("wood_planks", "PH_ChaletWood")
    download_polyhaven_pbr_texture("clay_roof_tiles", "PH_RoofTiles")
    download_polyhaven_pbr_texture("beige_wall_001", "PH_UrbanFacade")

    print("=== CC0 Models & Textures download complete! ===")
    return 0


if __name__ == "__main__":
    sys.exit(main())
