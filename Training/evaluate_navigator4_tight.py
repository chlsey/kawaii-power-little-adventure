"""Run frozen QA-50 and Navigator 4 on width-controlled, two-room Unity fixtures."""

from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import math
import shutil
from subprocess import TimeoutExpired

import torch
from stable_baselines3 import PPO

from evaluate_navigator3_room_scale import MAX_ACTIONS, phase, summary
from evaluate_navigator4 import CHECKPOINT, DIAGNOSTICS, SHA256
from run_local_movement import GAME, checkpoint_hash, save
from run_waypoint_chain import records

PARENT = DIAGNOSTICS / "qa82-navigator4-20261118-070142-fresh-four"
SUITE = "medium_tight"
SEEDS = list(range(764000, 764040))
WIDTHS = (0.75, 1.0, 1.25, 1.5, 2.0)
FIXTURE = "Assets/Editor/QaCornerNavigationSession.cs"


def audit(directory):
    layouts = records(directory / "layouts.jsonl")
    episodes = records(directory / "episodes.jsonl")
    wide_layouts = records(PARENT / "medium_wide/layouts.jsonl")[:len(SEEDS)]
    assert [r["seed"] for r in layouts] == [r["seed"] for r in episodes] == SEEDS
    assert [r["seed"] for r in wide_layouts] == SEEDS
    assert all(not r["initial_exit_visible"] for r in layouts)
    assert Counter((r["width"], r["orientation"]) for r in layouts) == {
        (width, rotation): 2 for width in WIDTHS for rotation in range(4)
    }
    for tight, wide in zip(layouts, wide_layouts):
        for field in ("spawn", "exit", "nodes", "orientation", "room_count", "room_size", "corridor_length", "world_radius"):
            assert tight[field] == wide[field], (tight["seed"], field)
    orientation = {r["seed"]: r["orientation"] for r in layouts}
    steps, missing, streak, longest_gap = Counter(), Counter(), Counter(), Counter()
    progress = {seed: -math.inf for seed in SEEDS}
    with gzip.open(directory / "actions.jsonl.gz", "rt", encoding="utf-8") as stream:
        for line in stream:
            action = json.loads(line)
            seed = action["seed"]
            steps[seed] += 1
            assert action["step"] == steps[seed]
            assert action["queries"] <= 64 and action["expansions"] <= 256
            for pose in (action["position"], action["after"]):
                x, z = pose["x"], pose["z"]
                # Invert the fixture's quarter-turn to measure progress along the connector.
                progress[seed] = max(progress[seed], (x, -z, -x, z)[orientation[seed]])
            if action["has_waypoint"]:
                streak[seed] = 0
            else:
                assert action["move_x"] == action["move_z"] == 0
                missing[seed] += 1
                streak[seed] += 1
                longest_gap[seed] = max(longest_gap[seed], streak[seed])

    for row in episodes:
        seed = row["seed"]
        assert steps[seed] == row["steps"] and missing[seed] == row["no_waypoint_actions"]
        assert row["completed"] or row["steps"] == MAX_ACTIONS
        assert not row["completed"] or progress[seed] >= 6.1
        row["entered_corridor"] = progress[seed] >= -5.9
        row["crossed_corridor"] = progress[seed] >= 6.1
        row["longest_waypoint_gap"] = longest_gap[seed]

    by_width = {}
    for width in WIDTHS:
        rows = [r for r in episodes if r["width"] == width]
        by_width[str(width)] = dict(summary(rows),
            entered_corridor=sum(r["entered_corridor"] for r in rows),
            crossed_corridor=sum(r["crossed_corridor"] for r in rows),
            longest_waypoint_gap=max(r["longest_waypoint_gap"] for r in rows),
            timeouts=[{key: r[key] for key in ("seed", "entered_corridor", "crossed_corridor",
                      "exit_discovered", "no_waypoint_actions", "longest_waypoint_gap", "final_status")}
                      for r in rows if not r["completed"]])
    wide_rows = records(PARENT / "medium_wide/episodes.jsonl")[:len(SEEDS)]
    assert [r["seed"] for r in wide_rows] == SEEDS
    return dict(total=summary(episodes), by_width=by_width, matched_wide=summary(wide_rows))


# two rooms joined by a narrow corridor -> frozen player explores -> check crossings, exits and waypoint gaps
def run():
    prior = json.loads((PARENT / "campaign.json").read_text())
    assert prior["status"] == "complete"
    hashes = {name: checkpoint_hash(GAME / name) for name in prior["source_sha256"]}
    changed = {name for name in hashes if hashes[name] != prior["source_sha256"][name]}
    assert changed == {FIXTURE}, changed
    runner = "Training/evaluate_navigator4_tight.py"
    hashes[runner] = checkpoint_hash(GAME / runner)
    assert checkpoint_hash(CHECKPOINT) == SHA256

    torch.set_num_threads(1)
    model = PPO.load(CHECKPOINT, device="cpu")
    model.policy.set_training_mode(False)
    assert model.observation_contract == "local-waypoint-v1"
    counters = (model.num_timesteps, model._n_updates)
    assert counters == (prior["model_steps"], prior["optimizer_epochs"])
    weights = {key: value.clone() for key, value in model.policy.state_dict().items()}

    name = "qa83-navigator4-" + datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S") + "-tight"
    archive, runtime = DIAGNOSTICS / name, GAME / "Logs" / name
    archive.mkdir()
    runtime.mkdir()
    for source in hashes:
        target = archive / "source" / source
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(GAME / source, target)
    settings = {p: p.read_bytes() for p in (GAME / "ProjectSettings").iterdir() if p.is_file()}
    backup = runtime / "original-settings"
    backup.mkdir()
    for p, data in settings.items():
        (backup / p.name).write_bytes(data)

    manifest = dict(status="running", qa_id="QA-83", navigator="Navigator 4", checkpoint="QA-50",
                    checkpoint_sha256=SHA256, model_steps=counters[0], optimizer_epochs=counters[1],
                    lineage_training_episodes=prior["lineage_training_episodes"], new_training_episodes=0,
                    source_sha256=hashes, fixture_only_source_changes=sorted(changed),
                    seeds=SEEDS, clear_widths=WIDTHS, max_actions=MAX_ACTIONS, simulated_seconds_per_action=0.1,
                    matched_wide_archive=PARENT.name, runtime=str(runtime), editor_shutdown_timeout=False)
    save(archive / "campaign.json", manifest)
    print(archive, flush=True)
    try:
        try:
            phase(runtime, archive, SUITE, SUITE, SEEDS, model=model, navigator4=True, first_seed=SEEDS[0])
        except TimeoutExpired:
            if not all((runtime / SUITE / marker).is_file()
                       for marker in ("session-finished.txt", "unity-finished.txt")):
                raise
            manifest["editor_shutdown_timeout"] = True
        result = audit(archive / SUITE)
        assert (model.num_timesteps, model._n_updates) == counters and checkpoint_hash(CHECKPOINT) == SHA256
        assert all(torch.equal(value, model.policy.state_dict()[key]) for key, value in weights.items())
        assert all(checkpoint_hash(GAME / name) == checkpoint_hash(archive / "source" / name) == digest
                   for name, digest in hashes.items())
        save(archive / "results.json", result)
        manifest.update(status="complete", weights_and_counters_verified=True, sources_verified=True)
    except BaseException as error:
        manifest.update(status="failed", error=repr(error))
        raise
    finally:
        for path, data in settings.items():
            if path.read_bytes() != data:
                path.write_bytes(data)
        manifest["settings_restored"] = all(path.read_bytes() == data for path, data in settings.items())
        save(archive / "campaign.json", manifest)


if __name__ == "__main__":
    run()
