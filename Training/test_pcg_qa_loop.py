"""Tests for pcg_qa_loop.py that need no Unity, Docker or QA framework run."""

import json
from pathlib import Path

import pytest
import yaml

import pcg_qa_loop as loop
import player_state

CONFIG = Path(__file__).with_name("pcg-catacombs.yaml")
CAVES = Path(__file__).with_name("pcg-caves-history.yaml")
PHASE1 = Path(__file__).with_name("pcg-catacombs-phase1.yaml")
CATHEDRAL = Path(__file__).with_name("pcg-cathedral-phase1.yaml")


def evidence(steps=1700, exit=True, keys=3, failed=False, candidate_id="c", step_length=0.4, damage=0.0,
             rooms=19, required=3, enemies=8, died=False):
    return {"candidate_id": candidate_id, "generation_failed": failed, "reached_exit": exit, "steps": steps,
            "exit_keys_collected": keys, "exit_keys_required": required,
            "end_reason": "death" if died else "exit" if exit else "timeout", "room_count": rooms,
            "enemies_spawned": enemies, "damage_taken": damage, "enemy_attacks_started": 0,
            "catacombs": {"GridWidth": 50},
            "spawn": {"x": 0.0, "y": 0.0, "z": 0.0},
            "movement": [{"position": {"x": step_length * (i + 1), "y": 0.0, "z": 0.0}} for i in range(steps)]}


# the Python action size must match the C# decoder the trial uses, for every level
@pytest.mark.parametrize("level", sorted(loop.LEVELS))
def test_action_size_matches_csharp(level):
    loop.check_action_size(loop.LEVELS[level])


def test_caves_uses_hell_success_criteria():
    config = yaml.safe_load(CAVES.read_text(encoding="utf-8"))
    hell = yaml.safe_load(CAVES.with_name("pcg-hell-prelim.yaml").read_text(encoding="utf-8"))
    loop.check_evaluation(config)
    assert loop.level_of(config).scene == "Caves"
    assert config["trained_actions"] == list(loop.level_of(config).action_names)
    assert config["trained_actions"][4:] == ["guard_count", "guard_health", "guard_radius", "guard_arc", "wardens"]
    for key in ("players", "trial", "reward", "qa_model"):
        assert config[key] == hell[key]
    for key in ("goals", "every_updates", "rounds", "final_sessions"):
        assert config["evaluation"][key] == hell["evaluation"][key]


def test_caves_export_and_diagnostic():
    import hashlib
    import numpy as np

    folder = CAVES.parent
    path = folder.parent / "final models/trial_caves_history.onnx"
    report = json.loads((folder / "changelog/caves-history-diagnostic.json").read_text())
    assert report["checkpoint_sha256"] == hashlib.sha256(path.read_bytes()).hexdigest()
    assert path.read_bytes() == (folder.parent / "Assets/DemoModels/PCGCavesHistory/pcg_caves_history.onnx").read_bytes()
    config = yaml.safe_load(CAVES.read_text(encoding="utf-8"))
    evaluation = config["evaluation"]
    assert report["first_seed"] == evaluation["diagnostic_seed"]
    assert report["levels"] == 480 and all(p["levels"] == 40 for p in report["profiles"].values())
    previous = report["milestones"]
    loop.assess_goals(report, evaluation["goals"])
    assert report["milestones"] == previous
    settings = json.loads((folder / "caves-bandit-actions.json").read_text())
    players = player_state.population({**config["players"], "copies": 1})
    policy = loop.OnnxPolicy(path)
    actions, _ = policy.predict(player_state.states(players))
    assert actions.shape == (12, 4) and np.all(actions == actions[0])
    assert any(np.allclose(actions[0], row) for row in settings)


def test_caves_guards_benchmark():
    import hashlib
    import numpy as np

    folder = CAVES.parent
    path = folder.parent / "final models/pcg_caves_guards.onnx"
    qa = folder.parent / "final models/cathedral_waypoint_mean.onnx"
    report = json.loads((folder / "changelog/caves-guards-benchmark.json").read_text())
    config = yaml.safe_load(CAVES.read_text(encoding="utf-8"))
    evaluation = config["evaluation"]
    assert report["qa_sha256"] == hashlib.sha256(qa.read_bytes()).hexdigest()
    assert report["checkpoint_sha256"] == hashlib.sha256(path.read_bytes()).hexdigest()
    assert path.read_bytes() == (folder.parent / "Assets/DemoModels/PCGCavesGuards" / path.name).read_bytes()
    assert report["first_seed"] == evaluation["final_seed"]
    assert report["levels"] == 480 and len(report["profiles"]) == 12
    assert all(p["levels"] == 40 for p in report["profiles"].values())
    assert [v["update"] for v in report["validation"]] == [5, 10, 15]
    assert all(v["passed"] and v["first_seed"] == evaluation["validation_seed"] for v in report["validation"])
    assert report["validation"][0]["checkpoint_sha256"] == report["checkpoint_sha256"]
    loop.assess_goals(report, evaluation["goals"])
    assert report["passed"] and len(report["checks"]) == 13
    settings = json.loads((folder / "caves-guards-actions.json").read_text())
    players = player_state.population({**config["players"], "copies": 1})
    actions, _ = loop.OnnxPolicy(path).predict(player_state.states(players))
    assert actions.shape == (12, 9) and np.allclose(actions, settings[0])


@pytest.mark.parametrize("seed", [885999, 895039, 999999])
def test_caves_diagnostic_seeds_are_independent(seed):
    config = yaml.safe_load(CAVES.read_text(encoding="utf-8"))
    config["evaluation"]["diagnostic_seed"] = seed
    with pytest.raises(ValueError, match="Diagnostic seeds"):
        loop.check_evaluation(config)


@pytest.mark.parametrize("outputs", [4, 9])
def test_caves_frozen_evaluation_resets_sessions(tmp_path, outputs):
    import numpy as np

    config = yaml.safe_load(CAVES.read_text(encoding="utf-8"))
    checkpoint = tmp_path / "test.onnx"
    checkpoint.write_bytes(b"test")
    first = config["evaluation"]["final_seed"]
    seen = set()

    class Policy:
        def predict(self, states, deterministic):
            assert deterministic and states.shape == (60, 20)
            assert np.all(states[:, -1] == min(1, len(seen) // 60 / 2 - 1))
            return np.zeros((60, outputs)), None

    def play(batch, index):
        for c in batch:
            assert c["action"] == [0] * 9
            assert c["seed"] == first + 8 * int(c["player"]["id"].split("-c")[1]) + index - 1
            seen.add((c["player"]["id"], c["seed"]))
        return [dict(evidence(steps=1, damage=2), seed=c["seed"], player_id=c["player"]["id"],
                     player_reaction_seconds=c["player"]["reaction_seconds"],
                     player_move_speed_scale=c["player"]["move_speed_scale"]) for c in batch]

    result = loop.evaluate(Policy(), checkpoint, config, CAVES.parent, tmp_path, 10, True, play)
    assert result["levels"] == len(seen) == 480
    assert len(result["profiles"]) == 12
    assert len(result["checks"]) == 13 and result["passed"]


# configs without a level train the catacombs
def test_level_defaults_to_catacombs():
    assert loop.level_of({}) is loop.LEVELS["catacombs"]
    assert loop.level_of({"level": "cathedral"}).scene == "Cathedral"
    assert loop.ACTION_SIZE == 12 and loop.LEVELS["cathedral"].action_size == 9


# band: full credit 1400-2000, linear to zero at 700 and 3400
@pytest.mark.parametrize("steps, expected", [
    (700, 0.0), (1050, 0.5), (1400, 1.0), (1700, 1.0), (2000, 1.0), (2700, 0.5), (3400, 0.0), (7200, 0.0),
])
def test_step_band(steps, expected):
    assert loop.step_band(steps, (1400, 2000), (700, 3400)) == pytest.approx(expected)


# failures, deaths and timeouts -> fixed scores; a clear earns 1 + pressure + content within the time cap
def test_score_components():
    weights = loop.RewardWeights()
    assert loop.score(evidence(failed=True), weights)[0] == -1.0
    short_keys = {**evidence(exit=False, keys=0, steps=0), "end_reason": "invalid_key_layout"}
    assert loop.score(short_keys, weights)[0] == -1.0
    assert loop.score(evidence(exit=False, died=True, damage=10.0), weights)[0] == -0.5
    assert loop.score(evidence(exit=False, damage=3.0), weights)[0] == 0.0

    full, parts = loop.score(evidence(damage=4.0, rooms=35, required=5, enemies=20), weights)
    assert parts["pressure"] == 1.0 and parts["content"] == pytest.approx(1.5)
    assert full == pytest.approx(3.5)
    # today's level, untouched by enemies: clear + 0.5*(19/35) + 0.5*(2/4) + 0.5*(8/20)
    plain, parts = loop.score(evidence(), weights)
    assert parts["pressure"] == 0.0
    assert plain == pytest.approx(1.0 + 0.5 * 19 / 35 + 0.25 + 0.2)
    # one key earns no key credit; damage 1 earns half pressure; content halves at 4400 steps, gone by 5400
    assert loop.score(evidence(required=1), weights)[1]["keys"] == 0.0
    assert loop.score(evidence(damage=1.0), weights)[1]["pressure"] == pytest.approx(0.5)
    assert loop.score(evidence(steps=4400), weights)[1]["in_time"] == pytest.approx(0.5)
    assert loop.score(evidence(steps=6000), weights)[0] == pytest.approx(1.0)


# reward v3 (phase 1 config): rooms, keys and enemy count earn nothing; kills and cleared arenas do, within the cap
def test_score_v3_pays_for_fights_won():
    reward = yaml.safe_load(PHASE1.read_text(encoding="utf-8"))["reward"]
    weights = loop.RewardWeights(**{k: tuple(v) if isinstance(v, list) else v for k, v in reward.items()})
    plain, parts = loop.score(evidence(rooms=35, required=5, enemies=20), weights)
    assert plain == pytest.approx(1.0) and parts["content"] == 0.0
    fought = {**evidence(damage=4.0), "enemies_killed": 15, "arenas_cleared": 2}
    assert loop.score(fought, weights)[0] == pytest.approx(1.0 + 1.0 + 0.75 + 1.5)
    half = {**evidence(), "enemies_killed": 6, "arenas_cleared": 1}
    assert loop.score(half, weights)[1]["content"] == pytest.approx(0.75 * 6 / 15 + 1.5 * 0.5)
    assert loop.score({**fought, "steps": 5400}, weights)[0] == pytest.approx(2.0)


# the phase 1 config trains exactly the deployed model's outputs and keeps arenas on the basic enemy
def test_phase1_config_matches_deployed_outputs():
    config = yaml.safe_load(PHASE1.read_text(encoding="utf-8"))
    source = loop.POLICY_MAPPING.read_text(encoding="utf-8")
    trained = source.split("TrainedActions = {")[1].split("}")[0]
    names = {"GridWidth": "grid_width", "GridHeight": "grid_height", "MaxRoomSize": "max_room_size",
             "ExitKeyCount": "exit_key_count", "EnemyCount": "enemy_count", "ArenaRoomCount": "arena_room_count",
             "ArenaEnemies": "arena_enemies"}
    assert [names[name.strip()] for name in trained.split(",")] == config["trained_actions"]
    assert config["trial"]["arena_basic_enemies"] is True


# the cathedral phase 1 config: the same recipe on CathedralPolicyMapping, puzzles removed by the trial
def test_cathedral_phase1_config_matches_deployed_outputs():
    config = yaml.safe_load(CATHEDRAL.read_text(encoding="utf-8"))
    level = loop.level_of(config)
    assert level.name == "cathedral"
    source = level.mapping.read_text(encoding="utf-8")
    trained = source.split("TrainedActions = {")[1].split("}")[0]
    names = {"GridWidth": "grid_width", "GridHeight": "grid_height", "RoomSize": "room_size",
             "ExitKeyCount": "exit_key_count", "EnemyCount": "enemy_count", "ArenaRoomCount": "arena_room_count",
             "ArenaEnemies": "arena_enemies"}
    assert [names[name.strip()] for name in trained.split(",")] == config["trained_actions"]
    # the C# action indices follow the Python action order
    for index, name in enumerate(level.action_names):
        constant = "".join(part.capitalize() for part in name.split("_"))
        assert f"public const int {constant} = {index};" in source
    assert config["trial"]["arena_basic_enemies"] is True and config["trial"]["no_puzzle_rooms"] is True
    phase1 = yaml.safe_load(PHASE1.read_text(encoding="utf-8"))
    assert config["reward"] == phase1["reward"] and config["players"] == phase1["players"]


# write episodes for two trials -> read back in candidate order -> a missing candidate aborts
def test_read_evidence(tmp_path):
    for trial, ids in (("t1", ["b"]), ("t2", ["a"])):
        output = tmp_path / "nodes" / "pcg" / "trials" / trial / "output"
        output.mkdir(parents=True)
        (output / "episodes.jsonl").write_text(
            "".join(json.dumps({"report": {"evidence": evidence(candidate_id=i)}}) + "\n" for i in ids), encoding="utf-8")
    records = loop.read_evidence(tmp_path, [{"id": "a"}, {"id": "b"}])
    assert [record["candidate_id"] for record in records] == ["a", "b"]
    with pytest.raises(RuntimeError, match="no episode"):
        loop.read_evidence(tmp_path, [{"id": "a"}, {"id": "missing"}])


# a suite that errors after saving every episode is kept; one missing episodes is retried once, then fails
def test_play_tolerates_exit_errors_and_retries(tmp_path, monkeypatch):
    config = yaml.safe_load(CONFIG.read_text(encoding="utf-8"))
    config.update(environments=1)
    candidates = [{"id": "a", "seed": 1, "action": [0.0] * loop.ACTION_SIZE},
                  {"id": "b", "seed": 2, "action": [0.0] * loop.ACTION_SIZE}]
    outcomes = []

    def fake_run(command, cwd, stdout, stderr):
        code, played = outcomes.pop(0)
        output = Path(command[-1]).parent / "qa-run-x" / "nodes" / "pcg" / "trials" / "t" / "output"
        output.mkdir(parents=True)
        (output / "episodes.jsonl").write_text(
            "".join(json.dumps({"report": {"evidence": evidence(candidate_id=i)}}) + "\n" for i in played), encoding="utf-8")
        return type("Done", (), {"returncode": code})()

    monkeypatch.setattr(loop.subprocess, "run", fake_run)
    runner = loop.SuiteRunner(config, tmp_path / "r1", CONFIG.parent)
    outcomes[:] = [(1, ["a", "b"])]
    assert [r["candidate_id"] for r in runner.play(candidates, 1)] == ["a", "b"]
    assert not (tmp_path / "r1" / "u0001r").exists()

    outcomes[:] = [(1, ["a"]), (0, ["a", "b"])]
    assert [r["candidate_id"] for r in runner.play(candidates, 2)] == ["a", "b"]
    assert (tmp_path / "r1" / "u0002r").is_dir()

    outcomes[:] = [(1, ["a"]), (1, [])]
    with pytest.raises(loop.SuiteFailed):
        runner.play(candidates, 3)


# candidates split evenly across environments, each carrying the trial settings
def test_suite_splits_candidates(tmp_path):
    config = yaml.safe_load(CONFIG.read_text(encoding="utf-8"))
    config.update(candidates_per_update=4, environments=2)
    runner = loop.SuiteRunner(config, tmp_path, CONFIG.parent)
    candidates = [{"id": str(i), "seed": i, "action": [0.0] * loop.ACTION_SIZE} for i in range(4)]
    suite = runner.suite(candidates, tmp_path)
    node = suite["nodes"][0]
    assert node["episodes_per_trial"] == 2
    assert [[c["id"] for c in env["parameters"]["candidates"]] for env in node["environments"]] == [["0", "1"], ["2", "3"]]
    assert node["environments"][0]["parameters"]["action_limit"] == 7200
    assert Path(suite["model_preparation"]["cache_dir"]).is_absolute()
    with pytest.raises(ValueError, match="divide"):
        runner.suite(candidates[:3], tmp_path)


# three PPO updates against a fake QA run where slow players take longer -> each player's setting is played
# on its seeds with its profile, states follow the history and restart with the session, logs, ONNX export
def test_training_loop_with_fake_suite(tmp_path):
    config = yaml.safe_load(CONFIG.read_text(encoding="utf-8"))
    config.update(run_root=str(tmp_path / "runs"), seed=1, environments=2,
                  rl_package=str(CONFIG.parents[2] / "unity-reinforcement-learning"))
    config["players"] = {"reaction_seconds": [0.0], "move_speed_scale": [1.0, 0.5], "copies": 2,
                         "seeds_per_player": 2, "history_rounds": 4, "session_updates": 2}
    config["ppo"]["batch_size"] = 2
    played = []

    def play(candidates, update):
        played.append(candidates)
        return [evidence(steps=int(100 * (1 + 0.3 * c["action"][0]) / c["player"]["move_speed_scale"]),
                         candidate_id=c["id"], step_length=0.4 * c["player"]["move_speed_scale"])
                for c in candidates]

    root = loop.train(config, CONFIG.parent, updates=3, resume=None, play=play)

    assert len(played) == 3 and all(len(batch) == 8 for batch in played)
    assert len({c["seed"] for batch in played for c in batch}) == 24
    first = played[0]
    assert [c["player"]["id"] for c in first] == ["r0-s1-c0"] * 2 + ["r0-s0.5-c0"] * 2 + ["r0-s1-c1"] * 2 + ["r0-s0.5-c1"] * 2
    assert all(first[i]["action"] == first[i + 1]["action"] for i in range(0, 8, 2))  # one setting per player
    assert all(-1.0 <= value <= 1.0 for batch in played for c in batch for value in c["action"])
    # only the trained actions (grid, room size, keys, enemy count) vary; the other five stay at today's value
    assert all(len(c["action"]) == loop.ACTION_SIZE and c["action"][3:8] == [0.0] * 5 for c in first)
    assert len({(*c["action"][:3], *c["action"][8:]) for c in first}) == 4

    rows = [json.loads(line) for line in (root / "candidates.jsonl").read_text(encoding="utf-8").splitlines()]
    assert len(rows) == 24
    states = {(row["update"], row["player"]["id"]): dict(zip(player_state.STATE_FEATURES, row["state"])) for row in rows}
    fresh = dict(zip(player_state.STATE_FEATURES, [0.0] * (player_state.STATE_SIZE - 1) + [-1.0]))
    assert states[1, "r0-s1-c0"] == fresh                                                  # fresh player
    pick = lambda state: [state[k] for k in ("move_rate", "clear_rate", "history", "exploration", "hit_rate")]
    # 2 of 4 rounds; the fake levels report no rooms visited (exploration -1) and no attacks (hit rate unknown, 0)
    assert pick(states[2, "r0-s1-c0"]) == pytest.approx([1.0, 1.0, 0.0, -1.0, 0.0])        # full speed
    assert pick(states[2, "r0-s0.5-c0"]) == pytest.approx([0.0, 1.0, 0.0, -1.0, 0.0])      # half speed
    assert states[3, "r0-s1-c0"] == fresh                                                  # session restarted
    pair = [row for row in rows if row["update"] == 1 and row["player"]["id"] == "r0-s1-c0"]
    assert pair[0]["player_reward"] == pytest.approx((pair[0]["reward"] + pair[1]["reward"]) / 2)

    updates = [json.loads(line) for line in (root / "updates.jsonl").read_text(encoding="utf-8").splitlines()]
    assert [u["update"] for u in updates] == [1, 2, 3]
    assert set(updates[0]["profiles"]) == {"r0-s1", "r0-s0.5"}
    assert (root / "checkpoints" / "update-0003.zip").is_file()
    assert (root / "pcg-catacombs.onnx").stat().st_size > 0


# the cathedral: its scene, its 9 actions with only the trained 7 varying, its parameters logged, its ONNX name
def test_cathedral_training_loop_with_fake_suite(tmp_path):
    config = yaml.safe_load(CATHEDRAL.read_text(encoding="utf-8"))
    config.update(run_root=str(tmp_path / "runs"), seed=1, environments=2,
                  rl_package=str(CATHEDRAL.parents[2] / "unity-reinforcement-learning"))
    config["players"] = {"reaction_seconds": [0.0], "move_speed_scale": [1.0, 0.5], "copies": 2,
                         "seeds_per_player": 2, "history_rounds": 4, "session_updates": 2}
    config["ppo"]["batch_size"] = 2
    played = []

    def play(candidates, update):
        played.append(candidates)
        return [{**evidence(candidate_id=c["id"]), "cathedral": {"GridWidth": 50}} for c in candidates]

    suite = loop.SuiteRunner(config, tmp_path, CATHEDRAL.parent).suite([{"id": "a"}, {"id": "b"}], tmp_path)
    assert {env["scene"] for env in suite["nodes"][0]["environments"]} == {"Cathedral"}
    assert suite["nodes"][0]["environments"][0]["parameters"]["no_puzzle_rooms"] is True

    root = loop.train(config, CATHEDRAL.parent, updates=2, resume=None, play=play)
    first = played[0]
    # trained: grid width/height, room size (0-2), keys, enemy count, arena count, arena enemies (4-7)
    assert all(len(c["action"]) == 9 and c["action"][3] == 0.0 and c["action"][8] == 0.0 for c in first)
    assert len({tuple(c["action"]) for c in first}) == 4
    row = json.loads((root / "candidates.jsonl").read_text(encoding="utf-8").splitlines()[0])
    assert row["cathedral"] == {"GridWidth": 50} and "catacombs" not in row
    assert (root / "pcg-cathedral.onnx").stat().st_size > 0


# per-player band: off by default; on, the fastest profile keeps the band and the slowest gets band_min_scale
def test_damage_band_by_profile():
    fast = {"player_reaction_seconds": 0.0, "player_move_speed_scale": 1.0}
    slow = {"player_reaction_seconds": 1.0, "player_move_speed_scale": 0.5}
    assert loop.damage_band(slow, loop.RewardWeights()) == ((2.0, 6.0), (0.0, 9.0))
    weights = loop.RewardWeights(band_min_scale=0.4)
    assert loop.damage_band(fast, weights) == ((2.0, 6.0), (0.0, 9.0))
    full, zero = loop.damage_band(slow, weights)
    assert full == pytest.approx((0.8, 2.4)) and zero == pytest.approx((0.0, 3.6))
    middle = {"player_reaction_seconds": 0.5, "player_move_speed_scale": 0.75}
    assert loop.player_skill(middle, weights) == pytest.approx(0.5)
    # 4 damage is full pressure for the fast player and none for the slow one
    level = {"end_reason": "exit", "reached_exit": True, "damage_taken": 4.0, "steps": 1000, "room_count": 10,
             "exit_keys_required": 1, "enemies_spawned": 5}
    _, fast_parts = loop.score({**level, **fast}, weights)
    _, slow_parts = loop.score({**level, **slow}, weights)
    assert fast_parts["pressure"] == 1.0 and slow_parts["pressure"] == 0.0


# phase 2 configs resume their phase 1 runs with the same outputs and players, on the gameplay agent
@pytest.mark.parametrize("name,parent", [("pcg-catacombs-phase2.yaml", PHASE1), ("pcg-cathedral-phase2.yaml", CATHEDRAL)])
def test_phase2_configs(name, parent):
    config = yaml.safe_load((Path(__file__).parent / name).read_text(encoding="utf-8"))
    phase1 = yaml.safe_load(parent.read_text(encoding="utf-8"))
    assert loop.level_of(config).name == loop.level_of(phase1).name
    assert config["trained_actions"] == phase1["trained_actions"] and config["players"] == phase1["players"]
    assert config["resume"].endswith("checkpoints/update-0040.zip")
    trial = config["trial"]
    assert trial["gameplay_agent"] is True and trial["arena_basic_enemies"] is False
    assert trial["monster_weights"] == [1, 1, 1] and trial["puzzle_room_count"] == 2
    loop.RewardWeights(**{key: tuple(v) if isinstance(v, list) else v for key, v in config["reward"].items()})


# the Hell prelim config trains every HellPolicyMapping action, fresh, on the gameplay agent
def test_hell_prelim_config():
    config = yaml.safe_load((Path(__file__).parent / "pcg-hell-prelim.yaml").read_text(encoding="utf-8"))
    level = loop.level_of(config)
    assert level.name == "hell" and list(level.action_names) == config["trained_actions"]
    source = level.mapping.read_text(encoding="utf-8")
    for index, name in enumerate(level.action_names):
        constant = "".join(part.capitalize() for part in name.split("_"))
        assert f"public const int {constant} = {index};" in source
    assert "resume" not in config and config["trial"]["gameplay_agent"] is True
    loop.RewardWeights(**{key: tuple(v) if isinstance(v, list) else v for key, v in config["reward"].items()})
