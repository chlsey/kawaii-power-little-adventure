# PCG training change log

This log tracks generation-control and gameplay-reward experiments. Exact target matching and simulated level clears are evaluated separately.

Last reconciled 2026-12-17. [PCGHellBandit](../../Assets/DemoModels/PCGHellBandit/README.md) is the latest Hell model. [PCGHellPrelim](../../Assets/DemoModels/PCGHellPrelim/README.md) remains the baseline. The Catacombs and Cathedral Phase 2 runs are on `pcg-phase2-training`. The last published model is still the Catacombs Phase 1 retrain at `3cfa058`. [Published model and config](https://github.com/chlsey/kawaii-power-little-adventure/tree/3cfa0587991aa8f24fea6e269d887d027a90cdf6/Assets/DemoModels/PCGCatacombsPhase1)

## Caves ranged encounters / 2026-12-17

Expert QA dodged every melee attack in the history trial. Add an optional open entrance cavern with Ember Casters. The [decoder](../../Assets/PCGDungeon/Scripts/Policy/CavePolicyMapping.cs) controls their count, health, distance and arc alongside the four previous cave controls. Keep the QA player, four-round history, damage bands and all 13 goals fixed.

- **Caster pilots.** Frozen Windows QA on game `4ddefe1` with the Caves overlay. No optimizer updates. On seed 20700000, 15 settings × 12 profiles yielded 27/180 on target. Seeds 20700001 and 20700002 tested 96 settings across three expert speeds (14/288) and 192 settings at full speed (0/192). Six settings on 20700003–20700007 yielded 123/360 on target. All 1,020 cleared in 820,854 steps without timeouts. Full-speed experts took at most 1.8 damage. Local framework evidence under `examples/dungeon-navigation/runs/pcg/caves-guards/` in `pilot`, `expert`, `fast` and `cross`.
- **Mixed guards.** Add up to two Wardens inside the formation. The 45 settings × 7 profiles on 20700010 cleared 315/315 with 60 on target (90,042 steps). Eight settings × 12 profiles on 20700011–20700015 cleared 480/480 with 232 on target (499,922 steps). One Warden matched 45/45 delayed profiles and missed 15/15 experts. Two Wardens with two Casters matched 15/15 experts. Same QA, no weight updates or timeouts. Local evidence in `warden/` and `measure/`.
- **Calibration.** Five settings on seeds 20701000–20701011 across all profiles. QA cleared 705/720 in 729,764 steps with 15 deaths and no timeouts. Local evidence in `fitgrid/`.
- **First fit.** Replayed the 432 trials for settings 0, 3 and 4 (421 clears, 11 deaths). Fresh bandit, Adam 0.003, seed 42, 15 updates. Updates 5, 10 and 15 on 885000–885007 cleared 96/96 each and hit 87, 85 and 85 targets. Even the best model missed the expert and individual profile goals. Local evidence in `fit/`.
- **Second fit.** Removed the setting with scattered enemies. Replayed settings 0 and 4 from the same grid (288 clears in 269,264 steps). Fresh bandit, same optimizer, seed and budget. Updates 5, 10 and 15 each cleared 96/96, hit 92/96 targets and passed all 13 checks on 886000–886007. Identical profile, seed and action combinations reused frozen QA outcomes across checkpoints. Selected update 5 on the tie. Local evidence in `fit2/`.
- **Passed 13/13.** Frozen [update 5](../../final%20models/pcg_caves_guards.onnx) on 895000–895039, five fresh eight-round sessions per profile. QA cleared 480/480 in 380,770 steps, with 462 on target, 15 too easy, two too hard and one late. No deaths, timeouts or generation failures. Mean pressure 0.968. Expert 85%, other groups 100%, lowest profile 82.5%. All 15 expert openers were too easy. Combat stays at the entrance. Unity matched 768 ONNX predictions. [Benchmark and hashes](caves-guards-benchmark.json) · [Settings](../caves-guards-actions.json) · Local episodes in `fit2/final/`.

## Caves player history / 2026-12-17

**Below target.** The [Caves trial model](../../final%20models/trial_caves_history.onnx) uses Hell's frozen QA player, 20 inputs over four rounds, 12 profiles, damage bands, 3,400-step target, 7,200-action cap and both 13-check milestones. The original preference model stays available. [Caves config](../pcg-caves-history.yaml) · [Generator controls](../../Assets/PCGDungeon/Scripts/Policy/CavePolicyMapping.cs)

- **Pilot.** Windows Caves trial from game `4ddefe1`. Frozen QA on 12 profiles × 4 seeds (20600000–20600003) per setting. Defaults cleared 48/48, maximum combat 31/48. Zero damage on all 24 instant-reaction trials. Total 161,498 steps, 17 deaths, no timeouts. The first launch before the build finished returned zero episodes. Local framework evidence under `examples/dungeon-navigation/runs/pcg/caves-history/pilot2/`.
- **Timing sweep complete.** Split enemy count and windup in the history decoder. Four settings × 12 profiles × 4 seeds (20600004–20600007), frozen QA. All 192 cleared in 182,243 steps. No timeouts or generation failures. Instant-reaction QA still took no damage in 48/48 trials. Local evidence under `caves-history/timing/`.
- **Calibration.** [Six settings](../caves-bandit-actions.json) × 12 profiles × seeds 20600100–20600111. Same Windows trial, frozen QA and four-action decoder. 864/864 cleared in 567,214 steps with no timeouts or failed generations. Expert damage stayed at zero on all 216 trials. Local evidence under `caves-history/grid/`.
- **Training.** Fresh [bandit](../hell_bandit.py), seed 42, Adam 0.003, 15 updates on replayed histories. On validation seeds 884000–884007, updates 5, 10 and 15 hit 33, 30 and 30 of 96 targets. Each cleared 95/96 with one death. Identical seed, profile and action requests reused frozen QA results. All three missed the next goals.
- **Diagnostic only.** Selected update 5 before testing seeds 896000–896039. 480/480 clears in 365,674 steps, no deaths, generation failures or timeouts. [184/480 on target](caves-history-diagnostic.json), 253 too easy, 40 too hard, 3 late. Mean pressure 0.516. On target by increasing reaction delay, 0, 48, 67 and 69 of 120. Expert QA took zero damage. The model passed 5/13 final checks. Reserved 895000–895039 for the later guards benchmark.
- **Export.** Unity CPU matched ONNX Runtime on 768 states. Local evidence under `caves-history/fit/`.

## Hell difficulty and personalization goals / 2026-12-17

**First fit complete.** The [new policy](../hell_bandit.py) estimates player skill from the same 20 history features and ranks 16 settings with the same 11 actions. Fresh fit, no PPO weights. Only on-target clears get the two-point bonus and up to 0.5 for kills.

- Full-game QA on the Windows Hell trial (`33f5944`). After exploring enemy mixes, windup, health and arena settings, collected 3,840 calibration episodes (16 settings × 12 profiles × seeds 20400000–20400019). Adam 0.003, seed 42, 15 updates on replayed histories.
- On validation seeds 882000–882007, updates 5, 10 and 15 all met the [next goals](../pcg-hell-prelim.yaml), with 87, 86 and 83 of 96 on target. Selected update 5 before benchmarking. The other two missed the final 0.6 s target.
- Linux `qa-hell:prelim`, full-game QA, 7,200-step limit, unchanged damage bands and 3,400-step target. On the original 480 cases, on-target levels rose from **199 to 438**, clears from **478 to 480**. No timeouts or generation failures. Local framework evidence under `examples/dungeon-navigation/runs/pcg/hell-goals-1217/` includes `fit1/data.jsonl` and `bandit1/` with validation and benchmark summaries.
- On fresh seeds 893000–893039, **419/480** on target, 480 clears, pressure 0.908. Passed the next milestone. The 0.6 s group reached 92/120 and its full-speed profile 25/40, below final goals. Unity CPU and ONNX Runtime agreed on all 1,248 validation and benchmark states.

**Completed, `bandit2`.** Refit from scratch on [five settings](../hell-bandit-actions.json), adding 2,880 QA trials on seeds 20500000–20500047 to 1,200 from the first fit. Same optimizer, seed and budget. All three validation checks on 883000–883007 passed both milestones (90, 91 and 91 of 96). Selected [update 10](../../Assets/DemoModels/PCGHellBandit/pcg_hell_bandit.onnx) before benchmarking.

- On the original seeds 892000–892039, **435/480 on target**, 480 clears, pressure 0.932. The 0.6 s group reached 116/120. Every profile hit its target at least 30/40 times. Median clear length fell from 464 to 101 steps. Of 480 levels, 338 used two rooms.
- On fresh seeds 894000–894039, **440/480 on target**, 480 clears, pressure 0.942. Every profile hit at least 33/40. Both benchmarks passed all 13 final checks, with no deaths, timeouts or generation failures. [Per-profile comparison](hell-benchmark.csv)
- Unity CPU matched ONNX Runtime on all 1,248 states. Replaying the recorded data reproduced all three exports byte for byte. Local evidence under `hell-goals-1217/bandit2/` includes `data.jsonl`, `matched/final/`, `fresh/final/` and `full-parity.log`.

## Hell continuation with 60-kill cap / 2026-12-17

**Completed, `1217-025021`.** Resumed [update 40](../../Assets/DemoModels/PCGHellPrelim/final_model.zip) of `1216-172859` for 40 more PPO updates (80 total). Level seed 1, kill weight 2.5, cap 60, unchanged 20 inputs, 11 actions, learning rate 0.0003 and 7,200-step limit. Full-game QA on `qa-hell:prelim` (`33f5944`).

- Training added 3,840 levels (7,680 total), 3,489 clears, 350 deaths, one timeout and 2,539,582 QA steps. Validation on 881000–881007 peaked at 47/96 on target at updates 10 and 15 of the continuation.
- Frozen comparison against `eval-1217-023736` on the same 12 profiles and 40 seeds (892000–892039) using the same [reward and goals](../pcg-hell-prelim.yaml). On target **199 → 192/480** (99 gained, 106 lost), clears **478 → 458/480**, lowest profile clear rate **97.5% → 82.5%**, pressure **0.625 → 0.590**. No timeouts or generation failures in either benchmark.
- Mean kills **22.9 → 52.8** and reward **2.57 → 3.26**. At 0 s reaction, on-target levels rose from 51 to 58/120. At 1.0 s, deaths rose from 1 to 19/120. Retained the original model.
- Local framework evidence under `examples/dungeon-navigation/runs/pcg/1217-025021/` includes `config.yaml`, `checkpoints/update-0040.zip`, `final/summary.json`, `baseline-comparison.csv` and `pcg-hell.onnx`. ONNX matched the checkpoint within `1.8e-7` on all 480 states.
- Python 3.13 crashed before the first optimizer checkpoint in `1217-024832`. Rebuilt the Python 3.12 checkpoint's constant schedules (clip 0.2, learning rate 0.0003), verified identical policy and optimizer tensors and reused all 96 matching candidates from that first suite once.

## Hell difficulty benchmark / 2026-12-17

**Completed, below target.** Frozen [update 40](../../Assets/DemoModels/PCGHellPrelim/final_model.zip) from `1216-172859`, full-game QA, `qa-hell:prelim` (`33f5944`), 60-kill cap. Each of 12 profiles played five independent eight-round sessions on seeds 892000–892039. [Goals](../pcg-hell-prelim.yaml) · [Evaluator](../pcg_qa_loop.py)

- **199/480 on target (41.5%, goal 80%)**, mean pressure **0.625** (goal 0.85). Of 478 clears, 122 were too easy, 156 too hard and one exceeded 3,400 steps. Two deaths, no timeouts or generation failures. Every profile cleared at least 39/40 (goal 38/40).
- At 0 s reaction, 67/120 were too easy. At 1.0 s, 98/120 were too hard. ONNX matched all 480 checkpoint outputs within `2.4e-7`. Local framework evidence under `examples/dungeon-navigation/runs/pcg/eval-1217-023736/` includes `config.yaml`, `final/episodes.jsonl` and `final/summary.json`.

## Hell kill reward / 2026-12-17

**Implemented in the [continuation](#hell-continuation-with-60-kill-cap--2026-12-17).** The [Hell config](../pcg-hell-prelim.yaml) raises `kills_max` from 24 to 60 and `kills` from 1.0 to 2.5. Each kill still earns 1/24 point on a timely clear. Pressure, deaths and the time limit are unchanged.

- [Rescoring](../pcg_qa_loop.py) the 96 saved episodes from `eval-1217-005007` reduced clears at the cap from **30 to 2**. Mean reward rose from **2.33 to 2.56**. All 66 clears below 24 kills kept their scores, including all 24 at 1.0 s reaction. No new gameplay or training.

## Hell held-out evaluation / 2026-12-17

**Completed, frozen [update 40](../../Assets/DemoModels/PCGHellPrelim/final_model.zip) from `1216-172859`.** All 12 profiles cleared **8/8 each (96/96)** on seeds 891000–891007. No deaths, timeouts or generation failures. Mean reward **2.33**, median **457 steps**. The full-speed, zero-delay profile averaged 41 kills per level, above the reward cap of 24.

- The [loop](../pcg_qa_loop.py) now checks deterministic actions every five updates on seeds 881000–881007 and uses separate final seeds at the last update. Each profile starts fresh and updates its four-round history after each level. [Hell config](../pcg-hell-prelim.yaml)
- Full-game QA, `qa-hell:prelim` (`33f5944`), unchanged reward and weights. ONNX matched the checkpoint within `1.8e-7` on all 96 states. Local evidence in the framework under `examples/dungeon-navigation/runs/pcg/eval-1217-005007/` includes `config.yaml`, `final/episodes.jsonl` and `final/summary.json`.

## Hell floor check for the slowest players / 2026-12-16

**Evaluation, no training.** The three 1.0 s-reaction profiles played 8 fixed seeds each per setup, with the full-game QA agent and image `qa-hell:prelim` (`33f5944`).

| Setup | Cleared | Deaths | Damage taken |
| --- | --- | --- | --- |
| Today's Hell (all-zero action) | 21/24 | 3 | 7.3 |
| Easiest settings, 4 rooms (1 wave of 1 monster, health ×0.5, windup ×1.4, 6 crates) | 24/24 | 0 | 1.2 |
| Easiest settings, 2 rooms | 24/24 | 0 | 0.7 |
| Retrain's mean action for each profile (2 per wave, health ×0.90, windup ×1.26) | 24/24 | 0 | 5.6 |

- The QA agent can clear every Hell level at 1.0 s reaction when it is easy enough, so the agent is not the limit.
- The 15–30% deaths these players had during training came from sampled actions (wave and boss-room actions sit just below the point where an extra one is added), not from the model's mean choices. The training clear and death rates should not be used to judge the deployed model.
- The mean action approximates the deployed output, which also depends on each player's history.
- The floor check supported keeping the death penalty and room-count skew unchanged. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-16-hell-floor-check-for-the-slowest-players)

## Hell retrain with recentred monsters per wave / 2026-12-16

**Completed, run `1216-172859`.** Monsters per wave was `3 + 2a`, so an action near 0 gave 3, one more than the settings' mean roll of 2. It is now `round(2 + 3a)`, clamped to 1–5; an action of exactly 0 still keeps today's random roll, and the 40 baseline levels are unchanged (`33f5944`). Same config and seed as the first Hell run. The first retrain attempt (`1216-170243`) stopped at update 6 when one container saved all its episodes and then Unity did not exit. The loop now keeps a suite run whose every episode was saved and retries once when episodes are missing (`3a0f3de`).

- Updates 1–5 → 36–40: reward **1.64 → 2.05**, training clears **0.89 → 0.93**, deaths **0.11 → 0.07**, kills per level **11.1 → 20.4**. The first Hell model ended at 1.99 / 0.92 / 0.08.
- Monsters per wave follow reaction time (action correlation **−0.87**): 4 at 0 s, 3–4 at 0.3–0.6 s, **2** at 1.0 s (the first model gave 3 at 1.0 s).
- Enemy health is lower for everyone (×0.81–0.90) and windup longer (×1.23–1.32). Rooms, waves and boss rooms stay at their defaults.
- Fast players reach 31–33 kills per level, past the 24-kill cap, so the cap now limits them.
- The ONNX export matches the update 40 checkpoint to within `1.8e-7` on 30 random player states. The checkpoint, export and config are in [PCGHellPrelim](../../Assets/DemoModels/PCGHellPrelim/README.md), which also explains how to resume training. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-16-hell-retrain-with-recentred-monsters-per-wave)

## Hell parameters and preliminary model / 2026-12-16

**Completed, run `1216-133839`.** `HellParameters` and `HellPolicyMapping` (`c92ddee`, `980d379`) decode 11 actions: rooms to clear (2–8, skewed so it stays at 4 unless |a| > 0.5), waves per room, monsters per wave, Imp/Brute/Caster weights, boss rooms, enemy windup and health, cover crates and room size. An all-zero action gives today's Hell; 40 baseline levels are identical. Fresh start, all 11 actions trained, the per-player damage band from Cathedral Phase 2, kill reward up to 24, image `qa-hell:prelim`, 40 updates. The first Hell image crashed because the built scene saved a null settings reference; the framework build now reloads the settings after tagging prefabs.

- Pre-training check (48 levels): plain **23/24** cleared, two waves per room **20/24**. All four two-wave deaths were 1.0 s players.
- Updates 1–5 → 36–40: reward **1.51 → 1.99**, training clears **0.79 → 0.92**, deaths **0.21 → 0.08**.
- Monsters per wave followed reaction time (4 for fast players, 3 for the slowest), and windup was longer for everyone. Rooms, waves and boss rooms stayed at their defaults.
- The ONNX export matches the update 40 checkpoint to within `1.2e-7`. Monsters per wave could not go below 3 without a large negative action, which the retrain above fixes. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/71e3573/docs/pcg-train-log.md#2026-12-16-hell-parameters-and-preliminary-hell-model)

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
- **21** generation failures over the run, all key layouts that did not fit.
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

The new QA gameplay agent cleared 100/100 held-out Catacombs layouts with sealed levers and both arena variants under the authored benchmark profile. Phase 2 training with this agent is done for the Catacombs and the Cathedral. The new Hell bandit passed the original 480-case benchmark. Catacombs and Cathedral PCG evaluations are pending. [QA results](qa-player.md#current-position)
