using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Batch entry point: -executeMethod PlayerConditionedDemoVerification.Run (without -quit).
public static class PlayerConditionedDemoVerification
{
    private const string Pending = "PlayerConditionedDemoVerification.Pending";
    private static int stage;
    private static int loggedStage = -1;
    private static double deadline;

    public static void Run()
    {
        var rounds = new List<CatacombsRound>();
        var fresh = new float[20]; fresh[19] = -1;
        Equal(CatacombsPlayerState.Summarize(rounds, 4), fresh);
        rounds.Add(new CatacombsRound { MoveRate = 0.5f, Damage = 2, DamageThreatened = 4, Cleared = true, HealthLeft = 0.8f });
        float[] observed = CatacombsPlayerState.Summarize(rounds, 4);
        Check(observed.Length == 20 && observed[0] == 0 && observed[1] == 0 && observed[15] == 1 && observed[19] == -0.5f, "Phase 1 encoding mismatch");
        Equal(CatacombsPolicyMapping.ExpandTrained(new[] { 0.1f, -0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f }),
            new[] { 0.1f, -0.2f, 0.3f, 0f, 0f, 0f, 0f, 0f, 0.4f, 0.5f, 0.6f, 0.7f });
        var saved = new PlayerConditionedDemo.Session();
        saved.rounds.Add(new PlayerConditionedDemo.Round { profile = rounds[0], cleared = true, state = fresh, action = new float[12], seed = 42 });
        var restored = JsonUtility.FromJson<PlayerConditionedDemo.Session>(JsonUtility.ToJson(saved));
        Check(restored.rounds.Count == 1 && restored.rounds[0].profile.DamageThreatened == 4, "Phase 1 profile serialization failed");
        Equal(restored.rounds[0].state, fresh);
        EditorSceneManager.OpenScene("Assets/Scenes/PlayerConditionedDemo.unity");
        var demo = UnityEngine.Object.FindFirstObjectByType<PlayerConditionedDemo>();
        Check(demo != null, "Demo component missing");
        var serialized = new SerializedObject(demo);
        Check(serialized.FindProperty("dungeonManager").objectReferenceValue != null, "Manager missing");
        Check(serialized.FindProperty("policyRunner").objectReferenceValue != null, "Policy missing");
        // Verification must not touch a human player's persistent session.
        serialized.FindProperty("persistStatistics").boolValue = false;
        serialized.ApplyModifiedPropertiesWithoutUndo();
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
            EditorApplication.isPaused = false;
            if (loggedStage != stage) { Debug.Log("DEMO VERIFICATION STAGE " + stage); loggedStage = stage; }
            if (deadline == 0) deadline = EditorApplication.timeSinceStartup + 90;
            Check(EditorApplication.timeSinceStartup < deadline, "Demo timed out");
            var manager = UnityEngine.Object.FindFirstObjectByType<PcgDungeonManager>();
            var demo = UnityEngine.Object.FindFirstObjectByType<PlayerConditionedDemo>();
            var policy = UnityEngine.Object.FindFirstObjectByType<CatacombsPolicyRunner>();
            if (manager == null || demo == null || policy == null) return;
            Check(manager.DemoControl, "Demo does not own manual controls");
            if (stage == 0)
            {
                if (!demo.IsPlaying && demo.Status == "Ready") return;
                Check(demo.IsPlaying, "Model did not start first round: " + demo.Status);
                Check(policy.LastObservation.Length == 20 && policy.LastObservation[19] == -1, "Wrong model observation");
                Check(policy.LastAction.Length == 12, "Model output expansion failed");
                Check(manager.GenerationSettings.generation.dungeonType == DungeonType.Catacombs, "Wrong level type");
                Check(UnityEngine.Object.FindObjectsByType<PlayerHud>(FindObjectsSortMode.None).Length == 0, "Legacy HUD overlaps the demo");
                Check(policy.Parameters.Catacombs.ArenaRoomCount > 0, "Phase 1 fresh player should receive an arena");
                Check(UnityEngine.Object.FindObjectsByType<BossRoomEncounter>(FindObjectsSortMode.None).Length > 0, "Arena generator was not connected");
                manager.RemoteControlActive = true; // deterministic controller steps during verification
                var player = manager.ActivePlayer;
                demo.StartNextRound();
                Check(manager.ActivePlayer == player, "Starting mid-round replaced the player");
                player.ApplyAction(new QaAction(1, 0, false, false, 0));
                player.ReportEnemyAttackStarted();
                player.ReportDamage(1);
                Check(player.DistanceMoved >= 0 && player.EnemyAttacksStarted == 1, "Movement/attack evidence missing");
                player.ReportExitReached();
                stage = 1;
            }
            else if (stage == 1)
            {
                if (demo.IsPlaying) return;
                Check(demo.RecordedRoundCount == 1 && policy.Player.Rounds.Count == 1, "Clear not recorded exactly once");
                Check(policy.Player.Observe()[15] == 1 && policy.Player.Observe()[19] == -0.5f, "Clear not in model history");
                demo.StartNextRound();
                Check(demo.IsPlaying, "Second generation failed: " + demo.Status);
                Check(policy.LastObservation[19] == -0.5f, "Second round did not use accumulated history");
                var player = manager.ActivePlayer;
                Check(player.Health == player.MaxHealth && player.EnemyAttacksStarted == 0, "Round did not reset health/evidence");
                player.ApplyAction(QaAction.Noop);
                player.ReportDamage(1000);
                stage = 2;
            }
            else if (stage == 2)
            {
                if (demo.IsPlaying) return;
                Check(demo.RecordedRoundCount == 2 && policy.Player.Rounds.Count == 2, "Death not recorded exactly once");
                Check(policy.Player.Observe()[15] == 0, "Clear rate should include death");
                demo.StartNextRound();
                Check(demo.IsPlaying && policy.LastObservation[19] == 0, "Third round missing cumulative history");
                manager.ActivePlayer.ApplyAction(QaAction.Noop);
                demo.AbandonRound();
                Check(demo.RecordedRoundCount == 3, "Abandoned round not recorded");
                demo.ResetSession();
                Check(demo.RecordedRoundCount == 0, "Session reset failed");
                Check(policy.Player.Observe()[19] == -1 && policy.Player.Observe().Length == 20, "Reset did not clear profile");
                Debug.Log("PLAYER CONDITIONED DEMO VERIFICATION PASSED: real ONNX, three rounds, clear/death/abandon, history and reset.");
                SessionState.SetBool(Pending, false);
                EditorApplication.Exit(0);
            }
        }
        catch (Exception e)
        {
            SessionState.SetBool(Pending, false);
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }
    private static void Equal(float[] actual, float[] expected)
    {
        Check(actual.Length == expected.Length, "Vector shape mismatch");
        for (int i = 0; i < actual.Length; i++) Check(Mathf.Abs(actual[i] - expected[i]) < 0.0001f, "Contract mismatch at " + i);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
