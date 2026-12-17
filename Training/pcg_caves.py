"""Train PPO on Caves with the frozen Unity gameplay agent, then compare ONNX and defaults."""
import argparse
import hashlib
import itertools
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

import gymnasium as gym
import numpy as np
import onnxruntime as ort
from stable_baselines3 import PPO
import torch

GAME = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(GAME.parent / "unity-reinforcement-learning" / "PythonEnv"))
from export_onnx import export_onnx

PROFILES = np.array(list(itertools.product((-1, 0, 1), repeat=2)), dtype=np.float32)
BATCH = 18
HOLDOUT = 36
LIMIT = 7200


def score(row, profile):
    if not row["clear"]:
        return {"reward": {"invalid_layout": -1, "death": -0.5, "fell": -0.5}.get(row["reason"], 0)}
    navigation, combat = (float(x) for x in profile)
    # Aim for 0/24/48 lava tiles and 0/4/8 defeated enemies. Hard routes need a crossing.
    lava = max(0, 1 - abs(row["lava_tiles"] - 24 * (1 + navigation)) / 48)
    bridge = float(row["cave"]["RequireBridge"] == (navigation > 0.5))
    kills = max(0, 1 - abs(row["kills"] - 4 * (1 + combat)) / 8)
    # A dense map should not win on kills if most encounters can only be survived at critical health.
    safety = min(1, max(0, (10 - row["damage_taken"]) / 4))
    pace = min(1, (LIMIT - row["steps"]) / 1800)
    fit = (0.7 * lava + 0.3 * bridge + kills) / 2
    return dict(reward=1 + 2 * fit * safety * pace, fit=fit, lava=lava, bridge=bridge, kills=kills)


class Caves(gym.Env):
    observation_space = gym.spaces.Box(-1, 1, (2,), np.float32)
    action_space = gym.spaces.Box(-1, 1, (3,), np.float32)

    def __init__(self, output, unity):
        self.output = output
        self.unity = unity
        self.index = 0
        self.records = []

    def reset(self, *, seed=None, options=None):
        super().reset(seed=seed)
        if self.index % len(PROFILES) == 0:
            self.order = self.np_random.permutation(PROFILES)
        self.profile = self.order[self.index % len(PROFILES)]
        return self.profile, {}

    def step(self, action):
        outcome = self.play("train", 951000 + self.index, self.profile, action)
        return self.profile, outcome["reward"], True, False, {}

    def play(self, phase, seed, profile, action):
        request = dict(phase=phase, seed=seed, profile=profile.tolist(), actions=action.tolist())
        path = self.output / f"{self.index}.json"
        path.with_suffix(".tmp").write_text(json.dumps(request))
        path.with_suffix(".tmp").replace(path)
        deadline = time.monotonic() + 240
        while not path.with_suffix(".done").exists():
            if self.unity.poll() is not None or time.monotonic() > deadline:
                raise RuntimeError(f"Unity stopped responding on case {self.index}, see {self.output / 'unity.log'}")
            time.sleep(0.025)
        with (self.output / "episodes.jsonl").open(encoding="utf-8-sig") as stream:
            row = json.loads(stream.readlines()[-1])
        if row["seed"] != seed or row["level"] != "Caves":
            raise RuntimeError("QA episode does not match the submitted layout")
        outcome = score(row, profile)
        result = dict(**request, **outcome, clear=row["clear"], reason=row["reason"], steps=row["steps"],
                      damage=row["damage_taken"], defeated=row["kills"], lava_tiles=row["lava_tiles"],
                      enemies=row["enemies"], settings=row["cave"])
        self.records.append(result)
        with (self.output / "scores.jsonl").open("a") as stream:
            print(json.dumps(result), file=stream)
        self.index += 1
        return result


def summarize(rows):
    return dict(episodes=len(rows), clears=sum(r["clear"] for r in rows),
                mean_reward=float(np.mean([r["reward"] for r in rows])),
                mean_fit=float(np.mean([r.get("fit", 0) for r in rows])))


def train(output, env, updates):
    model = PPO("MlpPolicy", env, n_steps=BATCH, batch_size=BATCH, gamma=0, learning_rate=0.004,
                n_epochs=8, policy_kwargs=dict(net_arch=[32, 32], log_std_init=-0.7), seed=495, device="cpu")
    for update in range(1, updates + 1):
        model.learn(BATCH, reset_num_timesteps=False)
        model.save(output / f"update-{update:03d}.zip")
        print(update, summarize(env.records[-BATCH:]), flush=True)

    return output / f"update-{updates:03d}.zip"


def evaluate(output, env, checkpoint, first_seed):
    model = PPO.load(checkpoint, device="cpu")
    onnx = output / "pcg_caves.onnx"
    export_onnx(checkpoint, onnx)
    session = ort.InferenceSession(str(onnx), providers=["CPUExecutionProvider"])
    actions = np.stack([session.run(None, {"obs": p[None]})[0][0] for p in PROFILES])
    error = float(np.max(np.abs(actions - model.predict(PROFILES, deterministic=True)[0])))
    if not np.isfinite(error) or error > 1e-5:
        raise ValueError(f"ONNX mismatch {error}")
    # Pair the exported policy with unmodified settings on identical seeds and room counts.
    for i in range(HOLDOUT):
        idx = i % len(PROFILES)
        for phase, action in [("default", np.zeros(3)), ("onnx", actions[idx])]:
            env.play(phase, first_seed + i, PROFILES[idx], action)
    report = {phase: summarize([r for r in env.records if r["phase"] == phase])
              for phase in ("default", "onnx")}
    training = [r for r in env.records if r["phase"] == "train"]
    if training:
        report["train"] = summarize(training)
    report.update(first_seed=first_seed, checkpoint=checkpoint.name, training_episodes=model.num_timesteps,
                  checkpoint_sha256=hashlib.sha256(checkpoint.read_bytes()).hexdigest())
    report.update(max_action_error=error, sha256=hashlib.sha256(onnx.read_bytes()).hexdigest(),
                  profiles=[dict(profile=p.tolist(), actions=a.tolist()) for p, a in zip(PROFILES, actions)])
    (output / "evaluation.json").write_text(json.dumps(report, indent=2) + "\n")
    print(report, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", default=os.environ.get("QA_UNITY_EDITOR",
                        "C:/Program Files/Unity/Hub/Editor/6000.3.2f1/Editor/Unity.exe"))
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--updates", type=int, default=14)
    mode.add_argument("--evaluate", type=Path, help="Export and score an existing PPO checkpoint without learning")
    parser.add_argument("--holdout-seed", type=int, default=961000)
    args = parser.parse_args()
    if args.updates < 1 or (args.evaluate and not args.evaluate.is_file()):
        parser.error("Choose a positive update count or a saved PPO checkpoint.")
    updates = 0 if args.evaluate else args.updates
    if args.holdout_seed < 951000 + BATCH * updates and args.holdout_seed + HOLDOUT > 951000:
        parser.error("Holdout seeds overlap training seeds.")
    output = GAME / "Logs" / "pcg-caves" / time.strftime("%Y%m%d-%H%M%S")
    output.mkdir(parents=True)
    print(output, flush=True)
    shutil.copy(__file__, output)
    count = BATCH * updates + 2 * HOLDOUT
    process = subprocess.Popen([args.unity, "-batchmode", "-nographics", "-projectPath", str(GAME),
                                "-executeMethod", "QaGameplayEvaluation.Run", "-logFile", str(output / "unity.log"),
                                "-qaLevel", "Caves", "-qaEpisodes", str(count), "-qaActionLimit", str(LIMIT),
                                "-qaOutput", str(output), "-caveTraining", "1"], cwd=GAME,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    try:
        torch.set_num_threads(1)
        env = Caves(output, process)
        checkpoint = args.evaluate or train(output, env, updates)
        evaluate(output, env, checkpoint, args.holdout_seed)
        if process.wait(timeout=90):
            raise RuntimeError("Unity exited with an error")
    finally:
        if process.poll() is None:
            process.terminate()


if __name__ == "__main__":
    main()
