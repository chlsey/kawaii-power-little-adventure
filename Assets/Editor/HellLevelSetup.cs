using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Author the level with assets/prefab variants, not runtime hardcoded monster stats.
// Existing Hell assets are kept so rerunning this tool preserves Inspector tuning.
public static class HellLevelSetup
{
    public const string ScenePath = "Assets/Scenes/HellQaTraining.unity";
    public const string SettingsPath = "Assets/PCGDungeon/Settings/HellGenerationSettings.asset";
    public const string ThemePath = "Assets/PCGDungeon/Settings/Hell Settings.asset";
    public const string EnemyFolder = "Assets/PCGDungeon/Prefabs/Enemies/Hell";
    private const string MaterialFolder = "Assets/PCGDungeon/Materials/Hell";
    private const string TileFolder = "Assets/PCGDungeon/Prefabs/Structure/Hell";

    [MenuItem("Tools/Dungeon/Create Hell QA level")]
    public static void Create()
    {
        if (EditorApplication.isPlaying) throw new InvalidOperationException("Exit Play Mode first.");
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scenes first.");
        Directory.CreateDirectory(EnemyFolder);
        Directory.CreateDirectory(MaterialFolder);
        Directory.CreateDirectory(TileFolder);
        AssetDatabase.Refresh();
        Material earth = Mat("ObsidianFloor", new Color(0.17f, 0.12f, 0.13f));
        Material wall = Mat("BloodstoneWall", new Color(0.3f, 0.075f, 0.065f));
        Material ember = Mat("Ember", new Color(1f, 0.3f, 0.025f), 2f);
        Material bone = Mat("HornBone", new Color(0.75f, 0.62f, 0.4f));
        Material imp = Mat("ImpSkin", new Color(0.72f, 0.12f, 0.06f));
        Material brute = Mat("BruteSkin", new Color(0.37f, 0.28f, 0.24f));
        Material robe = Mat("CasterRobe", new Color(0.35f, 0.09f, 0.55f));
        Material armor = Mat("WardenArmor", new Color(0.19f, 0.07f, 0.08f));
        Material trim = Mat("InfernalGold", new Color(0.65f, 0.38f, 0.08f));
        EnemyProjectile shot = CreateShot(ember);
        GameObject impPrefab = Monster("AshImp", 0, imp, bone, ember, shot);
        GameObject brutePrefab = Monster("CinderBrute", 1, brute, bone, ember, shot);
        GameObject casterPrefab = Monster("EmberCaster", 2, robe, trim, ember, shot);
        GameObject wardenPrefab = Monster("HellWarden", 3, armor, trim, ember, shot);
        // Migrate the initial roster once; subsequent tool runs preserve Inspector tuning.
        if (AssetDatabase.LoadAssetAtPath<GameObject>(TileFolder + "/HellCoverCrate.prefab") == null)
        {
        SetFloat(impPrefab.GetComponent<EnemyBrain>(), "coverDamage", 1f);
        SetFloat(brutePrefab.GetComponent<EnemyBrain>(), "coverDamage", 3f);
        SetFloat(casterPrefab.GetComponent<EnemyBrain>(), "coverDamage", 2f);
        SetFloat(wardenPrefab.GetComponent<EnemyBrain>(), "coverDamage", 6f);
        EditorUtility.SetDirty(impPrefab); EditorUtility.SetDirty(brutePrefab);
        EditorUtility.SetDirty(casterPrefab); EditorUtility.SetDirty(wardenPrefab);
        }
        GameObject sigil = Sigil(earth, ember);
        GameObject[] champions = {
            Champion("AshImpChampion", impPrefab, 5f),
            Champion("CinderBruteChampion", brutePrefab, 10f),
            Champion("EmberCasterChampion", casterPrefab, 6f)
        };
        GameObject barrier = ArenaBarrier(ember);

        HellSettings theme = AssetDatabase.LoadAssetAtPath<HellSettings>(ThemePath);
        if (theme == null)
        {
            theme = ScriptableObject.CreateInstance<HellSettings>();
            theme.sigilPrefab = sigil;
            AssetDatabase.CreateAsset(theme, ThemePath);
        }
        if (theme.arenaBarrierPrefab == null) theme.arenaBarrierPrefab = barrier;
        if (theme.roomBosses == null || theme.roomBosses.Length == 0) theme.roomBosses = champions;
        if (theme.coverCratePrefab == null) theme.coverCratePrefab = CoverCrate();
        EditorUtility.SetDirty(theme);
        GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath);
        if (settings == null)
        {
            GenerationSettings source = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/Settings.asset");
            settings = UnityEngine.Object.Instantiate(source);
            settings.name = "HellGenerationSettings";
            Data data = settings.generation;
            data.dungeonType = DungeonType.Hell;
            data.hell = theme;
            data.cathedral = null;
            data.puzzleRoomCount = data.treasureRoomCount = 0;
            data.treasureRooms.Clear();
            data.exitRequiresKey = data.exitRequiresInteract = false;
            data.areaWidth = data.areaHeight = theme.parameters.GridSize;
            data.minEnemiesPerRoom = 0;
            data.maxEnemiesPerRoom = 0; // Boss encounters supply the default combatants.
            data.distributeEnemyVarieties = true;
            data.enemies = new List<ObjectList> {
                new ObjectList { gameObject = impPrefab, name = "Ash Imp" },
                new ObjectList { gameObject = brutePrefab, name = "Cinder Brute" },
                new ObjectList { gameObject = casterPrefab, name = "Ember Caster" }
            };
            data.bosses = new List<ObjectList> { new ObjectList { gameObject = wardenPrefab, name = "Hell Warden" } };
            data.flooring = Tiles(source.generation.flooring, earth);
            data.walls = Tiles(source.generation.walls, wall);
            data.outerCorners = Tiles(source.generation.outerCorners, wall);
            data.innerCorners = Tiles(source.generation.innerCorners, wall);
            data.uCorners = Tiles(source.generation.uCorners, wall);
            data.squareCorners = Tiles(source.generation.squareCorners, wall);
            AssetDatabase.CreateAsset(settings, SettingsPath);
        }
        AssetDatabase.SaveAssets();
        bool sceneExists = AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) != null;
        SceneSetup[] previous = EditorSceneManager.GetSceneManagerSetup();
        try
        {
            EditorSceneManager.OpenScene(sceneExists ? ScenePath : "Assets/Scenes/PcgModelDemo.unity", OpenSceneMode.Single);
            // Opening a scene can unload the just-created native asset instance; resolve the persisted asset again.
            settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath);
            if (settings == null) throw new InvalidOperationException("Hell generation settings could not be loaded.");
            Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
            if (!sceneExists || Missing(generator, "generationSettings")) Set(generator, "generationSettings", settings);
            PcgPolicyRunner policy = UnityEngine.Object.FindFirstObjectByType<PcgPolicyRunner>();
            if (!sceneExists || Missing(policy, "generationSettings")) Set(policy, "generationSettings", settings);
            var policyData = new SerializedObject(policy);
            if (!sceneExists) policyData.FindProperty("mode").enumValueIndex = 0;
            policyData.ApplyModifiedPropertiesWithoutUndo();
            PcgDungeonManager manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
            // The adapter reads PcgDungeonManager from its own GameObject, so it needs no reference.
            if (manager.GetComponent<DungeonQaAdapter>() == null) manager.gameObject.AddComponent<DungeonQaAdapter>();
            if (!sceneExists)
            {
            Camera camera = Camera.main;
            if (camera.GetComponent<DungeonCamera>() == null) camera.gameObject.AddComponent<DungeonCamera>();
            camera.orthographic = true;
            camera.orthographicSize = 8f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.025f, 0.008f, 0.012f);
            Light sun = UnityEngine.Object.FindFirstObjectByType<Light>();
            sun.color = new Color(1f, 0.7f, 0.55f);
            sun.intensity = 1.15f;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.38f, 0.29f, 0.31f);
            RenderSettings.fog = false;
            }
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("Hell QA level created: " + ScenePath);
        }
        finally
        {
            if (Array.Exists(previous, scene => scene.isLoaded && scene.isActive)) EditorSceneManager.RestoreSceneManagerSetup(previous);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
    }

    private static Material Mat(string name, Color color, float emission = 0f)
    {
        string path = MaterialFolder + "/" + name + ".mat";
        Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (existing != null) return existing;
        var material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = color };
        material.SetFloat("_Smoothness", 0.15f);
        if (emission > 0) { material.EnableKeyword("_EMISSION"); material.SetColor("_EmissionColor", color * emission); }
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static GameObject Champion(string name, GameObject source, float health)
    {
        string path = EnemyFolder + "/" + name + ".prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing;
        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
        instance.name = name;
        instance.transform.localScale = Vector3.one * 1.15f;
        SetFloat(instance.GetComponent<QaEnemy>(), "health", health);
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, path);
        UnityEngine.Object.DestroyImmediate(instance);
        return prefab;
    }

    private static GameObject CoverCrate()
    {
        string path = TileFolder + "/HellCoverCrate.prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing;
        Material wood = Mat("CoverWood", new Color(0.44f, 0.25f, 0.1f));
        Material trim = Mat("CoverFrame", new Color(0.7f, 0.47f, 0.2f));
        var root = new GameObject("Destructible Cover Crate");
        root.tag = "Wall";
        BoxCollider collider = root.AddComponent<BoxCollider>();
        collider.center = Vector3.up * 0.65f;
        collider.size = new Vector3(1.25f, 1.3f, 1.25f);
        root.AddComponent<BreakableCover>();
        Part(root.transform, "Wooden body", PrimitiveType.Cube, Vector3.up * 0.65f, new Vector3(1.2f, 1.3f, 1.2f), wood);
        for (int side = -1; side <= 1; side += 2)
        {
            for (int row = 0; row < 2; row++)
            {
                Part(root.transform, "Frame", PrimitiveType.Cube, new Vector3(0, row == 0 ? 0.15f : 1.15f, side * 0.62f), new Vector3(1.25f, 0.12f, 0.08f), trim);
                Part(root.transform, "Side frame", PrimitiveType.Cube, new Vector3(side * 0.62f, row == 0 ? 0.15f : 1.15f, 0), new Vector3(0.08f, 0.12f, 1.25f), trim);
            }
            GameObject brace = Part(root.transform, "Diagonal brace", PrimitiveType.Cube, new Vector3(0, 0.65f, side * 0.63f), new Vector3(0.12f, 1.45f, 0.08f), trim);
            brace.transform.localRotation = Quaternion.Euler(0, 0, 43f);
        }
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab;
    }

    private static GameObject ArenaBarrier(Material material)
    {
        string path = TileFolder + "/HellArenaBarrier.prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing;
        var root = new GameObject("Hell Arena Barrier");
        root.tag = "Wall";
        BoxCollider collider = root.AddComponent<BoxCollider>();
        collider.center = Vector3.up * 1.1f;
        collider.size = new Vector3(1f, 2.2f, 0.28f);
        for (int i = 0; i < 5; i++)
            Part(root.transform, "Sealing bar", PrimitiveType.Cube, new Vector3((i - 2) * 0.23f, 1.1f, 0),
                new Vector3(0.05f, 2.2f, 0.08f), material);
        root.SetActive(false);
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab;
    }

    private static List<ObjectList> Tiles(List<ObjectList> source, Material material)
    {
        var result = new List<ObjectList>();
        foreach (ObjectList entry in source)
        {
            if (entry.gameObject == null) continue;
            string path = TileFolder + "/Hell" + entry.gameObject.name.Replace(" ", "") + ".prefab";
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(entry.gameObject);
                foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>()) renderer.sharedMaterial = material;
                prefab = PrefabUtility.SaveAsPrefabAsset(instance, path);
                UnityEngine.Object.DestroyImmediate(instance);
            }
            result.Add(new ObjectList { gameObject = prefab, name = entry.name });
        }
        return result;
    }

    private static EnemyProjectile CreateShot(Material material)
    {
        string path = EnemyFolder + "/EmberBolt.prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing.GetComponent<EnemyProjectile>();
        GameObject root = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        root.name = "Ember Bolt";
        root.transform.localScale = Vector3.one * 0.3f;
        root.GetComponent<Renderer>().sharedMaterial = material;
        root.GetComponent<SphereCollider>().isTrigger = true;
        root.AddComponent<EnemyProjectile>();
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab.GetComponent<EnemyProjectile>();
    }

    private static GameObject Monster(string name, int kind, Material skin, Material trim, Material ember, EnemyProjectile shot)
    {
        string path = EnemyFolder + "/" + name + ".prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing;
        var root = new GameObject(name);
        Rigidbody body = root.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.isKinematic = true;
        CapsuleCollider collider = root.AddComponent<CapsuleCollider>();
        collider.radius = kind == 0 ? 0.25f : kind == 1 ? 0.4f : kind == 2 ? 0.27f : 0.45f;
        collider.height = kind == 0 ? 0.8f : kind == 3 ? 1.8f : 1.4f;
        collider.center = Vector3.up * collider.height * 0.5f;
        collider.isTrigger = true;
        QaEnemy health = root.AddComponent<QaEnemy>();
        SetFloat(health, "health", new[] { 2f, 7f, 3f, 16f }[kind]);
        EnemyBrain brain = root.AddComponent<EnemyBrain>();
        SetFloat(brain, "moveSpeed", new[] { 3.2f, 1.35f, 1.8f, 1.5f }[kind]);
        SetFloat(brain, "attackRange", new[] { 0.9f, 1.35f, 6f, 2f }[kind]);
        SetFloat(brain, "attackDamage", new[] { 0.6f, 1.5f, 0.9f, 2f }[kind]);
        SetFloat(brain, "coverDamage", new[] { 1f, 3f, 2f, 6f }[kind]);
        SetFloat(brain, "windupTime", new[] { 0.25f, 0.85f, 0.65f, 1f }[kind]);
        SetFloat(brain, "cooldownTime", new[] { 0.7f, 1.25f, 1.6f, 1.5f }[kind]);
        SetFloat(brain, "aggroRange", kind == 2 ? 8f : 7f);
        SetFloat(brain, "leashPadding", 3f);
        var brainData = new SerializedObject(brain);
        brainData.FindProperty("attackType").enumValueIndex = kind == 2 ? 1 : 0;
        brainData.FindProperty("projectilePrefab").objectReferenceValue = kind == 2 ? shot : null;
        brainData.ApplyModifiedPropertiesWithoutUndo();
        BuildMonsterModel(root.transform, kind, skin, trim, ember);
        var warning = new GameObject("Attack warning");
        warning.transform.SetParent(root.transform, false);
        LineRenderer line = warning.AddComponent<LineRenderer>();
        line.sharedMaterial = ember;
        line.useWorldSpace = false;
        line.loop = true;
        line.widthMultiplier = 0.045f;
        line.positionCount = 32;
        float radius = new[] { 0.9f, 1.35f, 0.45f, 2f }[kind];
        for (int i = 0; i < 32; i++) line.SetPosition(i, new Vector3(Mathf.Cos(i * Mathf.PI / 16f) * radius, 0.14f, Mathf.Sin(i * Mathf.PI / 16f) * radius));
        Set(brain, "attackIndicator", warning);
        warning.SetActive(false);
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab;
    }

    private static void BuildMonsterModel(Transform root, int kind, Material skin, Material trim, Material ember)
    {
        if (kind == 0)
        {
            Part(root, "Imp body", PrimitiveType.Capsule, new Vector3(0, 0.4f, 0), new Vector3(0.45f, 0.4f, 0.45f), skin);
            Part(root, "Imp head", PrimitiveType.Sphere, new Vector3(0, 0.78f, 0.03f), Vector3.one * 0.35f, skin);
        }
        else if (kind == 2)
        {
            Part(root, "Robed body", PrimitiveType.Cylinder, new Vector3(0, 0.55f, 0), new Vector3(0.55f, 0.5f, 0.55f), skin);
            Part(root, "Hood", PrimitiveType.Sphere, new Vector3(0, 1.15f, 0), Vector3.one * 0.5f, skin);
            Part(root, "Staff", PrimitiveType.Cylinder, new Vector3(0.4f, 0.8f, 0.1f), new Vector3(0.055f, 0.7f, 0.055f), trim);
            Part(root, "Ember orb", PrimitiveType.Sphere, new Vector3(0.4f, 1.5f, 0.1f), Vector3.one * 0.25f, ember);
        }
        else
        {
            float scale = kind == 3 ? 1.2f : 1f;
            Part(root, "Armored torso", PrimitiveType.Cube, Vector3.up * (0.65f * scale), new Vector3(0.8f, 0.9f, 0.55f) * scale, skin);
            Part(root, "Head", PrimitiveType.Sphere, Vector3.up * (1.25f * scale), Vector3.one * (0.43f * scale), trim);
            for (int side = -1; side <= 1; side += 2)
                Part(root, "Shoulder", PrimitiveType.Cube, new Vector3(side * 0.5f, 0.96f, 0) * scale, Vector3.one * (0.4f * scale), skin);
            if (kind == 3) Part(root, "Warden blade", PrimitiveType.Cube, new Vector3(0.8f, 0.85f, 0.15f), new Vector3(0.12f, 1.3f, 0.35f), trim);
        }
        if (kind != 2)
        {
            float height = kind == 0 ? 1f : kind == 1 ? 1.55f : 1.9f;
            for (int side = -1; side <= 1; side += 2)
            {
                GameObject horn = Part(root, "Horn", PrimitiveType.Cylinder, new Vector3(side * 0.17f, height, 0), new Vector3(0.09f, 0.2f, 0.09f), trim);
                horn.transform.localRotation = Quaternion.Euler(0, 0, side * -25f);
            }
        }
        for (int side = -1; side <= 1; side += 2)
            Part(root, "Glowing eye", PrimitiveType.Cube, new Vector3(side * 0.09f, kind == 0 ? 0.8f : kind == 3 ? 1.53f : 1.23f, 0.22f), new Vector3(0.07f, 0.04f, 0.05f), ember);
    }

    private static GameObject Sigil(Material stone, Material ember)
    {
        string path = TileFolder + "/HellSigil.prefab";
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (existing != null) return existing;
        var root = new GameObject("Infernal sigil");
        root.transform.position = Vector3.up * 0.12f;
        Part(root.transform, "Stone seal", PrimitiveType.Cylinder, Vector3.zero, new Vector3(1.8f, 0.012f, 1.8f), stone);
        for (int i = 0; i < 5; i++)
        {
            Vector3 from = new Vector3(Mathf.Sin(i * Mathf.PI * 0.4f), 0, Mathf.Cos(i * Mathf.PI * 0.4f)) * 0.75f;
            Vector3 to = new Vector3(Mathf.Sin((i + 2) * Mathf.PI * 0.4f), 0, Mathf.Cos((i + 2) * Mathf.PI * 0.4f)) * 0.75f;
            GameObject stroke = Part(root.transform, "Sigil stroke", PrimitiveType.Cube, (from + to) * 0.5f + Vector3.up * 0.025f, new Vector3(0.035f, 0.02f, (to - from).magnitude), ember);
            stroke.transform.localRotation = Quaternion.LookRotation(to - from);
        }
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab;
    }

    private static GameObject Part(Transform root, string name, PrimitiveType shape, Vector3 position, Vector3 scale, Material material)
    {
        GameObject part = GameObject.CreatePrimitive(shape);
        UnityEngine.Object.DestroyImmediate(part.GetComponent<Collider>());
        part.name = name;
        part.transform.SetParent(root, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().sharedMaterial = material;
        return part;
    }

    private static void Set(UnityEngine.Object target, string field, UnityEngine.Object value)
    {
        var data = new SerializedObject(target);
        data.FindProperty(field).objectReferenceValue = value;
        data.ApplyModifiedPropertiesWithoutUndo();
    }

    private static bool Missing(UnityEngine.Object target, string field)
    {
        return new SerializedObject(target).FindProperty(field).objectReferenceValue == null;
    }

    private static void SetFloat(UnityEngine.Object target, string field, float value)
    {
        var data = new SerializedObject(target);
        data.FindProperty(field).floatValue = value;
        data.ApplyModifiedPropertiesWithoutUndo();
    }
}
