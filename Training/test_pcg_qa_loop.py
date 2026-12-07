"""Tests for pcg_qa_loop.py that need no Unity, Docker or QA framework run."""

import json
from pathlib import Path

import pytest
import yaml

import pcg_qa_loop as loop

CONFIG = Path(__file__).with_name("pcg-catacombs.yaml")


def evidence(steps=1700, exit=True, keys=3, failed=False, candidate_id="c"):
    return {"candidate_id": candidate_id, "generation_failed": failed, "reached_exit": exit, "steps": steps,
            "exit_keys_collected": keys, "exit_keys_required": 3, "end_reason": "exit" if exit else "timeout",
            "damage_taken": 0.0, "catacombs": {"GridWidth": 50}}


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


# two PPO updates against a fake QA run that rewards bigger grids -> logs, checkpoints and ONNX export
def test_training_loop_with_fake_suite(tmp_path):
    config = yaml.safe_load(CONFIG.read_text(encoding="utf-8"))
    config.update(run_root=str(tmp_path / "runs"), candidates_per_update=16, seed=1,
                  rl_package=str(CONFIG.parents[2] / "unity-reinforcement-learning"))
    config["ppo"]["batch_size"] = 8
    played = []

    def play(candidates, update):
        played.append(candidates)
        return [evidence(steps=int(1700 + 600 * c["action"][0]), candidate_id=c["id"]) for c in candidates]

    root = loop.train(config, CONFIG.parent, updates=2, resume=None, play=play)

    assert len(played) == 2 and all(len(batch) == 16 for batch in played)
    assert len({c["seed"] for batch in played for c in batch}) == 32
    assert all(-1.0 <= value <= 1.0 for batch in played for c in batch for value in c["action"])
    updates = [json.loads(line) for line in (root / "updates.jsonl").read_text(encoding="utf-8").splitlines()]
    assert [u["update"] for u in updates] == [1, 2]
    assert len((root / "candidates.jsonl").read_text(encoding="utf-8").splitlines()) == 32
    assert (root / "checkpoints" / "update-0002.zip").is_file()
    assert (root / "pcg-catacombs.onnx").stat().st_size > 0
