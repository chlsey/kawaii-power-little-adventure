"""Tests for pcg_qa_loop.py that need no Unity, Docker or QA framework run."""

import json
from pathlib import Path

import pytest
import yaml

import pcg_qa_loop as loop

CONFIG = Path(__file__).with_name("pcg-catacombs.yaml")


def evidence(steps=1700, exit=True, keys=3, failed=False, candidate_id="c", step_length=0.4, damage=0.0,
             rooms=19, required=3, enemies=8, died=False):
    return {"candidate_id": candidate_id, "generation_failed": failed, "reached_exit": exit, "steps": steps,
            "exit_keys_collected": keys, "exit_keys_required": required,
            "end_reason": "death" if died else "exit" if exit else "timeout", "room_count": rooms,
            "enemies_spawned": enemies, "damage_taken": damage, "enemy_attacks_started": 0,
            "catacombs": {"GridWidth": 50},
            "spawn": {"x": 0.0, "y": 0.0, "z": 0.0},
            "movement": [{"position": {"x": step_length * (i + 1), "y": 0.0, "z": 0.0}} for i in range(steps)]}


# the Python action size must match the C# decoder the trial uses
def test_action_size_matches_csharp():
    loop.check_action_size()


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
    states = {(row["update"], row["player"]["id"]): row["state"] for row in rows}
    assert states[1, "r0-s1-c0"] == [0.0, 0.0, 0.0, -1.0]                                  # fresh player
    assert states[2, "r0-s1-c0"] == pytest.approx([1.0, 0.0, 1.0, 0.0])                    # 2 of 4 rounds, full speed
    assert states[2, "r0-s0.5-c0"] == pytest.approx([0.0, 0.0, 1.0, 0.0])                  # half speed
    assert states[3, "r0-s1-c0"] == [0.0, 0.0, 0.0, -1.0]                                  # session restarted
    pair = [row for row in rows if row["update"] == 1 and row["player"]["id"] == "r0-s1-c0"]
    assert pair[0]["player_reward"] == pytest.approx((pair[0]["reward"] + pair[1]["reward"]) / 2)

    updates = [json.loads(line) for line in (root / "updates.jsonl").read_text(encoding="utf-8").splitlines()]
    assert [u["update"] for u in updates] == [1, 2, 3]
    assert set(updates[0]["profiles"]) == {"r0-s1", "r0-s0.5"}
    assert (root / "checkpoints" / "update-0003.zip").is_file()
    assert (root / "pcg-catacombs.onnx").stat().st_size > 0
