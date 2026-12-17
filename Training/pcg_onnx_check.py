"""Check that an exported PCG ONNX model matches its SB3 checkpoint's deterministic action.

    python pcg_onnx_check.py <checkpoint.zip> <model.onnx>

Compares 30 random player states (and a new player: all zeros, history -1) with the ONNX reference evaluator,
prints the largest difference and the new player's action, and exits non-zero when they differ by more than 1e-5."""
import sys

import numpy as np
import onnx
from onnx.reference import ReferenceEvaluator
from stable_baselines3 import PPO

model = PPO.load(sys.argv[1], device="cpu")
session = ReferenceEvaluator(onnx.load(sys.argv[2]))
size = model.observation_space.shape[0]
rng = np.random.default_rng(0)
obs = np.clip(rng.uniform(-1.2, 1.2, (30, size)), -1, 1).astype(np.float32)
obs[0] = 0
obs[0, size - 1] = -1  # a new player: no rounds of history
worst = 0.0
for o in obs:
    expected, _ = model.predict(o, deterministic=True)
    actual = session.run(None, {"obs": o[None]})[0][0]
    worst = max(worst, float(np.abs(np.clip(expected, -1, 1) - actual).max()))
print("largest difference", worst)
print("new player action", np.round(session.run(None, {"obs": obs[:1]})[0][0], 3))
sys.exit(0 if worst < 1e-5 else 1)
