using System;
using UnityEngine;

// The Catacombs PCG policy contract. Each action value in [-1, 1] nudges one generation
// parameter around the settings asset's value, so an all-zero action reproduces today's
// levels and no action can leave the ranges below. Parameters not listed stay fixed.
// Keep this identical in training and deployed inference.
public static class CatacombsPolicyMapping
{
    // Action order. Append new entries; reordering breaks trained models.
    public const int GridWidth = 0;
    public const int GridHeight = 1;
    public const int MaxRoomSize = 2;
    public const int MaxHallwayWidth = 3;
    public const int RoomSpacing = 4;
    public const int TreasureRoomChance = 5;
    public const int EnemySightRange = 6;
    public const int EnemyChasePastRoom = 7;
    public const int ExitKeyCount = 8;
    public const int EnemyCount = 9;
    // Optional arenas (CatacombsParameters.ArenaRoomCount) and the monsters in each.
    public const int ArenaRoomCount = 10;
    public const int ArenaEnemies = 11;
    public const int ActionSize = 12;

    // The actions the deployed model outputs, in its output order. The others stay at 0, which keeps
    // the settings asset's value. Must match `trained_actions` in Training/pcg-catacombs-phase1.yaml.
    public static readonly int[] TrainedActions = { GridWidth, GridHeight, MaxRoomSize, ExitKeyCount, EnemyCount, ArenaRoomCount, ArenaEnemies };

    // Relative residuals: value = base * (1 + scale * a).
    private const float GridScale = 0.3f;
    private const float RoomSizeScale = 0.4f;
    private const float TreasureChanceScale = 0.75f;
    private const float SightScale = 0.3f;
    private const float ChaseScale = 0.5f;
    private const float EnemyCountResidual = 0.75f;
    // Absolute residuals in tiles (or keys): value = base + scale * a.
    private const float HallwayWidthScale = 1.5f;
    private const float RoomSpacingScale = 1f;
    private const float ExitKeyScale = 2f;
    // Arenas: base + 3a, so 0 and below keep the settings' count (0 today) and +1 adds 3.
    private const float ArenaCountScale = 3f;
    private const int MaxArenas = 3;

    // Fill voids keeps adding rooms until this share of the interior is floor. The settings'
    // 900 of 44x44 is the same share Diablo asks of its map; keeping the share, rather than
    // the count, stops a smaller grid from asking for more floor than it can hold.
    private const float MinFloorShare = 900f / (44f * 44f);

    public static PcgGenerationParameters Parameters(int seed, float[] action, GenerationSettings settings)
    {
        if (action == null || action.Length != ActionSize)
            throw new ArgumentException("Catacombs actions need " + ActionSize + " values");

        CatacombsParameters baseline = settings.generation.catacombs ?? new CatacombsParameters();
        CatacombsParameters p = Decode(action, baseline);
        return new PcgGenerationParameters
        {
            Seed = seed,
            // The catacombs generator places rooms by subdivision and ignores these.
            RoomCount = PcgPolicyMapping.MinRooms,
            AreaWidth = p.GridWidth,
            AreaHeight = p.GridHeight,
            Catacombs = p,
        };
    }

    // Places the model's outputs at their action indices, as training did; untrained actions are 0.
    public static float[] ExpandTrained(float[] outputs)
    {
        if (outputs == null || outputs.Length != TrainedActions.Length)
            throw new ArgumentException("The Catacombs model outputs " + TrainedActions.Length + " values");

        var action = new float[ActionSize];
        for (int i = 0; i < TrainedActions.Length; i++)
            action[TrainedActions[i]] = outputs[i];
        return action;
    }

    public static CatacombsParameters Decode(float[] action, CatacombsParameters baseline)
    {
        // A copy, so the settings asset is never modified.
        CatacombsParameters p = JsonUtility.FromJson<CatacombsParameters>(JsonUtility.ToJson(baseline));

        p.GridWidth = Relative(baseline.GridWidth, GridScale, action[GridWidth]);
        p.GridHeight = Relative(baseline.GridHeight, GridScale, action[GridHeight]);
        p.MaxRoomSize = Relative(baseline.MaxRoomSize, RoomSizeScale, action[MaxRoomSize]);
        p.MaxHallwayWidth = Mathf.RoundToInt(baseline.MaxHallwayWidth + HallwayWidthScale * Clean(action[MaxHallwayWidth]));
        p.RoomSpacing = Mathf.RoundToInt(baseline.RoomSpacing + RoomSpacingScale * Clean(action[RoomSpacing]));
        p.TreasureRoomChance = baseline.TreasureRoomChance * (1f + TreasureChanceScale * Clean(action[TreasureRoomChance]));
        p.EnemySightRange = baseline.EnemySightRange * (1f + SightScale * Clean(action[EnemySightRange]));
        p.EnemyChasePastRoom = baseline.EnemyChasePastRoom * (1f + ChaseScale * Clean(action[EnemyChasePastRoom]));
        p.ExitKeyCount = Mathf.RoundToInt(baseline.ExitKeyCount + ExitKeyScale * Clean(action[ExitKeyCount]));
        p.EnemyCountScale = baseline.EnemyCountScale * (1f + EnemyCountResidual * Clean(action[EnemyCount]));
        p.ArenaRoomCount = Mathf.Clamp(Mathf.RoundToInt(baseline.ArenaRoomCount + ArenaCountScale * Clean(action[ArenaRoomCount])), 0, MaxArenas);
        // Monsters per arena: 0 keeps the settings' random 1-3; otherwise a fixed 1 (-1) to 3 (+1). Only matters
        // when the level has arenas, so the all-zero action still reproduces today's levels.
        if (Clean(action[ArenaEnemies]) != 0f)
            p.ArenaEnemyMin = p.ArenaEnemyMax = Mathf.Clamp(Mathf.RoundToInt(2f + Clean(action[ArenaEnemies])), 1, 3);

        // Fixed rules: whatever the action, the generator gets inputs it can build from.
        int border = Predungeon.Border;
        int minGrid = 2 * border + 2 * p.MaxRoomSize + Mathf.Max(1, p.RoomSpacing);
        p.GridWidth = Mathf.Max(p.GridWidth, minGrid);
        p.GridHeight = Mathf.Max(p.GridHeight, minGrid);
        p.MaxRoomSize = Mathf.Max(p.MaxRoomSize, p.MinRoomSize);
        p.MaxHallwayWidth = Mathf.Max(1, p.MaxHallwayWidth);
        p.RoomSpacing = Mathf.Max(1, p.RoomSpacing);
        p.TreasureRoomChance = Mathf.Clamp01(p.TreasureRoomChance);
        p.ExitKeyCount = Mathf.Max(1, p.ExitKeyCount);
        p.MinFloorTiles = Mathf.RoundToInt(MinFloorShare * (p.GridWidth - 2 * border) * (p.GridHeight - 2 * border));
        return p;
    }

    private static int Relative(int baseline, float scale, float a)
    {
        return Mathf.RoundToInt(baseline * (1f + scale * Clean(a)));
    }

    // NaN or out-of-range model outputs are treated as the nearest legal value.
    private static float Clean(float a)
    {
        return float.IsNaN(a) ? 0f : Mathf.Clamp(a, -1f, 1f);
    }
}
