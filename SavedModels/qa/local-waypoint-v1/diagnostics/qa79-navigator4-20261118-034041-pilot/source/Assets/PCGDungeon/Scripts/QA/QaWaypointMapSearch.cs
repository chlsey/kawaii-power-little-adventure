using System;
using System.Collections.Generic;
using UnityEngine;

// Resumable search over previously observed floor. Only a live capsule check can publish a leg.
internal sealed class QaWaypointMapSearch
{
    public const int Budget = 256;
    public bool ForExit { get; }
    public bool Finished { get; private set; }
    public int LastExpansions { get; private set; }
    public readonly List<Vector3> Path = new List<Vector3>();
    private readonly ModelSensorGrid grid;
    private readonly Vector2Int start, exitCell;
    private readonly Bounds exitBounds;
    private readonly float height;
    private readonly Func<Vector2Int, bool> excluded;
    private readonly Func<Vector3, bool> freshFrontier;
    private readonly Dictionary<Vector2Int, Vector2Int> parent = new Dictionary<Vector2Int, Vector2Int>();
    private readonly Dictionary<Vector2Int, int> cost = new Dictionary<Vector2Int, int>();
    private readonly SortedSet<Entry> open = new SortedSet<Entry>();
    private int sequence;

    private readonly struct Entry : IComparable<Entry>
    {
        public readonly Vector2Int Cell;
        public readonly int Cost;
        private readonly int priority, sequence;
        public Entry(Vector2Int cell, int cost, int priority, int sequence)
        { Cell = cell; Cost = cost; this.priority = priority; this.sequence = sequence; }
        public int CompareTo(Entry other)
        {
            int order = priority.CompareTo(other.priority);
            if (order == 0) order = sequence.CompareTo(other.sequence);
            return order;
        }
    }

    public QaWaypointMapSearch(ModelSensorGrid grid, Vector3 origin, bool forExit, Bounds exitBounds,
        Func<Vector2Int, bool> excluded, Func<Vector3, bool> freshFrontier)
    {
        this.grid = grid;
        this.excluded = excluded;
        this.freshFrontier = freshFrontier;
        this.exitBounds = exitBounds;
        ForExit = forExit;
        start = ModelSensorGrid.WorldToCell(origin);
        exitCell = ModelSensorGrid.WorldToCell(exitBounds.center);
        height = origin.y;
        cost[start] = 0;
        parent[start] = start;
        open.Add(new Entry(start, 0, 0, sequence++));
    }

    public void Advance()
    {
        LastExpansions = 0;
        while (open.Count > 0 && LastExpansions < Budget)
        {
            Entry entry = open.Min;
            open.Remove(entry);
            LastExpansions++;
            Vector2Int cell = entry.Cell;
            if (cost[cell] != entry.Cost) continue;
            Vector3 point = QaObservedRoutePlanner.Point(cell, height);
            if (cell != start && IsDestination(cell, point))
            {
                for (Vector2Int p = cell; p != start; p = parent[p])
                    Path.Add(QaObservedRoutePlanner.Point(p, height));
                Path.Reverse();
                Finished = true;
                return;
            }
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                var next = cell + new Vector2Int(dx, dz);
                if (!OpenFloor(next)) continue;
                bool diagonal = dx != 0 && dz != 0;
                if (diagonal && (!OpenFloor(cell + new Vector2Int(dx, 0)) ||
                    !OpenFloor(cell + new Vector2Int(0, dz)))) continue;
                int nextCost = entry.Cost + (diagonal ? 14 : 10);
                if (cost.TryGetValue(next, out int old) && old <= nextCost) continue;
                cost[next] = nextCost;
                parent[next] = cell;
                int priority = nextCost;
                if (ForExit)
                {
                    int x = Mathf.Abs(next.x - exitCell.x), z = Mathf.Abs(next.y - exitCell.y);
                    priority += 10 * Mathf.Max(x, z) + 4 * Mathf.Min(x, z);
                }
                open.Add(new Entry(next, nextCost, priority, sequence++));
            }
        }
        Finished = open.Count == 0;
    }

    private bool OpenFloor(Vector2Int cell)
    {
        ModelMapCell value = grid.ReadCell(cell);
        return value.Observed && !value.Wall && !excluded(cell);
    }

    private bool IsDestination(Vector2Int cell, Vector3 point)
    {
        if (ForExit)
        {
            Vector3 closest = exitBounds.ClosestPoint(point);
            return Mathf.Abs(closest.x - point.x) < 0.01f && Mathf.Abs(closest.z - point.z) < 0.01f;
        }
        bool frontier = !grid.ReadCell(cell + Vector2Int.right).Observed ||
            !grid.ReadCell(cell + Vector2Int.left).Observed || !grid.ReadCell(cell + Vector2Int.up).Observed ||
            !grid.ReadCell(cell + Vector2Int.down).Observed;
        return frontier && freshFrontier(point);
    }
}
