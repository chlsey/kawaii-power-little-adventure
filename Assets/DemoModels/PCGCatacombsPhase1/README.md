# Catacombs PCG model, curriculum phase 1

**Latest Catacombs PCG export.** [Download the Phase 1 ONNX](pcg_catacombs_phase1.onnx), trained on December 12, 2026.

This export requires the 20-input, seven-output contract from `pcg-training-loop-mac` at game commit
`d73f2d2`, plus the sealed-room runtime from `catacombs-sealed-rooms` at `b20a52f`.
The `catacomb-demo` branch includes those components and uses this model in its
[player-conditioned demo](../../Scenes/PlayerConditionedDemo.README.md).
The four-input, five-output runtime on `main` at `5004487` still pairs with the
[December 10 legacy export](../PCGCatacombs/README.md).

`pcg_catacombs_phase1.onnx` picks Catacombs generation settings, including arenas, from a 20-number summary of the
player's last few rounds. It was trained with PPO against simulated players (the QA agent with slowed reactions
and movement) on 2026-12-12, run `1212-110518`, update 40 of 40. Training notes: `docs/pcg-train-log.md` in the
rein-powered-QA-framework repo, section "Phase 1 retrain with a bigger arena reward".

## Run the demo

Open **Assets/Scenes/PlayerConditionedDemo.unity** on `catacomb-demo` and press **Play**.
The scene already references this ONNX through `RlModelRunner` and `CatacombsPolicyRunner`;
no model assignment or Python process is needed. Keyboard player mode is enabled immediately.

- WASD moves, Space attacks, E interacts/picks up keys/uses the exit, and Q blocks with a shield.
- Clearing, dying, timing out or abandoning a round records the played round. Select **Start next round**
  to generate another Catacombs level from the updated player profile.
- Lifetime totals include all recorded rounds; the model summarizes the last four rounds.
- One scrollable panel displays equipment, gameplay stats, session totals and generation settings.
- **New player - reset saved statistics** starts a fresh history between rounds.

`CatacombsRoundTracker` collects movement, threatened damage, combat, exploration, chests/items,
objective paths, arena outcomes and death locations. The shared `CatacombsPlayerState` computes
normalization, pooled rates and trends. Puzzle inputs remain unknown because Phase 1 disables puzzles.
Zero-step rounds and failed generation do not enter player history.

Profiles and session totals are saved under `Application.persistentDataPath` in
`player-conditioned-demo-phase1-v2.json`. The separate file preserves old four-feature saves;
the additional Phase 1 measurements cannot be reconstructed from them. Health and equipment reset each round.

The model bytes retain the checksum below. Its `.onnx.meta` uses the installed ONNX importer's script GUID;
its own asset GUID stays unchanged so the scene reference remains valid.

## Phase 1 setup

The QA agent could not pull levers or fight the new monsters in this training run, so the model was trained with:

- puzzle rooms off;
- monster weights 0 and windup scale 1;
- arenas spawning the original Enemy at 7 HP (`ArenaBasicEnemies`).

The demo's separate `PlayerConditionedDemoSettings.asset` matches this setup, including the Hell arena
barrier/cover assets. The model chooses optional arenas and their enemy counts. Puzzles and monster mix
remain off to match training, even though the imported generator supports them.

Phase 2 training is planned to continue from `final_model.zip` once the QA agent can handle monsters and puzzles.

## Contract

- **Input:** float32 `obs`, shape `[1, 20]`, from the Phase 1 `CatacombsPlayerState.Observe()` on the training and demo branches.
  - Every value is in `[-1, 1]`. A rate maps `[0, 1]` to `[-1, 1]`.
  - A feature with no data is 0. A new player is all zeros except history, which is -1.
- **Input features, in order:**
  1. move rate: distance per step / full-speed distance;
  2. hit rate: damage taken / damage threatened by enemy attacks started;
  3. kill rate: enemies killed / enemies that engaged the player;
  4. fight rate: enemies engaged / enemies seen;
  5. exploration: rooms visited / rooms;
  6. chest rate: chests opened / chests;
  7. path efficiency: shortest route through the objectives reached / distance walked;
  8. puzzle speed: puzzle par time / time spent in puzzle rooms;
  9. health at exit: health left / max health, on cleared levels;
  10. item use: pickups collected (not keys) / pickups available;
  11. arena clear: arenas cleared / arenas entered;
  12-15. share of deaths in an arena, a hallway, a puzzle room and the exit room;
  16. clear rate: share of rounds that reached the exit;
  17-19. trends in hit, kill and clear rate (newer half of the window vs older half, positive = better);
  20. history: how many of the last 4 rounds exist.
- **Output:** float32 `actions`, shape `[1, 7]`, clipped to `[-1, 1]`, in this order: grid width, grid height,
  max room size, exit key count, enemy count, arena room count, arena enemies.
  - `CatacombsPolicyMapping.ExpandTrained` places them at action indices 0, 1, 2, 8, 9, 10 and 11, and leaves the
    other actions at 0 (the settings asset's value).
  - Arena count: 0 or below keeps none, then 1 from +0.17, 2 from +0.5, 3 from +0.83.
  - Arena enemies: 1 below -0.5, 2 around 0, 3 above +0.5.
- **Format:** ONNX opset 15. SHA-256: `32B8846FFF9301810C48AD258B341229BF7FA45564110C50817BF4D3294D5C78`.
  - The output matches the checkpoint's deterministic action to within 9e-8 on 30 test states. This was checked
    with the ONNX reference evaluator, not in Unity.
  - A new player gets 1 arena with 2 enemies; the other outputs stay close to the settings asset's level.
- **Other files:** `final_model.zip` is the SB3 checkpoint, which training can resume from. `training-config.yaml`
  is the run's config.

## What it learned

Average over updates 36-40, per level, by simulated reaction time:

| Reaction | Arenas placed | Arenas cleared | Enemies |
|---|---|---|---|
| 0 s | 1.5-1.8 | 0.7-1.0 | about 12 |
| 0.3 s | 1.2-1.5 | 0.3-0.7 | about 12 |
| 0.6 s | 0.0-0.2 | about 0.05 | 8-11 |
| 1.0 s | 0.1-0.6 | about 0.1 | 3-8 |

- Clear rate was 0.79-0.88 and the death rate 0-0.06 over the last 10 updates.
- **Arenas often go unentered.** The QA agent skips arenas that don't block a key, so fast players enter about 1 of
  their 1.6.
- **Not all inputs mean much yet.** The simulated players differ only in reaction and speed, so fight rate,
  exploration, chests, items and path vary only incidentally. Puzzle speed is always 0 in phase 1.
- **Simulated, not human.** The simulated players are the QA agent, not humans.

## Verification

`PlayerConditionedDemoVerification.Run` checks the 20-feature encoding, seven-to-twelve action mapping,
profile serialization and real ONNX inference. Play Mode checks cover arena generation, clear/death/abandon
recording, next-round history, health reset, session reset and suppression of the duplicate legacy HUD.
The demo passed these Unity checks on December 14, 2026.

To rerun in a separate Editor instance with the project closed in other Unity instances:

```text
Unity.exe -batchmode -nographics -projectPath "<project>" -executeMethod PlayerConditionedDemoVerification.Run -logFile "<project>/Logs/demo-phase1-verification.log"
```

Do not add `-quit`: the command enters Play Mode and exits when verification finishes. Verification disables
session persistence so it cannot replace a human player's saved statistics. See the scene README for build instructions.
