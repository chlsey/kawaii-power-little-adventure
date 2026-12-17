# Hell PCG model, preliminary

`pcg_hell_prelim.onnx` picks Hell generation settings from a 20-number summary of the player's last few rounds.
It was trained with PPO against simulated players (the full-game QA agent with slowed reactions and movement) on
2026-12-16, run `1216-172859`, update 40 of 40, with `Training/pcg-hell-prelim.yaml`. Training notes:
`docs/pcg-train-log.md` in the rein-powered-QA-framework repo, sections "Hell retrain with recentred monsters per
wave" and "Hell floor check for the slowest players"; summary in `Training/changelog/pcg.md`.

**Held-out benchmark:** 478/480 clears, 199/480 on target (41.5%). The model missed the difficulty
and pressure goals. [Results](../../../Training/changelog/pcg.md#hell-difficulty-benchmark--2026-12-17)

## Use

`HellPolicyRunner` (Trained mode) with an `RlModelRunner` holding this model. Record each finished round with
`Record`, then call `Decide(seed)` for the next level's `PcgGenerationParameters`. This needs the code on
`hell-pcg-training` (game commit `33f5944` or later); `main` has no `HellPolicyMapping`.

## Contract

- **Input:** float32 `obs`, shape `[1, 20]`, from `CatacombsPlayerState.Observe()`. The features are the same 20 as
  the Catacombs model (see `Assets/DemoModels/PCGCatacombsPhase1/README.md` on `main`); they describe the player,
  not the level. A new player is all zeros except history, which is -1.
- **Output:** float32 `actions`, shape `[1, 11]`, clipped to `[-1, 1]`, decoded by `HellPolicyMapping`, in order:

  | # | Action | Decoding (action a) |
  |---|---|---|
  | 1 | Rooms to clear | 4 + 4a³, 2-8: stays at 4 unless \|a\| > 0.5 |
  | 2 | Waves per room | 1 + 3·max(a, 0), 1-4 |
  | 3 | Monsters per wave | round(2 + 3a), 1-5; exactly 0 keeps the settings' random 1-3 |
  | 4-6 | Imp / Brute / Caster weight | 1 + a each |
  | 7 | Boss (Warden) rooms | 1 + 2·max(a, 0), 1-3 |
  | 8 | Enemy windup | ×(1 + 0.4a) |
  | 9 | Enemy health | ×(1 + 0.5a) |
  | 10 | Cover crates per room | 4 + 2a, 0-6 |
  | 11 | Room size | ×(1 + 0.2a) |

- **Format:** ONNX opset 15. SHA-256: `39BF9E97694236054D831CB68A51FAAE26C131437ED3E25B08E829513AFD5837`.
  - The output matches the checkpoint's deterministic action to within 1.8e-7 on 30 test states
    (`Training/pcg_onnx_check.py`, ONNX reference evaluator, not checked in Unity).
  - A new player gets 4 rooms, 1 wave of 2 monsters, 1 Warden, a few more Casters, windup ×1.12, health ×0.95,
    4 crates.
- **Other files:** `final_model.zip` is the SB3 checkpoint. `training-config.yaml` is the run's config (its relative
  paths resolve from `Training/`).

## What it learned

Last 5 updates, decoded from each profile's mean action:

| Reaction | Monsters per wave | Enemy health | Kills per level |
|---|---|---|---|
| 0 s | 4 | ×0.84-0.85 | 19-33 |
| 0.3-0.6 s | 3-4 | ×0.81-0.89 | 12-32 |
| 1.0 s | 2 | ×0.86-0.90 | 9-12 |

- Windup is longer for everyone (×1.23-1.32). Rooms, waves and boss rooms stay at their defaults for every profile.
- Training clear rate 0.93, deaths 0.07. On the fixed floor-check seeds, the 1.0 s profiles' mean actions
  cleared 24/24, against 21/24 for default Hell (`Training/hell_floor_check.py --run <run folder>`).
- Fast players exceeded this model's 24-kill cap. The live training config now rewards up to 60 kills at the same rate.

## Evaluation and training

The primary goal is **80% of all attempts on target**. Each must generate, clear within 3,400 steps and
finish inside the profile's damage band. Passing also requires at least 95% clears per profile, mean
pressure ≥0.85, 100% generation and at most 1% timeouts.

1. Check out `hell-pcg-training` with the rein-powered-QA-framework and unity-reinforcement-learning repos next
   to this one (the config's relative paths expect that layout), and the Python environment used for
   `Training/pcg_qa_loop.py`.
2. In the framework on `pcg-phase2-training`, build the trial image with
   `examples/dungeon-navigation/fixtures/catacombs/build.ps1 -Level Hell
   -Image qa-hell:prelim` (pinned to game `33f5944`).
3. From `Training/`, evaluate the frozen checkpoint with
   `python pcg_qa_loop.py pcg-hell-prelim.yaml --evaluate ../Assets/DemoModels/PCGHellPrelim/final_model.zip`.
   Each profile plays five independent eight-round sessions on seeds 892000–892039. The policy picks the
   mean action after each history update.
4. To continue training, replace `--evaluate` with `--resume`. Every five updates the loop checks seeds
   881000–881007. The last update runs the full 480-level benchmark. Each check saves `episodes.jsonl`
   and `summary.json` under `v0005/`, `v0010/`, etc. or `final/` in the run folder.
5. Summarise a run with `Training/pcg_run_summary.py <run folder>` and check its export with
   `Training/pcg_onnx_check.py <checkpoint> <onnx>`.
