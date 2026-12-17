# Dungeon Generation Internals

How a level is generated, step by step. For which settings control each type and how to configure them, see [DungeonTypesAndSettings.md](DungeonTypesAndSettings.md).

## Big picture

Every level is planned as data first and built second, except caves, which plan and build in one step. All types end in the same validation, so a level only reaches the player once `DungeonValidator` accepts it.

```mermaid
flowchart TD
    start["PcgDungeonManager.StartEpisode<br/>R or Play mode starts a level"] --> policy["PcgPolicyRunner.Decide(seed)<br/>Room count 8 to 15, area, room sizes"]
    policy --> run["Generator.RunProgram<br/>InitState(seed), clear, read settings"]
    run --> caves{"Caves?"}
    caves -- yes --> generateCaves["GenerateCaves<br/>CaveLayout plan, built directly"]
    caves -- no --> stage1["Stage 1: plan the predungeon<br/>Generator picked by Dungeon Type"]
    stage1 --> roles["Stage 1: assign room roles<br/>Spawn, exit, keys, treasure, puzzles"]
    roles --> stage2["Stage 2: build GameObjects<br/>Tiles, walls, doors, actors, exit"]
    stage2 --> validate["DungeonValidator.Validate<br/>Accept or reject the built level"]
    generateCaves --> validate
    validate -- valid --> play["Player spawns, episode starts<br/>BeginTest, QA policy steps"]
    validate -- invalid --> rejected["Rejected<br/>logged, no play"]
```

The two stage-one steps only write the `Predungeon`, so a bad layout is thrown away before any GameObject exists. Stage two then turns that plan into a scene, and from there on caves and predungeon levels share the same validator and play loop.

## The predungeon data model

A `Predungeon` (`Predungeon.cs`) is the pure-data plan of one level: a tile grid plus lists of rooms, corridors and decorations. It creates no GameObjects, so a layout can be planned, checked and thrown away cheaply.

### The tile grid

Every cell is a `PreTile`:

| PreTile | Meaning | ASCII |
| --- | --- | --- |
| Solid | Untouched rock; every grid starts all Solid | space |
| Floor | Walkable, carved by a generator | `.` |
| Wall | Rock a generator marked as a wall, for layouts whose rules need walls (Catacombs fill voids). Not walkable | `#` |

Stage two places wall models next to every floor tile whether or not a Wall tile is marked, so generators that only write Solid and Floor still get walls. Floor is always kept `Predungeon.Border` (3) tiles from the grid edge.

**Grid operations.** `CarveRect` and `Carve` turn tiles to Floor (Carve also opens a Wall). `Get`, `Set`, `IsFloor`, `IsWall`, `IsSolid(rect)` and `InBounds` read and write tiles. `WallAround(rect)` walls the ring around a room; `WallOffFloor()` walls every rock tile touching floor. `CountFloor`, `Count(tile)` and `Reachable(start)` measure the layout.

### Lists alongside the grid

| Type | Holds | Used for |
| --- | --- | --- |
| `PreRoom` | `Rect`, `IsSpine`, `Role` (Normal, Spawn, Boss, Puzzle, Treasure, Key), `TreasureTemplate` (-1 for none), `EntrySide`, `MidPoints` | One room each; the built `Room` objects share this order |
| `PreCorridor` | `StartRoom` and its carved `Cells` | Floor between rooms: corridors, doorways, hallways, knocked-out walls |
| `PreFeature` | `Kind` (Column, Arch), `Position`, `Room`, `Span`, `AlongX` | Cathedral columns and arches |
| `BossRoom`, `SpawnRoom` | Room indices | Exit and player start |
| `ExitEntrances` | Cells just outside the exit room | Where locked exit doors go |

**Room graph.** `LinkRooms()` floods out of each room through non-room floor and records every room it reaches in `RoomLinks`. `RoomHops(start, blocked)` then counts rooms walked through, optionally never passing a blocked room; `OuterEntrances(room, start)` finds the ways into a room from the rest of the level.

**ASCII.** `ToAscii()` prints the grid one character per tile, highest y first, so it reads like the level seen from above. `FromAscii()` reads such a map back (rooms and roles are not part of the text).

## Stage one: the layout generators

Each generator implements `IPredungeonGenerator.Generate()` and returns a `Predungeon` with rooms, floor and a chosen boss and spawn room, or null when it gives up. `Generator.CreatePredungeonGenerator` picks one by Dungeon Type.

```mermaid
flowchart TD
    subgraph rc["Rooms And Corridors"]
        rc1["Pick the boss room<br/>Random index under RoomCount"] --> rc2["Place rooms<br/>Random rects, kept apart"]
        rc2 --> rc3["Connect nearest rooms<br/>Each to a few closest rooms"]
        rc3 --> rc4["Connect islands<br/>Join cut-off groups into one"]
        rc4 --> rc5["Spawn: farthest room<br/>Straight line from the boss"]
    end
    subgraph cat["Cathedral"]
        cat1["Place the spine<br/>Two end rooms and a hall"] --> cat2["Columns and arches<br/>Features in the spine rooms"]
        cat2 --> cat3["Bud rooms recursively<br/>Off each end, switching axis"]
        cat3 --> cat4["Roll treasure shape<br/>20% per bud, if it fits"]
        cat4 --> cat5{"Enough floor?"}
        cat5 -- no --> cat1
        cat5 -- yes --> cat6["Boss: largest bud room<br/>Spawn: farthest from it"]
    end
    subgraph cata["Catacombs"]
        cata1["Subdivide the map<br/>Room, then recurse 4 strips"] --> cata2["Record hallways<br/>Child to parent, facing sides"]
        cata2 --> cata3["Draw hallways<br/>Z-shaped, 1 to 3 tiles wide"]
        cata3 --> cata4["Wall off the floor<br/>Rock touching floor: Wall"]
        cata4 --> cata5["Fill voids<br/>Glue rooms onto walls"]
        cata5 --> cata6{"900 floor, connected?"}
        cata6 -- no --> cata1
        cata6 -- yes --> cata7["Boss: largest room<br/>Spawn: farthest from it"]
    end
```

A "no" at a check throws the whole layout away and starts again, up to Max Attempts.

### Rooms And Corridors (`RoomsAndCorridorsGenerator`)

- Rooms are random rectangles, retried up to 500 times per room until each sits Min Distance Between Rooms from the others; too many failures returns null.
- Each room digs corridors to a random number (up to Amount Of Adjacent Rooms To Connect) of its nearest rooms, each pair only once.
- Islands: while some rooms are unreachable, the closest unreached room is joined to the reached ones.
- Corridors are straight when the points line up, otherwise an L with a random first leg.

### Cathedral (`CathedralGenerator`)

- The spine is two square end rooms (Spine Room Size) joined by a hall (Spine Corridor Length x Width), laid end to end and centred. If it does not fit the grid, generation fails immediately.
- Columns go in the end rooms and arches line the hall, as `PreFeature`s.
- Budding (Diablo's `L5roomGen`): each room places a new room past the middle of each end along the current axis when the space plus a 1-tile ring is solid, cuts a doorway through the wall between them, then buds from the new rooms along the other axis. Axis Switch Chance flips the axis.
- A bud may take a treasure template's footprint (Treasure Room Chance), turned so its doorway faces the parent; `EntrySide` records that direction.
- Layouts under Min Walkable Tiles are retried. Layouts with fewer treasure-shaped rooms than Treasure Room Count are also retried, falling back to the first otherwise good one.
- The boss gets the largest non-spine room; the spawn is the room whose centre is farthest from it.

### Catacombs (`CatacombsGenerator`)

- `CreateRoom` places a room of Min to Max Room Size at a random spot in its area, records a hallway back to its parent, then recurses into the four strips around it (left and right strips full height, above and below only the room's width), each kept Room Spacing tiles away.
- A subdivided room may take a treasure template's shape. It then stops recursing, so its single hallway is its only way in.
- Hallways are drawn after all rooms: a Z from a random tile on the parent's facing side, across the gap, into the child. Width is 1 to Max Hallway Width; into a treasure room it is 1 and lands mid-wall. A hallway that would cut into another treasure room turns that room ordinary.
- `WallOffFloor` marks every rock tile touching floor as Wall.
- Fill voids picks wall tiles with floor behind and rock in front, fits a rectangle of 5 x 5 up to 13 x 15 into the rock (shrinking until it fits), carves it as a new room, and knocks out every shared wall tile so it opens straight onto the existing floor. It never touches treasure rooms.
- The layout restarts unless it reaches Min Floor Tiles and every floor tile is reachable.

### Hell (`HellGenerator`)

- Read `HellParameters` from the separate `HellSettings` asset, or a per-generation `.Hell` override.
- Place two to four large square arenas in a compact chain, using a U-shaped four-room arrangement. Random horizontal/vertical reflection changes the orientation. Every connector is only Hallway Length tiles long; there are no dangling corridors. The common floor border is retained.
- Return a standard `Predungeon`, using the shared room-role, floor/wall, actor and exit pipeline. The first room is the player start, the last is the final boss/exit.
- After entity creation, `Generator.SetupHellArenas` identifies every contiguous opening along each room's boundary and sizes the Hell Settings barrier prefab to cover it. `BossRoomEncounter` activates when the player moves fully inside, seals the entrances, spawns boss-prefab variants away from the player, and reopens the room once its required bosses have died. The existing final-room boss is enrolled in its encounter instead of duplicated.
- `QaExitZone.RequireEncounters` prevents completion until every arena is cleared. Trigger-stay handling also permits completion if the player is already standing at the exit when it becomes available. Other levels have no required encounters and retain their original exit conditions.
- Type assets hold the sigil, barrier and boss roster; common GenerationSettings and enemy prefab components retain shared counts and combat stats. The HUD reports arena progress. Dead-room projectiles are cancelled when the encounter clears.
- `PlaceHellCover` adds the configured destructible-cover prefab in spaced pairs inside each arena, reserving the centre and entrances. Boss spawn candidates exclude cover clearance. `BreakableCover` owns crate health, hit flashes, immediate collision removal and short-lived non-colliding debris. EnemyBrain targets intervening cover; EnemyProjectile carries separate cover damage. Both player and enemy melee respect cover obstruction.
- The optional regular monster list still supports a shuffled index deck (`Distribute Enemy Varieties`). Default Hell now supplies its combatants through boss encounters, with ordinary spawn counts zero. `EnemyBrain` handles melee/ranged behavior; projectiles keep the existing QA Enemy classification.

## Room roles

`RoomRoleAssigner.Assign` is stage one's last pass and is shared by every predungeon type. It gives each `PreRoom` exactly one role, in a fixed order, so earlier roles always get first pick. Distances are counted in rooms walked through (`RoomHops`), not tiles.

1. **Spawn and exit.** The layout generator already chose them; every other room starts as Normal.
2. **Room graph.** `LinkRooms` records which rooms reach each other without passing through a third.
3. **Keys** (only when Exit Requires Key is on).
    1. Candidates are free rooms reachable from spawn without passing the exit room. Rooms at least Min Key Distance From Exit away are preferred, and rooms without a treasure shape are preferred over those with one.
    2. One key: the candidate farthest from spawn. If none is far enough from the exit, the one farthest from the exit instead.
    3. Several keys (Catacombs, Exit Key Count): the first is a random candidate; each next key goes in the candidate farthest, centre to centre, from every key already placed. When the far-enough rooms run out, any reachable room is used.
    4. `ExitEntrances` is filled with the tiles just outside the exit room, for door-based locks.
4. **Treasure.** Farthest-point sampling over treasure-shaped rooms: each pick is the one farthest from every treasure room already placed, at least Min Treasure Separation rooms away, preferring dead ends (rooms with one link).
5. **Puzzles.** Random free rooms, preferring those without a treasure shape.

If any role runs out of rooms, the assigner logs a warning and the level is built with fewer. Only the generator's built `Room` objects carry the roles from here on: `Generator.AssignRoomTypes` copies them over in the same order.

## Stage two: building the level

`Generator.Generate` turns the finished `Predungeon` into GameObjects in one fixed order. Later steps scan what earlier ones spawned, so the order matters.

```mermaid
flowchart TD
    tiles["BuildTiles<br/>Floor for rooms and corridors, then any loose floor"] --> walls["Walls and corners<br/>GenerateWalls, then DoubleCheckCorners fixes corners"]
    walls --> doors["Doors<br/>GenerateDoors at every 1-tile doorway"]
    doors --> types["Room types<br/>AssignRoomTypes copies roles; lists puzzle rooms"]
    types --> content["Room content<br/>GenerateContent: wall objects and decor; corner fixes"]
    content --> features["Features and treasure rooms<br/>Columns, arches; template prefabs over treasure rooms"]
    features --> entities["Spawn entities<br/>Player, boss and enemies, then the exit zone"]
    entities --> exit["Lock the exit, place keys<br/>ExitLock on each exit-room door; keys in key rooms"]
    exit --> loot["Ground loot<br/>SpawnQaPlaceholders (currently commented out)"]
    loot --> puzzles["Puzzles<br/>Puzzle per puzzle room, its doors locked"]

    doors -. Catacombs .-> cDoors["Skipped<br/>Openings stay open"]
    entities -. Catacombs .-> cSenses["Sharper enemies<br/>Sight 10, chase 6 tiles past their room"]
    exit -. Catacombs .-> cGate["Exit gate<br/>Red ExitKeyGate; one key per key room"]
    puzzles -. Catacombs .-> cPuzzles["No puzzles<br/>Puzzle count forced to 0"]
```

The dotted branches are what Catacombs do instead of the step they leave from.

- **BuildTiles** creates one parent object per room, with a trigger collider the room's size, and one floor tile per cell; corridors get their own parents. Room floor tiles stay the first children, in x-then-y order, because corner and enemy placement index into them. `BuildLooseFloor` then builds any floor the room and corridor lists missed.
- **Walls and corners** look at the 8 neighbours of every floor tile and place walls, outer corners, inner corners and U corners from the settings' prefab lists.
- **Doors** go wherever a 1-tile opening separates two floor areas. Catacombs skip this step.
- **Features and treasure rooms**: Cathedral columns and arches are placed from `PreFeature`s and scaled to span their tiles. Each treasure room gets its template prefab at the room's true centre, rotated so its doorway faces `EntrySide`; chests without a pickup prefab get the settings' Loot Pickup.
- **Spawn entities** places the player in the spawn room, a boss and the exit zone in the exit room, and Min to Max Enemies Per Room elsewhere. In Catacombs every enemy then gets the sharper senses before its first frame.
- **Lock the exit, place keys**: with Exit Requires Key on, door-based types add an `ExitLock` to every door on `ExitEntrances` (creating a door where none exists); Catacombs add an `ExitKeyGate` to the exit instead. Then one key spawns in each key room, at least 2 tiles from the walls so no wall hides it.
- **Puzzles** place a puzzle in each puzzle room and hand it that room's doors to lock, skipping exit doors.

## Caves

Caves skip the predungeon entirely: `RunProgram` hands them to `GenerateCaves` (`Generator.Caves.cs`), which plans the level with `CaveLayout` and builds it directly. `CaveLayout` uses its own `System.Random` seeded from the level seed, so it does not share Unity's random stream.

**Planning (`CaveLayout.Create`)** uses the [Caves settings](DungeonTypesAndSettings.md#caves) and tries up to 32 layouts, each seeded with seed + attempt x 7919.

1. **Bud**: grow rough rectangular blocks out from each other, keeping only those joined by at least three tiles, then drop any fragment that ended up disconnected.
2. **Erode** rock with 6 or more floor neighbours (or 4 or more, one time in four) for the chosen number of passes, then open diagonal pinches.
3. **Select centres**: the entrance is the grid centre (or the first open tile), the exit is the open tile farthest from it on foot, and the remaining encounter areas are placed farthest-point, stopping when the next one would sit within 2 tiles of another.
4. **Add lava** away from encounter centres, with a bridge in the middle of each river. With **Require Bridge** on, the first river runs from wall to wall and must cut off the exit without its bridge.
5. **Accept** the plan only if every walkable tile can be reached from the entrance.

**Building (`GenerateCaves`)**:

1. One region object per centre: `Cave Entrance` (spawn), `Cave Exit` (boss and exit), `Cavern N`. Each acts as a `Room` so enemy leashes and metrics still work.
2. Each floor tile goes under the region whose centre is nearest.
3. Rock models line the cave boundary; lava, bridge tiles and pool lights are added by `CaveVisuals` using the Cave materials.
4. Puzzle rooms and the exit key are switched off. `SpawnEntities` scales enemy counts, then `GenerateCaves` scales attack windups and calls `SpawnQaPlaceholders`.
5. Pickup colliders become triggers, so loot never blocks a one-tile bridge.

## Validation, determinism and debugging

### Validation

`PcgDungeonManager.GenerateDungeon` accepts a level only if `RunProgram` returns true and `DungeonValidator.Validate` passes. The checks, in order:

| Check | Fails when |
| --- | --- |
| Something was generated | The Generator has no children |
| Spawn exists | No spawn room was chosen |
| Puzzle count | Fewer puzzle rooms were placed than requested |
| Each puzzle room | It is also the spawn or exit room, has no puzzle, has no doors, has its puzzle outside the room, or contains enemies |
| Locked exit (when Exit Requires Key is on) | No key room was placed, or there are neither locked exit doors nor an exit gate |

### Determinism

`RunProgram` calls `Random.InitState(seed)` once, and every random choice after it comes from that one stream, so a seed always rebuilds the same level. Two rules keep old seeds stable: optional features draw random numbers only when they are switched on (treasure rolls, key picks, puzzle picks), and a single-key level picks its key room exactly as before multi-key support. Caves are the exception: `CaveLayout` uses its own `System.Random` seeded from the level seed.

### Debugging

- Tick **Log Predungeon** on the Generator to print each predungeon as ASCII before it is built (not available for caves).
- `Generator.RunProgram` logs `Could not generate a <type> dungeon` when the layout generator gives up after Max Attempts.
- `RoomRoleAssigner` logs warnings when it cannot place every requested key, treasure or puzzle room; the level still builds with fewer.

### Known limitations

- Room hops count rooms walked through. In Catacombs, hallways run into each other, so one hallway can link many rooms and hop distances come out short (about 3% of seeds miss Min Key Distance From Exit).
- Catacombs choose the largest ordinary room as the exit, which can be a central room that many hallways pass through.
- Ground loot is commented out, so Loot Table currently has no effect; chests carry their own Contents.
