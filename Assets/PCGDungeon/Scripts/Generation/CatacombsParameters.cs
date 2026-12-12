// The inputs to the catacombs predungeon generator. Defaults follow Diablo's
// catacombs, scaled from its 40x40 map (1-tile border) up to the cathedral's
// 50x50 (3-tile border). Plain data, like CathedralParameters, so a policy can
// fill them in; PcgGenerationParameters.Catacombs overrides the settings asset when set.

using System;
using UnityEngine;
using UnityEngine.Serialization;

[Serializable]
public class CatacombsParameters
{
    public int GridWidth = 50;
    public int GridHeight = 50;

    // Floor size of each room recursive subdivision places, picked per side.
    // Diablo uses 4 to 9 tiles, walls included.
    public int MinRoomSize = 4;
    public int MaxRoomSize = 10;
    // Tiles kept between a room and the rooms subdivided around it, so each keeps
    // its own wall and every hallway has a gap to cross.
    public int RoomSpacing = 2;
    // Hallways are 1 to this many tiles wide. Hallways into treasure rooms are always 1.
    public int MaxHallwayWidth = 3;

    // Fill voids glues extra rooms onto walls that face empty space. Diablo's are
    // 5x5 to 12x14; width runs along the wall they are glued to, depth away from it.
    public int MinVoidRoomSize = 5;
    public int MaxVoidRoomWidth = 13;
    public int MaxVoidRoomDepth = 15;
    public int FillVoidAttempts = 200;

    // Chance that a subdivided room takes a treasure room template's fixed shape.
    // Such rooms become dead ends; only some of them become treasure rooms.
    [Range(0f, 1f)] public float TreasureRoomChance = 0.2f;

    // Enemies here are meant to be the level's main challenge: they spot the player from
    // farther away (other levels use 6) and keep chasing this many tiles past their own
    // room's walls (other levels stop at the wall), out into the hallways.
    public float EnemySightRange = 10f;
    public float EnemyChasePastRoom = 6f;

    // With the settings' Exit Requires Key on, this many keys are spread across the
    // level, and the exit stays red and shut until the player holds all of them.
    [Min(1)] public int ExitKeyCount = 3;

    // Multiplies each room's enemy draw from the settings (min/max enemies per room). 1 keeps the
    // draw exactly as it is; otherwise the fraction left over becomes one more enemy by chance, so
    // the expected count scales linearly.
    [Min(0f)] public float EnemyCountScale = 1f;

    // Puzzle set rooms: square rooms of PuzzleRoomSize carved while subdividing, each with exactly two
    // 1-tile doorways (an entrance and an exit straight across from it) and a lever. Both doorways close
    // behind the player (the Hell arena barrier) until the lever is pulled. They are kept like treasure
    // templates (no hallway or fill-voids room may open a third way in), and a layout is retried until
    // it has this many. A pulled lever reopens the room, so keys and the exit may lie beyond one.
    // 0 leaves today's levels unchanged.
    [Min(0)] public int PuzzleRoomCount = 0;
    [Min(5)] public int PuzzleRoomSize = 5;

    // Optional arenas: ordinary rooms with one or two doorways that close behind the player until the
    // monsters inside are dead. Nothing the level needs lies behind an arena, so every one can be skipped.
    [FormerlySerializedAs("SealedRoomCount"), Min(0)] public int ArenaRoomCount = 0;
    // Smallest side an arena may have, so there is space to fight and dodge.
    [FormerlySerializedAs("SealedRoomMinSize"), Min(4)] public int ArenaRoomMinSize = 6;
    // Monsters per arena, drawn from the Hell Settings' room boss roster.
    [Range(1, 3)] public int ArenaEnemyMin = 1;
    [Range(1, 3)] public int ArenaEnemyMax = 3;
    // Breakable crates per arena, for cover against shots.
    [Range(0, 6)] public int ArenaCoverCrates = 4;
    // Training curriculum: arenas spawn the settings' basic enemy list (the original Enemy) instead of
    // the Hell champions, given ArenaBasicEnemyHealth each (the champions average 7: Imp 5, Brute 10,
    // Caster 6; the basic Enemy prefab has 3). Ignores the monster mix weights for arenas.
    public bool ArenaBasicEnemies = false;
    [Min(0.5f)] public float ArenaBasicEnemyHealth = 7f;

    // Monster mix: relative weights for the Hell monsters in GenerationSettings' Catacombs Monsters
    // list (Ash Imp, Cinder Brute, Ember Caster, in that order). Ordinary rooms draw each enemy by these
    // weights, and arenas draw their champions (Hell Settings' room bosses, same order) by them too.
    // All three 0 keeps the settings' own enemy list and the arenas' fixed rotation, as before.
    //   Imp: fast, weak, 0.25 s windup - tests reaction.  Brute: slow, hits hard, 0.85 s windup.
    //   Caster: ranged shots, 0.65 s windup - tests dodging and cover.
    [Min(0f)] public float ImpWeight = 0f;
    [Min(0f)] public float BruteWeight = 0f;
    [Min(0f)] public float CasterWeight = 0f;
    // Multiplies every Catacombs enemy's attack windup (ordinary rooms and arenas). Below 1 gives the
    // player less time to step out of a swing or shot; above 1 gives more. 1 keeps each prefab's own.
    [Range(0.25f, 3f)] public float EnemyWindupScale = 1f;

    public bool UsesMonsterMix => ImpWeight + BruteWeight + CasterWeight > 0f;

    // The layout restarts until fill voids reaches this many floor tiles. Diablo asks
    // for 700 of its 38x38 interior; this is the same share of our 44x44 one.
    public int MinFloorTiles = 900;
    public int MaxAttempts = 100;
}
