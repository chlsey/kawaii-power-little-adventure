using System;
using System.Collections.Generic;
using UnityEngine;

// Seeded, renderer-independent cave plan. Adapted from the rough-block budding,
// erosion and bridged lava described in BorisTheBrave's Diablo 1 article.
public sealed class CaveLayout
{
    public readonly bool[,] Floor;
    public readonly bool[,] Lava;
    public readonly bool[,] Bridge;
    public readonly List<Vector2Int> Centres = new List<Vector2Int>();
    public readonly List<Vector2Int> Pools = new List<Vector2Int>();
    public int Width => Floor.GetLength(0);
    public int Height => Floor.GetLength(1);
    public int WalkableCount { get; private set; }
    // Keep a clear approach to ranged guards and room to dodge their projectiles.
    public const int EntranceRadius = 7;
    private bool guarded;
    private readonly System.Random random;
    private static readonly Vector2Int[] Directions = { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down };

    private CaveLayout(int width, int height, int seed)
    {
        Floor = new bool[width, height];
        Lava = new bool[width, height];
        Bridge = new bool[width, height];
        random = new System.Random(seed);
    }

    public bool Walkable(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height && Floor[x, y] && (!Lava[x, y] || Bridge[x, y]);

    public static CaveLayout Create(PcgGenerationParameters parameters, int pools, int rivers)
    {
        return Create(parameters, new CaveParameters { LavaPools = pools, LavaRivers = rivers });
    }

    public static CaveLayout Create(PcgGenerationParameters parameters, CaveParameters caves)
    {
        if (parameters.AreaWidth < 24 || parameters.AreaHeight < 24 || parameters.RoomCount < 2 || parameters.RoomCount > 32)
            return null;
        if (caves.RequireBridge && caves.LavaRivers < 1) return null;
        for (int attempt = 0; attempt < 32; attempt++)
        {
            var plan = new CaveLayout(parameters.AreaWidth, parameters.AreaHeight, unchecked(parameters.Seed + attempt * 7919));
            if (!plan.Bud(parameters)) continue;
            plan.Erode(Mathf.Clamp(caves.ErosionPasses, 0, 4));
            if (caves.GuardCount > 0)
            {
                plan.guarded = true;
                for (int x = -EntranceRadius; x <= EntranceRadius; x++)
                    for (int y = -EntranceRadius; y <= EntranceRadius; y++)
                        if (x * x + y * y <= EntranceRadius * EntranceRadius)
                            plan.Floor[plan.Width / 2 + x, plan.Height / 2 + y] = true;
            }
            plan.SelectCentres(parameters.RoomCount);
            if (plan.Centres.Count != parameters.RoomCount) continue;
            if (!plan.AddLava(caves)) continue;
            plan.WalkableCount = plan.CountWalkable();
            if (plan.Distances(plan.Centres[0]).Count == plan.WalkableCount) return plan;
        }
        return null;
    }

    private bool Bud(PcgGenerationParameters parameters)
    {
        int minSize = Mathf.Clamp(Mathf.Min(parameters.MinRoomWidth, parameters.MinRoomHeight) / 2, 3, 5);
        int maxSize = Mathf.Clamp(Mathf.Max(parameters.MaxRoomWidth, parameters.MaxRoomHeight) / 2, minSize + 1, 7);
        var first = new RectInt(Width / 2 - 2, Height / 2 - 2, 4, 4);
        var blocks = new List<RectInt> { first };
        Draw(first);
        Floor[Width / 2, Height / 2] = true;
        int target = parameters.RoomCount * 3;
        for (int tries = 0; tries < target * 100 && blocks.Count < target; tries++)
        {
            RectInt source = blocks[random.Next(blocks.Count)];
            int w = random.Next(minSize, maxSize + 1), h = random.Next(minSize, maxSize + 1);
            int direction = random.Next(4);
            int x = source.x + random.Next(-w + 2, source.width - 1);
            int y = source.y + random.Next(-h + 2, source.height - 1);
            if (direction == 0) x = source.xMax - 1;
            if (direction == 1) y = source.yMax - 1;
            if (direction == 2) x = source.x - w + 1;
            if (direction == 3) y = source.y - h + 1;
            var next = new RectInt(x, y, w, h);
            if (x < 2 || y < 2 || next.xMax >= Width - 2 || next.yMax >= Height - 2) continue;
            int overlap = 0;
            foreach (Vector2Int cell in next.allPositionsWithin) if (Floor[cell.x, cell.y]) overlap++;
            if (overlap > w * h / 3) continue;
            Draw(next);
            // A three-tile connection prevents diagonal-only contacts and narrow pinches.
            Vector2Int from = new Vector2Int(source.x + source.width / 2, source.y + source.height / 2);
            Vector2Int to = new Vector2Int(next.x + w / 2, next.y + h / 2);
            while (from != to)
            {
                Carve(from);
                if (from.x != to.x) from.x += Math.Sign(to.x - from.x);
                else from.y += Math.Sign(to.y - from.y);
            }
            Carve(to);
            blocks.Add(next);
        }
        // Discard disconnected fragments introduced by the randomized block perimeter.
        Dictionary<Vector2Int, int> reachable = Distances(new Vector2Int(Width / 2, Height / 2));
        for (int x = 0; x < Width; x++) for (int y = 0; y < Height; y++)
            Floor[x, y] = reachable.ContainsKey(new Vector2Int(x, y));
        return blocks.Count >= target && reachable.Count >= parameters.RoomCount * 20;
    }

    private void Draw(RectInt rect)
    {
        foreach (Vector2Int p in rect.allPositionsWithin)
        {
            bool edge = p.x == rect.x || p.y == rect.y || p.x == rect.xMax - 1 || p.y == rect.yMax - 1;
            if (!edge || random.Next(2) == 0) Floor[p.x, p.y] = true;
        }
    }

    private void Carve(Vector2Int centre)
    {
        for (int x = centre.x - 1; x <= centre.x + 1; x++)
            for (int y = centre.y - 1; y <= centre.y + 1; y++) Floor[x, y] = true;
    }

    private void Erode(int passes)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            var add = new List<Vector2Int>();
            for (int x = 2; x < Width - 2; x++) for (int y = 2; y < Height - 2; y++)
            {
                if (Floor[x, y]) continue;
                int neighbors = 0;
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
                    if (Floor[x + dx, y + dy]) neighbors++;
                if (neighbors >= 6 || (neighbors >= 4 && random.Next(4) == 0)) add.Add(new Vector2Int(x, y));
            }
            foreach (Vector2Int p in add) Floor[p.x, p.y] = true;
        }
        // Open diagonally pinched corners, retaining the article's erosion-only approach.
        for (int x = 2; x < Width - 2; x++) for (int y = 2; y < Height - 2; y++)
        {
            if (Floor[x, y] && Floor[x + 1, y + 1] && !Floor[x + 1, y] && !Floor[x, y + 1]) Floor[x + 1, y] = true;
            if (!Floor[x, y] && !Floor[x + 1, y + 1] && Floor[x + 1, y] && Floor[x, y + 1]) Floor[x, y] = true;
        }
    }

    private void SelectCentres(int count)
    {
        var candidates = new List<Vector2Int>();
        for (int x = 2; x < Width - 2; x++) for (int y = 2; y < Height - 2; y++)
        {
            bool clear = true;
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) clear &= Floor[x + dx, y + dy];
            if (clear) candidates.Add(new Vector2Int(x, y));
        }
        Vector2Int spawn = new Vector2Int(Width / 2, Height / 2);
        if (!candidates.Contains(spawn)) spawn = candidates.Count > 0 ? candidates[0] : spawn;
        Centres.Add(spawn);
        Dictionary<Vector2Int, int> distance = Distances(spawn);
        Vector2Int exit = spawn;
        foreach (Vector2Int p in candidates) if (distance[p] > distance[exit]) exit = p;
        Centres.Add(exit); // Index one is the exit; the others are encounter areas.
        while (Centres.Count < count)
        {
            Vector2Int best = spawn;
            float bestDistance = 0f;
            foreach (Vector2Int p in candidates)
            {
                float nearest = float.PositiveInfinity;
                foreach (Vector2Int centre in Centres) nearest = Mathf.Min(nearest, (p - centre).sqrMagnitude);
                if (nearest > bestDistance) { best = p; bestDistance = nearest; }
            }
            if (bestDistance < 4f) break;
            Centres.Add(best);
        }
    }

    private bool Protected(Vector2Int p)
    {
        if (guarded && (Centres[0] - p).sqrMagnitude <= EntranceRadius * EntranceRadius) return true;
        foreach (Vector2Int centre in Centres) if ((centre - p).sqrMagnitude < 10) return true;
        return false;
    }

    private bool AddLava(CaveParameters caves)
    {
        int bridgeWidth = Mathf.Clamp(caves.BridgeWidth, 1, 3);
        if (caves.RequireBridge && !AddRequiredRiver(bridgeWidth)) return false;
        for (int pool = 0; pool < Mathf.Clamp(caves.LavaPools, 0, 4); pool++)
        {
            bool placed = false;
            for (int attempt = 0; attempt < 300 && !placed; attempt++)
            {
                var p = new Vector2Int(random.Next(3, Width - 4), random.Next(3, Height - 4));
                var cells = new List<Vector2Int>();
                cells.Add(p);
                foreach (Vector2Int direction in Directions) cells.Add(p + direction);
                cells.Add(p + Vector2Int.one);
                if (!ValidLava(cells)) continue;
                foreach (Vector2Int cell in cells) Lava[cell.x, cell.y] = true;
                if (!Connected()) { foreach (Vector2Int cell in cells) Lava[cell.x, cell.y] = false; continue; }
                Pools.Add(p);
                placed = true;
            }
            if (!placed) return false;
        }
        int minLength = Mathf.Clamp(caves.MinRiverLength, 5, 8);
        int maxLength = Mathf.Clamp(caves.MaxRiverLength, minLength, 12);
        // Long or multiple rivers have fewer legal starts. Keep the original
        // sampling budget on the default path so retries replay the same seeds.
        int riverAttempts = caves.LavaRivers > 1 || maxLength > 10 ? 2500 : 500;
        int firstRiver = caves.RequireBridge ? 1 : 0;
        for (int river = firstRiver; river < Mathf.Clamp(caves.LavaRivers, 0, 3); river++)
        {
            bool placed = false;
            var cells = new List<Vector2Int>(maxLength);
            for (int attempt = 0; attempt < riverAttempts && !placed; attempt++)
            {
                var start = new Vector2Int(random.Next(3, Width - 3), random.Next(3, Height - 3));
                Vector2Int direction = Directions[random.Next(2)];
                int length = random.Next(minLength, maxLength + 1);
                cells.Clear();
                for (int i = 0; i < length; i++) cells.Add(start + direction * i);
                if (!ValidLava(cells)) continue;
                placed = TryRiver(cells, bridgeWidth, false);
            }
            if (!placed) return false;
        }
        return true;
    }

    // Any mandatory river must cut a spawn-to-exit path. Try wall-to-wall
    // runs through one shortest path, keeping encounter centres on dry land.
    private bool AddRequiredRiver(int bridgeWidth)
    {
        var distance = Distances(Centres[0]);
        var path = new List<Vector2Int>();
        Vector2Int p = Centres[1];
        while (p != Centres[0])
        {
            path.Add(p);
            foreach (Vector2Int direction in Directions)
            {
                Vector2Int next = p + direction;
                if (distance.TryGetValue(next, out int d) && d == distance[p] - 1)
                {
                    p = next;
                    break;
                }
            }
        }
        while (path.Count > 0)
        {
            int index = random.Next(path.Count);
            p = path[index];
            path.RemoveAt(index);
            for (int axis = 0; axis < 2; axis++)
            {
                Vector2Int along = Directions[axis];
                Vector2Int across = Directions[1 - axis];
                Vector2Int start = p;
                while (Floor[start.x - along.x, start.y - along.y]) start -= along;
                var cells = new List<Vector2Int>();
                for (Vector2Int cell = start; Floor[cell.x, cell.y]; cell += along)
                {
                    if (Protected(cell)) break;
                    cells.Add(cell);
                }
                Vector2Int end = start + along * cells.Count;
                if (Floor[end.x, end.y] || cells.Count < bridgeWidth + 2) continue;
                // Both banks must have room to enter and leave the entire bridge.
                int first = (cells.Count - bridgeWidth + 1) / 2;
                bool clear = true;
                for (int i = first; i < first + bridgeWidth; i++)
                {
                    Vector2Int a = cells[i] - across, b = cells[i] + across;
                    if (!Floor[a.x, a.y] || !Floor[b.x, b.y]) clear = false;
                }
                if (clear && TryRiver(cells, bridgeWidth, true)) return true;
            }
        }
        return false;
    }

    private bool TryRiver(List<Vector2Int> cells, int width, bool required)
    {
        foreach (Vector2Int cell in cells) Lava[cell.x, cell.y] = true;
        if (!required || !Distances(Centres[0]).ContainsKey(Centres[1]))
        {
            int first = (cells.Count - width + 1) / 2;
            for (int i = first; i < first + width; i++)
                Bridge[cells[i].x, cells[i].y] = true;
            if (Connected()) return true;
        }
        foreach (Vector2Int cell in cells)
        {
            Lava[cell.x, cell.y] = false;
            Bridge[cell.x, cell.y] = false;
        }
        return false;
    }

    private bool ValidLava(List<Vector2Int> cells)
    {
        foreach (Vector2Int p in cells)
        {
            if (p.x < 2 || p.y < 2 || p.x >= Width - 2 || p.y >= Height - 2 || Protected(p)) return false;
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
                if (!Floor[p.x + dx, p.y + dy] || Lava[p.x + dx, p.y + dy]) return false;
        }
        return true;
    }

    public Dictionary<Vector2Int, int> Distances(Vector2Int start)
    {
        var distances = new Dictionary<Vector2Int, int>();
        var queue = new Queue<Vector2Int>();
        if (!Walkable(start.x, start.y)) return distances;
        distances[start] = 0;
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            Vector2Int p = queue.Dequeue();
            foreach (Vector2Int direction in Directions)
            {
                Vector2Int next = p + direction;
                if (!Walkable(next.x, next.y) || distances.ContainsKey(next)) continue;
                distances[next] = distances[p] + 1;
                queue.Enqueue(next);
            }
        }
        return distances;
    }

    private int CountWalkable()
    {
        int count = 0;
        for (int x = 0; x < Width; x++) for (int y = 0; y < Height; y++) if (Walkable(x, y)) count++;
        return count;
    }

    private bool Connected() => Distances(Centres[0]).Count == CountWalkable();
}
