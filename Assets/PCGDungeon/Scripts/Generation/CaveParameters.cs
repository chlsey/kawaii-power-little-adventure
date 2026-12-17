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
    [Range(0.25f, 2f)] public float EnemyWindupScale = 1f;

    [Header("Entrance cavern")]
    public GameObject GuardPrefab;
    public GameObject WardenPrefab;
    [Range(0, 2)] public int Wardens;
    [Range(0, 5)] public int GuardCount;
    [Range(1, 6)] public int GuardHealth = 3;
    [Range(3f, 6f)] public float GuardRadius = 5f;
    [Range(60f, 300f)] public float GuardArc = 180f;

    public CaveParameters Copy() => (CaveParameters)MemberwiseClone();
}
