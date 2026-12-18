import json
from collections import Counter

import numpy as np
import pytest

import demo_benchmark as demo
import demo_train as train


def test_release_design():
    jobs = demo.suites(600000)
    assert len(jobs) == 12 * (4 * 5 + 8)
    coverage = Counter()
    for job in jobs:
        tour = job["level"] == -1
        assert len(job["seeds"]) == (20 if tour else 8)
        for i, seed in enumerate(job["seeds"]):
            level = i // 5 if tour else job["level"]
            coverage[job["reaction"], job["speed"], tour, level] += 1
            assert 600000 <= seed < 600320
    assert len(coverage) == 12 * 2 * 4
    assert set(coverage.values()) == {40}
    assert len({seed for job in jobs for seed in job["seeds"]}) == 320
    with pytest.raises(ValueError):
        demo.suites(999900)


def test_calibration_has_the_right_contract_and_profiles():
    tables = train.initial()
    for i in (2, 3):
        path = train.ROOT / f"demo-settings-{i}.json"
        if path.exists():
            for level, rows in json.loads(path.read_text()).items():
                tables[level].extend(rows)
    jobs = train.calibration(tables)
    unique = {(j["level"], j["reaction"], j["speed"], j["seeds"][0], tuple(j["action"])) for j in jobs}
    assert len(unique) == len(jobs)
    assert all(j["seeds"][0] >= demo.loop.TRAINING_SEED_MIN for j in jobs)
    assert len(jobs) == 36 * sum(map(len, tables.values()))
    assert {level: len(rows[-1]) for level, rows in tables.items()} == train.WIDTH
    with pytest.raises(ValueError):
        train.calibration({"Caves": [[0.] * 9]})


def test_checkpoint_selection_requires_three_consecutive_successes():
    scores = [{"update": u, "milestones": {"next": {"passed": True}},
               "passed": False, "target_difficulty": target,
               "min_profile_target_rate": .5, "pressure_mean": .8}
              for u, target in [(5, 60), (10, 70), (15, 66)]]
    assert train.select(scores) == 10
    assert train.select(scores[1:]) is None
    scores[1]["milestones"]["next"]["passed"] = False
    assert train.select(scores) is None


def test_only_reuse_identical_decisions():
    model = demo.loop.OnnxPolicy(train.ROOT.parent / "final models/pcg_hell_bandit.onnx")
    states = np.zeros((8, 20), dtype=np.float32)
    rows = [{"state": s, "outputs": o} for s, o in zip(states, model.predict(states)[0])]
    assert train.same_trace(model, rows)
    rows[-1]["outputs"][0] += .001
    assert not train.same_trace(model, rows)


def test_release_requires_both_modes_and_matching_hashes():
    def passing():
        return {"sha256": "abc", "levels": 480, "layouts": 40, "settings": 1,
                "passed": True, "checks": {i: True for i in range(13)}}
    alone, tour = passing(), passing()
    assert demo.eligible(alone, tour, "abc")
    assert not demo.eligible(alone, tour, "not-this-checkpoint")
    tour["checks"][3] = False
    assert not demo.eligible(alone, tour, "abc")
    tour["checks"][3] = True
    tour["onnx_mismatches"] = [{"seed": 621219}]
    assert not demo.eligible(alone, tour, "abc")
    tour["onnx_mismatches"] = []
    alone["layouts"] = 1
    assert not demo.eligible(alone, tour, "abc")


def test_prediction_file_retries_a_transient_windows_lock():
    attempts = []

    def read_once():
        attempts.append(True)
        if len(attempts) == 1:
            raise PermissionError("temporary file lock")
        return "ready"

    assert demo.exchange(read_once) == "ready"
    assert len(attempts) == 2


def test_scene_and_model_bundle_agree():
    root = train.ROOT.parent
    scene = (root / "Assets/Scenes/Dec17FinalDemo.unity").read_text(encoding="utf-8")
    setup = (root / "Assets/Editor/PcgTourDemoSetup.cs").read_text(encoding="utf-8")
    for name in [*demo.MODELS.values(), "cathedral_waypoint_mean"]:
        bundled = root / "final models" / (name + ".onnx")
        asset, = (root / "Assets/DemoModels").glob("*/" + bundled.name)
        assert demo.checkpoint(bundled) == demo.checkpoint(asset)
        guid, = [line.split()[1] for line in asset.with_suffix(".onnx.meta").read_text().splitlines()
                 if line.startswith("guid:")]
        assert f"guid: {guid}," in scene
        assert asset.relative_to(root / "Assets/DemoModels").as_posix() in setup


def test_extra_calibration_does_not_repeat_a_seeding_block():
    table = {"Hell": [[0.] * train.WIDTH["Hell"]]}
    original = {j["seeds"][0] for j in train.calibration(table)}
    extra = {j["seeds"][0] for j in train.calibration(table, offset=3)}
    assert len(original) == len(extra) == 3
    assert not original & extra
    assert min(original | extra) >= demo.loop.TRAINING_SEED_MIN
