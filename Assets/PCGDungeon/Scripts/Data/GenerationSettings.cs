using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(menuName = "Generation Settings")]
public class GenerationSettings : ScriptableObject
{
    [SerializeField] public Data generation;
}

// Which generator lays out the level. Add a value here and a case in
// Generator.CreatePredungeonGenerator for each new predungeon-based type; Caves
// is the exception, sent to Generator.GenerateCaves by RunProgram instead.
public enum DungeonType
{
    RoomsAndCorridors,
    Cathedral,
    Catacombs,
    // Built by Generator.GenerateCaves from a CaveLayout, not from a predungeon.
    Caves,
    Hell
}

[Serializable]
public class Data
{
    [Header("Level type")]
    [SerializeField] public DungeonType dungeonType;
    [Header("Caves only")]
    public CaveParameters caves = new CaveParameters();
    public Material caveFloorMaterial;
    public Material caveRockMaterial;
    public Material caveLavaMaterial;
    [Tooltip("Chest placed by the Caves' Loot Crates setting (a TreasureChest; its contents are its own).")]
    public GameObject caveLootChest;
    public Material caveWoodMaterial;
    // Parameters for the Cathedral dungeon type. Empty uses the CathedralParameters defaults.
    [SerializeField] public CathedralSettings cathedral;
    [SerializeField] public HellSettings hell;
    // Parameters for the Catacombs dungeon type.
    [SerializeField] public CatacombsParameters catacombs = new CatacombsParameters();

    [SerializeField] public int minRooms;
    [SerializeField] public int maxRooms;

    [SerializeField] public int amountOfAdjacentRoomsToConnect;

    //Make Minimum of 2
    [SerializeField] public int minRoomWidth;
    [SerializeField] public int maxRoomWidth;

    [SerializeField] public int minRoomHeight;
    [SerializeField] public int maxRoomHeight;

    [SerializeField] public int minBossRoomWidth;
    [SerializeField] public int maxBossRoomWidth;

    [SerializeField] public int minBossRoomHeight;
    [SerializeField] public int maxBossRoomHeight;

    [SerializeField] public int areaWidth;
    [SerializeField] public int areaHeight;
    
    [SerializeField] public int minDistanceBetweenRooms;

    [SerializeField] public List<ObjectList> walls = new List<ObjectList>();
    [SerializeField] public List<ObjectList> outerCorners = new List<ObjectList>();
    [SerializeField] public List<ObjectList> innerCorners = new List<ObjectList>();
    [SerializeField] public bool deleteInnerCorners;
    [SerializeField] public List<ObjectList> uCorners = new List<ObjectList>();
    [SerializeField] public List<ObjectList> squareCorners = new List<ObjectList>();
    [SerializeField] public List<ObjectList> doors = new List<ObjectList>();
    [SerializeField] public List<Vector3> doorsDisplacements;
    [SerializeField] public List<ObjectList> flooring = new List<ObjectList>();

    [SerializeField] public GameObject player;

    [SerializeField] public int minEnemiesPerRoom;
    [SerializeField] public int maxEnemiesPerRoom;

    [SerializeField] public List<ObjectList> enemies = new List<ObjectList>();
    [Tooltip("Shuffle through the enemy list before repeating a type. Off retains independent random picks.")]
    public bool distributeEnemyVarieties;
    [Tooltip("Catacombs monster mix: Ash Imp, Cinder Brute, Ember Caster, in that order. Used when the Catacombs Imp/Brute/Caster weights are not all 0.")]
    public List<ObjectList> catacombsMonsters = new List<ObjectList>();
    [SerializeField] public List<ObjectList> bosses = new List<ObjectList>();
    [SerializeField] public List<ObjectList> breakables = new List<ObjectList>();
    [SerializeField] public List<ObjectList> staticObjects = new List<ObjectList>();
    [SerializeField] public List<ObjectList> wallObjects = new List<ObjectList>();

    [SerializeField] public int wallObjConsequitiveDistance;
    [SerializeField] public List<Vector3> wallObjDisplacements;

    [Range(0, 100)]
    [SerializeField] public int cornerObjectsRate;
    [Range(0, 100)]
    [SerializeField] public int destroyablesRate;

    [SerializeField] public List<ObjectList> middleObjects = new List<ObjectList>();
    [Range(0, 100)]
    [SerializeField] public int middleObjectsRate;

    // Pickup prefab (with QaLootPickup) used for items that have no pickup prefab of their own.
    // Empty falls back to the green placeholder cube.
    [SerializeField] public GameObject lootPickup;
    // Items rolled for each powerup slot. Empty keeps the plain QA powerups.
    [SerializeField] public List<LootEntry> lootTable = new List<LootEntry>();

    // Rooms that lock the player in until a puzzle is solved. Never the spawn or boss room.
    [Min(0)]
    [SerializeField] public int puzzleRoomCount;
    // Puzzle prefabs (each with a RoomPuzzle component). Empty uses a placeholder lever.
    [SerializeField] public List<ObjectList> puzzles = new List<ObjectList>();

    // Fixed-shape loot rooms. The cathedral carves some budded rooms to these shapes
    // and treasureRoomCount of them, spread apart, become treasure rooms.
    [SerializeField] public List<RoomTemplate> treasureRooms = new List<RoomTemplate>();
    [Min(0)]
    [SerializeField] public int treasureRoomCount;
    // Rooms walked through between any two treasure rooms.
    [Min(0)]
    [SerializeField] public int minTreasureSeparation = 2;

    // Places a key in a room far from the exit; the exit room stays shut without it.
    // Off for QA and training, since the trained models cannot pick up keys or open doors.
    [SerializeField] public bool exitRequiresKey;
    // The key item. Empty spawns a gold placeholder key.
    [SerializeField] public KeyDefinition exitKey;
    // Rooms walked through between the key room and the exit room.
    [Min(0)]
    [SerializeField] public int minKeyDistanceFromExit = 3;

    // Level exit model. Empty builds a glowing pillar and light as a placeholder.
    [SerializeField] public GameObject exitPrefab;
    // Off: touching the exit completes the level (what the QA bot and trained models do).
    // On: the player must also press Interact next to it.
    [SerializeField] public bool exitRequiresInteract;
}

// A room with a fixed shape and its own decor, built from a prefab. Author the
// prefab with its doorway in the middle of its south (-Z) wall; the generator
// turns it to face the room it budded from.
[System.Serializable]
public class RoomTemplate
{
    public GameObject prefab;
    // Floor size in tiles: x along the doorway wall, y away from it.
    public Vector2Int size = new Vector2Int(4, 4);
}

[System.Serializable]
public class LootEntry
{
    public ItemDefinition item;
    [Min(0)] public int weight = 1;
}

[System.Serializable]
public class ObjectList
{
    public GameObject gameObject;

    public string name;
    //Can add other variables if wanted
}
