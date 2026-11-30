#!/usr/bin/env bash
# 复用原版启动器的 native 桥：
#   - classes3.dex        = 原版 classes.dex（com.guigugame.modhost.* / modbridge.*）
#   - libggbhbridge.so    = 原版实现（il2cpp hook 全在里面）
#   - libdobby.so         = 原版依赖的内联 hook
# 这样 ModMgr.LoadAllMod / pathModExportData / ModImportTool / ConfMgr.Init 那套 hook
# 直接生效，不用自己写。
#
# 用法: ./07-reuse-original-bridge.sh <apk> <orig-dir>
set -euo pipefail
APK=$(cd "$(dirname "${1:?apk}")" && pwd)/$(basename "$1")
ORIG=$(cd "${2:?目录（含 classes3.dex / libggbhbridge.so / libdobby.so）}" && pwd)
TMP=$(mktemp -d); trap 'rm -rf "$TMP"' EXIT
cp "$APK" "$TMP/app.apk"
cd "$TMP"

# 去掉我们自己编的 bridge.so，换成原版的（同名）
zip -q -d app.apk 'lib/arm64-v8a/libggbhbridge.so' 'lib/arm64-v8a/libdobby.so' || true
mkdir -p lib/arm64-v8a
cp "$ORIG/libggbhbridge.so" "$ORIG/libdobby.so" lib/arm64-v8a/
zip -q -r -X app.apk lib/arm64-v8a/libggbhbridge.so lib/arm64-v8a/libdobby.so

# 原版 classes.dex 作为 classes3.dex
cp "$ORIG/classes3.dex" .
zip -q -j -X app.apk classes3.dex

cp app.apk "$APK"
echo "original bridge injected: $(unzip -l "$APK" | grep -cE 'classes3.dex|libggbhbridge.so|libdobby.so') entries"
