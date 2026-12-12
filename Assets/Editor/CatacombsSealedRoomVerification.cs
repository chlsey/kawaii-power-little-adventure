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
//   CatacombsSealedRoomVerification.CheckBaseline  -sealedOut <file>   ArenaRoomCount and PuzzleRoomCount 0 must reproduce them
//   CatacombsSealedRoomVerification.CheckSealed                        arena and puzzle set room rules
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
            throw new InvalidOperationException($"No arenas or puzzle rooms changed {differing} of {expected.Length} layouts.");
        Debug.Log($"SEALED BASELINE PASS: {actual.Length} layouts identical");
    }

    // Sealed layouts at several (arena, puzzle) counts.
    // Arenas: 1-2 doorways, big enough, neither spawn nor exit, and the exit and every key room stay
    // walkable from the spawn with all arenas walled off (tile flood, independent of the room graph).
    // Puzzle set rooms: the set size, exactly two 1-tile doorways straight across from each other, the
    // lever one tile in from the walls and off that line, neither spawn nor exit, no key or treasure.
    public static void CheckSealed()
    {
        var report = new StringBuilder();
        foreach ((int arenaCount, int puzzleCount) in new[] { (1, 0), (2, 0), (3, 0), (0, 1), (0, 2), (0, 3), (2, 2) })
        {
            CatacombsParameters parameters = Baseline();
            parameters.ArenaRoomCount = arenaCount;
            parameters.PuzzleRoomCount = puzzleCount;
            int levels = 0, failed = 0, arenas = 0, puzzles = 0, oneDoor = 0, shortArenas = 0, shortPuzzles = 0, keys = 0, keysPastPuzzle = 0;
            behind = 0;
            for (int seed = 0; seed < Seeds; seed++)
            {
                Predungeon plan = Layout(seed, parameters);
                if (plan == null) { failed++; continue; }
                levels++;
                List<int> arenaRooms = Enumerable.Range(0, plan.Rooms.Count).Where(i => plan.Rooms[i].Sealed && !plan.Rooms[i].SetPuzzle).ToList();
                List<int> puzzleRooms = Enumerable.Range(0, plan.Rooms.Count).Where(i => plan.Rooms[i].SetPuzzle).ToList();
                arenas += arenaRooms.Count;
                puzzles += puzzleRooms.Count;
                if (arenaRooms.Count < arenaCount) shortArenas++;
                if (puzzleRooms.Count < puzzleCount) shortPuzzles++;
                foreach (int i in arenaRooms)
                {
                    PreRoom room = plan.Rooms[i];
                    int doors = CatacombsGenerator.Doorways(plan, room.Rect);
                    Require(doors >= 1 && doors <= 2, seed, $"arena {i} has {doors} doorways");
                    Require(room.Rect.width >= parameters.ArenaRoomMinSize && room.Rect.height >= parameters.ArenaRoomMinSize, seed, $"arena {i} is {room.Rect.size}");
                    Require(i != plan.SpawnRoom && i != plan.BossRoom, seed, $"arena {i} is the spawn or exit");
                    Require(room.Role == RoomType.Arena, seed, $"arena {i} has role {room.Role}");
                    Require(room.TreasureTemplate < 0, seed, $"arena {i} is treasure-shaped");
                    if (doors == 1) oneDoor++;
                }
                foreach (int i in puzzleRooms)
                    RequireSetPuzzle(plan, i, parameters, seed);
                RequireOptional(plan, arenaRooms, seed);
                keys += plan.Rooms.Count(room => room.Role == RoomType.Key);
                keysPastPuzzle += KeysPastPuzzles(plan, puzzleRooms);
            }
            report.AppendLine($"arenas {arenaCount}, puzzles {puzzleCount}: {levels} levels, {failed} failed; "
                + $"arenas {arenas} ({(float)arenas / Mathf.Max(1, levels):0.00}/level, {shortArenas} levels short, {oneDoor} one-doorway); "
                + $"puzzle rooms {puzzles} ({(float)puzzles / Mathf.Max(1, levels):0.00}/level, {shortPuzzles} levels short); "
                + $"rooms behind arenas {behind}; key rooms {keys} ({(float)keys / Mathf.Max(1, levels):0.00}/level, want {parameters.ExitKeyCount}), "
                + $"{keysPastPuzzle} only reachable through a puzzle room");
        }
        Debug.Log("SEALED CHECK PASS\n" + report);
    }

    private static readonly Vector2Int[] Steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

    private static void RequireSetPuzzle(Predungeon plan, int i, CatacombsParameters parameters, int seed)
    {
        PreRoom room = plan.Rooms[i];
        RectInt rect = room.Rect;
        int size = Mathf.Max(5, parameters.PuzzleRoomSize);
        Require(rect.width == size && rect.height == size, seed, $"puzzle room {i} is {rect.size}, want {size}");
        Require(i != plan.SpawnRoom && i != plan.BossRoom, seed, $"puzzle room {i} is the spawn or exit");
        Require(room.Role == RoomType.Puzzle && room.Sealed, seed, $"puzzle room {i} has role {room.Role}, sealed {room.Sealed}");
        Require(room.TreasureTemplate < 0, seed, $"puzzle room {i} is treasure-shaped");

        // Every floor tile on the wall ring (corners excluded) is a doorway tile.
        var doorways = new List<Vector2Int>();
        foreach (Vector2Int cell in new RectInt(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2).allPositionsWithin)
        {
            bool sideX = cell.x == rect.xMin - 1 || cell.x == rect.xMax;
            bool sideY = cell.y == rect.yMin - 1 || cell.y == rect.yMax;
            if (sideX != sideY && plan.IsFloor(cell)) doorways.Add(cell);
        }
        Require(doorways.Count == 2, seed, $"puzzle room {i} has {doorways.Count} doorway tiles: {string.Join(" ", doorways)}");
        Vector2Int a = doorways[0], b = doorways[1];
        bool acrossX = a.y == b.y && Mathf.Abs(a.x - b.x) == size + 1;
        bool acrossY = a.x == b.x && Mathf.Abs(a.y - b.y) == size + 1;
        Require(acrossX || acrossY, seed, $"puzzle room {i}'s doorways {a} and {b} are not straight across");

        Vector2Int lever = room.LeverCell;
        Require(lever.x > rect.xMin && lever.x < rect.xMax - 1 && lever.y > rect.yMin && lever.y < rect.yMax - 1, seed, $"puzzle room {i}'s lever {lever} touches a wall");
        Require(acrossX ? lever.y != a.y : lever.x != a.x, seed, $"puzzle room {i}'s lever {lever} is on the line between its doorways");
        Require(!room.MidPoints.Contains(lever), seed, $"puzzle room {i}'s lever is on its midpoint");
    }

    // Key rooms the spawn cannot reach with the puzzle rooms walled off: keys a player must pass a lever
    // for. Allowed (a pulled lever reopens the room); counted for the report.
    private static int KeysPastPuzzles(Predungeon plan, List<int> puzzleRooms)
    {
        HashSet<Vector2Int> seen = Flood(plan, puzzleRooms);
        return plan.Rooms.Count(room => room.Role == RoomType.Key && !seen.Contains(room.MidPoints[0]));
    }

    private static HashSet<Vector2Int> Flood(Predungeon plan, List<int> walledRooms)
    {
        var walls = new HashSet<Vector2Int>();
        foreach (int i in walledRooms)
            foreach (Vector2Int cell in plan.Rooms[i].Rect.allPositionsWithin)
                walls.Add(cell);
        var seen = new HashSet<Vector2Int>();
        var open = new Stack<Vector2Int>();
        Vector2Int start = plan.Rooms[plan.SpawnRoom].MidPoints[0];
        seen.Add(start);
        open.Push(start);
        while (open.Count > 0)
        {
            Vector2Int cell = open.Pop();
            foreach (Vector2Int step in Steps)
            {
                Vector2Int next = cell + step;
                if (plan.IsFloor(next) && !walls.Contains(next) && seen.Add(next))
                    open.Push(next);
            }
        }
        return seen;
    }

    private static void RequireOptional(Predungeon plan, List<int> arenaRooms, int seed)
    {
        HashSet<Vector2Int> seen = Flood(plan, arenaRooms);
        // The level must be finishable around the arenas: the exit and every key room. Other rooms
        // may sit behind one, as an optional branch.
        for (int i = 0; i < plan.Rooms.Count; i++)
        {
            if (i != plan.BossRoom && plan.Rooms[i].Role != RoomType.Key) continue;
            foreach (Vector2Int cell in plan.Rooms[i].Rect.allPositionsWithin)
                Require(seen.Contains(cell), seed, $"room {i} ({plan.Rooms[i].Role}) is only reachable through an arena");
        }
        behind += Enumerable.Range(0, plan.Rooms.Count).Count(i => !arenaRooms.Contains(i) && !seen.Contains(plan.Rooms[i].MidPoints[0]));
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
