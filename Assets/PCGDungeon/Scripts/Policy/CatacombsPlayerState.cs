using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Where a player died, for the state's death-place shares.
public enum CatacombsDeathPlace { None, Room, Arena, Hallway, Puzzle, Exit }

// What one played Catacombs level says about the player. Skip levels where the player took no step.
// Counts with no opportunity (no chests, no puzzle rooms) stay 0.
[Serializable]
public struct CatacombsRound
{
    // Distance moved per step as a fraction of full speed: (distance per second) / player move speed.
    public float MoveRate;
    public float Damage;
    // Summed damage of the enemy attacks started against the player (EnemyBrain.AttackDamage when an enemy
    // enters its Attack state), melee or shot.
    public float DamageThreatened;
    public int Kills;
    // Enemies that chased or attacked the player at least once.
    public int EnemiesEngaged;
    // Enemies the player had in sight at least once.
    public int EnemiesSeen;
    public int RoomsVisited;
    public int Rooms;
    public int ChestsOpened;
    public int Chests;
    // Shortest route from the spawn through the objectives in the order reached (keys, then the exit), and
    // the distance walked until the last of them.
    public float PathShortest;
    public float PathWalked;
    public float PuzzleParSeconds;
    // Time spent locked in puzzle rooms, solved or not.
    public float PuzzleSeconds;
    // Health left at the end as a fraction of max health.
    public float HealthLeft;
    // Pickups other than exit keys, and the pickups available (chest contents included).
    public int ItemsCollected;
    public int Items;
    public int ArenasEntered;
    public int ArenasCleared;
    public CatacombsDeathPlace DeathPlace;
    public bool Cleared;
}

// The Catacombs PCG model's observation: a summary of the player's last rounds, Size values in [-1, 1].
// Must stay identical to Training/player_state.py `summarize` (feature list and meaning documented there).
// Rates are pooled over the window and map [0, 1] to [-1, 1]; trends are differences already in [-1, 1].
// A feature with no data is 0; history tells the model how far to trust the others.
public sealed class CatacombsPlayerState
{
    public static readonly string[] Features =
    {
        "move_rate", "hit_rate", "kill_rate", "fight_rate", "exploration", "chest_rate", "path_efficiency",
        "puzzle_speed", "health_at_exit", "item_use", "arena_clear",
        "death_arena", "death_hallway", "death_puzzle", "death_exit",
        "clear_rate", "trend_hit", "trend_kill", "trend_clear", "history",
    };
    public const int Size = 20;
    // The window the model is trained with (`history_rounds` in Training/pcg-catacombs-phase1.yaml).
    public const int DefaultWindow = 4;

    private static readonly CatacombsDeathPlace[] DeathPlaces =
        { CatacombsDeathPlace.Arena, CatacombsDeathPlace.Hallway, CatacombsDeathPlace.Puzzle, CatacombsDeathPlace.Exit };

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

        var deaths = recent.Where(r => r.DeathPlace != CatacombsDeathPlace.None).Select(r => r.DeathPlace).ToList();
        var rates = new List<float?>
        {
            recent.Count > 0 ? Median(recent.Select(r => r.MoveRate).ToList()) : (float?)null,
            HitRate(recent),
            KillRate(recent),
            Pooled(recent, r => r.EnemiesEngaged, r => r.EnemiesSeen),
            Mean(recent.Where(r => r.Rooms > 0).Select(r => r.RoomsVisited / (float)r.Rooms)),
            Pooled(recent, r => r.ChestsOpened, r => r.Chests),
            Pooled(recent, r => r.PathShortest, r => r.PathWalked),
            Pooled(recent, r => r.PuzzleParSeconds, r => r.PuzzleSeconds),
            Mean(recent.Where(r => r.Cleared).Select(r => r.HealthLeft)),
            Pooled(recent, r => r.ItemsCollected, r => r.Items),
            Pooled(recent, r => r.ArenasCleared, r => r.ArenasEntered),
        };
        foreach (CatacombsDeathPlace place in DeathPlaces)
            rates.Add(deaths.Count > 0 ? deaths.Count(d => d == place) / (float)deaths.Count : (float?)null);
        rates.Add(ClearRate(recent));

        var state = rates.Select(Unit).ToList();
        state.Add(Trend(recent, HitRate, false));
        state.Add(Trend(recent, KillRate, true));
        state.Add(Trend(recent, ClearRate, true));
        state.Add(Unit(window > 0 ? recent.Count / (float)window : 0f));
        return state.ToArray();
    }

    private static float? HitRate(IReadOnlyList<CatacombsRound> rounds) => Pooled(rounds, r => r.Damage, r => r.DamageThreatened);
    private static float? KillRate(IReadOnlyList<CatacombsRound> rounds) => Pooled(rounds, r => r.Kills, r => r.EnemiesEngaged);
    private static float? ClearRate(IReadOnlyList<CatacombsRound> rounds) => Mean(rounds.Select(r => r.Cleared ? 1f : 0f));

    // Newer half minus older half (older minus newer when lower is better), clipped; 0 with fewer than two
    // rounds or a half without data. With an odd count the middle round joins the newer half.
    private static float Trend(List<CatacombsRound> rounds, Func<IReadOnlyList<CatacombsRound>, float?> rate, bool betterWhenHigher)
    {
        if (rounds.Count < 2) return 0f;
        int middle = rounds.Count / 2;
        float? older = rate(rounds.Take(middle).ToList());
        float? newer = rate(rounds.Skip(middle).ToList());
        if (!older.HasValue || !newer.HasValue) return 0f;
        float change = betterWhenHigher ? newer.Value - older.Value : older.Value - newer.Value;
        return Mathf.Clamp(change, -1f, 1f);
    }

    // A rate over the whole window; unknown without any opportunity.
    private static float? Pooled(IEnumerable<CatacombsRound> rounds, Func<CatacombsRound, float> numerator, Func<CatacombsRound, float> denominator)
    {
        float total = 0f, part = 0f;
        foreach (CatacombsRound round in rounds)
        {
            total += denominator(round);
            part += numerator(round);
        }
        return total > 0f ? part / total : (float?)null;
    }

    private static float? Mean(IEnumerable<float> values)
    {
        var list = values.ToList();
        return list.Count > 0 ? list.Average() : (float?)null;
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
