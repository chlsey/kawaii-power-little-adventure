"""Simulated players and the player state the PCG model sees.

A player has a hidden profile (the skill settings the Catacombs trial applies to the QA agent) and a
history of rounds. The state is a deterministic summary of the player's last few rounds, built only from
measures that describe the player rather than the level (docs/pcg-train-log.md in the QA framework,
decision 4), so a real game can compute the same numbers for a human:

    move_rate   distance moved per step, as a fraction of full-speed movement  -> pace
    hit_rate    damage taken per enemy attack started                          -> reaction
    clear_rate  fraction of rounds that reached the exit
    history     how many of the last N rounds exist                            -> how far to trust the rest

Each feature maps to [-1, 1]. A feature with no data yet sits at 0, and history says how much data there is.
Raw completion time is left out on purpose: it mostly measures the level the model chose and its seed.
"""

from __future__ import annotations

from collections.abc import Iterable, Sequence
from dataclasses import dataclass, field
import itertools
import math
import statistics

import numpy as np

# QaPlayerController: moveSpeed 4 units/s x StepDurationSeconds 0.1. A human's equivalent is distance per
# second / moveSpeed.
FULL_SPEED_STEP = 0.4
STATE_FEATURES = ("move_rate", "hit_rate", "clear_rate", "history")
STATE_SIZE = len(STATE_FEATURES)


@dataclass(frozen=True)
class Round:
    """What one played level says about the player."""
    move_rate: float      # fraction of full-speed distance per step
    damage: float
    enemy_attacks: int    # enemy attack windups started against the player
    cleared: bool
    steps: int


def measure(evidence: dict) -> Round | None:
    """One round from Catacombs episode evidence; None when no step was played (the level failed to
    generate, or had too few keys), since such a level says nothing about the player."""
    moves = evidence.get("movement") or []
    if not moves:
        return None
    points = [evidence["spawn"], *(move["position"] for move in moves)]
    distance = sum(math.hypot(b["x"] - a["x"], b["z"] - a["z"]) for a, b in itertools.pairwise(points))
    return Round(move_rate=distance / len(moves) / FULL_SPEED_STEP, damage=float(evidence["damage_taken"]),
                 enemy_attacks=int(evidence["enemy_attacks_started"]), cleared=bool(evidence["reached_exit"]),
                 steps=int(evidence["steps"]))


def unit(value: float | None) -> float:
    """[0, 1] -> [-1, 1]; unknown -> 0."""
    return 0.0 if value is None else 2.0 * min(max(value, 0.0), 1.0) - 1.0


def summarize(rounds: Sequence[Round], window: int) -> np.ndarray:
    """The state vector (STATE_FEATURES order) from the last `window` rounds."""
    recent = list(rounds)[-window:] if window > 0 else []
    move = statistics.median(r.move_rate for r in recent) if recent else None  # median: one stuck level barely counts
    attacks = sum(r.enemy_attacks for r in recent)
    hit = sum(r.damage for r in recent) / attacks if attacks else None  # pooled: per-level counts are small
    clear = statistics.fmean(r.cleared for r in recent) if recent else None
    history = len(recent) / window if window > 0 else 0.0
    return np.array([unit(move), unit(hit), unit(clear), unit(history)], dtype=np.float32)


@dataclass
class Player:
    """A persistent simulated player: hidden skill settings plus every round played so far."""
    id: str
    reaction_seconds: float = 0.0
    move_speed_scale: float = 1.0
    window: int = 4
    rounds: list[Round] = field(default_factory=list)

    def profile(self) -> dict:
        """The candidate's `player` entry, read by CatacombsTrial."""
        return {"id": self.id, "reaction_seconds": self.reaction_seconds, "move_speed_scale": self.move_speed_scale}

    def record(self, evidence: dict) -> Round | None:
        played = measure(evidence)
        if played is not None:
            self.rounds.append(played)
        return played

    def state(self) -> np.ndarray:
        return summarize(self.rounds, self.window)


def population(config: dict) -> list[Player]:
    """Every reaction x speed combination, `copies` times each, in a fixed order."""
    window = config["history_rounds"]
    players = []
    for copy in range(config.get("copies", 1)):
        for reaction, speed in itertools.product(config["reaction_seconds"], config["move_speed_scale"]):
            players.append(Player(f"r{reaction:g}-s{speed:g}-c{copy}", float(reaction), float(speed), window))
    return players


def states(players: Iterable[Player]) -> np.ndarray:
    return np.stack([player.state() for player in players])
