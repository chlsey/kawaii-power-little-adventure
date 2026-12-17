using System;
using UnityEngine;

// The same decoder runs in the QA training scene and in local ONNX play.
public static class CavePolicyMapping
{
    public static void Apply(CaveParameters caves, float[] actions)
    {
        if (actions == null || actions.Length != 3)
            throw new ArgumentException("Caves expects lava, crossing and combat actions.");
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
        caves.EnemyWindupScale = Mathf.Clamp(caves.EnemyWindupScale * (1f - 0.35f * combat), 0.5f, 2f);
    }
}
