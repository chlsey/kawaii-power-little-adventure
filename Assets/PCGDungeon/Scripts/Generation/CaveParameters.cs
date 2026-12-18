using System;
using UnityEngine;

// One cave per player. The policy can tune a copy without changing the shared asset.
[Serializable]
public class CaveParameters
{
    [Tooltip("More passes fill in gaps and open up narrow areas.")]
    [Range(0, 4)] public int ErosionPasses = 2;
    [Range(0, 4)] public int LavaPools = 2;
    [Range(0, 3)] public int LavaRivers = 1;
    [Tooltip("Use the first river to separate spawn and exit. Its length follows the cave walls. Requires at least one river.")]
    public bool RequireBridge;
    [Tooltip("Number of adjacent walkable tiles across each bridge.")]
    [Range(1, 3)] public int BridgeWidth = 1;
    [Tooltip("Length range for rivers that can be walked around.")]
    [Range(5, 8)] public int MinRiverLength = 7;
    [Range(5, 12)] public int MaxRiverLength = 10;
    [Tooltip("Multiplier on the enemy roll in each encounter area. Zero disables enemies.")]
    [Range(0f, 3f)] public float EnemyCountScale = 1f;
    [Tooltip("Time to react before an enemy attack. Higher values give more time.")]
    [Range(0.5f, 2f)] public float EnemyWindupScale = 1f;

    // ---- Flooded caves. Every default below keeps the cave above unchanged. ----
    [Header("Flooded caves")]
    [Tooltip("Share of open cave, outside the chambers and paths, flooded with lava. Above 0 the cave becomes chambers " +
             "joined by land paths and bridges, and the pools, rivers and required bridge above are not used.")]
    [Range(0f, 1f)] public float LavaFlood;
    [Tooltip("Radius in tiles of the dry chamber kept around each encounter area when flooding.")]
    [Range(2, 5)] public int ChamberRadius = 3;
    [Tooltip("Width in tiles of the land paths that join the chambers when flooding.")]
    [Range(1, 3)] public int PathWidth = 2;
    [Tooltip("Paths that cross the lava on a bridge when flooding.")]
    [Range(0, 6)] public int Bridges;

    [Header("Encounters")]
    [Tooltip("Encounter areas that also get a swarm of monsters.")]
    [Range(0, 6)] public int SwarmCount;
    [Tooltip("Monsters in each swarm.")]
    [Range(2, 8)] public int SwarmSize = 4;
    [Tooltip("Ash Imp, Cinder Brute and Ember Caster weights (the settings' Catacombs Monsters). All zero: the settings' enemy list.")]
    [Range(0f, 2f)] public float ImpWeight, BruteWeight, CasterWeight;
    [Tooltip("Loot chests placed in encounter areas.")]
    [Range(0, 8)] public int LootCrates;

    [Header("Lava splashes")]
    [Tooltip("Chance, each time the player steps onto a land tile next to lava, that lava splashes there.")]
    [Range(0f, 0.5f)] public float LavaSplashChance;
    [Tooltip("Damage a splash deals if the player is still on its tile when it lands.")]
    [Range(0.5f, 3f)] public float LavaSplashDamage = 1f;

    [Header("Entrance guards")]
    public GameObject GuardPrefab;
    public GameObject WardenPrefab;
    [Range(0, 2)] public int Wardens;
    [Range(0, 5)] public int GuardCount;
    [Range(1, 6)] public int GuardHealth = 3;
    [Range(3f, 6f)] public float GuardRadius = 5f;
    [Range(60f, 300f)] public float GuardArc = 180f;

    public bool Flooded => LavaFlood > 0f;
    public bool UsesMonsterMix => ImpWeight + BruteWeight + CasterWeight > 0f;

    public CaveParameters Copy() => (CaveParameters)MemberwiseClone();
}
