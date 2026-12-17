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

Each model was trained only on rounds from its own level. Carrying the profile from one level to the next is a
property of the shared player state, but how well each model reads a history built on another level has not been
tested.

The Caves are flooded: lava fills the cave except chambers around the encounter areas and the winding land paths
and bridges between them, so the lava walls the player in like dungeon rooms. They also hold swarms of Imp, Brute
and Caster monsters and loot chests. Lava splashes onto the land are turned off (commented out in
`Generator.Caves.cs`) because the QA agent was not trained to dodge them; the model still outputs splash chance
and damage, but they have no effect. All of it is set by `CaveParameters` (`CavesSettings.asset` holds the
authored values). The player-profile Caves model, which sets all 14 `CavesPolicyMapping` actions from the same
20-feature profile as the other levels, picks those settings per player; without it the tour uses the authored
cave.

## Rebuilding and checking

- **Rebuild the scene:** Tools > PCG Tour Demo > Create Scene (or batch `-executeMethod PcgTourDemoSetup.Create`).
  It copies `InitialGenerationScene` and wires the models; change the model paths in `PcgTourDemoSetup.cs`.
- **Play the tour with bots and log every round:**
  `Unity.exe -batchmode -projectPath <project> -executeMethod PcgTourDemoVerification.Run -tourPlayer alternate
  -tourSpeed 50 -tourOutput Logs/pcg-tour/alternate -logFile <log>` (no `-quit`; it enters Play Mode).
  `-tourPlayer` is `fast`, `slow` or `alternate`. Rounds go to `rounds.jsonl` in the output folder.
