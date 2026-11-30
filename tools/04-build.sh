#!/usr/bin/env bash
# 一键构建：Dobby -> Bridge.dll -> runtime.zip -> APK
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
export ANDROID_HOME=${ANDROID_HOME:-/opt/android-sdk}
export ANDROID_SDK_ROOT=$ANDROID_HOME
export JAVA_HOME=${JAVA_HOME:-/usr/lib/jvm/java-17-openjdk-amd64}
# 自动探测（服务器上 dotnet/gradle 常见装在 /opt）
GRADLE=${GRADLE:-$(command -v gradle || echo /opt/gradle-8.7/bin/gradle)}
DOTNET=${DOTNET:-$(command -v dotnet || echo /opt/dotnet/dotnet)}
APKSIGNER=${APKSIGNER:-$ANDROID_HOME/build-tools/34.0.0/apksigner}
echo "gradle=$GRADLE"
echo "dotnet=$DOTNET"

# 1) 原生依赖（And64InlineHook 默认，Dobby 需 WITH_DOBBY=1）
"$ROOT/tools/00-fetch-deps.sh"

# 2) 托管宿主
(cd "$ROOT/runtime/Bridge" && "$DOTNET" build -c Release)

# 3) Always refresh the managed payload after compiling the bridge.
# An existing payload may also be used as the base (03 extracts before replacing).
RUNTIME_BASE=${RUNTIME_BASE:-$ROOT/app/src/main/assets/modbridge/runtime.zip}
if [ ! -f "$RUNTIME_BASE" ]; then
  echo "缺少 runtime 底座，请设置 RUNTIME_BASE=<原APK或runtime.zip>"
  exit 1
fi
bash "$ROOT/tools/03-pack-runtime.sh" "$RUNTIME_BASE"

# 4) APK
cd "$ROOT"
"$GRADLE" --no-daemon :app:assembleRelease
APK=app/build/outputs/apk/release/app-release-unsigned.apk

# 4.5) 注入原游戏资源表（TapSDK / 游戏 Activity 的资源 ID 都在里面）
GAMERES=${GAMERES:-$ROOT/third_party/gameres}
if [ -d "$GAMERES" ]; then
  "$ROOT/tools/06-inject-game-res.sh" "$APK" "$GAMERES" "$APK"
else
  echo "!! 缺少 $GAMERES（从原游戏 APK 里取 resources.arsc + res/），跳过资源注入"
fi
# 4.6) 自研桥为默认；仅显式设置 REUSE_ORIGINAL_BRIDGE=1 时复用原版。
if [ "${REUSE_ORIGINAL_BRIDGE:-0}" = 1 ]; then
  ORIG=${ORIG:-$ROOT/third_party/origbridge}
  "$ROOT/tools/07-reuse-original-bridge.sh" "$APK" "$ORIG"
fi
ZIPALIGN=${ZIPALIGN:-$ANDROID_HOME/build-tools/34.0.0/zipalign}
"$ZIPALIGN" -f 4 "$APK" "${APK%.apk}-aligned.apk"
APK="${APK%.apk}-aligned.apk"
echo "APK: $APK"

# 5) 自签名（真机安装需要）。密码只从环境变量读取，仓库内不保存任何口令。
KS=${KS:-$HOME/.ggbh/ggbh.keystore}
: "${GGBH_KS_PASS:?请先 export GGBH_KS_PASS=<签名库口令>}"
if [ ! -f "$KS" ]; then
  mkdir -p "$(dirname "$KS")"
  keytool -genkeypair -keystore "$KS" -alias ggbh -keyalg RSA -keysize 2048 \
    -validity 10000 -storepass "$GGBH_KS_PASS" -keypass "$GGBH_KS_PASS" \
    -dname "CN=GGBH ModLoader, O=SelfBuild, C=CN"
fi
"$APKSIGNER" sign --ks "$KS" --ks-pass "pass:$GGBH_KS_PASS" --key-pass "pass:$GGBH_KS_PASS" \
  --out app/build/outputs/apk/release/ggbh-modloader-signed.apk "$APK"
echo "SIGNED: app/build/outputs/apk/release/ggbh-modloader-signed.apk"
