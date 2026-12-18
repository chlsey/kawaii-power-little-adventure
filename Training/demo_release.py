"""Summarize the demo experiments and check the candidate hashes before promotion."""
import argparse
import json
from pathlib import Path

import demo_benchmark as demo
from demo_train import select


def read(path):
    return json.loads(path.read_text())


def summary(score, profiles=False):
    fields = ("levels", "target_difficulty", "clears", "deaths", "pressure_mean", "too_easy", "too_hard",
              "late_clears", "generation_failed", "timeouts", "min_profile_clear_rate", "min_profile_target_rate",
              "layouts", "settings", "onnx_mismatches", "opening_levels", "opening_targets", "steps", "first_seed", "sha256")
    item = {k: score[k] for k in fields if k in score}
    item["reaction_targets"] = {r: v["target_difficulty"] for r, v in score["reaction_groups"].items()}
    for stage, result in score["milestones"].items():
        item[f"{stage}_misses"] = [key for key, ok in result["checks"].items() if not ok]
    if profiles:
        item["profiles"] = {k: {"targets": v["target_difficulty"], "clears": v["clears"]}
                            for k, v in score["profiles"].items()}
    return item


def checked_scores(folder):
    scores = []
    for u in (5, 10, 15):
        score = read(folder / f"u{u}.json")
        if score["sha256"] != demo.checkpoint(folder / f"u{u}.onnx") or score["levels"] != 96:
            raise ValueError(f"Incomplete or mismatched checkpoint in {folder}")
        scores.append(score)
    return scores


def audit(directory, results, final_tour):
    baseline = read(directory / "base/results.json")
    report = {
        "goals": baseline["tour"]["Hell"]["goals"],
        "qa_sha256": demo.checkpoint(demo.HERE.parent / "final models/cathedral_waypoint_mean.onnx"),
        "baseline": {mode: {k: summary(v, True) for k, v in models.items()} for mode, models in baseline.items()},
        "calibration": {}, "validation": {}, "released": {},
    }
    counts = report["validation_counts"] = {"new_rounds": 0, "scored_rounds": 0}
    qualified = {k: {} for k in demo.LEVELS}
    for cycle in (1, 2, 3):
        grid, out = directory / f"grid{cycle}", directory / f"cycle{cycle}"
        if not (out / "selected.json").exists():
            continue
        for path in out.rglob("w*.jsonl"):
            with path.open() as rows:
                counts["new_rounds"] += sum(1 for _ in rows)
        trials_per_level = {k: len(v) * 36 for k, v in read(grid / "settings.json").items()}
        if cycle == 3 and (directory / "hell-extra/episodes.jsonl").is_file():
            with (directory / "hell-extra/episodes.jsonl").open() as records:
                trials_per_level["Hell"] = trials_per_level.get("Hell", 0) + sum(1 for _ in records)
        report["calibration"][cycle] = trials_per_level
        validation = report["validation"][cycle] = {}
        for name in demo.LEVELS:
            folder = out / name
            if not folder.exists():
                continue
            scores = checked_scores(folder)
            counts["scored_rounds"] += sum(s["levels"] for s in scores)
            update = select(scores)
            if update != read(out / "selected.json").get(name):
                raise ValueError(f"Invalid selection for {name} in cycle {cycle}")
            validation[name] = {s["update"]: summary(s) for s in scores}
            if update:
                sha = demo.checkpoint(folder / f"u{update}.onnx")
                qualified[name][sha] = f"cycle{cycle}/{name}/u{update}.onnx"

    trials = [read(path / "results.json") for path in results]
    for trial in trials:
        for name, solo in trial["standalone"].items():
            if solo["sha256"] not in qualified[name] or solo["sha256"] != trial["tour"][name]["sha256"]:
                raise ValueError(f"{name} release test used an unselected or inconsistent checkpoint")
    tour = read(final_tour / "results.json")["tour"]
    report["release_tests"] = [{mode: {k: summary(v, True) for k, v in models.items()}
                                for mode, models in trial.items()} for trial in trials]
    report["final_tour"] = {name: summary(tour[name], True) for name in demo.LEVELS}
    for name in demo.LEVELS:
        if tour[name]["levels"] != 480 or tour[name].get("onnx_mismatches"):
            raise ValueError(f"Incomplete or inconsistent final tour for {name}")
        active = tour[name]["sha256"]
        source = qualified[name].get(active)
        if active == baseline["tour"][name]["sha256"]:
            source = "retained"
        elif not source or not any(
                name in trial["standalone"] and
                demo.eligible(trial["standalone"][name], trial["tour"][name], active)
                and demo.eligible(trial["standalone"][name], tour[name], active) for trial in trials):
            raise ValueError(f"{name} did not pass both release gates and the final tour")
        report["released"][name] = source
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--trial", type=Path, action="append", default=[], help="Both modes, one folder per test")
    parser.add_argument("--tour", type=Path, required=True, help="Recheck of the exact proposed combination")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = audit(args.directory, args.trial, args.tour)
    args.output.write_text(json.dumps(report, indent=2) + "\n")
    print(report["released"])


if __name__ == "__main__":
    main()
