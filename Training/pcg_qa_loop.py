"""Train a Catacombs PCG policy against the frozen QA agent.

Each PPO update proposes one batch of level candidates (a seed plus an action), plays all
of them in a single QA framework suite run, and scores each level from its episode
evidence. The Catacombs trial decodes actions with the game's CatacombsPolicyMapping, so
this script never duplicates the decoder; evidence reports the parameters actually used.

    python pcg_qa_loop.py pcg-catacombs.yaml [--updates N] [--resume CHECKPOINT]

A failed suite run or a missing episode aborts training: infrastructure failures say
nothing about a level, so they are never scored.
"""

from __future__ import annotations

import argparse
from collections.abc import Callable, Sequence
from dataclasses import dataclass
import json
import os
from pathlib import Path
import re
import statistics
import subprocess
import sys
import time

import numpy as np
import yaml
from gymnasium import spaces
from stable_baselines3 import PPO
from stable_baselines3.common.vec_env import VecEnv

HERE = Path(__file__).resolve().parent
POLICY_MAPPING = HERE.parent / "Assets/PCGDungeon/Scripts/Policy/CatacombsPolicyMapping.cs"
# Must equal CatacombsPolicyMapping.ActionSize; test_pcg_qa_loop checks the C# source.
ACTION_SIZE = 8
# v0 has no player profile: a constant observation makes this a contextual bandit with
# one context, i.e. the policy learns a distribution over level parameters.
OBSERVATION = np.ones(1, dtype=np.float32)


@dataclass(frozen=True)
class RewardWeights:
    clear: float = 1.0
    time: float = 1.0
    keys: float = 0.25
    generation_failed: float = -1.0
    steps_full: tuple[float, float] = (1400.0, 2000.0)
    steps_zero: tuple[float, float] = (700.0, 3400.0)


def step_band(steps: float, full: Sequence[float], zero: Sequence[float]) -> float:
    """1 inside the full band, falling linearly to 0 at the zero points."""
    low_zero, high_zero = zero
    low_full, high_full = full
    if steps <= low_zero or steps >= high_zero:
        return 0.0
    if steps < low_full:
        return (steps - low_zero) / (low_full - low_zero)
    if steps > high_full:
        return (high_zero - steps) / (high_zero - high_full)
    return 1.0


def generation_failed(evidence: dict) -> bool:
    """The level could not be built as asked: generation threw, or it placed fewer exit keys than required."""
    return bool(evidence.get("generation_failed")) or evidence.get("end_reason") == "invalid_key_layout"


def score(evidence: dict, weights: RewardWeights) -> tuple[float, dict]:
    """Reward one level from its episode evidence, with the components that made it."""
    if generation_failed(evidence):
        return weights.generation_failed, {"generation_failed": 1.0}
    clear = 1.0 if evidence["reached_exit"] else 0.0
    # Steps only count toward pacing when the level was finished.
    time_fit = step_band(evidence["steps"], weights.steps_full, weights.steps_zero) if clear else 0.0
    required = evidence.get("exit_keys_required") or 0
    keys = evidence["exit_keys_collected"] / required if required else 0.0
    parts = {"clear": clear, "time": time_fit, "keys": keys}
    reward = weights.clear * clear + weights.time * time_fit + weights.keys * keys
    return reward, parts


def extended_length(path: Path) -> Path:
    """Read trial outputs nested past Windows' 260-character limit."""
    if os.name != "nt":
        return path
    resolved = os.path.abspath(str(path))
    return Path(resolved if resolved.startswith("\\\\?\\") else "\\\\?\\" + resolved)


class SuiteRunner:
    """Plays candidates through one QA framework suite run per batch."""

    def __init__(self, config: dict, root: Path, base: Path):
        self.config = config
        self.root = root
        self.base = base

    def path(self, value: str) -> Path:
        path = Path(value).expanduser()
        return path if path.is_absolute() else (self.base / path).resolve()

    def suite(self, candidates: list[dict], output: Path) -> dict:
        environments = self.config["environments"]
        if len(candidates) % environments:
            raise ValueError("candidates_per_update must divide evenly across environments")
        per = len(candidates) // environments
        return {
            "max_concurrent_containers": self.config["max_concurrent_containers"],
            "output_dir": str(output),
            "model_preparation": {
                "unity_editor": self.config["unity_editor"],
                "cache_dir": str(self.path(self.config["conversion_cache"])),
            },
            "nodes": [{
                "id": "pcg",
                "type": "suite",
                "image": self.config["image"],
                "agents": [{"id": "qa", "model": str(self.path(self.config["qa_model"]))}],
                "episodes_per_trial": per,
                "environments": [{
                    "id": f"e{index}",
                    "scene": "Catacombs",
                    "parameters": {**self.config["trial"], "seed_offset": 0,
                                   "candidates": candidates[index * per:(index + 1) * per]},
                } for index in range(environments)],
            }],
        }

    def play(self, candidates: list[dict], update: int) -> list[dict]:
        # short names: the framework nests trial folders deep and Windows rejects paths near 260 chars
        directory = self.root / f"u{update:04d}"
        directory.mkdir(parents=True)
        suite_path = directory / "suite.yaml"
        suite_path.write_text(yaml.safe_dump(self.suite(candidates, directory), sort_keys=False), encoding="utf-8")
        framework = self.path(self.config["framework"])
        python = framework / (".venv/Scripts/python.exe" if os.name == "nt" else ".venv/bin/python")
        with (directory / "suite.log").open("wb") as log:
            code = subprocess.run([str(python), "-m", "qa_framework.platform.cli", str(suite_path)],
                                  cwd=framework, stdout=log, stderr=subprocess.STDOUT).returncode
        if code != 0:
            raise RuntimeError(f"Suite run for update {update} exited with {code}; see {directory / 'suite.log'}")
        runs = list(directory.glob("qa-run-*"))
        if len(runs) != 1:
            raise RuntimeError(f"Expected one run directory in {directory}, found {len(runs)}")
        return read_evidence(runs[0], candidates)


def read_evidence(run: Path, candidates: list[dict]) -> list[dict]:
    """Episode evidence in candidate order; every candidate must have exactly one episode."""
    found = {}
    for path in extended_length(run).glob("nodes/*/trials/*/output/episodes.jsonl"):
        for line in path.read_text(encoding="utf-8").splitlines():
            if line.strip():
                evidence = json.loads(line)["report"]["evidence"]
                if evidence["candidate_id"] in found:
                    raise RuntimeError(f"Candidate {evidence['candidate_id']} was played twice in {run}")
                found[evidence["candidate_id"]] = evidence
    missing = [candidate["id"] for candidate in candidates if candidate["id"] not in found]
    if missing:
        raise RuntimeError(f"{len(missing)} candidates have no episode in {run}, e.g. {missing[:3]}")
    return [found[candidate["id"]] for candidate in candidates]


class CandidateBatchEnv(VecEnv):
    """One PPO step per slot: every slot proposes a level, the whole batch is played at once,
    and every slot ends. With n_steps=1 each rollout is one suite run."""

    def __init__(self, slots: int, play: Callable[[list[dict], int], list[dict]],
                 weights: RewardWeights, log: Path, seed: int):
        super().__init__(slots, spaces.Box(-1.0, 1.0, OBSERVATION.shape, np.float32),
                         spaces.Box(-1.0, 1.0, (ACTION_SIZE,), np.float32))
        self.play = play
        self.weights = weights
        self.log = log
        self.random = np.random.default_rng(seed)
        self.update = 0
        self.actions = None

    def observations(self) -> np.ndarray:
        return np.tile(OBSERVATION, (self.num_envs, 1))

    def reset(self) -> np.ndarray:
        return self.observations()

    def step_async(self, actions: np.ndarray) -> None:
        self.actions = np.clip(actions, -1.0, 1.0)

    def step_wait(self):
        self.update += 1
        # Fresh seeds every update, far from the 830000+ holdout and smoke seeds.
        seeds = self.random.integers(1_000_000, 2_000_000_000, self.num_envs)
        candidates = [{"id": f"u{self.update:04d}-{slot:03d}", "seed": int(seed),
                       "action": [round(float(value), 6) for value in action]}
                      for slot, (seed, action) in enumerate(zip(seeds, self.actions))]
        started = time.monotonic()
        evidence = self.play(candidates, self.update)
        rewards = np.zeros(self.num_envs, dtype=np.float32)
        parts = []
        with (self.log / "candidates.jsonl").open("a", encoding="utf-8") as stream:
            for slot, (candidate, record) in enumerate(zip(candidates, evidence)):
                rewards[slot], part = score(record, self.weights)
                parts.append(part)
                stream.write(json.dumps({"update": self.update, **candidate, "reward": float(rewards[slot]),
                                         "parts": part, "end_reason": record["end_reason"],
                                         "steps": record["steps"], "catacombs": record.get("catacombs"),
                                         "keys": record["exit_keys_collected"],
                                         "damage_taken": record["damage_taken"]}) + "\n")
        summary = summarize(self.update, rewards, parts, evidence, self.actions, time.monotonic() - started)
        with (self.log / "updates.jsonl").open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(summary) + "\n")
        print(format_summary(summary), flush=True)
        observations = self.observations()
        infos = [{"terminal_observation": observation} for observation in observations]
        return observations, rewards, np.ones(self.num_envs, dtype=bool), infos

    def close(self) -> None:
        pass

    def get_attr(self, attr_name, indices=None):
        return [getattr(self, attr_name)] * len(self._get_indices(indices))

    def set_attr(self, attr_name, value, indices=None):
        setattr(self, attr_name, value)

    def env_method(self, method_name, *args, indices=None, **kwargs):
        raise NotImplementedError("Candidate slots have no per-slot environments")

    def env_is_wrapped(self, wrapper_class, indices=None):
        return [False] * len(self._get_indices(indices))


def summarize(update: int, rewards: np.ndarray, parts: list[dict], evidence: list[dict],
              actions: np.ndarray, seconds: float) -> dict:
    cleared = [record["steps"] for record in evidence if record["reached_exit"]]
    return {
        "update": update,
        "seconds": round(seconds, 1),
        "reward_mean": float(rewards.mean()),
        "clear_rate": sum(record["reached_exit"] for record in evidence) / len(evidence),
        "time_fit_mean": statistics.fmean(part.get("time", 0.0) for part in parts),
        "keys_mean": statistics.fmean(part.get("keys", 0.0) for part in parts),
        "generation_failed": sum(generation_failed(record) for record in evidence),
        "median_steps_cleared": statistics.median(cleared) if cleared else None,
        "action_mean": [round(float(value), 3) for value in actions.mean(axis=0)],
        "action_std": [round(float(value), 3) for value in actions.std(axis=0)],
    }


def format_summary(summary: dict) -> str:
    return (f"update {summary['update']}: reward {summary['reward_mean']:.3f}, clear {summary['clear_rate']:.2f}, "
            f"time fit {summary['time_fit_mean']:.2f}, median steps {summary['median_steps_cleared']}, "
            f"generation failures {summary['generation_failed']}, {summary['seconds']:.0f}s\n"
            f"  action mean {summary['action_mean']}")


def export(checkpoint: Path, output: Path, rl_package: Path) -> None:
    sys.path.insert(0, str(rl_package / "PythonEnv"))
    from export_onnx import export_onnx
    export_onnx(checkpoint, output)


def train(config: dict, base: Path, updates: int, resume: Path | None,
          play: Callable[[list[dict], int], list[dict]] | None = None) -> Path:
    root = (base / config["run_root"]).resolve() / time.strftime("%m%d-%H%M%S")
    root.mkdir(parents=True)
    (root / "config.yaml").write_text(yaml.safe_dump(config, sort_keys=False), encoding="utf-8")
    play = play or SuiteRunner(config, root, base).play
    reward = config.get("reward", {})
    weights = RewardWeights(**{key: tuple(value) if isinstance(value, list) else value for key, value in reward.items()})
    env = CandidateBatchEnv(config["candidates_per_update"], play, weights, root, config["seed"])
    ppo = dict(config["ppo"])
    policy_kwargs = {"log_std_init": ppo.pop("log_std_init", 0.0), "net_arch": ppo.pop("net_arch", [64, 64])}
    if resume:
        model = PPO.load(resume, env=env, device="cpu")
    else:
        model = PPO("MlpPolicy", env, n_steps=1, policy_kwargs=policy_kwargs, seed=config["seed"], device="cpu",
                    verbose=0, **ppo)
    checkpoints = root / "checkpoints"
    checkpoints.mkdir()
    checkpoint = None
    for update in range(1, updates + 1):
        # n_steps=1: each learn call collects one batch (one suite run) and trains on it.
        model.learn(total_timesteps=env.num_envs, reset_num_timesteps=False)
        checkpoint = checkpoints / f"update-{update:04d}.zip"
        model.save(checkpoint)
    if checkpoint is not None and config.get("rl_package"):
        export(checkpoint, root / "pcg-catacombs.onnx", (base / config["rl_package"]).resolve())
    return root


def check_action_size() -> None:
    source = POLICY_MAPPING.read_text(encoding="utf-8")
    match = re.search(r"public const int ActionSize = (\d+);", source)
    if not match or int(match.group(1)) != ACTION_SIZE:
        raise RuntimeError(f"ACTION_SIZE {ACTION_SIZE} does not match {POLICY_MAPPING}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("config", type=Path)
    parser.add_argument("--updates", type=int, help="override the config's update count")
    parser.add_argument("--resume", type=Path, help="continue from a saved checkpoint")
    args = parser.parse_args()
    check_action_size()
    config = yaml.safe_load(args.config.read_text(encoding="utf-8"))
    root = train(config, args.config.resolve().parent, args.updates or config["updates"], args.resume)
    print(f"Run saved to {root}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
