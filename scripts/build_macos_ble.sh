#!/usr/bin/env bash
set -euo pipefail

# Compiles the native macOS CoreBluetooth bridge into a Unity-loadable universal bundle
SRC="client-unity/Assets/_Project/Scripts/Hardware/Native/MacOsCoreBluetoothBridge.mm"
OUT_DIR="client-unity/Assets/Plugins/macOS/VeloBleMacOS.bundle/Contents/MacOS"
mkdir -p "$OUT_DIR"

clang++ -std=c++17 -ObjC++ -fobjc-arc -shared \
  -framework Foundation -framework CoreBluetooth \
  -o "$OUT_DIR/VeloBleMacOS" "$SRC"

echo "Built macOS CoreBluetooth Unity plugin at $OUT_DIR/VeloBleMacOS"
