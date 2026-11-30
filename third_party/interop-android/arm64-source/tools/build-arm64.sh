#!/usr/bin/env bash
set -euo pipefail
src="${1:-$HOME/modloader/build-interop-arm64}"
cd "$src"
mkdir -p artifacts
/opt/dotnet/dotnet build Il2CppInterop.HarmonySupport/Il2CppInterop.HarmonySupport.csproj \
  -c Release -m:1 -nr:false -p:UseSharedCompilation=false -p:BuildInParallel=false \
  -p:GeneratePackageOnBuild=false -p:OutputPath="$src/artifacts/" -v:minimal \
  > artifacts/build.log 2>&1
/opt/dotnet/dotnet build tools/Probe.csproj -c Release -m:1 -nr:false \
  -p:UseSharedCompilation=false -p:GeneratePackageOnBuild=false -v:minimal \
  > artifacts/probe-build.log 2>&1
/opt/dotnet/dotnet bin/Probe/net8.0/Probe.dll "${2:-$HOME/dump/libil2cpp.so}" \
  > artifacts/probe.log 2>&1
sha256sum artifacts/Il2CppInterop.{Common,Runtime,HarmonySupport}.dll > artifacts/SHA256SUMS
