using System.Collections.Generic;
using UnityEngine;

public partial class Generator
{
    private bool SetupHellArenas(Predungeon plan)
    {
        if (hellSettings == null || hellSettings.arenaBarrierPrefab == null || hellSettings.roomBosses == null || hellSettings.roomBosses.Length == 0)
        {
            Debug.LogError("Hell needs its arena barrier and room boss prefabs assigned in Hell Settings.");
            return false;
        }
        foreach (GameObject prefab in hellSettings.roomBosses)
            if (prefab == null || prefab.GetComponent<QaEnemy>() == null)
            {
                Debug.LogError("Every Hell room boss needs a QaEnemy component.");
                return false;
            }
        var encounters = new BossRoomEncounter[parentRooms.Length];
        for (int i = 0; i < parentRooms.Length; i++)
        {
            var barriers = new List<GameObject>();
            RectInt rect = plan.Rooms[i].Rect;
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
                        Quaternion.Euler(0, vertical ? 90 : 0, 0), parentRooms[i].transform);
                    gate.name = "Boss Arena Barrier";
                    gate.transform.localScale = new Vector3(cell - run, 1, 1);
                    gate.SetActive(false);
                    barriers.Add(gate);
                    run = -1;
                }
            }
            if (barriers.Count == 0) { Debug.LogError("Hell arena has no reachable entrance."); return false; }
            PlaceHellCover(parentRooms[i], rect);
            encounters[i] = parentRooms[i].gameObject.AddComponent<BossRoomEncounter>();
            var roster = new GameObject[hellSettings.roomBosses.Length];
            for (int j = 0; j < roster.Length; j++) roster[j] = hellSettings.roomBosses[(i + j) % roster.Length];
            encounters[i].Setup(parentRooms[i], roster, hellSettings.RollEnemyCount(), barriers);
        }
        exitZone.RequireEncounters(encounters);
        return true;
    }

    private void PlaceHellCover(Room room, RectInt rect)
    {
        if (hellSettings.coverCratePrefab == null || hellSettings.coverCratesPerRoom <= 0) return;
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
        int count = Mathf.Clamp(hellSettings.coverCratesPerRoom, 0, 6);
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
