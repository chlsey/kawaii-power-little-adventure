// The inputs to the catacombs predungeon generator. Defaults follow Diablo's
// catacombs, scaled from its 40x40 map (1-tile border) up to the cathedral's
// 50x50 (3-tile border). Plain data, like CathedralParameters, so a policy can
// fill them in; PcgGenerationParameters.Catacombs overrides the settings asset when set.

using System;
using UnityEngine;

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

    // Optional sealed rooms: ordinary rooms with one or two doorways that close behind the player
    // (the Hell arena barrier) until the room's challenge is beaten. Nothing else lies behind
    // a sealed room, so every one can be skipped. 0 leaves today's levels unchanged.
    [Min(0)] public int SealedRoomCount = 0;
    // Smallest side a sealed room may have, so an arena has space to fight and dodge.
    [Min(4)] public int SealedRoomMinSize = 6;
    // Share of sealed rooms that hold a monster arena; the rest hold a puzzle.
    [Range(0f, 1f)] public float SealedArenaShare = 1f;
    // Monsters per arena, drawn from the Hell Settings' room boss roster.
    [Range(1, 3)] public int ArenaEnemyMin = 1;
    [Range(1, 3)] public int ArenaEnemyMax = 3;
    // Breakable crates per arena, for cover against shots.
    [Range(0, 6)] public int ArenaCoverCrates = 4;

    // The layout restarts until fill voids reaches this many floor tiles. Diablo asks
    // for 700 of its 38x38 interior; this is the same share of our 44x44 one.
    public int MinFloorTiles = 900;
    public int MaxAttempts = 100;
}
