using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Kcccr.UnityReinforcementLearning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

// Frozen-policy corner evaluation; geometry is measurement data, never a navigator input.
[InitializeOnLoad]
public static class QaCornerNavigationSession
{
    private const string Key = "qa-corner-navigation";
    private static string directory;
    static QaCornerNavigationSession()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            directory = SessionState.GetString(Key, "");
            if (directory.Length == 0 || state != PlayModeStateChange.EnteredPlayMode) return;
            Application.logMessageReceived += CaptureError;
            var source = Object.FindFirstObjectByType<QaSingleRoomRlEnvironment>();
            source.StartCoroutine(RunSession(source));
        };
    }
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        directory = args[Array.IndexOf(args, "-trainingRunDirectory") + 1];
        SessionState.SetString(Key, directory);
        EditorSceneManager.OpenScene("Assets/Scenes/QaWaypoint40Training.unity");
        EditorApplication.EnterPlaymode();
    }
    private static IEnumerator RunSession(QaSingleRoomRlEnvironment source)
    {
        EditorApplication.LockReloadAssemblies();
        Application.runInBackground = true; Time.timeScale = 100f;
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
        yield return null;
        var host = source.GetComponent<RlTrainingHost>(); host.StopTraining();
        source.ResetEpisode(270000);
        var environment = source.gameObject.AddComponent<QaCornerNavigationEnvironment>();
        environment.Configure(source, directory); source.enabled = false;
        var settings = new SerializedObject(host);
        settings.FindProperty("environment").objectReferenceValue = environment;
        settings.FindProperty("port").intValue = 7784;
        settings.ApplyModifiedPropertiesWithoutUndo();
        if (!host.StartTraining()) throw new InvalidOperationException("Corner bridge startup failed");
        File.WriteAllText(Path.Combine(directory, "unity-ready.txt"), "7784");
        while (!File.Exists(Path.Combine(directory, "session-finished.txt"))) yield return null;
        host.StopTraining(); SessionState.SetString(Key, "");
        EditorApplication.UnlockReloadAssemblies();
        File.WriteAllText(Path.Combine(directory, "unity-finished.txt"), "Corner evaluation complete\n");
        EditorApplication.Exit(0);
    }
    private static void CaptureError(string message, string stack, LogType type)
    {
        if ((type == LogType.Error || type == LogType.Exception) && !stack.Contains("UnityEditor.Search.SearchDatabase"))
        {
            File.AppendAllText(Path.Combine(directory, "unity-failure.txt"), message + "\n" + stack);
            SessionState.SetString(Key, ""); EditorApplication.Exit(1);
        }
    }
}

public sealed class QaCornerNavigationEnvironment : RlEnvironmentBehaviour
{
    private QaPlayerController player;
    private CharacterController actor;
    private ModelSensorPackage sensors;
    private IQaMeasuredNavigator navigation;
    private bool navigator4;
    private GameObject geometry;
    private string directory, family;
    private StreamWriter actions, events;
    private int seed, index, orientation, noGuide, lowMotion, guidedLowMotion, nextCorner;
    private float width, floorY, actionEnd, pathLength;
    private bool recorded;
    private bool layoutReference;
    private int referenceNode;
    private string roomSuite;
    private int firstFixtureSeed = 540000;
    private int actionLimit = 600, firstExitStep = -1;
    private Vector3 previous, exitPosition;
    private Vector3[] nodes;
    private ActionRow action;
    public override int ObservationSize => 134;
    public override int ActionSize => 2;

    public void Configure(QaSingleRoomRlEnvironment source, string output)
    {
        directory = output; player = source.Player;
        string session = Path.Combine(directory, "session.json");
        if (File.Exists(session))
        {
            Settings options = JsonUtility.FromJson<Settings>(File.ReadAllText(session));
            layoutReference = options.layout_reference; roomSuite = options.suite;
            navigator4 = options.navigator4;
            // The index selects the fixture mix. The full episode seed randomizes its geometry.
            if (options.first_seed > 0) firstFixtureSeed = options.first_seed;
            else if (roomSuite == "large_open") firstFixtureSeed = 550000;
            else if (roomSuite == "medium_wide") firstFixtureSeed = 551000;
            if (options.max_actions > 0) actionLimit = options.max_actions;
        }
        actor = player.GetComponent<CharacterController>(); sensors = source.Sensors;
        // Match PcgDungeonManager's evaluated dungeon player rather than the larger drill actor.
        actor.enabled = false; player.transform.localScale = new Vector3(0.6f, 1f, 0.6f);
        actor.radius = 0.3f; actor.height = 1.6f; actor.center = Vector3.up * 0.8f;
        actor.skinWidth = 0.08f; actor.minMoveDistance = 0f; actor.enabled = true;
        var settings = new SerializedObject(source);
        var floor = (BoxCollider)settings.FindProperty("roomFloor").objectReferenceValue;
        floorY = floor.bounds.max.y;
        ((Transform)settings.FindProperty("exit").objectReferenceValue).gameObject.SetActive(false);
        if (!string.IsNullOrEmpty(roomSuite))
        {
            // Remove the drill scene's old 40-unit perimeter; the new fixtures own their boundaries.
            foreach (Collider collider in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
                if (collider != floor && !collider.transform.IsChildOf(player.transform)) collider.enabled = false;
            Vector3 scale = floor.transform.localScale;
            floor.transform.localScale = new Vector3(scale.x * 120f / floor.bounds.size.x, scale.y,
                scale.z * 120f / floor.bounds.size.z);
        }
        actions = new StreamWriter(Path.Combine(directory, "actions.jsonl"));
        events = new StreamWriter(Path.Combine(directory, "navigation-events.jsonl"));
    }

    // seeded closed corner corridor -> fresh observed memory -> hidden exit -> real movement and trigger completion
    public override void ResetEpisode(int episodeSeed)
    {
        sensors.EndAttempt();
        if (geometry != null) { geometry.SetActive(false); Object.Destroy(geometry); }
        if (!string.IsNullOrEmpty(roomSuite)) { ResetRoomEpisode(episodeSeed); return; }
        seed = episodeSeed; index = seed - firstFixtureSeed;
        if (index < 0 || index >= 100) throw new ArgumentOutOfRangeException(nameof(episodeSeed));
        int group = index / 25, local = index % 25;
        family = new[] { "L_turn", "S_bend", "U_turn", "wall_adjacent_L" }[group];
        width = new[] { 0.75f, 1f, 1.25f, 1.5f, 2f }[local % 5];
        orientation = index % 4;
        var random = new System.Random(seed);
        float a = random.Next(4, 9), b = random.Next(4, 9), c = random.Next(4, 9);
        var points = new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, a), new Vector3(b, 0f, a) };
        if (group == 1) points.Add(new Vector3(b, 0f, a + c));
        if (group == 2) points.Add(new Vector3(b, 0f, a - c));
        Vector3 minimum = points[0], maximum = points[0];
        foreach (Vector3 p in points) { minimum = Vector3.Min(minimum, p); maximum = Vector3.Max(maximum, p); }
        float offset = Mathf.RoundToInt(width / 0.25f) % 2 == 1 ? 0.125f : 0f;
        Vector3 shift = -(minimum + maximum) * 0.5f + new Vector3(offset, 0f, offset);
        for (int i = 0; i < points.Count; i++) points[i] += shift;
        geometry = new GameObject("corner fixture " + seed);
        var cells = new HashSet<Vector2Int>();
        for (int z = -72; z <= 72; z++)
        for (int x = -72; x <= 72; x++)
        {
            Vector3 p = new Vector3((x + 0.5f) * 0.25f, 0f, (z + 0.5f) * 0.25f);
            for (int i = 1; i < points.Count; i++)
            {
                Vector3 lo = Vector3.Min(points[i - 1], points[i]) - Vector3.one * (width * 0.5f);
                Vector3 hi = Vector3.Max(points[i - 1], points[i]) + Vector3.one * (width * 0.5f);
                if (p.x >= lo.x && p.x <= hi.x && p.z >= lo.z && p.z <= hi.z)
                { cells.Add(new Vector2Int(x, z)); break; }
            }
        }
        var directions = new[] { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };
        foreach (Vector2Int cell in cells)
        foreach (Vector2Int d in directions)
        {
            if (cells.Contains(cell + d)) continue;
            Vector3 center = new Vector3((cell.x + 0.5f) * 0.25f + d.x * 0.125f,
                floorY + 1.5f, (cell.y + 0.5f) * 0.25f + d.y * 0.125f);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.SetParent(geometry.transform, false); wall.transform.localPosition = center;
            if (d.x != 0) wall.transform.localScale = new Vector3(0.1f, 3f, 0.35f);
            else wall.transform.localScale = new Vector3(0.35f, 3f, 0.1f);
            wall.AddComponent<ModelSensorTarget>().HitId = QaObjectType.Wall;
        }
        var exit = new GameObject("corner exit"); exit.transform.SetParent(geometry.transform, false);
        exit.transform.localPosition = points[points.Count - 1] + Vector3.up * floorY;
        var trigger = exit.AddComponent<BoxCollider>(); trigger.size = new Vector3(0.5f, 3f, 0.5f);
        trigger.center = Vector3.up * 1.5f; trigger.isTrigger = true;
        exit.AddComponent<QaExitZone>(); exit.AddComponent<ModelSensorTarget>().HitId = QaObjectType.LevelEnd;
        Quaternion rotation = Quaternion.Euler(0f, orientation * 90f, 0f); geometry.transform.rotation = rotation;
        nodes = points.ConvertAll(p => rotation * p + Vector3.up * (floorY + 0.01f)).ToArray();
        Vector3 spawn = points[0] + Vector3.forward * 0.5f;
        if (group == 3) spawn.x -= width * 0.5f - 0.05f - new QaNavigationCapsule(actor).Radius - 0.08f;
        spawn = rotation * spawn + Vector3.up * (floorY + 0.01f);
        actor.enabled = false; player.transform.SetPositionAndRotation(spawn, Quaternion.identity); actor.enabled = true;
        player.BeginTest(); Physics.SyncTransforms();
        var body = new QaNavigationCapsule(actor);
        foreach (Collider hit in Physics.OverlapCapsule(body.Bottom, body.Top, body.Radius))
            if (hit.GetComponentInParent<ModelSensorTarget>()?.HitId == QaObjectType.Wall)
                throw new InvalidOperationException("Fixture starts in a wall: " + seed);
        sensors.TrackSemanticObjects = true; sensors.BeginAttempt();
        if (sensors.ExitVisible || sensors.Memory.ExitVersion != 0)
            throw new InvalidOperationException("Corner fixture must begin with hidden exit: " + seed);
        BeginNavigation();
        previous = player.transform.position; exitPosition = exit.transform.position;
        noGuide = lowMotion = guidedLowMotion = 0; nextCorner = 1; pathLength = 0f; recorded = false;
        referenceNode = 1;
        firstExitStep = -1;
        Append("layouts.jsonl", new Layout { seed = seed, family = family, width = width, orientation = orientation,
            nodes = nodes, spawn = spawn, exit = exitPosition, wall_count = geometry.transform.childCount - 1,
            initial_exit_visible = sensors.ExitVisible, world_radius = body.Radius, actor_skin_width = actor.skinWidth });
    }

    // seeded room fixture -> fresh sensor memory -> hidden exit -> frozen observed navigation
    private void ResetRoomEpisode(int episodeSeed)
    {
        seed = episodeSeed; family = roomSuite;
        index = seed - firstFixtureSeed;
        if (index < 0 || index >= 100) throw new ArgumentOutOfRangeException(nameof(episodeSeed));
        orientation = index % 4; var random = new System.Random(seed);
        geometry = new GameObject(roomSuite + " fixture " + seed);
        Vector3 spawn, destination;
        if (roomSuite == "large_open")
        {
            width = 100f;
            WallBox(new Vector3(-50f, 0f, 0f), 0.2f, 100.2f);
            WallBox(new Vector3(50f, 0f, 0f), 0.2f, 100.2f);
            WallBox(new Vector3(0f, 0f, -50f), 100.2f, 0.2f);
            WallBox(new Vector3(0f, 0f, 50f), 100.2f, 0.2f);
            do
            {
                spawn = new Vector3(Sample(random, -47f, 47f), 0f, Sample(random, -47f, 47f));
                destination = new Vector3(Sample(random, -47f, 47f), 0f, Sample(random, -47f, 47f));
            } while ((destination - spawn).magnitude < 60f);
            nodes = new[] { spawn, destination };
        }
        else if (roomSuite == "medium_wide" || roomSuite == "medium_tight")
        {
            width = 6f;
            float corridorWallZ = 3f;
            if (roomSuite == "medium_tight")
            {
                // Balance all four rotations at each clear width. The wall is 0.2 units thick.
                width = new[] { 0.75f, 1f, 1.25f, 1.5f, 2f }[(index / 4) % 5];
                corridorWallZ = (width + 0.2f) * 0.5f;
            }
            float endWallZ = (12f + corridorWallZ) * 0.5f;
            float endWallLength = 12.2f - corridorWallZ;
            foreach (float side in new[] { -1f, 1f })
            {
                WallBox(new Vector3(side * 30f, 0f, 0f), 0.2f, 24.2f);
                WallBox(new Vector3(side * 18f, 0f, -12f), 24.2f, 0.2f);
                WallBox(new Vector3(side * 18f, 0f, 12f), 24.2f, 0.2f);
                WallBox(new Vector3(side * 6f, 0f, -endWallZ), 0.2f, endWallLength);
                WallBox(new Vector3(side * 6f, 0f, endWallZ), 0.2f, endWallLength);
            }
            WallBox(new Vector3(0f, 0f, -corridorWallZ), 12.2f, 0.2f);
            WallBox(new Vector3(0f, 0f, corridorWallZ), 12.2f, 0.2f);
            spawn = new Vector3(Sample(random, -28.5f, -7.5f), 0f, Sample(random, -10.5f, 10.5f));
            destination = new Vector3(Sample(random, 7.5f, 28.5f), 0f, Sample(random, -10.5f, 10.5f));
            nodes = new[] { spawn, new Vector3(-8f, 0f, 0f), new Vector3(8f, 0f, 0f), destination };
        }
        else throw new InvalidOperationException("Unknown room suite: " + roomSuite);
        var exit = new GameObject("room exit"); exit.transform.SetParent(geometry.transform, false);
        exit.transform.localPosition = destination + Vector3.up * floorY;
        var trigger = exit.AddComponent<BoxCollider>(); trigger.size = new Vector3(0.5f, 3f, 0.5f);
        trigger.center = Vector3.up * 1.5f; trigger.isTrigger = true;
        exit.AddComponent<QaExitZone>(); exit.AddComponent<ModelSensorTarget>().HitId = QaObjectType.LevelEnd;
        Quaternion rotation = Quaternion.Euler(0f, orientation * 90f, 0f); geometry.transform.rotation = rotation;
        for (int i = 0; i < nodes.Length; i++) nodes[i] = rotation * nodes[i] + Vector3.up * (floorY + 0.01f);
        spawn = rotation * spawn + Vector3.up * (floorY + 0.01f);
        actor.enabled = false; player.transform.SetPositionAndRotation(spawn, Quaternion.identity); actor.enabled = true;
        player.BeginTest(); Physics.SyncTransforms();
        var body = new QaNavigationCapsule(actor);
        foreach (Collider hit in Physics.OverlapCapsule(body.Bottom, body.Top, body.Radius))
            if (hit.GetComponentInParent<ModelSensorTarget>()?.HitId == QaObjectType.Wall)
                throw new InvalidOperationException("Room fixture starts in a wall: " + seed);
        sensors.TrackSemanticObjects = true; sensors.BeginAttempt();
        if (sensors.ExitVisible || sensors.Memory.ExitVersion != 0)
            throw new InvalidOperationException("Room fixture must begin with hidden exit: " + seed);
        BeginNavigation();
        previous = player.transform.position; exitPosition = exit.transform.position;
        noGuide = lowMotion = guidedLowMotion = 0; nextCorner = referenceNode = 1;
        firstExitStep = -1; pathLength = 0f; recorded = false;
        Append("layouts.jsonl", new Layout { seed = seed, family = family, width = width, orientation = orientation,
            nodes = nodes, spawn = spawn, exit = exitPosition, wall_count = geometry.transform.childCount - 1,
            initial_exit_visible = sensors.ExitVisible, world_radius = body.Radius, actor_skin_width = actor.skinWidth,
            room_size = roomSuite == "large_open" ? 100f : 24f, room_count = roomSuite == "large_open" ? 1 : 2,
            corridor_length = roomSuite == "large_open" ? 0f : 12f });
    }
    private static float Sample(System.Random random, float lo, float hi) => lo + (float)random.NextDouble() * (hi - lo);
    private void BeginNavigation()
    {
        if (navigator4) navigation = new QaNavigator4();
        else navigation = new QaNavigator3();
        navigation.DiagnosticEvent += RecordEvent;
        navigation.Advance(sensors, actor, false);
    }
    private void WallBox(Vector3 center, float sizeX, float sizeZ)
    {
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.SetParent(geometry.transform, false);
        wall.transform.localPosition = center + Vector3.up * (floorY + 1.5f);
        wall.transform.localScale = new Vector3(sizeX, 3f, sizeZ);
        wall.AddComponent<ModelSensorTarget>().HitId = QaObjectType.Wall;
    }

    public override float[] CollectObservation()
    {
        sensors.Capture();
        // Test-only geometry control has its own explicit mode; no navigator receives fixture nodes.
        if (layoutReference)
            return QaWaypointPolicyMapping.Observe(player.Observe(), sensors, true, nodes[referenceNode], player.transform.position);
        return QaWaypointPolicyMapping.Observe(player.Observe(), sensors, navigation, player.transform.position);
    }
    public override void ApplyAction(float[] values)
    {
        if (!layoutReference && !navigation.HasWaypoint) values = new float[2];
        action = new ActionRow { seed = seed, step = player.Metrics.StepCount + 1, position = player.transform.position,
            waypoint = navigation.Waypoint, has_waypoint = navigation.HasWaypoint, waypoint_version = navigation.WaypointVersion,
            status = navigation.Status, move_x = values[0], move_z = values[1] };
        if (navigation is QaNavigator4 current)
        {
            action.search_phase = current.SearchPhase; action.queries = current.LastQueries;
            action.expansions = current.LastExpansions; action.candidate_cursor = current.CandidateCursor;
        }
        if (!navigation.HasWaypoint) noGuide++;
        player.ApplyAction(QaLocalMovementPolicyMapping.Decode(values));
        actionEnd = Time.fixedTime + QaPlayerController.StepDurationSeconds;
    }
    public override bool IsActionRunning() => Time.fixedTime < actionEnd;
    public override float CalculateReward(out bool isDone)
    {
        sensors.Capture(); Vector3 position = player.transform.position;
        if (firstExitStep < 0 && (sensors.Memory.ExitVersion > 0 || sensors.Grid.ExitDiscoveryVersion > 0))
            firstExitStep = player.Metrics.StepCount;
        float moved = QaNavigationCoordinator.Distance(position, previous); pathLength += moved;
        if (moved < 0.02f) { lowMotion++; if (action.has_waypoint) guidedLowMotion++; }
        previous = position; action.after = position; actions.WriteLine(JsonUtility.ToJson(action));
        if (layoutReference && referenceNode < nodes.Length - 1 && QaNavigationCoordinator.Distance(position, nodes[referenceNode]) <= 0.03f)
            referenceNode++;
        if (nextCorner < nodes.Length - 1)
        {
            Vector3 outgoing = nodes[nextCorner + 1] - nodes[nextCorner]; outgoing.y = 0f;
            Vector3 relative = position - nodes[nextCorner]; relative.y = 0f;
            float projection = Vector3.Dot(relative, outgoing.normalized);
            float lateral = (relative - outgoing.normalized * projection).magnitude;
            if (projection > Mathf.Max(0.5f, width * 0.5f) && projection < outgoing.magnitude + 0.5f && lateral < width * 0.5f + 0.1f)
                nextCorner++;
        }
        isDone = player.Metrics.Completed || player.Metrics.PlayerDied || player.Metrics.StepCount >= actionLimit;
        if (!isDone) navigation.Advance(sensors, actor, true);
        if (isDone && !recorded)
        {
            Append("episodes.jsonl", new Episode { seed = seed, family = family, width = width, orientation = orientation,
                completed = player.Metrics.Completed, steps = player.Metrics.StepCount, elapsed_seconds = player.Metrics.ElapsedSeconds,
                path_length = pathLength, exit_discovered = sensors.Memory.ExitVersion > 0 || sensors.Grid.ExitDiscoveryVersion > 0,
                corners_passed = nextCorner - 1, total_corners = nodes.Length - 2, no_waypoint_actions = noGuide,
                low_movement_actions = lowMotion, guided_low_movement_actions = guidedLowMotion, stuck_events = player.Metrics.StuckEvents,
                assignments = navigation.WaypointVersion, arrivals = navigation.WaypointArrivals, interrupted = navigation.InterruptedWaypoints,
                recovery_attempts = navigation.RecoveryAttempts, replans = navigation.Replans, final_status = navigation.Status,
                first_exit_step = firstExitStep,
                position = position, final_exit_distance = QaNavigationCoordinator.Distance(position, exitPosition),
                planning_samples = new List<double>(navigation.Timings).ToArray(), max_queries = navigation.MaxQueries,
                max_expansions = navigation.MaxExpansions });
            if (!player.Metrics.Completed && !layoutReference) CaptureTerminalMap();
            actions.Flush(); events.Flush(); recorded = true; sensors.EndAttempt();
        }
        return 0f;
    }
    private void RecordEvent(string reason) => events.WriteLine(JsonUtility.ToJson(new NavigationEvent {
        seed = seed, step = player.Metrics.StepCount, reason = reason, version = navigation.WaypointVersion,
        waypoint = navigation.Waypoint, position = player.transform.position, status = navigation.Status }));
    private void Append(string name, object value) => File.AppendAllText(Path.Combine(directory, name), JsonUtility.ToJson(value) + "\n");
    private void OnDestroy() { actions?.Dispose(); events?.Dispose(); }
    private void CaptureTerminalMap()
    {
        var cells = new List<MapCell>();
        var unique = new HashSet<Vector2Int>(sensors.Grid.Discoveries);
        foreach (Vector2Int cell in unique)
        {
            ModelMapCell value = sensors.Grid.ReadCell(cell);
            cells.Add(new MapCell { x = cell.x, z = cell.y, wall = value.Wall, exit = value.Exit });
        }
        File.WriteAllText(Path.Combine(directory, "terminal-map-" + seed + ".json"), JsonUtility.ToJson(new Map {
            seed = seed, position = player.transform.position, status = navigation.Status,
            excluded = navigation.ExcludedFrontiers, cells = cells.ToArray() }));
    }
    [Serializable] private class Settings { public bool layout_reference, navigator4; public string suite; public int max_actions, first_seed; }
    [Serializable] private class MapCell { public int x, z; public bool wall, exit; }
    [Serializable] private class Map { public int seed; public Vector3 position; public string status; public Vector3[] excluded; public MapCell[] cells; }
    [Serializable] private class Layout { public int seed, orientation, wall_count, room_count; public string family; public float width, world_radius, actor_skin_width, room_size, corridor_length; public Vector3[] nodes; public Vector3 spawn, exit; public bool initial_exit_visible; }
    [Serializable] private class ActionRow { public int seed, step, waypoint_version, queries, expansions, candidate_cursor; public Vector3 position, after, waypoint; public bool has_waypoint; public string status, search_phase; public float move_x, move_z; }
    [Serializable] private class NavigationEvent { public int seed, step, version; public string reason, status; public Vector3 position, waypoint; }
    [Serializable] private class Episode
    {
        public int seed, orientation, steps, corners_passed, total_corners, no_waypoint_actions, low_movement_actions, guided_low_movement_actions;
        public int stuck_events, assignments, arrivals, interrupted, recovery_attempts, replans, max_queries, max_expansions;
        public int first_exit_step;
        public bool completed, exit_discovered; public string family, final_status;
        public float width, elapsed_seconds, path_length, final_exit_distance; public Vector3 position; public double[] planning_samples;
    }
}
