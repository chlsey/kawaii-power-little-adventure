using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

// Batch check of flooded cave layouts (no Play Mode): for the authored settings, every action at -1 and at +1,
// and random actions, builds CaveLayout plans for many seeds and logs how many failed, the lava share of the
// cave, bridges, and the spawn-to-exit route length.  -executeMethod CavesLayoutCheck.Run [-seeds 200]
public static class CavesLayoutCheck
{
    public static void Run()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        int at = System.Array.IndexOf(args, "-seeds");
        int seeds = at >= 0 ? int.Parse(args[at + 1]) : 200;
        var settings = AssetDatabase.LoadAssetAtPath<GenerationSettings>("Assets/PCGDungeon/Settings/CavesSettings.asset");
        var report = new StringBuilder("CAVES LAYOUT CHECK\n");
        void Case(string name, System.Func<int, float[]> action)
        {
            int failed = 0, built = 0, bridges = 0;
            float lava = 0f, route = 0f;
            for (int i = 0; i < seeds; i++)
            {
                int seed = 990000 + i;
                PcgGenerationParameters p = CavesPolicyMapping.Parameters(seed, action(i), settings);
                CaveLayout plan = CaveLayout.Create(p, p.Caves);
                if (plan == null) { failed++; continue; }
                built++;
                int floor = 0, lavaCells = 0, bridgeCells = 0;
                for (int x = 0; x < plan.Width; x++) for (int y = 0; y < plan.Height; y++)
                {
                    if (plan.Floor[x, y]) floor++;
                    if (plan.Lava[x, y] && !plan.Bridge[x, y]) lavaCells++;
                    if (plan.Bridge[x, y]) bridgeCells++;
                }
                lava += lavaCells / (float)floor;
                bridges += bridgeCells > 0 ? 1 : 0;
                route += plan.Distances(plan.Centres[0])[plan.Centres[1]];
            }
            report.AppendLine($"{name,-22} failed {failed}/{seeds}  lava share {lava / Mathf.Max(1, built):0.00}  " +
                              $"levels with bridges {bridges}/{built}  spawn-exit route {route / Mathf.Max(1, built):0.0}");
        }
        float[] Fill(float v) => Enumerable.Repeat(v, CavesPolicyMapping.ActionSize).ToArray();
        Case("authored (all 0)", _ => Fill(0f));
        Case("all -1", _ => Fill(-1f));
        Case("all +1", _ => Fill(1f));
        for (int a = 0; a < CavesPolicyMapping.ActionSize; a++)
            foreach (float v in new[] { -1f, 1f })
            {
                int index = a;
                Case($"action {index} = {v:+0;-0}", _ => { float[] x = Fill(0f); x[index] = v; return x; });
            }
        var random = new System.Random(5);
        Case("random actions", _ => Enumerable.Range(0, CavesPolicyMapping.ActionSize).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray());
        Debug.Log(report.ToString());
        Debug.Log("CAVES LAYOUT MAP (authored, seed 990000)\n" + Map(990000, Fill(0f), settings));
        Debug.Log("CAVES LAYOUT MAP (all +1, seed 990000)\n" + Map(990000, Fill(1f), settings));
    }

    // Text map: # rock, . floor, ~ lava, = bridge, S spawn, E exit, o other encounter centres.
    public static string Map(int seed, float[] action, GenerationSettings settings)
    {
        PcgGenerationParameters p = CavesPolicyMapping.Parameters(seed, action, settings);
        CaveLayout plan = CaveLayout.Create(p, p.Caves);
        if (plan == null) return "(failed)";
        var text = new StringBuilder();
        for (int y = plan.Height - 1; y >= 0; y--)
        {
            for (int x = 0; x < plan.Width; x++)
            {
                var cell = new Vector2Int(x, y);
                int centre = plan.Centres.IndexOf(cell);
                text.Append(centre == 0 ? 'S' : centre == 1 ? 'E' : centre > 1 ? 'o'
                    : plan.Bridge[x, y] ? '=' : plan.Lava[x, y] ? '~' : plan.Floor[x, y] ? '.' : '#');
            }
            text.Append('\n');
        }
        return text.ToString();
    }
}
