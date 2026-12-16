using System;
using UnityEngine;

// The Hell PCG policy contract. Each action value in [-1, 1] nudges one HellParameters value around the
// Hell Settings asset's, so an all-zero action reproduces today's levels and no action can leave the
// ranges below. Keep this identical in training (Training/pcg_qa_loop.py) and deployed inference.
public static class HellPolicyMapping
{
    // Action order. Append new entries; reordering breaks trained models.
    public const int RoomCount = 0;
    public const int WavesPerRoom = 1;
    public const int EnemiesPerWave = 2;
    public const int ImpWeight = 3;
    public const int BruteWeight = 4;
    public const int CasterWeight = 5;
    public const int BossRoomCount = 6;
    public const int EnemyWindupScale = 7;
    public const int EnemyHealthScale = 8;
    public const int CoverCrates = 9;
    public const int RoomSize = 10;
    public const int ActionSize = 11;

    // The actions the deployed model outputs, in its output order. Must match `trained_actions` in the
    // Hell training config.
    public static readonly int[] TrainedActions =
        { RoomCount, WavesPerRoom, EnemiesPerWave, ImpWeight, BruteWeight, CasterWeight, BossRoomCount,
          EnemyWindupScale, EnemyHealthScale, CoverCrates, RoomSize };

    // Room count: base + RoomCountScale * a^3, so most of the action range keeps today's count (|a| < 0.5
    // changes nothing; 2 rooms needs a = -0.8, 8 rooms a = +1).
    private const float RoomCountScale = 4f;
    // Extra waves and extra boss rooms: base + scale * max(a, 0), so a <= 0 keeps today's single one.
    private const float WaveScale = 3f;
    private const float BossRoomScale = 2f;
    // Monsters per wave: exactly 0 keeps the settings' random roll (1-3); otherwise a fixed count centred on
    // that roll's mean, mean + 3a (1 to 5), so small actions stay near today's levels and a <= -0.17 gives 1.
    private const float EnemiesPerWaveScale = 3f;
    // Champion weights: 1 + a each (0 to 2); all three at exactly 0 keeps today's fixed rotation.
    private const float WindupScale = 0.4f;     // 0.6x to 1.4x
    private const float HealthScale = 0.5f;     // 0.5x to 1.5x
    private const float CrateScale = 2f;        // settings' 4 +- 2
    private const float RoomSizeScale = 0.2f;   // 10-12 tiles -> 8-10 to 12-14

    public static PcgGenerationParameters Parameters(int seed, float[] action, GenerationSettings settings)
    {
        if (action == null || action.Length != ActionSize)
            throw new ArgumentException("Hell actions need " + ActionSize + " values");
        HellSettings theme = settings.generation.hell;
        HellParameters baseline = theme != null ? theme.parameters : new HellParameters();
        float enemyMean = theme != null
            ? (Mathf.Clamp(theme.minEnemiesPerRoom, 1, 3) + Mathf.Clamp(theme.maxEnemiesPerRoom, Mathf.Clamp(theme.minEnemiesPerRoom, 1, 3), 3)) / 2f
            : 2f;
        HellParameters p = Decode(action, baseline, theme != null ? theme.coverCratesPerRoom : 4, enemyMean);
        PcgGenerationParameters level = PcgPolicyMapping.Parameters(seed, PcgPolicyMapping.MinRooms, settings);
        level.Hell = p;
        return level;
    }

    public static float[] ExpandTrained(float[] outputs)
    {
        if (outputs == null || outputs.Length != TrainedActions.Length)
            throw new ArgumentException("The Hell model outputs " + TrainedActions.Length + " values");
        var action = new float[ActionSize];
        for (int i = 0; i < TrainedActions.Length; i++)
            action[TrainedActions[i]] = outputs[i];
        return action;
    }

    public static HellParameters Decode(float[] action, HellParameters baseline, int settingsCrates, float settingsEnemyMean = 2f)
    {
        // A copy, so the settings asset is never modified.
        HellParameters p = JsonUtility.FromJson<HellParameters>(JsonUtility.ToJson(baseline));

        float rooms = Clean(action[RoomCount]);
        p.RoomCount = Mathf.Clamp(Mathf.RoundToInt(baseline.RoomCount + RoomCountScale * rooms * rooms * rooms), 2, HellGenerator.MaxRooms);
        p.WavesPerRoom = Mathf.Clamp(Mathf.RoundToInt(baseline.WavesPerRoom + WaveScale * Mathf.Max(0f, Clean(action[WavesPerRoom]))), 1, 4);
        if (Clean(action[EnemiesPerWave]) != 0f)
        {
            float mean = baseline.EnemiesPerWave > 0 ? baseline.EnemiesPerWave : settingsEnemyMean;
            p.EnemiesPerWave = Mathf.Clamp(Mathf.RoundToInt(mean + EnemiesPerWaveScale * Clean(action[EnemiesPerWave])), 1, 5);
        }
        float imp = Clean(action[ImpWeight]), brute = Clean(action[BruteWeight]), caster = Clean(action[CasterWeight]);
        if (imp != 0f || brute != 0f || caster != 0f)
        {
            p.ImpWeight = 1f + imp;
            p.BruteWeight = 1f + brute;
            p.CasterWeight = 1f + caster;
            // All three at -1 would leave no weight: fall back to an even mix.
            if (!p.UsesMonsterMix) p.ImpWeight = p.BruteWeight = p.CasterWeight = 1f;
        }
        p.BossRoomCount = Mathf.RoundToInt(baseline.BossRoomCount + BossRoomScale * Mathf.Max(0f, Clean(action[BossRoomCount])));
        p.EnemyWindupScale = baseline.EnemyWindupScale * (1f + WindupScale * Clean(action[EnemyWindupScale]));
        p.EnemyHealthScale = baseline.EnemyHealthScale * (1f + HealthScale * Clean(action[EnemyHealthScale]));
        if (Clean(action[CoverCrates]) != 0f)
        {
            int crates = baseline.CoverCrates >= 0 ? baseline.CoverCrates : settingsCrates;
            p.CoverCrates = Mathf.Clamp(Mathf.RoundToInt(crates + CrateScale * Clean(action[CoverCrates])), 0, 6);
        }
        float size = 1f + RoomSizeScale * Clean(action[RoomSize]);
        p.MinRoomSize = Mathf.Max(6, Mathf.RoundToInt(baseline.MinRoomSize * size));
        p.MaxRoomSize = Mathf.Max(p.MinRoomSize, Mathf.RoundToInt(baseline.MaxRoomSize * size));

        // Fixed rules: whatever the action, the generator gets inputs it can build from.
        p.BossRoomCount = Mathf.Clamp(p.BossRoomCount, 1, Mathf.Max(1, p.RoomCount - 1));
        p.EnemyWindupScale = Mathf.Clamp(p.EnemyWindupScale, 0.25f, 3f);
        p.EnemyHealthScale = Mathf.Clamp(p.EnemyHealthScale, 0.25f, 4f);
        p.GridSize = Mathf.Max(baseline.GridSize, HellGenerator.RequiredGrid(p.RoomCount, p.MaxRoomSize, p.HallwayLength));
        return p;
    }

    // NaN or out-of-range model outputs are treated as the nearest legal value.
    private static float Clean(float a)
    {
        return float.IsNaN(a) ? 0f : Mathf.Clamp(a, -1f, 1f);
    }
}
