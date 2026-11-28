# SPDX-License-Identifier: GPL-3.0-or-later
# Build Aoyuon-Dock. Requires MinGW-w64 g++, Rust GNU toolchain, and
# C++/WinRT headers (the tested setup uses Windhawk's compiler include dir).
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$gxx = "C:\mingw64\bin\g++.exe"
$windhawkInc = "C:\Program Files\Windhawk\Compiler\include"
$gnuToolchain = "stable-x86_64-pc-windows-gnu"

if (!(Test-Path $gxx)) {
    throw "MinGW g++ not found at $gxx. Install MinGW-w64 or edit `$gxx."
}
if (!(Test-Path (Join-Path $windhawkInc "winrt"))) {
    throw "C++/WinRT headers not found at $windhawkInc. Install Windhawk, or edit `$windhawkInc."
}

$env:PATH = "C:\mingw64\bin;$env:PATH"
New-Item -ItemType Directory -Force -Path (Join-Path $root "dist") | Out-Null
Push-Location $root
try {
    Write-Host "Building payload..."
    $payloadArgs = @(
        "-shared", "-std=c++20", "-O2",
        "-D_WIN32_WINNT=0x0A00", "-DWINVER=0x0A00", "-DUNICODE", "-D_UNICODE",
        "-I$windhawkInc",
        "payload/aoyuon_payload.cpp",
        "-o", "dist/aoyuon_payload.dll",
        "-lruntimeobject", "-lole32", "-loleaut32", "-luuid", "-lwindowsapp",
        "-luser32", "-lshell32", "-ldwmapi", "-lgdi32",
        "-static-libstdc++", "-static-libgcc"
    )
    & $gxx @payloadArgs
    if ($LASTEXITCODE -ne 0) { throw "payload build failed" }

    Write-Host "Building AoyuonDock.exe..."
    $toolchains = & rustup toolchain list
    if ($toolchains -match [regex]::Escape($gnuToolchain)) {
        & rustup run $gnuToolchain cargo build --release
    } else {
        Write-Warning "GNU toolchain $gnuToolchain not installed; using default cargo."
        & cargo build --release
    }
    if ($LASTEXITCODE -ne 0) { throw "Rust build failed" }

    Copy-Item "target/release/aoyuondock.exe" "dist/AoyuonDock.exe" -Force
    Write-Host ""
    Get-FileHash "dist/AoyuonDock.exe", "dist/aoyuon_payload.dll" -Algorithm SHA256 |
        Format-Table Hash, Path -AutoSize
} finally {
    Pop-Location
}
