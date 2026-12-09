"""Gymnasium / MaskablePPO wrapper for Uw4.Rl.Bot macro-bridge (JSON-lines IPC).

Red-line compliance:
- Strictly communicates via the observable 72-dim float vector and 16-dim bool action mask.
- Never reads seed/RngState in policy or obs; never clones or rolls back world state.
"""
from __future__ import annotations

import json
import subprocess
from pathlib import Path
from typing import Any, Optional

import gymnasium as gym
import numpy as np
from gymnasium import spaces

ACTION_COUNT = 16
OBS_DIM = 72


class Uw4MacroEnv(gym.Env):
    """Flat Discrete(16) macro-action Gymnasium environment backed by Uw4.Rl.Bot."""

    metadata = {"render_modes": []}

    def __init__(
        self,
        bot_exe: str | Path,
        core_root: str | Path,
        hero: int = 5,
        fast_mode: bool = True,
        max_days: int = 10000,
        max_steps: int = 600000,
        minutes: float = 30.0,
    ) -> None:
        super().__init__()
        self.bot_exe = str(bot_exe)
        self.core_root = str(core_root)
        self.hero = int(hero)
        self.fast_mode = bool(fast_mode)
        self.max_days = int(max_days)
        self.max_steps = int(max_steps)
        self.minutes = float(minutes)

        self.action_space = spaces.Discrete(ACTION_COUNT)
        self.observation_space = spaces.Box(
            low=-1.0, high=10.0, shape=(OBS_DIM,), dtype=np.float32
        )

        self._proc: Optional[subprocess.Popen[str]] = None
        self._last_mask = np.ones(ACTION_COUNT, dtype=bool)
        self._episode_idx = 0

    def _ensure_proc(self) -> subprocess.Popen[str]:
        if self._proc is None or self._proc.poll() is not None:
            cmd = [
                self.bot_exe,
                "macro-bridge",
                "--root",
                self.core_root,
                "--max-days",
                str(self.max_days),
                "--max-steps",
                str(self.max_steps),
                "--minutes",
                str(self.minutes),
            ]
            if self.fast_mode:
                cmd.append("--fast")
            self._proc = subprocess.Popen(
                cmd,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                encoding="utf-8",
                bufsize=1,
            )
        return self._proc

    def _rpc(self, payload: dict[str, Any]) -> dict[str, Any]:
        proc = self._ensure_proc()
        assert proc.stdin is not None and proc.stdout is not None
        proc.stdin.write(json.dumps(payload, ensure_ascii=False) + "\n")
        proc.stdin.flush()
        line = proc.stdout.readline()
        if not line:
            err = proc.stderr.read() if proc.stderr is not None else ""
            raise RuntimeError(f"Uw4.Rl.Bot macro-bridge closed unexpectedly: {err[:400]}")
        return json.loads(line)

    def action_masks(self) -> np.ndarray:
        """SB3-Contrib MaskablePPO hook: returns boolean array of shape (16,)."""
        return self._last_mask.copy()

    def reset(
        self,
        *,
        seed: Optional[int] = None,
        options: Optional[dict[str, Any]] = None,
    ) -> tuple[np.ndarray, dict[str, Any]]:
        super().reset(seed=seed)
        self._episode_idx += 1
        ep_seed = int(seed) if seed is not None else self._episode_idx
        record = ""
        if options and "record" in options:
            record = str(options["record"])
        resp = self._rpc(
            {"cmd": "reset", "hero": self.hero, "seed": ep_seed, "record": record}
        )
        return self._parse_reset(resp)

    def _parse_reset(self, resp: dict[str, Any]) -> tuple[np.ndarray, dict[str, Any]]:
        obs = np.asarray(resp["obs"], dtype=np.float32)
        mask = np.asarray(resp["action_mask"], dtype=bool)
        if not mask.any():
            raise RuntimeError("Empty action_mask returned from macro-bridge on reset")
        self._last_mask = mask
        info = self._extract_info(resp, mask)
        return obs, info

    def step(
        self, action: int
    ) -> tuple[np.ndarray, float, bool, bool, dict[str, Any]]:
        resp = self._rpc({"cmd": "step", "action": int(action)})
        obs = np.asarray(resp["obs"], dtype=np.float32)
        reward = float(resp["reward"])
        terminated = bool(resp["terminated"])
        truncated = bool(resp["truncated"])
        mask = np.asarray(resp["action_mask"], dtype=bool)
        if not mask.any():
            raise RuntimeError("Empty action_mask returned from macro-bridge on step")
        self._last_mask = mask
        info = self._extract_info(resp, mask)
        return obs, reward, terminated, truncated, info

    @staticmethod
    def _extract_info(resp: dict[str, Any], mask: np.ndarray) -> dict[str, Any]:
        return {
            "action_mask": mask,
            "days": int(resp["days"]),
            "steps": int(resp["steps"]),
            "gold": int(resp["gold"]),
            "certs": int(resp["certs"]),
            "ending_reached": bool(resp["ending_reached"]),
            "stop_reason": str(resp["stop_reason"]),
            "town_id": int(resp["town_id"]),
            "focus_region": int(resp["focus_region"]),
        }

    def close(self) -> None:
        if self._proc is not None and self._proc.poll() is None:
            try:
                assert self._proc.stdin is not None
                self._proc.stdin.write('{"cmd":"close"}\n')
                self._proc.stdin.flush()
                self._proc.wait(timeout=5)
            except Exception:
                self._proc.kill()
        self._proc = None
