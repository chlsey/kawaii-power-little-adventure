"""Hell floor check: how low can the 1.0 s-reaction players' death rate go?

    python hell_floor_check.py pcg-hell-prelim.yaml [--run <training run folder>] [--seeds 8]

The three 1.0 s-reaction profiles play the same seeds in each setup, through the real suite runner and the
full-game QA agent:
  plain  - the all-zero action (today's Hell)
  easy4  - 4 rooms, 1 wave of 1 monster, 1 boss room, health x0.5, windup x1.4, 6 crates
  easy2  - as easy4 with 2 rooms
  model  - with --run: each profile's mean action over that run's last 5 updates (no sampling noise)
Prints clears, deaths, damage and kills per setup and profile, and where each death happened."""
import argparse
import collections
import json
import sys
import time
from pathlib import Path

import numpy as np
import yaml

TRAINING = Path(__file__).resolve().parent
sys.path.insert(0, str(TRAINING))
import pcg_qa_loop as loop  # noqa: E402
import player_state as ps  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("config")
parser.add_argument("--run", type=Path, help="training run whose last 5 mean actions to play as the model setup")
parser.add_argument("--seeds", type=int, default=8)
args = parser.parse_args()

config_path = TRAINING / args.config
config = yaml.safe_load(config_path.read_text(encoding="utf-8"))
level = loop.level_of(config)
names = level.action_names
root = (config_path.parent / config["run_root"]).resolve() / ("floor-" + time.strftime("%m%d-%H%M%S"))
root.mkdir(parents=True)
players = [p for p in ps.population({**config["players"], "copies": 1}) if p.id.startswith("r1-")]


def action(**values):
    a = [0.0] * level.action_size
    for k, v in values.items():
        a[names.index(k)] = v
    return a


easy = dict(waves_per_room=-1.0, enemies_per_wave=-1.0, boss_room_count=-1.0, enemy_health_scale=-1.0,
            enemy_windup_scale=1.0, cover_crates=1.0)
setups = {"plain": action(), "easy4": action(**easy), "easy2": action(room_count=-1.0, **easy)}
model = {}
if args.run:
    updates = [json.loads(line) for line in (args.run / "updates.jsonl").read_text().splitlines() if line.strip()]
    for p in players:
        profile = p.id.rsplit("-c", 1)[0]
        model[p.id] = [float(x) for x in np.mean([u["profiles"][profile]["action_mean"] for u in updates[-5:]], axis=0)]
    setups["model"] = None


def action_for(kind, player):
    return model[player.id] if kind == "model" else setups[kind]


candidates = [{"id": f"{kind}-{p.id}-k{k}", "seed": 9100 + 31 * i + k, "action": action_for(kind, p),
               "player": p.profile()}
              for kind in setups for i, p in enumerate(players) for k in range(args.seeds)]
started = time.monotonic()
evidence = loop.SuiteRunner(config, root, config_path.parent).play(candidates, 1)
print(f"{len(evidence)} levels in {time.monotonic() - started:.0f}s, run {root}")

for kind in setups:
    first = next(r for c, r in zip(candidates, evidence) if c["id"].startswith(kind + "-"))
    print(kind, "decoded (first profile)", json.dumps(first.get("hell")))
print()
print(f"{'setup':6} {'player':12} levels cleared died timeout genfail arenas won damage kills steps_cleared")
for kind in setups:
    for p in players + [None]:
        rows = [r for c, r in zip(candidates, evidence)
                if c["id"].startswith(kind + "-") and (p is None or c["player"]["id"] == p.id)]
        t = collections.Counter()
        for r in rows:
            t["cleared"] += r["reached_exit"]
            t["died"] += r["end_reason"] == "death"
            t["timeout"] += r["end_reason"] not in ("death", "exit") and not r["reached_exit"]
            t["genfail"] += loop.generation_failed(r)
            t["arenas"] += r.get("arenas", 0)
            t["won"] += r.get("arenas_cleared", 0)
            t["damage"] += r["damage_taken"]
            t["kills"] += r.get("enemies_killed", 0)
        steps = sorted(r["steps"] for r in rows if r["reached_exit"])
        n = len(rows)
        print(f"{kind:6} {(p.id if p else 'all'):12} {n:6} {t['cleared']:7} {t['died']:4} {t['timeout']:7} "
              f"{t['genfail']:7} {t['arenas'] / n:6.1f} {t['won'] / n:3.1f} {t['damage'] / n:6.1f} "
              f"{t['kills'] / n:5.1f} {steps[len(steps) // 2] if steps else '-'}")
    print()
print("deaths (id, place, arenas won before):")
for c, r in zip(candidates, evidence):
    if r["end_reason"] == "death":
        print(" ", (c["id"], r.get("death_place"), r.get("arenas_cleared")))
