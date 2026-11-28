"""Continue QA-50 under Navigator 4 for the configured expansive-dungeon episode budget."""

from argparse import ArgumentParser
from datetime import datetime, timezone
import json
from pathlib import Path
import shutil
from subprocess import TimeoutExpired

import numpy as np
import torch
from stable_baselines3 import PPO
from stable_baselines3.common.callbacks import CallbackList, CheckpointCallback, StopTrainingOnMaxEpisodes
from stable_baselines3.common.logger import configure
from stable_baselines3.common.monitor import Monitor
from stable_baselines3.common.vec_env import DummyVecEnv

from evaluate_navigator4_expansive import audit_layout
from evaluate_navigator3_room_scale import retain
from evaluate_two_room_navigation import summary
from run_local_movement import GAME, checkpoint_hash, load_config, save, save_checkpoint_manifest
from run_waypoint_chain import finish, ready, records
from train_mixed_room_exit import launch
from train_two_room_navigation import LineageCallback, TwoRoomTrainingEnvironment
from unity_env import UnityGymEnv

MODEL_ROOT = GAME / "SavedModels/qa/local-waypoint-v1"
REFERENCE = MODEL_ROOT / "diagnostics/qa85-navigator4-20261118-180435-expansive"


def summarize(rows):
    by_rooms = {}
    for count in range(2, 7):
        group = [row for row in rows if row["room_count"] == count]
        by_rooms[str(count)] = dict(episodes=len(group), exits=sum(row["completed"] for row in group),
                                   discoveries=sum(row["exit_discovered"] for row in group))
    return dict(summary(rows), discoveries=sum(row["exit_discovered"] for row in rows), by_rooms=by_rooms)


class ExpansiveEnvironment(TwoRoomTrainingEnvironment):
    def __init__(self, directory, count, seed, limits):
        super().__init__(directory, count, seed)
        self.limits = limits
        self.episode_offset = 0

    def reset(self, *, seed=None, options=None):
        # Return the final observation without issuing another Unity reset at the exact budget.
        if len(self.records) == self.count:
            return self.terminal.copy(), {}
        self.active_seed = self.first_seed + len(self.records)
        self.action_limit = self.limits[self.active_seed % len(self.limits)]
        observation, info = UnityGymEnv.reset(self, seed=self.active_seed, options=options)
        assert observation.shape == (134,) and observation[0] == observation[1] == 0
        self.steps, self.total_reward = 0, 0.0
        return observation, info

    def step(self, action):
        observation, reward, terminal, truncated, info = UnityGymEnv.step(self, action)
        self.steps += 1
        self.total_reward += reward
        assert self.steps <= self.action_limit and np.all(np.isfinite(observation))
        assert np.all(np.abs(observation) <= 1.00001)
        if terminal or truncated:
            with (self.directory / "episodes.jsonl").open("rb") as stream:
                stream.seek(self.episode_offset)
                row = json.loads(stream.readline())
                self.episode_offset = stream.tell()
            assert row["seed"] == self.active_seed and row["steps"] == self.steps
            assert row["room_count"] == 2 + self.active_seed % 5 and row["max_actions"] == self.action_limit
            assert row["navigator4"] and row["mixed_rooms"] and row["training_rewards"]
            assert row["completed"] or self.steps == self.action_limit
            assert 0 <= row["positive_waypoint_reward"] <= 5.00001
            expected = row["positive_waypoint_reward"] - 0.001 * self.steps + 50 * row["completed"]
            assert abs(expected - self.total_reward) < 0.001
            assert abs(row["total_reward"] - self.total_reward) < 0.002
            self.records.append(row)
            self.terminal = observation
            if len(self.records) <= 5 or len(self.records) % 10 == 0 or len(self.records) == self.count:
                progress = dict(status="training", target=self.count, last_seed=self.active_seed,
                                last_episode_action_limit=self.action_limit, **summarize(self.records))
                save(self.directory.parent / "progress.json", progress)
                print(json.dumps(progress), flush=True)
        return observation, reward, terminal, truncated, info


# resume QA-50 -> generate 2–6-room layouts -> update PPO with Navigator 4 guidance -> stop at exact episode budget
def run(config_path):
    config = load_config(config_path)
    assert config["room_count_range"] == [2, 6]
    assert config["episode_seconds"] == [120, 165, 210, 255, 300]
    limits = [seconds * 10 for seconds in config["episode_seconds"]]
    seed, count = config["seed"], config["max_episodes"]
    seeds = range(seed, seed + count)
    assert count > 0
    maximum_steps = sum(limits[episode_seed % 5] for episode_seed in seeds)
    assert maximum_steps == config["total_timesteps"] and config["port"] == 7784
    parent = (config_path.parent / config["resume_from"]).resolve()
    prior = json.loads((REFERENCE / "campaign.json").read_text(encoding="utf-8"))
    assert prior["status"] == "complete" and not set(seeds).intersection(prior["seeds"])
    assert checkpoint_hash(parent) == config["resume_sha256"] == prior["checkpoint_sha256"]
    changed = {"Assets/Editor/QaTwoRoomNavigationSession.cs", "Training/train_mixed_room_exit.py"}
    source_names = set(prior["source_sha256"]) | changed
    source_names.add(Path(__file__).resolve().relative_to(GAME).as_posix())
    hashes = {name: checkpoint_hash(GAME / name) for name in sorted(source_names)}
    assert all(hashes[name] == sha for name, sha in prior["source_sha256"].items() if name not in changed)
    torch.set_num_threads(1)
    model = PPO.load(parent, device=config["device"], seed=seed)
    assert model.observation_contract == config["observation_contract"] == "local-waypoint-v1"
    assert model.learning_rate == config["parent_learning_rate"]
    assert (model.gamma, model.ent_coef, model.n_steps, model.batch_size) == (
        config["gamma"], config["ent_coef"], config["n_steps"], config["ppo"]["batch_size"])
    rate = config["learning_rate"]
    assert 0 < rate < model.learning_rate
    model.learning_rate = rate
    model.lr_schedule = lambda _: rate
    for group in model.policy.optimizer.param_groups:
        group["lr"] = rate
    initial_steps, initial_updates = model.num_timesteps, model._n_updates
    assert (initial_steps, initial_updates) == (prior["model_steps"], prior["optimizer_epochs"])
    prior_episodes = config["parent_lineage_episodes"]
    assert prior_episodes == prior["lineage_training_episodes"]

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S") + "-train"
    runtime = (config_path.parent / config["output_dir"] / stamp).resolve()
    archive = MODEL_ROOT / f"qa-expansive-exit-{stamp}"
    runtime.mkdir(parents=True)
    archive.mkdir()
    shutil.copy2(config_path, archive / "training-config.yaml")
    for name in hashes:
        target = archive / "source" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(GAME / name, target)
    settings = {path: path.read_bytes() for path in (GAME / "ProjectSettings").iterdir() if path.is_file()}
    backup = runtime / "original-settings"
    backup.mkdir()
    for path, value in settings.items():
        (backup / path.name).write_bytes(value)
    manifest = dict(status="starting", qa_id=config["qa_id"], parent_checkpoint=str(parent),
                    parent_sha256=config["resume_sha256"], parent_model_steps=initial_steps,
                    parent_optimizer_epochs=initial_updates, parent_lineage_episodes=prior_episodes,
                    learning_rate=rate, training_episodes=count, training_seed_range=[seed, seed + count - 1],
                    navigator="Navigator 4", geometry_source=REFERENCE.name, actions_by_room_count=dict(zip(range(2, 7), limits)),
                    maximum_actions=maximum_steps, source_sha256=hashes, runtime=str(runtime),
                    checkpoint_frequency=config["checkpoint_freq"], editor_shutdown_timeout=False)
    save(archive / "run.json", manifest)
    print(f"Runtime directory: {runtime}\nRetained directory: {archive}", flush=True)

    process = environment = vector = None
    output = runtime / "training"
    try:
        process = launch(output, True, navigator4=True, expansive_rooms=True,
                         max_actions=max(limits), room_action_limits=limits)
        ready(output, process)
        environment = ExpansiveEnvironment(output, count, seed, limits)
        vector = DummyVecEnv([lambda: Monitor(environment)])
        model.set_env(vector)
        model.set_logger(configure(str(output), ["csv"]))
        model.training_task = "expansive-2to6-room-navigator4"
        manifest["status"] = "training"
        save(archive / "run.json", manifest)
        model.learn(maximum_steps, reset_num_timesteps=False, callback=CallbackList([
            LineageCallback(environment, prior_episodes),
            CheckpointCallback(config["checkpoint_freq"], str(archive / "checkpoints")),
            StopTrainingOnMaxEpisodes(count),
        ]))
        rows = environment.records
        actions = sum(row["steps"] for row in rows)
        assert [row["seed"] for row in rows] == list(seeds)
        assert model.num_timesteps - initial_steps == actions and model._n_updates > initial_updates
        assert model.completed_lineage_episodes == prior_episodes + count
        assert all(group["lr"] == rate for group in model.policy.optimizer.param_groups)
        checkpoint = archive / "final_model.zip"
        model.save(checkpoint)
        verified = PPO.load(checkpoint, device="cpu")
        assert (verified.num_timesteps, verified._n_updates, verified.completed_lineage_episodes) == (
            model.num_timesteps, model._n_updates, prior_episodes + count)
        assert verified.learning_rate == rate
        assert all(group["lr"] == rate for group in verified.policy.optimizer.param_groups)
        save_checkpoint_manifest(archive, "local-waypoint-v1")
        vector.close()
        vector = environment = None
        try:
            finish(output, process)
        except TimeoutExpired:
            if not (output / "unity-finished.txt").is_file():
                raise
            manifest["editor_shutdown_timeout"] = True
            process.terminate()
            process.wait(timeout=30)
        process = None

        layouts = records(output / "layouts.jsonl")
        assert [layout["seed"] for layout in layouts] == list(seeds)
        for layout in layouts:
            audit_layout(layout)
        assert checkpoint_hash(parent) == config["resume_sha256"]
        assert all(checkpoint_hash(GAME / name) == checkpoint_hash(archive / "source" / name) == digest
                   for name, digest in hashes.items())
        retain(output, archive / "training")
        result = dict(status="complete", training_episodes=count, training_actions=actions,
                      final_model_steps=model.num_timesteps, final_optimizer_epochs=model._n_updates,
                      final_lineage_episodes=prior_episodes + count, final_sha256=checkpoint_hash(checkpoint),
                      learning_rate=rate, discarded_partial_rollout_transitions=(actions - 1) % model.n_steps + 1,
                      **summarize(rows))
        save(archive / "completion.json", result)
        save(runtime / "progress.json", result)
        manifest["status"] = "complete"
        print(f"Completed run: {archive}", flush=True)
    except BaseException as error:
        manifest.update(status="failed", error=repr(error))
        raise
    finally:
        if vector is not None:
            vector.close()
        elif environment is not None:
            environment.close()
        if process is not None and process.poll() is None:
            process.terminate()
            process.wait(timeout=30)
        for path, value in settings.items():
            if path.read_bytes() != value:
                path.write_bytes(value)
        manifest["settings_restored"] = all(path.read_bytes() == value for path, value in settings.items())
        save(archive / "run.json", manifest)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, required=True)
    run(parser.parse_args().config.resolve())
