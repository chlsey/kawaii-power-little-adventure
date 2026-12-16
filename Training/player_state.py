"""Simulated players and the player state the PCG model sees.

A player has a hidden profile (the skill settings the Catacombs trial applies to the QA agent) and a
history of rounds. The state is a deterministic summary of the player's last few rounds, built only from
measures that describe the player rather than the level (docs/pcg-train-log.md in the QA framework,
decision 4): each is a rate per opportunity, so a level with more enemies or rooms does not move it by
itself. A real game can compute the same numbers for a human (CatacombsPlayerState.cs).

    move_rate        distance moved per step / full-speed distance                    pace
    hit_rate         damage taken / damage threatened by enemy attacks started         reaction, defence
    kill_rate        enemies killed / enemies that engaged the player                  offence
    fight_rate       enemies engaged / enemies seen                                    fights or avoids
    exploration      rooms visited / rooms                                             explorer vs beeliner
    chest_rate       chests opened / chests
    path_efficiency  shortest route through the objectives reached / distance walked   navigation, getting lost
    puzzle_speed     puzzle par time / time spent in puzzle rooms                      puzzle skill
    health_at_exit   health left / max health, cleared levels                          how close the level was
    item_use         pickups collected (not keys) / pickups available                  resource play
    arena_clear      arenas cleared / arenas entered                                   fights it cannot skip
    death_arena      share of deaths in an arena            \
    death_hallway    share of deaths outside any room        | what kind of challenge beats them
    death_puzzle     share of deaths in a puzzle room        | (the rest died in an ordinary room)
    death_exit       share of deaths in the exit room       /
    clear_rate       share of rounds that reached the exit                             overall success
    trend_hit        older half's hit rate - newer half's                              \ still improving
    trend_kill       newer half's kill rate - older half's                              | (positive = better)
    trend_clear      newer half's clear rate - older half's                            /
    history          how many of the last N rounds exist                               how far to trust the rest

Rates map [0, 1] to [-1, 1]; trends are already differences in [-1, 1]. A feature with no data yet (no attack,
no enemy seen, no puzzle, no death, too few rounds for a trend) sits at 0, and history says how much data
there is. Some features cannot vary yet: puzzle rooms are off in curriculum phase 1, and the simulated players
differ only in reaction and speed. They are in the state now because adding inputs later means training a new
model from scratch. Raw completion time is left out on purpose: it mostly measures the level and its seed.
"""

from __future__ import annotations

from collections.abc import Callable, Iterable, Sequence
from dataclasses import dataclass, field
import itertools
import math
import statistics

import numpy as np

# QaPlayerController: moveSpeed 4 units/s x StepDurationSeconds 0.1. A human's equivalent is distance per
# second / moveSpeed.
FULL_SPEED_STEP = 0.4
DEATH_PLACES = ("arena", "hallway", "puzzle", "exit")
STATE_FEATURES = ("move_rate", "hit_rate", "kill_rate", "fight_rate", "exploration", "chest_rate", "path_efficiency",
                  "puzzle_speed", "health_at_exit", "item_use", "arena_clear",
                  *(f"death_{place}" for place in DEATH_PLACES),
                  "clear_rate", "trend_hit", "trend_kill", "trend_clear", "history")
STATE_SIZE = len(STATE_FEATURES)


@dataclass(frozen=True)
class Round:
    """What one played level says about the player. Counts the trial did not report are 0."""
    move_rate: float          # fraction of full-speed distance per step
    damage: float
    damage_threatened: float  # summed damage of the enemy attacks started against the player
    kills: int
    enemies_engaged: int      # enemies that chased or attacked the player
    enemies_seen: int         # enemies the player had in sight at least once
    rooms_visited: int
    rooms: int
    chests_opened: int
    chests: int
    path_shortest: float      # shortest route spawn -> objectives in the order reached (keys, exit)
    path_walked: float        # distance walked until the last objective reached
    puzzle_par_seconds: float
    puzzle_seconds: float     # time spent locked in puzzle rooms, solved or not
    health_left: float        # fraction of max health at the end
    items_collected: int      # pickups other than exit keys
    items: int                # pickups available, chest contents included
    arenas_entered: int
    arenas_cleared: int
    death_place: str          # "" (did not die), "room" or one of DEATH_PLACES
    cleared: bool
    steps: int


def measure(evidence: dict) -> Round | None:
    """One round from Catacombs episode evidence; None when no step was played (the level failed to
    generate, or had too few keys), since such a level says nothing about the player."""
    moves = evidence.get("movement") or []
    if moves:
        points = [evidence["spawn"], *(move["position"] for move in moves)]
        distance = sum(math.hypot(b["x"] - a["x"], b["z"] - a["z"]) for a, b in itertools.pairwise(points))
        actions = len(moves)
    elif evidence.get("distance_walked") is not None and int(evidence.get("steps") or 0) > 0:
        # The gameplay agent's trials report no movement samples, only the distance walked over the episode.
        distance = float(evidence["distance_walked"])
        actions = int(evidence["steps"])
    else:
        return None
    attacks = int(evidence.get("enemy_attacks_started", 0))
    def get(key, default=0):
        value = evidence.get(key)
        return default if value is None else value
    died = evidence.get("end_reason") == "death"
    return Round(move_rate=distance / actions / FULL_SPEED_STEP,
                 damage=float(evidence["damage_taken"]),
                 # Trials before damage_threatened was reported: every attack threatened 1 (the basic enemy).
                 damage_threatened=float(evidence.get("damage_threatened", attacks)),
                 kills=int(get("enemies_killed")), enemies_engaged=int(get("enemies_engaged")),
                 enemies_seen=int(get("enemies_seen")),
                 rooms_visited=int(get("rooms_visited")), rooms=int(get("room_count")),
                 chests_opened=int(get("chests_opened")), chests=int(get("chests_spawned")),
                 path_shortest=float(get("path_shortest")), path_walked=float(get("path_walked")),
                 puzzle_par_seconds=float(get("puzzle_par_seconds")), puzzle_seconds=float(get("puzzle_seconds")),
                 health_left=float(get("health_left_fraction", 1.0 - float(evidence["damage_taken"]) / 10.0)),
                 items_collected=int(get("treasure_collected")), items=int(get("loot_spawned")),
                 arenas_entered=int(get("arenas_entered")), arenas_cleared=int(get("arenas_cleared")),
                 death_place=(get("death_place", "") or "room") if died else "",  # "" from older trials: a room
                 cleared=bool(evidence["reached_exit"]), steps=int(evidence["steps"]))


def unit(value: float | None) -> float:
    """[0, 1] -> [-1, 1]; unknown -> 0."""
    return 0.0 if value is None else 2.0 * min(max(value, 0.0), 1.0) - 1.0


def pooled(rounds: Sequence[Round], numerator: Callable[[Round], float],
           denominator: Callable[[Round], float]) -> float | None:
    """A rate over the whole window (per-level counts are small); unknown without any opportunity."""
    total = sum(denominator(r) for r in rounds)
    return sum(numerator(r) for r in rounds) / total if total > 0 else None


def mean(values: Sequence[float]) -> float | None:
    return statistics.fmean(values) if values else None


def hit_rate(rounds: Sequence[Round]) -> float | None:
    return pooled(rounds, lambda r: r.damage, lambda r: r.damage_threatened)


def kill_rate(rounds: Sequence[Round]) -> float | None:
    return pooled(rounds, lambda r: r.kills, lambda r: r.enemies_engaged)


def clear_rate(rounds: Sequence[Round]) -> float | None:
    return mean([float(r.cleared) for r in rounds])


def trend(rounds: Sequence[Round], rate: Callable[[Sequence[Round]], float | None], better_when_higher: bool) -> float:
    """Newer half minus older half of the window (older minus newer when lower is better), clipped to
    [-1, 1]; 0 with fewer than two rounds or when either half has no data. With an odd count the middle
    round joins the newer half."""
    if len(rounds) < 2:
        return 0.0
    middle = len(rounds) // 2
    older, newer = rate(rounds[:middle]), rate(rounds[middle:])
    if older is None or newer is None:
        return 0.0
    change = newer - older if better_when_higher else older - newer
    return float(min(max(change, -1.0), 1.0))


def summarize(rounds: Sequence[Round], window: int) -> np.ndarray:
    """The state vector (STATE_FEATURES order) from the last `window` rounds."""
    recent = list(rounds)[-window:] if window > 0 else []
    move = statistics.median(r.move_rate for r in recent) if recent else None  # median: one stuck level barely counts
    deaths = [r.death_place for r in recent if r.death_place]
    death_shares = [sum(place == p for place in deaths) / len(deaths) if deaths else None for p in DEATH_PLACES]
    rates = [
        move,
        hit_rate(recent),
        kill_rate(recent),
        pooled(recent, lambda r: r.enemies_engaged, lambda r: r.enemies_seen),
        mean([r.rooms_visited / r.rooms for r in recent if r.rooms > 0]),
        pooled(recent, lambda r: r.chests_opened, lambda r: r.chests),
        pooled(recent, lambda r: r.path_shortest, lambda r: r.path_walked),
        pooled(recent, lambda r: r.puzzle_par_seconds, lambda r: r.puzzle_seconds),
        mean([r.health_left for r in recent if r.cleared]),
        pooled(recent, lambda r: r.items_collected, lambda r: r.items),
        pooled(recent, lambda r: r.arenas_cleared, lambda r: r.arenas_entered),
        *death_shares,
        clear_rate(recent),
    ]
    trends = [trend(recent, hit_rate, better_when_higher=False), trend(recent, kill_rate, better_when_higher=True),
              trend(recent, clear_rate, better_when_higher=True)]
    history = len(recent) / window if window > 0 else 0.0
    return np.array([*(unit(rate) for rate in rates), *trends, unit(history)], dtype=np.float32)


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
