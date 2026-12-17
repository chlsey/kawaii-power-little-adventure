"""Summarise held-out PCG checks and, for training runs, overall trend, first vs last 5 updates per player profile,
and the mean action per profile over the last 5 updates with its correlation to reaction time and move speed.

    python pcg_run_summary.py <run folder> [config.yaml]

With a config, the action columns are named from that level's mapping (the run folder's own config.yaml is used
when none is given)."""
import json
import sys
from pathlib import Path

import numpy as np
import yaml

sys.path.insert(0, str(Path(__file__).resolve().parent))
import pcg_qa_loop as loop  # noqa: E402

run = Path(sys.argv[1])
benchmarks = sorted(run.glob("v*/summary.json")) + list(run.glob("final/summary.json"))
for path in benchmarks:
    result = json.loads(path.read_text(encoding="utf-8"))
    if "checks" in result:
        label = result["checkpoint"] if result["update"] is None else f"update {result['update']}"
        print(f"{path.parent.name} ({label})", loop.format_goals(result))
        if path.parent.name == "final":
            print("profile         clear   target   easy   hard   late   pressure")
            for profile, stats in result["profiles"].items():
                print(f"{profile:12s} {stats['clear_rate']:8.1%} {stats['target_difficulty_rate']:8.1%} "
                      f"{stats['too_easy']:6d} {stats['too_hard']:6d} {stats['late_clears']:6d} "
                      f"{stats['pressure_mean']:10.3f}")
    else:
        print(path.parent.name, "clear", result["clear_rate"], "pressure", result["pressure_mean"])
if benchmarks and not (run / "updates.jsonl").exists():
    sys.exit(0)

config_path = Path(sys.argv[2]) if len(sys.argv) > 2 else run / "config.yaml"
names = None
if config_path.exists():
    names = loop.level_of(yaml.safe_load(config_path.read_text(encoding="utf-8"))).action_names
updates = [json.loads(line) for line in (run / "updates.jsonl").read_text().splitlines() if line.strip()]
keys = ["reward_mean", "clear_rate", "death_rate", "pressure_mean", "content_mean", "enemies_mean", "kills_mean",
        "arenas_mean", "damage_mean", "median_steps_cleared"]
if updates and "target_difficulty_rate" in updates[0]:
    keys.insert(0, "target_difficulty_rate")


def block(rows):
    return {k: round(float(np.mean([r[k] for r in rows if r.get(k) is not None])), 3) for k in keys}


middle = len(updates) // 2
print("overall")
for label, rows in (("first 5", updates[:5]), ("middle 5", updates[middle - 2:middle + 3]), ("last 5", updates[-5:])):
    print(" ", label, block(rows), "generation failures", sum(r["generation_failed"] for r in rows))
print("reward by update:", " ".join(f"{u['reward_mean']:.2f}" for u in updates))
print("clear by update: ", " ".join(f"{u['clear_rate']:.2f}" for u in updates))

profiles = list(updates[0]["profiles"])
print("\nper profile, first 5 -> last 5 updates")
for p in profiles:
    a = block([u["profiles"][p] for u in updates[:5]])
    b = block([u["profiles"][p] for u in updates[-5:]])
    print(f"  {p:11s}", " ".join(f"{k.replace('_mean', '')}={a[k]:.2f}->{b[k]:.2f}" for k in
                                   ("reward_mean", "clear_rate", "damage_mean", "enemies_mean", "kills_mean",
                                    "arenas_mean", "median_steps_cleared")))

print("\nmean action, last 5 updates (trained dimensions only)")
last = {p: np.mean([u["profiles"][p]["action_mean"] for u in updates[-5:]], axis=0) for p in profiles}
dims = [i for i in range(len(last[profiles[0]])) if any(abs(last[p][i]) > 1e-6 for p in profiles)]
print("  dims", dims, names and [names[i] if i < len(names) else i for i in dims])
for p in profiles:
    print(f"  {p:11s}", " ".join(f"{last[p][i]:+.2f}" for i in dims))
react = np.array([float(p.split("-")[0][1:]) for p in profiles])
speed = np.array([float(p.split("-")[1][1:]) for p in profiles])
print("  corr with reaction:", " ".join(f"{np.corrcoef(react, [last[p][i] for p in profiles])[0, 1]:+.2f}" for i in dims))
print("  corr with speed:   ", " ".join(f"{np.corrcoef(speed, [last[p][i] for p in profiles])[0, 1]:+.2f}" for i in dims))
for k in ("enemies_mean", "damage_mean", "clear_rate", "arenas_mean"):
    v = [np.mean([u["profiles"][p][k] for u in updates[-5:]]) for p in profiles]
    print(f"  {k} last 5 corr reaction {np.corrcoef(react, v)[0, 1]:+.2f} speed {np.corrcoef(speed, v)[0, 1]:+.2f}")
