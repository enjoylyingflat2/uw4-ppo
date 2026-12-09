"""Stage C training loop: Masked Behavioral Cloning warm-start -> MaskablePPO fine-tuning.

Uses sb3_contrib.MaskablePPO + ActionMasker(Uw4MacroEnv) with shared MlpPolicy weights
so BC warm-start transfers directly into PPO without architecture mismatch.
"""
from __future__ import annotations

import argparse
import copy
import json
import multiprocessing
import time
from pathlib import Path
from typing import Callable

import numpy as np
import torch
import torch.nn.functional as F
from sb3_contrib import MaskablePPO
from sb3_contrib.common.wrappers import ActionMasker
from stable_baselines3.common.callbacks import BaseCallback
from stable_baselines3.common.vec_env import DummyVecEnv, SubprocVecEnv

from uw4_env import Uw4MacroEnv


def mask_fn(env: Uw4MacroEnv) -> np.ndarray:
    return env.action_masks()


def make_env(
    bot_exe: str,
    core_root: str,
    hero: int,
    max_days: int,
    max_steps: int,
    seed_offset: int,
) -> Callable[[], ActionMasker]:
    def _init() -> ActionMasker:
        env = Uw4MacroEnv(
            bot_exe=bot_exe,
            core_root=core_root,
            hero=hero,
            fast_mode=True,
            max_days=max_days,
            max_steps=max_steps,
        )
        env._episode_idx = seed_offset
        return ActionMasker(env, mask_fn)

    return _init


def bc_warmstart(
    model: MaskablePPO,
    bc_path: Path,
    epochs: int,
    batch_size: int,
    lr: float,
    critic_epochs: int = 50,
    critic_lr: float = 3e-3,
) -> dict[str, float]:
    data = np.load(bc_path)
    obs = torch.as_tensor(data["obs"], dtype=torch.float32, device=model.device)
    masks = torch.as_tensor(data["mask"], dtype=torch.bool, device=model.device)
    actions = torch.as_tensor(data["actions"], dtype=torch.long, device=model.device)
    weights = torch.as_tensor(data["weights"], dtype=torch.float32, device=model.device)
    weights = weights / weights.mean().clamp_min(1e-6)
    has_returns = "returns" in data
    returns = torch.as_tensor(data["returns"], dtype=torch.float32, device=model.device) if has_returns else None

    policy = model.policy
    policy.train()
    actor_params = list(policy.mlp_extractor.policy_net.parameters()) + list(policy.action_net.parameters())
    opt = torch.optim.Adam(actor_params, lr=lr)
    n = obs.shape[0]
    first_loss = 0.0
    last_loss = 0.0
    last_acc = 0.0

    for ep in range(1, epochs + 1):
        perm = torch.randperm(n, device=model.device)
        tot_loss = 0.0
        tot_correct = 0
        for start in range(0, n, batch_size):
            idx = perm[start : start + batch_size]
            b_obs = obs[idx]
            b_mask = masks[idx]
            b_act = actions[idx]
            b_w = weights[idx]

            features = policy.extract_features(b_obs)
            latent_pi, _ = policy.mlp_extractor(features)
            logits = policy.action_net(latent_pi)
            masked_logits = logits.masked_fill(~b_mask, -1e8)
            per_sample = F.cross_entropy(masked_logits, b_act, reduction="none")
            loss = (per_sample * b_w).mean()

            opt.zero_grad()
            loss.backward()
            torch.nn.utils.clip_grad_norm_(actor_params, 1.0)
            opt.step()

            tot_loss += float(loss.item()) * len(idx)
            preds = masked_logits.argmax(dim=-1)
            tot_correct += int((preds == b_act).sum().item())

        avg_loss = tot_loss / n
        acc = tot_correct / n
        if ep == 1:
            first_loss = avg_loss
        last_loss = avg_loss
        last_acc = acc
        if ep == 1 or ep == epochs or ep % max(1, epochs // 5) == 0:
            print(f"[BC] epoch {ep:02d}/{epochs:02d} loss={avg_loss:.4f} acc={acc:.3f}", flush=True)

    critic_last_loss = 0.0
    critic_ev = 0.0
    if has_returns and returns is not None and critic_epochs > 0:
        critic_params = list(policy.mlp_extractor.value_net.parameters()) + list(policy.value_net.parameters())
        c_opt = torch.optim.Adam(critic_params, lr=critic_lr)
        for ep in range(1, critic_epochs + 1):
            perm = torch.randperm(n, device=model.device)
            tot_c = 0.0
            for start in range(0, n, batch_size):
                idx = perm[start : start + batch_size]
                b_obs = obs[idx]
                b_ret = returns[idx]
                features = policy.extract_features(b_obs)
                _, latent_vf = policy.mlp_extractor(features)
                v_pred = policy.value_net(latent_vf).squeeze(-1)
                c_loss = F.smooth_l1_loss(v_pred, b_ret, beta=5.0)
                c_opt.zero_grad()
                c_loss.backward()
                torch.nn.utils.clip_grad_norm_(critic_params, 1.0)
                c_opt.step()
                tot_c += float(c_loss.item()) * len(idx)
            critic_last_loss = tot_c / n
            if ep == 1 or ep == critic_epochs or ep % max(1, critic_epochs // 5) == 0:
                with torch.no_grad():
                    _, lv_all = policy.mlp_extractor(policy.extract_features(obs))
                    v_all = policy.value_net(lv_all).squeeze(-1)
                    var_y = float(returns.var().item())
                    critic_ev = 1.0 - float((returns - v_all).var().item()) / max(1e-6, var_y)
                print(
                    f"[CRITIC-BURNIN] epoch {ep:02d}/{critic_epochs:02d} huber={critic_last_loss:.4f} ev={critic_ev:.3f}",
                    flush=True,
                )

    return {
        "bc_samples": float(n),
        "bc_first_loss": first_loss,
        "bc_last_loss": last_loss,
        "bc_acc": last_acc,
        "critic_burnin_loss": critic_last_loss,
        "critic_burnin_ev": critic_ev,
    }


class KlToBcAnchorCallback(BaseCallback):
    """Proximal KL-to-BC anchor after each PPO rollout update to prevent catastrophic policy drift."""

    def __init__(self, bc_path: Path, ref_policy: torch.nn.Module, kl_coef: float, anchor_lr: float, batch_size: int = 256, steps_per_iter: int = 4) -> None:
        super().__init__()
        data = np.load(bc_path)
        self._obs = torch.as_tensor(data["obs"], dtype=torch.float32)
        self._masks = torch.as_tensor(data["mask"], dtype=torch.bool)
        self._ref = ref_policy
        self._ref.eval()
        for p in self._ref.parameters():
            p.requires_grad_(False)
        self._kl_coef = kl_coef
        self._anchor_lr = anchor_lr
        self._batch_size = batch_size
        self._steps_per_iter = steps_per_iter
        self._iter = 0
        self._opt: torch.optim.Optimizer | None = None

    def _on_step(self) -> bool:
        return True

    def _on_rollout_start(self) -> None:
        self._iter += 1
        if self._iter <= 1 or self._kl_coef <= 0:
            return
        policy = self.model.policy
        dev = self.model.device
        if self._opt is None:
            actor_params = list(policy.mlp_extractor.policy_net.parameters()) + list(policy.action_net.parameters())
            self._opt = torch.optim.Adam(actor_params, lr=self._anchor_lr)
        obs = self._obs.to(dev)
        masks = self._masks.to(dev)
        n = obs.shape[0]
        policy.train()
        tot_kl = 0.0
        for _ in range(self._steps_per_iter):
            idx = torch.randint(0, n, (min(self._batch_size, n),), device=dev)
            b_obs = obs[idx]
            b_mask = masks[idx]
            with torch.no_grad():
                ref_lp, _ = self._ref.mlp_extractor(self._ref.extract_features(b_obs))
                ref_logits = self._ref.action_net(ref_lp).masked_fill(~b_mask, -1e8)
                ref_probs = F.softmax(ref_logits, dim=-1)
            lp, _ = policy.mlp_extractor(policy.extract_features(b_obs))
            cur_logits = policy.action_net(lp).masked_fill(~b_mask, -1e8)
            cur_logp = F.log_softmax(cur_logits, dim=-1)
            kl = (ref_probs * (ref_probs.clamp_min(1e-8).log() - cur_logp)).sum(dim=-1).mean()
            loss = self._kl_coef * kl
            self._opt.zero_grad()
            loss.backward()
            torch.nn.utils.clip_grad_norm_(policy.parameters(), 0.5)
            self._opt.step()
            tot_kl += float(kl.item())
        print(f"[KL-ANCHOR] iter={self._iter - 1} mean_kl_to_bc={tot_kl / self._steps_per_iter:.4f}", flush=True)


def _eval_one_seed(args: tuple[str, str, str, int, int, int, int]) -> dict[str, object]:
    ckpt_path, bot_exe, core_root, hero, seed, max_days, max_steps = args
    torch.set_num_threads(1)
    model = MaskablePPO.load(ckpt_path, device="cpu")
    env = Uw4MacroEnv(bot_exe=bot_exe, core_root=core_root, hero=hero, fast_mode=True, max_days=max_days, max_steps=max_steps)
    t0 = time.time()
    try:
        obs, info = env.reset(seed=seed)
        done = False
        macro_steps = 0
        while not done:
            action, _ = model.predict(obs, action_masks=info["action_mask"], deterministic=True)
            obs, _r, term, trunc, info = env.step(int(action))
            done = term or trunc
            macro_steps += 1
        stop = str(info["stop_reason"])
        clear = bool(info["ending_reached"])
        if clear:
            stop_kind = "clear"
        elif "GameOver" in stop:
            stop_kind = "game_over"
        elif "標題" in stop:
            stop_kind = "back_to_title"
        elif "停止" in stop:
            stop_kind = "stalled"
        else:
            stop_kind = "day_limit"
        return {
            "seed": seed,
            "clear": clear,
            "days": int(info["days"]),
            "steps": int(info["steps"]),
            "certs": f"{info['certs']}/7",
            "macro_steps": macro_steps,
            "gold": int(info["gold"]),
            "stop": stop,
            "stop_kind": stop_kind,
            "sec": round(time.time() - t0, 1),
        }
    finally:
        env.close()


def evaluate_policy(
    ckpt_path: Path,
    bot_exe: str,
    core_root: str,
    hero: int,
    eval_seeds: list[int],
    max_days: int,
    max_steps: int,
    eval_workers: int = 1,
) -> list[dict[str, object]]:
    import concurrent.futures

    jobs = [(str(ckpt_path), bot_exe, core_root, hero, s, max_days, max_steps) for s in eval_seeds]
    rows: list[dict[str, object]] = []
    if eval_workers > 1 and len(jobs) > 1:
        ctx = multiprocessing.get_context("spawn")
        with concurrent.futures.ProcessPoolExecutor(max_workers=eval_workers, mp_context=ctx) as ex:
            for row in ex.map(_eval_one_seed, jobs):
                rows.append(row)
                print(
                    f"[EVAL] s={row['seed']:>2} clear={str(row['clear']):<5} certs={row['certs']} "
                    f"days={row['days']:>5} kind={row['stop_kind']:<13} sec={row['sec']}",
                    flush=True,
                )
    else:
        for job in jobs:
            row = _eval_one_seed(job)
            rows.append(row)
            print(
                f"[EVAL] s={row['seed']:>2} clear={str(row['clear']):<5} certs={row['certs']} "
                f"days={row['days']:>5} kind={row['stop_kind']:<13} sec={row['sec']}",
                flush=True,
            )
    rows.sort(key=lambda r: int(r["seed"]))
    print("JSON_EVAL:" + json.dumps(rows, ensure_ascii=False), flush=True)
    return rows


def main() -> None:
    ap = argparse.ArgumentParser(description="UW4 Masked BC + MaskablePPO trainer")
    ap.add_argument("--bot", required=True)
    ap.add_argument("--root", required=True)
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--bc-data", default="", help="Optional .npz from collect_bc.py for warm-start")
    ap.add_argument("--bc-epochs", type=int, default=40)
    ap.add_argument("--bc-batch", type=int, default=128)
    ap.add_argument("--bc-lr", type=float, default=1e-3)
    ap.add_argument("--critic-epochs", type=int, default=50, help="Critic burn-in epochs on BC Monte-Carlo returns")
    ap.add_argument("--critic-lr", type=float, default=3e-3)
    ap.add_argument("--ppo-steps", type=int, default=2048, help="Total MaskablePPO timesteps (0 = BC only)")
    ap.add_argument("--n-envs", type=int, default=2)
    ap.add_argument("--n-steps", type=int, default=128)
    ap.add_argument("--batch-size", type=int, default=64)
    ap.add_argument("--ppo-lr", type=float, default=5e-5)
    ap.add_argument("--clip-range", type=float, default=0.15)
    ap.add_argument("--ent-coef", type=float, default=0.005)
    ap.add_argument("--kl-bc-coef", type=float, default=0.25, help="Proximal KL-to-BC anchor strength (0 = disabled)")
    ap.add_argument("--hero", type=int, default=5)
    ap.add_argument("--max-days", type=int, default=10000)
    ap.add_argument("--max-steps", type=int, default=600000)
    ap.add_argument("--eval-seeds", default="", help="Comma-separated eval seeds (optional)")
    ap.add_argument("--eval-workers", type=int, default=1)
    ap.add_argument("--eval-bc", action="store_true", help="Also evaluate bc_warmstart.zip on --eval-seeds")
    ap.add_argument("--load", default="", help="Optional existing MaskablePPO .zip to resume")
    args = ap.parse_args()

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    env_fns = [
        make_env(args.bot, args.root, args.hero, args.max_days, args.max_steps, seed_offset=100 * i)
        for i in range(args.n_envs)
    ]
    vec_env = SubprocVecEnv(env_fns, start_method="spawn") if args.n_envs > 1 else DummyVecEnv(env_fns)

    try:
        if args.load:
            model = MaskablePPO.load(args.load, env=vec_env)
            print(f"[INIT] Loaded checkpoint {args.load}", flush=True)
        else:
            model = MaskablePPO(
                "MlpPolicy",
                vec_env,
                learning_rate=args.ppo_lr,
                n_steps=args.n_steps,
                batch_size=args.batch_size,
                clip_range=args.clip_range,
                gamma=0.995,
                gae_lambda=0.95,
                ent_coef=args.ent_coef,
                policy_kwargs={"net_arch": [128, 128]},
                verbose=1,
            )

        metrics: dict[str, object] = {}
        latest_ckpt = out_dir / "bc_warmstart.zip"
        bc_ckpt = out_dir / "bc_warmstart.zip"
        callback = None
        if args.bc_data:
            bc_metrics = bc_warmstart(
                model,
                Path(args.bc_data),
                args.bc_epochs,
                args.bc_batch,
                args.bc_lr,
                critic_epochs=args.critic_epochs,
                critic_lr=args.critic_lr,
            )
            metrics.update(bc_metrics)
            model.save(bc_ckpt)
            latest_ckpt = bc_ckpt
            print(f"[BC] Saved warm-start model to {bc_ckpt}", flush=True)
            if args.ppo_steps > 0 and args.kl_bc_coef > 0:
                ref_pol = copy.deepcopy(model.policy)
                callback = KlToBcAnchorCallback(
                    Path(args.bc_data),
                    ref_pol,
                    kl_coef=args.kl_bc_coef,
                    anchor_lr=max(args.ppo_lr, 1e-4),
                )

        if args.ppo_steps > 0:
            t0 = time.time()
            model.learn(total_timesteps=args.ppo_steps, reset_num_timesteps=not bool(args.load), callback=callback)
            latest_ckpt = out_dir / "ppo_latest.zip"
            model.save(latest_ckpt)
            metrics["ppo_steps"] = args.ppo_steps
            metrics["ppo_sec"] = round(time.time() - t0, 1)
            print(f"[PPO] Finished {args.ppo_steps} steps in {metrics['ppo_sec']}s -> {latest_ckpt}", flush=True)
        elif not args.bc_data:
            latest_ckpt = out_dir / "init_model.zip"
            model.save(latest_ckpt)

        vec_env.close()
        vec_env = None

        if args.eval_seeds:
            eval_seeds: list[int] = []
            for part in args.eval_seeds.split(","):
                part = part.strip()
                if not part:
                    continue
                if "-" in part:
                    a, b = part.split("-", 1)
                    eval_seeds.extend(range(int(a), int(b) + 1))
                else:
                    eval_seeds.append(int(part))
            if args.eval_bc and bc_ckpt.exists() and latest_ckpt != bc_ckpt:
                print("=== EVAL BC WARMSTART ===", flush=True)
                metrics["eval_bc"] = evaluate_policy(
                    bc_ckpt,
                    args.bot,
                    args.root,
                    args.hero,
                    eval_seeds,
                    args.max_days,
                    args.max_steps,
                    eval_workers=args.eval_workers,
                )
                print("JSON_EVAL_BC:" + json.dumps(metrics["eval_bc"], ensure_ascii=False), flush=True)
            print("=== EVAL LATEST POLICY ===", flush=True)
            metrics["eval"] = evaluate_policy(
                latest_ckpt,
                args.bot,
                args.root,
                args.hero,
                eval_seeds,
                args.max_days,
                args.max_steps,
                eval_workers=args.eval_workers,
            )

        (out_dir / "train_summary.json").write_text(
            json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8"
        )
    finally:
        if vec_env is not None:
            vec_env.close()


if __name__ == "__main__":
    main()
