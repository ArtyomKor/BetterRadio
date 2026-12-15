#!/usr/bin/env bash
set -euo pipefail

ROOT="${BETTERRADIO_WORKDIR:-/work}"
GAME_REFS="${GAME_REFS_DIR:-/opt/game-refs}"
if [ ! -f "$GAME_REFS/UnityEngine.dll" ] && [ -f "$ROOT/game-refs/UnityEngine.dll" ]; then
    GAME_REFS="$ROOT/game-refs"
fi
TARGET_DIR="${CARGO_TARGET_DIR:-/opt/cargo-target}"
RUST_DLL="$TARGET_DIR/x86_64-pc-windows-msvc/release/radio_core.dll"

for name in UnityEngine.dll MSCLoader.dll PlayMaker.dll; do
    if [ ! -f "$GAME_REFS/$name" ]; then
        echo "Missing $GAME_REFS/$name (expected game assemblies baked into the image at /opt/game-refs)" >&2
        exit 1
    fi
done

echo "[docker] Building native core (x86_64-pc-windows-msvc)..."
cargo xwin build \
    --manifest-path "$ROOT/native/Cargo.toml" \
    --release \
    --target x86_64-pc-windows-msvc \
    --lib \
    --locked

if [ ! -f "$RUST_DLL" ]; then
    echo "Native core was not produced at $RUST_DLL" >&2
    exit 1
fi

echo "[docker] Building BetterRadio.dll..."
dotnet msbuild "$ROOT/src/BetterRadio.csproj" \
    /p:Configuration=Release \
    /p:GameManagedDir="$GAME_REFS" \
    /p:RustCoreDllPath="$RUST_DLL" \
    /p:MWCMODSFOLDER=NONE \
    /p:OutDir="$ROOT/out/" \
    /v:minimal

ls -l "$ROOT/out/BetterRadio.dll"
echo "[docker] Done: $ROOT/out/BetterRadio.dll"
