#!/usr/bin/env bash
# 组装 assets/modbridge/runtime.zip：复用原包的 dotnet/ 与 interop/，只换宿主 DLL。
# 用法: ./03-pack-runtime.sh <原游戏APK 或 原runtime.zip>
set -euo pipefail
SRC=${1:?原 APK 或 runtime.zip}
ROOT=$(cd "$(dirname "$0")/.." && pwd)
OUT="$ROOT/app/src/main/assets/modbridge/runtime.zip"
WORK=$(mktemp -d); trap 'rm -rf "$WORK"' EXIT

if [[ "$SRC" == *.apk ]]; then
  if ! unzip -l "$SRC" 2>/dev/null | grep -q 'assets/modbridge/runtime.zip'; then
    echo "错误：$SRC 里没有 assets/modbridge/runtime.zip。" >&2
    echo "      游戏本体 APK 不含底座，请改用 com.guigugame.modhost 的 APK，" >&2
    echo "      或先用 tools/00a-extract-runtime.sh 从宿主 APK 里取出 runtime.zip。" >&2
    exit 3
  fi
  unzip -o -q "$SRC" assets/modbridge/runtime.zip -d "$WORK/apk"
  RT="$WORK/apk/assets/modbridge/runtime.zip"
else
  RT="$SRC"
fi

mkdir -p "$WORK/rt"
unzip -o -q "$RT" -d "$WORK/rt"

BRIDGE="$ROOT/runtime/Bridge/bin/Release/net8.0/BridgeRuntime.dll"
[ -f "$BRIDGE" ] || { echo "先编译 runtime/Bridge（dotnet build -c Release）"; exit 1; }
cp "$BRIDGE" "$WORK/rt/BridgeRuntime.dll"
# Keep the runtime libraries identical to those used to compile the bridge.
# Do not overwrite the IL2CPP mscorlib proxy with NuGet's build-time stub.
for dep in 0Harmony.dll Iced.dll Il2CppInterop.Common.dll Il2CppInterop.Runtime.dll Microsoft.Extensions.Logging.Abstractions.dll; do
  # Private=false 的引用不会进 bin/，此时保留底座里原有的同名程序集
  if [ -f "$(dirname "$BRIDGE")/$dep" ]; then
    cp "$(dirname "$BRIDGE")/$dep" "$WORK/rt/$dep"
  fi
done
cp "$(dirname "$BRIDGE")/BridgeRuntime.deps.json" "$WORK/rt/BridgeRuntime.deps.json"
ANDROID_INTEROP_RUNTIME_DIR=${ANDROID_INTEROP_RUNTIME_DIR:-$ROOT/third_party/interop-android}
if [ -d "$ANDROID_INTEROP_RUNTIME_DIR" ]; then
  for dep in Il2CppInterop.Common.dll Il2CppInterop.Runtime.dll; do
    if [ -s "$ANDROID_INTEROP_RUNTIME_DIR/$dep" ]; then
      cp "$ANDROID_INTEROP_RUNTIME_DIR/$dep" "$WORK/rt/$dep"
    fi
  done
  if [ -s "$ANDROID_INTEROP_RUNTIME_DIR/Il2CppInterop.HarmonySupport.dll" ]; then
    cp "$ANDROID_INTEROP_RUNTIME_DIR/Il2CppInterop.HarmonySupport.dll" "$WORK/rt/Il2CppInterop.HarmonySupport.dll"
  fi
fi
# Host-owned optional compatibility/probe assemblies; no originals are loaded here.
for dep in BridgeCompat.dll BridgeCompatProbes.dll BundlePrep.dll BundlePrep.runtimeconfig.json AssetsTools.NET.dll; do
  if [ -s "$ROOT/runtime/$dep" ]; then cp "$ROOT/runtime/$dep" "$WORK/rt/$dep"; fi
done
# 资源转换器（BundlePrep）编译产物：整目录挑选必需程序集，避免准备运行时缺 DLL 返回 -4
PREP_OUT="$ROOT/runtime/BundlePrep/bin/Release/net8.0"
if [ -d "$PREP_OUT" ]; then
  for f in "$PREP_OUT"/*.dll "$PREP_OUT"/*.json; do
    [ -s "$f" ] || continue
    b=$(basename "$f")
    case "$b" in
      Bridge*) continue ;;
      BundlePrep*|AssetsTools*|Mono.Cecil*|System.Text.Json*|Microsoft.Extensions.*|System.Runtime.CompilerServices.Unsafe*)
        cp "$f" "$WORK/rt/$b" ;;
    esac
  done
  echo "BundlePrep 已打包: $(ls "$PREP_OUT" | grep -c '^BundlePrep')  个主文件"
fi
if [ -n "${HARMONY_RUNTIME_DIR:-}" ]; then
  for dep in 0Harmony.dll MonoMod.Core.dll MonoMod.Utils.dll MonoMod.RuntimeDetour.dll MonoMod.Backports.dll MonoMod.ILHelpers.dll MonoMod.Iced.dll Mono.Cecil.dll; do
    if [ -s "$HARMONY_RUNTIME_DIR/$dep" ]; then cp "$HARMONY_RUNTIME_DIR/$dep" "$WORK/rt/$dep"; fi
  done
fi
# runtimeconfig 保留原包的（framework 版本 / rollForward 是验证过能起运行时的配置）
# 只有当原包缺失时才补我们自己的
if [ ! -f "$WORK/rt/BridgeRuntime.runtimeconfig.json" ]; then
  cp "$ROOT/runtime/Bridge/BridgeRuntime.runtimeconfig.json" "$WORK/rt/BridgeRuntime.runtimeconfig.json"
fi

if [ -n "${INTEROP_DIR:-}" ]; then
  rm -rf "$WORK/rt/interop"; cp -a "$INTEROP_DIR" "$WORK/rt/interop"
  echo "interop 已替换: $INTEROP_DIR"
fi

mkdir -p "$(dirname "$OUT")"
# A fresh archive avoids retaining files deleted from an earlier payload.
rm -f "$OUT"
( cd "$WORK/rt" && zip -q -r -X -9 "$OUT" . )
sha256sum "$OUT" | cut -d' ' -f1 | tr -d '\n' > "$ROOT/app/src/main/assets/modbridge/runtime.payload"
echo "runtime.zip  $(du -h "$OUT" | cut -f1)"
echo "payload      $(cat "$ROOT/app/src/main/assets/modbridge/runtime.payload")"
