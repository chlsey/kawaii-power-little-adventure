"""Run Navigator 4 with frozen QA-50 on 100 seeded, branching Unity dungeons."""

from collections import Counter, deque
from datetime import datetime, timezone
import gzip
import json
import shutil
from subprocess import TimeoutExpired

import torch
from stable_baselines3 import PPO

from evaluate_navigator3 import audit as summarize_navigation
from evaluate_navigator3_room_scale import retain
from evaluate_navigator4 import CHECKPOINT, DIAGNOSTICS, SHA256, guidance
from evaluate_two_room_navigation import phase
from run_local_movement import GAME, checkpoint_hash, save
from run_waypoint_chain import records

PARENT = DIAGNOSTICS / "qa84-navigator4-20261118-164732-mixed"
SEEDS = list(range(766000, 766100))
CHANGED_FIXTURES = {"Assets/Editor/QaMixedRoomLayout.cs", "Assets/Editor/QaTwoRoomNavigationSession.cs",
                    "Training/evaluate_two_room_navigation.py"}


def cell(point):
    return round(point["x"]), round(point["z"])


def audit_layout(layout):
    assert layout["expansive_rooms"] and layout["observed_navigation"] and not layout["initial_exit_visible"]
    rooms = layout["room_details"]
    floor = {cell(point) for point in layout["floors"]}
    room_floors = [{cell(point) for point in room["floor_cells"]} for room in rooms]
    connectors = layout["connectors"]
    assert len(rooms) == layout["rooms"] == 2 + layout["seed"] % 5
    assert len(connectors) == len(rooms) and sum(c["alternate"] for c in connectors) == 1
    endpoints = [set() for _ in rooms]
    for connector in connectors:
        from_room, to_room = connector["from_room"], connector["to_room"]
        start, end, obstacle = map(cell, (connector["from"], connector["to"], connector["obstacle"]))
        assert start in room_floors[from_room] and end in room_floors[to_room]
        assert obstacle not in floor and connector["length"] >= 18
        endpoints[from_room].add(start)
        endpoints[to_room].add(end)
    assert sum(len(ports) >= 2 for ports in endpoints) >= 2

    start, goal = cell(layout["spawn"]), cell(layout["exit"])
    assert start in room_floors[0] and goal in room_floors[-1]
    distance = {start: 0}
    pending = deque([start])
    while pending:
        x, z = pending.popleft()
        for neighbor in ((x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1)):
            if neighbor in floor and neighbor not in distance:
                distance[neighbor] = distance[x, z] + 1
                pending.append(neighbor)
    assert distance.keys() == floor and distance[goal] == layout["shortest_path_cells"]
    return frozenset((x - start[0], z - start[1]) for x, z in floor)


def audit(directory):
    layouts = records(directory / "layouts.jsonl")
    rows = records(directory / "episodes.jsonl")
    assert [r["seed"] for r in layouts] == [r["seed"] for r in rows] == SEEDS
    assert len({audit_layout(layout) for layout in layouts}) == len(SEEDS)
    assert Counter(r["rooms"] for r in layouts) == {n: 20 for n in range(2, 7)}
    assert all(r["navigator4"] and r["total_reward"] == 0 and
               (r["completed"] or r["steps"] == 1800) for r in rows)
    actions = guidance(directory / "actions.jsonl.gz", generated=True, seeds=set(SEEDS), current=True)
    summary = summarize_navigation(rows)
    assert actions["actions"] == summary["actions"] and actions["missing"] == summary["no_waypoint_actions"]
    by_count = {}
    for count in range(2, 7):
        group = [r for r in rows if r["room_count"] == count]
        by_count[str(count)] = dict(summarize_navigation(group),
            exits_by_60s=sum(r["completed"] and r["steps"] <= 600 for r in group),
            exits_by_120s=sum(r["completed"] and r["steps"] <= 1200 for r in group))
    lengths = [c["length"] for layout in layouts for c in layout["connectors"]]
    routes = [layout["shortest_path_cells"] for layout in layouts]
    return dict(total=summary, by_room_count=by_count, guidance=actions, verified_layouts=len(layouts),
                connector_centerline_length_range=[min(lengths), max(lengths)],
                shortest_path_cells_range=[min(routes), max(routes)],
                wall_islands=len(lengths), alternate_routes=len(layouts),
                timeouts=[{k: r[k] for k in ("seed", "room_count", "room_types", "exit_discovered",
                          "entered_exit_room", "final_phase", "final_exit_distance",
                          "no_waypoint_actions", "navigation_status")} for r in rows if not r["completed"]])


# generate loops and obstructed corridors -> frozen QA-50 follows Navigator 4 -> audit layouts, exits and actions
def run():
    prior = json.loads((PARENT / "campaign.json").read_text())
    assert prior["status"] == "complete" and checkpoint_hash(CHECKPOINT) == SHA256
    hashes = {name: checkpoint_hash(GAME / name) for name in prior["source_sha256"]}
    changed = {name for name in hashes if hashes[name] != prior["source_sha256"][name]}
    assert changed == CHANGED_FIXTURES, changed
    runner = "Training/evaluate_navigator4_expansive.py"
    hashes[runner] = checkpoint_hash(GAME / runner)
    torch.set_num_threads(1)
    model = PPO.load(CHECKPOINT, device="cpu")
    model.policy.set_training_mode(False)
    assert model.observation_contract == "local-waypoint-v1"
    counters = (model.num_timesteps, model._n_updates)
    assert counters == (prior["model_steps"], prior["optimizer_epochs"])
    weights = {key: tensor.clone() for key, tensor in model.policy.state_dict().items()}

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    name = f"qa85-navigator4-{stamp}-expansive"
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
    manifest = dict(status="running", qa_id="QA-85", checkpoint="QA-50", navigator="Navigator 4",
                    seeds=SEEDS, max_actions=1800, action_seconds=0.1, new_training_episodes=0,
                    checkpoint_sha256=SHA256, model_steps=counters[0], optimizer_epochs=counters[1],
                    lineage_training_episodes=prior["lineage_training_episodes"], source_sha256=hashes,
                    fixture_only_source_changes=sorted(changed), runtime=str(runtime),
                    editor_shutdown_timeout=False)
    save(archive / "campaign.json", manifest)
    print(archive, flush=True)
    output = runtime / "evaluation"
    try:
        try:
            phase(runtime, "evaluation", SEEDS, model=model, observed=True, navigator4=True, expansive=True)
        except TimeoutExpired:
            if not all((output / marker).is_file() for marker in ("session-finished.txt", "unity-finished.txt")):
                raise
            manifest["editor_shutdown_timeout"] = True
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
