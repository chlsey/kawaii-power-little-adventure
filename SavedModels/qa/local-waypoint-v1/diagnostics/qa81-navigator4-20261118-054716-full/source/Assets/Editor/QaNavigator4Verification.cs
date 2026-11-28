using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class QaNavigator4Verification
{
    private static int assertions;

    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        string directory = args[Array.IndexOf(args, "-trainingRunDirectory") + 1];
        try
        {
            VerifyHandoff();
            VerifyBlockedBody();
            VerifyRememberedExit();
            VerifyRayEndpoint();
            VerifyStalledApproach();
            File.WriteAllText(Path.Combine(directory, "verification.json"),
                "{\"status\":\"passed\",\"scenarios\":5,\"assertions\":" + assertions + "}");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "verification-failure.txt"), error.ToString());
            Debug.LogException(error); EditorApplication.Exit(1);
        }
    }

    private static CharacterController Player(out ModelSensorPackage sensors)
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var player = new GameObject("observing player");
        var actor = player.AddComponent<CharacterController>();
        actor.radius = 0.18f; actor.height = 1.2f; actor.center = Vector3.up * 0.6f;
        sensors = player.AddComponent<ModelSensorPackage>(); sensors.TrackSemanticObjects = true;
        return actor;
    }

    private static GameObject Wall(Vector3 center, Vector3 size)
    {
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.position = center; wall.transform.localScale = size;
        wall.AddComponent<ModelSensorTarget>().HitId = QaObjectType.Wall;
        return wall;
    }

    // observe open floor -> issue on first update -> retain during discovery -> arrive -> issue next leg immediately
    private static void VerifyHandoff()
    {
        var actor = Player(out var sensors);
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var nav = new QaNavigator4();
        nav.Advance(sensors, actor, false);
        Require(nav.HasWaypoint && nav.WaypointVersion == 1, "First action has real guidance");
        Vector3 first = nav.Waypoint;
        sensors.Grid.MarkVisited(new Vector3(-15f, 0f, -15f));
        nav.Advance(sensors, actor, true);
        Require(nav.Waypoint == first && nav.WaypointVersion == 1, "Unrelated discovery retains the instruction");
        actor.enabled = false; actor.transform.position = first; actor.enabled = true;
        Physics.SyncTransforms(); sensors.Capture(); nav.Advance(sensors, actor, true);
        Require(nav.HasWaypoint && nav.WaypointVersion == 2 && nav.WaypointArrivals == 1,
            "Arrival publishes the next real leg in the same update");
        Require(sensors.CanUseWaypoint(nav.Waypoint, actor), "Replacement is physically reachable");
    }

    // block the physical origin -> reject every movement instruction -> remove blocker -> resume -> reset
    private static void VerifyBlockedBody()
    {
        var actor = Player(out var sensors);
        var wall = Wall(new Vector3(0f, 0.65f, 0f), new Vector3(0.1f, 2f, 2f));
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var nav = new QaNavigator4();
        nav.Advance(sensors, actor, false);
        Require(!nav.HasWaypoint && nav.Status == "origin_blocked", "Physical overlap has an explicit reason");
        wall.SetActive(false); Physics.SyncTransforms(); sensors.Capture();
        nav.Advance(sensors, actor, true);
        Require(nav.HasWaypoint, "Clear origin resumes guidance");
        sensors.BeginAttempt(); nav.Reset();
        Require(!nav.HasWaypoint && nav.WaypointVersion == 0 && sensors.Memory.Count == 0, "Attempt reset clears guidance");
    }

    // see exit -> move behind partition -> reconstruct observed floor -> follow safe instructions -> reach remembered trigger
    private static void VerifyRememberedExit()
    {
        var actor = Player(out var sensors);
        Wall(new Vector3(0f, 1f, 0f), new Vector3(0.2f, 3f, 5f));
        var exit = new GameObject("visible exit");
        exit.transform.position = new Vector3(2.5f, 0f, 0f);
        var trigger = exit.AddComponent<BoxCollider>(); trigger.size = new Vector3(0.65f, 2f, 0.65f);
        trigger.isTrigger = true; exit.AddComponent<QaExitZone>(); exit.AddComponent<ModelSensorTarget>().HitId = QaObjectType.LevelEnd;
        actor.enabled = false; actor.transform.position = new Vector3(2.5f, 0f, -2f); actor.enabled = true;
        Physics.SyncTransforms(); sensors.BeginAttempt();
        Require(sensors.Memory.ExitVersion > 0, "Semantic perception remembers the exit");
        for (int z = -16; z <= 16; z++)
        for (int x = -16; x <= 16; x++)
            sensors.Grid.MarkVisited(new Vector3(x * 0.25f, 0f, z * 0.25f));
        for (int z = -10; z <= 10; z++)
            sensors.Grid.Trace(new Vector3(-0.4f, 0.5f, z * 0.25f), new Vector3(-0.1f, 0.5f, z * 0.25f), QaObjectType.Wall);
        actor.enabled = false; actor.transform.position = new Vector3(-2.5f, 0f, 0f); actor.enabled = true;
        Physics.SyncTransforms(); sensors.Capture();
        var nav = new QaNavigator4();
        bool routed = false, entered = false;
        for (int i = 0; i < 300 && !entered; i++)
        {
            nav.Advance(sensors, actor, true);
            routed |= nav.HasWaypoint && nav.GoalIsExit;
            if (nav.HasWaypoint)
            {
                Vector3 delta = nav.Waypoint - actor.transform.position;
                actor.Move(Vector3.ClampMagnitude(delta, 0.15f));
            }
            Physics.SyncTransforms(); sensors.Capture();
            entered = (trigger.ClosestPoint(actor.bounds.center) - actor.bounds.center).magnitude < 0.18f;
        }
        Require(routed && entered, "Remembered exit reached around a partition");
        Require(nav.RouteSearches > 0, "Indirect exit used map search");
        Require(nav.MaxQueries <= 64 && nav.MaxExpansions <= 256, "Planning stays within work budgets");
    }

    private static void Require(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    // hold a clear approach -> trigger a reachable different heading -> arrive -> normal exploration resumes
    private static void VerifyStalledApproach()
    {
        var actor = Player(out var sensors);
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var nav = new QaNavigator4();
        nav.Advance(sensors, actor, false);
        Vector3 first = (nav.Waypoint - actor.transform.position).normalized;
        for (int i = 0; i < 20; i++) nav.Advance(sensors, actor, true);
        Vector3 second = (nav.Waypoint - actor.transform.position).normalized;
        Require(nav.HasWaypoint && nav.Status == "recovering" && nav.WaypointVersion == 2, "Stall produces one recovery instruction");
        Require(Vector3.Dot(first, second) <= 0.8f && sensors.CanUseWaypoint(nav.Waypoint, actor), "Recovery changes heading using observed clearance");
        nav.Advance(sensors, actor, false);
        Require(nav.WaypointVersion == 2, "Recovery is retained while repositioning");
        actor.enabled = false; actor.transform.position = nav.Waypoint; actor.enabled = true;
        Physics.SyncTransforms(); sensors.Capture(); nav.Advance(sensors, actor, true);
        Require(nav.HasWaypoint && nav.Status == "exploring" && nav.WaypointVersion == 3,
            "Arriving at recovery restores ordinary guidance");
    }

    // replay seed 530046 ray in both directions -> reach recorded endpoint -> no cells beyond the segment
    private static void VerifyRayEndpoint()
    {
        Vector3 from = new Vector3(-45.4852867f, 0.679999948f, -56.48528f);
        Vector3 to = new Vector3(-37.0000038f, 0.679999948f, -48f);
        foreach (float sign in new[] { 1f, -1f })
        {
            Vector2Int start = ModelSensorGrid.WorldToCell(sign * from), end = ModelSensorGrid.WorldToCell(sign * to);
            var grid = new ModelSensorGrid(start);
            grid.Trace(sign * from, sign * to, QaObjectType.None);
            Require(grid.ReadCell(end).Observed, "Boundary ray reaches its endpoint");
            Vector2Int min = Vector2Int.Min(start, end), max = Vector2Int.Max(start, end);
            bool inside = grid.Discoveries.TrueForAll(c => c.x >= min.x && c.x <= max.x && c.y >= min.y && c.y <= max.y);
            Require(inside, "Rounding cannot step beyond either final coordinate");
        }
    }
}
