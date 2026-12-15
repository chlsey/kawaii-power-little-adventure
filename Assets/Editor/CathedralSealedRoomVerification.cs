using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

// Batch checks for Cathedral arenas and puzzle set rooms, run with -executeMethod:
//   CathedralSealedRoomVerification.WriteBaseline  -sealedOut <file>   layout + role hashes of today's levels
//   CathedralSealedRoomVerification.CheckBaseline  -sealedOut <file>   ArenaRoomCount and PuzzleRoomCount 0 must reproduce them
//   CathedralSealedRoomVerification.CheckSealed                        arena and puzzle set room rules, and the policy decoder
// The layout stage only (CathedralGenerator + RoomRoleAssigner), as the Generator runs it.
public static class CathedralSealedRoomVerification
{
    private const string SettingsPath = "Assets/PCGDungeon/Settings/Settings.asset";
    private const int Seeds = 200;

    public static void WriteBaseline()
    {
        File.WriteAllLines(Argument("-sealedOut"), Hashes(Baseline()));
        Debug.Log($"CATHEDRAL BASELINE WRITTEN: {Seeds} seeds");
    }

    public static void CheckBaseline()
    {
        string[] expected = File.ReadAllLines(Argument("-sealedOut"));
        string[] actual = Hashes(Baseline()).ToArray();
        int differing = expected.Zip(actual, (a, b) => a == b ? 0 : 1).Sum();
        if (expected.Length != actual.Length || differing > 0)
            throw new InvalidOperationException($"No arenas or puzzle rooms changed {differing} of {expected.Length} layouts.");
        Debug.Log($"CATHEDRAL BASELINE PASS: {actual.Length} layouts identical");
    }

    // Sealed layouts at several (arena, puzzle, keys) settings.
    // Arenas: the arena size, budded (not spine), neither spawn nor exit, not treasure-shaped, and the exit
    // and every key room stay walkable from the spawn with all arenas walled off (tile flood).
    // Puzzle set rooms: the set size, neither spawn nor exit, no key or treasure, and the lever one tile
    // in from the walls and off every row and column a doorway opens onto.
    public static void CheckSealed()
    {
        var report = new StringBuilder();
        foreach ((int arenaCount, int puzzleCount, int keys) in new[] { (1, 0, 1), (2, 0, 1), (3, 0, 1), (3, 0, 3), (0, 1, 1), (0, 2, 1), (0, 3, 1), (2, 2, 2) })
        {
            CathedralParameters parameters = Baseline();
            parameters.ArenaRoomCount = arenaCount;
            parameters.PuzzleRoomCount = puzzleCount;
            parameters.ExitKeyCount = keys;
            int levels = 0, failed = 0, arenas = 0, puzzles = 0, shortArenas = 0, shortPuzzles = 0, keyRooms = 0, keysPastPuzzle = 0, arenaDoors = 0;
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
                    arenaDoors += doors;
                    Require(doors >= 1, seed, $"arena {i} has no doorway");
                    Require(room.Rect.width == parameters.ArenaRoomSize && room.Rect.height == parameters.ArenaRoomSize, seed, $"arena {i} is {room.Rect.size}");
                    Require(!room.IsSpine, seed, $"arena {i} is a spine room");
                    Require(i != plan.SpawnRoom && i != plan.BossRoom, seed, $"arena {i} is the spawn or exit");
                    Require(room.Role == RoomType.Arena, seed, $"arena {i} has role {room.Role}");
                    Require(room.TreasureTemplate < 0, seed, $"arena {i} is treasure-shaped");
                }
                foreach (int i in puzzleRooms)
                    RequireSetPuzzle(plan, i, parameters, seed);
                RequireOptional(plan, arenaRooms, seed);
                int levelKeys = plan.Rooms.Count(room => room.Role == RoomType.Key);
                Require(levelKeys == keys, seed, $"{levelKeys} key rooms, want {keys}");
                keyRooms += levelKeys;
                keysPastPuzzle += KeysPastPuzzles(plan, puzzleRooms);
            }
            Require(levels > 0, -1, $"no level generated for arenas {arenaCount}, puzzles {puzzleCount}");
            report.AppendLine($"arenas {arenaCount}, puzzles {puzzleCount}, keys {keys}: {levels} levels, {failed} failed; "
                + $"arenas {arenas} ({(float)arenas / levels:0.00}/level, {shortArenas} levels short, {(float)arenaDoors / Mathf.Max(1, arenas):0.00} doorways each); "
                + $"puzzle rooms {puzzles} ({(float)puzzles / levels:0.00}/level, {shortPuzzles} levels short); "
                + $"rooms behind arenas {behind}; key rooms {keyRooms}, {keysPastPuzzle} only reachable through a puzzle room");
        }
        Debug.Log("CATHEDRAL SEALED CHECK PASS\n" + report);
        CheckDecoder();
    }

    // The all-zero action keeps the asset's values; extreme actions stay buildable.
    private static void CheckDecoder()
    {
        CathedralParameters baseline = Baseline();
        CathedralParameters zero = CathedralPolicyMapping.Decode(new float[CathedralPolicyMapping.ActionSize], baseline);
        Require(JsonUtility.ToJson(zero) == JsonUtility.ToJson(baseline), -1, "the all-zero action changed the asset's parameters:\n"
            + JsonUtility.ToJson(zero) + "\n" + JsonUtility.ToJson(baseline));

        var report = new StringBuilder();
        foreach (float a in new[] { -1f, 1f })
        {
            float[] action = Enumerable.Repeat(a, CathedralPolicyMapping.ActionSize).ToArray();
            CathedralParameters p = CathedralPolicyMapping.Decode(action, baseline);
            int levels = 0;
            for (int seed = 0; seed < 50; seed++)
                if (Layout(seed, p) != null) levels++;
            Require(levels == 50, -1, $"action {a}: only {levels} of 50 layouts generated");
            report.AppendLine($"action {a}: grid {p.GridWidth}x{p.GridHeight}, buds [{string.Join(",", p.BudSizes)}], keys {p.ExitKeyCount}, "
                + $"enemy scale {p.EnemyCountScale:0.00}, arenas {p.ArenaRoomCount} x {p.ArenaEnemyMin}-{p.ArenaEnemyMax}, puzzles {p.PuzzleRoomCount}, "
                + $"min floor {p.MinWalkableTiles}: 50 of 50 layouts");
        }
        Debug.Log("CATHEDRAL DECODER PASS\n" + report);
    }

    private static readonly Vector2Int[] Steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

    private static void RequireSetPuzzle(Predungeon plan, int i, CathedralParameters parameters, int seed)
    {
        PreRoom room = plan.Rooms[i];
        RectInt rect = room.Rect;
        int size = Mathf.Max(5, parameters.PuzzleRoomSize);
        Require(rect.width == size && rect.height == size, seed, $"puzzle room {i} is {rect.size}, want {size}");
        Require(!room.IsSpine, seed, $"puzzle room {i} is a spine room");
        Require(i != plan.SpawnRoom && i != plan.BossRoom, seed, $"puzzle room {i} is the spawn or exit");
        Require(room.Role == RoomType.Puzzle && room.Sealed, seed, $"puzzle room {i} has role {room.Role}, sealed {room.Sealed}");
        Require(room.TreasureTemplate < 0, seed, $"puzzle room {i} is treasure-shaped");

        var doorways = new List<Vector2Int>();
        foreach (Vector2Int cell in new RectInt(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2).allPositionsWithin)
        {
            bool sideX = cell.x == rect.xMin - 1 || cell.x == rect.xMax;
            bool sideY = cell.y == rect.yMin - 1 || cell.y == rect.yMax;
            if (sideX != sideY && plan.IsFloor(cell)) doorways.Add(cell);
        }
        Require(doorways.Count >= 1, seed, $"puzzle room {i} has no doorway");

        Vector2Int lever = room.LeverCell;
        Require(lever.x > rect.xMin && lever.x < rect.xMax - 1 && lever.y > rect.yMin && lever.y < rect.yMax - 1, seed, $"puzzle room {i}'s lever {lever} touches a wall");
        bool innerRing = lever.x == rect.xMin + 1 || lever.x == rect.xMax - 2 || lever.y == rect.yMin + 1 || lever.y == rect.yMax - 2;
        Require(innerRing, seed, $"puzzle room {i}'s lever {lever} is not one tile in from a wall");
        foreach (Vector2Int door in doorways)
        {
            bool sideX = door.x == rect.xMin - 1 || door.x == rect.xMax;
            Require(sideX ? lever.y != door.y : lever.x != door.x, seed, $"puzzle room {i}'s lever {lever} is in line with its doorway {door}");
        }
        Require(!room.MidPoints.Contains(lever), seed, $"puzzle room {i}'s lever is on its midpoint");
    }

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

    // The Cathedral Settings asset's parameters with no sealed rooms.
    private static CathedralParameters Baseline()
    {
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath);
        CathedralParameters parameters = JsonUtility.FromJson<CathedralParameters>(JsonUtility.ToJson(settings.generation.cathedral.parameters));
        parameters.ArenaRoomCount = 0;
        parameters.PuzzleRoomCount = 0;
        return parameters;
    }

    private static IEnumerable<string> Hashes(CathedralParameters parameters)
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

    // The Generator's layout stage for one seed. The cathedral's puzzle rooms come from its own parameters.
    public static Predungeon Layout(int seed, CathedralParameters parameters)
    {
        Data level = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath).generation;
        UnityEngine.Random.InitState(seed);
        var sizes = level.treasureRooms.Select(template => template.size).ToList();
        Predungeon plan = new CathedralGenerator(parameters, sizes, level.treasureRoomCount).Generate();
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
