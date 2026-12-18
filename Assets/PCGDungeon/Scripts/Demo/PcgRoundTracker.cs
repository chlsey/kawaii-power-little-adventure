using System;
using System.Collections.Generic;
using UnityEngine;

// Measures one played level for the player state (CatacombsRound), the same way the PCG training trial does
// (rein-powered-QA-framework fixtures/catacombs/CatacombsTrial.cs, which feeds Training/player_state.py).
// Call Sample every physics step while the round runs, then Capture once it ends.
public sealed class PcgRoundTracker : IDisposable
{
    private const float PuzzleParSeconds = 10f;   // a lever room: walk to the lever and pull it
    private const float FullSpeedStep = 0.4f;     // player_state.py FULL_SPEED_STEP

    private readonly QaPlayerController player;
    private readonly Generator generator;
    private readonly float sightDistance;
    private readonly int roomCount;
    private readonly List<EnemyBrain> trackedEnemies = new List<EnemyBrain>();
    private readonly Dictionary<EnemyBrain, string> trackedStates = new Dictionary<EnemyBrain, string>();
    private readonly HashSet<EnemyBrain> engagedEnemies = new HashSet<EnemyBrain>(), seenEnemies = new HashSet<EnemyBrain>();
    private readonly BossRoomEncounter[] encounters;
    private readonly bool[] encounterStarted;
    private readonly int[] encounterTracked;
    private readonly Room[] rooms;
    private readonly Bounds[] roomBounds;
    private readonly HashSet<int> visitedRooms = new HashSet<int>();
    private readonly PuzzleRoom[] puzzles;
    private readonly bool[] puzzleLocked;
    private readonly HashSet<Vector2Int> floorCells = new HashSet<Vector2Int>();
    private readonly TreasureChest[] chests;
    private readonly int looseLoot;
    private float damageThreatened, puzzleSeconds, puzzleParSeconds;
    private int arenasEntered, sightCheckStep;
    private Vector3 lastPosition, lastObjective;
    private float walked, walkedToObjective, shortestToObjective;

    public float DamageThreatened => damageThreatened;
    public int ArenasEntered => arenasEntered;
    public int Arenas => encounters.Length;
    public int ArenasCleared { get { int n = 0; foreach (var e in encounters) if (e != null && e.IsCleared) n++; return n; } }
    public int Puzzles => puzzles.Length;
    public int EnemyCount => trackedEnemies.Count;
    public int EnemiesSeen => seenEnemies.Count;

    public PcgRoundTracker(QaPlayerController player, Generator generator, int roomCount)
    {
        this.player = player;
        this.generator = generator;
        this.roomCount = roomCount;
        // The Catacombs enemy sight range (10), or the cathedral enemies' own 6, as in the trial.
        sightDistance = generator.GenerationSettings.generation.dungeonType == DungeonType.Cathedral ? 6f : 10f;
        trackedEnemies.AddRange(generator.GetComponentsInChildren<EnemyBrain>());
        encounters = generator.GetComponentsInChildren<BossRoomEncounter>();
        encounterStarted = new bool[encounters.Length];
        encounterTracked = new int[encounters.Length];
        rooms = generator.GetComponentsInChildren<Room>();
        roomBounds = new Bounds[rooms.Length];
        for (int i = 0; i < rooms.Length; i++)
        {
            Vector2Int size = rooms[i].GeneratedSize;
            roomBounds[i] = new Bounds(rooms[i].transform.position, new Vector3(size.x, 20f, size.y));
        }
        puzzles = generator.GetComponentsInChildren<PuzzleRoom>();
        puzzleLocked = new bool[puzzles.Length];
        foreach (Transform tile in generator.GetComponentsInChildren<Transform>())
            if (tile.CompareTag("Floor")) floorCells.Add(Cell(tile.position));
        chests = generator.GetComponentsInChildren<TreasureChest>();
        foreach (var pickup in generator.GetComponentsInChildren<QaLootPickup>())
            if (!(pickup.Item is KeyDefinition)) looseLoot++;
        lastPosition = lastObjective = player.transform.position;
        player.ItemCollected += ReachObjective;
        LavaSplashes.SplashStarted += CountSplash;
    }

    // A Caves lava splash threatens its damage like an enemy attack does.
    private void CountSplash(float damage) => damageThreatened += damage;

    public void Dispose()
    {
        if (player != null) player.ItemCollected -= ReachObjective;
        LavaSplashes.SplashStarted -= CountSplash;
    }

    // One physics step: enemies seen, engaged and attacking, arenas entered, rooms visited, puzzle time, distance.
    public void Sample()
    {
        if (player == null || !player.EpisodeActive) return;
        for (int i = 0; i < encounters.Length; i++)
        {
            if (encounters[i] == null || encounters[i].State == BossRoomEncounter.EncounterState.Waiting) continue;
            if (!encounterStarted[i])
            {
                encounterStarted[i] = true;
                arenasEntered++;
            }
            var bosses = encounters[i].Bosses;
            for (; encounterTracked[i] < bosses.Count; encounterTracked[i]++)
            {
                QaEnemy boss = bosses[encounterTracked[i]];
                if (boss != null && boss.TryGetComponent(out EnemyBrain brain) && !trackedEnemies.Contains(brain))
                    trackedEnemies.Add(brain);
            }
        }

        Vector3 position = player.transform.position;
        bool checkSight = ++sightCheckStep % 5 == 0;
        foreach (EnemyBrain enemy in trackedEnemies)
        {
            if (enemy == null) continue;
            string state = enemy.StateName;
            trackedStates.TryGetValue(enemy, out string previous);
            if (state == "Chase" || state == "Attack")
            {
                engagedEnemies.Add(enemy);
                seenEnemies.Add(enemy);
            }
            if (state == "Attack" && previous != "Attack") damageThreatened += enemy.AttackDamage;
            trackedStates[enemy] = state;
            if (checkSight && !seenEnemies.Contains(enemy) && InSight(position, enemy.transform.position))
                seenEnemies.Add(enemy);
        }
        for (int i = 0; i < rooms.Length; i++)
            if (rooms[i] != null && roomBounds[i].Contains(new Vector3(position.x, roomBounds[i].center.y, position.z)))
                visitedRooms.Add(i);
        for (int i = 0; i < puzzles.Length; i++)
        {
            if (puzzles[i] == null || !puzzles[i].IsLocked) continue;
            if (!puzzleLocked[i]) puzzleParSeconds += PuzzleParSeconds;
            puzzleLocked[i] = true;
            puzzleSeconds += Time.fixedDeltaTime;
        }
        walked += Vector2.Distance(new Vector2(lastPosition.x, lastPosition.z), new Vector2(position.x, position.z));
        lastPosition = position;
    }

    // The round as player_state.py `measure` reads it. endReason: exit, death, fell, timeout or abandoned.
    public CatacombsRound Capture(string endReason)
    {
        QaEpisodeMetrics metrics = player.Metrics;
        bool cleared = metrics.Completed;
        if (cleared) MarkObjective();
        int items = looseLoot, chestsOpened = 0;
        foreach (var chest in chests)
        {
            if (chest == null) continue;
            items += chest.ItemCount;
            if (chest.IsOpen) chestsOpened++;
        }
        int steps = Mathf.Max(1, metrics.StepCount);
        return new CatacombsRound
        {
            MoveRate = walked / steps / FullSpeedStep,
            Damage = metrics.DamageTaken,
            DamageThreatened = damageThreatened,
            Kills = metrics.EnemiesKilled,
            EnemiesEngaged = engagedEnemies.Count,
            EnemiesSeen = seenEnemies.Count,
            RoomsVisited = visitedRooms.Count,
            Rooms = roomCount,
            ChestsOpened = chestsOpened,
            Chests = chests.Length,
            PathShortest = shortestToObjective,
            PathWalked = walkedToObjective,
            PuzzleParSeconds = puzzleParSeconds,
            PuzzleSeconds = puzzleSeconds,
            HealthLeft = player.MaxHealth > 0f ? Mathf.Clamp01(player.Health / player.MaxHealth) : 0f,
            // Every pickup except exit keys (the trial's treasure_collected).
            ItemsCollected = Mathf.Max(0, metrics.PowerupsUsed - player.Equipment.ExitKeys),
            Items = items,
            ArenasEntered = arenasEntered,
            ArenasCleared = ArenasCleared,
            DeathPlace = endReason == "death" ? DeathPlace(player.transform.position) : CatacombsDeathPlace.None,
            Cleared = cleared,
        };
    }

    private static Vector2Int Cell(Vector3 p) => new Vector2Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.z));

    private void ReachObjective(QaLootPickup pickup)
    {
        if (pickup.Item is KeyDefinition) MarkObjective();
    }

    private void MarkObjective()
    {
        Vector3 position = player.transform.position;
        shortestToObjective += ShortestRoute(lastObjective, position);
        walkedToObjective = walked;
        lastObjective = position;
    }

    // Shortest walk over the floor tiles (8-way, no corner cutting), as in the trial.
    private float ShortestRoute(Vector3 from, Vector3 to)
    {
        Vector2Int start = NearestFloor(Cell(from)), goal = NearestFloor(Cell(to));
        float straight = Vector2.Distance(new Vector2(from.x, from.z), new Vector2(to.x, to.z));
        if (!floorCells.Contains(start) || !floorCells.Contains(goal)) return straight;
        var distance = new Dictionary<Vector2Int, float> { [start] = 0f };
        var open = new SortedSet<(float, int, int)> { (0f, start.x, start.y) };
        var steps = new[] { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1),
                            new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1) };
        while (open.Count > 0)
        {
            var (cost, x, y) = open.Min;
            open.Remove(open.Min);
            var cell = new Vector2Int(x, y);
            if (cell == goal) return cost;
            if (cost > distance[cell]) continue;
            foreach (Vector2Int step in steps)
            {
                Vector2Int next = cell + step;
                if (!floorCells.Contains(next)) continue;
                bool diagonal = step.x != 0 && step.y != 0;
                if (diagonal && (!floorCells.Contains(new Vector2Int(next.x, cell.y)) || !floorCells.Contains(new Vector2Int(cell.x, next.y))))
                    continue;
                float nextCost = cost + (diagonal ? 1.41421356f : 1f);
                if (distance.TryGetValue(next, out float known) && known <= nextCost) continue;
                distance[next] = nextCost;
                open.Add((nextCost, next.x, next.y));
            }
        }
        return straight;
    }

    private Vector2Int NearestFloor(Vector2Int cell)
    {
        if (floorCells.Contains(cell)) return cell;
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                if (floorCells.Contains(cell + new Vector2Int(dx, dy))) return cell + new Vector2Int(dx, dy);
        return cell;
    }

    private bool InSight(Vector3 from, Vector3 to)
    {
        Vector3 eye = from + Vector3.up * 0.6f, target = to + Vector3.up * 0.6f;
        Vector3 delta = target - eye;
        float distance = delta.magnitude;
        if (distance > sightDistance) return false;
        return distance < 0.6f || !Physics.Raycast(eye, delta / distance, distance - 0.5f, ~0, QueryTriggerInteraction.Ignore);
    }

    private CatacombsDeathPlace DeathPlace(Vector3 position)
    {
        for (int i = 0; i < rooms.Length; i++)
        {
            Bounds bounds = roomBounds[i];
            if (rooms[i] == null || !bounds.Contains(new Vector3(position.x, bounds.center.y, position.z))) continue;
            if (rooms[i].GetComponent<BossRoomEncounter>() != null) return CatacombsDeathPlace.Arena;
            if (rooms[i].GetComponent<PuzzleRoom>() != null) return CatacombsDeathPlace.Puzzle;
            return rooms[i].Type == RoomType.Boss ? CatacombsDeathPlace.Exit : CatacombsDeathPlace.Room;
        }
        return CatacombsDeathPlace.Hallway;
    }
}
