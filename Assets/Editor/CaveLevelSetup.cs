using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Rebuilds only the separate Cave assets/scene. Cathedral assets are read-only inputs.
public static class CaveLevelSetup
{
    public const string ScenePath = "Assets/Scenes/CavesQaTraining.unity";
    public const string SettingsPath = "Assets/PCGDungeon/Settings/CavesSettings.asset";

    [MenuItem("Tools/Dungeon/Create or refresh Caves QA level")]
    public static void Create()
    {
        if (EditorApplication.isPlaying) throw new InvalidOperationException("Exit Play Mode first.");
        SceneSetup[] previous = EditorSceneManager.GetSceneManagerSetup();
        foreach (Scene scene in GetOpenScenes())
            if (scene.isDirty) throw new InvalidOperationException("Save open scenes before rebuilding the Caves scene.");
        try
        {
            GenerationSettings source = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/Settings.asset");
            GenerationSettings settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(SettingsPath);
            if (settings == null)
            {
                settings = UnityEngine.Object.Instantiate(source);
                settings.generation.caves = new CaveParameters();
                settings.name = "CavesSettings";
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            Data data = settings.generation;
            data.dungeonType = DungeonType.Caves;
            const string enemies = "Assets/PCGDungeon/Prefabs/Enemies/Hell/";
            if (data.caves.GuardPrefab == null)
                data.caves.GuardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(enemies + "EmberCaster.prefab");
            if (data.caves.WardenPrefab == null)
                data.caves.WardenPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(enemies + "HellWarden.prefab");
            data.areaWidth = data.areaHeight = 64;
            data.puzzleRoomCount = 0;
            data.caveFloorMaterial = Material("CaveEarth", new Color(0.30f, 0.25f, 0.19f));
            data.caveRockMaterial = Material("CaveBasalt", new Color(0.27f, 0.26f, 0.29f));
            data.caveLavaMaterial = Material("CaveLava", new Color(1f, 0.19f, 0.015f));
            data.caveWoodMaterial = Material("CaveBridgeWood", new Color(0.38f, 0.21f, 0.09f));
            EditorUtility.SetDirty(settings);
            EditorSceneManager.OpenScene("Assets/Scenes/PcgModelDemo.unity", OpenSceneMode.Single);
            Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
            Set(generator, "generationSettings", settings);
            PcgPolicyRunner policy = UnityEngine.Object.FindFirstObjectByType<PcgPolicyRunner>();
            Set(policy, "generationSettings", settings);
            var policyData = new SerializedObject(policy);
            policyData.FindProperty("mode").enumValueIndex = (int)PcgPolicyRunner.PolicyMode.Random;
            policyData.FindProperty("parametersMode").enumValueIndex = (int)PcgPolicyRunner.PolicyParameters.CaveProfile;
            policyData.ApplyModifiedPropertiesWithoutUndo();
            Set(policy.GetComponent<Kcccr.UnityReinforcementLearning.RlModelRunner>(), "modelAsset",
                AssetDatabase.LoadMainAssetAtPath("Assets/DemoModels/PCGCaves/pcg_caves.onnx"));
            PcgDungeonManager manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
            // The adapter reads PcgDungeonManager from its own GameObject, so it needs no reference.
            if (manager.GetComponent<DungeonQaAdapter>() == null) manager.gameObject.AddComponent<DungeonQaAdapter>();
            Camera camera = Camera.main;
            if (camera.GetComponent<DungeonCamera>() == null) camera.gameObject.AddComponent<DungeonCamera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.orthographic = true;
            camera.orthographicSize = 8f;
            camera.backgroundColor = new Color(0.035f, 0.025f, 0.025f);
            Light sun = UnityEngine.Object.FindFirstObjectByType<Light>();
            sun.color = new Color(1f, 0.83f, 0.64f);
            sun.intensity = 1.1f;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.4f, 0.37f, 0.35f);
            RenderSettings.fog = false;
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("Caves QA scene created: " + ScenePath + " (QA TCP port 8800, Tab keyboard, R regenerate).");
        }
        finally
        {
            if (Array.Exists(previous, scene => scene.isLoaded && scene.isActive))
                EditorSceneManager.RestoreSceneManagerSetup(previous);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
    }

    private static System.Collections.Generic.IEnumerable<Scene> GetOpenScenes()
    {
        for (int i = 0; i < SceneManager.sceneCount; i++) yield return SceneManager.GetSceneAt(i);
    }

    private static Material Material(string name, Color color)
    {
        const string folder = "Assets/PCGDungeon/Materials/Caves";
        Directory.CreateDirectory(folder);
        AssetDatabase.Refresh();
        string path = folder + "/" + name + ".mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.color = color;
        material.SetFloat("_Smoothness", name == "CaveLava" ? 0.3f : 0.05f);
        if (name == "CaveLava")
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", new Color(2f, 0.24f, 0.01f));
        }
        EditorUtility.SetDirty(material);
        return material;
    }

    public static void Set(UnityEngine.Object component, string field, UnityEngine.Object value)
    {
        var data = new SerializedObject(component);
        data.FindProperty(field).objectReferenceValue = value;
        data.ApplyModifiedPropertiesWithoutUndo();
    }
}
