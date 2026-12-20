#!/bin/bash
# usage: advise_gem.sh <task.md> <reply-log>   GPT-6.3 critique for gem01 (analysis only). enjoy first, chen on usage limit.
T="$1"; L="$2"
run() {
  CODEX_HOME=$1 codex exec --skip-git-repo-check -s danger-full-access -c approval_policy="never" -C D:/UW4_ALGO/_gem -m gpt-6.3-astra -c model_reasoning_effort="high" "$2" < /dev/null >> "$L" 2>&1
  echo "exit $? ($1)" >> "$L"
}
P="$(cat "$T")"
run "$HOME/.aisw/profiles/codex/enjoy" "$P"
if tail -c 4000 "$L" | grep -q "hit your usage limit"; then
  echo "[advise_gem] enjoy hit usage limit -> chen" >> "$L"
  run "$HOME/.codex" "$P

（接續：前一個帳號額度用完。若你的報告檔已存在，先讀它，從中斷處補完。）"
fi
