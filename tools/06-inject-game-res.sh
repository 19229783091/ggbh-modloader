#!/usr/bin/env bash
# 把原游戏的 resources.arsc + res/ 注入到宿主 APK。
#
# 为什么必须这么做：TapSDK / 游戏自己的 Activity 用的资源 ID（0x7f08xxxx 等）
# 只存在于原游戏的 resources.arsc 里。宿主 APK 自己的 arsc 里没有这些 ID，
# Activity 一启动就 Resources$NotFoundException。
# 原版启动器就是这么干的（它的 resources.arsc 有 255KB，远超一个空壳该有的体积）。
#
# 用法: ./06-inject-game-res.sh <unsigned.apk> <game-res-dir> [out.apk]
set -euo pipefail
APK=${1:?unsigned apk}
GAMERES=${2:?game res dir（含 resources.arsc 与 res/）}
OUT=${3:-$APK}
SDK=${ANDROID_HOME:-/opt/android-sdk}
BD=$SDK/build-tools/34.0.0

TMP=$(mktemp -d); trap 'rm -rf "$TMP"' EXIT
cp "$APK" "$TMP/app.apk"
( cd "$TMP" && zip -q -d app.apk 'resources.arsc' 'res/*' ) || true
( cd "$GAMERES" && zip -q -r -X "$TMP/app.apk" resources.arsc res )
"$BD/zipalign" -f 4 "$TMP/app.apk" "$TMP/aligned.apk"
cp "$TMP/aligned.apk" "$OUT"
echo "injected: $(basename "$OUT")  layouts=$("$BD/aapt2" dump resources "$OUT" 2>/dev/null | grep -c 'layout/')"
