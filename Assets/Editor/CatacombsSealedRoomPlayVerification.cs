using System;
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
        if (manager == null || manager.ActivePlayer == null) return;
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
            parameters.Catacombs.SealedRoomCount = 2;
            parameters.Catacombs.SealedArenaShare = 0.5f;
            Check(manager.StartPlayerEpisode(parameters), $"seed {seed}: generation or validation failed");
            levels++;
            QaPlayerController player = manager.ActivePlayer;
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
                Check(puzzleRoom.Barriers.Count is >= 1 and <= 2, $"seed {seed}: {room.name} has {puzzleRoom.Barriers.Count} barriers");
                Check(puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} starts closed");

                Teleport(player, room.transform.position);
                typeof(PuzzleRoom).GetMethod("FixedUpdate", Private).Invoke(puzzleRoom, null);
                Check(puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => b.activeSelf), $"seed {seed}: entering {room.name} did not lock it");
                Check(puzzleRoom.Puzzle is IInteractable lever && lever.Interact(player), $"seed {seed}: {room.name}'s puzzle could not be solved");
                Check(!puzzleRoom.IsLocked && puzzleRoom.Barriers.All(b => !b.activeSelf), $"seed {seed}: {room.name} did not reopen");
            }
        }

        // Count 0: today's levels, no sealed rooms and no barriers anywhere.
        PcgGenerationParameters plain = CatacombsPolicyMapping.Parameters(3, new float[CatacombsPolicyMapping.ActionSize], settings);
        Check(manager.StartPlayerEpisode(plain), "plain level failed");
        Check(UnityEngine.Object.FindObjectsByType<Room>(FindObjectsSortMode.None).All(r => r.Type != RoomType.Arena && r.Type != RoomType.Puzzle),
            "a level without sealed rooms has an arena or puzzle room");
        Check(GameObject.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None).All(t => t.name != "Boss Arena Barrier"),
            "a level without sealed rooms has barriers");

        Debug.Log($"SEALED PLAY PASS: {levels} levels, {arenas} arenas fought and reopened, {puzzles} puzzle rooms locked and solved, plain level has no barriers");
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
