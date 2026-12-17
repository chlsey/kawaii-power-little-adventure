#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Plays the whole PCG tour with a bot in Play Mode and logs every round, then exits the Editor.
//   Unity.exe -batchmode -projectPath <project> -executeMethod PcgTourDemoVerification.Run
//     [-tourPlayer fast|slow|alternate] [-tourSpeed 50] [-tourOutput Logs/pcg-tour/fast]
//     [-tourLevel 1 -tourRounds 8] (one level: 0 Cathedral, 1 Caves, 2 Catacombs, 3 Hell) -logFile <log>
// Do not pass -quit: the method enters Play Mode. It first checks a keyboard round can start and be abandoned
// without adding history (no step was played) and that Restart clears the tour, then plays every round.
public sealed class PcgTourDemoVerification : MonoBehaviour
{
    private const string Pending = "PcgTourDemoVerification.Pending";
    private PcgTourDemo tour;
    private string output, player;
    private float speed;
    private bool finished;

    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Dec17FinalDemo.unity", OpenSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartInPlayMode()
    {
        if (!SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        new GameObject("PCG tour verification").AddComponent<PcgTourDemoVerification>();
    }

    private void Start()
    {
        try
        {
            tour = FindFirstObjectByType<PcgTourDemo>();
            if (tour == null) throw new InvalidOperationException("No PcgTourDemo in the scene.");
            player = Argument("-tourPlayer", "alternate");
            speed = float.Parse(Argument("-tourSpeed", "50"));
            output = Path.GetFullPath(Argument("-tourOutput", "Logs/pcg-tour/" + player));
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "rounds.jsonl"), "");

            if (!tour.StartRound(PcgTourDemo.PlayerMode.Keyboard)) throw new InvalidOperationException("Keyboard round did not start: " + tour.Message);
            tour.AbandonRound();
            if (tour.History.Count != 0 || tour.RoundIndex != 0) throw new InvalidOperationException("An abandoned round with no steps was recorded.");
            tour.RestartTour();
            int level = int.Parse(Argument("-tourLevel", "-1"));
            if (level >= 0 && !tour.ConfigureTour(level, int.Parse(Argument("-tourRounds", "10"))))
                throw new InvalidOperationException("Could not set the tour to level " + level);
            Debug.Log("PCG TOUR CHECK keyboard start/abandon/restart ok");

            tour.SetBotSpeed(speed);
            tour.RoundFinished += Log;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }
        catch (Exception e) { Fail(e); }
    }

    private void Update()
    {
        if (finished || tour == null || tour.IsPlaying) return;
        if (tour.IsDone)
        {
            finished = true;
            Debug.Log($"PCG TOUR COMPLETE {tour.History.Count} rounds, log {output}");
            EditorApplication.Exit(0);
            return;
        }
        PcgTourDemo.PlayerMode mode = player == "fast" ? PcgTourDemo.PlayerMode.FastBot :
            player == "slow" ? PcgTourDemo.PlayerMode.SlowBot :
            tour.RoundIndex % 2 == 0 ? PcgTourDemo.PlayerMode.FastBot : PcgTourDemo.PlayerMode.SlowBot;
        if (!tour.StartRound(mode))
        {
            Debug.LogWarning("PCG TOUR ROUND FAILED TO START: " + tour.Message);
            if (++startFailures >= 3) Fail(new InvalidOperationException("Three rounds in a row failed to start."));
        }
        else startFailures = 0;
    }

    private int startFailures;

    private void Log(PcgTourDemo.RoundRecord record)
    {
        string line = JsonUtility.ToJson(record);
        File.AppendAllText(Path.Combine(output, "rounds.jsonl"), line + Environment.NewLine);
        Debug.Log($"PCG TOUR ROUND {record.index} {record.level} {record.mode} {record.outcome} damage {record.damage:0.#} " +
                  $"kills {record.kills} steps {record.steps} | {record.settings}");
    }

    private void Fail(Exception e)
    {
        finished = true;
        Debug.LogException(e);
        EditorApplication.Exit(1);
    }

    private static string Argument(string name, string fallback)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }
}
#endif
