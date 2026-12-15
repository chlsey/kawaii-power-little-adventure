using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// -executeMethod CathedralSealedRoomPlayVerification.Run (no -quit). Generates Cathedral levels with
// arenas and puzzle set rooms in play mode and exercises them, as CatacombsSealedRoomPlayVerification
// does for the catacombs: every sealed room has a barrier per doorway, all open at start; entering an
// arena closes them and spawns its monsters, killing them reopens them; entering a puzzle room closes
// them, pulling its lever reopens them. Also checks basic-enemy arenas, the monster mix, the exit key
// count with both exit locks, and that a level with no sealed rooms has no barriers.
public static class CathedralSealedRoomPlayVerification
{
    private const string Pending = "CathedralSealedRoomPlayVerification.Pending";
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
            settings.generation.dungeonType = DungeonType.Cathedral;
            Verify(manager, settings);
        }
        catch (Exception error)
        {
            Debug.LogError("CATHEDRAL PLAY FAIL: " + error);
            exitCode = 1;
        }
        finally
        {
            settings.generation.dungeonType = original;
        }
        EditorApplication.Exit(exitCode);
    }

    private static PcgGenerationParameters Plain(GenerationSettings settings, int seed)
    {
        PcgGenerationParameters parameters = CathedralPolicyMapping.Parameters(seed, new float[CathedralPolicyMapping.ActionSize], settings);
        parameters.Cathedral.PuzzleRoomCount = 0;
        parameters.Cathedral.ArenaRoomCount = 0;
        return parameters;
    }

    private static void Verify(PcgDungeonManager manager, GenerationSettings settings)
    {
        int arenas = 0, puzzles = 0, levels = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            PcgGenerationParameters parameters = Plain(settings, seed);
            parameters.Cathedral.ArenaRoomCount = 1;
            parameters.Cathedral.PuzzleRoomCount = 2;
            Check(Begin(manager, parameters), $"seed {seed}: generation or validation failed");
            levels++;
            QaPlayerController player = activePlayer;
            Room[] rooms = UnityEngine.Object.FindObjectsByType<Room>(FindObjectsSortMode.None);

            foreach (Room room in rooms.Where(r => r.Type == RoomType.Arena))
            {
                arenas++;
                var encounter = room.GetComponent<BossRoomEncounter>();
                Check(encounter != null, $"seed {seed}: {room.name} is an arena without an encounter");
                Check(encounter.Barriers.Count is >= 1 and <= 3, $"seed {seed}: {room.name} has {encounter.Barriers.Count} barriers");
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
                Check(puzzleRoom.Barriers.Count is >= 1 and <= 3, $"seed {seed}: {room.name} has {puzzleRoom.Barriers.Count} barriers");
                Check(puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} starts closed");
                Check(room.GetComponentsInChildren<QaEnemy>().Length == 0, $"seed {seed}: {room.name} has enemies");
                Vector3 leverOffset = puzzleRoom.Puzzle.transform.position - room.transform.position;
                Check(Mathf.Abs(leverOffset.x) > 0.1f || Mathf.Abs(leverOffset.z) > 0.1f, $"seed {seed}: {room.name}'s lever is in the middle");

                Teleport(player, room.transform.position);
                typeof(PuzzleRoom).GetMethod("FixedUpdate", Private).Invoke(puzzleRoom, null);
                Check(puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => b.activeSelf), $"seed {seed}: entering {room.name} did not lock it");
                Check(puzzleRoom.Puzzle is IInteractable lever && lever.Interact(player), $"seed {seed}: {room.name}'s puzzle could not be solved");
                Check(!puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} did not reopen");
            }
        }
        Check(arenas > 0, $"no arenas over {levels} levels");
        Check(puzzles == 2 * levels, $"{puzzles} puzzle rooms over {levels} levels, want 2 each");

        // Count 0: no sealed rooms and no barriers anywhere.
        Check(Begin(manager, Plain(settings, 3)), "plain level failed");
        Check(UnityEngine.Object.FindObjectsByType<Room>(FindObjectsSortMode.None).All(r => r.Type != RoomType.Arena && r.Type != RoomType.Puzzle),
            "a level without sealed rooms has an arena or puzzle room");
        Check(GameObject.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None).All(t => t.name != "Boss Arena Barrier"),
            "a level without sealed rooms has barriers");
        Check(Brains().All(b => b.name == "Enemy"), "a level without monster weights does not use the settings' enemy list");

        Debug.Log($"CATHEDRAL PLAY PASS: {levels} levels, {arenas} arenas fought and reopened, {puzzles} puzzle rooms locked and solved, plain level has no barriers");
        VerifyExitKeys(manager, settings);
        VerifyBasicArenas(manager, settings);
        VerifyMonsterMix(manager, settings);
    }

    // ExitKeyCount keys either way; the doors (ExitLock) or the gate (ExitKeyGate) want all of them.
    private static void VerifyExitKeys(PcgDungeonManager manager, GenerationSettings settings)
    {
        foreach (bool gate in new[] { false, true })
        {
            for (int seed = 30; seed < 36; seed++)
            {
                PcgGenerationParameters parameters = Plain(settings, seed);
                parameters.Cathedral.ExitKeyCount = 3;
                parameters.Cathedral.ExitKeyGate = gate;
                Check(Begin(manager, parameters), $"keys seed {seed}: generation failed");
                Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
                int keys = UnityEngine.Object.FindObjectsByType<QaLootPickup>(FindObjectsSortMode.None).Count(p => p.Item is KeyDefinition);
                Check(keys == 3, $"keys seed {seed}: {keys} keys placed, want 3");
                if (gate)
                {
                    Check(generator.ExitGate != null && generator.ExitGate.RequiredKeys == 3 && generator.ExitLocks.Count == 0,
                        $"keys seed {seed}: the exit gate wants {generator.ExitGate?.RequiredKeys} keys, {generator.ExitLocks.Count} locked doors");
                }
                else
                {
                    Check(generator.ExitGate == null && generator.ExitLocks.Count > 0 && generator.ExitLocks.All(l => l.RequiredKeys == 3 && l.IsLocked),
                        $"keys seed {seed}: {generator.ExitLocks.Count} exit doors, gate {generator.ExitGate != null}");
                    Check(!generator.ExitLocks[0].Interact(activePlayer), $"keys seed {seed}: an exit door opened without keys");
                }
            }
        }
        Debug.Log("CATHEDRAL KEYS PASS: 3 keys placed, wanted by the exit doors and by the exit gate");
    }

    private static void VerifyBasicArenas(PcgDungeonManager manager, GenerationSettings settings)
    {
        int fights = 0, arenas = 0;
        for (int seed = 60; seed < 66; seed++)
        {
            PcgGenerationParameters parameters = Plain(settings, seed);
            parameters.Cathedral.ArenaRoomCount = 2;
            parameters.Cathedral.ImpWeight = 1f;
            parameters.Cathedral.ArenaBasicEnemies = true;
            parameters.Cathedral.ArenaBasicEnemyHealth = 7f;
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
        Debug.Log($"CATHEDRAL BASIC ARENA PASS: {arenas} arenas, {fights} basic enemies at 7 health, all reopened");
    }

    // Weights pick the monsters in ordinary rooms and arenas; EnemyWindupScale scales every windup.
    private static void VerifyMonsterMix(PcgDungeonManager manager, GenerationSettings settings)
    {
        var prefabWindup = settings.generation.catacombsMonsters.Take(3)
            .ToDictionary(m => m.name, m => m.gameObject.GetComponent<EnemyBrain>().WindupTime);
        HellSettings hell = settings.generation.hell;
        var championWindup = hell.roomBosses.ToDictionary(p => p.name, p => p.GetComponent<EnemyBrain>().WindupTime);
        int monsters = 0, fights = 0;
        for (int seed = 20; seed < 26; seed++)
        {
            PcgGenerationParameters parameters = Plain(settings, seed);
            parameters.Cathedral.ArenaRoomCount = 2;
            parameters.Cathedral.CasterWeight = 1f;
            parameters.Cathedral.EnemyWindupScale = 0.5f;
            Check(Begin(manager, parameters), $"mix seed {seed}: generation failed");
            foreach (EnemyBrain brain in Brains())
            {
                monsters++;
                Check(brain.name == "Ember Caster", $"mix seed {seed}: weight on Ember Caster only, but spawned {brain.name}");
                Check(Mathf.Abs(brain.WindupTime - prefabWindup[brain.name] * 0.5f) < 1e-4f, $"mix seed {seed}: {brain.name} windup {brain.WindupTime} not halved");
            }
            foreach (BossRoomEncounter encounter in UnityEngine.Object.FindObjectsByType<BossRoomEncounter>(FindObjectsSortMode.None))
            {
                Teleport(activePlayer, encounter.transform.position);
                Check(encounter.TryActivate(activePlayer), $"mix seed {seed}: arena did not start");
                foreach (QaEnemy boss in encounter.Bosses)
                {
                    fights++;
                    Check(boss.name == "EmberCasterChampion", $"mix seed {seed}: arena spawned {boss.name}, expected EmberCasterChampion");
                    float windup = boss.GetComponent<EnemyBrain>().WindupTime;
                    Check(Mathf.Abs(windup - championWindup[boss.name] * 0.5f) < 1e-4f, $"mix seed {seed}: {boss.name} windup {windup} not halved");
                }
            }
        }
        Check(monsters > 0 && fights > 0, $"mix: no monsters ({monsters}) or champions ({fights}) to check");
        Debug.Log($"CATHEDRAL MIX PASS: {monsters} room monsters and {fights} arena champions, all Ember Casters, windups halved");
    }

    // Ordinary-room monsters (arena champions only exist once an arena starts).
    private static EnemyBrain[] Brains() =>
        UnityEngine.Object.FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None)
            .Where(b => b.GetComponentInParent<BossRoomEncounter>() == null).ToArray();

    private static QaPlayerController activePlayer;

    private static bool Begin(PcgDungeonManager manager, PcgGenerationParameters parameters)
    {
        bool ok = manager.StartPlayerEpisode(parameters);
        activePlayer = manager.ActivePlayer;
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
