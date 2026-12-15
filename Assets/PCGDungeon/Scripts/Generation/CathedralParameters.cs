// The inputs to the cathedral predungeon generator. Defaults follow Diablo's
// cathedral. They are plain data so a policy can fill them in the same way it
// fills PcgGenerationParameters; PcgGenerationParameters.Cathedral overrides
// the CathedralSettings asset when set.

using System;
using UnityEngine;

public enum SpineAxis
{
    Random,
    X,
    Y
}

[Serializable]
public class CathedralParameters
{
    // The default dumbbell spine (10 + 16 + 10 tiles) plus the wall border needs more than 40.
    public int GridWidth = 50;
    public int GridHeight = 50;

    public SpineAxis SpineAxis = SpineAxis.Random;
    // The spine is a dumbbell: two square rooms joined by a long, narrower hall.
    public int SpineRoomSize = 10;
    public int SpineCorridorLength = 16;
    public int SpineCorridorWidth = 6;

    // Each budded room picks its width and height from these.
    public int[] BudSizes = { 2, 4, 6 };
    // Four columns stand in each end room, this many tiles in from its walls.
    public int ColumnInset = 3;
    // Arches line both sides of the hall, each spanning this many tiles and standing
    // this many tiles in from the hall's walls.
    public int ColonnadeSpacing = 2;
    public int ColonnadeInset = 1;

    // Budded rooms are separated from their parent by a wall with a doorway this wide.
    public int DoorwayWidth = 1;
    // Chance, each time a room buds, of switching the axis it buds along.
    [Range(0f, 1f)] public float AxisSwitchChance = 0.25f;
    // Chance that a budded room takes a treasure room template's fixed shape. Only
    // some of these become treasure rooms, picked apart from each other once the layout is done.
    [Range(0f, 1f)] public float TreasureRoomChance = 0.2f;

    // The layout is scrapped and regenerated until it has this many floor tiles.
    public int MinWalkableTiles = 500;
    public int MaxAttempts = 100;

    // Challenge controls, named and meant as in CatacombsParameters, so a PCG policy tunes both levels alike.
    // The defaults keep today's cathedral.

    // With the settings' Exit Requires Key on, this many keys are spread across the level.
    [Min(1)] public int ExitKeyCount = 1;
    // Off: the exit room's doors stay locked until the player uses one holding every key (ExitLock).
    // On: the exit itself stays red and shut until the player holds every key, as in the catacombs
    // (ExitKeyGate). The QA agent cannot open locked doors, so its training trials turn this on.
    public bool ExitKeyGate = false;
    // Multiplies each room's enemy draw from the settings (min/max enemies per room), as in the catacombs.
    [Min(0f)] public float EnemyCountScale = 1f;

    // Budded rooms that close behind the player until their challenge is beaten. While budding, a room
    // with space may become one instead of an ordinary room, until these many are placed; a layout is
    // retried until it has them. 0 leaves today's levels unchanged.
    // Puzzle set rooms: PuzzleRoomSize square, with a lever one tile in from the walls and off every line
    // through a doorway. A pulled lever reopens the room, so rooms budded beyond one, keys and the exit
    // included, are still on the way. The cathedral takes its puzzle rooms from here, not from the
    // settings' Puzzle Room Count.
    [Min(0)] public int PuzzleRoomCount = 0;
    [Min(5)] public int PuzzleRoomSize = 5;
    // Optional arenas: ArenaRoomSize square, they reopen once the monsters inside are dead. Nothing the
    // level needs (the exit, a key) lies in or behind one, so every arena can be skipped.
    [Min(0)] public int ArenaRoomCount = 0;
    [Min(6)] public int ArenaRoomSize = 8;
    // Monsters per arena, crates for cover, and the basic-enemy curriculum: see CatacombsParameters.
    [Range(1, 3)] public int ArenaEnemyMin = 1;
    [Range(1, 3)] public int ArenaEnemyMax = 3;
    [Range(0, 6)] public int ArenaCoverCrates = 4;
    public bool ArenaBasicEnemies = false;
    [Min(0.5f)] public float ArenaBasicEnemyHealth = 7f;

    // Monster mix (GenerationSettings' Catacombs Monsters: Ash Imp, Cinder Brute, Ember Caster) and windup
    // scale, as in CatacombsParameters. All three weights 0 keeps the settings' enemy list.
    [Min(0f)] public float ImpWeight = 0f;
    [Min(0f)] public float BruteWeight = 0f;
    [Min(0f)] public float CasterWeight = 0f;
    [Range(0.25f, 3f)] public float EnemyWindupScale = 1f;

    public bool UsesMonsterMix => ImpWeight + BruteWeight + CasterWeight > 0f;
}
