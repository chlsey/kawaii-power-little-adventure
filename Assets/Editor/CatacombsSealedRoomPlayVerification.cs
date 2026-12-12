using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// -executeMethod CatacombsSealedRoomPlayVerification.Run (no -quit). Generates Catacombs levels with
// sealed rooms in play mode and exercises them: every arena and puzzle room has a barrier per doorway,
// all open at start; entering an arena closes them and spawns its monsters, killing them reopens them;
// entering a puzzle room closes them, solving it reopens them. Levels with no sealed rooms are checked to
// have no barriers at all.
public static class CatacombsSealedRoomPlayVerification
{
    private const string Pending = "CatacombsSealedRoomPlayVerification.Pending";
    private const string ScenePath = "Assets/Scenes/InitialGenerationScene.unity";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Register() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (!SessionState.GetBool(Pending, false) || !EditorApplication.isPlaying || EditorApplication.isCompiling) return;
        PcgDungeonManager manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
        if (manager == null || UnityEngine.Object.FindFirstObjectByType<QaPlayerController>() == null) return;
        SessionState.SetBool(Pending, false);

        GenerationSettings settings = manager.GenerationSettings;
        DungeonType original = settings.generation.dungeonType;
        int exitCode = 0;
        try
        {
            manager.RemoteControlActive = true;
            settings.generation.dungeonType = DungeonType.Catacombs;
            Verify(manager, settings);
        }
        catch (Exception error)
        {
            Debug.LogError("SEALED PLAY FAIL: " + error);
            exitCode = 1;
        }
        finally
        {
            settings.generation.dungeonType = original;
        }
        EditorApplication.Exit(exitCode);
    }

    private static void Verify(PcgDungeonManager manager, GenerationSettings settings)
    {
        int arenas = 0, puzzles = 0, levels = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            PcgGenerationParameters parameters = CatacombsPolicyMapping.Parameters(seed, new float[CatacombsPolicyMapping.ActionSize], settings);
            parameters.Catacombs.ArenaRoomCount = 1;
            parameters.Catacombs.PuzzleRoomCount = 2;
            Check(Begin(manager, parameters), $"seed {seed}: generation or validation failed");
            levels++;
            QaPlayerController player = activePlayer;
            Room[] rooms = UnityEngine.Object.FindObjectsByType<Room>(FindObjectsSortMode.None);

            foreach (Room room in rooms.Where(r => r.Type == RoomType.Arena))
            {
                arenas++;
                var encounter = room.GetComponent<BossRoomEncounter>();
                Check(encounter != null, $"seed {seed}: {room.name} is an arena without an encounter");
                Check(encounter.Barriers.Count is >= 1 and <= 2, $"seed {seed}: {room.name} has {encounter.Barriers.Count} barriers");
                Check(encounter.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} starts closed");
                Check(room.GetComponentsInChildren<QaEnemy>().Length == 0, $"seed {seed}: {room.name} has monsters before entry");

                Teleport(player, room.transform.position);
                Check(encounter.TryActivate(player), $"seed {seed}: entering {room.name} did not start the fight");
                Check(encounter.Barriers.All(b => b.activeSelf), $"seed {seed}: {room.name} did not close");
                Check(encounter.Bosses.Count == encounter.RequiredEnemyCount && encounter.RequiredEnemyCount is >= 1 and <= 3,
                    $"seed {seed}: {room.name} spawned {encounter.Bosses.Count} of {encounter.RequiredEnemyCount}");
                foreach (QaEnemy boss in encounter.Bosses) boss.TakeDamage(1000f);
                typeof(BossRoomEncounter).GetMethod("FixedUpdate", Private).Invoke(encounter, null);
                Check(encounter.IsCleared && encounter.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} did not reopen");
            }

            foreach (Room room in rooms.Where(r => r.Type == RoomType.Puzzle))
            {
                puzzles++;
                var puzzleRoom = room.GetComponent<PuzzleRoom>();
                Check(puzzleRoom != null && puzzleRoom.Puzzle != null, $"seed {seed}: {room.name} has no puzzle");
                // A puzzle set room: two 1-tile barriers straight across the room from each other.
                Check(puzzleRoom.Barriers.Count == 2, $"seed {seed}: {room.name} has {puzzleRoom.Barriers.Count} barriers");
                Check(puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} starts closed");
                Check(puzzleRoom.Barriers.All(b => Mathf.Approximately(b.transform.localScale.x, 1f)), $"seed {seed}: {room.name} has a doorway wider than a tile");
                Vector3 gap = puzzleRoom.Barriers[0].transform.position - puzzleRoom.Barriers[1].transform.position;
                float span = room.GeneratedSize.x + 1;
                Check((Mathf.Approximately(Mathf.Abs(gap.x), span) && Mathf.Approximately(gap.z, 0f))
                    || (Mathf.Approximately(Mathf.Abs(gap.z), span) && Mathf.Approximately(gap.x, 0f)),
                    $"seed {seed}: {room.name}'s barriers are not straight across ({gap})");
                Vector3 leverOffset = puzzleRoom.Puzzle.transform.position - room.transform.position;
                Check(Mathf.Abs(leverOffset.x) > 0.1f || Mathf.Abs(leverOffset.z) > 0.1f,$"seed {seed}: {room.name}'s lever is in the middle");

                Teleport(player, room.transform.position);
                typeof(PuzzleRoom).GetMethod("FixedUpdate", Private).Invoke(puzzleRoom, null);
                Check(puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => b.activeSelf), $"seed {seed}: entering {room.name} did not lock it");
                Check(puzzleRoom.Puzzle is IInteractable lever && lever.Interact(player), $"seed {seed}: {room.name}'s puzzle could not be solved");
                Check(!puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} did not reopen");
            }
        }

        Check(puzzles == 2 * levels, $"{puzzles} puzzle rooms over {levels} levels, want 2 each");

        // Count 0: today's levels, no sealed rooms and no barriers anywhere.
        PcgGenerationParameters plain = CatacombsPolicyMapping.Parameters(3, new float[CatacombsPolicyMapping.ActionSize], settings);
        Check(Begin(manager, plain), "plain level failed");
        Check(UnityEngine.Object.FindObjectsByType<Room>(FindObjectsSortMode.None).All(r => r.Type != RoomType.Arena && r.Type != RoomType.Puzzle),
            "a level without sealed rooms has an arena or puzzle room");
        Check(GameObject.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None).All(t => t.name != "Boss Arena Barrier"),
            "a level without sealed rooms has barriers");

        Check(Brains().All(b => b.name == "Enemy"), "a level without monster weights does not use the settings' enemy list");

        Debug.Log($"SEALED PLAY PASS: {levels} levels, {arenas} arenas fought and reopened, {puzzles} puzzle rooms locked and solved, plain level has no barriers");
        VerifyMonsterMix(manager, settings);
        VerifyBasicArenas(manager, settings);
    }

    // ArenaBasicEnemies: arenas spawn only the settings' basic Enemy, at ArenaBasicEnemyHealth, even with
    // monster weights set, and still reopen once those are dead.
    private static void VerifyBasicArenas(PcgDungeonManager manager, GenerationSettings settings)
    {
        int fights = 0, arenas = 0;
        for (int seed = 60; seed < 66; seed++)
        {
            PcgGenerationParameters parameters = MixParameters(settings, seed, seed % 2, 1, 0, 1f);
            parameters.Catacombs.ArenaBasicEnemies = true;
            parameters.Catacombs.ArenaBasicEnemyHealth = 7f;
            Check(Begin(manager, parameters), $"basic seed {seed}: generation failed");
            foreach (BossRoomEncounter encounter in UnityEngine.Object.FindObjectsByType<BossRoomEncounter>(FindObjectsSortMode.None))
            {
                arenas++;
                Teleport(activePlayer, encounter.transform.position);
                Check(encounter.TryActivate(activePlayer), $"basic seed {seed}: arena did not start");
                foreach (QaEnemy boss in encounter.Bosses)
                {
                    fights++;
                    Check(boss.name == "Enemy", $"basic seed {seed}: arena spawned {boss.name}, expected Enemy");
                    Check(Mathf.Approximately(boss.Health, 7f), $"basic seed {seed}: arena Enemy has {boss.Health} health, expected 7");
                    boss.TakeDamage(1000f);
                }
                typeof(BossRoomEncounter).GetMethod("FixedUpdate", Private).Invoke(encounter, null);
                Check(encounter.IsCleared && encounter.Barriers.All(b => !b.activeSelf), $"basic seed {seed}: arena did not reopen");
            }
        }
        Check(arenas > 0 && fights > 0, $"basic arenas: no arenas ({arenas}) or enemies ({fights}) to check");
        Debug.Log($"BASIC ARENA PASS: {arenas} arenas, {fights} basic enemies at 7 health, all reopened");
    }

    // Weights pick the monsters in ordinary rooms and arenas; EnemyWindupScale scales every windup.
    private static void VerifyMonsterMix(PcgDungeonManager manager, GenerationSettings settings)
    {
        string[] names = { "Ash Imp", "Cinder Brute", "Ember Caster" };
        string[] champions = { "AshImpChampion", "CinderBruteChampion", "EmberCasterChampion" };
        var prefabWindup = settings.generation.catacombsMonsters.Take(3)
            .ToDictionary(m => m.name, m => m.gameObject.GetComponent<EnemyBrain>().WindupTime);
        HellSettings hell = settings.generation.hell;
        var championWindup = hell.roomBosses.ToDictionary(p => p.name, p => p.GetComponent<EnemyBrain>().WindupTime);

        for (int only = 0; only < 3; only++)
        {
            int monsters = 0, fights = 0;
            for (int seed = 20; seed < 26; seed++)
            {
                PcgGenerationParameters parameters = MixParameters(settings, seed, only == 0 ? 1 : 0, only == 1 ? 1 : 0, only == 2 ? 1 : 0, 0.5f);
                Check(Begin(manager, parameters), $"mix seed {seed}: generation failed");
                foreach (EnemyBrain brain in Brains())
                {
                    monsters++;
                    Check(brain.name == names[only], $"mix seed {seed}: weight on {names[only]} only, but spawned {brain.name}");
                    Check(Mathf.Abs(brain.WindupTime - prefabWindup[brain.name] * 0.5f) < 1e-4f, $"mix seed {seed}: {brain.name} windup {brain.WindupTime} not halved");
                }
                foreach (BossRoomEncounter encounter in UnityEngine.Object.FindObjectsByType<BossRoomEncounter>(FindObjectsSortMode.None))
                {
                    Teleport(activePlayer, encounter.transform.position);
                    Check(encounter.TryActivate(activePlayer), $"mix seed {seed}: arena did not start");
                    foreach (QaEnemy boss in encounter.Bosses)
                    {
                        fights++;
                        Check(boss.name == champions[only], $"mix seed {seed}: arena spawned {boss.name}, expected {champions[only]}");
                        float windup = boss.GetComponent<EnemyBrain>().WindupTime;
                        Check(Mathf.Abs(windup - championWindup[boss.name] * 0.5f) < 1e-4f, $"mix seed {seed}: {boss.name} windup {windup} not halved");
                    }
                }
            }
            Check(monsters > 0 && fights > 0, $"{names[only]}: no monsters ({monsters}) or champions ({fights}) to check");
            Debug.Log($"MIX PASS {names[only]} only: {monsters} room monsters and {fights} arena champions, all that type, windups halved");
        }

        var counts = new Dictionary<string, int>();
        for (int seed = 40; seed < 60; seed++)
        {
            Check(Begin(manager, MixParameters(settings, seed, 1, 1, 1, 1f)), $"mix seed {seed}: generation failed");
            foreach (EnemyBrain brain in Brains())
            {
                counts[brain.name] = counts.TryGetValue(brain.name, out int n) ? n + 1 : 1;
                Check(Mathf.Abs(brain.WindupTime - prefabWindup[brain.name]) < 1e-4f, $"mix seed {seed}: windup changed at scale 1");
            }
        }
        Check(names.All(counts.ContainsKey), "equal weights did not produce all three monsters");
        Debug.Log("MIX PASS equal weights over 20 levels: " + string.Join(", ", counts.Select(pair => $"{pair.Key} {pair.Value}")));
    }

    private static PcgGenerationParameters MixParameters(GenerationSettings settings, int seed, float imp, float brute, float caster, float windup)
    {
        PcgGenerationParameters parameters = CatacombsPolicyMapping.Parameters(seed, new float[CatacombsPolicyMapping.ActionSize], settings);
        parameters.Catacombs.ArenaRoomCount = 2;
        parameters.Catacombs.ImpWeight = imp;
        parameters.Catacombs.BruteWeight = brute;
        parameters.Catacombs.CasterWeight = caster;
        parameters.Catacombs.EnemyWindupScale = windup;
        return parameters;
    }

    // Ordinary-room monsters (arena champions only exist once an arena starts).
    private static EnemyBrain[] Brains() =>
        UnityEngine.Object.FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None)
            .Where(b => b.GetComponentInParent<BossRoomEncounter>() == null).ToArray();

    private static QaPlayerController activePlayer;

    // Generates a validated level and readies its player. The PCG branch's manager has
    // StartPlayerEpisode(parameters); main's only GenerateDungeon plus a private player spawn.
    private static bool Begin(PcgDungeonManager manager, PcgGenerationParameters parameters)
    {
        MethodInfo start = typeof(PcgDungeonManager).GetMethod("StartPlayerEpisode", new[] { typeof(PcgGenerationParameters) });
        bool ok;
        if (start != null)
        {
            ok = (bool)start.Invoke(manager, new object[] { parameters });
            activePlayer = manager.ActivePlayer;
        }
        else
        {
            ok = manager.GenerateDungeon(parameters);
            activePlayer = ok ? (QaPlayerController)typeof(PcgDungeonManager).GetMethod("SpawnOrReuseQaPlayer", Private).Invoke(manager, null) : null;
        }
        if (ok) activePlayer.BeginTest();
        return ok;
    }

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        if (body != null) body.enabled = false;
        player.transform.position = new Vector3(position.x, player.transform.position.y, position.z);
        if (body != null) body.enabled = true;
        player.BeginTest();
        Physics.SyncTransforms();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
