using System;
using Kcccr.UnityReinforcementLearning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Builds Assets/Scenes/Dec17FinalDemo.unity from the generation scene: the tour controller, one model runner per
// trained level and the QA agent's movement model. Menu: Tools/PCG Tour Demo/Create Scene, or batch
// -executeMethod PcgTourDemoSetup.Create.
public static class PcgTourDemoSetup
{
    public const string ScenePath = "Assets/Scenes/Dec17FinalDemo.unity";
    private const string SourceScene = "Assets/Scenes/InitialGenerationScene.unity";
    private const string Settings = "Assets/PCGDungeon/Settings/";
    private const string Models = "Assets/DemoModels/";

    [MenuItem("Tools/PCG Tour Demo/Create Scene")]
    public static void Create()
    {
        var scene = EditorSceneManager.OpenScene(SourceScene, OpenSceneMode.Single);
        var manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
        var generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
        if (manager == null || generator == null)
            throw new InvalidOperationException(SourceScene + " needs a PcgDungeonManager and a Generator.");
        var managerProperties = new SerializedObject(manager);
        managerProperties.FindProperty("generateOnStart").boolValue = false;
        managerProperties.ApplyModifiedPropertiesWithoutUndo();
        // The source scene ships the manager disabled; keyboard play is stepped from its Update.
        manager.enabled = true;

        var root = new GameObject("PCG Tour Demo");
        var tour = root.AddComponent<PcgTourDemo>();
        var properties = new SerializedObject(tour);
        properties.FindProperty("manager").objectReferenceValue = manager;
        properties.FindProperty("generator").objectReferenceValue = generator;
        properties.FindProperty("waypointModel").objectReferenceValue =
            Runner(root, "QA agent movement model", Models + "QAFullGameplay/cathedral_waypoint_mean.onnx");
        var levels = properties.FindProperty("levels");
        levels.arraySize = 4;
        Level(levels.GetArrayElementAtIndex(0), DungeonType.Cathedral, Settings + "Settings.asset",
            Runner(root, "Cathedral PCG model", Models + "PCGCathedralPhase2/pcg_cathedral_phase2.onnx"), "the Cathedral phase 2 model");
        Level(levels.GetArrayElementAtIndex(1), DungeonType.Caves, Settings + "CavesSettings.asset",
            Runner(root, "Caves PCG model", Models + "PCGCavesProfile/pcg_caves_profile.onnx"), "the player-profile Caves model");
        Level(levels.GetArrayElementAtIndex(2), DungeonType.Catacombs, Settings + "Settings.asset",
            Runner(root, "Catacombs PCG model", Models + "PCGCatacombsBand/pcg_catacombs_band.onnx"), "the Catacombs per-player band model");
        Level(levels.GetArrayElementAtIndex(3), DungeonType.Hell, Settings + "HellGenerationSettings.asset",
            Runner(root, "Hell PCG model", Models + "PCGHellBandit/pcg_hell_bandit.onnx"), "the final Hell model (contextual bandit)");
        properties.ApplyModifiedPropertiesWithoutUndo();

        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("PCG TOUR SCENE CREATED " + ScenePath);
    }

    private static RlModelRunner Runner(GameObject root, string name, string modelPath)
    {
        var asset = AssetDatabase.LoadMainAssetAtPath(modelPath);
        if (asset == null) throw new InvalidOperationException("Cannot load the model at " + modelPath);
        var child = new GameObject(name);
        child.transform.SetParent(root.transform, false);
        var runner = child.AddComponent<RlModelRunner>();
        var properties = new SerializedObject(runner);
        properties.FindProperty("modelAsset").objectReferenceValue = asset;
        properties.ApplyModifiedPropertiesWithoutUndo();
        return runner;
    }

    private static void Level(SerializedProperty level, DungeonType type, string settingsPath, RlModelRunner model, string modelName)
    {
        var settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>(settingsPath);
        if (settings == null) throw new InvalidOperationException("Cannot load " + settingsPath);
        level.FindPropertyRelative("type").enumValueIndex = Array.IndexOf(Enum.GetValues(typeof(DungeonType)), type);
        level.FindPropertyRelative("settings").objectReferenceValue = settings;
        level.FindPropertyRelative("model").objectReferenceValue = model;
        level.FindPropertyRelative("modelName").stringValue = modelName;
    }
}
