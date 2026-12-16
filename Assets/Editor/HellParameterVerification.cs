using System;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// -executeMethod HellParameterVerification.Run (no -quit). Exercises the Hell PCG controls in play mode:
// the all-zero action keeps the settings' parameters; room counts 2-8 build that many sealed arenas, all
// required by the exit; extra boss rooms get Wardens (never the spawn room); waves spawn one after another
// while the room stays sealed; the monster weights, health and windup scales and the crate count apply;
// and extreme actions (-1, +1, and the policy's usual spread) still build.
public static class HellParameterVerification
{
    private const string Pending = "HellParameterVerification.Pending";
    private const string ScenePath = "Assets/Scenes/InitialGenerationScene.unity";
    private const string HellSettingsPath = "Assets/PCGDungeon/Settings/HellGenerationSettings.asset";
    private static readonly MethodInfo EncounterStep =
        typeof(BossRoomEncounter).GetMethod("FixedUpdate", BindingFlags.Instance | BindingFlags.NonPublic);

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
            Debug.Log("HELL PARAMETER PASS\n" + Verify(manager, generator, settings));
        }
        catch (Exception error)
        {
            Debug.LogError("HELL PARAMETER FAIL: " + error);
            exitCode = 1;
        }
        EditorApplication.Exit(exitCode);
    }

    private static string Verify(PcgDungeonManager manager, Generator generator, GenerationSettings settings)
    {
        var report = new StringBuilder();
        HellSettings theme = settings.generation.hell;
        HellParameters baseline = theme.parameters;

        // The all-zero action is the settings' level.
        HellParameters zero = HellPolicyMapping.Decode(new float[HellPolicyMapping.ActionSize], baseline, theme.coverCratesPerRoom);
        Check(JsonUtility.ToJson(zero) == JsonUtility.ToJson(baseline), "the all-zero action changed the parameters:\n"
            + JsonUtility.ToJson(zero) + "\n" + JsonUtility.ToJson(baseline));
        // Room count stays at today's for |a| < 0.5.
        foreach (float a in new[] { -0.45f, -0.2f, 0.2f, 0.45f })
        {
            var action = new float[HellPolicyMapping.ActionSize];
            action[HellPolicyMapping.RoomCount] = a;
            Check(HellPolicyMapping.Decode(action, baseline, 4).RoomCount == baseline.RoomCount, $"room action {a} changed the count");
        }
        // Monsters per wave: exactly 0 keeps the random roll; otherwise centred on the roll's mean (2 for 1-3).
        foreach ((float a, int expected) in new[] { (0f, 0), (-1f, 1), (-0.2f, 1), (-0.1f, 2), (0.1f, 2), (0.5f, 4), (1f, 5) })
        {
            var action = new float[HellPolicyMapping.ActionSize];
            action[HellPolicyMapping.EnemiesPerWave] = a;
            int got = HellPolicyMapping.Decode(action, baseline, 4, (theme.minEnemiesPerRoom + theme.maxEnemiesPerRoom) / 2f).EnemiesPerWave;
            Check(got == expected, $"monsters-per-wave action {a} gave {got}, expected {expected}");
        }

        // Room counts.
        for (int rooms = 2; rooms <= HellGenerator.MaxRooms; rooms++)
        {
            for (int seed = 0; seed < 5; seed++)
            {
                HellParameters p = Copy(baseline);
                p.RoomCount = rooms;
                p.GridSize = Mathf.Max(p.GridSize, HellGenerator.RequiredGrid(rooms, p.MaxRoomSize, p.HallwayLength));
                Begin(manager, settings, seed, p);
                int arenas = generator.GetComponentsInChildren<BossRoomEncounter>().Length;
                Check(manager.GeneratedRoomCount == rooms && arenas == rooms, $"{rooms} rooms, seed {seed}: {manager.GeneratedRoomCount} rooms, {arenas} arenas");
                Check(Wardens(generator).Length == 1, $"{rooms} rooms, seed {seed}: {Wardens(generator).Length} Wardens");
                manager.EndPlayerEpisode("check");
            }
            report.AppendLine($"room count {rooms}: 5 of 5 levels with {rooms} sealed arenas");
        }

        // Boss rooms: Wardens in the last rooms, never the spawn room.
        for (int bosses = 1; bosses <= 4; bosses++)
        {
            HellParameters p = Copy(baseline);
            p.RoomCount = 6;
            p.GridSize = Mathf.Max(p.GridSize, HellGenerator.RequiredGrid(6, p.MaxRoomSize, p.HallwayLength));
            p.BossRoomCount = bosses;
            Begin(manager, settings, 3, p);
            QaEnemy[] wardens = Wardens(generator);
            Room spawn = generator.GetComponentsInChildren<Room>()[0];
            Check(wardens.Length == bosses, $"{bosses} boss rooms: {wardens.Length} Wardens");
            Check(wardens.All(w => w.GetComponentInParent<Room>() != spawn), $"{bosses} boss rooms: a Warden in the spawn room");
            Check(wardens.Select(w => w.GetComponentInParent<Room>()).Distinct().Count() == bosses, $"{bosses} boss rooms: two Wardens share a room");
            manager.EndPlayerEpisode("check");
            report.AppendLine($"boss rooms {bosses} of 6 rooms: {wardens.Length} Wardens, none in the spawn room");
        }

        // Waves: each spawns only once the last is dead; the room stays sealed until the last wave dies.
        {
            HellParameters p = Copy(baseline);
            p.WavesPerRoom = 3;
            p.EnemiesPerWave = 2;
            QaPlayerController player = Begin(manager, settings, 5, p);
            BossRoomEncounter arena = generator.GetComponentsInChildren<BossRoomEncounter>()[1];
            Teleport(player, arena.transform.position);
            Check(arena.TryActivate(player), "wave arena did not start");
            for (int wave = 1; wave <= 3; wave++)
            {
                Check(arena.WavesSpawned == wave && arena.RemainingBosses == 2, $"wave {wave}: spawned {arena.WavesSpawned}, {arena.RemainingBosses} alive");
                Check(arena.Barriers.All(b => b.activeSelf), $"wave {wave}: a barrier opened");
                foreach (QaEnemy enemy in arena.Bosses) if (enemy != null && enemy.Health > 0f) enemy.TakeDamage(1000f);
                EncounterStep.Invoke(arena, null);
            }
            Check(arena.IsCleared && arena.Barriers.All(b => !b.activeSelf), "the arena did not reopen after the last wave");
            Check(arena.Bosses.Count == 6, $"3 waves of 2 spawned {arena.Bosses.Count}");
            manager.EndPlayerEpisode("check");
            report.AppendLine("waves 3 x 2: each wave after the last died, sealed throughout, 6 monsters, reopened");
        }

        // Monster weights, health and windup scales, crates.
        {
            HellParameters p = Copy(baseline);
            p.ImpWeight = 1f;
            p.EnemiesPerWave = 3;
            p.EnemyHealthScale = 2f;
            p.EnemyWindupScale = 0.5f;
            p.CoverCrates = 0;
            QaPlayerController player = Begin(manager, settings, 7, p);
            Check(generator.GetComponentsInChildren<BreakableCover>().Length == 0, "CoverCrates 0 left crates");
            GameObject imp = theme.roomBosses[0];
            float impHealth = imp.GetComponent<QaEnemy>().Health;
            float impWindup = imp.GetComponent<EnemyBrain>().WindupTime;
            int checkedChampions = 0;
            foreach (BossRoomEncounter arena in generator.GetComponentsInChildren<BossRoomEncounter>())
            {
                Teleport(player, arena.transform.position);
                arena.TryActivate(player);
                foreach (QaEnemy enemy in arena.Bosses)
                {
                    if (Wardens(generator).Contains(enemy)) continue;
                    Check(enemy.name == imp.name, $"Imp-only weights spawned {enemy.name}");
                    Check(Mathf.Approximately(enemy.Health, impHealth * 2f), $"health {enemy.Health}, want {impHealth * 2f}");
                    Check(Mathf.Approximately(enemy.GetComponent<EnemyBrain>().WindupTime, impWindup * 0.5f), "windup not halved");
                    checkedChampions++;
                }
            }
            manager.EndPlayerEpisode("check");
            report.AppendLine($"Imp-only mix, health x2, windup x0.5, no crates: {checkedChampions} champions checked");
        }

        // Extreme and typical actions build.
        var random = new System.Random(1);
        for (int trial = 0; trial < 22; trial++)
        {
            float[] action = trial == 0 ? Enumerable.Repeat(-1f, HellPolicyMapping.ActionSize).ToArray()
                : trial == 1 ? Enumerable.Repeat(1f, HellPolicyMapping.ActionSize).ToArray()
                : Enumerable.Range(0, HellPolicyMapping.ActionSize).Select(_ => Mathf.Clamp((float)(Gaussian(random) * 0.5), -1f, 1f)).ToArray();
            PcgGenerationParameters parameters = HellPolicyMapping.Parameters(100 + trial, action, settings);
            Check(manager.StartPlayerEpisode(parameters), $"action {trial} failed to build: {JsonUtility.ToJson(parameters.Hell)}");
            HellParameters h = parameters.Hell;
            Check(manager.GeneratedRoomCount == h.RoomCount, $"action {trial}: {manager.GeneratedRoomCount} rooms, want {h.RoomCount}");
            if (trial < 2)
                report.AppendLine($"action {(trial == 0 ? -1 : 1)}: rooms {h.RoomCount}, waves {h.WavesPerRoom} x {h.EnemiesPerWave}, "
                    + $"weights {h.ImpWeight}/{h.BruteWeight}/{h.CasterWeight}, boss rooms {h.BossRoomCount}, windup x{h.EnemyWindupScale:0.##}, "
                    + $"health x{h.EnemyHealthScale:0.##}, crates {h.CoverCrates}, rooms {h.MinRoomSize}-{h.MaxRoomSize}, grid {h.GridSize}: built");
            manager.EndPlayerEpisode("check");
        }
        report.AppendLine("20 random actions (spread 0.5): all built");
        return report.ToString();
    }

    private static double Gaussian(System.Random random) =>
        Math.Sqrt(-2.0 * Math.Log(1.0 - random.NextDouble())) * Math.Cos(2.0 * Math.PI * random.NextDouble());

    private static QaEnemy[] Wardens(Generator generator) =>
        generator.GetComponentsInChildren<QaEnemy>(true).Where(e => e.name.Contains("Warden")).ToArray();

    private static HellParameters Copy(HellParameters p) => JsonUtility.FromJson<HellParameters>(JsonUtility.ToJson(p));

    private static QaPlayerController Begin(PcgDungeonManager manager, GenerationSettings settings, int seed, HellParameters hell)
    {
        PcgGenerationParameters parameters = PcgPolicyMapping.Parameters(seed, PcgPolicyMapping.MinRooms, settings);
        parameters.Hell = hell;
        Check(manager.StartPlayerEpisode(parameters), $"seed {seed} failed to build: {JsonUtility.ToJson(hell)}");
        manager.ActivePlayer.BeginTest();
        return manager.ActivePlayer;
    }

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        if (body != null) body.enabled = false;
        player.transform.position = new Vector3(position.x, player.transform.position.y, position.z);
        if (body != null) body.enabled = true;
        Physics.SyncTransforms();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
