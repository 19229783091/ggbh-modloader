#!/usr/bin/env bash
# 从原游戏 APK 里取 libil2cpp.so + global-metadata.dat，跑 Il2CppDumper。
# 用法: ./01-dump-il2cpp.sh /path/to/guigubahuang.apk [outdir]
set -euo pipefail
APK=${1:?原游戏 APK 路径}
OUT=${2:-$PWD/build/il2cpp}
mkdir -p "$OUT/apk" "$OUT/dump"

unzip -o -q "$APK" 'lib/arm64-v8a/*' 'assets/bin/Data/Managed/Metadata/global-metadata.dat' -d "$OUT/apk" || true

LIB=$(find "$OUT/apk" -name 'libil2cpp.so' | head -1)
META=$(find "$OUT/apk" -name 'global-metadata.dat' | head -1)
echo "libil2cpp = $LIB"
echo "metadata  = $META"
[ -n "$LIB" ] && [ -n "$META" ] || { echo "缺少 libil2cpp.so 或 global-metadata.dat"; exit 1; }

if [ ! -d "$OUT/Il2CppDumper" ]; then
  git clone --depth 1 https://github.com/Perfare/Il2CppDumper.git "$OUT/Il2CppDumper"
fi
DOTNET=${DOTNET:-dotnet}
"$DOTNET" build -c Release "$OUT/Il2CppDumper/Il2CppDumper/Il2CppDumper.csproj" -o "$OUT/Il2CppDumper/bin"
"$DOTNET" "$OUT/Il2CppDumper/bin/Il2CppDumper.dll" "$LIB" "$META" "$OUT/dump"

echo "产物: $OUT/dump/{dump.cs, DummyDll/, il2cpp.h}"
