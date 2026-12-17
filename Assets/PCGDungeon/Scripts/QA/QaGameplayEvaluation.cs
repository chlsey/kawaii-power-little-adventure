#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kcccr.UnityReinforcementLearning;
using Kcccr.QaFramework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Batch entry point runs actual player episodes in the game's generation scene.
public sealed class QaGameplayEvaluation : MonoBehaviour
{
    private const string Pending = "QaGameplayEvaluation.Pending";
    private const string ScenePath = "Assets/Scenes/InitialGenerationScene.unity";
    private const string SettingsPath = "Assets/PCGDungeon/Settings/";
    private const string ModelPath = "Assets/DemoModels/QAFullGameplay/cathedral_waypoint_mean.onnx";
    private static readonly DungeonType[] AllLevels =
        { DungeonType.Cathedral, DungeonType.Caves, DungeonType.Catacombs, DungeonType.Hell };

    private PcgDungeonManager manager;
    private Generator generator;
    private SerializedObject generatorProperties;
    private RlModelRunner model;
    private QaPolicyRunner gamePolicy;
    private DungeonType[] levels;
    private string output;
    private int seedsPerLevel, firstSeed, actionLimit, caseIndex;
    private bool control;
    private bool caveTraining;
    private PcgPolicyRunner cavePolicy;
    private CaveTrial trial;
    private QaPlayerController player;
    private QaGameplayAgent agent;
    private Episode current;
    private RoomPuzzle[] puzzles;
    private BossRoomEncounter[] arenas;
    private GenerationSettings[] settings;
    private double nextAction;
    private bool finishing;
    private readonly List<string> defeatedEnemies = new List<string>();

    public static void Run()
    {
        string scene = ScenePath;
        if (Argument("-qaCavePolicy", "0") == "1")
            scene = "Assets/Scenes/CavesQaTraining.unity";
        EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartInPlayMode()
    {
        if (!SessionState.GetBool(Pending, false))
            return;
        SessionState.SetBool(Pending, false);
        try
        {
            var runner = new GameObject("QA gameplay evaluation").AddComponent<QaGameplayEvaluation>();
            runner.Initialize();
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }
    }

    private void Initialize()
    {
        manager = FindFirstObjectByType<PcgDungeonManager>();
        generator = FindFirstObjectByType<Generator>();
        manager.RemoteControlActive = true;
        // This benchmark writes its own per-seed evidence and needs no scene recorder.
        foreach (var launcher in FindObjectsByType<QaRecorderLauncher>(FindObjectsSortMode.None))
            launcher.enabled = false;
        foreach (var adapter in FindObjectsByType<DungeonQaAdapter>(FindObjectsSortMode.None))
            DestroyImmediate(adapter);
        generatorProperties = new SerializedObject(generator);
        model = gameObject.AddComponent<RlModelRunner>();
        var modelProperties = new SerializedObject(model);
        var modelAsset = AssetDatabase.LoadMainAssetAtPath(ModelPath);
        if (modelAsset == null)
            throw new InvalidOperationException("Cannot load the retained waypoint ONNX at " + ModelPath);
        modelProperties.FindProperty("modelAsset").objectReferenceValue = modelAsset;
        modelProperties.ApplyModifiedPropertiesWithoutUndo();
        model.Predict(new float[QaWaypointPolicyMapping.ObservationSize]);

        string level = Argument("-qaLevel", "all");
        levels = level == "all" ? AllLevels : new[] { Enum.Parse<DungeonType>(level, true) };
        if (levels.Any(type => !AllLevels.Contains(type)))
            throw new ArgumentException("Choose Cathedral, Caves, Catacombs, Hell or all.");
        seedsPerLevel = int.Parse(Argument("-qaEpisodes", "4"));
        firstSeed = int.Parse(Argument("-qaSeed", "904000"));
        actionLimit = int.Parse(Argument("-qaActionLimit", "7200"));
        control = Argument("-qaAgent", "gameplay") == "control";
        caveTraining = Argument("-caveTraining", "0") == "1";
        bool evaluateCaves = Argument("-qaCavePolicy", "0") == "1";
        if ((caveTraining || evaluateCaves) && (levels.Length != 1 || levels[0] != DungeonType.Caves || control))
            throw new ArgumentException("Cave PCG requires the Caves gameplay agent.");
        if (evaluateCaves)
        {
            cavePolicy = manager.GetComponent<PcgPolicyRunner>();
            if (caveTraining || !cavePolicy.UsesCaveProfile)
                throw new InvalidOperationException("Choose either training actions or the Caves scene policy.");
            cavePolicy.UseTrainedPolicy = true;
        }
        if (!control)
        {
            // Drive the same gameplay policy instance the scene manager creates for play mode.
            gamePolicy = gameObject.AddComponent<QaPolicyRunner>();
            var policyProperties = new SerializedObject(gamePolicy);
            policyProperties.FindProperty("mode").enumValueIndex = (int)QaPolicyMode.WaypointGameplay;
            policyProperties.FindProperty("modelRunner").objectReferenceValue = model;
            policyProperties.ApplyModifiedPropertiesWithoutUndo();
            var managerProperties = new SerializedObject(manager);
            managerProperties.FindProperty("qaPolicyRunner").objectReferenceValue = gamePolicy;
            managerProperties.ApplyModifiedPropertiesWithoutUndo();
        }
        output = Path.GetFullPath(Argument("-qaOutput", "Logs/qa-updated-levels/pilot"));
        Directory.CreateDirectory(output);

        using var hasher = SHA256.Create();
        byte[] modelHash = hasher.ComputeHash(File.ReadAllBytes(ModelPath));
        var config = new EvaluationConfig
        {
            levels = levels.Select(type => type.ToString()).ToArray(),
            firstSeed = firstSeed,
            levelSeedOffset = 1000,
            seedsPerLevel = seedsPerLevel,
            actionLimit = actionLimit,
            agent = control ? "control" : "gameplay",
            cavePolicy = evaluateCaves,
            caveTraining = caveTraining,
            modelSha256 = BitConverter.ToString(modelHash).Replace("-", "").ToLowerInvariant(),
            policyContract = QaWaypointPolicyMapping.Version,
            movementDeviation = QaGameplayAgent.CathedralActionDeviation,
            catacombsKeyCount = 3,
            catacombsPuzzleCount = 2,
            catacombsArenaCount = 1,
            alternatesBasicArenaEnemies = true
        };
        // Keep each run's original settings and every episode, including invalid levels.
        using (var configFile = new StreamWriter(new FileStream(Path.Combine(output, "config.json"), FileMode.CreateNew)))
            configFile.WriteLine(JsonUtility.ToJson(config, true));
        settings = levels.Select(CreateSettings).ToArray();
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Time.timeScale = 100f;
    }

    private static GenerationSettings CreateSettings(DungeonType type)
    {
        string file = type == DungeonType.Caves ? "CavesSettings.asset" :
            type == DungeonType.Hell ? "HellGenerationSettings.asset" : "Settings.asset";
        var settings = Instantiate(AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath + file));
        settings.generation.dungeonType = type;
        return settings;
    }

    private void Update()
    {
        if (finishing || player != null)
            return;
        if (caseIndex >= levels.Length * seedsPerLevel)
        {
            finishing = true;
            Debug.Log("QA GAMEPLAY EVALUATION COMPLETE " + output);
            EditorApplication.Exit(0);
            return;
        }
        try
        {
            // The trainer publishes the next action atomically after scoring the last episode.
            if (caveTraining)
            {
                string path = Path.Combine(output, caseIndex + ".json");
                if (!File.Exists(path)) return;
                trial = JsonUtility.FromJson<CaveTrial>(File.ReadAllText(path));
            }
            BeginCase();
        }
        catch (Exception error)
        {
            // A generation exception is a failed case, with its seed retained in the denominator.
            if (current != null && player == null)
            {
                Debug.LogException(error);
                current.detail = error.Message;
                FinishCase("invalid_layout");
            }
            else FailRun(error);
        }
    }

    private void BeginCase()
    {
        int levelIndex = caseIndex % levels.Length;
        int seedIndex = caseIndex / levels.Length;
        DungeonType type = levels[levelIndex];
        int seed = firstSeed + Array.IndexOf(AllLevels, type) * 1000 + seedIndex;
        if (caveTraining) seed = trial.seed;
        current = caveTraining || cavePolicy != null ? new CaveEpisode() : new Episode();
        current.level = type.ToString();
        current.seed = seed;
        current.objectives_met_step = -1;
        GenerationSettings selected = settings[levelIndex];
        generatorProperties.Update();
        generatorProperties.FindProperty("generationSettings").objectReferenceValue = selected;
        generatorProperties.ApplyModifiedPropertiesWithoutUndo();
        PcgGenerationParameters parameters;
        if (cavePolicy != null)
        {
            // Same nine profiles, in the same order as the paired ONNX holdout.
            cavePolicy.NavigationChallenge = seedIndex / 3 % 3 - 1;
            cavePolicy.CombatIntensity = seedIndex % 3 - 1;
            parameters = cavePolicy.Decide(seed);
        }
        else
        {
            UnityEngine.Random.InitState(seed);
            int rooms = UnityEngine.Random.Range(PcgPolicyMapping.MinRooms, PcgPolicyMapping.MaxRooms + 1);
            parameters = PcgPolicyMapping.Parameters(seed, rooms, selected);
            if (caveTraining) CavePolicyMapping.Apply(parameters.Caves, trial.actions);
        }
        if (current is CaveEpisode caveEpisode) caveEpisode.cave = parameters.Caves;
        if (type == DungeonType.Catacombs)
        {
            var catacombs = CatacombsPolicyMapping.Decode(new float[CatacombsPolicyMapping.ActionSize],
                selected.generation.catacombs);
            catacombs.ExitKeyCount = 3;
            catacombs.PuzzleRoomCount = 2;
            catacombs.ArenaRoomCount = 1;
            catacombs.ImpWeight = catacombs.BruteWeight = catacombs.CasterWeight = 1f;
            catacombs.ArenaBasicEnemies = seed % 2 == 0;
            current.arena_profile = catacombs.ArenaBasicEnemies ? "basic" : "champions";
            parameters.Catacombs = catacombs;
        }

        if (!manager.StartPlayerEpisode(parameters))
        {
            FinishCase("invalid_layout");
            return;
        }
        player = manager.ActivePlayer;
        defeatedEnemies.Clear();
        player.EnemyDefeated += RecordDefeatedEnemy;
        puzzles = generator.GetComponentsInChildren<RoomPuzzle>();
        arenas = generator.GetComponentsInChildren<BossRoomEncounter>();
        current.keys_required = generator.ExitGate != null ? generator.ExitGate.RequiredKeys :
            generator.ExitLocks.Count > 0 ? 1 : 0;
        current.puzzles = puzzles.Length;
        current.arenas = arenas.Length;
        current.rooms = manager.GeneratedRoomCount;
        if (current is CaveEpisode generated)
        {
            generated.enemies = generator.GetComponentsInChildren<QaEnemy>().Length;
            foreach (bool lava in generator.CurrentCaveLayout.Lava)
                if (lava) generated.lava_tiles++;
        }
        current.exit_position = manager.ExitPosition;

        if (type == DungeonType.Catacombs && (current.keys_required != 3 || current.puzzles != 2 || current.arenas != 1))
        {
            current.detail = "The layout did not include all requested keys, puzzles and arenas.";
            FinishCase("invalid_layout");
            return;
        }

        var sensors = player.GetComponent<ModelSensorPackage>();
        agent = gamePolicy != null ? gamePolicy.GameplayAgent :
            new QaGameplayAgent(player, sensors, model.Predict, seed, QaGameplayAgent.CathedralActionDeviation,
                current.keys_required, current.puzzles, current.arenas, false);
        nextAction = Time.fixedTimeAsDouble + QaPlayerController.StepDurationSeconds;
    }

    private void RecordDefeatedEnemy(QaEnemy enemy) => defeatedEnemies.Add(enemy.name);

    private void FixedUpdate()
    {
        if (player == null || Time.fixedTimeAsDouble + 0.001 < nextAction)
            return;
        try
        {
            if (current.objectives_met_step < 0 && player.Equipment.ExitKeys >= current.keys_required &&
                player.PuzzlesSolved >= current.puzzles && player.ArenasCleared >= current.arenas)
                current.objectives_met_step = player.Metrics.StepCount;
            if (player.Metrics.Completed)
                FinishCase("exit");
            else if (player.IsDead)
                FinishCase("death");
            else if (player.transform.position.y < -1.5f)
                FinishCase("fell");
            else if (player.Metrics.StepCount >= actionLimit)
                FinishCase("timeout");
            else
            {
                agent.Step();
                nextAction += QaPlayerController.StepDurationSeconds;
            }
        }
        catch (Exception error)
        {
            FailRun(error);
        }
    }

    private void FailRun(Exception error)
    {
        finishing = true;
        Debug.LogException(error);
        EditorApplication.Exit(1);
    }

    private void FinishCase(string reason)
    {
        current.reason = reason;
        if (player != null)
        {
            current.steps = player.Metrics.StepCount;
            current.keys = player.Equipment.ExitKeys;
            current.kills = player.Metrics.EnemiesKilled;
            current.defeated_enemies = defeatedEnemies.ToArray();
            player.EnemyDefeated -= RecordDefeatedEnemy;
            current.damage_taken = player.Metrics.DamageTaken;
            current.loot_collected = player.Metrics.PowerupsUsed;
            current.puzzles_solved = puzzles.Count(puzzle => puzzle.IsSolved);
            current.arenas_cleared = arenas.Count(arena => arena.IsCleared);
            current.final_position = player.transform.position;
            if (agent != null)
            {
                current.navigation_status = agent.Navigator.Status;
                current.objective = agent.Objective;
                current.policy_actions = agent.PolicyActions;
                current.assisted_actions = agent.AssistedActions;
                current.combat_actions = agent.CombatActions;
                current.recovery_actions = agent.RecoveryActions;
                current.exit_trail_actions = agent.ExitTrailActions;
                agent.Dispose();
            }
            manager.EndPlayerEpisode(reason);
            player = null;
        }
        current.clear = reason == "exit" && current.keys >= current.keys_required &&
            current.puzzles_solved == current.puzzles && current.arenas_cleared == current.arenas;
        string result = JsonUtility.ToJson(current);
        File.AppendAllText(Path.Combine(output, "episodes.jsonl"), result + Environment.NewLine);
        if (caveTraining)
            File.Move(Path.Combine(output, caseIndex + ".json"), Path.Combine(output, caseIndex + ".done"));
        Debug.Log("QA GAMEPLAY CASE " + result);
        current = null;
        agent = null;
        caseIndex++;
    }

    private static string Argument(string name, string fallback)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }

    [Serializable]
    private sealed class EvaluationConfig
    {
        public string[] levels;
        public int firstSeed, levelSeedOffset, seedsPerLevel, actionLimit;
        public string agent, modelSha256, policyContract;
        public Vector2 movementDeviation;
        public int catacombsKeyCount, catacombsPuzzleCount, catacombsArenaCount;
        public bool alternatesBasicArenaEnemies;
        public bool cavePolicy, caveTraining;
    }

    [Serializable]
    private sealed class CaveTrial
    {
        public int seed;
        public float[] actions;
    }

    [Serializable]
    private sealed class CaveEpisode : Episode
    {
        public CaveParameters cave;
        public int enemies, lava_tiles;
    }

    [Serializable]
    private class Episode
    {
        public string level, reason, detail, arena_profile, navigation_status, objective;
        public int seed, steps, rooms, keys_required, keys, puzzles, puzzles_solved, arenas, arenas_cleared, kills;
        public int objectives_met_step;
        public int loot_collected, policy_actions, assisted_actions, combat_actions, recovery_actions, exit_trail_actions;
        public float damage_taken;
        public bool clear;
        public string[] defeated_enemies;
        public Vector3 exit_position, final_position;
    }
}
#endif
