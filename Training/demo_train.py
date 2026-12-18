"""Calibrate and validate four contextual bandits in the Dec17FinalDemo player."""
import argparse
import json
from pathlib import Path

import numpy as np
import torch

import demo_benchmark as demo
import hell_bandit as bandit
import pcg_qa_loop as loop
import player_state as ps

ROOT = Path(__file__).resolve().parent
WIDTH = {"Cathedral": 7, "Caves": 19, "Catacombs": 7, "Hell": 11}


def initial():
    tables = json.loads((ROOT / "demo-settings.json").read_text())
    for level, name in demo.MODELS.items():
        path = ROOT.parent / "final models" / (name + ".onnx")
        opening = loop.OnnxPolicy(path).predict(ps.summarize([], 4)[None])[0][0].tolist()
        opening += [0.] * (WIDTH[level] - len(opening))
        if not any(np.allclose(opening, action) for action in tables[level]):
            tables[level].append(opening)
    return tables


def calibration(tables, offset=0):
    jobs = []
    for name, actions in tables.items():
        i = demo.LEVELS.index(name)
        first = 21_000_000 + 100 * i + offset
        for action in actions:
            if len(action) != WIDTH[name] or not np.isfinite(action).all() or max(map(abs, action)) > 1:
                raise ValueError(f"Invalid {name} setting {action}")
            for profile in demo.PROFILES:
                for seed in range(first, first + 3):
                    jobs.append(demo.session(i, profile, [seed], action))
    return jobs


def collect(player, out, workers, tables, offset=0):
    jobs = calibration(tables, offset)
    print("Calibration", len(jobs), flush=True)
    played = demo.play(player, jobs, out, workers)
    (out / "settings.json").write_text(json.dumps(tables, indent=2))
    (out / "seed-offset.txt").write_text(str(offset))
    (out / "episodes.jsonl").write_text("".join(json.dumps(row) + "\n" for row in played))
    print(out, len(played), "levels", sum(r["steps"] for r in played), "steps", flush=True)


def from_grid(folder):
    tables = json.loads((folder / "settings.json").read_text())
    offset = folder / "seed-offset.txt"
    jobs = calibration(tables, int(offset.read_text()) if offset.exists() else 0)
    rows = [json.loads(line) for line in (folder / "episodes.jsonl").read_text().splitlines()]
    if len(jobs) != len(rows):
        raise ValueError("Incomplete calibration")
    for job, row in zip(jobs, rows, strict=True):
        player, e = demo.evidence(row, job)
        yield row["level"], dict(action=job["action"], player=player, seed=job["seeds"][0], e=e,
                                 round=demo.measured(row) if row["steps"] else None)


def train(tables, grids, out, cycle):
    torch.set_num_threads(2)
    trained = {}
    samples = {name: [] for name in tables}
    prefixes = {}
    for grid in grids:
        for name, sample in from_grid(grid):
            if cycle > 1 and name == "Catacombs" and sample["round"] is not None:
                if sample["seed"] < loop.TRAINING_SEED_MIN:
                    raise ValueError("History must come from training seeds")
                prefixes.setdefault(sample["player"]["id"], []).append(sample["round"])
            if name in tables and sample["action"] in tables[name]:
                samples[name].append(sample)
    for name, actions in tables.items():
        directory = out / name
        directory.mkdir(parents=True, exist_ok=True)
        config = {**demo.CONFIG, "level": name.lower()}
        history = prefixes if name == "Hell" else None
        tie_step = 1e-5 if name == "Hell" and cycle == 3 else 0.
        spec = dict(prefix_level="Catacombs" if history else None, tie_step=tie_step, level=name,
                    actions=actions, seed=41 + cycle, updates=15, lr=.003, cycle=cycle,
                    samples=len(samples[name]), sources=[p.name for p in grids],
                    reward=config["reward"], profiles=config["players"])
        (directory / "training.json").write_text(json.dumps(spec, indent=2))
        for update, policy in bandit.fit(actions, samples[name], config, updates=15, seed=spec["seed"],
                                        prefixes=history, tie_step=tie_step):
            if update % 5 == 0:
                file = directory / f"u{update}.onnx"
                policy.export(file)
                trained[name, update] = file
        print(name, "trained", len(samples[name]), flush=True)
    return trained


def same_trace(model, rows):
    """Replay only a full identical decision sequence from a frozen profile and seed block."""
    observed = np.asarray([row["state"] for row in rows], dtype=np.float32)
    return np.array_equal(model.predict(observed)[0], np.array([r["outputs"] for r in rows], dtype=np.float32))


def score_validation(model, jobs, played, update, path):
    parts, rewards, trials, candidates = [], [], [], []
    weights = loop.RewardWeights(**demo.CONFIG["reward"])
    for profile, rows in zip(jobs, played, strict=True):
        past = []
        if len(rows) != 8 or not same_trace(model, rows):
            raise ValueError("Player and ONNX decisions disagree")
        for row, seed in zip(rows, profile["seeds"], strict=True):
            if seed != row["seed"] or not np.allclose(ps.summarize(past, 4), row["state"], atol=1e-5, rtol=0):
                raise ValueError("Wrong seed or history")
            player, e = demo.evidence(row, profile)
            r, p = loop.score(e, weights)
            if row["steps"]:
                past.append(demo.measured(row))
            candidates.append(dict(action=row["outputs"], player=player))
            trials.append(e)
            rewards.append(r)
            parts.append(p)
    result = loop.summarize(update, np.asarray(rewards), parts, trials, candidates, 0)
    loop.assess_goals(result, demo.CONFIG["evaluation"]["goals"])
    result.update(first_seed=jobs[0]["seeds"][0], steps=sum(e["steps"] for e in trials),
                  sha256=demo.checkpoint(path))
    path.with_suffix(".json").write_text(json.dumps(result, indent=2))
    print(path.parent.name, update, result["clears"], result["target_difficulty"],
          sum(result["milestones"]["next"]["checks"].values()), "of 13 validation checks", flush=True)
    return result


def validate(player, models, out, workers, cycle):
    """Freeze updates 5/10/15 and evaluate every checkpoint, never touching release seeds."""
    results = {}
    previous = {}
    # A level that misses a release test can continue after its peers have finished this cycle.
    manifest = out / "selected.json"
    selected = json.loads(manifest.read_text()) if manifest.exists() else {}
    labels = {name for name, _ in models}
    folder = out / "Hell-sessions" if labels == {"Hell"} and cycle > 1 else out
    for update in (5, 10, 15):
        policies = {k: loop.OnnxPolicy(file) for (k, u), file in models.items() if u == update}
        jobs, ids, scheduled = {}, {}, []
        for name, model in policies.items():
            level = demo.LEVELS.index(name)
            first = 610000 + 100 * cycle + 10 * level
            jobs[name] = []
            for j, profile in enumerate(demo.PROFILES):
                job = dict(demo.session(level, profile, range(first, first + 8)), policy=name, candidate=True,
                           policy_sha256=demo.checkpoint(models[name, update]))
                jobs[name].append(job)
                if (name, j) in previous and same_trace(model, previous[name, j]):
                    continue
                ids[name, j] = len(scheduled)
                scheduled.append(job)
        if scheduled:
            fresh = demo.play(player, scheduled, folder / f"v{update}", workers, policies)
            for key, group_id in ids.items():
                previous[key] = [r for r in fresh if r["session"] == group_id]
        for name, model in policies.items():
            played = [previous[name, j] for j in range(len(demo.PROFILES))]
            path = models[name, update]
            score = score_validation(model, jobs[name], played, update, path)
            results.setdefault(name, []).append(score)
    for name, scores in results.items():
        selected.pop(name, None)
        update = select(scores)
        if update is not None:
            selected[name] = update
    (out / "selected.json").write_text(json.dumps(selected, indent=2))
    return selected


def select(scores):
    if [s["update"] for s in scores] != [5, 10, 15] or not all(
            s["milestones"]["next"]["passed"] for s in scores):
        return None
    best = max(scores, key=lambda s: (s["passed"], s["target_difficulty"],
                                      s["min_profile_target_rate"], s["pressure_mean"]))
    return best["update"]


def settings(directory, cycle):
    """Keep every previously measured setting, without playing a training seed twice."""
    tables, grids = {}, []
    for index in range(1, cycle + 1):
        grid = directory / f"grid{index}"
        grids.append(grid)
        for name, actions in json.loads((grid / "settings.json").read_text()).items():
            known = tables.setdefault(name, [])
            for action in actions:
                if action in known:
                    raise ValueError(f"Repeated {name} setting")
                known.append(action)
    return tables, grids


def run_cycle(player, directory, workers, cycle, levels):
    tables, grids = settings(directory, cycle)
    if cycle == 3 and "Hell" in levels:
        extra = directory / "hell-extra"
        if not (extra / "episodes.jsonl").exists():
            collect(player, extra, workers, {"Hell": tables["Hell"]}, offset=3)
        grids.append(extra)
    out = directory / f"cycle{cycle}"
    models = train({k: tables[k] for k in levels}, grids, out, cycle)
    selected = validate(player, models, out, workers, cycle)
    print("Selected for release tests", selected, flush=True)
    return selected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("player", type=Path)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--cycle", type=int, required=True, choices=(1, 2, 3))
    parser.add_argument("--workers", type=int, default=12)
    parser.add_argument("--levels", choices=demo.LEVELS, nargs="+", default=demo.LEVELS)
    parser.add_argument("--calibrate-only", action="store_true")
    parser.add_argument("--fit-only", action="store_true", help="Use existing calibration evidence")
    args = parser.parse_args()
    if args.calibrate_only and args.fit_only:
        parser.error("Choose one phase or run both")
    if not args.fit_only:
        tables = initial() if args.cycle == 1 else json.loads(
            (ROOT / f"demo-settings-{args.cycle}.json").read_text())
        collect(args.player, args.directory / f"grid{args.cycle}", args.workers,
                {k: v for k, v in tables.items() if k in args.levels})
    if not args.calibrate_only:
        run_cycle(args.player, args.directory, args.workers, args.cycle, args.levels)


if __name__ == "__main__":
    main()
