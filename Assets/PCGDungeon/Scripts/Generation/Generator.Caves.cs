using System.Collections.Generic;
using UnityEngine;

public partial class Generator
{
    public CaveLayout CurrentCaveLayout { get; private set; }
    // The cave parameters this level was built with (the monster mix reads them through Challenge).
    public CaveParameters CurrentCaves { get; private set; }

    private bool GenerateCaves(PcgGenerationParameters parameters)
    {
        CaveParameters caves = parameters.Caves ?? generationSettings.generation.caves;
        CurrentCaves = caves;
        CurrentCaveLayout = CaveLayout.Create(parameters, caves);
        if (CurrentCaveLayout == null)
        {
            Debug.LogError($"Could not create connected Caves for seed {parameters.Seed}. Check map size, lava counts and bridge requirements.");
            return false;
        }
        CaveLayout plan = CurrentCaveLayout;
        // Caves skip the predungeon, so BuildTiles never allocates these for them.
        area = new GameObject[plan.Width, plan.Height];
        parents = new GameObject[rooms];
        parentRooms = new Room[rooms];
        // Cave 'rooms' are encounter regions for existing metrics/enemy leashes, not boxed rooms.
        for (int i = 0; i < rooms; i++)
        {
            var region = new GameObject(i == 0 ? "Cave Entrance" : i == 1 ? "Cave Exit" : "Cavern " + i);
            region.tag = "Room";
            region.transform.SetParent(transform, false);
            region.transform.position = new Vector3(plan.Centres[i].x, 0f, plan.Centres[i].y);
            parents[i] = region;
            parentRooms[i] = region.AddComponent<Room>();
            parentRooms[i].Type = i == 0 ? RoomType.Spawn : i == 1 ? RoomType.Boss : RoomType.Normal;
            parentRooms[i].GeneratedSize = new Vector2Int(maxRoomWidth, maxRoomHeight);
        }
        playerSpawnRoom = parentRooms[0];
        bossSpawnRoom = parentRooms[1];
        var visualRoot = new GameObject("Cave rock and lava");
        visualRoot.transform.SetParent(transform, false);
        CaveVisuals visuals = visualRoot.AddComponent<CaveVisuals>();
        visuals.Initialize(generationSettings.generation, walls[0].gameObject.GetComponentInChildren<MeshFilter>().sharedMesh);

        // All floor children are added before any content, as required by the existing spawn routines.
        for (int x = 1; x < plan.Width - 1; x++) for (int y = 1; y < plan.Height - 1; y++)
        {
            if (!plan.Walkable(x, y)) continue;
            if ((caves.RequireBridge || caves.Flooded) && plan.Bridge[x, y])
                occupiedTiles.Add(new Vector2Int(x, y));
            int owner = CaveOwner(x, y);
            GameObject tile = Instantiate(flooring[0].gameObject, new Vector3(x, 0f, y), Quaternion.identity, parents[owner].transform);
            tile.name = $"Cave Floor ({x}, {y})";
            area[x, y] = tile;
            visuals.Floor(tile, x, y);
        }
        for (int i = 0; i < rooms; i++)
        {
            Vector3 centre = parents[i].transform.position;
            Vector3 min = centre, max = centre;
            foreach (Transform tile in parents[i].transform) { min = Vector3.Min(min, tile.position); max = Vector3.Max(max, tile.position); }
            parentRooms[i].GeneratedSize = new Vector2Int(
                Mathf.CeilToInt(Mathf.Max(centre.x - min.x, max.x - centre.x) * 2f) + 3,
                Mathf.CeilToInt(Mathf.Max(centre.z - min.z, max.z - centre.z) * 2f) + 3);
        }
        for (int x = 1; x < plan.Width - 1; x++) for (int y = 1; y < plan.Height - 1; y++)
        {
            if (plan.Lava[x, y])
            {
                visuals.LavaTile(new Vector3(x, 0.11f, y), plan.Bridge[x, y]);
                if (plan.Bridge[x, y]) visuals.BridgeTile(new Vector3(x, 0.13f, y), plan.Lava[x + 1, y] || plan.Lava[x - 1, y]);
            }
            if (plan.Floor[x, y]) continue;
            bool boundary = false;
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) boundary |= plan.Floor[x + dx, y + dy];
            if (!boundary) continue;
            GameObject rock = Instantiate(walls[0].gameObject, new Vector3(x, 0.8f, y), Quaternion.identity, visualRoot.transform);
            rock.name = "Cave Rock";
            rock.transform.localScale = Vector3.one;
            visuals.Rock(rock, x, y);
        }
        foreach (Vector2Int pool in plan.Pools) visuals.PoolLight(new Vector3(pool.x + 0.5f, 1f, pool.y + 1f));
        puzzleRoomCount = 0; // This open cave has no artificial door-locked rooms.
        exitRequiresKey = false; // Nor doors to lock the exit behind, so the validator must not expect a key.
        if (caves.GuardCount > 0)
        {
            if (caves.GuardPrefab == null || caves.WardenPrefab == null) throw new System.InvalidOperationException("Missing cave guard prefab.");
            // Leave the path behind the player open. Reserve the sentries' tiles before random spawns.
            int count = Mathf.Clamp(caves.GuardCount, 1, 5);
            for (int i = 0; i < count; i++)
            {
                float angle = count == 1 ? 0f : caves.GuardArc * (i / (count - 1f) - 0.5f);
                var offset = Quaternion.Euler(0, angle, 0) * Vector3.forward * caves.GuardRadius;
                var position = playerSpawnRoom.transform.position + offset;
                // Place the tougher melee guards in the middle, with ranged support on the flanks.
                int firstWarden = (count - caves.Wardens) / 2;
                bool warden = i >= firstWarden && i < firstWarden + caves.Wardens;
                var prefab = warden ? caves.WardenPrefab : caves.GuardPrefab;
                var guard = Instantiate(prefab, position, Quaternion.LookRotation(-offset), playerSpawnRoom.transform);
                guard.GetComponent<QaEnemy>().SetHealth(caves.GuardHealth * (warden ? 4 : 1));
                occupiedTiles.Add(Vector2Int.RoundToInt(new Vector2(position.x, position.z)));
            }
        }
        SpawnEntities(Mathf.Clamp(caves.EnemyCountScale, 0f, 3f));
        SpawnCaveSwarms(caves);
        ScaleEnemyWindups(Mathf.Clamp(caves.EnemyWindupScale, 0.5f, 2f));
        PlaceCaveLootChests(caves);
        // Lava splashes are off: the QA agent has not been trained to dodge them. LavaSplashChance and
        // LavaSplashDamage are still decoded by CavesPolicyMapping but have no effect while this is commented out.
        // if (caves.LavaSplashChance > 0f)
        // {
        //     var splashes = new GameObject("Lava splashes").AddComponent<LavaSplashes>();
        //     splashes.transform.SetParent(transform, false);
        //     splashes.Initialize(plan, caves.LavaSplashChance, caves.LavaSplashDamage, parameters.Seed, generationSettings.generation.caveLavaMaterial);
        // }
        SpawnQaPlaceholders();
        // Pickups must not turn a validated one-tile bridge/passage into an obstacle.
        foreach (QaLootPickup pickup in GetComponentsInChildren<QaLootPickup>())
            foreach (Collider collider in pickup.GetComponentsInChildren<Collider>()) collider.isTrigger = true;
        Physics.SyncTransforms();
        return true;
    }

    // Swarms: SwarmCount encounter areas (never the entrance) each get SwarmSize extra monsters on free floor
    // near the area's centre, drawn from the monster mix when its weights are set.
    private void SpawnCaveSwarms(CaveParameters caves)
    {
        int swarms = Mathf.Clamp(caves.SwarmCount, 0, 6);
        if (swarms == 0 || (enemies.Count == 0 && !UsesMonsterMix())) return;
        // Encounter areas in random order with the exit chamber last, so small counts put swarms on the way.
        var areas = new List<int>();
        for (int i = 2; i < parentRooms.Length; i++) areas.Insert(Random.Range(0, areas.Count + 1), i);
        if (parentRooms.Length > 1) areas.Add(1);
        int size = Mathf.Clamp(caves.SwarmSize, 2, 8);
        for (int s = 0; s < Mathf.Min(swarms, areas.Count); s++)
        {
            Room room = parentRooms[areas[s]];
            Vector3 centre = room.transform.position;
            var free = new List<Transform>();
            foreach (Transform child in room.transform)
                if (child.CompareTag("Floor") && !IsOccupied(child) && (child.position - centre).sqrMagnitude <= 16f) free.Add(child);
            for (int m = 0; m < size && free.Count > 0; m++)
            {
                int index = Random.Range(0, free.Count);
                Vector3 pos = free[index].position;
                free.RemoveAt(index);
                ObjectList pick = UsesMonsterMix() ? generationSettings.generation.catacombsMonsters[PickMonster()] : Enemies[Random.Range(0, Enemies.Count)];
                GameObject monster = Instantiate(pick.gameObject, new Vector3(pos.x, pos.y + pick.gameObject.transform.position.y, pos.z),
                    Quaternion.Euler(0, Random.Range(0, 360), 0), room.transform);
                monster.name = pick.name;
                occupiedTiles.Add(new Vector2Int(Mathf.RoundToInt(pos.x), Mathf.RoundToInt(pos.z)));
            }
        }
    }

    // Loot chests on interior floor (all eight neighbours walkable), so a chest never blocks a path or bridge.
    // Encounter areas take turns, the entrance last.
    private void PlaceCaveLootChests(CaveParameters caves)
    {
        int count = Mathf.Clamp(caves.LootCrates, 0, 8);
        GameObject prefab = generationSettings.generation.caveLootChest;
        if (count == 0) return;
        if (prefab == null)
        {
            Debug.LogError("Caves loot chests are set, but the settings have no Cave Loot Chest prefab; placing none.");
            return;
        }
        CaveLayout plan = CurrentCaveLayout;
        int placed = 0;
        for (int pass = 0; pass < 4 && placed < count; pass++)
            for (int k = 0; k < parentRooms.Length && placed < count; k++)
            {
                int i = (k + 1) % parentRooms.Length;   // entrance (0) last
                var spots = new List<Transform>();
                foreach (Transform child in parentRooms[i].transform)
                {
                    if (!child.CompareTag("Floor") || IsOccupied(child)) continue;
                    int x = Mathf.RoundToInt(child.position.x), y = Mathf.RoundToInt(child.position.z);
                    bool interior = true;
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
                        interior &= plan.Walkable(x + dx, y + dy) && !plan.Bridge[x + dx, y + dy];
                    if (interior) spots.Add(child);
                }
                if (spots.Count == 0) continue;
                Transform spot = spots[Random.Range(0, spots.Count)];
                GameObject chest = Instantiate(prefab, spot.position, Quaternion.Euler(0, 90 * Random.Range(0, 4), 0), parentRooms[i].transform);
                chest.name = "Loot Chest";
                foreach (TreasureChest treasure in chest.GetComponentsInChildren<TreasureChest>())
                    if (treasure.FallbackPickup == null) treasure.FallbackPickup = lootPickup;
                occupiedTiles.Add(new Vector2Int(Mathf.RoundToInt(spot.position.x), Mathf.RoundToInt(spot.position.z)));
                placed++;
            }
        if (placed < count) Debug.LogWarning($"Placed {placed} of {count} cave loot chests: not enough open floor.");
    }

    private int CaveOwner(int x, int y)
    {
        int owner = 0;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < CurrentCaveLayout.Centres.Count; i++)
        {
            float distance = (CurrentCaveLayout.Centres[i] - new Vector2Int(x, y)).sqrMagnitude;
            if (distance < nearest) { owner = i; nearest = distance; }
        }
        return owner;
    }
}
