"""Train or evaluate a player-conditioned Catacombs, Cathedral, Caves or Hell policy against frozen QA.

A population of persistent simulated players (player_state.py) each has a hidden skill
profile and a history. Each PPO update, every player's state picks one level setting (an
action), which that player plays on a few seeds in a single QA framework suite run. The
player's reward is the mean score of those levels; the levels then join the player's
history, so the next state, and the next level, follow how the player has been playing.
The trial decodes actions with the game's level-specific policy mapping
(the config's `level`), so this script never duplicates the decoder; evidence reports the
parameters actually used.

    python pcg_qa_loop.py pcg-catacombs.yaml [--updates N] [--resume CHECKPOINT]
    python pcg_qa_loop.py pcg-cathedral-phase1.yaml
    python pcg_qa_loop.py pcg-hell-prelim.yaml --evaluate ../Assets/DemoModels/PCGHellPrelim/final_model.zip

A failed suite run or a missing episode aborts training: infrastructure failures say
nothing about a level, so they are never scored.
"""

from __future__ import annotations

import argparse
import hashlib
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

import player_state

HERE = Path(__file__).resolve().parent
POLICY_DIR = HERE.parent / "Assets/PCGDungeon/Scripts/Policy"
TRAINING_SEED_MIN = 1_000_000


@dataclass(frozen=True)
class Level:
    """One level type the loop can train: the trial scene, the C# decoder and its action order."""
    name: str
    scene: str
    mapping: Path
    # The decoder's action order, for logs and trained_actions; its length must equal the decoder's
    # ActionSize (test_pcg_qa_loop checks the C# source).
    action_names: tuple[str, ...]

    @property
    def action_size(self) -> int:
        return len(self.action_names)


LEVELS = {
    "catacombs": Level("catacombs", "Catacombs", POLICY_DIR / "CatacombsPolicyMapping.cs",
                       ("grid_width", "grid_height", "max_room_size", "max_hallway_width", "room_spacing",
                        "treasure_room_chance", "enemy_sight_range", "enemy_chase_past_room", "exit_key_count",
                        "enemy_count", "arena_room_count", "arena_enemies")),
    "cathedral": Level("cathedral", "Cathedral", POLICY_DIR / "CathedralPolicyMapping.cs",
                       ("grid_width", "grid_height", "room_size", "treasure_room_chance", "exit_key_count",
                        "enemy_count", "arena_room_count", "arena_enemies", "puzzle_room_count")),
    "caves": Level("caves", "Caves", POLICY_DIR / "CavesPolicyMapping.cs",
                   ("lava_flood", "chamber_radius", "path_width", "bridges", "enemy_count", "swarm_count", "swarm_size",
                    "imp_weight", "brute_weight", "caster_weight", "enemy_windup_scale", "loot_crates",
                    "lava_splash_chance", "lava_splash_damage", "guard_count", "guard_health",
                    "guard_radius", "guard_arc", "wardens")),
    "hell": Level("hell", "Hell", POLICY_DIR / "HellPolicyMapping.cs",
                  ("room_count", "waves_per_room", "enemies_per_wave", "imp_weight", "brute_weight", "caster_weight",
                   "boss_room_count", "enemy_windup_scale", "enemy_health_scale", "cover_crates", "room_size")),
}


def level_of(config: dict) -> Level:
    """The config's level; configs written before the cathedral train the catacombs."""
    return LEVELS[config.get("level", "catacombs")]


# The Catacombs contract, as before the cathedral was added.
POLICY_MAPPING = LEVELS["catacombs"].mapping
ACTION_SIZE = LEVELS["catacombs"].action_size
ACTION_NAMES = LEVELS["catacombs"].action_names


@dataclass(frozen=True)
class RewardWeights:
    """"As much challenge as the player can handle": a level earns credit for clearing it, for putting the
    player under pressure without killing them, and for its content, but content only counts when the player
    cleared it within the time cap. Content is either what the level held (rooms, exit keys, enemies; reward
    v2) or the fights the player won (enemies killed, arenas cleared; reward v3, which sets the first three to
    0 because more rooms or keys are not more challenge)."""
    clear: float = 1.0
    death: float = -0.5
    generation_failed: float = -1.0
    pressure: float = 1.0
    damage_full: tuple[float, float] = (2.0, 6.0)   # damage taken (health 10) for full pressure credit
    damage_zero: tuple[float, float] = (0.0, 9.0)
    rooms: float = 0.5
    rooms_max: float = 35.0                          # rooms for full room credit (today's levels: about 19)
    keys: float = 0.5
    keys_max: float = 5.0                            # exit keys for full key credit; 1 key earns none
    enemies: float = 0.5
    enemies_max: float = 20.0                        # enemies for full enemy credit (today's levels: about 8.5)
    kills: float = 0.0
    kills_max: float = 15.0                          # enemies killed for full kill credit
    chests: float = 0.0
    chests_max: float = 3.0
    arenas: float = 0.0
    arenas_max: float = 2.0                          # arenas cleared for full arena credit
    steps_cap: tuple[float, float] = (3400.0, 5400.0)  # content credit falls from full to 0 across these steps
    # Per-player pressure band: damage_full and damage_zero are the most skilled player's band, scaled down to
    # band_min_scale for the least skilled. Skill comes from the player profile (reaction time and move
    # speed), weighted by band_reaction_weight. band_min_scale 1 gives every player the same band.
    band_min_scale: float = 1.0
    band_reaction_weight: float = 0.7
    band_reaction_max: float = 1.0                   # reaction seconds at which the reaction skill reaches 0
    band_speed_min: float = 0.5                      # move speed scale at which the speed skill reaches 0


def player_skill(evidence: dict, weights: RewardWeights) -> float:
    """0 (slowest reaction and movement) to 1 (instant reaction, full speed), from the profile the trial played."""
    reaction = float(evidence.get("player_reaction_seconds") or 0.0)
    speed = float(evidence.get("player_move_speed_scale") or 1.0)
    reaction_skill = float(np.clip(1.0 - reaction / weights.band_reaction_max, 0.0, 1.0))
    speed_skill = float(np.clip((speed - weights.band_speed_min) / (1.0 - weights.band_speed_min), 0.0, 1.0))
    return weights.band_reaction_weight * reaction_skill + (1.0 - weights.band_reaction_weight) * speed_skill


def damage_band(evidence: dict, weights: RewardWeights) -> tuple[tuple[float, float], tuple[float, float]]:
    """The (full, zero) damage band for this level's player."""
    if weights.band_min_scale >= 1.0:
        return weights.damage_full, weights.damage_zero
    scale = weights.band_min_scale + (1.0 - weights.band_min_scale) * player_skill(evidence, weights)
    full = (weights.damage_full[0] * scale, weights.damage_full[1] * scale)
    zero = (weights.damage_zero[0] * scale, weights.damage_zero[1] * scale)
    return full, zero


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
    if evidence["end_reason"] == "death":
        return weights.death, {"death": 1.0}
    if not evidence["reached_exit"]:
        return 0.0, {"clear": 0.0}
    full, zero = damage_band(evidence, weights)
    pressure = step_band(evidence["damage_taken"], full, zero)
    cap_full, cap_zero = weights.steps_cap
    in_time = float(np.clip((cap_zero - evidence["steps"]) / (cap_zero - cap_full), 0.0, 1.0))
    rooms = min(evidence["room_count"] / weights.rooms_max, 1.0)
    keys = min((evidence["exit_keys_required"] - 1) / (weights.keys_max - 1), 1.0)
    enemies = min(evidence["enemies_spawned"] / weights.enemies_max, 1.0)
    kills = min(evidence.get("enemies_killed", 0) / weights.kills_max, 1.0)
    arenas = min(evidence.get("arenas_cleared", 0) / weights.arenas_max, 1.0)
    chests = min(evidence.get("chests_opened", 0) / weights.chests_max, 1.0)
    content = in_time * (weights.rooms * rooms + weights.keys * keys + weights.enemies * enemies
                         + weights.kills * kills + weights.arenas * arenas + weights.chests * chests)
    # Only a timely clear can meet the difficulty target. Keep misses separate from failed attempts.
    low, high = full
    steps_on_time = evidence["steps"] <= cap_full
    parts = {"clear": 1.0, "pressure": pressure, "in_time": in_time, "rooms": rooms, "keys": keys,
             "target_difficulty": steps_on_time and low <= evidence["damage_taken"] <= high,
             "too_easy": steps_on_time and evidence["damage_taken"] < low,
             "too_hard": steps_on_time and evidence["damage_taken"] > high,
             "late_clear": not steps_on_time,
             "enemies": enemies, "kills": kills, "arenas": arenas, "chests": chests, "content": content}
    return weights.clear + weights.pressure * pressure + content, parts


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
        self.level = level_of(config)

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
                    "scene": self.level.scene,
                    "parameters": {**self.config["trial"], "seed_offset": 0,
                                   "candidates": candidates[index * per:(index + 1) * per]},
                } for index in range(environments)],
            }],
        }

    def play(self, candidates: list[dict], update: int) -> list[dict]:
        """Play every candidate once. A suite that exits with an error still counts if every candidate has
        its episode (e.g. a Unity player that hangs on exit after saving); otherwise the update is retried
        once in a fresh folder."""
        try:
            return self.play_once(candidates, f"u{update:04d}", update)
        except SuiteFailed as failure:
            print(f"update {update}: {failure}; retrying once", flush=True)
            return self.play_once(candidates, f"u{update:04d}r", update)

    def play_once(self, candidates: list[dict], name: str, update: int) -> list[dict]:
        # short names: the framework nests trial folders deep and Windows rejects paths near 260 chars
        directory = self.root / name
        directory.mkdir(parents=True)
        suite_path = directory / "suite.yaml"
        suite_path.write_text(yaml.safe_dump(self.suite(candidates, directory), sort_keys=False), encoding="utf-8")
        framework = self.path(self.config["framework"])
        python = framework / (".venv/Scripts/python.exe" if os.name == "nt" else ".venv/bin/python")
        with (directory / "suite.log").open("wb") as log:
            code = subprocess.run([str(python), "-m", "qa_framework.platform.cli", str(suite_path)],
                                  cwd=framework, stdout=log, stderr=subprocess.STDOUT).returncode
        runs = list(directory.glob("qa-run-*"))
        if len(runs) != 1:
            raise SuiteFailed(f"suite exited with {code} and left {len(runs)} run directories in {directory}")
        try:
            evidence = read_evidence(runs[0], candidates)
        except RuntimeError as error:
            if code == 0:
                raise
            raise SuiteFailed(f"suite exited with {code} ({error}); see {directory / 'suite.log'}") from error
        if code != 0:
            print(f"update {update}: suite exited with {code} but every candidate was played; "
                  f"keeping the results (see {directory / 'suite.log'})", flush=True)
        return evidence


class SuiteFailed(RuntimeError):
    """A suite run that exited with an error and is missing episodes."""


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


class PlayerBatchEnv(VecEnv):
    """One PPO step per player: the player's state picks a level setting, the setting is played on
    `seeds_per_player` seeds, and the step ends with the mean score (per-level reward, option B).
    Every player's levels are played in one suite run, so with n_steps=1 each rollout is one run.
    Histories restart every `session_updates` updates, so the model also sees players it knows
    little about, as at the start of a real session."""

    def __init__(self, players: list[player_state.Player], seeds_per_player: int, session_updates: int,
                 play: Callable[[list[dict], int], list[dict]], weights: RewardWeights, log: Path, seed: int,
                 trained: Sequence[int] | None = None, level: Level = LEVELS["catacombs"]):
        # The model outputs only the `trained` actions; the rest stay at 0 (today's value).
        trained = list(range(level.action_size)) if trained is None else list(trained)
        super().__init__(len(players), spaces.Box(-1.0, 1.0, (player_state.STATE_SIZE,), np.float32),
                         spaces.Box(-1.0, 1.0, (len(trained),), np.float32))
        self.level = level
        self.trained = trained
        self.players = players
        self.seeds_per_player = seeds_per_player
        self.session_updates = session_updates
        self.play = play
        self.weights = weights
        self.log = log
        self.random = np.random.default_rng(seed)
        self.update = 0
        self.actions = None

    def observations(self) -> np.ndarray:
        return player_state.states(self.players)

    def reset(self) -> np.ndarray:
        return self.observations()

    def step_async(self, actions: np.ndarray) -> None:
        self.actions = np.zeros((self.num_envs, self.level.action_size), dtype=np.float32)
        self.actions[:, self.trained] = np.clip(actions, -1.0, 1.0)

    def candidates(self) -> list[dict]:
        # Fresh seeds every update, far from the 830000+ holdout and smoke seeds.
        seeds = self.random.integers(TRAINING_SEED_MIN, 2_000_000_000, (self.num_envs, self.seeds_per_player))
        return [{"id": f"u{self.update:04d}-p{index:03d}-k{k}", "seed": int(seeds[index, k]),
                 "action": [round(float(value), 6) for value in self.actions[index]], "player": player.profile()}
                for index, player in enumerate(self.players) for k in range(self.seeds_per_player)]

    def step_wait(self):
        self.update += 1
        observed = self.observations()
        candidates = self.candidates()
        started = time.monotonic()
        evidence = self.play(candidates, self.update)
        scored = [score(record, self.weights) for record in evidence]
        level_rewards = np.array([reward for reward, _ in scored], dtype=np.float32)
        rewards = level_rewards.reshape(self.num_envs, self.seeds_per_player).mean(axis=1)
        with (self.log / "candidates.jsonl").open("a", encoding="utf-8") as stream:
            for index, (candidate, record, (reward, part)) in enumerate(zip(candidates, evidence, scored)):
                slot = index // self.seeds_per_player
                self.players[slot].record(record)
                stream.write(json.dumps({"update": self.update, **candidate,
                                         "state": [round(float(v), 4) for v in observed[slot]],
                                         "reward": float(reward), "player_reward": float(rewards[slot]),
                                         "parts": part, "end_reason": record["end_reason"],
                                         "steps": record["steps"],
                                         # the decoded parameters the trial used, under the level's name
                                         self.level.name: record.get(self.level.name),
                                         "keys": record["exit_keys_collected"],
                                         "keys_required": record.get("exit_keys_required"),
                                         "rooms": record.get("room_count"),
                                         "enemies": record.get("enemies_spawned"),
                                         "kills": record.get("enemies_killed"),
                                         "arenas": record.get("arenas"),
                                         "arenas_entered": record.get("arenas_entered"),
                                         "arenas_cleared": record.get("arenas_cleared"),
                                         "rooms_visited": record.get("rooms_visited"),
                                         "damage_taken": record["damage_taken"]}) + "\n")
        summary = summarize(self.update, level_rewards, [part for _, part in scored], evidence, candidates,
                            time.monotonic() - started)
        with (self.log / "updates.jsonl").open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(summary) + "\n")
        print(format_summary(summary), flush=True)
        terminal = self.observations()
        if self.session_updates and self.update % self.session_updates == 0:
            for player in self.players:
                player.rounds.clear()
        infos = [{"terminal_observation": observation} for observation in terminal]
        return self.observations(), rewards, np.ones(self.num_envs, dtype=bool), infos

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


def level_stats(rewards: Sequence[float], parts: list[dict], evidence: list[dict], actions: np.ndarray) -> dict:
    cleared = [record["steps"] for record in evidence if record["reached_exit"]]
    built = [record for record in evidence if not generation_failed(record)] or evidence
    mean = lambda key: round(statistics.fmean(record.get(key) or 0 for record in built), 2)
    on_target = sum(part.get("target_difficulty", False) for part in parts)
    failed = sum(generation_failed(record) for record in evidence)
    timeouts = sum(record["end_reason"] == "timeout" for record in evidence)
    return {
        "levels": len(evidence),
        "target_difficulty": on_target,
        "target_difficulty_rate": on_target / len(evidence),
        "too_easy": sum(part.get("too_easy", False) for part in parts),
        "too_hard": sum(part.get("too_hard", False) for part in parts),
        "late_clears": sum(part.get("late_clear", False) for part in parts),
        "clears": len(cleared),
        "deaths": sum(record["end_reason"] == "death" for record in evidence),
        "timeouts": timeouts,
        "timeout_rate": timeouts / len(evidence),
        "generation_failed": failed,
        "generation_rate": (len(evidence) - failed) / len(evidence),
        "reward_mean": float(np.mean(rewards)),
        "clear_rate": sum(record["reached_exit"] for record in evidence) / len(evidence),
        "death_rate": sum(record["end_reason"] == "death" for record in evidence) / len(evidence),
        "pressure_mean": statistics.fmean(part.get("pressure", 0.0) for part in parts),
        "content_mean": statistics.fmean(part.get("content", 0.0) for part in parts),
        "rooms_mean": mean("room_count"),
        "keys_mean": mean("exit_keys_required"),
        "enemies_mean": mean("enemies_spawned"),
        "kills_mean": mean("enemies_killed"),
        "arenas_mean": mean("arenas"),
        "arenas_entered_mean": mean("arenas_entered"),
        "arenas_cleared_mean": mean("arenas_cleared"),
        "damage_mean": mean("damage_taken"),
        "median_steps_cleared": statistics.median(cleared) if cleared else None,
        "action_mean": [round(float(value), 3) for value in actions.mean(axis=0)],
    }


def profile_key(candidate: dict) -> str:
    """Player id without its copy number: one key per skill profile."""
    return candidate["player"]["id"].rsplit("-c", 1)[0]


def summarize(update: int, rewards: np.ndarray, parts: list[dict], evidence: list[dict],
              candidates: list[dict], seconds: float) -> dict:
    """Per-level statistics, overall and per skill profile (do slow players get different levels?)."""
    actions = np.array([candidate["action"] for candidate in candidates])
    groups: dict[str, list[int]] = {}
    for index, candidate in enumerate(candidates):
        groups.setdefault(profile_key(candidate), []).append(index)
    return {
        "update": update,
        "seconds": round(seconds, 1),
        **level_stats(rewards, parts, evidence, actions),
        "action_std": [round(float(value), 3) for value in actions.std(axis=0)],
        "profiles": {key: level_stats(rewards[indices], [parts[i] for i in indices], [evidence[i] for i in indices],
                                      actions[indices]) for key, indices in groups.items()},
    }


def format_summary(summary: dict) -> str:
    label = "ONNX" if summary["update"] is None else f"update {summary['update']}"
    lines = [f"{label}: on target {summary['target_difficulty']}/{summary['levels']}, "
             f"reward {summary['reward_mean']:.3f}, clear {summary['clear_rate']:.1%}, "
             f"death {summary['death_rate']:.1%}, pressure {summary['pressure_mean']:.2f}, "
             f"content {summary['content_mean']:.2f}, median steps {summary['median_steps_cleared']}, "
             f"generation failures {summary['generation_failed']}, {summary['seconds']:.0f}s"]
    for key, stats in summary["profiles"].items():
        lines.append(f"  {key:10s} on target {stats['target_difficulty']}/{stats['levels']}  "
                     f"reward {stats['reward_mean']:.2f}  rooms {stats['rooms_mean']:5.1f}  "
                     f"keys {stats['keys_mean']:.1f}  enemies {stats['enemies_mean']:4.1f}  "
                     f"kills {stats['kills_mean']:4.1f}  arenas {stats['arenas_mean']:.1f} "
                     f"(in {stats['arenas_entered_mean']:.1f}, won {stats['arenas_cleared_mean']:.1f})  "
                     f"damage {stats['damage_mean']:.1f}  death {stats['death_rate']:.2f}")
    return "\n".join(lines)


def export(checkpoint: Path, output: Path, rl_package: Path) -> None:
    sys.path.insert(0, str(rl_package / "PythonEnv"))
    from export_onnx import export_onnx
    export_onnx(checkpoint, output)


def check_evaluation(config: dict) -> None:
    settings = config["evaluation"]
    rounds = settings["rounds"]
    validation, final = settings["validation_seed"], settings["final_seed"]
    sessions = settings.get("final_sessions", 1)
    if min(rounds, sessions, settings["every_updates"]) < 1:
        raise ValueError("Evaluation needs positive rounds, sessions and update interval")
    validation_end, final_end = validation + rounds, final + rounds * sessions
    if min(validation, final) < 0 or max(validation_end, final_end) > TRAINING_SEED_MIN:
        raise ValueError("Evaluation seeds must be below the training range")
    if validation < final_end and final < validation_end:
        raise ValueError("Validation and final seeds must be disjoint")
    if "diagnostic_seed" in settings:
        start = settings["diagnostic_seed"]
        end = start + rounds * sessions
        if start < 0 or end > TRAINING_SEED_MIN or any(
                start < hi and lo < end for lo, hi in ((validation, validation_end), (final, final_end))):
            raise ValueError("Diagnostic seeds must be separate from training, validation and final seeds")
    profiles = player_state.population({**config["players"], "copies": 1})
    if not profiles or len(profiles) % config["environments"]:
        raise ValueError("Evaluation needs a whole number of profiles per environment")


def assess_goals(summary: dict, goals: dict) -> None:
    """Score both milestones on all attempts, including deaths, late clears and failed builds."""
    profiles = summary["profiles"]
    summary["min_profile_clear_rate"] = min(x["clear_rate"] for x in profiles.values())
    summary["min_profile_target_rate"] = min(x["target_difficulty_rate"] for x in profiles.values())
    summary["too_easy_rate"] = summary["too_easy"] / summary["levels"]
    summary["too_hard_rate"] = summary["too_hard"] / summary["levels"]
    groups = {}
    for key, stats in profiles.items():
        # Profile keys have the form r0.3-s0.75. Pool counts across movement speeds.
        reaction = float(key.split("-s")[0][1:])
        group = groups.setdefault(reaction, {"levels": 0, "target_difficulty": 0})
        group["levels"] += stats["levels"]
        group["target_difficulty"] += stats["target_difficulty"]
    for group in groups.values():
        group["target_difficulty_rate"] = group["target_difficulty"] / group["levels"]
    summary["reaction_groups"] = groups
    # Older run snapshots contain just the original five final goals.
    stages = goals if "final" in goals else {"final": goals}
    results = {}
    for stage, limits in stages.items():
        checks = {}
        for name, limit in limits.items():
            if name == "target_by_reaction":
                for reaction, target in limit.items():
                    checks[f"reaction_{reaction:g}s"] = groups[reaction]["target_difficulty_rate"] >= target
            elif name.startswith("max_"):
                checks[name] = summary[name.removeprefix("max_")] <= limit
            else:
                checks[name] = summary[name] >= limit
        results[stage] = {
            "checks": checks, "passed": all(checks.values()),
            "profiles_below_clear_goal": [k for k, x in profiles.items() if x["clear_rate"] < limits["min_profile_clear_rate"]],
            "profiles_below_target_goal": [k for k, x in profiles.items()
                                           if x["target_difficulty_rate"] < limits.get("min_profile_target_rate", 0)],
        }
    summary.update(goals=goals, milestones=results, **results["final"])


def format_goals(summary: dict) -> str:
    """Report held-out results separately from the sampled training scores."""
    lines = [f"On target {summary['target_difficulty']}/{summary['levels']} "
             f"({summary['target_difficulty_rate']:.1%})  min profile clear {summary['min_profile_clear_rate']:.1%}  "
             f"pressure {summary['pressure_mean']:.3f}  generated {summary['generation_rate']:.1%}  "
             f"timeouts {summary['timeout_rate']:.1%}"]
    if "reaction_groups" in summary:
        rates = [f"{r}s {x['target_difficulty_rate']:.1%}" for r, x in summary["reaction_groups"].items()]
        lines.append(f"  Clear {summary['clear_rate']:.1%}  easy {summary['too_easy_rate']:.1%}  "
                     f"hard {summary['too_hard_rate']:.1%}  min profile target {summary['min_profile_target_rate']:.1%}")
        lines.append("  On target by reaction: " + ", ".join(rates))
    for stage, result in summary.get("milestones", {"final": summary}).items():
        failed = [name for name, passed in result["checks"].items() if not passed]
        lines.append(f"  {stage}: " + ("FAIL " + ", ".join(failed) if failed else "PASS"))
        for metric in ("clear", "target"):
            below = result.get(f"profiles_below_{metric}_goal")
            if below:
                lines.append(f"    Below {metric} goal: " + ", ".join(below))
    return "\n".join(lines)


class OnnxPolicy:
    """Evaluate the exact single-player ONNX export used by the game."""

    def __init__(self, path: Path):
        import onnxruntime as ort
        options = ort.SessionOptions()
        options.intra_op_num_threads = 1
        self.session = ort.InferenceSession(str(path), options, providers=["CPUExecutionProvider"])
        self.input = self.session.get_inputs()[0].name

    def predict(self, states, deterministic=True):
        actions = [self.session.run(None, {self.input: state[None]})[0][0] for state in states]
        return np.stack(actions), None


def evaluate(model: PPO | OnnxPolicy, checkpoint: Path, config: dict, base: Path, root: Path, update: int | None,
             final: bool, play=None) -> dict:
    """Play the policy mean on fresh sessions. Only these sessions consume evaluation evidence."""
    settings = config["evaluation"]
    first = settings["final_seed" if final else "validation_seed"]
    directory = root / ("final" if final else f"v{update:04d}")
    directory.mkdir()
    play = play or SuiteRunner(config, directory, base).play
    sessions = settings.get("final_sessions", 1) if final else 1
    players = player_state.population({**config["players"], "copies": sessions})
    profile_count = len(players) // sessions
    level = level_of(config)
    trained = [level.action_names.index(name) for name in config.get("trained_actions", level.action_names)]
    weights = RewardWeights(**config.get("reward", {}))
    candidates, evidence, scores = [], [], []
    started = time.monotonic()
    print(f"Evaluating {checkpoint.name} on {profile_count} profiles in {directory}", flush=True)
    with (directory / "episodes.jsonl").open("w", encoding="utf-8") as stream:
        for index in range(settings["rounds"]):
            # Each copy runs an independent session across all profiles, on its own block of seeds.
            states = player_state.states(players)
            means, _ = model.predict(states, deterministic=True)
            # Earlier flooded Caves exports leave the optional guard encounter off.
            if level.name == "caves" and means.shape == (len(players), 14) and trained == list(range(level.action_size)):
                means = np.pad(means, ((0, 0), (0, level.action_size - 14)))
            if means.shape != (len(players), len(trained)) or not np.isfinite(means).all():
                raise ValueError("Invalid deterministic PCG output")
            actions = np.zeros((len(players), level.action_size), dtype=np.float32)
            actions[:, trained] = np.clip(means, -1.0, 1.0)
            batch = [{"id": f"v{update or 0}-r{index}-p{i}",
                      "seed": first + (i // profile_count) * settings["rounds"] + index,
                      "action": actions[i].tolist(), "player": player.profile()}
                     for i, player in enumerate(players)]
            records = play(batch, index + 1)
            for player, state, candidate, record in zip(players, states, batch, records, strict=True):
                if record["seed"] != candidate["seed"] or record["player_id"] != player.id:
                    raise RuntimeError(f"Wrong evaluation seed or player for {candidate['id']}")
                reward, parts = score(record, weights)
                player.record(record)
                stream.write(json.dumps({**candidate, "state": state.tolist(), "reward": reward,
                                         "parts": parts, "evidence": record}) + "\n")
                candidates.append(candidate)
                evidence.append(record)
                scores.append((reward, parts))
            stream.flush()
    rewards, parts = zip(*scores)
    summary = summarize(update, np.asarray(rewards), parts, evidence, candidates, time.monotonic() - started)
    if settings.get("goals"):
        assess_goals(summary, settings["goals"])
    summary.update(first_seed=first, rounds=settings["rounds"] * sessions, sessions=sessions, deterministic=True,
                   checkpoint=checkpoint.name, checkpoint_sha256=hashlib.sha256(checkpoint.read_bytes()).hexdigest(),
                   training_timesteps=getattr(model, "num_timesteps", None))
    (directory / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print("Held-out " + format_summary(summary), flush=True)
    if "checks" in summary:
        print(format_goals(summary), flush=True)
    return summary


def train(config: dict, base: Path, updates: int, resume: Path | None,
          play: Callable[[list[dict], int], list[dict]] | None = None) -> Path:
    root = (base / config["run_root"]).resolve() / time.strftime("%m%d-%H%M%S")
    root.mkdir(parents=True)
    (root / "config.yaml").write_text(yaml.safe_dump(config, sort_keys=False), encoding="utf-8")
    evaluation = config.get("evaluation")
    if evaluation:
        check_evaluation(config)
    training_play = play or SuiteRunner(config, root, base).play
    reward = config.get("reward", {})
    weights = RewardWeights(**{key: tuple(value) if isinstance(value, list) else value for key, value in reward.items()})
    setup = config["players"]
    players = player_state.population(setup)
    levels = len(players) * setup["seeds_per_player"]
    if levels % config["environments"]:
        raise ValueError(f"{levels} levels per update (players x seeds_per_player) must divide across environments")
    level = level_of(config)
    trained = [level.action_names.index(name) for name in config.get("trained_actions", level.action_names)]
    env = PlayerBatchEnv(players, setup["seeds_per_player"], setup.get("session_updates", 0), training_play, weights, root,
                         config["seed"], trained, level)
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
        if evaluation and (update == updates or update % evaluation["every_updates"] == 0):
            evaluate(model, checkpoint, config, base, root, update, final=update == updates, play=play)
    if checkpoint is not None and config.get("rl_package"):
        export(checkpoint, root / f"pcg-{level.name}.onnx", (base / config["rl_package"]).resolve())
    return root


def check_action_size(level: Level = LEVELS["catacombs"]) -> None:
    source = level.mapping.read_text(encoding="utf-8")
    match = re.search(r"public const int ActionSize = (\d+);", source)
    if not match or int(match.group(1)) != level.action_size:
        raise RuntimeError(f"{level.name} has {level.action_size} action names but {level.mapping} has another ActionSize")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("config", type=Path)
    parser.add_argument("--updates", type=int, help="override the config's update count")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--resume", type=Path, help="continue from a saved checkpoint")
    mode.add_argument("--evaluate", type=Path, help="play a PPO checkpoint or ONNX export on the final seeds")
    parser.add_argument("--diagnostic", action="store_true", help="evaluate on a separate diagnostic seed block")
    args = parser.parse_args()
    config = yaml.safe_load(args.config.read_text(encoding="utf-8"))
    check_action_size(level_of(config))
    base = args.config.resolve().parent
    if args.diagnostic and (not args.evaluate or "diagnostic_seed" not in config.get("evaluation", {})):
        parser.error("--diagnostic requires --evaluate and a configured diagnostic_seed")
    if args.evaluate:
        if args.updates is not None or not config.get("evaluation"):
            parser.error("--evaluate needs an evaluation config and no --updates")
        check_evaluation(config)
        if args.diagnostic:
            config["evaluation"]["final_seed"] = config["evaluation"].pop("diagnostic_seed")
            config["diagnostic"] = True
        if args.evaluate.suffix.lower() == ".onnx":
            model = OnnxPolicy(args.evaluate)
            update = None
        else:
            model = PPO.load(args.evaluate, device="cpu")
            update = model.num_timesteps // (model.n_steps * model.n_envs)
        root = (base / config["run_root"]).resolve() / time.strftime("eval-%m%d-%H%M%S")
        root.mkdir(parents=True)
        (root / "config.yaml").write_text(yaml.safe_dump(config, sort_keys=False), encoding="utf-8")
        evaluate(model, args.evaluate, config, base, root, update, final=True)
        return 0
    # A config may name its parent checkpoint (`resume:`, relative to the config); --resume overrides it.
    resume = args.resume or (base / config["resume"] if config.get("resume") else None)
    if resume is not None:
        resume = resume.resolve()
        if not resume.is_file():
            raise FileNotFoundError(f"Resume checkpoint {resume} does not exist")
        config["resume"] = str(resume)
    root = train(config, base, args.updates or config["updates"], resume)
    print(f"Run saved to {root}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
