"""Fit a contextual bandit from balanced QA trials, then export its deterministic policy.

Every setting is played on the same training seeds by every profile. A classifier estimates
the profile from prior gameplay only. The policy picks the setting with the highest expected
reward across that distribution. Neither the seed nor the simulated profile is a model input.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import random
import time

import numpy as np
import torch
from torch import nn
import yaml

import pcg_qa_loop as loop
import player_state as ps


class Policy(nn.Module):
    def __init__(self, actions, rewards):
        super().__init__()
        self.skills = nn.Sequential(nn.Linear(ps.STATE_SIZE, 64), nn.ReLU(), nn.Linear(64, 64),
                                    nn.ReLU(), nn.Linear(64, len(rewards)))
        self.register_buffer("actions", torch.tensor(actions, dtype=torch.float32))
        self.register_buffer("values", torch.tensor(rewards, dtype=torch.float32))

    def forward(self, states):
        # With no history, all profiles are equally likely.
        history = torch.clamp((states[:, -1:] + 1) * 2, 0, 1)
        scores = (self.skills(states) * history).softmax(dim=1) @ self.values
        return self.actions.index_select(0, scores.argmax(dim=1))

    def export(self, path):
        torch.onnx.export(self.eval(), torch.zeros(1, ps.STATE_SIZE), str(path),
                          input_names=["obs"], output_names=["actions"], opset_version=15, dynamo=False)


def utility(record, weights):
    """Only on-target clears get the two-point bonus and up to half a point for kills."""
    if loop.generation_failed(record):
        return -3.0
    if not record["reached_exit"]:
        return -2.0 if record["end_reason"] == "death" else -1.0
    _, parts = loop.score(record, weights)
    return 1.0 + parts["pressure"] + parts["target_difficulty"] * (2.0 + 0.5 * parts["kills"])


def fit(actions, samples, config, updates, seed, prefixes=None, tie_step=0.0):
    """Replay independent sessions. Each label teaches the network to interpret history."""
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    players = ps.population({**config["players"], "copies": 1})
    index = {p.id: i for i, p in enumerate(players)}
    arms = {tuple(action): i for i, action in enumerate(actions)}
    outcomes = defaultdict(list)
    scores = defaultdict(list)
    seeds = defaultdict(set)
    weights = loop.RewardWeights(**config["reward"])
    for sample in samples:
        record = sample["e"]
        key = index[record["player_id"]], arms[tuple(sample["action"])]
        if record["player_id"] != sample["player"]["id"] or record["seed"] != sample["seed"] or not np.allclose(
                record["candidate_action"], sample["action"], atol=1e-6, rtol=0):
            raise ValueError("QA evidence does not match the requested profile, seed or action")
        seed_id = record["seed"]
        if seed_id < loop.TRAINING_SEED_MIN or seed_id in seeds[key]:
            raise ValueError("Expected unique training seeds per profile and action")
        seeds[key].add(seed_id)
        outcomes[key].append(sample["round"] if "round" in sample else ps.measure(record))
        scores[key].append(utility(record, weights))
    if not seeds[0, 0] or any(seeds[i, j] != seeds[0, 0]
                              for i in range(len(players)) for j in range(len(actions))):
        raise ValueError("Incomplete calibration grid")
    values = np.array([[np.mean(scores[i, j]) for j in range(len(actions))] for i in range(len(players))])
    # Equal rewards can round in opposite directions in Unity and ONNX Runtime.
    # A tiny fixed preference for earlier rows is part of the exported lookup table.
    values -= np.arange(len(actions)) * tie_step
    model = Policy(actions, values)
    optimizer = torch.optim.Adam(model.skills.parameters(), lr=0.003)
    # Mix exploratory and policy-selected histories so the estimator also sees its own decisions.
    labels = np.repeat(np.arange(len(players)), 24)
    observations = []
    targets = []
    for update in range(1, updates + 1):
        histories = [[] for _ in labels]
        if prefixes:
            # Half the sessions start with four real rounds from the previous level.
            for j in range(0, len(labels), 2):
                player = players[labels[j]]
                rounds = prefixes[player.id]
                histories[j] = [rounds[k] for k in rng.choice(len(rounds), player.window, replace=False)]
        for step in range(config["evaluation"]["rounds"]):
            if step or prefixes:
                states = torch.from_numpy(np.stack([ps.summarize(h, players[0].window) for h in histories]))
                # Empty history carries no skill information.
                known = states[:, -1] > -1 if prefixes else slice(None)
                observations.append(states[known])
                targets.append(torch.from_numpy(labels).long()[known])
                with torch.no_grad():
                    selected = (model.skills(states).softmax(1) @ model.values).argmax(1).numpy()
                    if prefixes:
                        selected[~known.numpy()] = values.mean(axis=0).argmax()
            else:
                selected = np.full(len(labels), values.mean(axis=0).argmax())
            explore = rng.random(len(labels)) < max(0.12, 0.8 / update)
            selected[explore] = rng.integers(len(actions), size=explore.sum())
            for h, i, j in zip(histories, labels, selected):
                trials = outcomes[i, j]
                outcome = trials[rng.integers(len(trials))]
                if outcome is not None:
                    h.append(outcome)
        x, y = torch.cat(observations), torch.cat(targets)
        model.train()
        for _ in range(8):
            for ids in torch.randperm(len(x)).split(256):
                loss = nn.functional.cross_entropy(model.skills(x[ids]), y[ids])
                optimizer.zero_grad()
                loss.backward()
                optimizer.step()
        model.eval()
        yield update, model


def calibrate(config, actions, out):
    """One balanced QA dataset. Keep the training seeds outside both evaluation ranges."""
    players = ps.population({**config["players"], "copies": 1})
    if config["level"] == "caves":
        seeds = range(20_701_000, 20_701_012)
    else:
        seeds = [*range(20_400_000, 20_400_020), *range(20_500_000, 20_500_048)]
    candidates = [
        {"id": f"a{i}-p{j}-s{k}", "action": a, "player": p.profile(), "seed": seed}
        for i, a in enumerate(actions) for j, p in enumerate(players) for k, seed in enumerate(seeds)
    ]
    random.Random(42).shuffle(candidates)
    runner = loop.SuiteRunner(config, out / "calibration", loop.HERE)
    with (out / "data.jsonl").open("w", encoding="utf-8") as stream:
        for i in range(0, len(candidates), 96):
            batch = candidates[i:i + 96]
            for c, e in zip(batch, runner.play(batch, i // 96 + 1), strict=True):
                stream.write(json.dumps({**c, "e": e}) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--level", choices=("hell", "caves"), default="hell")
    parser.add_argument("--data", type=Path, help="reuse a recorded calibration data.jsonl")
    args = parser.parse_args()
    torch.set_num_threads(2)
    name = "pcg-caves-history.yaml" if args.level == "caves" else "pcg-hell-prelim.yaml"
    config = yaml.safe_load((loop.HERE / name).read_text(encoding="utf-8"))
    if args.level == "hell":
        config["evaluation"].update(validation_seed=883000, final_seed=894000)
    loop.check_evaluation(config)
    loop.check_action_size(loop.level_of(config))
    if args.level == "caves":
        actions = json.loads((loop.HERE / "demo-settings.json").read_text())["Caves"]
    else:
        actions = json.loads((loop.HERE / "hell-bandit-actions.json").read_text())
    out = (loop.HERE / config["run_root"]).resolve() / time.strftime(f"b{args.level[0]}-%m%d-%H%M%S")
    out.mkdir(parents=True)
    print("Run folder", out, flush=True)
    (out / "config.yaml").write_text(yaml.safe_dump(config, sort_keys=False), encoding="utf-8")
    if args.data is None:
        calibrate(config, actions, out)
    data = args.data or out / "data.jsonl"
    samples = [json.loads(line) for line in data.read_text(encoding="utf-8").splitlines()]
    train(config, actions, samples, out)


def train(config, actions, samples, out, play=None):
    settings = config["evaluation"]
    level = loop.level_of(config)
    if any(len(a) != level.action_size or not np.isfinite(a).all() or np.max(np.abs(a)) > 1 for a in actions):
        raise ValueError(f"Invalid {level.name} action table")
    (out / "actions.json").write_text(json.dumps(actions, indent=2) + "\n", encoding="utf-8")
    results = []
    for update, model in fit(actions, samples, config, updates=15, seed=42):
        if update % settings["every_updates"]:
            continue
        path = out / f"model-{update}.onnx"
        model.export(path)
        results.append(loop.evaluate(loop.OnnxPolicy(path), path, config, loop.HERE, out, update, final=False, play=play))

    if len(results) < 3 or not all(s["milestones"]["next"]["passed"] for s in results[-3:]):
        print("Three consecutive validation passes required before benchmarking.")
        return
    best = max(results[-3:], key=lambda s: (s["passed"], s["target_difficulty"],
                                           s["min_profile_target_rate"], s["pressure_mean"]))
    path = out / best["checkpoint"]
    loop.evaluate(loop.OnnxPolicy(path), path, config, loop.HERE, out, best["update"], final=True, play=play)


if __name__ == "__main__":
    main()
