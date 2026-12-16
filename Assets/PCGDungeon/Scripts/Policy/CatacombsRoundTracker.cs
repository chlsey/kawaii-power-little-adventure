using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Collects human-play evidence for the phase 1 contract. The policy's shared state class
// handles normalization, pooling and trends; missing opportunities remain unknown.
public sealed class CatacombsRoundTracker : IDisposable
{
    private readonly QaPlayerController player;
    private readonly Predungeon plan;
    private readonly Room[] rooms;
    private readonly TreasureChest[] chests;
    private readonly BossRoomEncounter[] arenas;
    private readonly HashSet<int> visited = new HashSet<int>();
    private readonly HashSet<int> seen = new HashSet<int>();
    private readonly HashSet<int> engaged = new HashSet<int>();
    private readonly HashSet<int> entered = new HashSet<int>();
    private readonly HashSet<int> cleared = new HashSet<int>();
    private readonly QaExitZone exit;
    private Vector2Int lastObjective;
    private float shortest, walkedToObjective;
    private int itemsCollected;
    private readonly int itemsAvailable;
    private bool exitRecorded;

    public CatacombsRoundTracker(QaPlayerController player, Generator generator)
    {
        this.player = player;
        plan = generator.CurrentPredungeon;
        rooms = generator.GetComponentsInChildren<Room>();
        chests = generator.GetComponentsInChildren<TreasureChest>();
        arenas = generator.GetComponentsInChildren<BossRoomEncounter>();
        exit = generator.GetComponentInChildren<QaExitZone>();
        itemsAvailable = generator.GetComponentsInChildren<QaLootPickup>().Count(p => !(p.Item is KeyDefinition))
            + chests.Sum(c => c.Contents.Count(item => item != null && !(item is KeyDefinition)));
        lastObjective = Tile(player.transform.position);
        player.StepCompleted += Sample;
        player.PickupCollected += Pickup;
        Sample();
    }

    private static Vector2Int Tile(Vector3 p) => new Vector2Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.z));
    private int CurrentRoom()
    {
        Vector3 p = player.transform.position;
        for (int i = 0; i < rooms.Length; i++)
        {
            if (rooms[i] == null) continue;
            Vector3 delta = p - rooms[i].transform.position;
            if (Mathf.Abs(delta.x) <= rooms[i].GeneratedSize.x * 0.5f &&
                Mathf.Abs(delta.z) <= rooms[i].GeneratedSize.y * 0.5f) return i;
        }
        return -1;
    }

    private void Sample()
    {
        int room = CurrentRoom();
        if (room >= 0) visited.Add(room);
        foreach (EnemyBrain enemy in UnityEngine.Object.FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None))
        {
            if (enemy.StateName == "Chase" || enemy.StateName == "Attack") engaged.Add(enemy.GetInstanceID());
            Vector3 origin = player.transform.position + Vector3.up * 0.6f;
            Vector3 target = enemy.transform.position + Vector3.up * 0.6f;
            if ((target - origin).sqrMagnitude > 144f) continue;
            // Ignore the player's own controller; an enemy is seen if the first other body is that enemy.
            var hits = Physics.RaycastAll(origin, (target - origin).normalized, Vector3.Distance(origin, target),
                ~0, QueryTriggerInteraction.Collide).OrderBy(h => h.distance);
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.GetComponentInParent<QaPlayerController>() == player) continue;
                if (hit.collider.GetComponentInParent<Room>() != null && hit.collider.isTrigger &&
                    hit.collider.GetComponentInParent<QaEnemy>() == null) continue;
                if (hit.collider.GetComponentInParent<QaEnemy>() == enemy.GetComponent<QaEnemy>()) seen.Add(enemy.GetInstanceID());
                break;
            }
        }
        // Engagement is also direct evidence that the player encountered that enemy.
        seen.UnionWith(engaged);
        foreach (BossRoomEncounter arena in arenas)
        {
            if (arena == null || arena.State == BossRoomEncounter.EncounterState.Waiting) continue;
            entered.Add(arena.GetInstanceID());
            if (arena.IsCleared) cleared.Add(arena.GetInstanceID());
        }
    }

    private void Pickup(ItemDefinition item, Vector3 position)
    {
        if (item is KeyDefinition) Objective(position);
        else itemsCollected++;
    }

    private void Objective(Vector3 position)
    {
        Vector2Int end = Tile(position);
        int distance = Distance(lastObjective, end);
        if (distance < 0) return; // No measurable route: do not fabricate a path efficiency sample.
        shortest += distance;
        walkedToObjective = player.DistanceMoved;
        lastObjective = end;
    }

    private int Distance(Vector2Int start, Vector2Int end)
    {
        if (plan == null || !plan.IsFloor(start) || !plan.IsFloor(end)) return -1;
        var distances = new Dictionary<Vector2Int, int> { [start] = 0 };
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(start);
        Vector2Int[] directions = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
        while (queue.Count > 0)
        {
            Vector2Int tile = queue.Dequeue();
            if (tile == end) return distances[tile];
            foreach (Vector2Int dir in directions)
            {
                Vector2Int next = tile + dir;
                if (!plan.IsFloor(next) || distances.ContainsKey(next)) continue;
                distances[next] = distances[tile] + 1;
                queue.Enqueue(next);
            }
        }
        return -1;
    }

    public CatacombsRound Capture()
    {
        Sample();
        if (player.Metrics.Completed && !exitRecorded && exit != null)
        {
            Objective(exit.transform.position);
            exitRecorded = true;
        }
        int room = CurrentRoom();
        CatacombsDeathPlace death = CatacombsDeathPlace.None;
        if (player.IsDead)
            death = room < 0 ? CatacombsDeathPlace.Hallway : rooms[room].Type == RoomType.Arena ? CatacombsDeathPlace.Arena
                : rooms[room].Type == RoomType.Puzzle ? CatacombsDeathPlace.Puzzle
                : rooms[room].Type == RoomType.Boss ? CatacombsDeathPlace.Exit : CatacombsDeathPlace.Room;
        return new CatacombsRound
        {
            MoveRate = player.Metrics.StepCount > 0 ? player.DistanceMoved / player.Metrics.StepCount / 0.4f : 0,
            Damage = player.Metrics.DamageTaken, DamageThreatened = player.DamageThreatened,
            Kills = player.Metrics.EnemiesKilled, EnemiesEngaged = engaged.Count, EnemiesSeen = seen.Count,
            RoomsVisited = visited.Count, Rooms = rooms.Length, ChestsOpened = chests.Count(c => c != null && c.IsOpen), Chests = chests.Length,
            PathShortest = shortest, PathWalked = walkedToObjective, PuzzleSeconds = 0,
            HealthLeft = player.Health / player.MaxHealth, ItemsCollected = itemsCollected, Items = itemsAvailable,
            ArenasEntered = entered.Count, ArenasCleared = cleared.Count, DeathPlace = death, Cleared = player.Metrics.Completed,
        };
    }

    public void Dispose()
    {
        player.StepCompleted -= Sample;
        player.PickupCollected -= Pickup;
    }
}
