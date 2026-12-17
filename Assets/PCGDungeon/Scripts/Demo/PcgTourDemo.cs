using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Kcccr.UnityReinforcementLearning;
using UnityEngine;

// The final demo: a tour of Cathedral -> Caves -> Catacombs -> Hell, a few rounds each, with one player profile
// kept across every round. Before each round the viewer picks who plays (keyboard, or the full-game QA agent as a
// fast or a slow player). Each level's trained PCG model reads the shared 20-feature player state
// (CatacombsPlayerState) and picks that level's settings; a level with no model assigned uses its defaults.
// The Caves model is the exception: it was trained on two explicit preferences (navigation challenge and combat
// intensity), not on player history, so CavePreferences derives those two from the same profile.
// Every round is measured as the PCG training trial measures it (PcgRoundTracker), so the models see the same
// kind of history they were trained on.
[DefaultExecutionOrder(-100)]
public sealed class PcgTourDemo : MonoBehaviour
{
    public enum PlayerMode { Keyboard, FastBot, SlowBot }
    private enum Phase { Choosing, Playing, Done }

    [Serializable]
    public sealed class LevelSetup
    {
        public DungeonType type;
        public GenerationSettings settings;
        [Tooltip("The level's trained PCG model. Empty: the settings' defaults.")]
        public RlModelRunner model;
        public string modelName;
    }

    [SerializeField] private PcgDungeonManager manager;
    [SerializeField] private Generator generator;
    [Tooltip("The full-game QA agent's movement model (QAFullGameplay/cathedral_waypoint_mean.onnx).")]
    [SerializeField] private RlModelRunner waypointModel;
    [SerializeField] private LevelSetup[] levels;
    [SerializeField, Min(1)] private int roundsPerLevel = 5;
    [Tooltip("Actions per round before it times out, as in training (7200 is 12 minutes of play).")]
    [SerializeField, Min(100)] private int actionLimit = 7200;

    // Simulated players, as in training (Training/player_state.py profiles).
    public static readonly (float reaction, float speed) FastBot = (0f, 1f), SlowBot = (1f, 0.5f);

    [Serializable]
    public sealed class RoundRecord
    {
        public int index, seed, steps, kills;
        public string level, mode, outcome;
        public float damage, seconds;
        public float[] state, outputs;
        [Tooltip("Caves only: the navigation and combat preferences given to the Caves model.")]
        public float[] preferences;
        public string settings;
        public CatacombsRound measured;
    }

    private readonly CatacombsPlayerState playerState = new CatacombsPlayerState();
    private readonly List<RoundRecord> history = new List<RoundRecord>();
    // The last recorded round's parameters per level, to highlight what the model changed since then.
    private readonly Dictionary<DungeonType, PcgGenerationParameters> lastPlayed = new Dictionary<DungeonType, PcgGenerationParameters>();
    private PcgGenerationParameters previousParameters;
    private GenerationSettings[] runtimeSettings;
    // The level index of every round. Full tour: each level roundsPerLevel times in order. One level: that level
    // setupRounds times.
    private int[] schedule = Array.Empty<int>();
    private int setupLevel = -1;
    private int setupRounds = 5;
    private Phase phase = Phase.Choosing;
    private int roundIndex;
    private PlayerMode mode;
    private QaPlayerController player;
    private QaGameplayAgent agent;
    private PcgRoundTracker tracker;
    private PcgGenerationParameters parameters;
    private float[] state, outputs, preferences;
    private int requiredKeys;
    private double nextAction;
    private float started;
    private float botSpeed = 1f;
    private string message = "Choose who plays the first round.";
    private bool expanded = true;
    private Vector2 scroll;
    private GUIStyle label, header, small;

    public int RoundIndex => roundIndex;
    public int TotalRounds => schedule.Length;
    public bool IsPlaying => phase == Phase.Playing;
    public bool IsDone => phase == Phase.Done;
    public bool IsFullTour => setupLevel < 0;
    public IReadOnlyList<RoundRecord> History => history;
    public string Message => message;
    public LevelSetup CurrentLevel => levels[schedule[Mathf.Min(roundIndex, schedule.Length - 1)]];
    public event Action<RoundRecord> RoundFinished;

    public const int MaxCustomRounds = 20;

    // Chooses what the tour plays: the full tour (level -1), or `rounds` rounds of one level (an index into the
    // levels: 0 Cathedral, 1 Caves, 2 Catacombs, 3 Hell). Only before the first round of a player; Restart first.
    public bool ConfigureTour(int level, int rounds)
    {
        if (phase != Phase.Choosing || history.Count > 0 || level >= levels.Length) return false;
        setupLevel = Mathf.Max(-1, level);
        setupRounds = Mathf.Clamp(rounds, 1, MaxCustomRounds);
        BuildSchedule();
        return true;
    }

    private void BuildSchedule()
    {
        var rounds = new List<int>();
        if (setupLevel < 0)
            for (int level = 0; level < levels.Length; level++)
                for (int i = 0; i < roundsPerLevel; i++) rounds.Add(level);
        else
            for (int i = 0; i < setupRounds; i++) rounds.Add(setupLevel);
        schedule = rounds.ToArray();
    }

    // The round's position within its run of the same level, e.g. (2, 5) for the second of five Caves rounds.
    private (int at, int of) LevelPosition(int round)
    {
        round = Mathf.Clamp(round, 0, schedule.Length - 1);
        int first = round, last = round;
        while (first > 0 && schedule[first - 1] == schedule[round]) first--;
        while (last < schedule.Length - 1 && schedule[last + 1] == schedule[round]) last++;
        return (round - first + 1, last - first + 1);
    }

    private void Awake()
    {
        // Keyboard rounds are stepped from the manager's Update, which never runs while the component is
        // disabled (InitialGenerationScene ships it disabled). Generation and bot rounds work either way.
        manager.enabled = true;
        manager.DemoControl = true;
        BuildSchedule();
        // The demo writes no QA reports: stop the scene's recorder, as the gameplay evaluation does.
        foreach (var launcher in FindObjectsByType<Kcccr.QaFramework.QaRecorderLauncher>(FindObjectsSortMode.None))
            launcher.enabled = false;
        foreach (var adapter in FindObjectsByType<DungeonQaAdapter>(FindObjectsSortMode.None))
            Destroy(adapter);
        if (Camera.main != null && Camera.main.GetComponent<DungeonCamera>() == null)
            Camera.main.gameObject.AddComponent<DungeonCamera>();
        // Copies, so a level's type can be set without touching the shared assets (Cathedral and Catacombs share one).
        runtimeSettings = new GenerationSettings[levels.Length];
        for (int i = 0; i < levels.Length; i++)
        {
            runtimeSettings[i] = Instantiate(levels[i].settings);
            runtimeSettings[i].generation.dungeonType = levels[i].type;
        }
    }

    // Starts the next round of the tour with the chosen player. False when generation failed.
    public bool StartRound(PlayerMode chosen)
    {
        if (phase != Phase.Choosing) return false;
        try
        {
            mode = chosen;
            int level = schedule[roundIndex];
            LevelSetup setup = levels[level];
            GenerationSettings settings = runtimeSettings[level];
            generator.SetGenerationSettings(settings);
            lastPlayed.TryGetValue(setup.type, out previousParameters);
            state = playerState.Observe();
            preferences = setup.type == DungeonType.Caves ? CavePreferences(state) : null;
            outputs = setup.model != null ? setup.model.Predict(preferences ?? state) : Array.Empty<float>();
            foreach (float value in outputs)
                if (!float.IsFinite(value)) throw new InvalidOperationException("The model returned a non-finite action.");
            // The model's decision is kept across retries; only the procedural seed changes.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int seed = UnityEngine.Random.Range(0, int.MaxValue);
                parameters = Decide(setup.type, seed, outputs, settings);
                requiredKeys = RequiredKeys(setup.type, parameters);
                if (!manager.StartPlayerEpisode(parameters)) continue;
                if (generator.ExitGate != null && generator.ExitGate.RequiredKeys != requiredKeys) continue;
                BeginPlay();
                return true;
            }
            message = "The level failed to generate with 5 seeds; choose again to retry. No history was added.";
        }
        catch (Exception e)
        {
            message = "Cannot start the round: " + e.Message;
            Debug.LogException(e);
        }
        return false;
    }

    // The level's parameters for the model's outputs, with the overrides its training used.
    private static PcgGenerationParameters Decide(DungeonType type, int seed, float[] outputs, GenerationSettings settings)
    {
        bool trained = outputs.Length > 0;
        switch (type)
        {
            case DungeonType.Cathedral:
            {
                float[] action = trained ? CathedralPolicyMapping.ExpandTrained(outputs) : new float[CathedralPolicyMapping.ActionSize];
                var p = CathedralPolicyMapping.Parameters(seed, action, settings);
                // Cathedral phase 2 trial: the exit waits for the keys, 2 lever rooms, all three monsters.
                p.Cathedral.ExitKeyGate = true;
                p.Cathedral.PuzzleRoomCount = 2;
                (p.Cathedral.ImpWeight, p.Cathedral.BruteWeight, p.Cathedral.CasterWeight) = (1f, 1f, 1f);
                return p;
            }
            case DungeonType.Catacombs:
            {
                float[] action = trained ? CatacombsPolicyMapping.ExpandTrained(outputs) : new float[CatacombsPolicyMapping.ActionSize];
                var p = CatacombsPolicyMapping.Parameters(seed, action, settings);
                p.Catacombs.PuzzleRoomCount = 2;
                (p.Catacombs.ImpWeight, p.Catacombs.BruteWeight, p.Catacombs.CasterWeight) = (1f, 1f, 1f);
                return p;
            }
            case DungeonType.Hell:
            {
                float[] action = trained ? HellPolicyMapping.ExpandTrained(outputs) : new float[HellPolicyMapping.ActionSize];
                return HellPolicyMapping.Parameters(seed, action, settings);
            }
            default:
            {
                // Caves: the seeded encounter-area roll its training used (PcgPolicyRunner), then the model's decoder.
                UnityEngine.Random.InitState(seed);
                int rooms = UnityEngine.Random.Range(PcgPolicyMapping.MinRooms, PcgPolicyMapping.MaxRooms + 1);
                var p = PcgPolicyMapping.Parameters(seed, rooms, settings);
                if (trained) CavePolicyMapping.Apply(p.Caves, outputs);
                return p;
            }
        }
    }

    // The Caves model's two inputs from the shared profile, each in [-1, 1] (0 = the authored settings).
    // Navigation challenge follows how fast the player moves, less one point per missed clear.
    // Combat intensity follows how rarely they are hit and how much health they keep at the exit.
    // Both are scaled by history, so a new player gets the authored cave.
    // Hand-written, not trained. On the verification tours it gave about +0.8 / +1.0 for the fast bot and -0.7 / -0.6 for the slow one.
    public static float[] CavePreferences(float[] profile)
    {
        float Feature(string name) => profile[Array.IndexOf(CatacombsPlayerState.Features, name)];
        float trust = (Feature("history") + 1f) / 2f;
        float missed = (1f - Feature("clear_rate")) / 2f;
        float navigation = 2f * Feature("move_rate") - 0.5f - 2f * missed;
        float combat = -Feature("hit_rate") + 0.5f * Feature("health_at_exit") - 0.25f;
        return new[] { trust * Mathf.Clamp(navigation, -1f, 1f), trust * Mathf.Clamp(combat, -1f, 1f) };
    }

    // Several levels' parameter blocks can be set at once; the level type says which one is used.
    private static object LevelBlock(DungeonType type, PcgGenerationParameters p) => type switch
    {
        DungeonType.Cathedral => p.Cathedral,
        DungeonType.Catacombs => p.Catacombs,
        DungeonType.Hell => p.Hell,
        DungeonType.Caves => p.Caves,
        _ => null,
    };

    private static int RequiredKeys(DungeonType type, PcgGenerationParameters p) =>
        type == DungeonType.Cathedral ? p.Cathedral.ExitKeyCount : type == DungeonType.Catacombs ? p.Catacombs.ExitKeyCount : 0;

    private void BeginPlay()
    {
        player = manager.ActivePlayer;
        tracker?.Dispose();
        tracker = new PcgRoundTracker(player, generator, manager.GeneratedRoomCount);
        agent?.Dispose();
        agent = null;
        if (mode == PlayerMode.Keyboard)
        {
            manager.ManualControl = true;
            Time.timeScale = 1f;
        }
        else
        {
            manager.ManualControl = false;
            var (reaction, speed) = mode == PlayerMode.FastBot ? FastBot : SlowBot;
            int keys = generator.ExitGate != null ? generator.ExitGate.RequiredKeys : 0;
            int levers = generator.GetComponentsInChildren<RoomPuzzle>().Length;
            DungeonType type = generator.GenerationSettings.generation.dungeonType;
            // As the training trial builds it: survey mode everywhere but the Cathedral.
            agent = new QaGameplayAgent(player, player.GetComponent<ModelSensorPackage>(), waypointModel.Predict,
                parameters.Seed, QaGameplayAgent.CathedralActionDeviation, keys, levers, tracker.Arenas,
                surveyCatacombs: type != DungeonType.Cathedral)
            {
                ReactionSeconds = Mathf.Round(reaction / QaPlayerController.StepDurationSeconds) * QaPlayerController.StepDurationSeconds,
                MoveSpeedScale = speed,
            };
            Time.timeScale = botSpeed;
            nextAction = Time.fixedTimeAsDouble + QaPlayerController.StepDurationSeconds;
        }
        started = Time.time;
        phase = Phase.Playing;
        message = Objective();
    }

    private string Objective()
    {
        DungeonType type = generator.GenerationSettings.generation.dungeonType;
        if (type == DungeonType.Hell) return "Clear every arena, then use the exit (E).";
        if (type == DungeonType.Caves) return "Find the exit across the lava (E to use it).";
        return requiredKeys > 0 ? $"Collect {requiredKeys} keys, solve the levers, clear the arenas, then use the exit (E)."
            : "Reach the exit and use it (E).";
    }

    private void FixedUpdate()
    {
        if (phase != Phase.Playing || player == null) return;
        tracker.Sample();
        if (player.Metrics.Completed) { Finish("exit"); return; }
        if (player.IsDead) { Finish("death"); return; }
        if (player.transform.position.y < -1.5f) { Finish("fell"); return; }
        if (player.Metrics.StepCount >= actionLimit) { Finish("timeout"); return; }
        if (agent != null && Time.fixedTimeAsDouble + 0.001 >= nextAction)
        {
            agent.Step();
            nextAction += QaPlayerController.StepDurationSeconds;
        }
    }

    public void AbandonRound()
    {
        if (phase == Phase.Playing) Finish("abandoned");
    }

    private void Finish(string outcome)
    {
        CatacombsRound measured = tracker.Capture(outcome);
        QaEpisodeMetrics metrics = player.Metrics;
        var record = new RoundRecord
        {
            index = roundIndex + 1,
            level = CurrentLevel.type.ToString(),
            mode = ModeName(mode),
            outcome = outcome,
            seed = parameters.Seed,
            steps = metrics.StepCount,
            kills = metrics.EnemiesKilled,
            damage = metrics.DamageTaken,
            seconds = Time.time - started,
            state = state,
            outputs = outputs,
            preferences = preferences,
            settings = Describe(CurrentLevel.type, parameters, oneLine: true),
            measured = measured,
        };
        StopPlay(outcome);
        // A round with no step says nothing about the player (as in training).
        if (metrics.StepCount > 0)
        {
            playerState.Record(measured);
            history.Add(record);
            lastPlayed[CurrentLevel.type] = parameters;
            roundIndex++;
            message = $"Round {record.index}: {OutcomeText(outcome)}. " +
                      (roundIndex >= TotalRounds ? "The tour is complete." : "Choose who plays the next round.");
        }
        else message = "No steps were played, so the round was not recorded. Choose who plays.";
        phase = roundIndex >= TotalRounds ? Phase.Done : Phase.Choosing;
        RoundFinished?.Invoke(record);
    }

    private void StopPlay(string reason)
    {
        tracker?.Dispose();
        agent?.Dispose();
        agent = null;
        Time.timeScale = 1f;
        manager.ManualControl = false;
        if (player != null)
        {
            if (player.EpisodeActive) manager.EndPlayerEpisode(reason);
            // Freeze the level between rounds, enemies included.
            player.gameObject.SetActive(false);
            foreach (EnemyBrain enemy in FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None)) enemy.enabled = false;
        }
        player = null;
    }

    // Starts the tour again with a new player: no history, back to the tour choice (kept as it was).
    public void RestartTour()
    {
        if (phase == Phase.Playing) StopPlay("reset");
        playerState.Clear();
        history.Clear();
        lastPlayed.Clear();
        roundIndex = 0;
        parameters = previousParameters = null;
        state = outputs = preferences = null;
        phase = Phase.Choosing;
        message = "New player. Choose who plays the first round.";
    }

    public void SetBotSpeed(float speed)
    {
        botSpeed = speed;
        if (phase == Phase.Playing && agent != null) Time.timeScale = speed;
    }

    private void OnDestroy()
    {
        tracker?.Dispose();
        agent?.Dispose();
        Time.timeScale = 1f;
    }

    private static string ModeName(PlayerMode m) => m == PlayerMode.Keyboard ? "Keyboard" : m == PlayerMode.FastBot ? "Fast bot" : "Slow bot";

    private static string OutcomeText(string outcome) => outcome switch
    {
        "exit" => "cleared",
        "death" => "died",
        "fell" => "fell out of the level",
        "timeout" => "ran out of time",
        "abandoned" => "abandoned",
        _ => outcome,
    };

    // The level-specific parameters (or the shared ones for the Caves), field by field.
    public static string Describe(DungeonType type, PcgGenerationParameters p, bool oneLine = false)
    {
        var lines = new List<string>();
        foreach (var (name, value) in Fields(type, p)) lines.Add($"{Nice(name)}: {Format(value)}");
        return string.Join(oneLine ? "; " : "\n", lines);
    }

    // As Describe, one field per line, with every field that differs from `previous` (the level's last round)
    // highlighted and its change in brackets: "Enemy count: 12 (+3)", "Require bridge: yes (was no)".
    public static string DescribeChanges(DungeonType type, PcgGenerationParameters p, PcgGenerationParameters previous,
        out int changed)
    {
        changed = 0;
        var before = new Dictionary<string, object>();
        if (previous != null)
            foreach (var (name, value) in Fields(type, previous)) before[name] = value;
        var lines = new List<string>();
        foreach (var (name, value) in Fields(type, p))
        {
            string line = $"{Nice(name)}: {Format(value)}";
            string change = previous != null && before.TryGetValue(name, out object old) ? Change(old, value) : null;
            if (change != null)
            {
                changed++;
                line = $"<color={ChangedColor}><b>{line}  ({change})</b></color>";
            }
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    private const string ChangedColor = "#FFD54A";

    // The change from `old` to `now` as shown in brackets, or null when they display the same.
    private static string Change(object old, object now)
    {
        if (old is int a && now is int b)
            return a == b ? null : (b - a).ToString("+0;-0", CultureInfo.InvariantCulture);
        if (old is float x && now is float y)
        {
            string delta = (y - x).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
            return delta == "0" ? null : delta;
        }
        string before = Format(old), after = Format(now);
        return before == after ? null : "was " + before;
    }

    // The level-specific parameter block's public fields (or the shared ones when the level has no block).
    private static List<(string name, object value)> Fields(DungeonType type, PcgGenerationParameters p)
    {
        var fields = new List<(string, object)>();
        if (p == null) return fields;
        object level = LevelBlock(type, p);
        if (level != null)
            foreach (FieldInfo field in level.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                fields.Add((field.Name, field.GetValue(level)));
        else
            foreach (FieldInfo field in p.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object value = field.GetValue(p);
                if ((value is int || value is float || value is bool || value is string) && field.Name != "Seed")
                    fields.Add((field.Name, value));
            }
        return fields;
    }

    private static string Format(object value) => value switch
    {
        float f => f.ToString("0.##", CultureInfo.InvariantCulture),
        bool b => b ? "yes" : "no",
        Array a => "[" + string.Join(", ", ToStrings(a)) + "]",
        null => "-",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static IEnumerable<string> ToStrings(Array a)
    {
        foreach (object item in a) yield return Format(item);
    }

    private static string Nice(string name)
    {
        var text = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) text.Append(' ');
            text.Append(i == 0 ? name[i] : char.ToLowerInvariant(name[i]));
        }
        return text.ToString();
    }

    private static readonly Dictionary<DungeonType, string[]> OutputNames = new Dictionary<DungeonType, string[]>
    {
        [DungeonType.Cathedral] = new[] { "grid width", "grid height", "room size", "exit keys", "enemy count", "arena rooms", "arena enemies" },
        [DungeonType.Caves] = new[] { "lava", "crossing", "combat" },
        [DungeonType.Catacombs] = new[] { "grid width", "grid height", "max room size", "exit keys", "enemy count", "arena rooms", "arena enemies" },
        [DungeonType.Hell] = new[] { "rooms to clear", "waves per room", "monsters per wave", "imp weight", "brute weight",
            "caster weight", "boss rooms", "enemy windup", "enemy health", "cover crates", "room size" },
    };

    // ---- UI: one collapsible panel (top left) and a chooser between rounds (centre). ----

    private void OnGUI()
    {
        Matrix4x4 previous = GUI.matrix;
        float scale = Mathf.Max(1f, Screen.height / 1080f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float width = Screen.width / scale, height = Screen.height / scale;
        if (label == null)
        {
            label = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true, richText = true };
            small = new GUIStyle(label) { fontSize = 13 };
            header = new GUIStyle(label) { fontSize = 17, fontStyle = FontStyle.Bold };
        }
        DrawPanel(height);
        if (phase != Phase.Playing) DrawChooser(width, height);
        GUI.matrix = previous;
    }

    private void DrawPanel(float height)
    {
        const float panelWidth = 440f;
        GUILayout.BeginArea(new Rect(12, 12, panelWidth, expanded ? height - 24 : 120), GUI.skin.box);
        GUILayout.BeginHorizontal();
        GUILayout.Label("PCG Dungeon Tour", header);
        if (GUILayout.Button(expanded ? "Hide details" : "Show details", GUILayout.Width(110))) expanded = !expanded;
        if (GUILayout.Button("Restart", GUILayout.Width(70))) RestartTour();
        GUILayout.EndHorizontal();

        int shown = Mathf.Min(roundIndex + (phase == Phase.Playing ? 1 : 0), TotalRounds);
        var (inLevel, ofLevel) = LevelPosition(roundIndex);
        string where = phase == Phase.Done ? "Tour complete" : $"{CurrentLevel.type} round {inLevel}/{ofLevel}";
        GUILayout.Label($"{where}  |  Round {Mathf.Max(shown, 1)}/{TotalRounds}" +
                        (phase == Phase.Playing ? $"  |  {ModeName(mode)}" : ""), label);
        GUILayout.Label(message, small);
        if (phase == Phase.Playing && agent != null)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Bot speed", small, GUILayout.Width(70));
            foreach (float s in new[] { 1f, 2f, 4f, 8f })
                if (GUILayout.Toggle(Mathf.Approximately(botSpeed, s), s + "x", "Button", GUILayout.Width(40))) SetBotSpeed(s);
            GUILayout.EndHorizontal();
        }
        if (phase == Phase.Playing && GUILayout.Button("Abandon round")) AbandonRound();
        if (!expanded)
        {
            GUILayout.EndArea();
            return;
        }

        scroll = GUILayout.BeginScrollView(scroll);
        if (phase == Phase.Playing && player != null)
        {
            Section("This round");
            var m = player.Metrics;
            GUILayout.Label($"Health {player.Health:0.#}/{player.MaxHealth:0}   Damage taken {m.DamageTaken:0.#}   Kills {m.EnemiesKilled}", label);
            string keys = requiredKeys > 0 ? $"Keys {player.Equipment.ExitKeys}/{requiredKeys}   " : "";
            GUILayout.Label($"{keys}Levers {player.PuzzlesSolved}/{tracker.Puzzles}   Arenas {tracker.ArenasCleared}/{tracker.Arenas}", label);
            GUILayout.Label($"Actions {m.StepCount}/{actionLimit}   Time {Time.time - started:0}s   Enemies seen {tracker.EnemiesSeen}", label);
            if (mode == PlayerMode.Keyboard) GUILayout.Label("WASD / arrows move  |  Space attack  |  E interact  |  hold Q block", small);
        }

        Section("Player profile (model input)");
        float[] profile = playerState.Observe();
        GUILayout.Label($"History: {Mathf.Min(playerState.Rounds.Count, playerState.Window)}/{playerState.Window} rounds " +
                        $"(the models read the last {playerState.Window})", small);
        for (int i = 0; i < profile.Length; i++)
            GUILayout.Label($"{CatacombsPlayerState.Features[i].Replace('_', ' ')}: {profile[i]:+0.00;-0.00;0.00}", small);

        if (parameters != null)
        {
            LevelSetup level = CurrentLevel;
            Section($"{generator.GenerationSettings.generation.dungeonType} settings for this round");
            GUILayout.Label(level.model != null ? $"Chosen by {level.modelName} from the profile above" : $"{level.modelName}", small);
            GUILayout.Label($"Seed {parameters.Seed}   Rooms generated {manager.GeneratedRoomCount}", small);
            if (preferences != null)
                GUILayout.Label($"Model input from the profile: navigation challenge {preferences[0]:+0.00;-0.00;0.00}, " +
                                $"combat intensity {preferences[1]:+0.00;-0.00;0.00}", small);
            string settingsText = DescribeChanges(level.type, parameters, previousParameters, out int changed);
            GUILayout.Label(previousParameters == null
                ? $"First {level.type} round for this player: nothing to compare yet."
                : changed == 0
                    ? $"Same settings as the last {level.type} round."
                    : $"<color={ChangedColor}><b>{changed} changed</b></color> since the last {level.type} round (change in brackets).", small);
            GUILayout.Label(settingsText, small);
            if (outputs != null && outputs.Length > 0 && OutputNames.TryGetValue(level.type, out string[] names))
            {
                GUILayout.Label("Model outputs (-1 to 1):", small);
                for (int i = 0; i < outputs.Length && i < names.Length; i++)
                    GUILayout.Label($"  {names[i]}: {outputs[i]:+0.00;-0.00;0.00}", small);
            }
        }

        if (history.Count > 0)
        {
            Section("Rounds played");
            for (int i = history.Count - 1; i >= 0; i--)
            {
                RoundRecord r = history[i];
                GUILayout.Label($"{r.index}. {r.level} - {r.mode} - {OutcomeText(r.outcome)} - damage {r.damage:0.#}, kills {r.kills}, {r.seconds:0}s", small);
            }
        }
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    private void Section(string title)
    {
        GUILayout.Space(8);
        GUILayout.Label($"<b>{title}</b>", label);
    }

    private void DrawChooser(float width, float height)
    {
        // The tour can only be chosen before a player's first round (Restart returns here).
        bool setup = phase == Phase.Choosing && history.Count == 0;
        const float w = 460f;
        float h = setup ? (IsFullTour ? 330f : 400f) : 210f;
        GUILayout.BeginArea(new Rect((width - w) / 2f, (height - h) / 2f, w, h), GUI.skin.box);
        if (phase == Phase.Done)
        {
            GUILayout.Label("Tour complete", header);
            string over = IsFullTour ? $"over {levels.Length} dungeons" : $"of the {levels[setupLevel].type}";
            GUILayout.Label($"{history.Count} rounds {over} with one player profile.", label);
            if (GUILayout.Button("Restart tour (new player)", GUILayout.Height(40))) RestartTour();
        }
        else
        {
            if (setup) DrawTourSetup();
            var (inLevel, ofLevel) = LevelPosition(roundIndex);
            GUILayout.Label($"Round {roundIndex + 1}/{TotalRounds}: {CurrentLevel.type} {inLevel}/{ofLevel}", header);
            GUILayout.Label("Who plays this round?", label);
            if (GUILayout.Button("Keyboard (you)", GUILayout.Height(36))) StartRound(PlayerMode.Keyboard);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Fast bot\n0 s reaction, full speed", GUILayout.Height(48))) StartRound(PlayerMode.FastBot);
            if (GUILayout.Button("Slow bot\n1 s reaction, half speed", GUILayout.Height(48))) StartRound(PlayerMode.SlowBot);
            GUILayout.EndHorizontal();
        }
        GUILayout.EndArea();
    }

    // A setup click is applied in the next Update: changing it inside OnGUI would change the layout between
    // IMGUI's layout and input passes.
    private (int level, int rounds)? pendingSetup;

    private void RequestSetup(int level, int rounds) => pendingSetup = (level, rounds);

    private void Update()
    {
        if (pendingSetup is (int level, int rounds))
        {
            pendingSetup = null;
            ConfigureTour(level, rounds);
        }
    }

    // Full tour, or a number of rounds of one level.
    private void DrawTourSetup()
    {
        GUILayout.Label("Tour", label);
        GUILayout.BeginHorizontal();
        if (GUILayout.Toggle(IsFullTour, $"Full tour\n{levels.Length} levels x {roundsPerLevel} rounds", "Button", GUILayout.Height(40))
            && !IsFullTour)
            RequestSetup(-1, setupRounds);
        if (GUILayout.Toggle(!IsFullTour, "One level\nchoose the level and rounds", "Button", GUILayout.Height(40))
            && IsFullTour)
            RequestSetup(0, setupRounds);
        GUILayout.EndHorizontal();
        if (!IsFullTour)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < levels.Length; i++)
                if (GUILayout.Toggle(setupLevel == i, levels[i].type.ToString(), "Button") && setupLevel != i)
                    RequestSetup(i, setupRounds);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Rounds", label, GUILayout.Width(70));
            if (GUILayout.Button("-", GUILayout.Width(36))) RequestSetup(setupLevel, setupRounds - 1);
            GUILayout.Label($"<b>{setupRounds}</b>", label, GUILayout.Width(36));
            if (GUILayout.Button("+", GUILayout.Width(36))) RequestSetup(setupLevel, setupRounds + 1);
            GUILayout.Label($"(1 to {MaxCustomRounds})", small);
            GUILayout.EndHorizontal();
        }
        GUILayout.Space(8);
    }
}
