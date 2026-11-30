#!/usr/bin/env bash
# Generate Runtime 1.5.0 proxy assemblies from Il2CppDumper DummyDll.
# Usage: tools/02-gen-interop.sh DUMMY_DIR [OUTPUT_DIR]
# Unity base libraries are managed DLLs; --unity is NOT a version string.
set -euo pipefail
DUMMY=$(realpath "${1:?Il2CppDumper DummyDll directory}")
OUT=$(realpath -m "${2:-$PWD/build/interop}")
WORK=$(realpath -m "${INTEROP_WORK_DIR:-$PWD/build-interop-work}")
VERSION=${IL2CPPINTEROP_VERSION:-1.5.0}
# 默认值必须是目标游戏的 Unity 版本：2020.3.x 里 2020.3.9 会选错 Class27 分支，
# 真机表现为 SIGSEGV。当前目标版（1.1.x / 新 APK）实测为 2020.3.49f1c1。
UNITY=${UNITY_VERSION:-2020.3.49f1c1}
if [[ ! $UNITY =~ ^([0-9]+\.[0-9]+\.[0-9]+) ]]; then
  echo "Invalid UNITY_VERSION: $UNITY" >&2; exit 2
fi
UNITY_BASE_VERSION=${UNITY_BASE_VERSION:-${BASH_REMATCH[1]}}
DOTNET=${DOTNET:-dotnet}
if ! command -v "$DOTNET" >/dev/null 2>&1 && [[ -x /opt/dotnet/dotnet ]]; then
  DOTNET=/opt/dotnet/dotnet
fi
command -v "$DOTNET" >/dev/null
[[ -d $DUMMY ]] && compgen -G "$DUMMY/*.dll" >/dev/null
[[ $DUMMY != "$OUT" && $WORK != "$OUT" ]]
mkdir -p "$WORK/evidence" "$(dirname "$OUT")"
exec 9>"$WORK/generate.lock"
flock -n 9 || { echo "Another generator holds $WORK/generate.lock" >&2; exit 3; }
export DOTNET_ROLL_FORWARD=${DOTNET_ROLL_FORWARD:-Major}
STAMP=$(date -u +%Y%m%dT%H%M%SZ)
LOG="$WORK/evidence/generate-$STAMP.log"
exec > >(tee "$LOG") 2>&1
CLI_DIR="$WORK/cli-$VERSION"
CLI="$CLI_DIR/tools/net6.0/any/Il2CppInterop.CLI.dll"
if [[ ! -f $CLI ]]; then
  PKG="$WORK/il2cppinterop.cli.$VERSION.nupkg"
  curl --fail --location --retry 2 --max-time 120 \
    "https://api.nuget.org/v3-flatcontainer/il2cppinterop.cli/$VERSION/il2cppinterop.cli.$VERSION.nupkg" -o "$PKG"
  mkdir -p "$CLI_DIR"
  unzip -q -o "$PKG" -d "$CLI_DIR"
fi
BASE=${UNITY_BASE_LIBS:-$WORK/unity-base-$UNITY_BASE_VERSION}
if [[ -z ${UNITY_BASE_LIBS:-} && ! -f $BASE/UnityEngine.CoreModule.dll ]]; then
  ZIP="$WORK/unity-$UNITY_BASE_VERSION.zip"
  curl --fail --location --retry 2 --max-time 120 \
    "https://unity.bepinex.dev/libraries/$UNITY_BASE_VERSION.zip" -o "$ZIP"
  mkdir -p "$BASE"
  unzip -q -o "$ZIP" -d "$BASE"
  # Some upstream ZIP entries extract with no owner read permission.
  chmod -R u+rwX "$BASE"
fi
BASE=$(realpath "$BASE")
[[ -f $BASE/UnityEngine.CoreModule.dll ]]
STAGE=$(mktemp -d "$WORK/generated-stage.XXXXXX")
printf 'Unity target=%s; base libraries=%s; input=%s; stage=%s\n' "$UNITY" "$BASE" "$DUMMY" "$STAGE"
"$DOTNET" "$CLI" --version
"$DOTNET" "$CLI" generate --help > "$WORK/evidence/cli-generate-help-$VERSION.txt"
# No GameAssembly/x86 xref analysis for the Android ARM64 input.
# Without a native binary the stock generator uses FieldWriteWbarrierStub
# for reference-field writes. Validate/adapt GC barriers before such writes.
CMD=("$DOTNET" "$CLI" generate --input "$DUMMY" --output "$STAGE" --unity "$BASE" --no-xref-cache --no-parallel)
printf 'Command:'; printf ' %q' "${CMD[@]}"; printf '\n'
"${CMD[@]}"
COUNT=$(find "$STAGE" -maxdepth 1 -type f -name '*.dll' | wc -l)
[[ $COUNT -gt 0 && -s $STAGE/Assembly-CSharp.dll && -s $STAGE/Il2Cppmscorlib.dll ]]
if [[ -e $OUT ]]; then
  mv "$OUT" "$WORK/interop-before-$STAMP-$$"
fi
mv "$STAGE" "$OUT"
(cd "$OUT" && sha256sum ./*.dll) > "$WORK/evidence/interop-sha256-$STAMP.txt"
printf 'interop assemblies: %s; output=%s; log=%s\n' "$COUNT" "$OUT" "$LOG"
