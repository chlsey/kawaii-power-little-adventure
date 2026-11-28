"""Replay 100 seeds from the original mixed-room benchmark with frozen QA-50."""

from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import math
import shutil
from subprocess import TimeoutExpired

import torch
from stable_baselines3 import PPO

from evaluate_navigator3 import audit as summarize_navigator
from evaluate_navigator3_room_scale import retain
from evaluate_navigator4 import CHECKPOINT, DIAGNOSTICS, SHA256
from evaluate_two_room_navigation import phase
from run_local_movement import GAME, checkpoint_hash, save
from run_waypoint_chain import records
from train_mixed_room_exit import summary

REFERENCE = GAME / "SavedModels/qa/local-waypoint-v1/qa-mixed-exit-20261110-030013-train"
PARENT = DIAGNOSTICS / "qa83-navigator4-20261118-091120-tight"
SEEDS = list(range(481000, 481100))
FIXTURE_FILES = {"Assets/Editor/QaTwoRoomNavigationSession.cs", "Training/evaluate_two_room_navigation.py"}


def tiles(layout):
    return {(round(p["x"], 3), round(p["z"], 3)) for p in layout["floors"]}


def audit(directory):
    previous = records(REFERENCE / "parent-evaluation/episodes.jsonl")[:len(SEEDS)]
    previous_layouts = records(REFERENCE / "parent-evaluation/layouts.jsonl")[:len(SEEDS)]
    rows = records(directory / "episodes.jsonl")
    layouts = records(directory / "layouts.jsonl")
    for group in (previous, previous_layouts, rows, layouts):
        assert [r["seed"] for r in group] == SEEDS
    for before, after in zip(previous_layouts, layouts):
        assert after["mixed_rooms"] and after["observed_navigation"]
        for field in ("rooms", "spawn", "exit", "room_centers", "room_details"):
            assert before[field] == after[field], (after["seed"], field)
        assert tiles(before) == tiles(after), (after["seed"], "floor plan")

    steps, missing, streak = Counter(), Counter(), Counter()
    longest_gap = 0
    with gzip.open(directory / "actions.jsonl.gz", "rt", encoding="utf-8") as stream:
        for line in stream:
            action = json.loads(line)
            seed = action["seed"]
            steps[seed] += 1
            assert steps[seed] == action["step"]
            assert action["queries"] <= 64 and action["expansions"] <= 256
            if action["has_waypoint"]:
                point, waypoint = action["position"], action["waypoint"]
                assert math.hypot(point["x"] - waypoint["x"], point["z"] - waypoint["z"]) <= 10.0011
                streak[seed] = 0
            else:
                assert action["action"] == [0, 0]
                missing[seed] += 1
                streak[seed] += 1
                longest_gap = max(longest_gap, streak[seed])

    for row in rows:
        seed = row["seed"]
        assert row["navigator4"] and row["mixed_rooms"] and row["total_reward"] == 0
        assert steps[seed] == row["steps"] and missing[seed] == row["no_waypoint_actions"]
        assert row["completed"] or row["steps"] == 600
    improved = [b["seed"] for a, b in zip(previous, rows) if b["completed"] and not a["completed"]]
    regressed = [b["seed"] for a, b in zip(previous, rows) if a["completed"] and not b["completed"]]
    return dict(navigator4=summary(rows) | summarize_navigator(rows),
                baseline=summary(previous), geometry_matches=len(layouts),
                initially_visible=sum(r["initial_exit_visible"] for r in layouts),
                longest_waypoint_gap=longest_gap, gained_exits=improved, lost_exits=regressed,
                timeouts=[{k: r[k] for k in ("seed", "room_count", "room_types", "exit_discovered",
                          "final_phase", "final_exit_distance", "no_waypoint_actions")}
                          for r in rows if not r["completed"]])


# original seeded 1–3-room layouts -> follow observed waypoints with frozen QA-50 -> check exits and every action
def run():
    prior = json.loads((PARENT / "campaign.json").read_text())
    reference = json.loads((REFERENCE / "run.json").read_text())
    assert reference["parent_sha256"] == SHA256 and prior["status"] == "complete"
    hashes = {name: checkpoint_hash(GAME / name) for name in prior["source_sha256"]}
    changed = {name for name in hashes if hashes[name] != prior["source_sha256"][name]}
    assert changed == FIXTURE_FILES, changed
    for name in ("Assets/Editor/QaMixedRoomLayout.cs", "Training/evaluate_navigator4_mixed.py"):
        hashes[name] = checkpoint_hash(GAME / name)
    assert hashes["Assets/Editor/QaMixedRoomLayout.cs"] == reference["source_sha256"]["Assets/Editor/QaMixedRoomLayout.cs"]
    assert checkpoint_hash(CHECKPOINT) == SHA256

    torch.set_num_threads(1)
    model = PPO.load(CHECKPOINT, device="cpu")
    model.policy.set_training_mode(False)
    assert model.observation_contract == "local-waypoint-v1"
    counters = (model.num_timesteps, model._n_updates)
    assert counters == (prior["model_steps"], prior["optimizer_epochs"])
    weights = {key: tensor.clone() for key, tensor in model.policy.state_dict().items()}

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    name = f"qa84-navigator4-{stamp}-mixed"
    archive, runtime = DIAGNOSTICS / name, GAME / "Logs" / name
    archive.mkdir()
    runtime.mkdir()
    for name in hashes:
        target = archive / "source" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(GAME / name, target)
    settings = {p: p.read_bytes() for p in (GAME / "ProjectSettings").iterdir() if p.is_file()}
    backup = runtime / "original-settings"
    backup.mkdir()
    for p, data in settings.items():
        (backup / p.name).write_bytes(data)

    campaign = dict(status="running", qa_id="QA-84", checkpoint="QA-50", navigator="Navigator 4",
                    seeds=SEEDS, max_actions=600, action_seconds=0.1, new_training_episodes=0,
                    checkpoint_sha256=SHA256, model_steps=counters[0], optimizer_epochs=counters[1],
                    lineage_training_episodes=prior["lineage_training_episodes"], source_sha256=hashes,
                    fixture_only_source_changes=sorted(changed), runtime=str(runtime),
                    baseline=str(REFERENCE / "parent-evaluation"), editor_shutdown_timeout=False)
    save(archive / "campaign.json", campaign)
    print(archive, flush=True)
    output = runtime / "evaluation"
    try:
        try:
            phase(runtime, "evaluation", SEEDS, model=model, observed=True, navigator4=True, mixed=True)
        except TimeoutExpired:
            if not all((output / marker).is_file() for marker in ("session-finished.txt", "unity-finished.txt")):
                raise
            campaign["editor_shutdown_timeout"] = True
            with (output / "actions.jsonl").open("rb") as original, gzip.open(output / "actions.jsonl.gz", "wb") as target:
                shutil.copyfileobj(original, target)
            (output / "actions.jsonl").unlink()
        retain(output, archive / "evaluation")
        result = audit(archive / "evaluation")
        assert (model.num_timesteps, model._n_updates) == counters and checkpoint_hash(CHECKPOINT) == SHA256
        assert all(torch.equal(value, model.policy.state_dict()[key]) for key, value in weights.items())
        assert all(checkpoint_hash(GAME / name) == checkpoint_hash(archive / "source" / name) == digest
                   for name, digest in hashes.items())
        save(archive / "results.json", result)
        campaign.update(status="complete", weights_and_counters_verified=True, sources_verified=True)
    except BaseException as error:
        campaign.update(status="failed", error=repr(error))
        raise
    finally:
        for path, data in settings.items():
            if path.read_bytes() != data:
                path.write_bytes(data)
        campaign["settings_restored"] = all(path.read_bytes() == data for path, data in settings.items())
        save(archive / "campaign.json", campaign)


if __name__ == "__main__":
    run()
