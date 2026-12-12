using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

// Batch checks for Catacombs sealed rooms, run with -executeMethod:
//   CatacombsSealedRoomVerification.WriteBaseline  -sealedOut <file>   layout + role hashes of today's levels
//   CatacombsSealedRoomVerification.CheckBaseline  -sealedOut <file>   SealedRoomCount 0 must reproduce them
// The layout stage only (CatacombsGenerator + RoomRoleAssigner), as the Generator runs it.
public static class CatacombsSealedRoomVerification
{
    private const string SettingsPath = "Assets/PCGDungeon/Settings/Settings.asset";
    private const int Seeds = 200;

    public static void WriteBaseline()
    {
        File.WriteAllLines(Argument("-sealedOut"), Hashes(Baseline()));
        Debug.Log($"SEALED BASELINE WRITTEN: {Seeds} seeds");
    }

    public static void CheckBaseline()
    {
        string[] expected = File.ReadAllLines(Argument("-sealedOut"));
        string[] actual = Hashes(Baseline()).ToArray();
        int differing = expected.Zip(actual, (a, b) => a == b ? 0 : 1).Sum();
        if (expected.Length != actual.Length || differing > 0)
            throw new InvalidOperationException($"SealedRoomCount 0 changed {differing} of {expected.Length} layouts.");
        Debug.Log($"SEALED BASELINE PASS: {actual.Length} layouts identical");
    }

    // Sealed layouts at counts 1-3: each sealed room has 1-2 doorways, is big enough, is neither
    // spawn nor exit, holds no key or treasure, and every other room's floor stays walkable from the
    // spawn with all sealed rooms walled off (tile flood, independent of the room graph).
    public static void CheckSealed()
    {
        var report = new StringBuilder();
        foreach (int count in new[] { 1, 2, 3 })
        {
            CatacombsParameters parameters = Baseline();
            parameters.SealedRoomCount = count;
            parameters.SealedArenaShare = 0.5f;
            int levels = 0, failed = 0, placed = 0, arenas = 0, puzzles = 0, oneDoor = 0, short_ = 0, keys = 0;
            behind = 0;
            for (int seed = 0; seed < Seeds; seed++)
            {
                Predungeon plan = Layout(seed, parameters);
                if (plan == null) { failed++; continue; }
                levels++;
                List<int> sealedRooms = Enumerable.Range(0, plan.Rooms.Count).Where(i => plan.Rooms[i].Sealed).ToList();
                placed += sealedRooms.Count;
                if (sealedRooms.Count < count) short_++;
                foreach (int i in sealedRooms)
                {
                    PreRoom room = plan.Rooms[i];
                    int doors = CatacombsGenerator.Doorways(plan, room.Rect);
                    Require(doors >= 1 && doors <= 2, seed, $"sealed room {i} has {doors} doorways");
                    Require(room.Rect.width >= parameters.SealedRoomMinSize && room.Rect.height >= parameters.SealedRoomMinSize, seed, $"sealed room {i} is {room.Rect.size}");
                    Require(i != plan.SpawnRoom && i != plan.BossRoom, seed, $"sealed room {i} is the spawn or exit");
                    Require(room.Role == RoomType.Arena || room.Role == RoomType.Puzzle, seed, $"sealed room {i} has role {room.Role}");
                    Require(room.TreasureTemplate < 0, seed, $"sealed room {i} is treasure-shaped");
                    if (doors == 1) oneDoor++;
                    if (room.Role == RoomType.Arena) arenas++; else puzzles++;
                }
                RequireOptional(plan, sealedRooms, seed);
                keys += plan.Rooms.Count(room => room.Role == RoomType.Key);
            }
            report.AppendLine($"count {count}: {levels} levels, {failed} failed, sealed {placed} ({(float)placed / Mathf.Max(1, levels):0.00}/level, "
                + $"{short_} short), arenas {arenas}, puzzles {puzzles}, two-doorway {placed - oneDoor}, one-doorway {oneDoor}, "
                + $"rooms in optional branches {behind}, key rooms {keys} ({(float)keys / Mathf.Max(1, levels):0.00}/level, want {parameters.ExitKeyCount})");
        }
        Debug.Log("SEALED CHECK PASS\n" + report);
    }

    private static void RequireOptional(Predungeon plan, List<int> sealedRooms, int seed)
    {
        var walls = new HashSet<Vector2Int>();
        foreach (int i in sealedRooms)
            foreach (Vector2Int cell in plan.Rooms[i].Rect.allPositionsWithin)
                walls.Add(cell);
        var seen = new HashSet<Vector2Int>();
        var open = new Stack<Vector2Int>();
        Vector2Int start = plan.Rooms[plan.SpawnRoom].MidPoints[0];
        seen.Add(start);
        open.Push(start);
        Vector2Int[] steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
        while (open.Count > 0)
        {
            Vector2Int cell = open.Pop();
            foreach (Vector2Int step in steps)
            {
                Vector2Int next = cell + step;
                if (plan.IsFloor(next) && !walls.Contains(next) && seen.Add(next))
                    open.Push(next);
            }
        }
        // The level must be finishable around the sealed rooms: the exit and every key room. Other rooms
        // may sit behind one, as an optional branch.
        for (int i = 0; i < plan.Rooms.Count; i++)
        {
            if (i != plan.BossRoom && plan.Rooms[i].Role != RoomType.Key) continue;
            foreach (Vector2Int cell in plan.Rooms[i].Rect.allPositionsWithin)
                Require(seen.Contains(cell), seed, $"room {i} ({plan.Rooms[i].Role}) is only reachable through a sealed room");
        }
        behind += Enumerable.Range(0, plan.Rooms.Count).Count(i => !plan.Rooms[i].Sealed && !seen.Contains(plan.Rooms[i].MidPoints[0]));
    }

    private static int behind;

    private static void Require(bool condition, int seed, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"Seed {seed}: {message}");
    }

    private static CatacombsParameters Baseline()
    {
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath);
        return JsonUtility.FromJson<CatacombsParameters>(JsonUtility.ToJson(settings.generation.catacombs));
    }

    private static IEnumerable<string> Hashes(CatacombsParameters parameters)
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            Predungeon plan = Layout(seed, parameters);
            string text = plan == null ? "null"
                : plan.ToAscii() + "|" + string.Join(",", plan.Rooms.Select(room => room.Role.ToString()))
                  + "|" + plan.SpawnRoom + "," + plan.BossRoom;
            using var sha = SHA256.Create();
            yield return seed + " " + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        }
    }

    // The Generator's layout stage for one seed.
    public static Predungeon Layout(int seed, CatacombsParameters parameters)
    {
        Data level = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath).generation;
        UnityEngine.Random.InitState(seed);
        var sizes = level.treasureRooms.Select(template => template.size).ToList();
        Predungeon plan = new CatacombsGenerator(parameters, sizes, level.treasureRoomCount).Generate();
        if (plan == null)
            return null;
        RoomRoleAssigner.Assign(plan, new RoomRoleParameters
        {
            PlaceExitKey = level.exitRequiresKey,
            KeyCount = parameters.ExitKeyCount,
            MinKeyDistanceFromExit = level.minKeyDistanceFromExit,
            TreasureRoomCount = level.treasureRoomCount,
            MinTreasureSeparation = level.minTreasureSeparation,
            PuzzleRoomCount = 0,
            SealedArenaShare = parameters.SealedArenaShare,
        });
        return plan;
    }

    private static string Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length)
            throw new ArgumentException("Missing " + name);
        return args[index + 1];
    }
}
