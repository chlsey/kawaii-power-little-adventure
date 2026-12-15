using System;
using System.Linq;
using UnityEngine;

// The Cathedral PCG policy contract, built like CatacombsPolicyMapping. Each action value in [-1, 1]
// nudges one generation parameter around the Cathedral Settings asset's value, so an all-zero action
// reproduces the asset's levels and no action can leave the ranges below. The spine and the budding
// rules stay fixed; parameters not listed stay at the asset's value.
// Keep this identical in training and deployed inference.
public static class CathedralPolicyMapping
{
    // Action order. Append new entries; reordering breaks trained models.
    public const int GridWidth = 0;
    public const int GridHeight = 1;
    // Scales every budded room size (CathedralParameters.BudSizes).
    public const int RoomSize = 2;
    public const int TreasureRoomChance = 3;
    public const int ExitKeyCount = 4;
    public const int EnemyCount = 5;
    // Budded arenas (CathedralParameters.ArenaRoomCount) and the monsters in each.
    public const int ArenaRoomCount = 6;
    public const int ArenaEnemies = 7;
    // Budded puzzle set rooms (CathedralParameters.PuzzleRoomCount).
    public const int PuzzleRoomCount = 8;
    public const int ActionSize = 9;

    // The actions the deployed model outputs, in its output order. The others stay at 0, which keeps
    // the settings asset's value. Must match `trained_actions` in Training/pcg-cathedral-phase1.yaml.
    public static readonly int[] TrainedActions = { GridWidth, GridHeight, RoomSize, ExitKeyCount, EnemyCount, ArenaRoomCount, ArenaEnemies };

    // Relative residuals: value = base * (1 + scale * a).
    private const float GridScale = 0.3f;
    private const float RoomSizeScale = 0.4f;
    private const float TreasureChanceScale = 0.75f;
    private const float EnemyCountResidual = 0.75f;
    // Absolute residuals: value = base + scale * a.
    private const float ExitKeyScale = 2f;
    // Arenas: base + 3a, so 0 and below keep the settings' count (0 today) and +1 adds 3.
    private const float ArenaCountScale = 3f;
    private const int MaxArenas = 3;
    private const float PuzzleCountScale = 2f;
    private const int MaxPuzzleRooms = 3;
    // Smallest budded room side: a doorway plus a tile either side of it.
    private const int MinBudSize = 2;

    public static PcgGenerationParameters Parameters(int seed, float[] action, GenerationSettings settings)
    {
        if (action == null || action.Length != ActionSize)
            throw new ArgumentException("Cathedral actions need " + ActionSize + " values");

        CathedralSettings cathedral = settings.generation.cathedral;
        CathedralParameters baseline = cathedral != null ? cathedral.parameters : new CathedralParameters();
        CathedralParameters p = Decode(action, baseline);
        return new PcgGenerationParameters
        {
            Seed = seed,
            // The cathedral generator buds rooms until the level is full and ignores these.
            RoomCount = PcgPolicyMapping.MinRooms,
            AreaWidth = p.GridWidth,
            AreaHeight = p.GridHeight,
            Cathedral = p,
        };
    }

    // Places the model's outputs at their action indices, as training did; untrained actions are 0.
    public static float[] ExpandTrained(float[] outputs)
    {
        if (outputs == null || outputs.Length != TrainedActions.Length)
            throw new ArgumentException("The Cathedral model outputs " + TrainedActions.Length + " values");

        var action = new float[ActionSize];
        for (int i = 0; i < TrainedActions.Length; i++)
            action[TrainedActions[i]] = outputs[i];
        return action;
    }

    public static CathedralParameters Decode(float[] action, CathedralParameters baseline)
    {
        // A copy, so the settings asset is never modified.
        CathedralParameters p = JsonUtility.FromJson<CathedralParameters>(JsonUtility.ToJson(baseline));

        p.GridWidth = Relative(baseline.GridWidth, GridScale, action[GridWidth]);
        p.GridHeight = Relative(baseline.GridHeight, GridScale, action[GridHeight]);
        float roomScale = 1f + RoomSizeScale * Clean(action[RoomSize]);
        p.BudSizes = baseline.BudSizes.Select(size => Mathf.Max(MinBudSize, Mathf.RoundToInt(size * roomScale))).ToArray();
        p.TreasureRoomChance = Mathf.Clamp01(baseline.TreasureRoomChance * (1f + TreasureChanceScale * Clean(action[TreasureRoomChance])));
        p.ExitKeyCount = Mathf.Max(1, Mathf.RoundToInt(baseline.ExitKeyCount + ExitKeyScale * Clean(action[ExitKeyCount])));
        p.EnemyCountScale = baseline.EnemyCountScale * (1f + EnemyCountResidual * Clean(action[EnemyCount]));
        p.ArenaRoomCount = Mathf.Clamp(Mathf.RoundToInt(baseline.ArenaRoomCount + ArenaCountScale * Clean(action[ArenaRoomCount])), 0, MaxArenas);
        // Monsters per arena: 0 keeps the settings' random 1-3; otherwise a fixed 1 (-1) to 3 (+1).
        if (Clean(action[ArenaEnemies]) != 0f)
            p.ArenaEnemyMin = p.ArenaEnemyMax = Mathf.Clamp(Mathf.RoundToInt(2f + Clean(action[ArenaEnemies])), 1, 3);
        p.PuzzleRoomCount = Mathf.Clamp(Mathf.RoundToInt(baseline.PuzzleRoomCount + PuzzleCountScale * Clean(action[PuzzleRoomCount])), 0, MaxPuzzleRooms);

        // Fixed rules: whatever the action, the spine fits the grid along either axis, and the level
        // asks for the same share of its interior as floor as the asset does.
        int border = Predungeon.Border;
        int minGrid = 2 * border + 2 * baseline.SpineRoomSize + baseline.SpineCorridorLength;
        p.GridWidth = Mathf.Max(p.GridWidth, minGrid);
        p.GridHeight = Mathf.Max(p.GridHeight, minGrid);
        float floorShare = baseline.MinWalkableTiles / (float)((baseline.GridWidth - 2 * border) * (baseline.GridHeight - 2 * border));
        p.MinWalkableTiles = Mathf.RoundToInt(floorShare * (p.GridWidth - 2 * border) * (p.GridHeight - 2 * border));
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
