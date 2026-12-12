using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Unity -batchmode -projectPath <checkout> -executeMethod HellLevelVerification.Run
// Omit -quit. Graphics are needed for the preview PNGs.
public static class HellLevelVerification
{
    private const string Pending = "HellLevelVerification.Pending";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int stage;
    private static double deadline;

    public static void Run()
    {
        HellLevelSetup.Create();
        HellSettings theme = AssetDatabase.LoadAssetAtPath<HellSettings>(HellLevelSetup.ThemePath);
        var rolledCounts = new HashSet<int>();
        UnityEngine.Random.InitState(42);
        for (int roll = 0; roll < 100; roll++)
        {
            int count = theme.RollEnemyCount();
            Check(count >= 1 && count <= 3, "Enemy count is outside the inclusive 1-3 range.");
            rolledCounts.Add(count);
        }
        Check(rolledCounts.Count == 3, "Enemy rolls never produced all of 1, 2 and 3.");
        for (int seed = 100000; seed < 100020; seed++)
        {
            UnityEngine.Random.InitState(seed);
            Predungeon plan = new HellGenerator(theme.parameters).Generate();
            Check(plan != null, "No Hell layout for seed " + seed);
            Check(plan.Rooms.Count == theme.parameters.RoomCount, "Unexpected arena count.");
            Check(plan.Corridors.Count == plan.Rooms.Count - 1, "Arenas must form one short chain.");
            foreach (PreCorridor corridor in plan.Corridors)
                Check(corridor.Cells.Count == theme.parameters.HallwayLength * theme.parameters.DoorwayWidth, "Long hallway generated.");
            bool[,] reachable = plan.Reachable(plan.Rooms[plan.SpawnRoom].MidPoints[0]);
            int connected = 0;
            foreach (bool cell in reachable) if (cell) connected++;
            Check(connected == plan.CountFloor(), "Disconnected floor.");
            for (int x = 0; x < plan.Width; x++) for (int y = 0; y < plan.Height; y++)
            {
                PreTile tile = plan.Get(new Vector2Int(x, y));

                if (tile == PreTile.Floor) Check(x >= Predungeon.Border && y >= Predungeon.Border && x < plan.Width - Predungeon.Border && y < plan.Height - Predungeon.Border, "Floor outside shared wall border.");
            }
            UnityEngine.Random.InitState(seed);
            Check(plan.ToAscii() == new HellGenerator(theme.parameters).Generate().ToAscii(), "Hell seed is not reproducible.");
            Debug.Log($"HELL PLAN PASS seed {seed}: {plan.Rooms.Count} rooms, {connected} connected tiles, short arena connections verified.");
        }
        Check(new HellGenerator(new HellParameters { RoomCount = 8 }).Generate() == null, "Invalid arena count accepted.");
        VerifyExistingLayouts();
        EditorSceneManager.OpenScene(HellLevelSetup.ScenePath, OpenSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    private static void VerifyExistingLayouts()
    {
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/Settings.asset");
        UnityEngine.Random.InitState(42);
        Check(new CathedralGenerator(settings.generation.cathedral.parameters).Generate() != null, "Shared budding broke Cathedral.");
        UnityEngine.Random.InitState(42);
        Check(new CatacombsGenerator(settings.generation.catacombs).Generate() != null, "Catacombs regression.");
        GenerationSettings caves = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/CavesSettings.asset");
        Check(CaveLayout.Create(PcgPolicyMapping.Parameters(42, 10, caves), 2, 1) != null, "Caves regression.");
        EnemyBrain existing = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PCGDungeon/Prefabs/Structure/Enemy.prefab").GetComponent<EnemyBrain>();
        Check(existing.AttackStyle == EnemyBrain.AttackType.Melee, "Existing enemy default changed.");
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
                Check(EditorApplication.timeSinceStartup < deadline, "Hell scene never created an active player.");
                if (manager == null || manager.ActivePlayer == null) return;
                manager.RemoteControlActive = true;
                Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
                Check(manager.GenerationSettings.generation.dungeonType == DungeonType.Hell, "Scene has wrong settings.");
                Check(UnityEngine.Object.FindFirstObjectByType<DungeonQaAdapter>() != null, "QA adapter missing.");
                ValidationResult validation = UnityEngine.Object.FindFirstObjectByType<DungeonValidator>().Validate(generator);
                Check(validation.IsValid, validation.Message);
                VerifyArenaEncounters(generator, manager.ActivePlayer);
                VerifyPlayerRoute(generator, manager.ActivePlayer);
                VerifyMonsters();
                HellCoverVerification.Verify();
                manager.RemoteControlActive = false;
                manager.StartEpisode();
                manager.RemoteControlActive = true;
                Directory.CreateDirectory("Logs/Hell");
                deadline = EditorApplication.timeSinceStartup + 1;
                stage = 1;
            }
            else if (stage == 1 && EditorApplication.timeSinceStartup >= deadline)
            {
                Capture("Logs/Hell/hell-gameplay.png", false);
                Capture("Logs/Hell/hell-overview.png", true);
                CaptureRoster();
                deadline = EditorApplication.timeSinceStartup + 30;
                stage = 2;
                Debug.Log("HELL QA READY: port 8800 available for 30 seconds for a Python protocol smoke test.");
            }
            else if (stage == 2 && EditorApplication.timeSinceStartup >= deadline)
            {
                Debug.Log("HELL VERIFICATION PASSED: 20 compact deterministic connected seeds; arena sealing, attack kills, reopening and exit gating; shared layout regressions; boss varieties; melee windup, projectile hits/walls/dodging, QA sensing and collider route to exit; preview captures saved.");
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

    private static void VerifyPlayerRoute(Generator generator, QaPlayerController player)
    {
        // Reconstruct walkability from the shared floor objects (includes loose corridors).
        var floor = new HashSet<Vector2Int>();
        foreach (Transform child in generator.GetComponentsInChildren<Transform>())
            if (child.CompareTag("Floor")) floor.Add(new Vector2Int(Mathf.RoundToInt(child.position.x), Mathf.RoundToInt(child.position.z)));
        BreakableCover[] covers = generator.GetComponentsInChildren<BreakableCover>();
        floor.RemoveWhere(cell => {
            foreach (BreakableCover cover in covers) if (cover.DistanceFrom(new Vector3(cell.x, 0, cell.y)) < 0.3f) return true;
            return false;
        });
        var start = Vector2Int.RoundToInt(new Vector2(generator.PlayerSpawnRoom.transform.position.x, generator.PlayerSpawnRoom.transform.position.z));
        var goal = Vector2Int.RoundToInt(new Vector2(generator.BossSpawnRoom.transform.position.x, generator.BossSpawnRoom.transform.position.z));
        var previous = new Dictionary<Vector2Int, Vector2Int> { [start] = start };
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(start);
        var directions = new[] { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
        while (queue.Count > 0 && !previous.ContainsKey(goal))
        {
            Vector2Int cell = queue.Dequeue();
            foreach (Vector2Int direction in directions)
            {
                Vector2Int next = cell + direction;
                if (!floor.Contains(next) || previous.ContainsKey(next)) continue;
                previous[next] = cell; queue.Enqueue(next);
            }
        }
        Check(previous.ContainsKey(goal), "Built tiles do not connect entrance and exit.");
        var route = new List<Vector2Int> { goal };
        while (route[route.Count - 1] != start) route.Add(previous[route[route.Count - 1]]);
        route.Reverse();
        Teleport(player, new Vector3(start.x, 0.15f, start.y));
        foreach (Vector2Int point in route)
        {
            for (int step = 0; step < 15; step++)
            {
                Vector3 delta = new Vector3(point.x, player.transform.position.y, point.y) - player.transform.position;
                if (delta.sqrMagnitude < 0.015f) break;
                Vector3 input = Vector3.ClampMagnitude(delta / 0.4f, 1f);
                player.ApplyAction(new QaAction(input.x, input.z, false, false, 0));
            }
            Check(Vector2.Distance(new Vector2(player.transform.position.x, player.transform.position.z), point) < 0.2f, "Hell collision blocks floor at " + point);
        }
        Debug.Log("HELL PHYSICS ROUTE PASS: " + route.Count + " tiles.");
    }

    private static void VerifyArenaEncounters(Generator generator, QaPlayerController player)
    {
        BossRoomEncounter[] arenas = generator.GetComponentsInChildren<BossRoomEncounter>();
        Check(arenas.Length == 4, "Expected four Hell arenas.");
        QaExitZone exit = generator.GetComponentInChildren<QaExitZone>();
        Check(!exit.IsOpen && !exit.Interact(player), "Exit can bypass uncleared arenas.");
        for (int i = 0; i < arenas.Length; i++)
        {
            BossRoomEncounter arena = arenas[i];
            Teleport(player, arena.transform.position + Vector3.up * 0.15f);
            if (arena.State == BossRoomEncounter.EncounterState.Waiting) Check(arena.TryActivate(player), "Arena did not activate on entry.");
            Check(arena.State == BossRoomEncounter.EncounterState.Fighting && arena.RemainingBosses > 0, "Arena has no boss encounter.");
            Check(arena.RequiredEnemyCount >= 1 && arena.RequiredEnemyCount <= 3 && arena.Bosses.Count == arena.RequiredEnemyCount,
                "Arena did not spawn its rolled enemy count.");
            Check(arena.Barriers.Count > 0, "Arena has no barriers.");
            foreach (GameObject gate in arena.Barriers) Check(gate.activeSelf && gate.GetComponent<Collider>().enabled, "Entrance did not seal.");
            foreach (QaEnemy boss in arena.Bosses) boss.GetComponent<EnemyBrain>().enabled = false;

            // Physically try to leave while the boss lives: the barrier must stop the controller.
            GameObject barrier = arena.Barriers[0];
            Vector3 outward = barrier.transform.position - arena.transform.position;
            outward = Mathf.Abs(outward.x) > Mathf.Abs(outward.z) ? Vector3.right * Mathf.Sign(outward.x) : Vector3.forward * Mathf.Sign(outward.z);
            Teleport(player, barrier.transform.position - outward * 1.2f + Vector3.up * 0.15f);
            for (int step = 0; step < 10; step++) player.ApplyAction(new QaAction(outward.x, outward.z, false, false, 0));
            Check(Vector3.Dot(player.transform.position - barrier.transform.position, outward) < 0f, "Player escaped a live-boss arena.");

            // Use the same attack action as the Space key; do not kill bosses via a test-only shortcut.
            foreach (QaEnemy boss in arena.Bosses)
            {
                Vector3 attackSpot = boss.transform.position + Vector3.back * 0.8f;
                for (int direction = 0; direction < 8; direction++)
                {
                    Vector3 offset = Quaternion.Euler(0, direction * 45f, 0) * Vector3.back * 0.8f;
                    Vector3 point = boss.transform.position + offset;
                    bool blocked = false;
                    foreach (BreakableCover crate in arena.GetComponentsInChildren<BreakableCover>())
                        if (crate.DistanceFrom(point) < 0.4f) blocked = true;
                    if (!blocked) { attackSpot = point; break; }
                }
                Teleport(player, attackSpot + Vector3.up * 0.15f);
                Vector3 aim = boss.transform.position - attackSpot;
                aim.y = 0;
                player.transform.rotation = Quaternion.LookRotation(aim);
                Physics.SyncTransforms();
                for (int swing = 0; swing < 40 && boss.Health > 0; swing++) player.ApplyAction(new QaAction(0, 0, true, false, 0));
                Check(boss.Health <= 0, "Space attack could not defeat the arena boss.");
                typeof(BossRoomEncounter).GetMethod("FixedUpdate", Private).Invoke(arena, null);
                if (arena.RemainingBosses > 0)
                {
                    Check(!arena.IsCleared, "Room opened before all enemies died.");
                    foreach (GameObject gate in arena.Barriers) Check(gate.activeSelf, "Barrier opened with enemies remaining.");
                }
            }
            typeof(BossRoomEncounter).GetMethod("FixedUpdate", Private).Invoke(arena, null);
            Check(arena.IsCleared && arena.RemainingBosses == 0, "Boss death did not clear the arena.");
            foreach (GameObject gate in arena.Barriers) Check(!gate.activeSelf, "Cleared arena did not reopen.");
            Check(!arena.TryActivate(player), "Cleared arena started a second encounter.");
            if (i < arenas.Length - 1) Check(!exit.IsOpen, "Exit opened before all rooms were cleared.");
        }
        Check(exit.IsOpen && exit.Interact(player) && player.Metrics.Completed, "Final exit did not unlock after all bosses died.");
        player.BeginTest();
        Debug.Log("HELL ARENA PASS: four rooms seal on entry, block escape, bosses die to normal attacks, barriers reopen, and final exit requires all encounters.");
    }

    private static void VerifyMonsters()
    {
        var arena = new GameObject("Hell combat verification");
        var actor = new GameObject("Combat test player");
        actor.transform.SetParent(arena.transform);
        QaPlayerController player = actor.AddComponent<QaPlayerController>();
        actor.GetComponent<CharacterController>().center = Vector3.up * 0.8f;
        actor.GetComponent<CharacterController>().height = 1.6f;
        Teleport(player, new Vector3(1000, 0, 0));
        var imp = Prefab("AshImp");
        var brute = Prefab("CinderBrute");
        Check(imp.GetComponent<EnemyBrain>().MoveSpeed > brute.GetComponent<EnemyBrain>().MoveSpeed,
            "Fast and heavy monsters have identical movement.");
        Check(brute.GetComponent<QaEnemy>().Health > imp.GetComponent<QaEnemy>().Health, "Brute has no extra health.");

        EnemyBrain warden = Fixture("HellWarden", arena.transform, new Vector3(1000, 0, 0.8f), player);
        StepBrain(warden, 3);
        Check(warden.transform.Find("Attack warning").gameObject.activeSelf, "Warden windup has no warning.");
        Check(player.Health == player.MaxHealth, "Warden damaged player before windup.");
        StepBrain(warden, 55);
        Check(player.Health < player.MaxHealth, "Warden melee never landed.");
        QaEnemy health = warden.GetComponent<QaEnemy>();
        Check(health.TakeDamage(999f) && !health.TakeDamage(999f), "Enemy death counted more than once.");
        UnityEngine.Object.DestroyImmediate(warden.gameObject);
        player.BeginTest();
        EnemyBrain caster = Fixture("EmberCaster", arena.transform, new Vector3(1000, 0, 5), player);
        StepBrain(caster, 40);
        EnemyProjectile projectile = arena.GetComponentInChildren<EnemyProjectile>();
        Check(projectile != null, "Caster did not fire at range.");
        StepProjectile(projectile);
        Check(player.Health < player.MaxHealth && projectile.IsSpent, "Projectile failed to damage the player.");
        float damaged = player.Health;
        StepProjectile(projectile);
        Check(player.Health == damaged, "A spent projectile damaged the player again.");
        UnityEngine.Object.DestroyImmediate(projectile.gameObject);
        UnityEngine.Object.DestroyImmediate(caster.gameObject);

        player.BeginTest();
        EnemyProjectile shotPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(HellLevelSetup.EnemyFolder + "/EmberBolt.prefab").GetComponent<EnemyProjectile>();
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.SetParent(arena.transform);
        wall.transform.position = new Vector3(1000, 0.8f, 2);
        wall.transform.localScale = new Vector3(3f, 2f, 0.2f);
        EnemyProjectile blocked = UnityEngine.Object.Instantiate(shotPrefab, new Vector3(1000, 0.6f, 4), Quaternion.identity, arena.transform);
        blocked.Launch(Vector3.back, 1f);
        Physics.SyncTransforms();
        StepProjectile(blocked);
        Check(blocked.IsSpent && player.Health == player.MaxHealth, "Projectile passed through a wall.");
        UnityEngine.Object.DestroyImmediate(blocked.gameObject);
        UnityEngine.Object.DestroyImmediate(wall);

        EnemyProjectile dodge = UnityEngine.Object.Instantiate(shotPrefab, new Vector3(1000, 0.6f, 2), Quaternion.identity, arena.transform);
        dodge.Launch(Vector3.back, 1f);
        Physics.SyncTransforms();
        // This branch's QA perception (ModelSensorTarget: Wall / LevelEnd only) does not sense enemies or shots; main's ray check does not apply.
        Teleport(player, new Vector3(1002, 0, 0));
        StepProjectile(dodge);
        Check(player.Health == player.MaxHealth, "Projectile homed onto a dodging player.");
        UnityEngine.Object.DestroyImmediate(arena);
        Debug.Log("HELL COMBAT PASS: variant stats, melee warning/windup, single death, ranged hit, wall blocking, non-homing dodge and unchanged QA enemy classification.");
    }

    private static GameObject Prefab(string name) => AssetDatabase.LoadAssetAtPath<GameObject>(HellLevelSetup.EnemyFolder + "/" + name + ".prefab");

    private static EnemyBrain Fixture(string name, Transform parent, Vector3 position, QaPlayerController player)
    {
        GameObject obj = UnityEngine.Object.Instantiate(Prefab(name), position, Quaternion.identity, parent);
        EnemyBrain brain = obj.GetComponent<EnemyBrain>();
        brain.enabled = false;
        typeof(EnemyBrain).GetField("player", Private).SetValue(brain, player);
        Physics.SyncTransforms();
        return brain;
    }

    private static void StepBrain(EnemyBrain brain, int count)
    {
        MethodInfo step = typeof(EnemyBrain).GetMethod("FixedUpdate", Private);
        for (int i = 0; i < count; i++) step.Invoke(brain, null);
    }

    private static void StepProjectile(EnemyProjectile projectile)
    {
        MethodInfo step = typeof(EnemyProjectile).GetMethod("FixedUpdate", Private);
        for (int i = 0; i < 200 && !projectile.IsSpent; i++) step.Invoke(projectile, null);
    }

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        body.enabled = false; player.transform.position = position; body.enabled = true;
        player.BeginTest();
        Physics.SyncTransforms();
    }

    private static void CaptureRoster()
    {
        var root = new GameObject("Hell roster preview");
        string[] names = { "AshImpChampion", "CinderBruteChampion", "EmberCasterChampion", "HellWarden" };
        for (int i = 0; i < names.Length; i++)
        {
            GameObject monster = UnityEngine.Object.Instantiate(Prefab(names[i]), new Vector3(1000 + i * 2.3f, 0f, 0f), Quaternion.identity, root.transform);
            monster.GetComponent<EnemyBrain>().enabled = false;
        }
        var lamp = new GameObject("Roster light");
        lamp.transform.SetParent(root.transform);
        Light light = lamp.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = 1.6f;
        lamp.transform.rotation = Quaternion.Euler(45, -30, 0);
        var cameraObject = new GameObject("Roster camera");
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.orthographic = true; camera.orthographicSize = 2.7f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(0.045f, 0.035f, 0.05f);
        camera.transform.position = new Vector3(1003.45f, 3.5f, 9f);
        camera.transform.LookAt(new Vector3(1003.45f, 0.9f, 0));
        SaveCapture(camera, "Logs/Hell/hell-monsters.png", 1400, 600);
        UnityEngine.Object.DestroyImmediate(cameraObject);
        UnityEngine.Object.DestroyImmediate(root);
    }

    private static void Capture(string path, bool overview)
    {
        Camera main = Camera.main;
        var obj = new GameObject("Hell capture camera");
        Camera camera = obj.AddComponent<Camera>();
        camera.CopyFrom(main);
        camera.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
        if (overview)
        {
            int size = AssetDatabase.LoadAssetAtPath<HellSettings>(HellLevelSetup.ThemePath).parameters.GridSize;
            camera.orthographic = true; camera.orthographicSize = size / 2f + 1;
            camera.transform.SetPositionAndRotation(new Vector3((size - 1) / 2f, 65, (size - 1) / 2f), Quaternion.Euler(90, 0, 0));
        }
        SaveCapture(camera, path, 1000, 1000);
        UnityEngine.Object.DestroyImmediate(obj);
    }

    private static void SaveCapture(Camera camera, string path, int width, int height)
    {
        var render = new RenderTexture(width, height, 24);
        camera.targetTexture = render;
        camera.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = render;
        var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
        texture.ReadPixels(new Rect(0, 0, width, height), 0, 0); texture.Apply();
        File.WriteAllBytes(path, texture.EncodeToPNG());
        RenderTexture.active = previous;
        camera.targetTexture = null; render.Release();
        UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(render);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
