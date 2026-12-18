# Final models

**Dec17FinalDemo** uses four PCG models and one frozen QA agent. The [scene guide](../Assets/Scenes/Dec17FinalDemo.README.md) covers play and evaluation.

## 1. Training goals and success criteria

| Agent | What counts as success |
|---|---|
| Full-game QA | Clear ≥95 of 100 unseen seeds **per level**. Collect every key, solve every puzzle, clear every arena and use the exit within 7,200 actions. Failed generation counts as a miss. |
| Room count and layout | Generate a valid level matching every requested dimension exactly. |
| Caves preferences | Clear the cave and match the requested lava coverage, bridge requirement and kills. Compare fit with authored defaults on the same seeds. |
| All four demo levels | Generate a level that QA exits within 3,400 steps while taking damage inside the profile's target range. Meet every threshold in section 3. |

- **Caves fit** weights lava tiles 35%, bridge agreement 15% and kills 50%. Lava and kill credit fall linearly to zero at errors of 48 tiles and 8 kills.
- **Shared profiles** combine reaction delays of 0, 0.3, 0.6 and 1 second with movement speeds of 100%, 75% and 50%. Only the simulator and scorer see the profile.
- **Shared pressure** equals 1 from `2s` to `6s` damage and tapers linearly to zero at 0 and `9s`. Here `s = 0.4 + 0.6 × (0.7 × (1 − delay) + 0.3 × (speed − 0.5) / 0.5)`, with speed as a fraction. Failed clears score zero.
- A timely clear below the range is too easy. One above it is too hard. Late clears count separately. The trial stops at 7,200 actions.

## 2. Training loop

Player inputs → PCG settings → Unity level → QA playthrough → Score → Update PCG → Repeat

```text
+---------------+    +--------------+    +-------------+    +----------------+
| Player inputs |--->| PCG settings |--->| Unity level |--->| QA playthrough |
+---------------+    +--------------+    +-------------+    +----------------+
       ^                                                            |
       |             +--------------+    +-------------+            |
       +-------------|  Update PCG  |<---|    Score    |<-----------+
                     +--------------+    +-------------+
                            |
                            v
                  Validate on unseen seeds
                            |
                            v
                  Select and test the ONNX
```

- **QA stays frozen.** [cathedral_waypoint_mean.onnx](cathedral_waypoint_mean.onnx) maps 134 observations to two movement outputs. The game handles route planning, combat, puzzles and interactions. The room and layout tests score Unity's output directly.
- **PPO** updates the generator policy from sampled settings and rewards. The original Caves model uses explicit preferences. The other gameplay policies summarize the last four rounds.
- **Original Hell** uses a contextual bandit. It learns from 4,080 recorded QA trials, estimates the player profile and chooses the highest-scoring of five settings. A clear earns 1 plus pressure. Only on-target clears earn 2 extra points and up to 0.5 for 60 kills.
- **Archived Caves guards** uses the same bandit reward. It learned two guard formations from 288 QA trials. Updates 5, 10 and 15 each hit 92/96 targets on seeds 886000–886007. Update 5 won the tie.
- **Original Hell validation** runs deterministic predictions every five updates on eight unseen seeds per profile. Updates 5, 10 and 15 scored 90, 91 and 91 of 96 on target. Update 10 went to the final test.

## 3. Final results

### Dec17FinalDemo at 10 Hz

**The demo keeps its four original models.** Hell cycles 2 and 3 passed all 13 tour checks. Cycle 2 came closest to release. It had 51 too-easy standalone rounds, three above the limit. The other levels missed the validation goals.

Each test runs all 12 profiles. Standalone uses five 8-round sessions per level. Tour uses eight 20-round sessions with one history across levels. The recheck uses 160 fresh seeds. Layouts count distinct floor maps in that recheck.

| Active model | Standalone targets | Tour targets | Recheck targets | Recheck exits | Layouts |
|---|---:|---:|---:|---:|---:|
| Cathedral | 161/480 (33.5%) | 152/480 (31.7%) | 139/480 (29.0%) | 462/480 | 362 |
| Caves | 77/480 (16.0%) | 78/480 (16.2%) | 83/480 (17.3%) | 438/480 | 323 |
| Catacombs | 61/480 (12.7%) | 58/480 (12.1%) | 58/480 (12.1%) | 445/480 | 452 |
| Hell | 349/480 (72.7%) | 289/480 (60.2%) | 305/480 (63.5%) | 480/480 | 19 |

| Hell candidate | Standalone targets | Checks | Tour targets | Checks |
|---|---:|---:|---:|---:|
| [Cycle 1](trial_demo_hell_c1_u15.onnx) | 409/480 (85.2%) | 12/13 | 318/480 (66.2%) | 7/13 |
| [Cycle 2](trial_demo_hell_c2_u5.onnx) | 411/480 (85.6%) | 12/13 | 443/480 (92.3%) | 13/13 |
| [Cycle 3](trial_demo_hell_c3_u10.onnx) | 399/480 (83.1%) | 11/13 | 437/480 (91.0%) | 13/13 |

A candidate needs all next goals at updates 5, 10 and 15, then all final goals in both modes. Unity and ONNX Runtime must agree. The first Hell candidate had one disagreement on a tied score. Cycle 3 missed the intermediate and minimum profile targets in standalone play.

[Training log](../Training/changelog/pcg.md#demo-integration--2026-12-17) and [per-profile results](../Training/changelog/demo-benchmark.json).

### Earlier held-out tests

These runs predate the 10 Hz clock fix. Caves guards used a separate nine-output generator with no scattered enemies. The flooded tour uses a different mapping.

| Test | Result |
|---|---|
| Full-game QA | Cathedral 99/100, Caves 100/100, Catacombs 100/100, Hell 100/100. One Cathedral exit timeout. |
| Room count | 40/40 valid, 15/40 exact. Mean absolute error 0.75 rooms vs 2.725 for random settings. |
| Layout | 200/200 valid and exact on all three controls vs 2/200 random. |
| Caves guards, update 5 | 462/480 on target and 480/480 cleared. All 15 expert opening rounds were too easy. After the opener, 102/105 expert rounds were on target. |
| Caves preferences, update 8 | 36/36 clears for both policies on seeds 971000–971035. Fit rose from 59.1% to 81.8%. All nine preference pairs matched the bridge requirement. |
| Hell, update 10 | 435/480 on target on the original seeds vs 199/480 for preliminary PPO. On fresh seeds, 440/480 on target and 480/480 cleared. |

### Shared difficulty goals and earlier benchmarks

Each benchmark runs 12 profiles × 5 new sessions × 8 rounds. Hell used seeds 892000–892039 and 894000–894039. The [Caves diagnostic](../Training/changelog/caves-history-diagnostic.json) used 896000–896039 after all three validation checkpoints missed the next goals. The [Caves guards benchmark](../Training/changelog/caves-guards-benchmark.json) used 895000–895039.

| Metric | Next goal | Final goal | Hell original seeds | Hell fresh seeds | Caves diagnostic | Caves guards |
|---|---:|---:|---:|---:|---:|---:|
| On target | ≥60% | ≥80% | 90.6% | 91.7% | 38.3% | 96.25% |
| Clear rate | ≥97% | ≥98% | 100% | 100% | 100% | 100% |
| Lowest profile clear rate | ≥95% | ≥95% | 100% | 100% | 100% | 100% |
| Mean pressure | ≥0.75 | ≥0.85 | 0.932 | 0.942 | 0.516 | 0.968 |
| Too easy | ≤20% | ≤10% | 7.5% | 6.0% | 52.7% | 3.1% |
| Too hard | ≤20% | ≤10% | 1.9% | 2.3% | 8.3% | 0.4% |
| Generation success | 100% | 100% | 100% | 100% | 100% | 100% |
| Timeouts | ≤1% | ≤1% | 0% | 0% | 0% | 0% |
| Expert on target (0 s) | ≥65% | ≥80% | 85.8% | 88.3% | 0.0% | 85.0% |
| Skilled on target (0.3 s) | ≥65% | ≥80% | 85.0% | 89.2% | 40.0% | 100% |
| Intermediate on target (0.6 s) | ≥60% | ≥80% | 96.7% | 95.8% | 55.8% | 100% |
| Beginner on target (1 s) | ≥50% | ≥80% | 95.0% | 93.3% | 57.5% | 100% |
| Lowest profile on target | ≥40% | ≥70% | 75.0% | 82.5% | 0.0% | 82.5% |

- **Caves combat** stays at the entrance. Everyone starts with one Warden. Only experts switched to two Wardens and two Casters from round two. Both settings disable scattered enemies. One clear missed the time target.
- **Hell opening rounds.** On fresh seeds, 36/60 opening rounds hit the target vs 404/420 later rounds.
- **Hell levels got shorter.** On the original seeds, median clear time fell from 464 to 101 steps. The model chose two rooms in 338/480 cases. These tests measure simulated play.

### Training results only

| PCG model | Training clears | Finding |
|---|---:|---|
| Catacombs original | 95% at update 40 | Extra keys paid off for every profile. |
| Catacombs Phase 1 | 79–88% over the last 10 updates | Fast players received more arenas. |
| Catacombs Phase 2 | 90% over the last 5 updates | 33 generation failures across the run. |
| Catacombs Band | 92% over the last 5 updates | 33 generation failures. Instant-reaction players still took about 0.4 damage. |
| Cathedral Phase 2 | 95% over the last 5 updates | Fast players faced 8.4–9.9 enemies vs 2.7–3.4 for beginners. |
| Flooded Caves profile | 90% over the last 5 updates | 0 s players faced about 25 enemies vs 16–18 for 1 s players. 1 s players cleared 68–85%. |

[QA record](../Training/changelog/qa-player.md) · [Hell benchmarks](../Training/changelog/hell-benchmark.csv) · [Catacombs and Cathedral runs](https://github.com/chlsey/kawaii-power-little-adventure/blob/1e35f70eaa1b4fb3c9b0e6c487df6bc16af253b9/Training/changelog/pcg.md) · [Caves run](https://github.com/chlsey/kawaii-power-little-adventure/blob/4d2904d5f8b119b3468c7b193c0cbe8fd7928790/Training/changelog/pcg.md)

## 4. PCG inputs and generation parameters

All exports take float32 `obs` and return float32 `actions`. Shapes below include the batch dimension. Indices start at 0. Unity supplies the seed separately. **Bold** marks the active tour models. Files prefixed `trial_` are comparison checkpoints.

| ONNX | Input shape and source | Output shape and controls | Role or result |
|---|---|---|---|
| [pcg_room_count.onnx](pcg_room_count.onnx) | [1, 1] target | [1, 1] layout 0 | Count only |
| [pcg_layout.onnx](pcg_layout.onnx) | [1, 3] targets | [1, 3] layout 0–2 | Count and size |
| [pcg_caves_guards.onnx](pcg_caves_guards.onnx) | [1, 20] history | [1, 9] Caves 0–8 | Bandit update 5, 13/13 goals. |
| [trial_caves_history.onnx](trial_caves_history.onnx) | [1, 20] history | [1, 4] Caves 0–3 | Bandit update 5, below target. |
| [pcg_caves.onnx](pcg_caves.onnx) | [1, 2] preferences | [1, 3] Caves 0–2 | Update 8 |
| [trial_caves_215938.onnx](trial_caves_215938.onnx) | [1, 2] preferences | [1, 3] Caves 0–2 | Update 14, 36/36 clears, 80.0% fit. Missed the high/high bridge. |
| **[pcg_caves_profile.onnx](pcg_caves_profile.onnx)** | [1, 20] history | [1, 14] flooded Caves 0–13 | Player-profile model for the flooded Caves on `final-demo`, run `1217-024830` update 40. Training only: 90% clears over the last 5 updates. Used by the `Dec17FinalDemo` tour. |
| [pcg_catacombs.onnx](pcg_catacombs.onnx) | [1, 4] legacy history | [1, 5] dungeon 0–4 | Original runtime |
| [pcg_catacombs_phase1.onnx](pcg_catacombs_phase1.onnx) | [1, 20] history | [1, 7] dungeon 0–6 | Basic arenas, no puzzles |
| [pcg_catacombs_phase2.onnx](pcg_catacombs_phase2.onnx) | [1, 20] history | [1, 7] dungeon 0–6 | Fixed damage range |
| **[pcg_catacombs_band.onnx](pcg_catacombs_band.onnx)** | [1, 20] history | [1, 7] dungeon 0–6 | Profile-scaled damage range |
| **[pcg_cathedral_phase2.onnx](pcg_cathedral_phase2.onnx)** | [1, 20] history | [1, 7] dungeon 0–6 | Profile-scaled damage range |
| [pcg_hell_prelim.onnx](pcg_hell_prelim.onnx) | [1, 20] history | [1, 11] Hell 0–10 | PPO baseline, 478/480 clears |
| [trial_hell_kill60.onnx](trial_hell_kill60.onnx) | [1, 20] history | [1, 11] Hell 0–10 | PPO, 192/480 on target, 458/480 clears |
| [trial_hell_bandit1_u05.onnx](trial_hell_bandit1_u05.onnx) | [1, 20] history | [1, 11] Hell 0–10 | 16 settings, 87/96 validation, 419/480 on target on new seeds |
| [trial_hell_bandit1_u10.onnx](trial_hell_bandit1_u10.onnx) | [1, 20] history | [1, 11] Hell 0–10 | 16 settings, 86/96 validation |
| [trial_hell_bandit1_u15.onnx](trial_hell_bandit1_u15.onnx) | [1, 20] history | [1, 11] Hell 0–10 | 16 settings, 83/96 validation |
| [trial_hell_bandit2_u05.onnx](trial_hell_bandit2_u05.onnx) | [1, 20] history | [1, 11] Hell 0–10 | 5 settings, 90/96 validation |
| **[pcg_hell_bandit.onnx](pcg_hell_bandit.onnx)** | [1, 20] history | [1, 11] Hell 0–10 | 5 settings, update 10, 91/96 validation |
| [trial_demo_cathedral_c1_u15.onnx](trial_demo_cathedral_c1_u15.onnx) | [1, 20] history | [1, 7] dungeon 0 to 6 | Cycle 1, update 15. 32/96 validation targets. |
| [trial_demo_caves_c3_u10.onnx](trial_demo_caves_c3_u10.onnx) | [1, 20] history | [1, 19] flooded Caves 0 to 18 | Cycle 3, update 10. 45/96 validation targets. |
| [trial_demo_catacombs_c2_u5.onnx](trial_demo_catacombs_c2_u5.onnx) | [1, 20] history | [1, 7] dungeon 0 to 6 | Cycle 2, update 5. 25/96 validation targets. |
| [trial_demo_hell_c1_u15.onnx](trial_demo_hell_c1_u15.onnx) | [1, 20] history | [1, 11] Hell 0 to 10 | Cycle 1, update 15. 85/96 validation targets. |
| [trial_demo_hell_c2_u5.onnx](trial_demo_hell_c2_u5.onnx) | [1, 20] history | [1, 11] Hell 0 to 10 | Cycle 2, update 5. 80/96 validation targets. |
| [trial_demo_hell_c3_u10.onnx](trial_demo_hell_c3_u10.onnx) | [1, 20] history | [1, 11] Hell 0 to 10 | Cycle 3, update 10. 86/96 validation targets. |
| [trial_hell_bandit2_u15.onnx](trial_hell_bandit2_u15.onnx) | [1, 20] history | [1, 11] Hell 0–10 | 5 settings, 91/96 validation |

### Inputs in tensor order

| Source | Index | Value |
|---|---:|---|
| Layout targets | 0, 1, 2 | Room count 8–15, regular room width 8–12 tiles, height 8–12 tiles. Map each range linearly to [−1, 1]. |
| Caves preferences | 0 | Navigation −1 / 0 / +1 targets 0 / 24 / 48 lava tiles. High requires a bridge. |
| Caves preferences | 1 | Combat −1 / 0 / +1 targets 0 / 4 / 8 kills. |
| Legacy history | 0–3 | Median movement rate, damage per attack started, clear rate, rounds available / 4. |
| History | 0–3 | Median speed / full speed, damage taken / threatened, kills / enemies engaged, enemies engaged / seen. |
| History | 4–7 | Rooms visited / total, chests opened / total, shortest objective path / distance walked, puzzle par time / time spent. |
| History | 8–10 | Health fraction on exit, non-key pickups collected / available, arenas cleared / entered. |
| History | 11–14 | Share of deaths in arenas, hallways, puzzle rooms and exit rooms, in order. |
| History | 15 | Fraction of rounds that reached the exit. |
| History | 16–18 | Hit, kill and clear rate trends. Compare newer and older halves. Fewer hits, more kills and more clears are positive. |
| History | 19 | Rounds available / 4. |

Use up to four rounds. Map rates to `2 × clamp(rate, 0, 1) − 1`. Clip trends to [−1, 1]. Missing observations are 0. A new player starts with zeros and a final history value of −1.

### Outputs in tensor order

Each row uses its own action `a` clipped to [−1, 1]. `B` is the authored value for that parameter. Round counts and tile sizes to integers. Unity applies layout constraints after decoding.

| Controls | Index | Parameter | Unity decoding |
|---|---:|---|---|
| Layout | 0 | Room count | 8 + round(3.5 × (a + 1)) |
| Layout | 1, 2 | Width, height | 8 + round(2 × (a + 1)) tiles each |
| Caves | 0 | Erosion passes, lava pools | B + round(2 × max(−a, 0)), B + round(2a). Both 0–4. |
| Caves | 0 | Rivers, minimum and maximum length | Rivers B + round(a + max(a, 0)), 0–3. Add round(2a) to both lengths. Minimum 5–8, maximum from minimum to 12. |
| Caves | 1 | Bridge requirement, width | Require above 0.35, disable below −0.35, otherwise keep B. Require at least one river with a bridge. Width B − round(2a), 1–3. |
| Caves | 2 | Enemy count scale | B × (1 + a + max(a, 0)), 0–3. Only the preference models also set windup to B × (1 − 0.35a), 0.25–2. |
| Caves history | 3 | Windup scale | B × max(0.25, 1 + a), clamped to 0.25–2. |
| Flooded Caves | 0 | Lava share | B + 0.35a, 0.2 to 1 |
| Flooded Caves | 1, 2, 3 | Chamber radius, path width, bridges | B + 1.5a, B + a, B + 2a. Ranges 2 to 5, 1 to 3, 0 to 6. |
| Flooded Caves | 4 | Enemy count scale | B times 2^a, 0 to 3 |
| Flooded Caves | 5, 6 | Swarm count, size | B + 2a, B + 2.5a. Ranges 0 to 6 and 2 to 8. |
| Flooded Caves | 7, 8, 9 | Imp, Brute, Caster weights | B times (1 + a), 0 to 2 |
| Flooded Caves | 10, 11 | Windup, loot | B times (1 + 0.4a), 0.5 to 2. B + 3a, 0 to 8 chests. |
| Flooded Caves | 12, 13 | Splash chance, damage | Inactive in the demo |
| Flooded Caves | 14 to 18 | Optional entrance | Same five controls as archived Caves guards 4 to 8 below |
| Caves guards | 4 | Entrance guards | round(5a), 0–5. Positive counts open a seven-tile radius around spawn. |
| Caves guards | 5 | Guard health | round(3 + 3a), 1–6 HP. Wardens get four times this amount. |
| Caves guards | 6 | Distance from spawn | 5 + 2a, 3–6 tiles. |
| Caves guards | 7 | Formation arc | 180 + 120a, 60–300 degrees. |
| Caves guards | 8 | Wardens | round(2a), 0–2, capped by guard count. Ember Casters fill the remaining positions. |
| Dungeon | 0, 1 | Grid width, height | B × (1 + 0.3a) per axis, subject to minimum layout size. |
| Dungeon | 2 | Room size | B × (1 + 0.4a). Catacombs changes maximum room size. Cathedral changes each bud size, minimum 2. |
| Dungeon | 3 | Exit keys | B + 2a, minimum 1 |
| Dungeon | 4 | Enemy count scale | B × (1 + 0.75a) |
| Dungeon | 5 | Arena rooms | B + 3a, 0–3 |
| Dungeon | 6 | Enemies per arena | 2 + a, 1–3. Zero keeps the authored range. |
| Hell | 0 | Rooms | 4 + 4a³, 2–8 |
| Hell | 1 | Waves per room | 1 + 3 × max(a, 0), 1–4 |
| Hell | 2 | Enemies per wave | 2 + 3a, 1–5. Zero keeps random 1–3. |
| Hell | 3, 4, 5 | Imp, Brute, Caster weights | 1 + a each. Three zero actions keep the rotation. Three −1 actions give equal weights. |
| Hell | 6 | Warden rooms | 1 + 2 × max(a, 0), capped at rooms − 1 |
| Hell | 7, 8 | Windup, health scales | B × (1 + 0.4a), B × (1 + 0.5a) |
| Hell | 9 | Cover crates per room | 4 + 2a, clamped to 0–6 |
| Hell | 10 | Minimum and maximum room size | B × (1 + 0.2a) for both, minimum 6 tiles |

- **Dungeon setup** uses two lever rooms, champion arenas and equal monster weights for Phase 2 and Band. Cathedral also gates the exit with keys. The original Catacombs model needs the older five-output runner.
- **Flooded Caves** keeps the first 14 controls in place. Older models leave the five entrance controls off. The separate nine-output guards model cannot run in this slot.
- **Hell PPO** varies all 11 controls independently. Each bandit selects one complete row from its embedded table.

### Original Hell settings

The [five action vectors](../Training/hell-bandit-actions.json) below follow the output order above. Values are normalized before Unity decodes them.

| Rooms | Waves | Enemies | Imp | Brute | Caster | Warden | Windup | Health | Crates | Size |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| -0.92 | 0 | -0.45 | -1 | 1 | -1 | 0 | 0.5 | -0.1 | -1 | -1 |
| -0.92 | 0 | -0.45 | 1 | -1 | -1 | 0 | -1 | -0.1 | -1 | -1 |
| -0.63 | 0 | 0.03 | -1 | -1 | 1 | 0.5 | 0.25 | 0.15 | -1 | -1 |
| -0.63 | 0 | 0.03 | -1 | -1 | 1 | 0.5 | 0.9 | 0.9 | -1 | -1 |
| 0 | 0 | 0.03 | -1 | -1 | 1 | 1 | 0.9 | 0.9 | -1 | -1 |
