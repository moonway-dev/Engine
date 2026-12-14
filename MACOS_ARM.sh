#!/bin/bash
set -euo pipefail

BREW_PREFIX=$(brew --prefix)
SHIM_DIR="/tmp/engine_mac_libs"
SLANG_DIR="$HOME/.local/slang"

mkdir -p "$SHIM_DIR" "$HOME/.local"

# --------------------------------------------------
# Download Shader Slang
# --------------------------------------------------

SLANGC_BIN=$(find "$SLANG_DIR" -type f -name "slangc" 2>/dev/null | head -n 1 || true)

if [ -z "$SLANGC_BIN" ]; then
    echo "[Slang] Downloading Shader Slang for macOS ARM64..."

    API_URL="https://api.github.com/repos/shader-slang/slang/releases/latest"

    RELEASE_JSON=$(curl -fLsS "$API_URL")

    SLANG_URL=$(echo "$RELEASE_JSON" | python3 -c '
import sys, json

data = json.load(sys.stdin)

assets = data.get("assets", [])

# Exclude debug symbols and select the full compiler package
assets = [
    a for a in assets
    if "macos-aarch64" in a["name"].lower()
    and "debug-info" not in a["name"].lower()
]

# Prefer tar.gz
assets.sort(key=lambda a: (
    not a["name"].endswith(".tar.gz"),
    a["name"]
))

if assets:
    print(assets[0]["browser_download_url"])
')

    if [ -z "$SLANG_URL" ]; then
        echo "[Error] Could not find a full macOS ARM64 Slang package."
        exit 1
    fi

    echo "[Slang] Downloading: $SLANG_URL"

    TMP_DIR=$(mktemp -d)
    TMP_ARCHIVE="$TMP_DIR/slang.archive"

    curl -fL --retry 3 --retry-delay 2 "$SLANG_URL" -o "$TMP_ARCHIVE"

    echo "[Slang] Extracting archive..."

    if [[ "$SLANG_URL" == *.zip ]]; then
        unzip -q "$TMP_ARCHIVE" -d "$TMP_DIR/extracted"
    else
        mkdir -p "$TMP_DIR/extracted"
        tar -xzf "$TMP_ARCHIVE" -C "$TMP_DIR/extracted"
    fi

    # Verify compiler exists before installing
    SLANGC_BIN=$(find "$TMP_DIR/extracted" -type f -name "slangc" | head -n 1 || true)

    if [ -z "$SLANGC_BIN" ]; then
        echo "[Error] slangc was not found in the downloaded package."
        rm -rf "$TMP_DIR"
        exit 1
    fi

    # Install extracted package
    rm -rf "$SLANG_DIR"
    mkdir -p "$SLANG_DIR"

    cp -R "$TMP_DIR/extracted/." "$SLANG_DIR/"

    rm -rf "$TMP_DIR"

    SLANGC_BIN=$(find "$SLANG_DIR" -type f -name "slangc" | head -n 1)

    chmod +x "$SLANGC_BIN"
    xattr -dr com.apple.quarantine "$SLANG_DIR" 2>/dev/null || true
fi

if [ ! -x "$SLANGC_BIN" ]; then
    chmod +x "$SLANGC_BIN"
fi

echo "[Slang] Compiler: $SLANGC_BIN"

# --------------------------------------------------
# GLFW / MoltenVK
# --------------------------------------------------

echo "[Libraries] Searching for GLFW and MoltenVK..."

GLFW_LIB=$(find "$BREW_PREFIX/Cellar/glfw" -name "libglfw.3.dylib" 2>/dev/null | head -n 1 || true)

MOLTENVK_LIB=$(find "$BREW_PREFIX/Cellar/molten-vk" -name "libMoltenVK.dylib" 2>/dev/null | head -n 1 || true)

if [ -z "$GLFW_LIB" ] || [ -z "$MOLTENVK_LIB" ]; then
    echo "[Error] GLFW or MoltenVK was not found."
    echo "[Info] Install dependencies using:"
    echo "brew install glfw molten-vk"
    exit 1
fi

ln -sf "$GLFW_LIB" "$SHIM_DIR/libglfw3.dylib"
ln -sf "$GLFW_LIB" "$SHIM_DIR/glfw3.dylib"

ln -sf "$MOLTENVK_LIB" "$SHIM_DIR/libvulkan.1.dylib"
ln -sf "$MOLTENVK_LIB" "$SHIM_DIR/libvulkan.dylib"
ln -sf "$MOLTENVK_LIB" "$SHIM_DIR/vulkan.dylib"

# --------------------------------------------------
# Environment
# --------------------------------------------------

export DYLD_LIBRARY_PATH="$SHIM_DIR:$(dirname "$SLANGC_BIN")/../lib:$BREW_PREFIX/lib:${DYLD_LIBRARY_PATH:-}"

export MVK_CONFIG_LOG_LEVEL=1
export ENGINE_SLANGC="$SLANGC_BIN"

echo "[Engine] Starting Editor..."
echo "[Engine] Backend: Vulkan"
echo "[Engine] Slang: $ENGINE_SLANGC"

exec dotnet run \
    --project Samples/Editor \
    -- \
    --editor \
    --project Projects/SimpleVehicle/SimpleVehicle.project \
    --backend vulkan
