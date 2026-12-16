using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// -executeMethod HellBaselineVerification.Run -hellOut <file> -hellMode write|check (no -quit).
// Generates today's Hell levels (the settings' parameters) in play mode and records, per seed, the rooms,
// crates, Wardens, each arena's per-wave enemy count and the champions it spawns when it starts, and the
// next random value. Uses only APIs that predate the Hell PCG controls, so `write` runs on the old code
// and `check` on the new: default HellParameters must reproduce every record.
public static class HellBaselineVerification
{
    private const string Pending = "HellBaselineVerification.Pending";
    private const string ScenePath = "Assets/Scenes/InitialGenerationScene.unity";
    private const string HellSettingsPath = "Assets/PCGDungeon/Settings/HellGenerationSettings.asset";
    private const int Seeds = 40;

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
        Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
        if (manager == null || generator == null) return;
        SessionState.SetBool(Pending, false);
        int exitCode = 0;
        try
        {
            manager.RemoteControlActive = true;
            var settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(HellSettingsPath);
            var properties = new SerializedObject(generator);
            properties.FindProperty("generationSettings").objectReferenceValue = settings;
            properties.ApplyModifiedPropertiesWithoutUndo();
            var lines = new List<string>();
            for (int seed = 0; seed < Seeds; seed++)
                lines.Add(Record(manager, generator, settings, seed));
            string path = Argument("-hellOut");
            if (Argument("-hellMode") == "write")
            {
                File.WriteAllLines(path, lines);
                Debug.Log($"HELL BASELINE WRITTEN: {lines.Count} levels");
            }
            else
            {
                string[] expected = File.ReadAllLines(path);
                var differing = Enumerable.Range(0, Seeds).Where(i => i >= expected.Length || expected[i] != lines[i]).ToList();
                if (expected.Length != lines.Count || differing.Count > 0)
                    throw new InvalidOperationException($"{differing.Count} of {Seeds} levels differ, first seed {differing.FirstOrDefault()}:\n"
                        + (differing.Count > 0 && differing[0] < expected.Length ? expected[differing[0]] + "\n" + lines[differing[0]] : ""));
                Debug.Log($"HELL BASELINE PASS: {Seeds} levels identical");
            }
        }
        catch (Exception error)
        {
            Debug.LogError("HELL BASELINE FAIL: " + error);
            exitCode = 1;
        }
        EditorApplication.Exit(exitCode);
    }

    private static string Record(PcgDungeonManager manager, Generator generator, GenerationSettings settings, int seed)
    {
        PcgGenerationParameters parameters = PcgPolicyMapping.Parameters(seed, PcgPolicyMapping.MinRooms, settings);
        if (!manager.StartPlayerEpisode(parameters)) return $"{seed} failed";
        QaPlayerController player = manager.ActivePlayer;
        player.BeginTest();
        var text = new StringBuilder($"{seed}");
        foreach (Room room in generator.GetComponentsInChildren<Room>())
            text.Append($" room {V(room.transform.position)} {room.GeneratedSize}");
        foreach (BreakableCover crate in generator.GetComponentsInChildren<BreakableCover>())
            text.Append($" crate {V(crate.transform.position)}");
        foreach (QaEnemy enemy in generator.GetComponentsInChildren<QaEnemy>())
            text.Append($" placed {enemy.name} {V(enemy.transform.position)} {enemy.Health:0.##}");
        text.Append($" next {UnityEngine.Random.value:0.000000}");
        foreach (BossRoomEncounter arena in generator.GetComponentsInChildren<BossRoomEncounter>())
        {
            Teleport(player, arena.transform.position);
            arena.TryActivate(player);
            text.Append($" arena {arena.RequiredEnemyCount} [{string.Join(",", arena.Bosses.Select(b => b == null ? "-" : $"{b.name} {V(b.transform.position)}"))}]");
        }
        manager.EndPlayerEpisode("baseline");
        return text.ToString();
    }

    private static string V(Vector3 v) => $"({v.x:0.#},{v.z:0.#})";

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        if (body != null) body.enabled = false;
        player.transform.position = new Vector3(position.x, player.transform.position.y, position.z);
        if (body != null) body.enabled = true;
        Physics.SyncTransforms();
    }

    private static string Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name);
        return args[index + 1];
    }
}
