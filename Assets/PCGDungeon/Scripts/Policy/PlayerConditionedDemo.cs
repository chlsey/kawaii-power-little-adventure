using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Human-play session using the contract from Training/player_state.py and pcg-catacombs.yaml.
[DefaultExecutionOrder(-100)]
public sealed class PlayerConditionedDemo : MonoBehaviour
{
    [SerializeField] private PcgDungeonManager dungeonManager;
    [SerializeField] private CatacombsPolicyRunner policyRunner;
    [SerializeField] private bool persistStatistics = true;
    [SerializeField, Min(30)] private float roundSeconds = 720f;

    [Serializable] public class Round
    {
        public int seed, steps, attacks, kills;
        public float moveRate, damage, seconds;
        public bool cleared, died, conditioned;
        public string outcome;
        public float[] state, action;
        public CatacombsRound profile;
    }
    [Serializable] public class Session { public List<Round> rounds = new List<Round>(); }

    private Session session = new Session();
    private bool playing;
    public bool IsPlaying => playing;
    public int RecordedRoundCount => session.rounds.Count;
    public string Status => message;
    public string SavePath => Path.Combine(Application.persistentDataPath, "player-conditioned-demo-phase1-v2.json");
    private float started;
    private string message = "Ready";
    private PcgGenerationParameters parameters;
    private float[] state, action;
    private Vector2 scroll;
    private CatacombsRoundTracker tracker;
    private GUIStyle labelStyle;

    private void Awake()
    {
        dungeonManager.DemoControl = true;
        if (Camera.main != null && Camera.main.GetComponent<DungeonCamera>() == null)
            Camera.main.gameObject.AddComponent<DungeonCamera>();
        try
        {
            if (persistStatistics && File.Exists(SavePath)) session = JsonUtility.FromJson<Session>(File.ReadAllText(SavePath)) ?? new Session();
            if (session.rounds == null) session.rounds = new List<Round>();
        }
        catch (Exception e) { message = "Could not load session: " + e.Message; }
        RestorePolicyHistory();
    }

    private void Start() => StartNextRound();

    private void RestorePolicyHistory()
    {
        policyRunner.Player.Clear();
        foreach (Round r in session.rounds)
            policyRunner.Record(r.profile);
    }

    public void StartNextRound()
    {
        if (playing) return;
        try
        {
            if (dungeonManager.GenerationSettings.generation.dungeonType != DungeonType.Catacombs)
                throw new InvalidOperationException("This policy requires Catacombs settings.");
            parameters = policyRunner.Decide(UnityEngine.Random.Range(0, int.MaxValue));
            state = (float[])policyRunner.LastObservation.Clone();
            action = (float[])policyRunner.LastAction.Clone();
            foreach (float value in action)
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new InvalidOperationException("Model returned a non-finite action.");
            // Keep the same policy decision across retries; only the procedural seed changes.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                parameters.Seed = UnityEngine.Random.Range(0, int.MaxValue);
                if (!dungeonManager.BeginDemoRound(parameters)) continue;
                tracker?.Dispose();
                tracker = new CatacombsRoundTracker(dungeonManager.ActivePlayer, FindFirstObjectByType<Generator>());
                started = Time.time;
                playing = true;
                message = "Find the keys and reach the exit.";
                return;
            }
            message = "Generation failed after five seeds. Retry to generate again; no player history was added.";
        }
        catch (Exception e) { message = "Cannot start round: " + e.Message; Debug.LogException(e); }
    }

    private void Update()
    {
        if (!playing) return;
        QaPlayerController player = dungeonManager.ActivePlayer;
        if (player == null) { playing = false; message = "Player was removed; round discarded."; return; }
        if (!player.EpisodeActive) Finish(player.Metrics.Completed ? "Cleared" : "Died");
        else if (Time.time - started >= roundSeconds) Finish("Timed out");
    }

    private void Finish(string outcome)
    {
        if (!playing) return;
        QaPlayerController player = dungeonManager.ActivePlayer;
        QaEpisodeMetrics metrics = player.Metrics;
        playing = false;
        CatacombsRound profile = tracker.Capture();
        tracker.Dispose();
        tracker = null;
        // Freeze gameplay between rounds, including enemy Update loops.
        player.gameObject.SetActive(false);
        foreach (EnemyBrain enemy in FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None)) enemy.enabled = false;
        if (metrics.StepCount > 0)
        {
            session.rounds.Add(new Round { seed = parameters.Seed, steps = metrics.StepCount,
                attacks = player.EnemyAttacksStarted, kills = metrics.EnemiesKilled,
                moveRate = player.DistanceMoved / metrics.StepCount / 0.4f, damage = metrics.DamageTaken,
                seconds = Time.time - started, cleared = metrics.Completed, died = metrics.PlayerDied,
                conditioned = true, outcome = outcome, state = state, action = action, profile = profile });
            policyRunner.Record(profile);
            message = outcome + " - statistics recorded. Start the next round when ready.";
            Save();
        }
        else message = outcome + " - no steps played; history unchanged.";
    }

    private void Save()
    {
        if (!persistStatistics) return;
        try { Directory.CreateDirectory(Application.persistentDataPath); File.WriteAllText(SavePath, JsonUtility.ToJson(session, true)); }
        catch (Exception e) { message = "Statistics could not be saved: " + e.Message; Debug.LogException(e); }
    }

    private void OnGUI()
    {
        Matrix4x4 previousMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        if (labelStyle == null) labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
        GUILayout.BeginArea(new Rect(12, 12, Mathf.Min(410, Screen.width - 24), Mathf.Max(1, Screen.height - 24)), GUI.skin.box);
        scroll = GUILayout.BeginScrollView(scroll);
        GUILayout.Label("PLAYER-CONDITIONED DUNGEON DEMO", labelStyle);
        GUILayout.Label("Player-conditioned Catacombs | Round " + (session.rounds.Count + (playing ? 1 : 0)), labelStyle);
        GUILayout.Label(message, labelStyle);
        int wins = 0, deaths = 0, kills = 0; float damage = 0, seconds = 0;
        foreach (Round r in session.rounds) { if (r.cleared) wins++; if (r.died) deaths++; kills += r.kills; damage += r.damage; seconds += r.seconds; }
        GUILayout.Label($"Recorded rounds {session.rounds.Count} | Clears {wins} | Deaths {deaths}", labelStyle);
        GUILayout.Label($"Total kills {kills} | Damage {damage:F1} | Time {seconds / 60:F1} min", labelStyle);
        QaPlayerController p = dungeonManager.ActivePlayer;
        if (p != null && playing)
        {
            GUILayout.Label($"Health {p.Health:F1}/{p.MaxHealth:F0} | Kills {p.Metrics.EnemiesKilled}", labelStyle);
            GUILayout.Label($"Keys {p.Equipment.ExitKeys}/{parameters.Catacombs.ExitKeyCount}", labelStyle);
            GUILayout.Label($"Damage {p.Metrics.DamageTaken:F1} | Enemy attacks {p.EnemyAttacksStarted}", labelStyle);
            GUILayout.Label($"Round {Time.time - started:F0}/{roundSeconds:F0} seconds", labelStyle);
            GUILayout.Label("Weapon: " + (p.Equipment.Weapon != null ? p.Equipment.Weapon.DisplayName : "none"), labelStyle);
            GUILayout.Label("Shield: " + (p.Equipment.Shield != null ? p.Equipment.Shield.DisplayName + $" ({p.Equipment.ShieldDurability:F0})" : "none"), labelStyle);
            GUILayout.Label("Powerups: " + string.Join(", ", p.Equipment.DescribeActivePowerups()), labelStyle);
            QaExitZone exit = FindFirstObjectByType<QaExitZone>();
            if (exit != null) GUILayout.Label($"Exit: {Vector3.Distance(p.transform.position, exit.transform.position):F0} m (E to use)", labelStyle);
        }
        float[] next = policyRunner.Player.Observe();
        GUILayout.Label($"History: {Math.Min(4, session.rounds.Count)}/4 rounds", labelStyle);
        GUILayout.Label("Model: Phase 1 (20 inputs / 7 outputs)", labelStyle);
        GUILayout.Label($"Profile: pace {next[0]:F2} | pressure {next[1]:F2} | clear {next[15]:F2}", labelStyle);
        if (parameters != null)
        {
            CatacombsParameters c = parameters.Catacombs;
            GUILayout.Label($"Seed {parameters.Seed} | Rooms {dungeonManager.GeneratedRoomCount}", labelStyle);
            GUILayout.Label($"Grid {c.GridWidth}x{c.GridHeight} | Room max {c.MaxRoomSize}", labelStyle);
            GUILayout.Label($"Required keys {c.ExitKeyCount} | Enemy scale {c.EnemyCountScale:F2}", labelStyle);
            GUILayout.Label($"Arenas {c.ArenaRoomCount} | Enemies per arena {c.ArenaEnemyMin}-{c.ArenaEnemyMax}", labelStyle);
        }
        GUILayout.Label("WASD move | Space attack | E interact | Q block", labelStyle);
        if (!playing)
        {
            if (GUILayout.Button("Start next round")) StartNextRound();
            if (GUILayout.Button("New player - reset saved statistics")) ResetSession();
        }
        else if (GUILayout.Button("Abandon round (records a failed round)")) AbandonRound();
        GUILayout.Label("Saved locally between play sessions.", labelStyle);
        GUILayout.EndScrollView();
        GUILayout.EndArea();
        GUI.matrix = previousMatrix;
    }

    private void OnDestroy() => tracker?.Dispose();

    public void AbandonRound() => Finish("Abandoned");

    public void ResetSession()
    {
        if (playing) return;
        session = new Session();
        policyRunner.Player.Clear();
        message = "New player ready.";
        Save();
    }
}
