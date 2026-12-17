# PCG training change log

This log tracks generation-control and gameplay-reward experiments. Exact target matching and simulated level clears are evaluated separately.

Last reconciled 2026-12-16. The latest PCG checkpoints are the Catacombs and Cathedral Phase 2 runs from 2026-12-16 on branch `pcg-phase2-training`, played by the full-game QA agent. Their checkpoints and ONNX exports are in the framework run folders named below; none is published to `main` yet. The last published model is still the Catacombs Phase 1 retrain at `3cfa058`. [Published model and config](https://github.com/chlsey/kawaii-power-little-adventure/tree/3cfa0587991aa8f24fea6e269d887d027a90cdf6/Assets/DemoModels/PCGCatacombsPhase1)

## Catacombs Phase 2 with the per-player damage band / 2026-12-17

**Completed, run `1216-211048`.** Resumed from Catacombs Phase 2 (`1216-035159`, update 40) with the same players, actions, trial and image (`qa-catacombs:phase2`). The reward's damage band now scales with the player profile as in Cathedral Phase 2 (0.4 + 0.6 × skill). Config `Training/pcg-catacombs-phase2-band.yaml`, 40 updates.

- Last 5 updates against Phase 2's last 5: training clears **0.92** (0.90), deaths **0.006** (0.008), median steps to clear **3003** (3310). The rewards differ, so they are not compared.
- The model pushes harder for fast-reaction players: about **9.9** enemies per level at 0 s reaction (8.6) and larger arena fights. Arena enemies now follow reaction time (action correlation **-0.92**, was -0.42); enemy count **-0.93** (was -0.88).
- **The band did not raise damage for fast-reaction players** (still about 0.4). The QA agent at 0 s reaction is rarely hit by any level the seven trained actions can make; more pressure needs a new control such as enemy windup.
- 33 generation failures over the run (30 key layouts, 3 other), the same count as Phase 2. The gains are small and may be within training noise; not yet evaluated on held-out seeds.
- The ONNX export matches the update 40 checkpoint to within `1.8e-7` on 30 random player states. Published as [PCGCatacombsBand](https://github.com/chlsey/kawaii-power-little-adventure/tree/final-demo/Assets/DemoModels/PCGCatacombsBand) on `final-demo`, where the PCG tour demo uses it. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-17-catacombs-phase-2-with-the-per-player-damage-band-runspcg1216-211048)

## Cathedral Phase 2 / 2026-12-16

**Completed, run `1216-092729`.** Resumed from Cathedral Phase 1 (update 40) and played by the full-game QA agent (`QaGameplayAgent`) with 2 lever puzzle rooms and champion arenas with equal monster weights. The reward's damage band now depends on the player profile: skill = 0.7 × reaction skill + 0.3 × speed skill, and the band is scaled by 0.4 + 0.6 × skill, so a skilled player must be hit more before a level counts as pressure. Image `qa-cathedral:phase2`, 40 updates, `steps_cap` 4400–6400, `action_limit` 7200.

- Pre-training check (48 levels): plain **23/24** cleared, two forced arenas **24/24**. All 48 arenas entered and won, all 96 puzzles solved.
- Updates 1–5 → 36–40: reward **2.79 → 3.28**, training clears **0.90 → 0.95**, deaths **0.042 → 0.021**.
- Enemy count now separates players by reaction time (action correlation **−0.94**): about **8.4–9.9** enemies per level at 0–0.3 s, **2.7–3.4** at 1.0 s. In Phase 1 it was 8.6–10 for everyone. Arena enemies, keys and grid height also fall with reaction time, and slower players get bigger rooms.
- The slowest players gained most: reward at 1.0 s reaction **1.7–2.2 → 2.5–3.0**. The slowest movers clear 0.85–0.93; everyone else 0.93–1.00.
- Fast players still take little damage (0.5–1.6, under their band) and get the most arenas the settings allow, so harder arenas are needed for more pressure.
- The ONNX export matches the update 40 checkpoint to within `1.2e-7` on 30 random player states. Not yet evaluated on held-out seeds; the training clear rates include exploration noise. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/71e3573/docs/pcg-train-log.md#2026-12-16-cathedral-phase-2-full-game-qa-agent-per-player-damage-band)

## Catacombs Phase 2 / 2026-12-16

**Completed, run `1216-035159`.** Resumed from the Catacombs Phase 1 retrain (`1212-110518`, update 40) with the same players, actions and reward, now played by the full-game QA agent from `qa-updated-levels` (`2b9a15e`). The profile's `ReactionSeconds` holds back attacks and dodges, and `MoveSpeedScale` shortens each move. Two lever puzzle rooms per level; arenas use the three champion monsters. Image `qa-catacombs:phase2`, 40 updates, `steps_cap` 4400–6400, `action_limit` 7200. The player state reads the move rate from `distance_walked` when no movement samples are recorded (`cd5f411`).

- Pre-training check (48 levels): plain **20/24** cleared, two forced arenas **17/24**. 44 of 47 arenas entered (the old agent entered about a third) and 87 of 96 puzzles solved.
- Updates 1–5 → 36–40: reward **1.61 → 2.12**, training clears **0.74 → 0.90**, deaths **0.027 → 0.008**, median steps to clear **4370 → 3310**.
- Every profile improved; the slowest movers most (clears **0.47–0.50 → 0.78–0.80**). Enemy count follows reaction time (action correlation **−0.88**): about **7.7–8.6** enemies at 0 s reaction, **5.5–6.3** at 1.0 s.
- Fast-reaction players take almost no damage (about 0.4, under the fixed damage band), which led to the per-player band used in Cathedral Phase 2.
- **33** generation failures over the run, all key layouts that did not fit (first recorded as 21; corrected 2026-12-17).
- The ONNX export matches the update 40 checkpoint to within `9e-8` on 30 random player states. Not yet evaluated on held-out seeds. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/71e3573/docs/pcg-train-log.md#2026-12-16-catacombs-phase-2-full-game-qa-agent)

## Cathedral Phase 1 / 2026-12-15

**Completed, run `1214-235544`.** Branch `cathedral-pcg-training` (`3ac9462`) gives the Cathedral sealed arenas and lever puzzle rooms during budding, and `CathedralPolicyMapping` trains the same seven outputs as the Catacombs, with bud size in place of max room size. With 0 arenas and 0 puzzles, all 200 checked seeds give the old layouts. Fresh start with the Catacombs Phase 1 retrain settings (arena reward 1.5), basic-enemy arenas at 7 HP and no puzzle rooms; earlier QA trial.

- Updates 1–10 → 31–40: reward **1.57 → 1.85**, training clears **0.89 → 0.84**, arenas per level **0.52 → 1.57** (cleared 0.18 → 0.65).
- Arenas follow reaction speed: **2.3** placed per level at 0 s, **0.8** at 1.0 s. Enemy count did not separate players (8.6–10 for everyone).
- The ONNX export matches the update 40 checkpoint to within `6e-8`. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/71e3573/docs/pcg-train-log.md#2026-12-15-cathedral-phase-1-sealed-budded-rooms-same-recipe-as-the-catacombs)

## Catacombs Phase 1 retrain / 2026-12-12 UTC

**Completed, run `1212-110518`.** Fresh PPO start with the arena-clear reward increased from 0.5 to 1.5. The policy reads 20 features from recent player rounds and controls grid width and height, maximum room size, keys, enemy count, arena count, and enemies per arena. The run used seed 0, learning rate 0.0003, 48 simulated players across 12 profiles, two layouts per player per update, 40 updates, and up to 7,200 QA actions per attempt. Arenas used the original Enemy at 7 HP, with puzzle rooms disabled and the monster mix at its default.

- The last ten training updates recorded **79–88% exit clears** and **0–6% deaths**. Mean reward within this run rose from about **1.53 to 1.67**.
- Faster profiles received about **1.5–1.8 arenas per level**, with about **0.7–1.0 cleared**. The slowest profiles received **0.1–0.6 arenas**, with about **0.1 cleared**. Enemy count also varied with simulated reaction speed.
- The ONNX export agreed with deterministic checkpoint actions to within `9e-8` on 30 test states in the reference evaluator. A held-out Unity evaluation of this checkpoint with the updated full-game QA agent is still pending. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/6e7ca10bf4b0fed44537c6e07e68b1308b00e930/docs/pcg-train-log.md#2026-12-12-phase-1-retrain-with-a-bigger-arena-reward) · [Model contract](https://github.com/chlsey/kawaii-power-little-adventure/blob/3cfa0587991aa8f24fea6e269d887d027a90cdf6/Assets/DemoModels/PCGCatacombsPhase1/README.md)

## Earlier Catacombs training / 2026-12-10 to 2026-12-12 UTC

- The five-action challenge-reward run `1210-025706` completed 40 updates. Update 40 recorded **95% training clears** and mean reward **2.24**. The policy increased enemy counts for simulated players who took fewer hits. The reward also encouraged extra keys across profiles. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/6e7ca10bf4b0fed44537c6e07e68b1308b00e930/docs/pcg-train-log.md#challenge-reward-run-runspcg1210-025706)
- The first Phase 1 run `1212-011631` used the 20-feature state and seven actions with arena-clear reward 0.5. It completed 40 updates, with late mean reward about **1.56**, reported exit clears **78–94%**, and few arenas generated. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/6e7ca10bf4b0fed44537c6e07e68b1308b00e930/docs/pcg-train-log.md#2026-12-12-phase-1-training-run-20-feature-player-state-arena-actions)

## Gameplay/generator main integration / 2026-11-09 UTC

**Implementation updated; no new PCG result.** User-requested main merge `719f872` brings door/puzzle placement, loot tables/equipment, exit visuals/optional interaction and structural puzzle-room validation. `PcgGenerationParameters.PowerupsPerRoom` is a placeholder chosen by `1 + seed % 3`; existing trained policies still do not output loot density. `DungeonValidator` now rejects missing/misplaced/doorless/enemy-containing puzzle rooms in addition to existing object/spawn checks; it still does not prove all rooms or the exit are reachable. Merge preserves PCG training parameter/regular-room-size metrics and optional shared QA reporting. Unity compilation and local QA-44 regression checks passed. Historical PCG-01/02 metrics below remain tied to their original runs; no PCG regeneration-score or puzzle-completion regression was run on the merged generator. [Merged-code verification and limits](../../SavedModels/qa/local-waypoint-v1/diagnostics/post-main-qa44-20261109-025939/README.md).

## PCG-01: room-count policy / 2026-10-18

**Change -> result:** connect PPO to the real Unity generator and learn one room-count control -> the training/export/runtime pipeline worked, but exact target matching remained below the goal.

- Starting point: fresh PPO `MlpPolicy`, one normalized target input and one continuous action, decoded to 8-15 requested rooms. Other generator settings remain fixed.
- Config: learning rate 0.0003, 256-step rollouts, batch size 64, seed 0, 10,000 requested steps. One generated dungeon is one episode; generation/validation failure receives -1. Successful generation receives `1 - abs(actual_count - target_count) / 7`.
- Training: **10,240 episodes**, final reported mean reward **0.843**.
- Held-out evaluation: **40/40 generated successfully**, **15/40 exact target matches (37.5%)**, room-count mean absolute error **0.75** versus **2.725** for the seeded uniform random baseline.
- Runtime check: Python, ONNX Runtime, and standalone Unity actions agreed within **1.79e-7**; model-driven generation worked without Python.
- Interpretation: lower error than the random baseline, but below the 80% exact-match goal. Mean training reward is not an exact-match rate.
- Evidence: [config](../pcg.yaml), [model and provenance](../../Assets/DemoModels/PCGRoomCount/README.md). The original checkpoint/run also lives outside the checkout at `%USERPROFILE%/Documents/PCGTrainingRuns/20261018-093558`.

## PCG-02: room count plus room dimensions / 2026-10-19

**Change -> result:** train a separate policy for room count, regular-room width, and regular-room height -> all three requested targets matched on the recorded 200-case held-out evaluation.

- Starting point: **fresh policy**, not a weight-transfer expansion of PCG-01. Three normalized target inputs and three actions control room count 8-15 and regular-room dimensions 8-12 tiles; the generator still determines positions and corridors.
- Config changes from PCG-01: learning rate **0.0003 -> 0.001**, rollout length **256 -> 512**, batch size **64 -> 128**, requested budget **10,000 -> 30,000**. Actor and critic still use two 64-unit hidden layers.
- Reward change: average the normalized count, generated mean width, and generated mean height errors; successful reward is one minus that average. Failure remains -1. Boss-room dimensions are excluded from the regular-room size metric.
- Training: **30,208 episodes**, final reported mean reward **0.967**.
- Held-out evaluation: seeds **1000000-1000199**, covering 200 target combinations; **200/200 successful generations and 200/200 joint exact matches**. All three mean absolute errors were zero. The random baseline jointly matched **2/200** and had mean errors **2.545 / 1.750 / 1.670** for count/width/height.
- Runtime check: standalone Unity regenerated all 200 target combinations successfully; actions agreed with Python within **2.39e-7**. Python/ONNX Runtime agreement was within **3.58e-7**.
- Interpretation: successful control matching within the tested generator settings and target ranges. Several training settings changed together, so their individual effects were not isolated; this is not a controlled before/after comparison with the simpler PCG-01 task.
- Evidence: [config](../pcg-layout.yaml), [model and provenance](../../Assets/DemoModels/PCGLayout/README.md), [evaluation](../../Assets/DemoModels/PCGLayout/evaluation.json), [Unity inference](../../Assets/DemoModels/PCGLayout/unity-inference.json).

## Phase 2 status

The new QA gameplay agent cleared 100/100 held-out Catacombs layouts with sealed levers and both arena variants under the authored benchmark profile. Phase 2 training with this agent is done for the Catacombs and the Cathedral (entries above). Held-out evaluation of both models, with each profile's mean action instead of sampled actions, is pending. [QA results](qa-player.md#current-position)
