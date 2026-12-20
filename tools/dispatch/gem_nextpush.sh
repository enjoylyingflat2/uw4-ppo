#!/bin/bash
# wait until agy pushes a new commit on gem01 (author not Claude-only brief edits), then exit
base=$(git -C /d/UW4_ALGO/_gem rev-parse origin/gem01/huamei-a)
for i in $(seq 1 120); do
  sleep 120
  git -C /d/UW4_ALGO/_gem fetch -q origin 2>/dev/null
  now=$(git -C /d/UW4_ALGO/_gem rev-parse origin/gem01/huamei-a)
  if [ "$now" != "$base" ]; then echo "agy 推送了新進度：$(git -C /d/UW4_ALGO/_gem log -1 --format=%s origin/gem01/huamei-a)"; exit 0; fi
done
echo "四小時內沒有新推送"
