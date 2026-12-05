# Dungeon Types and Settings Guide

How the four dungeon types are chosen and configured. For how each one is generated, see [DungeonGenerationInternals.md](DungeonGenerationInternals.md).

## Overview

One setting picks the level: **Dungeon Type** at the top of a `GenerationSettings` asset. It has four values, and everything else in the asset tunes that type.

| Dungeon Type | Looks like | Layout comes from | Room count decided by |
| --- | --- | --- | --- |
| Rooms And Corridors | Scattered rectangular rooms joined by 1-tile corridors | `RoomsAndCorridorsGenerator` | The policy (`PcgGenerationParameters.RoomCount`, 8 to 15) |
| Cathedral | A dumbbell spine (two big rooms and a colonnaded hall) with smaller rooms budded off it | `CathedralGenerator` | The layout itself (budding stops when it runs out of space) |
| Catacombs | Many rooms from recursive subdivision, 1 to 3-wide hallways, extra rooms glued onto walls, no doors | `CatacombsGenerator` | The layout itself (about 19 rooms at the defaults) |
| Caves | Organic cave floor with lava pools, lava rivers and bridges | `CaveLayout` and `Generator.GenerateCaves` | The policy (number of encounter areas) |

The first three share one pipeline: a pure-data layout (the predungeon) is planned first, then built into GameObjects. Caves take a separate path that never builds a predungeon, so several shared features do not apply to them (see the [feature support matrix](#feature-support-matrix)).

`Generator.RunProgram` makes the choice: `Caves` goes to `GenerateCaves`, and every other type goes to `Generate`, which asks `CreatePredungeonGenerator` for the matching layout generator.

## Where settings live

All level settings come from the `GenerationSettings` asset assigned to the scene's **Generator** component. The policy only supplies the seed, room count and area size for each level.

```mermaid
flowchart LR
    manager["PcgDungeonManager<br/>Starts an episode, R regenerates"] --> policy["PcgPolicyRunner<br/>Picks seed and rooms, builds parameters"]
    policy -- parameters --> generator["Generator<br/>RunProgram(), reads settings asset"]
    generator -- built level --> validator["DungeonValidator<br/>Accepts or rejects the built level"]
    subgraph asset["GenerationSettings asset (Settings.asset, or CavesSettings.asset for caves)"]
        type["Dungeon Type<br/>Picks one of four level types"]
        shared["Shared fields<br/>Rooms, prefabs, enemies, loot, exit"]
        cathedral["Cathedral<br/>Cathedral Settings asset, with decor"]
        catacombs["Catacombs<br/>CatacombsParameters, inline"]
    end
    asset -- reads --> generator
```

- `Settings.asset` drives `InitialGenerationScene`; `CavesSettings.asset` drives `CavesQaTraining`.
- **Cathedral** points at a separate `Cathedral Settings` asset, which also holds the column and arch prefabs. **Catacombs** parameters are stored inline.
- The **Generator** component itself has one option, **Log Predungeon**, which prints each layout as ASCII.
- `PcgGenerationParameters.Cathedral` and `.Catacombs` are optional per-level overrides, for a policy that wants to set layout parameters itself.

## Shared settings reference

These fields live in the `generation` block of a `GenerationSettings` asset. Most apply to every type; the last column says where one is ignored.

### Layout size and rooms

| Field | What it does | Ignored by |
| --- | --- | --- |
| Area Width / Area Height | Grid size in tiles. Copied into the policy's parameters by `PcgPolicyMapping.Parameters` | Cathedral and Catacombs (they use their own Grid Width / Grid Height) |
| Min Rooms / Max Rooms | Fallback bounds; the room count actually used is the policy's `RoomCount` | Cathedral and Catacombs |
| Min/Max Room Width, Min/Max Room Height | Size range for ordinary rooms | Cathedral, Catacombs, Caves |
| Min/Max Boss Room Width and Height | Size range for the boss (exit) room | Cathedral, Catacombs, Caves |
| Min Distance Between Rooms | Tiles of rock kept between rooms | Cathedral, Catacombs, Caves |
| Amount Of Adjacent Rooms To Connect | How many nearby rooms each room digs a corridor to | Cathedral, Catacombs, Caves |

### Tile and decor prefabs

| Field | What it does |
| --- | --- |
| Flooring | Floor tile prefabs, one picked at random per tile |
| Walls, Outer Corners, Inner Corners, U Corners, Square Corners | Wall pieces placed around the floor; Delete Inner Corners drops inner corners |
| Doors, Doors Displacements | Door prefabs and their offsets from the doorway tile. Not placed in Catacombs |
| Breakables, Static Objects, Wall Objects, Middle Objects | Room decor, with Destroyables Rate, Corner Objects Rate, Middle Objects Rate (0 to 100) and Wall Obj Consequitive Distance controlling how much appears |

### Actors and loot

| Field | What it does |
| --- | --- |
| Player | Player prefab. Empty spawns a capsule placeholder |
| Enemies, Bosses | Enemy and boss prefabs |
| Min/Max Enemies Per Room | Enemies spawned in each ordinary room |
| Loot Pickup | Pickup prefab for items without their own, also used by treasure chests |
| Loot Table | Weighted items for ground loot. Ground loot is commented out for now, so this is currently unused; chests use their own Contents list |

### Treasure rooms, puzzles, exit

| Field | What it does | Ignored by |
| --- | --- | --- |
| Treasure Rooms | List of room templates: a prefab plus its floor Size (x along the doorway wall, y away from it). Prefab doorway in the middle of its south (-Z) wall | Rooms And Corridors, Caves |
| Treasure Room Count | How many template-shaped rooms become treasure rooms | Rooms And Corridors, Caves |
| Min Treasure Separation | Rooms walked through between any two treasure rooms | Rooms And Corridors, Caves |
| Puzzle Room Count, Puzzles | Rooms that lock the player in until a puzzle is solved, and the puzzle prefabs | Catacombs and Caves (forced to 0, since they have no doors) |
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

Caves use their own settings asset, `CavesSettings.asset` (made by `CaveLevelSetup` from the main one), used by the `CavesQaTraining` scene.

| Field | Default | Effect |
| --- | --- | --- |
| Cave Lava Pools | 2 (1 to 4) | Lava pools carved into the cave |
| Cave Lava Rivers | 1 (1 to 3) | Lava rivers, each crossed by bridges |
| Cave Floor / Rock / Lava / Wood Material | | Materials for floor, rock walls, lava and bridges |
| Area Width / Height | 64 / 64 | Cave size; must be at least 24 |

The policy's room count sets the number of encounter areas (2 to 32): area 0 is the entrance, area 1 the exit. Caves ignore puzzles, treasure rooms and the exit key.

## Feature support matrix

Catacombs and Caves have no doors, so every door-based feature is either replaced or switched off for them.

| Feature | Rooms And Corridors | Cathedral | Catacombs | Caves |
| --- | --- | --- | --- | --- |
| Doors | Yes | Yes | No, openings stay open | No |
| Puzzle rooms | Yes | Yes | Skipped (count forced to 0, logged) | Skipped |
| Treasure rooms | No (no template shapes) | Yes, budded rooms | Yes, dead-end subdivided rooms | No |
| Exit key | 1 key, locked exit doors | 1 key, locked exit doors | Exit Key Count keys, red exit gate | Off |
| Enemy senses | Sight 6, stop at room walls | Sight 6, stop at room walls | Sight 10, chase 6 tiles past room walls | Sight 6, stop at area edge |
| Columns and arches | No | Yes, from Cathedral Settings | No | No |
| Lava and bridges | No | No | No | Yes |
| Log Predungeon ASCII | Yes | Yes | Yes | No (no predungeon) |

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
