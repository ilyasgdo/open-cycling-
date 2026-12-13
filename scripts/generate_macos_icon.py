#!/usr/bin/env python3
"""
Generates a high-resolution macOS VELO.icns app icon (1024x1024 -> full Retina .iconset -> .icns)
using pure Python PNG synthesis + macOS sips & iconutil (zero third-party pip dependencies).
"""

import math
import pathlib
import shutil
import struct
import subprocess
import zlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
ASSETS_DIR = ROOT / "scripts" / "assets"
ICNS_PATH = ASSETS_DIR / "VELO.icns"
MASTER_PNG = ASSETS_DIR / "VELO_1024.png"


def write_png_rgba(path: pathlib.Path, width: int, height: int, rgba_bytes: bytes) -> None:
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack("!I", len(data)) + tag + data + struct.pack("!I", crc)

    raw = bytearray()
    stride = width * 4
    for y in range(height):
        raw.append(0)  # Filter type 0 (None)
        raw.extend(rgba_bytes[y * stride : (y + 1) * stride])

    ihdr = struct.pack("!IIBBBBB", width, height, 8, 6, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 6)) + chunk(b"IEND", b"")
    path.write_bytes(png)


def render_velo_icon_512() -> bytes:
    """Renders a crisp 512x512 RGBA macOS squircle icon with Zwift-orange/navy palette, alpine peak & wheel."""
    size = 512
    buf = bytearray(size * size * 4)
    cx, cy = size * 0.5, size * 0.5
    pad = 36.0
    half = size * 0.5 - pad
    corner_r = 96.0

    for y in range(size):
        ny = (y - cy) / half
        for x in range(size):
            nx = (x - cx) / half
            # Smooth macOS rounded-rect signed distance
            qx = max(abs(x - cx) - (half - corner_r), 0.0)
            qy = max(abs(y - cy) - (half - corner_r), 0.0)
            sdf = math.hypot(qx, qy) - corner_r
            if sdf > 1.5:
                continue

            alpha = max(0.0, min(1.0, (1.5 - sdf) / 3.0))

            # Background diagonal gradient: deep slate -> vibrant VELO orange corner glow
            t = max(0.0, min(1.0, (nx * 0.45 - ny * 0.55 + 0.5)))
            r = 16 + 24 * t
            g = 24 + 30 * t
            b = 42 + 46 * t

            # Diagonal orange energy ribbon across lower-right
            diag = (x - y) / size
            if -0.18 < diag < 0.28 and ny > -0.15:
                band = max(0.0, 1.0 - abs(diag - 0.05) / 0.23)
                r = r * (1.0 - band * 0.85) + 252 * (band * 0.85)
                g = g * (1.0 - band * 0.85) + 102 * (band * 0.85)
                b = b * (1.0 - band * 0.85) + 25 * (band * 0.85)

            # Crisp stylized VELO "V" + alpine summit + aerodynamic wheel ring
            dx = x - cx
            dy = y - (cy + 10.0)
            dist_center = math.hypot(dx, dy)

            # Outer glowing orange wheel ring
            ring_d = abs(dist_center - 156.0)
            if ring_d < 14.0:
                w = max(0.0, min(1.0, (14.0 - ring_d) / 3.0))
                r = r * (1.0 - w) + 252 * w
                g = g * (1.0 - w) + 106 * w
                b = b * (1.0 - w) + 28 * w

            # Inner white dynamic "V" / cycling silhouette
            vx = (x - cx) / 115.0
            vy = (y - (cy - 12.0)) / 120.0
            if -0.78 <= vy <= 0.72:
                # Distance to left & right arms of bold 'V'
                arm_x = (0.72 - vy) * 0.62
                d_arm = min(abs(vx - arm_x), abs(vx + arm_x))
                if d_arm < 0.165:
                    w = max(0.0, min(1.0, (0.165 - d_arm) / 0.025))
                    r = r * (1.0 - w) + 250 * w
                    g = g * (1.0 - w) + 252 * w
                    b = b * (1.0 - w) + 255 * w

            # Subtle specular rim highlight
            if -4.0 < sdf <= 1.5:
                rim = max(0.0, min(1.0, (sdf + 4.0) / 4.0)) * 0.35
                r = min(255.0, r + 255 * rim)
                g = min(255.0, g + 255 * rim)
                b = min(255.0, b + 255 * rim)

            idx = (y * size + x) * 4
            buf[idx] = int(max(0, min(255, r)))
            buf[idx + 1] = int(max(0, min(255, g)))
            buf[idx + 2] = int(max(0, min(255, b)))
            buf[idx + 3] = int(max(0, min(255, alpha * 255)))

    return bytes(buf)


def main() -> None:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    tmp_512 = ASSETS_DIR / "VELO_512.png"
    write_png_rgba(tmp_512, 512, 512, render_velo_icon_512())
    subprocess.run(["sips", "-z", "1024", "1024", str(tmp_512), "--out", str(MASTER_PNG)], check=True, stdout=subprocess.DEVNULL)
    tmp_512.unlink(missing_ok=True)

    iconset_dir = ASSETS_DIR / "VELO.iconset"
    if iconset_dir.exists():
        shutil.rmtree(iconset_dir)
    iconset_dir.mkdir(parents=True, exist_ok=True)

    sizes = [
        ("icon_16x16.png", 16),
        ("icon_16x16@2x.png", 32),
        ("icon_32x32.png", 32),
        ("icon_32x32@2x.png", 64),
        ("icon_128x128.png", 128),
        ("icon_128x128@2x.png", 256),
        ("icon_256x256.png", 256),
        ("icon_256x256@2x.png", 512),
        ("icon_512x512.png", 512),
        ("icon_512x512@2x.png", 1024),
    ]
    for name, px in sizes:
        subprocess.run(["sips", "-z", str(px), str(px), str(MASTER_PNG), "--out", str(iconset_dir / name)], check=True, stdout=subprocess.DEVNULL)

    subprocess.run(["iconutil", "-c", "icns", str(iconset_dir), "-o", str(ICNS_PATH)], check=True)
    shutil.rmtree(iconset_dir)
    print(f"[OK] Generated macOS icon: {ICNS_PATH} ({ICNS_PATH.stat().st_size // 1024} KB)")


if __name__ == "__main__":
    main()
