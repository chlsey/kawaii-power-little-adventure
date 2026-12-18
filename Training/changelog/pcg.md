# PCG training change log

This log tracks generation-control and gameplay-reward experiments. Exact target matching and simulated level clears are evaluated separately.

Last reconciled 2026-12-17. The [tour](../../Assets/Scenes/Dec17FinalDemo.README.md) retains Cathedral Phase 2, flooded Caves profile, Catacombs Band and Hell Bandit. The [model bundle](../../final%20models/README.md) separates those four exports from the new comparison checkpoints.

## Demo integration / 2026-12-17

**No replacements passed both tests.** Hell cycles 2 and 3 passed all 13 tour checks. Cycle 2 scored 443/480 targets and 480 exits on tour. Its standalone test missed just one threshold, with 51 too-easy rounds against a maximum of 48. [Scores, profile counts and SHA-256 hashes](demo-benchmark.json).

- **Timing check.** Game base `343d127`, training source `0b61eb3`, QA base `cef6a99`. The QA adapter could act on consecutive physics ticks at a rounding boundary. Use one decision every five 0.02 s ticks in both runtimes. Frozen movement model, 7,200 actions, no weight updates. All eight slow Hell fixtures matched actions, steps, damage and exits. The separate QA player and interactive scene still diverged in four longer trials (including a guards timeout). Two fixed single-worker scene replays agreed on 15/15 outcomes and damage, 13/15 step counts. Run both modes in the demo player and record seeds and order. Local evidence in `release17/{parity,locked,second}.jsonl` and `*-paired.json`.

- **Baseline.** Game `343d127` exports in Windows player `20b8659`. On seeds 600000-600319 the frozen QA agent recorded 3,655 exits, 107 timeouts, 77 deaths and one generation failure (Catacombs 600097). Every state and decision matched Python and ONNX Runtime within 0.00001.
- **Caves.** Append guard count, health, distance, arc and Wardens to the 14 flooded controls. The active export leaves guards off. Swarms, bridges and loot remain. Splash damage stays disabled.
- **Calibration.** Run each setting against all 12 profiles on three seeds from 21000000 + 100 times the level index. [Cycle 1](../demo-settings.json) plus deployed opening settings gave 966/1,080 exits. [Cycle 2](../demo-settings-2.json) added compact dungeons, lighter background combat in Caves and more Hell enemy combinations, 597/612 exits. [Cycle 3](../demo-settings-3.json) varied arena density, swarms and champion health, 742/792 exits. Three extra training seeds (21000303-21000305) for each of 31 Hell settings gave 1,111/1,116 exits. Total 3,600 rounds and 3,162,041 decisions.
- **Training.** Four fresh contextual bandits per cycle, trained on the cumulative tables. Seeds 42, 43 and 44. Adam at 0.003, 15 updates, 24 simulated histories of eight rounds per profile. The model sees only the 20 history features. After cycle 1 missed on beginners, half the Hell histories started with four Catacombs calibration rounds from the same profile. Cycle 3 added the extra seeds and a preference of 0.00001 per row for earlier settings to separate tied scores. Rewards and gates stayed fixed.
- **Validation.** Score updates 5, 10 and 15 on eight unseen seeds per profile from 610000 + 100 times the cycle + 10 times the level index. Reuse a full session only when all eight actions match exactly. All three updates must pass the 13 next goals. Results below are targets out of 96.

| Cycle | Cathedral | Caves | Catacombs | Hell |
|---|---:|---:|---:|---:|
| 1 | 22 / 27 / 32 | 33 / 31 / 32 | 21 / 23 / 21 | 82 / 84 / 85 |
| 2 | 25 / 22 / 22 | 34 / 36 / 33 | 25 / 23 / 24 | 80 / 80 / 80 |
| 3 | 22 / 22 / 24 | 43 / 45 / 40 | 18 / 18 / 19 | 86 / 86 / 86 |

**Hell release tests.** Each selected checkpoint replaced only Hell in a test build. Each run used 480 standalone Hell rounds and 96 full tours including another 480 Hell rounds. Require all 13 final goals in both modes. The first candidate also had an inference mismatch at seed 621219. Two action scores tied at float32 precision. Unity chose row 8 and ONNX Runtime row 7. Keep the scene outcome in the results and reject the checkpoint.

| Candidate | Seeds | Standalone targets / exits | Checks | Tour targets / exits | Checks |
|---|---|---:|---:|---:|---:|
| [Cycle 1, update 15](../../final%20models/trial_demo_hell_c1_u15.onnx) | 621120-621319 | 409 / 479 | 12/13 | 318 / 476 | 7/13 |
| [Cycle 2, update 5](../../final%20models/trial_demo_hell_c2_u5.onnx) | 622120-622319 | 411 / 480 | 12/13 | 443 / 480 | 13/13 |
| [Cycle 3, update 10](../../final%20models/trial_demo_hell_c3_u10.onnx) | 623120-623319 | 399 / 480 | 11/13 | 437 / 480 | 13/13 |

**Deployed combination.** Retested the four original exports on fresh full tours (630160-630319) in Windows player `4577ae1`. In tour order, targets were 139, 83, 58 and 305 out of 480. Exits were 462, 438, 445 and 480. Every level produced distinct layouts. No QA weights changed.

The [runner](../demo_benchmark.py) keeps raw evidence under the QA example's local `runs/pcg/release17` folder. See `base`, `grid1` through `grid3`, `hell-extra`, `cycle1` through `cycle3`, `trial1` through `trial3` and `finalTour`. Replayed interrupted worker batches on identical seeds after Windows file locks and one Unity startup crash. Exclude partial files. The 3,456 validation scores used 2,336 new rounds and 1,120 matching decisions from complete sessions.

## Final Hell model in the Dec17FinalDemo tour / 2026-12-17

**Evaluation, no training.** The tour's Hell slot now uses Kevin's contextual-bandit [PCGHellBandit](../../Assets/DemoModels/PCGHellBandit/README.md) model from `hell-pcg-training` (`d8c157f`) instead of the preliminary PPO model. The bandit keeps the 20-input, 11-output Hell contract and picks one of [five fixed settings](../hell-bandit-actions.json). Its training script, `hell_bandit.py`, stays on `hell-pcg-training` because it needs that branch's `pcg_qa_loop.py`. The player-profile Caves model was added to `final models/` on `hell-pcg-training`.

- Hell-only tour, 6 rounds per bot. Fast bot **6/6** cleared. From round 2 the model chose the hardest setting (Casters, a warden, slower windup, more health): 8 kills and 0-4 damage per round. Slow bot **6/6** cleared on the two-room settings: 2 kills and about 3.5 damage per round, about 110 steps.
- Hell rounds are now much shorter than with the preliminary model, as Kevin's benchmark reports (two rooms in most levels).

## Player-profile Caves model / 2026-12-17

**Completed, run `1217-024830`.** `Training/pcg-caves-profile.yaml`, fresh start, 40 updates, all 14 flooded-Caves actions, 0 generation failures. Published as [PCGCavesProfile](../../Assets/DemoModels/PCGCavesProfile/README.md); the PCG tour now uses it for the Caves.

- Last 5 updates against the first 5: reward **1.93** (1.76), clears **0.90** (0.93), deaths **0.058** (0.035), enemies per level **21.8** (13.9), kills **14.0** (8.7), chests opened **1.7** of 3 (1.3).
- It adapts to reaction time: fewer enemies and swarms and slower enemy windup for slower players (enemies per level from about 25 at 0 s to 16-18 at 1.0 s; action correlations -0.87, -0.94, +0.74). Every profile gets more lava and loot than the authored cave.
- **Weak spot:** 1.0 s players clear less by the end (0.68-0.85, was 0.82-0.90) and do most of the dying.
- ONNX matches the update 40 checkpoint to within `1.2e-7`.
- Caves-only tour, 8 rounds: fast bot **8/8** cleared with 10-29 kills (authored cave: 8/8, 2-11 kills); slow bot **7/8**, 1 death (authored: 6/8, 2 deaths). After the slow bot's death the model eased off (fewer swarms, slower windup, less splash damage). Not yet evaluated on held-out seeds or with keyboard play. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-17-player-profile-caves-model-runspcg1217-024830)

## Flooded Caves and the player-profile Caves contract / 2026-12-17

**Implemented, training started.** The Caves get new [CaveParameters](../../Assets/PCGDungeon/Scripts/Generation/CaveParameters.cs): lava flooding (the cave fills with lava except a chamber around each encounter area and winding land paths between them, a spanning tree plus one loop, so the lava walls the player into room-like chambers), bridges over lava, monster swarms, Imp/Brute/Caster weights, loot chests, and lava splashes (a chance, each time the player steps next to lava, that a telegraphed splash lands there 0.6 s later). [CavesPolicyMapping](../../Assets/PCGDungeon/Scripts/Policy/CavesPolicyMapping.cs) decodes 14 actions around [CavesSettings](../../Assets/PCGDungeon/Settings/CavesSettings.asset), which is now flooded by default (lava 0.85, 2 bridges, 1 swarm of 4, 3 chests, 15% splash chance), rolls 0-2 enemies per area (was 0-1) and uses the three-monster mix. With flooding at 0 the old caves are unchanged. The tour now passes the 20-feature profile to the Caves slot, like the other levels; Kevin's two-preference model ([PCGCaves](../../Assets/DemoModels/PCGCaves/README.md)) and its decoder are kept but no longer used by the tour.

- Layout check (`CavesLayoutCheck`, no Play Mode): **0/3,100** layouts failed (authored, every action at -1 and +1, random actions; 100 seeds each). Lava covers **0.47** of the cave at the authored settings (0.29-0.53 across the lava action; 0.23 before the larger flooded caves and winding paths), and the spawn-to-exit route is **47** tiles (36 unflooded).
- Tour bots, 8 authored flooded Caves rounds each: fast bot **8/8** cleared, 2-11 kills, 0 damage; slow bot **6/8**, 6-14 kills, 3-7 damage, 2 deaths.
- Pre-training check (`Training/caves_precheck.py`, image `qa-caves:profile` from `8240ed9`, 36 levels): easy **12/12** cleared (3 kills), authored **11/12** (1 slow-player timeout, 10 kills, 2.2 chests), hard **7/12** (5 deaths, all 0.6 s and 1.0 s players; 17 kills, 35 enemies). No generation failures. Splashes started about 4 times per level but hit the QA agent only 0.1-0.5 times: it usually walks off the marked tile in time.
- Training: `Training/pcg-caves-profile.yaml`, fresh start, all 14 actions, reward v3 with the per-player band, kills up to 20 and chests opened up to 3 (weight 0.5).

## Catacombs Phase 2 with the per-player damage band / 2026-12-17

**Completed, run `1216-211048`.** Resumed from Catacombs Phase 2 (`1216-035159`, update 40) with the same players, actions, trial and image (`qa-catacombs:phase2`). The reward's damage band now scales with the player profile as in Cathedral Phase 2 (0.4 + 0.6 × skill). Config `Training/pcg-catacombs-phase2-band.yaml`, 40 updates.

- Last 5 updates against Phase 2's last 5: training clears **0.92** (0.90), deaths **0.006** (0.008), median steps to clear **3003** (3310). The rewards differ, so they are not compared.
- The model pushes harder for fast-reaction players: about **9.9** enemies per level at 0 s reaction (8.6) and larger arena fights. Arena enemies now follow reaction time (action correlation **-0.92**, was -0.42); enemy count **-0.93** (was -0.88).
- **The band did not raise damage for fast-reaction players** (still about 0.4). The QA agent at 0 s reaction is rarely hit by any level the seven trained actions can make; more pressure needs a new control such as enemy windup.
- 33 generation failures over the run (30 key layouts, 3 other), the same count as Phase 2. The gains are small and may be within training noise; not yet evaluated on held-out seeds.
- The ONNX export matches the update 40 checkpoint to within `1.8e-7` on 30 random player states. Published as [PCGCatacombsBand](https://github.com/chlsey/kawaii-power-little-adventure/tree/final-demo/Assets/DemoModels/PCGCatacombsBand) on `final-demo`, where the PCG tour demo uses it. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-17-catacombs-phase-2-with-the-per-player-damage-band-runspcg1216-211048)

## PCG tour demo with all four models / 2026-12-17

**Evaluation, no training.** [Dec17FinalDemo](../../Assets/Scenes/Dec17FinalDemo.README.md) (branch `final-demo`) plays 5 rounds each of the Cathedral, Caves, Catacombs and Hell with one shared player profile. The Caves model reads two preferences, which `PcgTourDemo.CavePreferences` derives from the profile by a hand-written rule (navigation from move rate and missed clears, combat from hit rate and health at exit, both scaled by history). Three 20-round bot tours, full-game QA agent:

| Tour | Cleared | Caves preferences (navigation / combat) | Caves settings chosen |
| --- | --- | --- | --- |
| Slow bot only | 20/20 | -0.66 to -0.73 / -0.22 to -0.85 | 1 pool, 0 rivers, 3 erosion passes, enemies x0.35-0.83, windup x1.06-1.23 |
| Fast bot only | 20/20 | +0.94 to +1.00 / +1.00 | 4 pools, 3 rivers, required 1-tile bridge, enemies x2.1, windup x0.81 |
| Alternating | 16/20 | -0.41 to +0.26 / -0.95 to +0.04 | 1-3 pools, 1-2 rivers, no required bridge, enemies x0.18-1.11 |

- Every Caves round was cleared. The four deaths were slow-bot rounds in the Cathedral, Catacombs and Hell on the alternating tour, whose profile mixes both players; the alternating tour of 2026-12-16 (before the Caves model) cleared 20/20, so this is within seed variance.
- The preference rule is not trained, and no model was trained on a history built on other levels.

## Caves PPO / 2026-12-17 UTC

**Completed.** Fresh PPO on game `36d450d` plus the [trainer](../pcg_caves.py) and [decoder](../../Assets/PCGDungeon/Scripts/Policy/CavePolicyMapping.cs). Nine combinations of explicit navigation and combat preferences (-1, 0, 1) drive three actions for lava, crossings and enemies. Fixed full-game QA played every candidate in Unity. No player history or QA weight updates.

- Seed 495, 14 updates of 18 one-step episodes, training seeds 951000–951251. Two 32-unit layers, learning rate 0.004, 8 epochs, gamma 0, initial log standard deviation -0.7. Each level allows 7,200 actions.
- Clears earn 1 plus up to 2 for matching lava tiles, required crossings and kills, discounted for high damage and slow clears. Death or falling earns -0.5, invalid generation -1 and timeout 0.
- QA cleared **252/252** training episodes. Mean reward rose from 2.108 on the first batch to 2.486 on the last. On seeds 961000–961035, update 14 and the defaults each cleared **36/36**. Fit was **80.0% vs 59.5%**, but update 14 skipped the required bridge when both preferences were high. [Local run](../../Logs/pcg-caves/20261216-215938/evaluation.json)
- Retained update 8 (144 training episodes), the last checkpoint matching all nine bridge preferences. On fresh seeds 971000–971035 both policies cleared **36/36**. Fit improved from **59.1% to 81.8%**, with gains on 30/36 pairs. Low, medium and high navigation averaged 2.0, 19.8 and 55.9 lava tiles. Combat averaged 1.2, 2.0 and 7.8 kills against targets of 0, 4 and 8. ONNX actions matched PPO within 1.8e-7. [Evaluation](../../Assets/DemoModels/PCGCaves/evaluation.json) · [Local episodes](../../Logs/pcg-caves/20261216-220606/scores.jsonl)

- Replaying update 8 in the Unity scene on 961000–961035 gave **36/36** clears and **82.9%** fit against update 14's **80.0%** on the same seeds. [Unity replay (local)](../../Logs/pcg-caves/20261216-220606/unity-policy/episodes.jsonl)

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
- Next: an evaluation that plays each profile's mean action on held-out seeds, and a higher `kills_max` or a reward for extra waves and boss rooms for fast players before a longer run. A stronger death penalty and a softer room-count skew are not needed. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/pcg-phase2-training/docs/pcg-train-log.md#2026-12-16-hell-floor-check-for-the-slowest-players)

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
- **33** generation failures over the run, all key layouts that did not fit (first recorded as 21; corrected 2026-12-17).
- The ONNX export matches the update 40 checkpoint to within `9e-8` on 30 random player states. Not yet evaluated on held-out seeds. [Run report](https://github.com/kcccr123/rein-powered-QA-framework/blob/71e3573/docs/pcg-train-log.md#2026-12-16-catacombs-phase-2-full-game-qa-agent)

## Caves generation controls / 2026-12-16

**Implemented, training result pending.** The previous bridge was optional on all 100 layouts from seeds 925000–925099. Removing it increased the shortest floor route on only one seed, by two tiles. Each episode can now override a copy of the [Caves settings](../../Assets/PCGDungeon/Settings/CavesSettings.asset) through [PcgGenerationParameters.Caves](../../Assets/PCGDungeon/Scripts/Generation/PcgGenerationParameters.cs). No optimizer, player-profile mapping or ONNX contract changed.

- [Controls](../../Assets/PCGDungeon/Scripts/Generation/CaveParameters.cs) cover erosion, pool and river counts, optional river length, bridge width, a required crossing, enemy count and attack windup. The first required river spans the cave walls. Its bridge must reconnect the entire floor, and removing the bridge must separate spawn and exit. Requiring a crossing with zero rivers rejects the layout.
- Replayed the 100 seeds with the recorded encounter counts on 64 × 64 maps. Default floor, lava, bridge and encounter positions matched **100/100** original layouts. With one required bridge at widths 1, 2 and 3, each sweep produced **100/100** connected layouts and removing the bridge cut off the exit in **100/100**. The one-tile version also passed the [Unity gameplay replay](../../Logs/qa-updated-levels/cave-profile-required/summary.json) on all 100 seeds.
- Four pools plus three fixed 14-tile optional rivers initially generated only **7/100** layouts. The [generator](../../Assets/PCGDungeon/Scripts/Generation/CaveLayout.cs) now bounds the optional length controls and tries more placements for long or multiple rivers. With four pools, three rivers and the highest length settings (8–12 tiles), all **100/100** layouts were connected with optional crossings and **100/100** with a required three-tile-wide crossing. These are layout checks, separate from gameplay clears.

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

The new QA gameplay agent cleared 100/100 held-out Catacombs layouts with sealed levers and both arena variants under the authored benchmark profile. Phase 2 training with this agent is done for the Catacombs and the Cathedral, and a preliminary Hell model is trained (entries above). Held-out evaluation of these models, with each profile's mean action instead of sampled actions, is pending. [QA results](qa-player.md#current-position)
