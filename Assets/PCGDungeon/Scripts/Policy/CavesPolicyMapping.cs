using System;
using UnityEngine;

// The player-profile Caves PCG policy contract (the same 20-feature player state as the Catacombs, Cathedral
// and Hell models). Each action value in [-1, 1] nudges one CaveParameters value around the Caves settings
// asset's, so an all-zero action reproduces the authored cave and no action can leave the ranges below.
// Keep this identical in training (Training/pcg_qa_loop.py, level "caves") and deployed inference.
// CavePolicyMapping (singular) is the separate decoder for the two-preference model in DemoModels/PCGCaves.
public static class CavesPolicyMapping
{
    // Action order. Append new entries; reordering breaks trained models.
    public const int LavaFlood = 0;
    public const int ChamberRadius = 1;
    public const int PathWidth = 2;
    public const int Bridges = 3;
    public const int EnemyCount = 4;
    public const int SwarmCount = 5;
    public const int SwarmSize = 6;
    public const int ImpWeight = 7;
    public const int BruteWeight = 8;
    public const int CasterWeight = 9;
    public const int EnemyWindupScale = 10;
    public const int LootCrates = 11;
    public const int LavaSplashChance = 12;
    public const int LavaSplashDamage = 13;
    public const int GuardCount = 14;
    public const int GuardHealth = 15;
    public const int GuardRadius = 16;
    public const int GuardArc = 17;
    public const int Wardens = 18;
    public const int ActionSize = 19;

    // The actions the deployed model outputs, in its output order. Must match `trained_actions` in the
    // Caves training config.
    public static readonly int[] TrainedActions =
        { LavaFlood, ChamberRadius, PathWidth, Bridges, EnemyCount, SwarmCount, SwarmSize, ImpWeight, BruteWeight,
          CasterWeight, EnemyWindupScale, LootCrates, LavaSplashChance, LavaSplashDamage,
          GuardCount, GuardHealth, GuardRadius, GuardArc, Wardens };

    private const float FloodScale = 0.35f;        // settings' share +- 0.35, kept in [0.2, 1]
    private const float ChamberScale = 1.5f;       // radius +- 1.5 tiles
    private const float BridgeScale = 2f;          // bridges +- 2
    private const float EnemyCountPower = 1f;      // enemy count x 2^a: 0.5x to 2x
    private const float SwarmCountScale = 2f;      // swarms +- 2
    private const float SwarmSizeScale = 2.5f;     // monsters per swarm +- 2.5
    private const float WindupScale = 0.4f;        // 0.6x to 1.4x
    private const float LootScale = 3f;            // chests +- 3
    private const float SplashChanceScale = 0.15f; // splash chance +- 0.15
    private const float SplashDamageScale = 0.5f;  // splash damage 0.5x to 1.5x

    public static PcgGenerationParameters Parameters(int seed, float[] action, GenerationSettings settings)
    {
        if (action == null || action.Length != ActionSize)
            throw new ArgumentException("Caves actions need " + ActionSize + " values");
        // The seeded encounter-area count the Caves have always used (PcgPolicyRunner, the QA evaluation).
        UnityEngine.Random.InitState(seed);
        int areas = UnityEngine.Random.Range(PcgPolicyMapping.MinRooms, PcgPolicyMapping.MaxRooms + 1);
        PcgGenerationParameters level = PcgPolicyMapping.Parameters(seed, areas, settings);
        level.Caves = Decode(action, settings.generation.caves);
        return level;
    }

    public static float[] ExpandTrained(float[] outputs)
    {
        if (outputs == null || (outputs.Length != GuardCount && outputs.Length != TrainedActions.Length))
            throw new ArgumentException("Expected 14 flooded cave outputs or 19 with guards.");
        var action = new float[ActionSize];
        for (int i = 0; i < outputs.Length; i++)
            action[TrainedActions[i]] = outputs[i];
        return action;
    }

    public static CaveParameters Decode(float[] action, CaveParameters baseline)
    {
        CaveParameters p = (baseline ?? new CaveParameters()).Copy();
        float flood = Clean(action[LavaFlood]);
        // A flooded baseline stays flooded (at least 0.2); an unflooded one floods only for a positive action.
        if (p.Flooded) p.LavaFlood = Mathf.Clamp(p.LavaFlood + FloodScale * flood, 0.2f, 1f);
        else if (flood > 0f) p.LavaFlood = Mathf.Clamp(FloodScale * 2f * flood, 0f, 1f);
        p.ChamberRadius = Mathf.Clamp(Mathf.RoundToInt(p.ChamberRadius + ChamberScale * Clean(action[ChamberRadius])), 2, 5);
        p.PathWidth = Mathf.Clamp(Mathf.RoundToInt(p.PathWidth + Clean(action[PathWidth])), 1, 3);
        p.Bridges = Mathf.Clamp(Mathf.RoundToInt(p.Bridges + BridgeScale * Clean(action[Bridges])), 0, 6);
        p.EnemyCountScale = Mathf.Clamp(p.EnemyCountScale * Mathf.Pow(2f, EnemyCountPower * Clean(action[EnemyCount])), 0f, 3f);
        p.SwarmCount = Mathf.Clamp(Mathf.RoundToInt(p.SwarmCount + SwarmCountScale * Clean(action[SwarmCount])), 0, 6);
        p.SwarmSize = Mathf.Clamp(Mathf.RoundToInt(p.SwarmSize + SwarmSizeScale * Clean(action[SwarmSize])), 2, 8);
        float imp = Clean(action[ImpWeight]), brute = Clean(action[BruteWeight]), caster = Clean(action[CasterWeight]);
        if (imp != 0f || brute != 0f || caster != 0f)
        {
            // Around the settings' weights (1 each when the settings use the plain enemy list).
            float baseImp = p.UsesMonsterMix ? p.ImpWeight : 1f, baseBrute = p.UsesMonsterMix ? p.BruteWeight : 1f;
            float baseCaster = p.UsesMonsterMix ? p.CasterWeight : 1f;
            p.ImpWeight = Mathf.Clamp(baseImp * (1f + imp), 0f, 2f);
            p.BruteWeight = Mathf.Clamp(baseBrute * (1f + brute), 0f, 2f);
            p.CasterWeight = Mathf.Clamp(baseCaster * (1f + caster), 0f, 2f);
            if (!p.UsesMonsterMix) p.ImpWeight = p.BruteWeight = p.CasterWeight = 1f;
        }
        p.EnemyWindupScale = Mathf.Clamp(p.EnemyWindupScale * (1f + WindupScale * Clean(action[EnemyWindupScale])), 0.5f, 2f);
        p.LootCrates = Mathf.Clamp(Mathf.RoundToInt(p.LootCrates + LootScale * Clean(action[LootCrates])), 0, 8);
        p.LavaSplashChance = Mathf.Clamp(p.LavaSplashChance + SplashChanceScale * Clean(action[LavaSplashChance]), 0f, 0.5f);
        p.LavaSplashDamage = Mathf.Clamp(p.LavaSplashDamage * (1f + SplashDamageScale * Clean(action[LavaSplashDamage])), 0.5f, 3f);
        p.GuardCount = Mathf.RoundToInt(5f * Mathf.Clamp01(Clean(action[GuardCount])));
        p.GuardHealth = Mathf.RoundToInt(Mathf.Clamp(3f + 3f * Clean(action[GuardHealth]), 1f, 6f));
        p.GuardRadius = Mathf.Clamp(5f + 2f * Clean(action[GuardRadius]), 3f, 6f);
        p.GuardArc = Mathf.Clamp(180f + 120f * Clean(action[GuardArc]), 60f, 300f);
        p.Wardens = Mathf.Min(p.GuardCount, Mathf.RoundToInt(2f * Mathf.Clamp01(Clean(action[Wardens]))));
        return p;
    }

    // NaN or out-of-range model outputs are treated as the nearest legal value.
    private static float Clean(float a)
    {
        return float.IsNaN(a) ? 0f : Mathf.Clamp(a, -1f, 1f);
    }
}
