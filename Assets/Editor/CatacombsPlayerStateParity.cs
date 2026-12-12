using System;
using System.IO;
using UnityEditor;
using UnityEngine;

// -executeMethod CatacombsPlayerStateParity.Check -parityIn <file from Training/player_state_parity.py>:
// CatacombsPlayerState.Summarize must give Training/player_state.py's states for the same rounds.
public static class CatacombsPlayerStateParity
{
    [Serializable] private sealed class Case { public int window; public CatacombsRound[] rounds; public float[] state; }
    [Serializable] private sealed class Fixture { public string[] features; public Case[] cases; }

    public static void Check()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-parityIn");
        Fixture fixture = JsonUtility.FromJson<Fixture>(File.ReadAllText(args[index + 1]));

        if (string.Join(",", fixture.features) != string.Join(",", CatacombsPlayerState.Features)
            || CatacombsPlayerState.Features.Length != CatacombsPlayerState.Size)
            throw new InvalidOperationException("Feature lists differ: Python " + string.Join(",", fixture.features)
                + " / C# " + string.Join(",", CatacombsPlayerState.Features));

        float worst = 0f;
        for (int c = 0; c < fixture.cases.Length; c++)
        {
            Case test = fixture.cases[c];
            float[] state = CatacombsPlayerState.Summarize(test.rounds, test.window);
            if (state.Length != test.state.Length)
                throw new InvalidOperationException($"Case {c}: {state.Length} values, Python has {test.state.Length}");
            for (int i = 0; i < state.Length; i++)
            {
                float error = Mathf.Abs(state[i] - test.state[i]);
                worst = Mathf.Max(worst, error);
                if (error > 1e-4f)
                    throw new InvalidOperationException($"Case {c}, {CatacombsPlayerState.Features[i]}: C# {state[i]}, Python {test.state[i]}");
            }
        }
        Debug.Log($"PLAYER STATE PARITY PASS: {fixture.cases.Length} cases, {CatacombsPlayerState.Size} features, worst difference {worst:g3}");
    }
}
