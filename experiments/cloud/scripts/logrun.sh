#!/bin/bash
# usage: logrun.sh seed  -> /home/claude/exp/logs/s<seed>.log/.out
s=$1
cd /home/claude/exp/logs
[ -s s$s.out ] && grep -q SPEEDRUN_JSON s$s.out && exit 0
UW4T_ABORT_NO192_DAY=4200 /home/claude/bin_tun2/Uw4.Rl.Bot woodin-speedrun --root /home/claude/uw4-game --gate 4 --seed $s --max-days 6000 --max-steps 400000 --minutes 12 --log-out /home/claude/exp/logs/s$s.log > s$s.out 2>&1
