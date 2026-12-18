using System;
using System.IO;
using UnityEngine;

// Headless replay uses the actual demo, including its ONNX assets and cross-level history.
// Each session starts a new player. A single-level session uses the same schedule as One level.
public sealed class PcgTourBatch : MonoBehaviour
{
    [Serializable] private sealed class Suite { public Session[] sessions; }
    [Serializable] private sealed class Session
    {
        public int id, level;
        public int[] seeds;
        public float reaction, speed;
        public float[] action;
        public bool candidate;
    }

    [Serializable] private sealed class Prediction { public float[] state, outputs; }

    // Checkpoints can be tested before importing them into the demo. Only the 20 floats cross
    // the inference boundary. Interactive play and release tests always use the scene assets.
    private float[] Predict()
    {
        string request = output + ".request";
        string response = output + ".response";
        File.WriteAllText(request + ".tmp", JsonUtility.ToJson(new Prediction { state = tour.BatchObservation() }));
        File.Move(request + ".tmp", request);
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(response))
        {
            if (timeout.Elapsed.TotalSeconds > 60) throw new TimeoutException("Candidate inference");
            System.Threading.Thread.Sleep(2);
        }
        string text;
        while (true)
        {
            try
            {
                text = File.ReadAllText(response);
                File.Delete(response);
                break;
            }
            catch (IOException) when (timeout.Elapsed.TotalSeconds < 60)
            {
                // On Windows a newly renamed file may remain locked by the producer briefly.
                System.Threading.Thread.Sleep(5);
            }
        }
        var values = JsonUtility.FromJson<Prediction>(text).outputs;
        if (values == null || values.Length == 0) throw new InvalidDataException("Missing decision");
        return values;
    }

    private Session[] sessions;
    private PcgTourDemo tour;
    private string output;
    private int index = -1;
    private bool stopping;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Launch()
    {
        if (!Application.isBatchMode) return;
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-tourBatch");
        if (i < 0) return;
        try
        {
            string path = Path.GetFullPath(args[i + 1]);
            var runner = new GameObject("PCG batch").AddComponent<PcgTourBatch>();
            runner.tour = FindFirstObjectByType<PcgTourDemo>();
            runner.sessions = JsonUtility.FromJson<Suite>(File.ReadAllText(path)).sessions;
            runner.output = Path.ChangeExtension(path, ".jsonl");
            using (File.Open(runner.output, FileMode.CreateNew, FileAccess.Write)) { }
            runner.tour.RoundFinished += runner.Log;
            runner.tour.SetBotSpeed(80);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }
        catch (Exception e) { Debug.LogException(e); Application.Quit(1); }
    }

    private void Update()
    {
        if (stopping || tour.IsPlaying) return;
        try
        {
            if (index < 0 || tour.IsDone)
            {
                if (++index == sessions.Length)
                {
                    stopping = true;
                    Application.Quit(0);
                    return;
                }
                tour.RestartTour();
                Session next = sessions[index];
                if (!tour.ConfigureTour(next.level, next.seeds.Length) || tour.TotalRounds != next.seeds.Length)
                    throw new InvalidOperationException("Invalid tour schedule");
            }
            Session current = sessions[index];
            if (tour.CurrentLevel.model == null) throw new InvalidOperationException("Missing tour model");
            var profile = (current.reaction, current.speed);
            float[] action = current.action is { Length: > 0 } ? current.action : null;
            if (current.candidate) action = Predict();
            if (!tour.StartRound(PcgTourDemo.PlayerMode.FastBot, current.seeds[tour.RoundIndex], profile, action))
                throw new InvalidOperationException(tour.Message);
        }
        catch (Exception e) { stopping = true; Debug.LogException(e); Application.Quit(1); }
    }

    private void Log(PcgTourDemo.RoundRecord record)
    {
        record.session = sessions[index].id;
        record.mode = "QA profile";
        File.AppendAllText(output, JsonUtility.ToJson(record) + Environment.NewLine);
    }
}
