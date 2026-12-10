"""Tests for pcg_qa_loop.py that need no Unity, Docker or QA framework run."""

import json
from pathlib import Path

import pytest
import yaml

import pcg_qa_loop as loop

CONFIG = Path(__file__).with_name("pcg-catacombs.yaml")


def evidence(steps=1700, exit=True, keys=3, failed=False, candidate_id="c", step_length=0.4):
    return {"candidate_id": candidate_id, "generation_failed": failed, "reached_exit": exit, "steps": steps,
            "exit_keys_collected": keys, "exit_keys_required": 3, "end_reason": "exit" if exit else "timeout",
            "damage_taken": 0.0, "enemy_attacks_started": 0, "catacombs": {"GridWidth": 50},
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


# generation failure -> fixed penalty; timeouts earn keys but no pacing credit; a paced clear scores highest
def test_score_components():
    weights = loop.RewardWeights()
    assert loop.score(evidence(failed=True), weights)[0] == -1.0
    short_keys = {**evidence(exit=False, keys=0, steps=0), "end_reason": "invalid_key_layout"}
    assert loop.score(short_keys, weights)[0] == -1.0
    paced, parts = loop.score(evidence(), weights)
    assert parts == {"clear": 1.0, "time": 1.0, "keys": 1.0}
    assert paced == pytest.approx(2.25)
    assert loop.score(evidence(steps=300), weights)[0] == pytest.approx(1.25)
    timeout, parts = loop.score(evidence(steps=1700, exit=False, keys=2), weights)
    assert parts["time"] == 0.0 and timeout == pytest.approx(0.25 * 2 / 3)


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
    # only the trained actions (grid width, height, room size) vary; the other five stay at today's value
    assert all(len(c["action"]) == loop.ACTION_SIZE and c["action"][3:] == [0.0] * 5 for c in first)
    assert len({tuple(c["action"][:3]) for c in first}) == 4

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
