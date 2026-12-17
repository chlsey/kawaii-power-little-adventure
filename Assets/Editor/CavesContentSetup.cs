using System.IO;
using UnityEditor;
using UnityEngine;

// One-off setup for the flooded Caves: saves the treasure room's chest as its own prefab and fills
// CavesSettings.asset with the monster roster, the chest and the authored flooded-cave defaults.
// Tools > Caves > Set Up Flooded Caves, or batch -executeMethod CavesContentSetup.Apply.
public static class CavesContentSetup
{
    private const string CavesSettings = "Assets/PCGDungeon/Settings/CavesSettings.asset";
    private const string SharedSettings = "Assets/PCGDungeon/Settings/Settings.asset";
    private const string TreasureRoom = "Assets/PCGDungeon/Prefabs/PremadeRooms/TreasureRoomPrefab.prefab";
    private const string ChestPrefab = "Assets/PCGDungeon/Prefabs/Structure/Caves/CaveLootChest.prefab";

    [MenuItem("Tools/Caves/Set Up Flooded Caves")]
    public static void Apply()
    {
        GameObject chest = SaveChestPrefab();
        var caves = AssetDatabase.LoadAssetAtPath<GenerationSettings>(CavesSettings);
        var shared = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SharedSettings);
        Data level = caves.generation;
        level.catacombsMonsters = new System.Collections.Generic.List<ObjectList>(shared.generation.catacombsMonsters);
        level.caveLootChest = chest;
        if (level.lootPickup == null) level.lootPickup = shared.generation.lootPickup;
        // Step 1: each encounter area rolls 0-2 enemies (Random.Range's maximum is exclusive), not 0-1.
        level.maxEnemiesPerRoom = 3;

        CaveParameters p = level.caves;
        p.LavaFlood = 0.85f;
        p.ChamberRadius = 3;
        p.PathWidth = 2;
        p.Bridges = 2;
        p.SwarmCount = 1;
        p.SwarmSize = 4;
        p.ImpWeight = p.BruteWeight = p.CasterWeight = 1f;
        p.LootCrates = 3;
        p.LavaSplashChance = 0.15f;
        p.LavaSplashDamage = 1f;
        EditorUtility.SetDirty(caves);
        AssetDatabase.SaveAssets();
        Debug.Log($"CAVES CONTENT SET UP: {CavesSettings} (chest {ChestPrefab}, {level.catacombsMonsters.Count} monsters)");
    }

    private static GameObject SaveChestPrefab()
    {
        var existing = AssetDatabase.LoadAssetAtPath<GameObject>(ChestPrefab);
        if (existing != null) return existing;
        Directory.CreateDirectory(Path.GetDirectoryName(ChestPrefab));
        var room = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(TreasureRoom));
        try
        {
            PrefabUtility.UnpackPrefabInstance(room, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            TreasureChest treasure = room.GetComponentInChildren<TreasureChest>(true);
            if (treasure == null) throw new System.InvalidOperationException(TreasureRoom + " has no TreasureChest");
            GameObject chest = treasure.gameObject;
            chest.transform.SetParent(null, true);
            // Keep the chest's height above the room's floor (the room template sits at the origin).
            chest.transform.position = new Vector3(0f, chest.transform.position.y, 0f);
            chest.transform.rotation = Quaternion.identity;
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(chest, ChestPrefab);
            Object.DestroyImmediate(chest);
            return saved;
        }
        finally
        {
            Object.DestroyImmediate(room);
        }
    }
}
