"""Optuna search over the P8 rule knobs (UW4SR_P8P_*, UW4SR_SAVE_GOLD/SAVE_MAXDAYS) on P8 phase-start snapshots. Dev benchmark only.

  python optuna_p8.py --snaps /content/drive/MyDrive/uw4_cl/snaps_p8 --train 24 --holdout 8 --trials 80 --workers 8 \
      --base-env "UW4SR_KITE=none UW4SR_VILLAGE=0 UW4SR_WAF11=0 UW4SR_KNIFE=1 UW4SR_P8_V2=1 UW4SR_NAV_FIX=1"

Objective (minimised): mean over the training snapshots of min(P8 days, 5000), P8 days = PhaseDays[9] - PhaseDays[8]
(never reaching P9 counts 5000; each resume gets 5000 days past its snapshot). Trial 0 is the current defaults.
The study is an SQLite DB on Drive (worked on a local copy, copied back after every trial): rerun the same command after a
disconnect and it goes on. At the end the best trial and the defaults are run on the held-out snapshots and compared.
docs/claude_line/W_參數搜尋.md.
"""
import argparse, concurrent.futures, json, os, random, re, shutil, subprocess, sys, tempfile
from pathlib import Path

try:
    import optuna
except ImportError:
    subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", "optuna"])
    import optuna

CAP = 5000
# name: (default, low, high, step; None = float). Defaults must match csharp/Uw4.Rl.Bot/Player/SpeedrunFlags.cs.
SPACE = {
    "RICH_ON": (1_000_000, 300_000, 3_000_000, 50_000),
    "RICH_OFF": (300_000, 50_000, 1_000_000, 50_000),
    "RICH_RAPID": (2, 1, 4, 1),
    "REBUILD_SHIPS": (4, 3, 5, 1),
    "HEALTHY_HULL": (0.80, 0.50, 0.95, None),
    "GUARD_DIST": (400, 0, 1000, 50),
    "HUNT_RATIO": (2.0, 1.0, 3.0, None),
    "FINISH_RATIO": (3.0, 2.0, 4.5, None),
    "DECLARE_DIST": (1800, 800, 3000, 100),
    "FINISH_DIST": (2600, 1200, 4000, 100),
    "DRY_HUNTS": (2, 1, 5, 1),
    "ENGAGE": (1.8, 1.0, 2.5, None),
    "RETREAT_HULL": (0.4, 0.2, 0.6, None),
    "FB_MISSES": (2, 1, 4, 1),
    "FB_BAN": (60, 10, 240, 10),
    "SAVE_GOLD": (0, 0, 3_000_000, 250_000),  # UW4SR_SAVE_GOLD (0 = no saving loop); default taken from --base-env
    "SAVE_MAXDAYS": (900, 100, 900, 50),  # UW4SR_SAVE_MAXDAYS
}

ap = argparse.ArgumentParser()
ap.add_argument("--snaps", required=True, help="dir with s<seed>_p8.json")
ap.add_argument("--train", type=int, default=24)
ap.add_argument("--holdout", type=int, default=8)
ap.add_argument("--trials", type=int, default=80, help="total completed trials wanted in the study (incl. earlier sessions)")
ap.add_argument("--workers", type=int, default=8)
ap.add_argument("--base-env", default="", help='"K=V K=V" fixed flags for every run')
ap.add_argument("--to-end", action="store_true", help="score days to the official ending instead of to P9 start")
ap.add_argument("--bot", default="/content/uw4/bot", help="dir with the Uw4.Rl.Bot executable")
ap.add_argument("--root", default="/content/uw4", help="game root (data/)")
ap.add_argument("--db", default="/content/drive/MyDrive/uw4_cl/optuna/p8.db")
ap.add_argument("--study", default="p8")
ap.add_argument("--sampler", choices=["tpe", "cmaes"], default="tpe")
ap.add_argument("--no-save", action="store_true", help="do not search SAVE_GOLD/SAVE_MAXDAYS")
ap.add_argument("--minutes", default="12", help="wall-clock limit per resume (bot --minutes)")
a = ap.parse_args()

exe = str(next(p for p in (Path(a.bot) / "Uw4.Rl.Bot", Path(a.bot) / "Uw4.Rl.Bot.exe") if p.exists()))
base = dict(kv.split("=", 1) for kv in a.base_env.split())
space = {k: v for k, v in SPACE.items() if not (a.no_save and k.startswith("SAVE_"))}
defaults = {k: v[0] for k, v in space.items()}
for k in ("SAVE_GOLD", "SAVE_MAXDAYS"):
    if k in defaults and "UW4SR_" + k in base: defaults[k] = int(base["UW4SR_" + k])


def head(p):  # seed/phase/day sit in the first bytes of a snapshot
    s = p.open(encoding="utf-8").read(200)
    return {k: int(re.search(rf'"{k}":(\d+)', s).group(1)) for k in ("seed", "phase", "day")}


snaps = [(p, head(p)) for p in Path(a.snaps).glob("s*_p8.json")]
snaps = sorted([(p, h) for p, h in snaps if h["phase"] == 8], key=lambda x: x[1]["seed"])  # a _p8 file can hold P9 already
random.Random(0).shuffle(snaps)
train, hold = snaps[:a.train], snaps[a.train:a.train + a.holdout]
print(f"{len(snaps)} P8 snapshots: train {[h['seed'] for _, h in train]} holdout {[h['seed'] for _, h in hold]}", flush=True)


def env_of(p):
    e = {("UW4SR_" if k.startswith("SAVE_") else "UW4SR_P8P_") + k: str(v) for k, v in p.items()}
    if "RICH_OFF" in p: e["UW4SR_P8P_RICH_OFF"] = str(min(p["RICH_OFF"], p["RICH_ON"]))
    return e


def run(snap, h, env):
    cmd = [exe, "woodin-speedrun", "--root", a.root, "--gate", "4", "--resume", str(snap)] + ([] if a.to_end else ["--until-phase", "8"]) + [
           "--max-days", str(h["day"] + CAP), "--max-steps", "400000", "--minutes", a.minutes]
    try:
        out = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace",
                             env={**os.environ, **base, **env}, timeout=int(a.minutes) * 60 + 300).stdout
    except subprocess.TimeoutExpired:
        return CAP
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", out)
    if a.to_end:  # days from snapshot to the official ending (P8 + P9), so a weak hand-off into P9 counts
        j = json.loads(m.group(1)) if m else {}
        return min(j["Days"] - h["day"], CAP) if "official ending" in j.get("Stop", "") else CAP
    pd = json.loads(m.group(1))["PhaseDays"] if m else []
    return min(pd[9] - pd[8], CAP) if len(pd) > 9 and pd[9] >= 0 and pd[8] >= 0 else CAP


def run_all(subset, env):
    with concurrent.futures.ThreadPoolExecutor(a.workers) as ex:
        days = list(ex.map(lambda s: run(s[0], s[1], env), subset))
    return {h["seed"]: d for (_, h), d in zip(subset, days)}


def objective(trial):
    p = {k: trial.suggest_float(k, lo, hi) if st is None else trial.suggest_int(k, lo, hi, step=st) for k, (_, lo, hi, st) in space.items()}
    days = run_all(train, env_of(p))
    trial.set_user_attr("days", days)
    trial.set_user_attr("ok", sum(d < CAP for d in days.values()))
    v = sum(days.values()) / len(days)
    print(f"trial {trial.number}: mean {v:.0f} ok {trial.user_attrs['ok']}/{len(days)} {days}", flush=True)
    return v


db = Path(a.db)
db.parent.mkdir(parents=True, exist_ok=True)
local = Path(tempfile.gettempdir()) / f"optuna_{a.study}_{db.name}"
if db.exists(): shutil.copy(db, local)
if a.sampler == "cmaes":
    try: import cmaes  # noqa: F401
    except ImportError: subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", "cmaes"])
sampler = optuna.samplers.TPESampler(multivariate=True, n_startup_trials=10) if a.sampler == "tpe" \
    else optuna.samplers.CmaEsSampler(x0=defaults, with_margin=True)
study = optuna.create_study(storage=f"sqlite:///{local.as_posix()}", study_name=a.study, direction="minimize", sampler=sampler, load_if_exists=True)
setup = {"base_env": a.base_env, "train": [h["seed"] for _, h in train], "space": sorted(space)}
if not study.trials:
    for k, v in setup.items(): study.set_user_attr(k, v)
    study.enqueue_trial(defaults)
elif any(study.user_attrs.get(k) != v for k, v in setup.items()):
    sys.exit(f"study '{a.study}' was made with other settings {study.user_attrs}; use a new --study name")
for t in study.get_trials(deepcopy=False, states=(optuna.trial.TrialState.RUNNING,)):  # cut off by a disconnect
    study.tell(t.number, state=optuna.trial.TrialState.FAIL)
optuna.logging.set_verbosity(optuna.logging.WARNING)
done = len(study.get_trials(deepcopy=False, states=(optuna.trial.TrialState.COMPLETE,)))
study.optimize(objective, n_trials=max(0, a.trials - done), callbacks=[lambda s, t: shutil.copy(local, db)])
shutil.copy(local, db)

best = study.best_trial
base_t = next((t for t in study.trials if t.state.name == "COMPLETE" and t.params == defaults), None)
print(f"\nbest trial {best.number}: train mean {best.value:.0f} ok {best.user_attrs['ok']}/{len(train)}"
      + (f" (defaults: {base_t.value:.0f} ok {base_t.user_attrs['ok']})" if base_t else ""))
print("best env: " + " ".join(f"{k}={v}" for k, v in env_of(best.params).items()))
if hold:
    d0, d1 = run_all(hold, {}), run_all(hold, env_of(best.params))
    print("\nholdout  seed  defaults  best")
    for s in d0: print(f"         {s:>4}  {d0[s]:>8}  {d1[s]:>4}")
    m0, m1 = sum(d0.values()) / len(d0), sum(d1.values()) / len(d1)
    print(f"mean            {m0:>8.0f}  {m1:>4.0f}   ok {sum(d < CAP for d in d0.values())} vs {sum(d < CAP for d in d1.values())} of {len(d0)}")
    (db.parent / f"{a.study}_holdout.json").write_text(json.dumps({"trial": best.number, "params": best.params, "defaults": d0, "best": d1}), encoding="utf-8")
