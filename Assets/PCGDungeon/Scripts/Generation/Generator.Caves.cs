using UnityEngine;

public partial class Generator
{
    public CaveLayout CurrentCaveLayout { get; private set; }

    private bool GenerateCaves(PcgGenerationParameters parameters)
    {
        CaveParameters caves = parameters.Caves ?? generationSettings.generation.caves;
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
            if (caves.RequireBridge && plan.Bridge[x, y])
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
            if (caves.GuardPrefab == null) throw new System.InvalidOperationException("Missing cave guard prefab.");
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
        ScaleEnemyWindups(Mathf.Clamp(caves.EnemyWindupScale, 0.25f, 2f));
        SpawnQaPlaceholders();
        // Pickups must not turn a validated one-tile bridge/passage into an obstacle.
        foreach (QaLootPickup pickup in GetComponentsInChildren<QaLootPickup>())
            foreach (Collider collider in pickup.GetComponentsInChildren<Collider>()) collider.isTrigger = true;
        Physics.SyncTransforms();
        return true;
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
