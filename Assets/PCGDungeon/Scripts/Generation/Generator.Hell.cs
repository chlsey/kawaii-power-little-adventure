using System.Collections.Generic;
using UnityEngine;

public partial class Generator
{
    private bool SetupHellArenas(Predungeon plan)
    {
        if (!ArenaPrefabsReady("Hell")) return false;
        HellParameters h = hellParameters ?? new HellParameters();
        PlaceExtraWardens(h.BossRoomCount);
        // The Wardens are in their rooms already; the encounters scale the champions they spawn.
        foreach (EnemyBrain placed in GetComponentsInChildren<EnemyBrain>(true))
            if (!Mathf.Approximately(h.EnemyWindupScale, 1f)) placed.ScaleWindup(h.EnemyWindupScale);
        foreach (QaEnemy placed in GetComponentsInChildren<QaEnemy>(true))
            if (!Mathf.Approximately(h.EnemyHealthScale, 1f)) placed.SetHealth(placed.Health * h.EnemyHealthScale);
        int crates = h.CoverCrates >= 0 ? h.CoverCrates : hellSettings.coverCratesPerRoom;
        bool mixed = h.UsesMonsterMix && hellSettings.roomBosses.Length >= 3;
        var encounters = new BossRoomEncounter[parentRooms.Length];
        for (int i = 0; i < parentRooms.Length; i++)
        {
            List<GameObject> barriers = BuildBarriers(plan, i);
            if (barriers.Count == 0) { Debug.LogError("Hell arena has no reachable entrance."); return false; }
            PlaceHellCover(parentRooms[i], plan.Rooms[i].Rect, crates);
            encounters[i] = parentRooms[i].gameObject.AddComponent<BossRoomEncounter>();
            // EnemiesPerWave 0 keeps today's draw from Hell Settings.
            int count = h.EnemiesPerWave > 0 ? Mathf.Min(h.EnemiesPerWave, 5) : hellSettings.RollEnemyCount();
            int waves = Mathf.Clamp(h.WavesPerRoom, 1, 4);
            encounters[i].Setup(parentRooms[i], mixed ? HellMixRoster(count * waves + 1, h) : Roster(i), count, barriers,
                h.EnemyWindupScale, 0f, waves, h.EnemyHealthScale);
        }
        exitZone.RequireEncounters(encounters);
        return true;
    }

    // Copies of the Hell Warden in the middle rooms nearest the end, so BossRoomCount rooms have one (the last
    // room's comes from SpawnEntities). Never the spawn room. No random draws.
    private void PlaceExtraWardens(int bossRooms)
    {
        if (boss == null || bossRooms <= 1) return;
        int extra = Mathf.Min(bossRooms - 1, parentRooms.Length - 2);
        for (int k = 0; k < extra; k++)
        {
            Room room = parentRooms[parentRooms.Length - 2 - k];
            Vector3 position = room.transform.position;
            position.y = boss.transform.position.y;
            GameObject warden = Instantiate(boss, position, boss.transform.rotation, room.transform);
            warden.name = boss.name;
        }
    }

    // Champions (Imp, Brute, Caster room bosses) drawn by the Hell monster weights, one draw each.
    private GameObject[] HellMixRoster(int count, HellParameters h)
    {
        float[] weights = { h.ImpWeight, h.BruteWeight, h.CasterWeight };
        var roster = new GameObject[count];
        for (int j = 0; j < count; j++) roster[j] = hellSettings.roomBosses[PickWeighted(weights)];
        return roster;
    }

    private static int PickWeighted(float[] weights)
    {
        float total = 0f;
        foreach (float w in weights) total += Mathf.Max(0f, w);
        float roll = Random.Range(0f, total);
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] > 0f && roll < weights[i]) return i;
            roll -= Mathf.Max(0f, weights[i]);
        }
        return System.Array.FindLastIndex(weights, w => w > 0f);
    }

    // The challenge controls the Catacombs and the Cathedral share: CatacombsParameters and
    // CathedralParameters give them the same names and meaning. Inactive for the other levels.
    private struct LevelChallenge
    {
        public bool Active;
        public float EnemyCountScale;
        public int ArenaEnemyMin, ArenaEnemyMax, ArenaCoverCrates;
        public bool ArenaBasicEnemies;
        public float ArenaBasicEnemyHealth;
        public float ImpWeight, BruteWeight, CasterWeight, EnemyWindupScale;
        public bool UsesMonsterMix => ImpWeight + BruteWeight + CasterWeight > 0f;
    }

    private LevelChallenge Challenge
    {
        get
        {
            if (dungeonType == DungeonType.Catacombs)
            {
                CatacombsParameters c = catacombsParameters;
                return new LevelChallenge
                {
                    Active = true, EnemyCountScale = c.EnemyCountScale,
                    ArenaEnemyMin = c.ArenaEnemyMin, ArenaEnemyMax = c.ArenaEnemyMax, ArenaCoverCrates = c.ArenaCoverCrates,
                    ArenaBasicEnemies = c.ArenaBasicEnemies, ArenaBasicEnemyHealth = c.ArenaBasicEnemyHealth,
                    ImpWeight = c.ImpWeight, BruteWeight = c.BruteWeight, CasterWeight = c.CasterWeight, EnemyWindupScale = c.EnemyWindupScale,
                };
            }
            if (dungeonType == DungeonType.Cathedral)
            {
                CathedralParameters c = cathedralParameters;
                return new LevelChallenge
                {
                    Active = true, EnemyCountScale = c.EnemyCountScale,
                    ArenaEnemyMin = c.ArenaEnemyMin, ArenaEnemyMax = c.ArenaEnemyMax, ArenaCoverCrates = c.ArenaCoverCrates,
                    ArenaBasicEnemies = c.ArenaBasicEnemies, ArenaBasicEnemyHealth = c.ArenaBasicEnemyHealth,
                    ImpWeight = c.ImpWeight, BruteWeight = c.BruteWeight, CasterWeight = c.CasterWeight, EnemyWindupScale = c.EnemyWindupScale,
                };
            }
            // Caves: only the monster mix. Not Active, so the dungeon's sealed arenas and scales stay off
            // (GenerateCaves applies its own enemy count and windup).
            if (dungeonType == DungeonType.Caves && CurrentCaves != null)
                return new LevelChallenge
                {
                    EnemyCountScale = 1f, EnemyWindupScale = 1f,
                    ImpWeight = CurrentCaves.ImpWeight, BruteWeight = CurrentCaves.BruteWeight, CasterWeight = CurrentCaves.CasterWeight,
                };
            return new LevelChallenge { EnemyCountScale = 1f, EnemyWindupScale = 1f };
        }
    }

    // Catacombs and Cathedral arenas: optional sealed rooms (ArenaRoomCount) that lock behind the
    // player and reopen once their monsters die. Unlike Hell, the exit does not wait for them.
    // The barrier, monster roster and crates come from the Hell Settings the GenerationSettings reference.
    private bool SetupSealedArenas(Predungeon plan)
    {
        bool any = false;
        for (int i = 0; i < parentRooms.Length; i++)
            any |= plan.Rooms[i].Role == RoomType.Arena;
        if (!any) return true;
        if (!ArenaPrefabsReady($"{dungeonType} arenas")) return false;
        LevelChallenge challenge = Challenge;
        GameObject[] basic = challenge.ArenaBasicEnemies ? BasicArenaRoster() : null;
        if (challenge.ArenaBasicEnemies && basic.Length == 0) return false;
        float health = basic != null ? challenge.ArenaBasicEnemyHealth : 0f;

        int min = Mathf.Clamp(challenge.ArenaEnemyMin, 1, 3);
        int max = Mathf.Clamp(challenge.ArenaEnemyMax, min, 3);
        for (int i = 0; i < parentRooms.Length; i++)
        {
            if (plan.Rooms[i].Role != RoomType.Arena) continue;
            List<GameObject> barriers = BuildBarriers(plan, i);
            if (barriers.Count == 0) { Debug.LogError($"{parentRooms[i].name} is an arena with no doorway."); return false; }
            PlaceHellCover(parentRooms[i], plan.Rooms[i].Rect, challenge.ArenaCoverCrates);
            int count = Random.Range(min, max + 1);
            parentRooms[i].gameObject.AddComponent<BossRoomEncounter>()
                .Setup(parentRooms[i], basic ?? ArenaRoster(i, count), count, barriers, challenge.EnemyWindupScale, health);
        }
        return true;
    }

    // The settings' enemy list (the original Enemy), for arenas in the basic-enemy training curriculum.
    private GameObject[] BasicArenaRoster()
    {
        var roster = new List<GameObject>();
        if (Enemies != null)
            foreach (ObjectList entry in Enemies)
                if (entry != null && entry.gameObject != null && entry.gameObject.GetComponent<QaEnemy>() != null)
                    roster.Add(entry.gameObject);
        if (roster.Count == 0)
            Debug.LogError("Arena Basic Enemies needs an enemy with a QaEnemy component in the settings' Enemies list.");
        return roster.ToArray();
    }

    private bool ArenaPrefabsReady(string user)
    {
        if (hellSettings == null || hellSettings.arenaBarrierPrefab == null || hellSettings.roomBosses == null || hellSettings.roomBosses.Length == 0)
        {
            Debug.LogError($"{user} need the arena barrier and room boss prefabs assigned in Hell Settings.");
            return false;
        }
        foreach (GameObject prefab in hellSettings.roomBosses)
            if (prefab == null || prefab.GetComponent<QaEnemy>() == null)
            {
                Debug.LogError("Every Hell room boss needs a QaEnemy component.");
                return false;
            }
        return true;
    }

    // An arena's champions: one per monster, drawn by the monster mix weights from the room bosses
    // (Imp, Brute, Caster champions, in that order), or the fixed rotation when no mix is set.
    private GameObject[] ArenaRoster(int room, int count)
    {
        if (!Challenge.UsesMonsterMix || hellSettings.roomBosses.Length < 3)
            return Roster(room);
        var roster = new GameObject[count];
        for (int j = 0; j < count; j++) roster[j] = hellSettings.roomBosses[PickMonster()];
        return roster;
    }

    // The room bosses starting at a different one per room, so neighbouring arenas differ.
    private GameObject[] Roster(int room)
    {
        var roster = new GameObject[hellSettings.roomBosses.Length];
        for (int j = 0; j < roster.Length; j++) roster[j] = hellSettings.roomBosses[(room + j) % roster.Length];
        return roster;
    }

    // One inactive barrier across each run of floor just outside the room's sides: every way in.
    private List<GameObject> BuildBarriers(Predungeon plan, int room)
    {
        var barriers = new List<GameObject>();
        if (hellSettings == null || hellSettings.arenaBarrierPrefab == null)
        {
            Debug.LogError("Sealed rooms need the arena barrier prefab assigned in Hell Settings.");
            return barriers;
        }
        RectInt rect = plan.Rooms[room].Rect;
        for (int side = 0; side < 4; side++)
        {
            bool vertical = side < 2;
            int first = vertical ? rect.yMin : rect.xMin;
            int end = vertical ? rect.yMax : rect.xMax;
            int fixedCell = side == 0 ? rect.xMin - 1 : side == 1 ? rect.xMax : side == 2 ? rect.yMin - 1 : rect.yMax;
            int run = -1;
            for (int cell = first; cell <= end; cell++)
            {
                Vector2Int outside = vertical ? new Vector2Int(fixedCell, cell) : new Vector2Int(cell, fixedCell);
                bool opening = cell < end && plan.IsFloor(outside);
                if (opening && run < 0) run = cell;
                if (opening || run < 0) continue;
                float midpoint = (run + cell - 1) * 0.5f;
                Vector3 position = vertical ? new Vector3(fixedCell, 0, midpoint) : new Vector3(midpoint, 0, fixedCell);
                GameObject gate = Instantiate(hellSettings.arenaBarrierPrefab, position,
                    Quaternion.Euler(0, vertical ? 90 : 0, 0), parentRooms[room].transform);
                gate.name = "Boss Arena Barrier";
                gate.transform.localScale = new Vector3(cell - run, 1, 1);
                gate.SetActive(false);
                barriers.Add(gate);
                run = -1;
            }
        }
        return barriers;
    }

    private void PlaceHellCover(Room room, RectInt rect, int crates)
    {
        if (hellSettings.coverCratePrefab == null || crates <= 0) return;
        var candidates = new List<Vector3>();
        foreach (Transform tile in room.transform)
        {
            if (!tile.CompareTag("Floor")) continue;
            Vector3 p = tile.position;
            if (p.x < rect.xMin + 2 || p.x >= rect.xMax - 2 || p.z < rect.yMin + 2 || p.z >= rect.yMax - 2) continue;
            if ((p - room.transform.position).sqrMagnitude < 4f || IsOccupied(tile)) continue;
            candidates.Add(p);
        }
        var placed = new List<Vector3>();
        int count = Mathf.Clamp(crates, 0, 6);
        for (int i = 0; i < count && candidates.Count > 0; i++)
        {
            // Offset pairs keep the centre and straight entrance-to-entrance lanes open.
            Vector3 offset = new Vector3(i % 2 == 0 ? -2f : 2f, 0, i / 2 % 2 == 0 ? -2f : 2f);
            if (i >= 4) offset = new Vector3(i % 2 == 0 ? -3f : 3f, 0, 0);
            Vector3 target = room.transform.position + offset;
            int best = -1;
            float nearest = float.PositiveInfinity;
            for (int index = 0; index < candidates.Count; index++)
            {
                Vector3 p = candidates[index];
                bool crowded = false;
                foreach (Vector3 other in placed) if ((p - other).sqrMagnitude < 6.25f) crowded = true;
                if (crowded || (p - target).sqrMagnitude >= nearest) continue;
                best = index; nearest = (p - target).sqrMagnitude;
            }
            if (best < 0) break;
            Vector3 position = candidates[best]; candidates.RemoveAt(best);
            Instantiate(hellSettings.coverCratePrefab, position, Quaternion.identity, room.transform);
            occupiedTiles.Add(new Vector2Int(Mathf.RoundToInt(position.x), Mathf.RoundToInt(position.z)));
            placed.Add(position);
        }
        Physics.SyncTransforms();
    }

    // Optional shared spawn policy. Existing levels keep their original random picks.
    private int NextEnemyVariety(List<int> deck)
    {
        if (!generationSettings.generation.distributeEnemyVarieties) return Random.Range(0, Enemies.Count);
        if (deck.Count == 0)
        {
            for (int i = 0; i < Enemies.Count; i++) deck.Add(i);
            for (int i = deck.Count - 1; i > 0; i--)
            {
                int other = Random.Range(0, i + 1);
                int swap = deck[i]; deck[i] = deck[other]; deck[other] = swap;
            }
        }
        int last = deck.Count - 1;
        int choice = deck[last];
        deck.RemoveAt(last);
        return choice;
    }

    private void PlaceHellSigils()
    {
        if (dungeonType != DungeonType.Hell || hellSettings == null || hellSettings.sigilPrefab == null) return;
        GameObject prefab = hellSettings.sigilPrefab;
        foreach (Room room in parentRooms)
            Instantiate(prefab, room.transform.position + Vector3.up * prefab.transform.position.y,
                Quaternion.identity, room.transform);
    }
}
