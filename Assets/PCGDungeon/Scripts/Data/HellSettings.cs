using UnityEngine;

// Hell-specific layout/decor; GenerationSettings keeps the common models, loot and spawn counts.
[CreateAssetMenu(menuName = "Hell Settings")]
public sealed class HellSettings : ScriptableObject
{
    public HellParameters parameters = new HellParameters();
    public GameObject sigilPrefab;
    [Header("Boss arenas")]
    public GameObject arenaBarrierPrefab;
    public GameObject[] roomBosses;
    [UnityEngine.Serialization.FormerlySerializedAs("bossesPerRoom")]
    [Range(1, 3)] public int minEnemiesPerRoom = 1;
    [Range(1, 3)] public int maxEnemiesPerRoom = 3;
    [Header("Destructible cover")]
    public GameObject coverCratePrefab;
    [Range(0, 6)] public int coverCratesPerRoom = 4;

    public int RollEnemyCount()
    {
        int min = Mathf.Clamp(minEnemiesPerRoom, 1, 3);
        int max = Mathf.Clamp(maxEnemiesPerRoom, min, 3);
        return Random.Range(min, max + 1); // Integer upper bound is exclusive.
    }
}
