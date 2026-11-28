using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public static class QaNavigator3Verification
{
    private static int assertions;
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        string directory = args[Array.IndexOf(args, "-trainingRunDirectory") + 1];
        try
        {
            VerifyMemoryAndRetention();
            VerifyBoundaryStart();
            VerifyBlockedAndReset();
            File.WriteAllText(Path.Combine(directory, "verification.json"),
                "{\"status\":\"passed\",\"scenarios\":3,\"assertions\":" + assertions + "}");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "verification-failure.txt"), error.ToString());
            Debug.LogException(error); EditorApplication.Exit(1);
        }
    }

    // visible key and exit -> plan -> unrelated discovery -> occlude key -> check retained memory and instruction
    private static void VerifyMemoryAndRetention()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var player = new GameObject("player");
        var actor = player.AddComponent<CharacterController>();
        actor.radius = 0.18f; actor.height = 1.08f; actor.center = Vector3.up * 0.54f;
        var sensors = player.AddComponent<ModelSensorPackage>(); sensors.TrackSemanticObjects = true;
        var exit = new GameObject("exit"); exit.transform.position = new Vector3(4f, 0.5f, 0f);
        exit.AddComponent<BoxCollider>().isTrigger = true;
        exit.AddComponent<QaExitZone>();
        exit.AddComponent<ModelSensorTarget>().HitId = QaObjectType.LevelEnd;
        var key = GameObject.CreatePrimitive(PrimitiveType.Cube); key.transform.position = new Vector3(0f, 0.5f, 3f);
        var semantic = key.AddComponent<QaSemanticTarget>(); semantic.kind = QaDiscoveryKind.Key;
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var navigation = new QaNavigator3();
        for (int i = 0; i < 100 && !navigation.HasWaypoint; i++) navigation.Advance(sensors, actor, false);
        Require(navigation.HasWaypoint && navigation.GoalIsExit, "Visible exit obtains a route: " + navigation.Status +
            " memory=" + sensors.Memory.Count + " searches=" + navigation.RouteSearches + " route=" + navigation.Route.Count);
        Require(sensors.Memory.Count == 2, "Exit and key have separate records");
        int version = navigation.WaypointVersion;
        sensors.Grid.MarkVisited(new Vector3(-8f, 0f, -8f));
        navigation.Advance(sensors, actor, false);
        Require(navigation.WaypointVersion == version, "Unrelated discovery retains waypoint");
        Wall(new Vector3(0f, 0.5f, 1.5f), new Vector3(3f, 2f, 0.2f));
        semantic.state = "changed while hidden";
        Physics.SyncTransforms(); sensors.Capture();
        foreach (QaDiscoveryMemory.Record record in sensors.Memory.Records)
            if (record.Kind == QaDiscoveryKind.Key) Require(record.State == "available", "Hidden object state stays last observed");
        Require(navigation.MaxQueries <= 64 && navigation.MaxExpansions <= 256, "Planning respects work budgets");
    }

    // scaled actor near wall -> observe narrow passage -> plan from actual position -> check valid guidance
    private static void VerifyBoundaryStart()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var player = new GameObject("scaled player"); player.transform.localScale = Vector3.one * 0.6f;
        player.transform.position = new Vector3(0.2f, 0f, 0f);
        var actor = player.AddComponent<CharacterController>(); actor.radius = 0.3f;
        actor.height = 1.8f; actor.center = Vector3.up * 0.9f;
        var sensors = player.AddComponent<ModelSensorPackage>(); sensors.TrackSemanticObjects = true;
        Wall(new Vector3(-0.125f, 1f, 2f), new Vector3(0.25f, 3f, 10f));
        Wall(new Vector3(0.9f, 1f, 2f), new Vector3(0.25f, 3f, 10f));
        var exit = new GameObject("exit"); exit.transform.position = new Vector3(0.4f, 0.5f, 3f);
        exit.AddComponent<BoxCollider>().size = new Vector3(0.4f, 1f, 0.4f);
        exit.AddComponent<QaExitZone>(); exit.AddComponent<ModelSensorTarget>().HitId = QaObjectType.LevelEnd;
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var navigation = new QaNavigator3();
        for (int i = 0; i < 200 && !navigation.HasWaypoint; i++) navigation.Advance(sensors, actor, false);
        Require(navigation.HasWaypoint, "Boundary position connects to narrow passage");
        Require(navigation.GoalIsExit && navigation.RecoveryAttempts == 0, "Coarse wall boundary does not cause recovery churn");
    }

    // enclosed room -> no reachable exploration target -> explicit blocked state -> new attempt clears memory
    private static void VerifyBlockedAndReset()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var player = new GameObject("player"); var actor = player.AddComponent<CharacterController>();
        actor.radius = 0.18f; actor.height = 1.08f; actor.center = Vector3.up * 0.54f;
        var sensors = player.AddComponent<ModelSensorPackage>(); sensors.TrackSemanticObjects = true;
        Wall(new Vector3(-0.8f, 1f, 0f), new Vector3(0.2f, 3f, 2f));
        Wall(new Vector3(0.8f, 1f, 0f), new Vector3(0.2f, 3f, 2f));
        Wall(new Vector3(0f, 1f, -0.8f), new Vector3(2f, 3f, 0.2f));
        Wall(new Vector3(0f, 1f, 0.8f), new Vector3(2f, 3f, 0.2f));
        var chest = GameObject.CreatePrimitive(PrimitiveType.Cube); chest.transform.position = new Vector3(0f, 0.5f, 0.4f);
        chest.transform.localScale = Vector3.one * 0.1f; chest.AddComponent<QaSemanticTarget>().kind = QaDiscoveryKind.Chest;
        Physics.SyncTransforms(); sensors.BeginAttempt();
        var navigation = new QaNavigator3();
        for (int i = 0; i < 20; i++) navigation.Advance(sensors, actor, true);
        Require(!navigation.HasWaypoint && navigation.Status == "blocked", "Exhausted exploration is explicit");
        Require(sensors.Memory.Count == 1, "Chest is remembered without collection");
        Object.DestroyImmediate(chest); sensors.BeginAttempt(); navigation.Reset();
        Require(sensors.Memory.Count == 0 && navigation.GoalVersion == 0 && navigation.WaypointVersion == 0,
            "New attempt resets semantic and navigation state");
    }

    private static void Wall(Vector3 position, Vector3 size)
    {
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube); wall.transform.position = position;
        wall.transform.localScale = size; wall.AddComponent<ModelSensorTarget>();
    }
    private static void Require(bool condition, string message)
    {
        assertions++; if (!condition) throw new InvalidOperationException(message);
    }
}
