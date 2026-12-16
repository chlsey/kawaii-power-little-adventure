using System;
using UnityEngine;

// Hell: a chain of sealed arenas, each locked until its monsters die; the exit waits for all of them.
// Every default below reproduces today's levels, with no extra random draws.
[Serializable]
public class HellParameters
{
    // Grows automatically when the rooms need more space (see HellGenerator).
    public int GridSize = 32;
    // Arenas the player must get through, spawn and boss rooms included. Up to 4 the rooms form today's
    // U; more continue it as a two-wide serpentine.
    [Range(2, 8)] public int RoomCount = 4;
    public int MinRoomSize = 10;
    public int MaxRoomSize = 12;
    [Range(1, 3)] public int HallwayLength = 2;
    [Range(1, 3)] public int DoorwayWidth = 2;

    // Waves per arena: when one wave dies, the next spawns while the room stays sealed. The Hell Warden
    // fights in its room's first wave.
    [Range(1, 4)] public int WavesPerRoom = 1;
    // Monsters per wave. 0 keeps Hell Settings' random 1-3.
    [Range(0, 5)] public int EnemiesPerWave = 0;
    // Relative weights for the champions (Hell Settings' room bosses: Imp, Brute, Caster). All three 0 keeps
    // today's fixed rotation, which starts at a different champion in each room.
    [Min(0f)] public float ImpWeight = 0f;
    [Min(0f)] public float BruteWeight = 0f;
    [Min(0f)] public float CasterWeight = 0f;
    // Rooms with a Hell Warden. The last room always has one; extra boss rooms are the middle rooms nearest
    // the end. Never the spawn room.
    [Range(1, 7)] public int BossRoomCount = 1;
    // Multiplies every monster's attack windup (below 1: less time to dodge).
    [Range(0.25f, 3f)] public float EnemyWindupScale = 1f;
    // Multiplies every monster's health, the Warden's included.
    [Range(0.25f, 4f)] public float EnemyHealthScale = 1f;
    // Breakable cover crates per arena. -1 keeps Hell Settings' count.
    [Range(-1, 6)] public int CoverCrates = -1;

    public bool UsesMonsterMix => ImpWeight + BruteWeight + CasterWeight > 0f;
}
