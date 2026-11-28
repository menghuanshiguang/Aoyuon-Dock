#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Build Aoyuon-Dock. Requires MinGW-w64 g++, Rust GNU toolchain, and
# C++/WinRT headers (the tested setup uses Windhawk's compiler include dir).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT"

export PATH="/c/mingw64/bin:$PATH"
INC="C:/Program Files/Windhawk/Compiler/include"
GNU_TOOLCHAIN="stable-x86_64-pc-windows-gnu"

if ! command -v g++ >/dev/null 2>&1; then
    echo "error: g++ not found; install MinGW-w64 at C:\\mingw64 or edit PATH" >&2
    exit 1
fi
if [ ! -d "$INC/winrt" ]; then
    echo "error: C++/WinRT headers not found at $INC" >&2
    echo "       install Windhawk, or edit INC in build.sh" >&2
    exit 1
fi

mkdir -p dist

echo "Building payload..."
g++ -shared -std=c++20 -O2 \
    -D_WIN32_WINNT=0x0A00 -DWINVER=0x0A00 -DUNICODE -D_UNICODE \
    -I"$INC" \
    payload/aoyuon_payload.cpp \
    -o dist/aoyuon_payload.dll \
    -lruntimeobject -lole32 -loleaut32 -luuid -lwindowsapp \
    -luser32 -lshell32 -ldwmapi -lgdi32 \
    -static-libstdc++ -static-libgcc

echo "Building AoyuonDock.exe..."
if rustup toolchain list | grep -q "^$GNU_TOOLCHAIN"; then
    rustup run "$GNU_TOOLCHAIN" cargo build --release
else
    echo "warning: $GNU_TOOLCHAIN not installed; using default cargo" >&2
    cargo build --release
fi

cp target/release/aoyuondock.exe dist/AoyuonDock.exe
echo
sha256sum dist/AoyuonDock.exe dist/aoyuon_payload.dll
