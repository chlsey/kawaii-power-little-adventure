# Dungeon Types and Settings Guide

How the five dungeon types are chosen and configured. For how each one is generated, see [DungeonGenerationInternals.md](DungeonGenerationInternals.md).

## Overview

One setting picks the level: **Dungeon Type** at the top of a `GenerationSettings` asset. It has five values, and everything else in the asset tunes that type.

| Dungeon Type | Looks like | Layout comes from | Room count decided by |
| --- | --- | --- | --- |
| Rooms And Corridors | Scattered rectangular rooms joined by 1-tile corridors | `RoomsAndCorridorsGenerator` | The policy (`PcgGenerationParameters.RoomCount`, 8 to 15) |
| Cathedral | A dumbbell spine (two big rooms and a colonnaded hall) with smaller rooms budded off it | `CathedralGenerator` | The layout itself (budding stops when it runs out of space) |
| Catacombs | Many rooms from recursive subdivision, 1 to 3-wide hallways, extra rooms glued onto walls, no doors | `CatacombsGenerator` | The layout itself (about 19 rooms at the defaults) |
| Caves | Organic cave floor with lava pools, lava rivers and bridges | `CaveLayout` and `Generator.GenerateCaves` | The policy (number of encounter areas) |
| Hell | Large boss arenas linked by short passages | `HellGenerator`, shared tile/room pipeline | Room Count (default 4) |

Rooms And Corridors, Cathedral, Catacombs and Hell share one pipeline: a pure-data layout (the predungeon) is planned first, then built into GameObjects. Caves take a separate path that never builds a predungeon, so several shared features do not apply to them (see the [feature support matrix](#feature-support-matrix)).

`Generator.RunProgram` makes the choice: `Caves` goes to `GenerateCaves`, and every other type goes to `Generate`, which asks `CreatePredungeonGenerator` for the matching layout generator.

## Where settings live

Level defaults come from the `GenerationSettings` asset assigned to the scene's **Generator** component. The policy supplies the seed, room count and area size for each level.

```mermaid
flowchart LR
    manager["PcgDungeonManager<br/>Starts an episode, R regenerates"] --> policy["PcgPolicyRunner<br/>Picks seed and rooms, builds parameters"]
    policy -- parameters --> generator["Generator<br/>RunProgram(), reads settings asset"]
    generator -- built level --> validator["DungeonValidator<br/>Accepts or rejects the built level"]
    subgraph asset["GenerationSettings asset (Settings.asset, or CavesSettings.asset for caves)"]
        type["Dungeon Type<br/>Picks one of five level types"]
        shared["Shared fields<br/>Rooms, prefabs, enemies, loot, exit"]
        cathedral["Cathedral<br/>Cathedral Settings asset, with decor"]
        catacombs["Catacombs<br/>CatacombsParameters, inline"]
    end
    asset -- reads --> generator
```

- `Settings.asset` drives `InitialGenerationScene`; `CavesSettings.asset` drives `CavesQaTraining`.
- **Hell** uses `HellGenerationSettings.asset` for common prefabs/spawn counts and `Hell Settings.asset` for layout parameters and the sigil prefab. Monster stats live on prefabs under `Prefabs/Enemies/Hell`.
- **Cathedral** points at a separate `Cathedral Settings` asset, which also holds the column and arch prefabs. **Catacombs** parameters are stored inline.
- The **Generator** component itself has one option, **Log Predungeon**, which prints each layout as ASCII.
- `PcgGenerationParameters.Cathedral`, `.Catacombs`, `.Caves` and `.Hell` are optional per-level overrides.

## Shared settings reference

These fields live in the `generation` block of a `GenerationSettings` asset. Most apply to every type; the last column says where one is ignored.

### Layout size and rooms

| Field | What it does | Ignored by |
| --- | --- | --- |
| Area Width / Area Height | Grid size in tiles. Copied into the policy's parameters by `PcgPolicyMapping.Parameters` | Cathedral, Catacombs and Hell (they use their own grid settings) |
| Min Rooms / Max Rooms | Fallback bounds; the room count actually used is the policy's `RoomCount` | Cathedral, Catacombs and Hell |
| Min/Max Room Width, Min/Max Room Height | Size range for ordinary rooms | Cathedral, Catacombs, Caves, Hell |
| Min/Max Boss Room Width and Height | Size range for the boss (exit) room | Cathedral, Catacombs, Caves, Hell |
| Min Distance Between Rooms | Tiles of rock kept between rooms | Cathedral, Catacombs, Caves, Hell |
| Amount Of Adjacent Rooms To Connect | How many nearby rooms each room digs a corridor to | Cathedral, Catacombs, Caves, Hell |

### Tile and decor prefabs

| Field | What it does |
| --- | --- |
| Flooring | Floor tile prefabs, one picked at random per tile |
| Walls, Outer Corners, Inner Corners, U Corners, Square Corners | Wall pieces placed around the floor; Delete Inner Corners drops inner corners |
| Doors, Doors Displacements | Door prefabs and their offsets from the doorway tile. Not placed in Catacombs or Hell |
| Breakables, Static Objects, Wall Objects, Middle Objects | Room decor, with Destroyables Rate, Corner Objects Rate, Middle Objects Rate (0 to 100) and Wall Obj Consequitive Distance controlling how much appears |

### Actors and loot

| Field | What it does |
| --- | --- |
| Player | Player prefab. Empty spawns a capsule placeholder |
| Enemies, Bosses | Enemy and boss prefabs; Hell uses the same lists |
| Distribute Enemy Varieties | Shuffle through Enemies before repeating a type; enabled for Hell, optional elsewhere |
| Min/Max Enemies Per Room | Enemies spawned in each ordinary room |
| Loot Pickup | Pickup prefab for items without their own, also used by treasure chests |
| Loot Table | Weighted items for ground loot. Ground loot is commented out for now, so this is currently unused; chests use their own Contents list |

### Treasure rooms, puzzles, exit

| Field | What it does | Ignored by |
| --- | --- | --- |
| Treasure Rooms | List of room templates: a prefab plus its floor Size (x along the doorway wall, y away from it). Prefab doorway in the middle of its south (-Z) wall | Rooms And Corridors, Caves, Hell |
| Treasure Room Count | How many template-shaped rooms become treasure rooms | Rooms And Corridors, Caves, Hell |
| Min Treasure Separation | Rooms walked through between any two treasure rooms | Rooms And Corridors, Caves, Hell |
| Puzzle Room Count, Puzzles | Rooms that lock the player in until a puzzle is solved, and the puzzle prefabs | Catacombs, Caves and Hell (forced to 0, since they have no doors) |
| Exit Prefab | Exit model. Empty builds a glowing cyan pillar | |
| Exit Requires Interact | Off: touching the exit completes the level. On: the player also presses E | |
| Exit Requires Key | Locks the exit until the player finds the key(s). Keep off for QA and training: trained models cannot pick up keys | Caves |
| Exit Key | Key item asset. Empty spawns a gold placeholder cube | Caves |
| Min Key Distance From Exit | Rooms walked through between each key and the exit room | Caves |

## Per-type configuration

### Rooms And Corridors

Configured entirely by the shared layout fields above: area size, room count (from the policy), room and boss room size ranges, Min Distance Between Rooms and Amount Of Adjacent Rooms To Connect. The boss room is a random room; the player spawns in the room farthest from it.

### Cathedral

Assign a **Cathedral Settings** asset (Create > Cathedral Settings) to the **Cathedral** field. Without one, the defaults below apply and no columns or arches are placed.

| Parameter | Default | Effect |
| --- | --- | --- |
| Grid Width / Grid Height | 50 / 50 | Map size. The default spine (10 + 16 + 10 tiles) plus the border needs more than 40 |
| Spine Axis | Random | Whether the spine runs along X, Y or a random axis |
| Spine Room Size | 10 | Side of the two square end rooms |
| Spine Corridor Length / Width | 16 / 6 | The hall between the end rooms |
| Bud Sizes | 2, 4, 6 (asset: 4, 6, 8) | Width and height choices for budded rooms |
| Column Inset | 3 | Tiles from the end rooms' walls to their four columns |
| Colonnade Spacing / Inset | 2 / 1 | Arch span and distance from the hall walls |
| Doorway Width | 1 | Opening cut between a budded room and its parent |
| Axis Switch Chance | 0.25 | Chance a bud switches the axis it grows along |
| Treasure Room Chance | 0.2 | Chance a budded room takes a treasure template's shape |
| Min Walkable Tiles | 500 | Layouts with less floor are thrown away |
| Max Attempts | 100 | Layout retries before giving up |

The asset also holds the decor: **Column Prefab**, **Arch Prefab** (scaled to span its tiles) and **Arch Max Height** (2.5, 0 for no limit).

### Catacombs

The parameters sit inline under **Catacombs** in the settings asset; no extra asset is needed.

| Parameter | Default | Effect |
| --- | --- | --- |
| Grid Width / Grid Height | 50 / 50 | Map size (Diablo's 40 x 40 scaled up) |
| Min Room Size / Max Room Size | 4 / 10 | Floor size range per side for subdivided rooms |
| Room Spacing | 2 | Tiles kept between a room and the rooms subdivided around it |
| Max Hallway Width | 3 | Hallways are 1 to this many tiles wide; into a treasure room always 1 |
| Min Void Room Size | 5 | Smallest room fill voids glues onto a wall |
| Max Void Room Width / Depth | 13 / 15 | Largest fill-voids room, along / away from the wall |
| Fill Void Attempts | 200 | Tries at gluing rooms per layout |
| Treasure Room Chance | 0.2 | Chance a subdivided room takes a treasure template's shape (it becomes a dead end) |
| Enemy Sight Range | 10 | How far enemies spot the player (6 elsewhere) |
| Enemy Chase Past Room | 6 | Tiles past their room's walls enemies keep chasing (0 elsewhere) |
| Exit Key Count | 3 | Keys needed when Exit Requires Key is on |
| Min Floor Tiles | 900 | Layouts with less floor restart |
| Max Attempts | 100 | Layout retries before giving up |

Catacombs never place doors or puzzle rooms. With Exit Requires Key on, the exit glows red and is blocked until the player holds every key.

### Caves

`CaveLevelSetup` creates `CavesSettings.asset` for `CavesQaTraining`. Tune **Caves** in the asset or edit the copy in `PcgGenerationParameters.Caves` for one player.

| Field | Default | Effect |
| --- | --- | --- |
| Erosion Passes | 2 (0 to 4) | More passes open up narrow areas |
| Lava Pools | 2 (0 to 4) | Pools carved into the cave |
| Lava Rivers | 1 (0 to 3) | One bridge per river |
| Require Bridge | Off | The player must cross the first river to reach the exit. Needs at least one river |
| Bridge Width | 1 (1 to 3) | Walkable tiles side by side |
| Min / Max River Length | 7 (5 to 8) / 10 (5 to 12) | Length in tiles for rivers the player can walk around |
| Enemy Count Scale | 1 (0 to 3) | Multiplies the enemy count per encounter area. Set to 0 for no enemies |
| Enemy Windup Scale | 1 (0.5 to 2) | Higher values give the player more time to dodge |
| Cave Floor / Rock / Lava / Wood Material | | Materials for floor, rock walls, lava and bridges |
| Area Width / Height | 64 / 64 | Cave size; must be at least 24 |

The policy's room count sets the number of encounter areas (2 to 32): area 0 is the entrance, area 1 the exit. Caves ignore puzzles, treasure rooms and the exit key.

### Hell

Open `Assets/Scenes/HellQaTraining.unity`, press Play, then Tab for keyboard mode. The scene includes the existing QA TCP host on `localhost:8800`; run one QA-host scene at a time. R regenerates locally. The existing handshake/reset/step observation contract is reused; reset takes over the current level rather than generating one. No policy is trained by creating this environment.

**Common asset:** `Assets/PCGDungeon/Settings/HellGenerationSettings.asset` (GenerationSettings), with Dungeon Type = Hell. This holds the tile prefab lists, player, Enemies/Bosses lists, enemy counts and existing loot/exit settings. Tiles are material variants of the existing structural prefabs. The shared loose-powerup spawn method is currently disabled in this checkout; Hell does not change that behavior.

**Type asset:** `Assets/PCGDungeon/Settings/Hell Settings.asset` (HellSettings), assigned to the common asset's Hell field. It holds the layout parameters and nonblocking sigil prefab. It follows the CathedralSettings/parameter-data pattern. `PcgGenerationParameters.Hell` can override the layout for one generation.

| Field | Default | Meaning |
| --- | --- | --- |
| Grid Size | 32 | Grid containing the compact arena chain |
| Room Count | 4 | Two to four arenas, visited in order |
| Min/Max Room Size | 10 / 12 | Large square arenas; one size chosen per layout |
| Hallway Length | 2 | Short connections only, configurable from one to three tiles |
| Doorway Width | 2 | Width of each connecting passage |

The current Hell layout is a chain of boss encounters. Four rooms form a compact U-shaped arrangement, with short straight passages between neighboring rooms. There are no long cross hallways or unused corridor branches. Shared ordinary door-locked puzzles remain disabled.

**Arena Barrier Prefab**, **Room Bosses**, and **Min Enemies Per Room / Max Enemies Per Room** are in the Hell Settings type asset. Entering fully inside an arena seals every entrance and spawns the encounter far from the player. Every required boss must die before its barriers reopen. Cleared rooms stay open. The final exit additionally checks that every arena is cleared; standing on its trigger when the last boss dies can complete the level without leaving and reentering it.

The starter encounters use AshImpChampion (5 health), CinderBruteChampion (10), EmberCasterChampion (6), and the final HellWarden (16). Champion assets are variants of the existing monster prefabs, with editable health/scale. Each room independently rolls between Min Enemies Per Room (1) and Max Enemies Per Room (3), inclusive, during seeded generation. All rolled enemies must die before that room opens. The final Warden counts toward its room's total. The common **Bosses** list still supplies the final room's Warden. Shared ordinary enemy spawn counts now default to zero for a boss-focused run.

Use **Tab** for player mode, **Space** to attack (holding it repeats attacks), and **R** to restart. The HUD shows arena-clear progress and remaining bosses. Until the current bosses die, retreat is blocked; death requires restarting the level.

Monster prefabs are under `Assets/PCGDungeon/Prefabs/Enemies/Hell`. Edit **QaEnemy** for health and **EnemyBrain** for speed, senses, attack range/damage, windup, cooldown, projectile prefab and optional attack-warning visual. No runtime script hardcodes the Hell roster stats.

| Prefab | Health | Speed | Attack | Windup / cooldown |
| --- | --- | --- | --- | --- |
| AshImp | 2 | 3.2 | Fast melee, 0.6 damage, 0.9 range | 0.25 / 0.7 seconds |
| CinderBrute | 7 | 1.35 | Heavy melee, 1.5 damage, 1.35 range | 0.85 / 1.25 seconds |
| EmberCaster | 3 | 1.8 | Non-homing EmberBolt, 0.9 damage, 6 range | 0.65 / 1.6 seconds |
| HellWarden (Bosses list) | 16 | 1.5 | Wide melee, 2 damage, 2 range | 1 / 1.5 seconds |

The original regular monster prefabs remain available in the common Enemies list. If ordinary enemy spawn counts are enabled, the existing Max Enemies Per Room is exclusive. Distribute Enemy Varieties cycles that list before repeating a type. Existing levels retain their independent random picks by default.

`EmberBolt.prefab` stores projectile speed (4), lifetime (3 seconds) and sweep radius (0.15). Bolts aim at the player's windup-time position, stop at walls, expire and damage at most once. Their sensor colliders report the existing Enemy category; the QA schema and action dimensions do not change. Warning rings have no colliders.

**Destructible cover:** Hell Settings references `HellCoverCrate.prefab` and defaults to four crates per arena (`Cover Crates Per Room`, zero disables). Placement leaves the centre, entrances, wall clearance and enemy spawn sites free. Crates block player/enemy movement and projectiles; QA sensors report them as Obstacle. Boss spawn selection excludes the crates and their immediate clearance.

The crate prefab's **BreakableCover / Health** defaults to 6. **EnemyBrain / Cover Damage** is stored on each monster prefab, independently of player damage, and inherited by champion variants:

| Monster | Cover damage per attack | Attacks to break a 6-health crate |
| --- | --- | --- |
| Ash Imp / champion | 1 | 6 |
| Cinder Brute / champion | 3 | 2 |
| Ember Caster / champion | 2 | 3 fireballs |
| Hell Warden | 6 | 1 |

When only a crate obstructs the player, enemies pursue/attack that cover instead of abandoning the encounter; solid walls still stop their sight. Melee blows cannot reach through an intact crate. A fireball damages the first crate it hits and is spent, protecting the player behind it. Broken crates immediately lose collision and scatter temporary splinters. Space can also damage cover; player attacks cannot hit enemies through intact cover. Cover objects are not enemies and are never counted toward arena completion.

`Tools > Dungeon > Create Hell QA level` creates missing assets and preserves existing Hell Inspector customizations. For reproducible checks, run Unity with `-batchmode -projectPath <checkout> -executeMethod HellLevelVerification.Run -logFile <log>` (no `-quit`, graphics required for PNGs). Previews and verification artifacts are under `Logs/Hell/`.

## Feature support matrix

Catacombs, Caves and Hell have no doors, so every door-based feature is either replaced or switched off for them.

| Feature | Rooms And Corridors | Cathedral | Catacombs | Caves | Hell |
| --- | --- | --- | --- | --- | --- |
| Doors | Yes | Yes | No | No | Boss-controlled entrance barriers |
| Puzzle rooms | Yes | Yes | Skipped | Skipped | Skipped |
| Treasure rooms | No | Yes, budded rooms | Yes, dead-end rooms | No | No template carving |
| Exit key | 1 key, exit doors | 1 key, exit doors | Several keys, exit gate | Off | Off by default; exit also requires every boss arena cleared |
| Enemy senses | Prefab defaults | Prefab defaults | Type-level sharper senses | Prefab defaults | Per monster prefab; sight 7-8, chase padding 3 |
| Columns and arches | No | Yes | No | No | Nonblocking sigils instead |
| Lava and bridges | No | No | No | Yes | No |
| Log Predungeon ASCII | Yes | Yes | Yes | No | Yes |

## How-to recipes

### Switch the level type

1. Select `Assets/PCGDungeon/Settings/Settings.asset` (or the asset your scene's Generator uses).
2. Set **Dungeon Type** under Level type.
3. Enter Play mode, or press **R** to regenerate.

The cave verification in `Assets/Editor/CaveLevelVerification.cs` checks that `Settings.asset` is set to Cathedral, so switch it back before running that check.

### Add a treasure room prefab

1. Build the prefab with decor and a chest only: no floor or walls, since the generator builds those. Put its doorway in the middle of the south (-Z) wall and its pivot at the room's centre.
2. On the chest, add `TreasureChest`, set its closed and open models and its Contents, and point its forward axis into the room.
3. Add an entry to **Treasure Rooms** with the prefab and its floor Size (x along the doorway wall).
4. Set **Treasure Room Count** above 0. It works in Cathedral and Catacombs.

### Turn on the locked exit

1. Tick **Exit Requires Key** and optionally assign **Exit Key** (an item made with Create > PCG Dungeon > Items > Key).
2. Cathedral and Rooms And Corridors: one key, and every door into the exit room is locked until the player presses E on one while holding it.
3. Catacombs: set **Exit Key Count** under Catacombs. The HUD shows `keys 1/3` until the exit turns from red back to its normal colour.
4. Leave it off for QA runs and training.

### Tune catacombs difficulty

- Raise **Enemy Sight Range** and **Enemy Chase Past Room** for more aggressive enemies, or raise **Max Enemies Per Room** in the shared settings.
- Lower **Min Floor Tiles** or the room size ranges for a smaller, quicker level.

### See a layout as text

Tick **Log Predungeon** on the Generator component. Each predungeon level prints its map to the console: `.` floor, `#` wall, space for rock.

### Common errors

| Console message | Cause | Fix |
| --- | --- | --- |
| Could not generate a Catacombs dungeon | No layout reached Min Floor Tiles in Max Attempts | Lower Min Floor Tiles or raise Max Attempts |
| Could not generate a Cathedral dungeon | The spine does not fit, or no layout reached Min Walkable Tiles | Enlarge Grid Width / Height or shrink the spine |
| Only N of M puzzle rooms could be placed | Too few free rooms | Lower Puzzle Room Count |
| The exit needs a key but no key room could be placed | No room is reachable without passing the exit | Usually a tiny layout; regenerate or turn the key off |
| The catacombs have no doors, so the N requested puzzle rooms are skipped | Expected for Catacombs | None needed |
| No room is N rooms from the exit | Min Key Distance From Exit too high for the layout | Lower it; the key goes in the farthest room instead |
