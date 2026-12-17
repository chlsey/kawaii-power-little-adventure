"""Caves pre-training check: can the full-game QA agent clear the flooded Caves at each end of the action range?

    python caves_precheck.py pcg-caves-profile.yaml [--seeds 4]

Three profiles (0 s reaction at full speed, 0.6 s at 0.75 speed, 1.0 s at half speed) play the same seeds in
each setup, through the real suite runner:
  authored - the all-zero action (CavesSettings.asset)
  easy     - least lava, widest chambers and paths, no bridges, fewest enemies and swarms, slow windups,
             most chests, fewest and weakest splashes
  hard     - the opposite of easy
Prints clears, deaths, damage, kills, chests and lava splashes per setup and profile."""
import argparse
import json
import sys
import time
from pathlib import Path

import yaml

TRAINING = Path(__file__).resolve().parent
sys.path.insert(0, str(TRAINING))
import pcg_qa_loop as loop  # noqa: E402
import player_state as ps  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("config")
parser.add_argument("--seeds", type=int, default=4)
args = parser.parse_args()

config_path = TRAINING / args.config
config = yaml.safe_load(config_path.read_text(encoding="utf-8"))
level = loop.level_of(config)
names = level.action_names
root = (config_path.parent / config["run_root"]).resolve() / ("caves-check-" + time.strftime("%m%d-%H%M%S"))
root.mkdir(parents=True)
wanted = {"r0-s1", "r0.6-s0.75", "r1-s0.5"}
players = [p for p in ps.population({**config["players"], "copies": 1}) if p.id.rsplit("-c", 1)[0] in wanted]

easy = {"lava_flood": -1, "chamber_radius": 1, "path_width": 1, "bridges": -1, "enemy_count": -1, "swarm_count": -1,
        "swarm_size": -1, "imp_weight": 0, "brute_weight": 0, "caster_weight": 0, "enemy_windup_scale": 1,
        "loot_crates": 1, "lava_splash_chance": -1, "lava_splash_damage": -1}
setups = {"authored": [0.0] * level.action_size,
          "easy": [float(easy[n]) for n in names],
          "hard": [-float(easy[n]) for n in names]}

candidates = [{"id": f"{kind}-{p.id}-k{k}", "seed": 9300 + 31 * i + k, "action": setups[kind], "player": p.profile()}
              for kind in setups for i, p in enumerate(players) for k in range(args.seeds)]
started = time.monotonic()
evidence = loop.SuiteRunner(config, root, config_path.parent).play(candidates, 1)
print(f"{len(evidence)} levels in {time.monotonic() - started:.0f}s, run {root}")
for kind in setups:
    first = next(r for c, r in zip(candidates, evidence) if c["id"].startswith(kind + "-"))
    print(kind, "decoded", json.dumps(first.get("caves")))
print()
print(f"{'setup':9} {'player':12} levels cleared died timeout genfail damage kills enemies chests splashes hits steps")
for kind in setups:
    for p in players + [None]:
        rows = [r for c, r in zip(candidates, evidence)
                if c["id"].startswith(kind + "-") and (p is None or c["player"]["id"] == p.id)]
        n = len(rows)
        mean = lambda key: sum(float(r.get(key, 0) or 0) for r in rows) / n  # noqa: E731
        cleared = sum(bool(r.get("reached_exit")) for r in rows)
        died = sum(r.get("end_reason") == "death" for r in rows)
        timeout = sum(r.get("end_reason") in ("timeout", "max_actions") for r in rows)
        failed = sum(loop.generation_failed(r) for r in rows)
        print(f"{kind:9} {(p.id if p else 'all'):12} {n:6} {cleared:7} {died:4} {timeout:7} {failed:7} "
              f"{mean('damage_taken'):6.1f} {mean('enemies_killed'):5.1f} {mean('enemies_spawned'):7.1f} "
              f"{mean('chests_opened'):6.1f} {mean('lava_splashes'):8.1f} {mean('lava_splash_hits'):4.1f} {mean('steps'):5.0f}")
print()
for c, r in zip(candidates, evidence):
    if r.get("end_reason") not in ("exit",) and not r.get("reached_exit"):
        print("not cleared:", c["id"], r.get("end_reason"), "damage", r.get("damage_taken"), "steps", r.get("steps"))
