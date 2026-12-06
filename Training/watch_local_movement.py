"""Watch a saved local-movement checkpoint play QaLocalMovementTraining in the open Unity Editor."""

import argparse
from pathlib import Path
import sys

GAME = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(GAME.parent / 'unity-reinforcement-learning/PythonEnv'))
from stable_baselines3 import PPO
from unity_env import UnityGymEnv

MAX_STEPS = 300  # 30-second episodes at 0.1 seconds/action


def main():
    parser = argparse.ArgumentParser(description='Open QaLocalMovementTraining.unity, press Play, then run this script.')
    parser.add_argument('--model', type=Path, default=GAME / 'SavedModels/qa-local-movement-20261102-225827/final_model.zip')
    parser.add_argument('--episodes', type=int, default=10)
    parser.add_argument('--seed', type=int, default=100000, help='First reset seed; 100000 matches the frozen evaluation set.')
    parser.add_argument('--port', type=int, default=7783)
    arguments = parser.parse_args()

    model = PPO.load(arguments.model, device='cpu')
    environment = UnityGymEnv(port=arguments.port, seed=arguments.seed)
    cleared = 0
    try:
        for episode in range(arguments.episodes):
            observation, _ = environment.reset()
            steps, reward, terminated, truncated = 0, 0.0, False, False
            while not (terminated or truncated):
                action, _ = model.predict(observation, deterministic=True)
                observation, reward, terminated, truncated, _ = environment.step(action)
                steps += 1
            # The bridge reports timeouts as terminated; only completion pays the large final reward.
            outcome = 'cleared' if reward > 1 else 'timeout' if steps >= MAX_STEPS else 'died'
            cleared += outcome == 'cleared'
            print(f'seed {arguments.seed + episode}: {outcome} after {steps * .1:.1f}s', flush=True)
    finally:
        environment.close()
    print(f'{cleared}/{arguments.episodes} cleared')


if __name__ == '__main__':
    main()
