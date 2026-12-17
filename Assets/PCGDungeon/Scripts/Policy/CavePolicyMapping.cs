using System;
using UnityEngine;

// The same decoder runs in the QA training scene and in local ONNX play.
public static class CavePolicyMapping
{
    public const int ActionSize = 9;

    // Preserve the scene's seeded area roll in the training trial and both policy modes.
    public static PcgGenerationParameters Parameters(int seed, GenerationSettings settings, float[] action = null)
    {
        UnityEngine.Random.InitState(seed);
        int areas = UnityEngine.Random.Range(PcgPolicyMapping.MinRooms, PcgPolicyMapping.MaxRooms + 1);
        var level = PcgPolicyMapping.Parameters(seed, areas, settings);
        if (level.Caves == null) throw new ArgumentException("Caves requires Caves generation settings.");
        if (action == null) return level;
        if (action.Length != 4 && action.Length != ActionSize)
            throw new ArgumentException("Expected four cave controls and optionally five guard controls.");
        if (action.Length == ActionSize)
        {
            var cave = level.Caves;
            cave.GuardCount = Mathf.RoundToInt(5f * Mathf.Clamp01(action[4]));
            cave.GuardHealth = Mathf.RoundToInt(Mathf.Clamp(3f + 3f * action[5], 1f, 6f));
            cave.GuardRadius = Mathf.Clamp(5f + 2f * action[6], 3f, 6f);
            cave.Wardens = Mathf.Min(cave.GuardCount, Mathf.RoundToInt(2f * Mathf.Clamp01(action[8])));
            cave.GuardArc = Mathf.Clamp(180f + 120f * action[7], 60f, 300f);
        }
        float windup = Mathf.Clamp(action[3], -1f, 1f);
        Decode(level.Caves, action, Mathf.Max(0.25f, 1f + windup));
        return level;
    }

    public static void Apply(CaveParameters caves, float[] actions)
    {
        if (actions == null || actions.Length != 3)
            throw new ArgumentException("Caves expects lava, crossing and combat actions.");
        // Original two-preference policy couples enemy count and attack speed.
        Decode(caves, actions, 1f - 0.35f * Mathf.Clamp(actions[2], -1f, 1f));
    }

    private static void Decode(CaveParameters caves, float[] actions, float windupScale)
    {
        float lava = Mathf.Clamp(actions[0], -1f, 1f);
        float crossing = Mathf.Clamp(actions[1], -1f, 1f);
        float combat = Mathf.Clamp(actions[2], -1f, 1f);

        // Preserve the authored settings at zero. Extra erosion opens up easier maps.
        caves.ErosionPasses = Mathf.Clamp(caves.ErosionPasses + Mathf.RoundToInt(2f * Mathf.Max(0, -lava)), 0, 4);
        caves.LavaPools = Mathf.Clamp(caves.LavaPools + Mathf.RoundToInt(2f * lava), 0, 4);
        caves.LavaRivers = Mathf.Clamp(caves.LavaRivers + Mathf.RoundToInt(lava + Mathf.Max(0, lava)), 0, 3);
        caves.MinRiverLength = Mathf.Clamp(caves.MinRiverLength + Mathf.RoundToInt(2f * lava), 5, 8);
        caves.MaxRiverLength = Mathf.Clamp(caves.MaxRiverLength + Mathf.RoundToInt(2f * lava), caves.MinRiverLength, 12);
        if (crossing > 0.35f) caves.RequireBridge = true;
        if (crossing < -0.35f) caves.RequireBridge = false;
        if (caves.RequireBridge) caves.LavaRivers = Mathf.Max(1, caves.LavaRivers);
        caves.BridgeWidth = Mathf.Clamp(caves.BridgeWidth - Mathf.RoundToInt(2f * crossing), 1, 3);

        caves.EnemyCountScale = Mathf.Clamp(caves.EnemyCountScale * (1f + combat + Mathf.Max(0, combat)), 0f, 3f);
        caves.EnemyWindupScale = Mathf.Clamp(caves.EnemyWindupScale * windupScale, 0.25f, 2f);
    }
}
