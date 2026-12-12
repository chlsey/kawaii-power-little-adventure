using System;
using System.Collections.Generic;
using System.Linq;
using Random = UnityEngine.Random;

// What RoomRoleAssigner should place. Plain data, like CathedralParameters, so a
// policy could fill it in later; Generator copies it from the GenerationSettings asset.
public class RoomRoleParameters
{
    public bool PlaceExitKey;
    // How many keys the exit needs, each in its own room, spread apart.
    public int KeyCount = 1;
    // Rooms walked through between each key and the exit room.
    public int MinKeyDistanceFromExit;
    public int TreasureRoomCount;
    // Rooms walked through between any two treasure rooms.
    public int MinTreasureSeparation;
    public int PuzzleRoomCount;
    // Share of sealed rooms (PreRoom.Sealed) that become arenas; the rest become puzzle rooms.
    public float SealedArenaShare = 1f;
}

// Stage one's last pass, shared by every dungeon type: gives each PreRoom its role
// once the layout is final. The layout generator has already chosen the spawn and
// boss (exit) rooms; this adds the key, treasure and puzzle rooms, in that order,
// one role per room. Distances count rooms walked through rather than tiles, since
// two rooms back to back through a wall can be a long walk apart.
// Random is only drawn for roles that are requested, so seeds without them are unchanged.
public static class RoomRoleAssigner
{
    public static void Assign(Predungeon predungeon, RoomRoleParameters parameters)
    {
        List<PreRoom> rooms = predungeon.Rooms;
        for (int i = 0; i < rooms.Count; i++)
        {
            rooms[i].Role = i == predungeon.SpawnRoom ? RoomType.Spawn
                : i == predungeon.BossRoom ? RoomType.Boss
                : RoomType.Normal;
        }

        predungeon.LinkRooms();

        if (parameters.PlaceExitKey)
            AssignKeys(predungeon, Math.Max(1, parameters.KeyCount), parameters.MinKeyDistanceFromExit);

        AssignTreasure(predungeon, parameters.TreasureRoomCount, parameters.MinTreasureSeparation);
        AssignPuzzles(predungeon, parameters.PuzzleRoomCount);
        AssignSealed(predungeon, parameters.SealedArenaShare);
    }

    // The first key goes as far from spawn as possible while at least minDistanceFromExit
    // rooms from the exit. Paths may not pass through the exit room, so no key is ever
    // behind its own locked exit. With more than one key, the first is a random far-enough
    // room instead, and each further key goes in the room farthest (straight-line, centre
    // to centre) from every key placed so far, so they spread across the level.
    private static void AssignKeys(Predungeon predungeon, int count, int minDistanceFromExit)
    {
        if (predungeon.SpawnRoom < 0)
        {
            UnityEngine.Debug.LogWarning("No key room: the dungeon has only one room.");
            return;
        }

        // Paths may not pass the exit, nor a sealed room: what lies behind one is an optional branch.
        var sealedRooms = Enumerable.Range(0, predungeon.Rooms.Count).Where(i => predungeon.Rooms[i].Sealed).ToList();
        int[] fromSpawn = sealedRooms.Count == 0
            ? predungeon.RoomHops(predungeon.SpawnRoom, predungeon.BossRoom)
            : predungeon.RoomHops(predungeon.SpawnRoom, new HashSet<int>(sealedRooms) { predungeon.BossRoom });
        int[] fromExit = predungeon.RoomHops(predungeon.BossRoom);

        List<int> pool = FreeRooms(predungeon).Where(i => fromSpawn[i] > 0).ToList();
        if (pool.Count == 0)
        {
            UnityEngine.Debug.LogWarning("No key room: no free room can be reached without passing the exit.");
            return;
        }

        List<int> farEnough = pool.Where(i => fromExit[i] >= minDistanceFromExit).ToList();
        if (farEnough.Count == 0)
            UnityEngine.Debug.LogWarning($"No room is {minDistanceFromExit} rooms from the exit; the key goes in the farthest one.");

        // Keep fixed-shape rooms free for treasure when any other room will do.
        List<int> choices = Prefer(farEnough.Count > 0 ? farEnough : pool, i => predungeon.Rooms[i].TreasureTemplate < 0);
        int key;
        if (count == 1)
            key = farEnough.Count > 0 ? PickBest(choices, i => fromSpawn[i]) : PickBest(choices, i => fromExit[i]);
        else
            key = choices[Random.Range(0, choices.Count)];
        predungeon.Rooms[key].Role = RoomType.Key;

        List<int> keys = new List<int> { key };
        while (keys.Count < count)
        {
            choices.RemoveAll(i => predungeon.Rooms[i].Role != RoomType.Normal);
            // Out of rooms far enough from the exit: any room reachable without passing it will do.
            if (choices.Count == 0)
                choices = Prefer(pool.Where(i => predungeon.Rooms[i].Role == RoomType.Normal).ToList(), i => predungeon.Rooms[i].TreasureTemplate < 0);
            if (choices.Count == 0)
                break;

            int next = PickBest(choices, i => keys.Min(placed => SquaredDistance(predungeon, i, placed)));
            predungeon.Rooms[next].Role = RoomType.Key;
            keys.Add(next);
        }

        if (keys.Count < count)
            UnityEngine.Debug.LogWarning($"Only {keys.Count} of {count} key rooms could be placed.");

        predungeon.ExitEntrances.AddRange(predungeon.OuterEntrances(predungeon.BossRoom, predungeon.SpawnRoom));
    }

    private static int SquaredDistance(Predungeon predungeon, int a, int b)
    {
        UnityEngine.Vector2 offset = predungeon.Rooms[a].Rect.center - predungeon.Rooms[b].Rect.center;
        return UnityEngine.Mathf.RoundToInt(offset.sqrMagnitude);
    }

    // Farthest-point sampling over the fixed-shape rooms: each pick is the one farthest
    // from every treasure room already placed, so treasure spreads across the level
    // instead of clustering. Dead ends win whenever one is far enough, so exploring
    // a branch to its end pays off.
    private static void AssignTreasure(Predungeon predungeon, int count, int minSeparation)
    {
        if (count <= 0)
            return;

        int[] nearest = Enumerable.Repeat(int.MaxValue, predungeon.Rooms.Count).ToArray();
        int placed = 0;

        for (; placed < count; placed++)
        {
            List<int> pool = FreeRooms(predungeon)
                .Where(i => predungeon.Rooms[i].TreasureTemplate >= 0 && nearest[i] >= minSeparation)
                .ToList();
            if (pool.Count == 0)
                break;

            pool = Prefer(pool, i => predungeon.RoomLinks[i].Count == 1);
            int pick = PickBest(pool, i => nearest[i]);
            predungeon.Rooms[pick].Role = RoomType.Treasure;

            int[] hops = predungeon.RoomHops(pick);
            for (int i = 0; i < nearest.Length; i++)
            {
                if (hops[i] >= 0)
                    nearest[i] = Math.Min(nearest[i], hops[i]);
            }
        }

        if (placed < count)
            UnityEngine.Debug.LogWarning($"Only {placed} of {count} treasure rooms could be placed {minSeparation} rooms apart.");
    }

    private static void AssignPuzzles(Predungeon predungeon, int count)
    {
        int placed = 0;
        for (; placed < count; placed++)
        {
            List<int> pool = FreeRooms(predungeon).ToList();
            if (pool.Count == 0)
                break;

            pool = Prefer(pool, i => predungeon.Rooms[i].TreasureTemplate < 0);
            predungeon.Rooms[pool[Random.Range(0, pool.Count)]].Role = RoomType.Puzzle;
        }

        if (placed < count)
            UnityEngine.Debug.LogWarning($"Only {placed} rooms were available for {count} puzzle rooms.");
    }

    // Each sealed room holds an arena or a puzzle. Draws once per sealed room, so levels without
    // sealed rooms are unchanged.
    private static void AssignSealed(Predungeon predungeon, float arenaShare)
    {
        foreach (PreRoom room in predungeon.Rooms)
        {
            if (room.Sealed && room.Role == RoomType.Normal)
                room.Role = Random.Range(0f, 1f) < arenaShare ? RoomType.Arena : RoomType.Puzzle;
        }
    }

    // Rooms with no role yet. Spine rooms stay open set pieces and never get one. Sealed rooms
    // keep their own challenge, so nothing the level needs (a key) is ever locked inside one.
    private static IEnumerable<int> FreeRooms(Predungeon predungeon)
    {
        return Enumerable.Range(0, predungeon.Rooms.Count)
            .Where(i => predungeon.Rooms[i].Role == RoomType.Normal && !predungeon.Rooms[i].IsSpine && !predungeon.Rooms[i].Sealed);
    }

    // The rooms that match, or all of them when none do.
    private static List<int> Prefer(List<int> pool, Func<int, bool> preferred)
    {
        List<int> matching = pool.Where(preferred).ToList();
        return matching.Count > 0 ? matching : pool;
    }

    // The highest-scoring room, with ties broken at random.
    private static int PickBest(List<int> pool, Func<int, int> score)
    {
        int best = pool.Max(score);
        List<int> top = pool.Where(i => score(i) == best).ToList();
        return top[Random.Range(0, top.Count)];
    }
}
