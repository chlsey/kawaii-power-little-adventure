# PCG tour demo

Open **Assets/Scenes/Dec17FinalDemo.unity** and press **Play**.

Before the first round you choose the tour:

- **Full tour:** 5 rounds each of the Cathedral, the Caves, the Catacombs and Hell, in that order (20 rounds).
- **One level:** pick the level and the number of rounds (1 to 20).

One player profile is kept across every round. Before every round you choose who plays:

- **Keyboard (you):** WASD or arrow keys move, Space attack, E interact (keys, levers, exit), hold Q to block with a shield.
- **Fast bot:** the full-game QA agent with 0 s reaction at full speed.
- **Slow bot:** the same agent with 1 s reaction at half speed.

The bots are the simulated players the PCG models were trained against. Playing a few rounds with each shows the
models choosing different levels for different players. Bot rounds can run at 1x to 8x speed.

## What the panel shows

The panel (top left, **Hide details** / **Show details**) shows:
- the tour position, who is playing and the round's goal;
- this round: health, damage, kills, keys, levers, arenas, actions and time;
- the **player profile**: the 20 numbers the models read, built from the last 4 rounds;
- **this round's settings**: every generation parameter the level's model chose, and the model's raw outputs. A
  parameter that differs from the last round of the same level is highlighted in yellow with its change in brackets,
  e.g. `Enemy count: 12  (+3)` or `Require bridge: yes  (was no)`;
- the rounds played so far.

**Restart** starts a new player (empty history) and returns to the tour choice. **Abandon round** ends the current
round; it is recorded like a failed round if any action was played.

## How it works

`PcgTourDemo` (Assets/PCGDungeon/Scripts/Demo):
1. Reads the shared `CatacombsPlayerState` (the 20-feature summary of the last 4 rounds).
2. Runs the current level's model and decodes it with `CathedralPolicyMapping`, `CatacombsPolicyMapping` or
   `HellPolicyMapping`, with the overrides used in training (2 lever rooms, all three monsters, and for the
   Cathedral the exit waiting for the keys). The Caves are decoded with `CavesPolicyMapping`.
3. Generates the level (up to 5 seeds for the same decision) and starts the chosen player.
4. Measures the round with `PcgRoundTracker`, a copy of the training trial's measurements, and adds it to the
   profile.

| Level | Model | Settings asset |
|---|---|---|
| Cathedral | `DemoModels/PCGCathedralPhase2` | `Settings.asset` (type set to Cathedral) |
| Caves | `DemoModels/PCGCavesProfile` (player profile, flooded caves) | `CavesSettings.asset` |
| Catacombs | `DemoModels/PCGCatacombsBand` (phase 2 + per-player damage band) | `Settings.asset` |
| Hell | `DemoModels/PCGHellBandit` (final: contextual bandit from `hell-pcg-training`) | `HellGenerationSettings.asset` |

Each decision uses 20 measurements from the last four rounds. A full tour keeps that history when the
level changes. Restart clears it. The [benchmark](../../Training/changelog/pcg.md#demo-integration--2026-12-17)
measures each model both alone and in order. The bots use the frozen [QA movement policy](../DemoModels/QAFullGameplay/cathedral_waypoint_mean.onnx) at 10 decisions per second.

Lava surrounds the dry chambers, winding paths and bridges in the flooded Caves. Swarms and loot remain active.
The 14-output profile model leaves entrance guards off. The 19-output mapping appends guard count, health,
distance, arc and Warden count. Lava splash chance and damage stay inactive until QA can dodge splashes.

## Rebuilding and checking

Keep the game, QA framework and Unity RL package in sibling folders at the [pinned revisions](https://github.com/kcccr123/kevin-ai-repo/tree/pcg-training-loop/source-code).
Use Unity 6000.3.2f1 with Windows build support. In PowerShell, from the game root, set `$unity` to Unity.exe and choose a fresh output directory.

```powershell
$env:DEMO_PLAYER = "$PWD/Build/Dec17FinalDemo.exe"
& $unity -batchmode -nographics -quit -projectPath "$PWD" -buildTarget Win64 -executeMethod BuildDec17Player.Build -logFile "$PWD/Logs/build.log"
& $env:DEMO_PLAYER
```

To rebuild the scene itself, use **Tools > PCG Tour Demo > Create Scene**. The paths in `PcgTourDemoSetup.cs` must match the scene.
Run `PcgTourDemoVerification.Run` with `-batchmode -tourPlayer alternate -tourSpeed 50 -tourOutput Logs/pcg-tour/alternate` and no `-quit` for a keyboard restart check and bot tour.

## Benchmark and training

Use the [training environment](../../Training) with ONNX Runtime and PyTorch. Set `DEMO_PROCESS_LIMIT` to limit concurrent players while keeping worker batches unchanged. Run these commands from the game root with the built player closed.

```powershell
$run = "$PWD/Logs/demo"
python Training/demo_benchmark.py $env:DEMO_PLAYER "$run/base" --base 600000
python Training/demo_train.py $env:DEMO_PLAYER $run --cycle 1
```

- Each test uses 12 QA profiles. Per profile, play five fresh 8-round sessions per level and eight full tours. Each level gets 480 trials in each mode. A fixed seed has one attempt. Failed generation counts and adds no history.
- Training fits the PCG policies from balanced calibration runs. It checks deterministic ONNX decisions at updates 5, 10 and 15 against the [shared goals](../../final%20models/README.md). Identical full decision sequences on the same seeds reuse their recorded gameplay. Only the 20 measurements go to the model.
- Run cycles 2 and 3 in order only for remaining levels, for example `--cycle 2 --levels Caves Hell`. Each adds settings on the same training seeds. Each cycle starts fresh on a new validation block. In cycles 2 and 3 half the Hell sessions start with four Catacombs training rounds. Cycle 3 also adds three training seeds per Hell setting.
- If all three checkpoints pass the next goals, replace that slot in a test build, keeping the asset name and GUID. Run `demo_benchmark.py` with `--models <matching-folder> --base 621000 --levels Hell` for a Hell-only replacement. The folder needs all four matching exports. List every changed slot after `--levels`. This only restricts standalone trials. Later cycles used `--balance` and bases 622000 and 623000. Keep the previous model wherever either test misses a final goal.
- Check the resulting build with `--mode tour --base 630000`. Run `python Training/demo_release.py $run --trial <test-folder> --tour <tour-folder> --output "$run/audit.json"` to verify promotion. Repeat `--trial` for additional tests or omit it when no checkpoint qualified.
