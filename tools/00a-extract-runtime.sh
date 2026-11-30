#!/usr/bin/env bash
# 从游戏侧 modbridge 宿主 APK 里取出 runtime.zip（dotnet/ + interop/ 底座）。
#
# 为什么要单独一个脚本：
#   - runtime.zip 不在游戏本体 APK 里，它在 com.guigugame.modhost 这个宿主包里
#     （assets/modbridge/runtime.zip，约 27 MB）。
#   - 这份底座由游戏厂商生成，interop/ 里的 90 个代理程序集与当前游戏版本严格匹配。
#     新版游戏的 global-metadata.dat 字符串是加密的，自己 dump/生成走不通。
#
# 用法:
#   tools/00a-extract-runtime.sh <modhost.apk 或 runtime.zip> [输出目录]
#   tools/00a-extract-runtime.sh /sdcard/com.guigugame.modhost.apk
set -euo pipefail

SRC=${1:?用法: tools/00a-extract-runtime.sh <modhost.apk 或 runtime.zip> [输出目录]}
ROOT=$(cd "$(dirname "$0")/.." && pwd)
OUT=${2:-$ROOT/build/runtime-base}

mkdir -p "$OUT"
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

case "$SRC" in
  *.zip)
    cp "$SRC" "$TMP/runtime.zip"
    ;;
  *.apk)
    if ! unzip -l "$SRC" 2>/dev/null | grep -q 'assets/modbridge/runtime.zip'; then
      echo "错误：这个 APK 里没有 assets/modbridge/runtime.zip。" >&2
      echo "      游戏本体 APK 不含它，请传 com.guigugame.modhost 的 APK：" >&2
      echo "        adb shell pm path com.guigugame.modhost" >&2
      echo "        adb pull <上面输出的路径> modhost.apk" >&2
      exit 3
    fi
    unzip -o -q "$SRC" assets/modbridge/runtime.zip -d "$TMP/apk"
    mv "$TMP/apk/assets/modbridge/runtime.zip" "$TMP/runtime.zip"
    ;;
  *)
    echo "错误：只接受 .apk 或 .zip：$SRC" >&2
    exit 2
    ;;
esac

rm -rf "$OUT/runtime.zip" "$OUT/peek"
mkdir -p "$OUT"
cp "$TMP/runtime.zip" "$OUT/runtime.zip"

# —— 结构检查：没有 dotnet/ 或 interop/ 说明拿错了包 ——
LIST="$OUT/.listing"
unzip -l "$OUT/runtime.zip" > "$LIST"
DOTNET=$(grep -cE ' dotnet/' "$LIST" || true)
INTEROP=$(grep -cE ' interop/' "$LIST" || true)
TOTAL=$(grep -cE '^ *[0-9]+ ' "$LIST" || true)
rm -f "$LIST"

if [ "$DOTNET" -eq 0 ] || [ "$INTEROP" -eq 0 ]; then
  echo "错误：runtime.zip 结构不对（dotnet/=$DOTNET interop/=$INTEROP），可能不是 modbridge 底座。" >&2
  exit 4
fi

UNITY=""
if [ -n "${GAME_APK:-}" ] && [ -f "$GAME_APK" ]; then
  TMP2=$(mktemp -d); trap 'rm -rf "$TMP2"' EXIT
  unzip -o -q "$GAME_APK" 'lib/arm64-v8a/libunity.so' -d "$TMP2" 2>/dev/null || true
  UNITY=$(strings "$TMP2/lib/arm64-v8a/libunity.so" 2>/dev/null | grep -m1 -E '^20[0-9]{2}\.[0-9]+\.[0-9]+f[0-9]+' || true)
fi

echo "runtime.zip  -> $OUT/runtime.zip"
echo "文件数       -> $TOTAL（dotnet/ $DOTNET，interop/ $INTEROP）"
echo "Unity 版本   -> ${UNITY:-（设 GAME_APK=<游戏本体APK> 可一并读出）}"
echo
echo "下一步："
echo "  RUNTIME_BASE=$OUT/runtime.zip bash tools/03-pack-runtime.sh \"$OUT/runtime.zip\""
