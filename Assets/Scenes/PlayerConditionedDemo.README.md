# Catacombs player-conditioned demo

Open **Assets/Scenes/PlayerConditionedDemo.unity** and press **Play**. The first round starts automatically in keyboard player mode. No Tab toggle, Python process, or model assignment is needed.

The scene references the trained model already shipped on main at `Assets/DemoModels/PCGCatacombsPhase1/pcg_catacombs_phase1.onnx`. This demo is Catacombs only. The demo includes the sealed-room runtime from `catacombs-sealed-rooms` (`b20a52f`) and the Phase 1 policy contract from `pcg-training-loop-mac` (`d73f2d2`). The current demo branch is `catacomb-demo`.

## Playing

- WASD moves relative to the follow camera; Space attacks; E interacts/picks up keys/uses the exit; hold Q to block when carrying a shield.
- Collect the number of keys shown in the panel, then reach and interact with the exit.
- A clear, death, 12-minute timeout, or **Abandon round** ends the round. The player and enemy brains stop between rounds.
- **Start next round** runs the model against the updated player history and generates a new dungeon. Health and equipment reset each round.
- **New player - reset saved statistics** clears the session between rounds.
- R and Tab are disabled in this scene so regeneration and QA control cannot bypass round recording.

The panel shows health, keys, kills, enemy attacks, damage, elapsed time, session totals, history, and model-selected grid/room/key/enemy settings. Totals accumulate over all recorded rounds; model conditioning uses the last four rounds, as in training.

## Shared model integration

`PlayerConditionedDemo` owns the round lifecycle and persistence. It calls the existing `CatacombsPolicyRunner`, `CatacombsPlayerState`, `CatacombsPolicyMapping`, and `RlModelRunner` from main:

1. Record each played round as a `CatacombsRound`.
2. The shared player-state class computes the model's 20-feature profile, including movement, damage threatened, combat, exploration, chests/items, paths, arenas, death locations and trends.
3. The Phase 1 ONNX returns seven actions, expanded into twelve generation controls by the shared mapping. The added actions choose arena count and enemies per arena.
4. The updated Catacombs generator builds the next level, including optional sealed arenas chosen by the model.

Movement is horizontal distance accumulated during controller steps, divided by step count and 0.4 units (training's full-speed step). Enemy attack windups and their threatened damage are counted when `EnemyBrain` starts an attack. `CatacombsRoundTracker` samples visible/engaged enemies, rooms visited, chests, items, arena progress and death location. Key/exit objectives use shortest paths on the generated floor grid. Puzzle features have no opportunities in this Phase 1 demo, matching training. Zero-step rounds and generation failures do not enter player history. Failed generation retries up to five seeds with the same model decision; levels missing the requested key count are rejected. There is no heuristic or baseline fallback.

See `Assets/DemoModels/PCGCatacombsPhase1/README.md` for the trained model's contract, training results, and known limitations. The model was trained on simulated players; its behavior with humans still needs evaluation.

## Saved statistics

The file `player-conditioned-demo-phase1-v2.json` under `Application.persistentDataPath` stores round records, including seed, model input/output, movement pace, damage, enemy attacks, kills, outcome and duration. This separate save format leaves old four-feature sessions untouched; their missing measurements cannot be reconstructed. On the next launch, saved rounds restore both session totals and model history. Closing mid-round discards that unfinished round.

The scene uses a separate `PlayerConditionedDemoSettings.asset`: Catacombs, Hell arena assets assigned, basic-enemy arenas at 7 HP, puzzle rooms off, monster weights zero and windup scale 1, matching Phase 1 training. Other levels' settings and scenes are unchanged.

## Verification

Run a separate Unity batch process (the command exits the Editor when finished):

`Unity.exe -batchmode -projectPath "<project>" -executeMethod PlayerConditionedDemoVerification.Run -logFile "<project>/Logs/demo-verification.log"`

Do not add `-quit`; the command enters Play Mode. It checks the state/action contract and exercises real ONNX inference through three rounds: clear, death and abandon, followed by resetting the session. Verification disables persistence for its session so it cannot overwrite a human player's saved statistics.

For a standalone demo, include this scene in a Windows Build Profile. Its model is referenced directly and will be included in the build. The existing build configuration is not replaced.

## HUD and model update

The demo owns one scrollable, screen-bounded panel for gameplay and session statistics. The auto-installed `PlayerHud` is suppressed in this scene; in other scenes it now restores `GUI.matrix` after drawing so its scaling cannot affect other UI.

The Phase 1 export is from run `1212-110518` (2026-12-12), newer than the legacy `1210-025706` export. The branches still contain the older export; the newer file was already shipped under `PCGCatacombsPhase1`. Its importer script reference is corrected here while preserving its asset GUID.
