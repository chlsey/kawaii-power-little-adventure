"""Write random round histories and player_state's states for them, for the C# parity check:

    python player_state_parity.py OUT.json
    Unity -batchmode -quit -executeMethod CatacombsPlayerStateParity.Check -parityIn OUT.json

The C# side (Assets/Editor/CatacombsPlayerStateParity.cs) rebuilds the rounds as CatacombsRound and compares
CatacombsPlayerState.Summarize with the states written here.
"""

from __future__ import annotations

import json
from pathlib import Path
import sys

import numpy as np

import player_state as ps

# CatacombsDeathPlace enum values.
PLACES = {"": 0, "room": 1, "arena": 2, "hallway": 3, "puzzle": 4, "exit": 5}


def random_round(rng: np.random.Generator) -> ps.Round:
    rooms = int(rng.integers(0, 20))
    died = rng.random() < 0.3
    sparse = lambda value: value if rng.random() < 0.7 else 0  # some rounds lack each opportunity
    return ps.Round(move_rate=float(rng.uniform(0, 1.3)), damage=float(rng.uniform(0, 10)),
                    damage_threatened=float(sparse(rng.uniform(0, 12))), kills=int(rng.integers(0, 10)),
                    enemies_engaged=int(sparse(rng.integers(0, 10))), enemies_seen=int(sparse(rng.integers(0, 15))),
                    rooms_visited=int(rng.integers(0, rooms + 3)), rooms=rooms,
                    chests_opened=int(rng.integers(0, 3)), chests=int(sparse(rng.integers(0, 4))),
                    path_shortest=float(rng.uniform(0, 80)), path_walked=float(sparse(rng.uniform(0, 160))),
                    puzzle_par_seconds=float(sparse(10.0 * rng.integers(0, 3))), puzzle_seconds=float(sparse(rng.uniform(0, 60))),
                    health_left=float(rng.uniform(0, 1)), items_collected=int(rng.integers(0, 4)),
                    items=int(sparse(rng.integers(0, 8))), arenas_entered=int(sparse(rng.integers(0, 3))),
                    arenas_cleared=int(rng.integers(0, 3)),
                    death_place=str(rng.choice(["room", "arena", "hallway", "puzzle", "exit"])) if died else "",
                    cleared=not died and rng.random() < 0.7, steps=int(rng.integers(1, 7200)))


def as_csharp(r: ps.Round) -> dict:
    return {"MoveRate": r.move_rate, "Damage": r.damage, "DamageThreatened": r.damage_threatened, "Kills": r.kills,
            "EnemiesEngaged": r.enemies_engaged, "EnemiesSeen": r.enemies_seen, "RoomsVisited": r.rooms_visited,
            "Rooms": r.rooms, "ChestsOpened": r.chests_opened, "Chests": r.chests, "PathShortest": r.path_shortest,
            "PathWalked": r.path_walked, "PuzzleParSeconds": r.puzzle_par_seconds, "PuzzleSeconds": r.puzzle_seconds,
            "HealthLeft": r.health_left, "ItemsCollected": r.items_collected, "Items": r.items,
            "ArenasEntered": r.arenas_entered, "ArenasCleared": r.arenas_cleared,
            "DeathPlace": PLACES[r.death_place], "Cleared": r.cleared}


def main() -> int:
    rng = np.random.default_rng(7)
    cases = []
    for _ in range(300):
        rounds = [random_round(rng) for _ in range(int(rng.integers(0, 7)))]
        window = int(rng.integers(1, 6))
        cases.append({"window": window, "rounds": [as_csharp(r) for r in rounds],
                      "state": [float(v) for v in ps.summarize(rounds, window)]})
    Path(sys.argv[1]).write_text(json.dumps({"features": list(ps.STATE_FEATURES), "cases": cases}), encoding="utf-8")
    print(f"wrote {len(cases)} cases")
    return 0


if __name__ == "__main__":
    sys.exit(main())
