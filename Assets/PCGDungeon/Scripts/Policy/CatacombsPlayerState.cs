using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// What one played Catacombs level says about the player. Skip levels where the player took no step.
[Serializable]
public struct CatacombsRound
{
    // Distance moved per step as a fraction of full speed: (distance per second) / player move speed.
    public float MoveRate;
    public float Damage;
    // Enemy attack windups started against the player (an enemy entering its Attack state).
    public int EnemyAttacks;
    public bool Cleared;

    public CatacombsRound(float moveRate, float damage, int enemyAttacks, bool cleared)
    {
        MoveRate = moveRate;
        Damage = damage;
        EnemyAttacks = enemyAttacks;
        Cleared = cleared;
    }
}

// The Catacombs PCG model's observation: a summary of the player's last rounds, four values in [-1, 1].
// Must stay identical to Training/player_state.py `summarize`.
//   0 move rate   median of the rounds' move rates
//   1 hit rate    total damage / total enemy attacks started
//   2 clear rate  share of rounds that reached the exit
//   3 history     rounds available / window
// A feature with no data is 0; history tells the model how far to trust the others.
public sealed class CatacombsPlayerState
{
    public const int Size = 4;
    // The window the shipped model was trained with (`history_rounds` in Training/pcg-catacombs.yaml).
    public const int DefaultWindow = 4;

    private readonly List<CatacombsRound> rounds = new List<CatacombsRound>();

    public CatacombsPlayerState(int window = DefaultWindow)
    {
        Window = window;
    }

    public int Window { get; }
    public IReadOnlyList<CatacombsRound> Rounds => rounds;

    public void Record(CatacombsRound round) => rounds.Add(round);

    public void Clear() => rounds.Clear();

    public float[] Observe() => Summarize(rounds, Window);

    public static float[] Summarize(IReadOnlyList<CatacombsRound> rounds, int window)
    {
        var recent = window > 0 ? rounds.Skip(Mathf.Max(0, rounds.Count - window)).ToList() : new List<CatacombsRound>();

        float? move = recent.Count > 0 ? Median(recent.Select(r => r.MoveRate).ToList()) : (float?)null;
        int attacks = recent.Sum(r => r.EnemyAttacks);
        float? hit = attacks > 0 ? recent.Sum(r => r.Damage) / attacks : (float?)null;
        float? clear = recent.Count > 0 ? recent.Count(r => r.Cleared) / (float)recent.Count : (float?)null;
        float history = window > 0 ? recent.Count / (float)window : 0f;

        return new[] { Unit(move), Unit(hit), Unit(clear), Unit(history) };
    }

    // [0, 1] -> [-1, 1]; unknown -> 0.
    private static float Unit(float? value)
    {
        return value.HasValue ? 2f * Mathf.Clamp01(value.Value) - 1f : 0f;
    }

    // Python's statistics.median: the mean of the middle two for an even count.
    private static float Median(List<float> values)
    {
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2f;
    }
}
