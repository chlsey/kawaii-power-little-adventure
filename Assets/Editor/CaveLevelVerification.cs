using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// -executeMethod CaveLevelVerification.Run (no -quit). Use graphics for PNG captures.
public static class CaveLevelVerification
{
    private const string Pending = "CaveLevelVerification.Pending";
    private static int stage;
    private static double deadline;
    private static string overview;
    private static string gameplay;

    [Serializable] private class Prediction { public float[] state, action; }
    [Serializable] private class Predictions { public Prediction[] rows; }

    // Headless contract check. Optionally compare recorded Python predictions with the Unity backend.
    public static void VerifyHistory()
    {
        var settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(CaveLevelSetup.SettingsPath);
        var original = JsonUtility.ToJson(settings.generation.caves);
        var host = new GameObject("Caves policy check");
        try
        {
            var runner = host.AddComponent<Kcccr.UnityReinforcementLearning.RlModelRunner>();
            var serialized = new SerializedObject(runner);
            serialized.FindProperty("modelAsset").objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(
                    "Assets/DemoModels/PCGCavesGuards/pcg_caves_guards.onnx");
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var policy = host.AddComponent<PcgPolicyRunner>();
            var options = new SerializedObject(policy);
            options.FindProperty("parametersMode").enumValueIndex = (int)PcgPolicyRunner.PolicyParameters.CaveHistory;
            options.FindProperty("modelRunner").objectReferenceValue = runner;
            options.FindProperty("generationSettings").objectReferenceValue = settings;
            options.ApplyModifiedPropertiesWithoutUndo();
            policy.UseTrainedPolicy = true;
            var history = policy.CaveHistory;
            for (int round = 0; round < 5; round++)
            {
                float[] state = history.Observe();
                Check(state.Length == 20 && state[19] == round * 0.5f - 1f, "Invalid history window.");
                var level = policy.Decide(100000 + round);
                Check(CaveLayout.Create(level, level.Caves) != null, "History policy produced an invalid cave.");
                history.Record(new CatacombsRound { MoveRate = 0.75f, Cleared = true });
            }
            var baseline = CavePolicyMapping.Parameters(100000, settings, new float[4]);
            Check(original == JsonUtility.ToJson(baseline.Caves), "Neutral settings changed.");
            var neutral = CavePolicyMapping.Parameters(100000, settings, new float[CavePolicyMapping.ActionSize]);
            Check(original == JsonUtility.ToJson(neutral.Caves), "Neutral guard controls changed the cave.");
            var guards = CavePolicyMapping.Parameters(100000, settings,
                new[] { 0.3f, 0.7f, -1f, 0f, 0.8f, 1f, 0f, 0f, 1f }).Caves;
            Check(guards.GuardPrefab && guards.WardenPrefab && guards.GuardCount == 4 && guards.Wardens == 2
                && guards.GuardHealth == 6 && guards.RequireBridge && guards.EnemyCountScale == 0f,
                "Caves guard formation failed.");
            CavePolicyMapping.Apply(baseline.Caves, new[] { 0f, 1f, 1f });
            Check(baseline.Caves.RequireBridge, "Legacy crossing control failed.");
            Check(original == JsonUtility.ToJson(settings.generation.caves), "Caves mutated the shared settings.");
            const string file = "Logs/caves-parity.json";
            if (File.Exists(file))
            {
                var rows = JsonUtility.FromJson<Predictions>(File.ReadAllText(file)).rows;
                foreach (var row in rows)
                {
                    var prediction = runner.Predict(row.state);
                    for (int i = 0; i < CavePolicyMapping.ActionSize; i++)
                        Check(Mathf.Abs(prediction[i] - row.action[i]) < 1e-5f, "Caves action mismatch.");
                }
                Debug.Log($"Caves matched {rows.Length} ONNX predictions.");
            }
            Debug.Log("CAVES HISTORY PASS");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
    }

    public static void Run()
    {
        CaveLevelSetup.Create();
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(CaveLevelSetup.SettingsPath);
        if (settings == null) throw new Exception("Run CaveLevelSetup.Create first.");
        for (int seed = 100000; seed < 100020; seed++)
        {
            PcgGenerationParameters parameters = PcgPolicyMapping.Parameters(seed, 8 + seed % 8, settings);
            CaveLayout layout = CaveLayout.Create(parameters, 2, 1);
            Check(layout != null, "No cave for held-out seed " + seed);
            Check(layout.Centres.Count == parameters.RoomCount, "Encounter count does not match parameters.");
            Check(layout.Distances(layout.Centres[0]).Count == layout.WalkableCount, "Unreachable cave floor.");
            Check(layout.Pools.Count == 2, "Missing lava pools.");
            int bridges = 0;
            for (int x = 0; x < layout.Width; x++) for (int y = 0; y < layout.Height; y++) if (layout.Bridge[x, y]) bridges++;
            Check(bridges == 1, "River needs exactly one bridge.");
            CaveLayout replay = CaveLayout.Create(parameters, 2, 1);
            Check(Signature(layout) == Signature(replay), "Seeded layout is not deterministic.");
            Debug.Log($"CAVE PLAN PASS seed {seed}: {layout.WalkableCount} connected tiles, {parameters.RoomCount} encounter areas, 2 pools, 1 bridge.");
        }
        EditorSceneManager.OpenScene(CaveLevelSetup.ScenePath, OpenSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Register() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (!SessionState.GetBool(Pending, false) || !EditorApplication.isPlaying || EditorApplication.isCompiling) return;
        try
        {
            PcgDungeonManager manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
            if (stage == 0)
            {
                if (deadline == 0) deadline = EditorApplication.timeSinceStartup + 30;
                Check(EditorApplication.timeSinceStartup < deadline, "Caves scene did not create a player.");
                if (manager == null || manager.ActivePlayer == null) return;
                manager.RemoteControlActive = true; // Freeze the dummy policy while exercising the real controller.
                Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
                Check(manager.GenerationSettings.generation.dungeonType == DungeonType.Caves, "Wrong dungeon type.");
                Check(UnityEngine.Object.FindFirstObjectByType<DungeonQaAdapter>() != null, "QA adapter missing.");
                ValidationResult result = UnityEngine.Object.FindFirstObjectByType<DungeonValidator>().Validate(generator);
                Check(result.IsValid, "Cave rejected: " + result.Message);
                Check(generator.GetComponentsInChildren<QaEnemy>().Length > 0, "Existing enemies were not reused.");
                Check(generator.GetComponentsInChildren<QaLootPickup>().Length > 0, "Existing loot was not reused.");
                VerifyBridgeCrossing(generator, manager.ActivePlayer);
                VerifyPhysicsRoute(generator, manager.ActivePlayer);
                manager.StartEpisode(); // Remote guard must prevent accidental generation.
                VerifyCathedralRegression();
                // Put the player back at the entrance for a normal gameplay preview.
                CharacterController body = manager.ActivePlayer.GetComponent<CharacterController>();
                body.enabled = false;
                manager.ActivePlayer.transform.position = generator.PlayerSpawnRoom.transform.position + Vector3.up * 0.15f;
                body.enabled = true;
                manager.ActivePlayer.BeginTest();
                Directory.CreateDirectory("Logs/Caves");
                overview = Path.GetFullPath("Logs/Caves/caves-overview.png");
                gameplay = Path.GetFullPath("Logs/Caves/caves-gameplay.png");
                deadline = EditorApplication.timeSinceStartup + 1;
                stage = 1;
            }
            else if (stage == 1 && EditorApplication.timeSinceStartup >= deadline)
            {
                Capture(gameplay, false);
                Capture(overview, true);
                // Leave the host alive briefly for an external Python wire-protocol smoke test.
                deadline = EditorApplication.timeSinceStartup + 20;
                stage = 2;
                Debug.Log("CAVE QA READY: TCP port 8800; accepting reset/step smoke test for 20 seconds.");
            }
            else if (stage == 2 && EditorApplication.timeSinceStartup >= deadline)
            {
                Debug.Log("CAVE VERIFICATION PASSED: 20 deterministic connected layouts, lava/bridge counts, player collision route to exit, existing QA enemies/loot, Cathedral regression and saved previews.");
                SessionState.SetBool(Pending, false);
                EditorApplication.Exit(0);
            }
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            SessionState.SetBool(Pending, false);
            EditorApplication.Exit(1);
        }
    }

    private static void VerifyPhysicsRoute(Generator generator, QaPlayerController player)
    {
        Teleport(player, generator.PlayerSpawnRoom.transform.position + Vector3.up * 0.15f);
        CaveLayout plan = generator.CurrentCaveLayout;
        Dictionary<Vector2Int, int> distances = plan.Distances(plan.Centres[0]);
        var route = new List<Vector2Int>();
        Vector2Int cell = plan.Centres[1];
        route.Add(cell);
        Vector2Int[] directions = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
        while (distances[cell] > 0)
        {
            foreach (Vector2Int direction in directions)
            {
                Vector2Int next = cell + direction;
                if (distances.TryGetValue(next, out int distance) && distance == distances[cell] - 1)
                { cell = next; route.Add(cell); break; }
            }
        }
        route.Reverse();
        WalkRoute(route, player);
        player.ReportExitReached();
        Check(player.Metrics.Completed, "QA exit did not complete the episode.");
        Debug.Log("CAVE PHYSICS ROUTE PASS: " + route.Count + " tiles from entrance to exit.");
    }

    private static void WalkRoute(List<Vector2Int> route, QaPlayerController player)
    {
        foreach (Vector2Int target in route)
        {
            for (int step = 0; step < 12; step++)
            {
                Vector3 delta = new Vector3(target.x, player.transform.position.y, target.y) - player.transform.position;
                if (delta.sqrMagnitude < 0.015f) break;
                Check(player.EpisodeActive, "QA episode ended before the exit route was traversed.");
                Vector3 input = Vector3.ClampMagnitude(delta / 0.4f, 1f);
                player.ApplyAction(new QaAction(input.x, input.z, false, false, 0));
            }
            Vector2 error = new Vector2(player.transform.position.x - target.x, player.transform.position.z - target.y);
            string blockers = "";
            if (error.magnitude >= 0.2f)
                foreach (Collider collider in Physics.OverlapSphere(new Vector3(target.x, 0.6f, target.y), 0.6f)) blockers += collider.name + ", ";
            Check(error.magnitude < 0.2f, "Collider blocked route tile " + target + " at " + player.transform.position + ": " + blockers);
        }
    }

    private static void VerifyBridgeCrossing(Generator generator, QaPlayerController player)
    {
        CaveLayout plan = generator.CurrentCaveLayout;
        for (int x = 1; x < plan.Width - 1; x++) for (int y = 1; y < plan.Height - 1; y++)
        {
            if (!plan.Bridge[x, y]) continue;
            var centre = new Vector2Int(x, y);
            Vector2Int direction = plan.Lava[x + 1, y] || plan.Lava[x - 1, y] ? Vector2Int.up : Vector2Int.right;
            Vector2Int start = centre - direction;
            Teleport(player, new Vector3(start.x, 0.15f, start.y));
            WalkRoute(new List<Vector2Int> { start, centre, centre + direction }, player);
        }
        Debug.Log("CAVE BRIDGE COLLISION PASS: existing player crossed each lava bridge.");
    }

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        body.enabled = false;
        player.transform.position = position;
        body.enabled = true;
        player.BeginTest();
        Physics.SyncTransforms();
    }

    private static void VerifyCathedralRegression()
    {
        var host = new GameObject("Cathedral regression");
        Generator generator = host.AddComponent<Generator>();
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/Settings.asset");
        CaveLevelSetup.Set(generator, "generationSettings", settings);
        Check(settings.generation.dungeonType == DungeonType.Cathedral, "Cathedral settings were modified.");
        Check(generator.RunProgram(PcgPolicyMapping.Parameters(42, 10, settings)), "Cathedral stopped generating.");
        Check(generator.CurrentCaveLayout == null, "Cathedral took the cave generation path.");
        UnityEngine.Object.DestroyImmediate(host);
    }

    private static void Capture(string path, bool overhead)
    {
        Camera main = Camera.main;
        var obj = new GameObject("Cave capture camera");
        Camera camera = obj.AddComponent<Camera>();
        camera.CopyFrom(main);
        camera.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
        if (overhead)
        {
            Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
            Bounds bounds = new Bounds(generator.PlayerSpawnRoom.transform.position, Vector3.zero);
            foreach (Renderer renderer in generator.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(renderer.bounds);
            camera.orthographic = true;
            camera.orthographicSize = Mathf.Max(bounds.extents.x, bounds.extents.z) + 2;
            camera.transform.SetPositionAndRotation(new Vector3(bounds.center.x, 65f, bounds.center.z), Quaternion.Euler(90f, 0f, 0f));
        }
        var render = new RenderTexture(1000, 1000, 24);
        camera.targetTexture = render;
        camera.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = render;
        var texture = new Texture2D(1000, 1000, TextureFormat.RGB24, false);
        texture.ReadPixels(new Rect(0, 0, 1000, 1000), 0, 0);
        texture.Apply();
        File.WriteAllBytes(path, texture.EncodeToPNG());
        RenderTexture.active = previous;
        camera.targetTexture = null;
        render.Release();
        UnityEngine.Object.DestroyImmediate(texture);
        UnityEngine.Object.DestroyImmediate(render);
        UnityEngine.Object.DestroyImmediate(obj);
    }

    private static long Signature(CaveLayout layout)
    {
        long hash = 17;
        unchecked
        {
            for (int x = 0; x < layout.Width; x++) for (int y = 0; y < layout.Height; y++)
                hash = hash * 31 + (layout.Floor[x, y] ? 1 : 0) + (layout.Lava[x, y] ? 2 : 0) + (layout.Bridge[x, y] ? 4 : 0);
        }
        return hash;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
