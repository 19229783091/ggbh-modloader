#!/usr/bin/env bash
# 拉第三方源码（国内直连 GitHub 不稳，统一走 codeload）
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
CPP="$ROOT/app/src/main/cpp/third_party"
mkdir -p "$CPP"

fetch () { # name url path-in-tar
  local name=$1 url=$2 inner=$3
  [ -d "$CPP/$name" ] && { echo "skip $name"; return; }
  echo "fetch $name"
  curl -sSL -o "/tmp/$name.tgz" "$url"
  rm -rf "/tmp/$name.x" && mkdir -p "/tmp/$name.x"
  tar xzf "/tmp/$name.tgz" -C "/tmp/$name.x"
  mkdir -p "$CPP/$name" && cp -a "/tmp/$name.x/$inner/." "$CPP/$name/"
}

fetch and64inlinehook \
  "https://codeload.github.com/Rprop/And64InlineHook/tar.gz/refs/heads/master" \
  "And64InlineHook-master"

# 可选后端（只有 -DGGBH_USE_DOBBY=ON 才会用到）
if [ "${WITH_DOBBY:-0}" = "1" ]; then
  fetch dobby "https://codeload.github.com/jmpews/Dobby/tar.gz/refs/heads/master" "Dobby-master"
  # Dobby master 的 arm64 闭包桥用了 Mach-O 方言，ELF 下必须改写
  ASM="$CPP/dobby/source/TrampolineBridge/ClosureTrampolineBridge/arm64/closure_bridge_arm64.asm"
  if [ -f "$ASM" ]; then
    sed -i 's|adrp TMP_REG_0, cdecl(common_closure_bridge_handler)@PAGE|adrp TMP_REG_0, common_closure_bridge_handler|' "$ASM"
    sed -i 's|add TMP_REG_0, TMP_REG_0, cdecl(common_closure_bridge_handler)@PAGEOFF|add TMP_REG_0, TMP_REG_0, :lo12:common_closure_bridge_handler|' "$ASM"
  fi
fi
echo "deps ready"
