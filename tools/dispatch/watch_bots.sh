# Wake only when a bot opens a new branch or changes an issue/findings-type file. Every 20 min, up to 6 h.
S=/d/UW4_PPO/runs
cd /d/UW4_ALGO
snap() {
  for b in $(git for-each-ref --format='%(refname:short)' refs/remotes/origin | grep '^origin/bot0'); do
    echo "branch $b"
    git ls-tree -r $b | grep -iE 'ISSUES|issue-register|觀察|findings' | grep -v 'worklog/' | awk -v b=$b '{print b, $3, $4}'
  done
}
git fetch -q origin 2>/dev/null; snap > $S/bot_snap.txt
for i in $(seq 1 18); do
  sleep 1200
  git fetch -q origin 2>/dev/null
  snap > $S/bot_snap_now.txt
  if ! cmp -s $S/bot_snap.txt $S/bot_snap_now.txt; then echo "bot 問題表／發現類檔案或分支有變動："; diff $S/bot_snap.txt $S/bot_snap_now.txt | grep '^[<>]' | head -20; exit 0; fi
done
echo "六小時內 bot 沒有問題表類變動"
