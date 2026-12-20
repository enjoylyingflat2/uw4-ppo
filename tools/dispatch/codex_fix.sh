#!/bin/bash
# usage: codex_fix.sh <task.md> <log>   Codex writes code in D:/UW4_GAME (owner 12/16). enjoy first, chen on usage limit.
T="$1"; L="$2"
run() {
  CODEX_HOME=$1 codex exec --skip-git-repo-check -s danger-full-access -c approval_policy="never" -C D:/UW4_GAME -m gpt-6.3-astra -c model_reasoning_effort="high" "$2" < /dev/null >> "$L" 2>&1
  echo "exit $? ($1)" >> "$L"
}
P="請完整讀這份任務檔並照做：$T"
run "$HOME/.aisw/profiles/codex/enjoy" "$P"
if tail -c 4000 "$L" | grep -q "hit your usage limit"; then
  echo "[codex_fix] enjoy hit usage limit -> chen" >> "$L"
  run "$HOME/.codex" "$P

（接續：前一個帳號額度用完。先看 D:/UW4_GAME 的 git log 與工作區、以及報告檔是否已存在，從中斷處繼續。）"
fi
