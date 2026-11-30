#!/usr/bin/env bash
# 上传前自检：只检查已暂存/已跟踪文件，避免把游戏资源、密钥、口令带进仓库。
# 用法：tools/preflight-publish.sh
set -uo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
cd "$ROOT"
fail=0

mapfile -t files < <(git ls-files)
if [ ${#files[@]} -eq 0 ]; then
  echo "没有已暂存文件：先执行 git add -A" >&2
  exit 2
fi
echo "检查 ${#files[@]} 个已跟踪文件"

echo
echo "== 1. 大文件（GitHub 单文件上限 100MB）=="
for f in "${files[@]}"; do
  [ -f "$f" ] || continue
  size=$(stat -c %s "$f" 2>/dev/null || echo 0)
  if [ "$size" -ge 104857600 ]; then
    echo "ERROR ${size}B $f"; fail=1
  elif [ "$size" -ge 5242880 ]; then
    echo "WARN  ${size}B $f"
  fi
done

echo
echo "== 2. 禁止入库的二进制/资源 =="
for f in "${files[@]}"; do
  case "$f" in
    *.apk|*.aab|*.so|*.dll|*.zip|*.keystore|*.jks|*.p12|runtime.zip|*/jniLibs/*)
      echo "ERROR 禁止文件 $f"; fail=1;;
  esac
done

echo
echo "== 3. 口令/私钥/内网地址 =="
patterns='storepass|keypass|--ks-pass|BEGIN [A-Z ]*PRIVATE KEY|api[_-]?key|secret[_-]?key|password[[:space:]]*='
hits=$(git grep -nIE "$patterns" -- "${files[@]}" 2>/dev/null \
  | grep -v 'tools/preflight-publish.sh' \
  | grep -v 'GGBH_KS_PASS' || true)
if [ -n "$hits" ]; then echo "$hits"; fail=1; else echo "无命中"; fi

ip_hits=$(git grep -nIE '\b([0-9]{1,3}\.){3}[0-9]{1,3}\b' -- "${files[@]}" 2>/dev/null \
  | grep -vE '127\.0\.0\.1|0\.0\.0\.0|192\.168\.|10\.|255\.255|版本|version' || true)
if [ -n "$ip_hits" ]; then echo "疑似公网 IP："; echo "$ip_hits"; fail=1; else echo "无公网 IP"; fi

echo
if [ "$fail" -eq 0 ]; then
  echo "PASS：可以提交并推送"
else
  echo "FAIL：先处理上面标 ERROR 的项"
fi
exit "$fail"
