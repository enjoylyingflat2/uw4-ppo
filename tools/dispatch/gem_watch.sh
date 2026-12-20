#!/bin/bash
# gem01 watcher: exits (to wake Claude) when agy ends, stalls 45 min, or the active account's 5h quota drops below 15%.
for i in $(seq 1 36); do
  sleep 600
  if ! tasklist 2>/dev/null | grep -qi "agy.exe"; then echo "agy 已結束"; exit 0; fi
  recent=$(find /d/UW4_ALGO/_gem /d/UW4_REPLAY/artifacts -newermt "-45 minutes" -type f 2>/dev/null | grep -v "/.git/" | head -1)
  if [ -z "$recent" ]; then echo "45 分鐘沒有檔案變動，可能卡住"; exit 0; fi
  q=$(powershell.exe -NoProfile -Command "\$o = agy -p '/usage' --output-format json | Out-String | ConvertFrom-Json; ((\$o.command.data.groups | ? { \$_.name -eq 'Gemini Models' }).buckets | ? { \$_.window -eq '5h' }).remaining_fraction" 2>/dev/null | tr -d '\r')
  if [ -n "$q" ] && awk "BEGIN{exit !($q < 0.15)}"; then echo "五小時額度剩 $q，準備換帳號"; exit 0; fi
done
echo "六小時監看結束"
