# PCG training change log

This log tracks generation-control and gameplay-reward experiments. Exact target matching and simulated level clears are evaluated separately.

Last reconciled 2026-12-17 UTC. [Caves](../../Assets/DemoModels/PCGCaves/README.md) uses explicit player preferences. [Catacombs Phase 1](https://github.com/chlsey/kawaii-power-little-adventure/tree/3cfa0587991aa8f24fea6e269d887d027a90cdf6/Assets/DemoModels/PCGCatacombsPhase1) uses recent rounds with the 20-input, seven-output runtime from `d73f2d2`. Catacombs Phase 2 remains pending.

## Caves PPO / 2026-12-17 UTC

**Completed.** Fresh PPO on game `36d450d` plus the [trainer](../pcg_caves.py) and [decoder](../../Assets/PCGDungeon/Scripts/Policy/CavePolicyMapping.cs). Nine combinations of explicit navigation and combat preferences (-1, 0, 1) drive three actions for lava, crossings and enemies. Fixed full-game QA played every candidate in Unity. No player history or QA weight updates.

- Seed 495, 14 updates of 18 one-step episodes, training seeds 951000–951251. Two 32-unit layers, learning rate 0.004, 8 epochs, gamma 0, initial log standard deviation -0.7. Each level allows 7,200 actions.
- Clears earn 1 plus up to 2 for matching lava tiles, required crossings and kills, discounted for high damage and slow clears. Death or falling earns -0.5, invalid generation -1 and timeout 0.
- QA cleared **252/252** training episodes. Mean reward rose from 2.108 on the first batch to 2.486 on the last. On seeds 961000–961035, update 14 and the defaults each cleared **36/36**. Fit was **80.0% vs 59.5%**, but update 14 skipped the required bridge when both preferences were high. [Local run](../../Logs/pcg-caves/20261216-215938/evaluation.json)
- Retained update 8 (144 training episodes), the last checkpoint matching all nine bridge preferences. On fresh seeds 971000–971035 both policies cleared **36/36**. Fit improved from **59.1% to 81.8%**, with gains on 30/36 pairs. Low, medium and high navigation averaged 2.0, 19.8 and 55.9 lava tiles. Combat averaged 1.2, 2.0 and 7.8 kills against targets of 0, 4 and 8. ONNX actions matched PPO within 1.8e-7. [Evaluation](../../Assets/DemoModels/PCGCaves/evaluation.json) · [Local episodes](../../Logs/pcg-caves/20261216-220606/scores.jsonl)

- Replaying update 8 in the Unity scene on 961000–961035 gave **36/36** clears and **82.9%** fit against update 14's **80.0%** on the same seeds. [Unity replay (local)](../../Logs/pcg-caves/20261216-220606/unity-policy/episodes.jsonl)

## Caves generation controls / 2026-12-16

**Implemented, training result pending.** The previous bridge was optional on all 100 layouts from seeds 925000–925099. Removing it increased the shortest floor route on only one seed, by two tiles. Each episode can now override a copy of the [Caves settings](../../Assets/PCGDungeon/Settings/CavesSettings.asset) through [PcgGenerationParameters.Caves](../../Assets/PCGDungeon/Scripts/Generation/PcgGenerationParameters.cs). No optimizer, player-profile mapping or ONNX contract changed.

- [Controls](../../Assets/PCGDungeon/Scripts/Generation/CaveParameters.cs) cover erosion, pool and river counts, optional river length, bridge width, a required crossing, enemy count and attack windup. The first required river spans the cave walls. Its bridge must reconnect the entire floor, and removing the bridge must separate spawn and exit. Requiring a crossing with zero rivers rejects the layout.
- Replayed the 100 seeds with the recorded encounter counts on 64 × 64 maps. Default floor, lava, bridge and encounter positions matched **100/100** original layouts. With one required bridge at widths 1, 2 and 3, each sweep produced **100/100** connected layouts and removing the bridge cut off the exit in **100/100**. The one-tile version also passed the [Unity gameplay replay](../../Logs/qa-updated-levels/cave-profile-required/summary.json) on all 100 seeds.
- Four pools plus three fixed 14-tile optional rivers initially generated only **7/100** layouts. The [generator](../../Assets/PCGDungeon/Scripts/Generation/CaveLayout.cs) now bounds the optional length controls and tries more placements for long or multiple rivers. With four pools, three rivers and the highest length settings (8–12 tiles), all **100/100** layouts were connected with optional crossings and **100/100** with a required three-tile-wide crossing. These are layout checks, separate from gameplay clears.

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

The new QA gameplay agent cleared 100/100 held-out Catacombs layouts with sealed levers and both arena variants under the authored benchmark profile. The recorded PCG runs used the earlier QA trial. The integrated Phase 2 experiment and its held-out evaluation are pending. [QA results](qa-player.md#current-position)
