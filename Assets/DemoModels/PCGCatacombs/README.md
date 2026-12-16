# Catacombs player-tailored PCG model (legacy)

This directory contains the **December 10 legacy export**: four inputs and five outputs.
The [latest Catacombs PCG export](../PCGCatacombsPhase1/README.md) is the December 12 Phase 1 ONNX,
which the [player-conditioned demo](../../Scenes/PlayerConditionedDemo.README.md) uses.

The legacy model matches the four-input, five-output runtime on `main` at commit `5004487`.
The demo branch includes the newer 20-input, seven-output runtime, so swapping this legacy ONNX into
that runner will fail. Keep each model paired with its matching player-state encoder and action mapping.
This directory retains the original checkpoint, config and results for reference.

`pcg_catacombs.onnx` picks Catacombs generation settings from a summary of the player's last few rounds. It was
trained with PPO against simulated players (the QA agent with slowed reactions and movement) on 2026-12-10, run
`1210-025706`, update 40 of 40. Training notes: `docs/pcg-train-log.md` in the rein-powered-QA-framework repo,
section "Challenge-reward run".

## Contract

- Input: float32 `obs`, shape `[1, 4]`, from `CatacombsPlayerState.Observe()` in the legacy runtime. All values are in `[-1, 1]`:
  1. move rate: the median, over recent rounds, of distance per step as a fraction of full speed;
  2. hit rate: total damage taken / total enemy attacks started;
  3. clear rate: the share of rounds that reached the exit;
  4. history: rounds available / 4.

  A feature with no data is 0, so a new player is `[0, 0, 0, -1]`.
- Output: float32 `actions`, shape `[1, 5]`, clipped to `[-1, 1]`, in this order: grid width, grid height, max
  room size, exit key count, enemy count. `CatacombsPolicyMapping.ExpandTrained` places them at action indices
  0, 1, 2, 8 and 9 and leaves the other five actions at 0 (the settings asset's value).
  `CatacombsPolicyMapping.Parameters` decodes the 10 values.
- Format: ONNX opset 15. SHA-256: `B54FA8D76067C661359EDB1B93A554C71FC6AA72AFEC8FDC643F6987FE261108`.
  The output matches the checkpoint's deterministic action to within 1.2e-7 on 23 test states
  (checked with the ONNX reference evaluator, not in Unity).
- `final_model.zip` is the SB3 checkpoint, which training can resume from. `training-config.yaml` is the run's
  config.

## Use with the legacy runtime

These instructions apply to the four-feature runtime, such as `main` at `5004487`.
For the current demo, open `Assets/Scenes/PlayerConditionedDemo.unity`; its Phase 1 model is already assigned.

1. Add `RlModelRunner` and `CatacombsPolicyRunner` to a scene object.
2. Assign this ONNX to the runner's Model Asset. Give `CatacombsPolicyRunner` the same Generation Settings asset
   the generator uses, and set its Mode to Trained.
3. After each round, call `Record(new CatacombsRound(moveRate, damage, enemyAttacks, cleared))`, then
   `Decide(seed)` for the next level's `PcgGenerationParameters`.

Measure a round the same way training did:
- **Move rate:** distance per second / the player's move speed (4 units/s).
- **Enemy attacks:** the number of times an `EnemyBrain` enters its `Attack` state.
- **Skip empty rounds:** do not record a round where the player took no simulation steps; idle steps still provide player evidence.

Settings mode gives the all-zero action, which is the settings asset's level, for comparison.
The current demo collects live gameplay evidence with `CatacombsRoundTracker`, saves cumulative statistics,
and conditions each subsequent round with the Phase 1 model. It no longer uses this legacy export.

## What it learned

Average over updates 36-40, by simulated reaction time:

| Reaction | Enemies | Rooms | Keys | Damage | Death rate |
|---|---|---|---|---|---|
| 0 s | 12.8 | 22.4 | 4.2 | 0.3 | 0 |
| 0.3 s | 14.5 | 23.8 | 4.4 | 0.5 | 0 |
| 0.6 s | 7.3 | 18.6 | 4.0 | 3.5 | 0.03 |
| 1.0 s | 7.8 | 19.3 | 3.8 | 5.0 | 0.11 |

The settings asset's level has about 8.5 enemies, 19 rooms and 3 keys.

- **Hit rate drives it.** Players who rarely get hit get more enemies and smaller max rooms, which means more
  rooms. Players who get hit get roughly the default enemy count.
- **Speed matters little.**

**Known flaw:** the training reward paid for more keys and rooms on their own. So the model adds keys for every
player, including a new one, and part of the room increase is reward-seeking rather than tailoring. The newer Phase 1 model is documented separately. The simulated players are the QA agent, not humans.
