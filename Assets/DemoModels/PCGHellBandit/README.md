# Hell PCG model, contextual bandit

`pcg_hell_bandit.onnx` estimates player skill from the last four rounds and picks the highest-scoring
of [five generator settings](../../../Training/hell-bandit-actions.json). A new session starts with equal
profile probabilities. The model receives neither the profile label nor the level seed.

## Use

Assign the ONNX to the `RlModelRunner` used by `HellPolicyRunner` in Trained mode. Keep the four-round
window. The [20-input, 11-action contract](../PCGHellPrelim/README.md#contract) is unchanged.
The ONNX contains both the estimator and the action table. It uses opset 15.

## Training and evaluation

1. Build the [Hell trial](../PCGHellPrelim/README.md#evaluation-and-training). From `Training/`, run
   `python hell_bandit.py` or pass `--data <path-to-data.jsonl>` to reuse the 4,080 calibration trials.
2. Each setting gets 68 seeds per profile. A timely clear inside the damage band earns two extra points
   and up to 0.5 for kills. The trainer uses recorded outcomes to replay player histories.
3. Updates 5, 10 and 15 must all pass the next milestone. Rank by final-goal pass, on-target count,
   weakest profile and pressure. The selected model plays 480 levels on seeds 894000–894039.
4. To rerun the original 480-case benchmark on seeds 892000–892039, use
   `python pcg_qa_loop.py pcg-hell-prelim.yaml --evaluate ../Assets/DemoModels/PCGHellBandit/pcg_hell_bandit.onnx`.
   Read both milestones with `python pcg_run_summary.py <run folder>`.

## Results

Updates 5, 10 and 15 passed both milestones on validation seeds 883000–883007. Updates 10 and 15
tied on all selection criteria. The earlier checkpoint went to the benchmark.

| On target | Original seeds | Fresh seeds |
|---|---:|---:|
| 0 s | 103/120 | 106/120 |
| 0.3 s | 102/120 | 107/120 |
| 0.6 s | 116/120 | 115/120 |
| 1.0 s | 114/120 | 112/120 |
| All profiles | 435/480 | 440/480 |

All levels cleared. On fresh seeds, 36/60 opening levels and 404/420 later levels met the target.
The policy used two rooms on 337/480 levels. The benchmark measures damage and completion with
simulated players. It does not measure variety or enjoyment.

[Profile results](../../../Training/changelog/hell-benchmark.csv) · [Training history](../../../Training/changelog/pcg.md#hell-difficulty-and-personalization-goals--2026-12-17)
