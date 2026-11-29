using System;
using System.Collections.Generic;
using System.Linq;
using Random = UnityEngine.Random;

// What RoomRoleAssigner should place. Plain data, like CathedralParameters, so a
// policy could fill it in later; Generator copies it from the GenerationSettings asset.
public class RoomRoleParameters
{
    public bool PlaceExitKey;
    // Rooms walked through between the key and the exit room.
    public int MinKeyDistanceFromExit;
    public int TreasureRoomCount;
    // Rooms walked through between any two treasure rooms.
    public int MinTreasureSeparation;
    public int PuzzleRoomCount;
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
            AssignKey(predungeon, parameters.MinKeyDistanceFromExit);

        AssignTreasure(predungeon, parameters.TreasureRoomCount, parameters.MinTreasureSeparation);
        AssignPuzzles(predungeon, parameters.PuzzleRoomCount);
    }

    // As far from spawn as possible while at least minDistanceFromExit rooms from the
    // exit. Paths may not pass through the exit room, so the key is never behind its
    // own locked door.
    private static void AssignKey(Predungeon predungeon, int minDistanceFromExit)
    {
        if (predungeon.SpawnRoom < 0)
        {
            UnityEngine.Debug.LogWarning("No key room: the dungeon has only one room.");
            return;
        }

        int[] fromSpawn = predungeon.RoomHops(predungeon.SpawnRoom, predungeon.BossRoom);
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
        int key = farEnough.Count > 0 ? PickBest(choices, i => fromSpawn[i]) : PickBest(choices, i => fromExit[i]);
        predungeon.Rooms[key].Role = RoomType.Key;

        predungeon.ExitEntrances.AddRange(predungeon.OuterEntrances(predungeon.BossRoom, predungeon.SpawnRoom));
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

    // Rooms with no role yet. Spine rooms stay open set pieces and never get one.
    private static IEnumerable<int> FreeRooms(Predungeon predungeon)
    {
        return Enumerable.Range(0, predungeon.Rooms.Count)
            .Where(i => predungeon.Rooms[i].Role == RoomType.Normal && !predungeon.Rooms[i].IsSpine);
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
