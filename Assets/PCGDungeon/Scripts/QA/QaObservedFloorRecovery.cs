using System.Collections.Generic;
using UnityEngine;

// Recovery on the dungeons' unit floor lattice. Candidates must already be
// observed, have physical footing, and accept the player's real capsule.
internal sealed class QaObservedFloorRecovery
{
    private static readonly Vector2Int[] Neighbors =
        { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down };
    private readonly CharacterController actor;
    private readonly ModelSensorPackage sensors;
    private readonly bool surveyFloor;
    private readonly HashSet<Vector2Int> visited = new HashSet<Vector2Int>();
    private readonly HashSet<Vector2Int> surveyedFloor = new HashSet<Vector2Int>();
    private readonly Dictionary<Vector2Int, int> lastDestination = new Dictionary<Vector2Int, int>();
    private readonly List<Vector2Int> path = new List<Vector2Int>();
    private readonly RaycastHit[] hits = new RaycastHit[20];
    private readonly Collider[] overlaps = new Collider[20];
    private QaNavigationCapsule capsule;
    private Bounds? routeGoal;
    private int lastNewTile;
    private int retryAt;
    private int pathIndex;
    private float bestDistance;
    private int lastProgress;
    private Vector2Int? lastSurveyTile;
    private int lastSurveyAt;

    public QaObservedFloorRecovery(CharacterController actor, ModelSensorPackage sensors, bool surveyFloor)
    {
        this.actor = actor;
        this.sensors = sensors;
        this.surveyFloor = surveyFloor;
    }

    public bool TryMove(Bounds? goal, int step, bool navigationExhausted, float moveDistance, out Vector3 movement)
    {
        Vector3 position = actor.transform.position;
        if (visited.Add(TileAt(position)))
            lastNewTile = step;
        movement = Vector3.zero;

        if (routeGoal != goal && (!surveyFloor || !routeGoal.HasValue || !goal.HasValue ||
            (routeGoal.Value.center - goal.Value.center).sqrMagnitude > 0.16f))
        {
            path.Clear();
            routeGoal = goal;
        }
        if (pathIndex < path.Count)
        {
            Vector3 delta = WorldPoint(path[pathIndex], position.y) - position;
            float distance = delta.magnitude;
            if (distance <= 0.06f)
            {
                pathIndex++;
                bestDistance = float.PositiveInfinity;
            }
            else if (distance < bestDistance - 0.025f)
            {
                bestDistance = distance;
                lastProgress = step;
            }
            else if (step - lastProgress >= 12)
            {
                path.Clear();
                retryAt = step + 12;
            }
        }

        if (pathIndex >= path.Count)
        {
            // A completed recovery returns control to the learned mover once
            // the player reaches a fresh viewpoint or an interaction area.
            if (path.Count > 0)
            {
                path.Clear();
                retryAt = step + (surveyFloor ? 3 : 12);
            }
            if (step < retryAt || (!navigationExhausted && step - lastNewTile < 100))
                return false;
            if (!Plan(position, goal, step))
            {
                retryAt = step + 20;
                return false;
            }
        }

        Vector3 target = WorldPoint(path[pathIndex], position.y);
        movement = Vector3.ClampMagnitude((target - position) / moveDistance, 1f);
        return true;
    }

    private bool Plan(Vector3 position, Bounds? goal, int step)
    {
        capsule = new QaNavigationCapsule(actor);
        Vector2Int origin = TileAt(position);
        if (surveyFloor)
            SurveyFloor(position, origin, step);
        var available = new Dictionary<Vector2Int, bool>();
        var queue = new Queue<Vector2Int>();
        var distances = new Dictionary<Vector2Int, int>();
        var parents = new Dictionary<Vector2Int, Vector2Int>();

        // Start from any nearby observed tile that the current capsule can reach.
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
        {
            Vector2Int tile = origin + new Vector2Int(x, z);
            Vector3 point = WorldPoint(tile, position.y);
            if ((point - position).sqrMagnitude > 2.25f || !CanStand(tile, available) ||
                !PassageClear(position, point))
                continue;
            queue.Enqueue(tile);
            parents.Add(tile, tile);
            distances.Add(tile, 0);
        }

        Vector2Int? destination = null;
        float bestScore = float.NegativeInfinity;
        while (queue.Count > 0 && distances.Count < 6000)
        {
            Vector2Int tile = queue.Dequeue();
            Vector3 point = WorldPoint(tile, position.y);
            int cost = distances[tile];
            float range = (point - position).sqrMagnitude;
            bool coolingDown = lastDestination.TryGetValue(tile, out int last) && step - last < 200;
            if (range > 0.2f && !coolingDown && goal.HasValue && goal.Value.SqrDistance(point) < 0.85f)
            {
                destination = tile;
                break;
            }

            if (surveyFloor && !goal.HasValue && range > 1f && !coolingDown && !visited.Contains(tile))
            {
                // Visit the nearest unused viewpoint before sweeping a previously explored branch.
                destination = tile;
                break;
            }

            if (range > 2.25f && !coolingDown)
            {
                // Prefer new nearby viewpoints, then return to an older area
                // when every currently connected tile has been visited.
                float score = (visited.Contains(tile) ? 0f : 1000f) - cost * 0.5f;
                if (goal.HasValue) score -= 0.15f * Vector3.Distance(point, goal.Value.center);
                if (score > bestScore)
                {
                    bestScore = score;
                    destination = tile;
                }
            }
            foreach (Vector2Int direction in Neighbors)
            {
                Vector2Int next = tile + direction;
                if (distances.ContainsKey(next) || !CanStand(next, available) ||
                    !PassageClear(point, WorldPoint(next, position.y)))
                    continue;
                distances.Add(next, cost + 1);
                parents.Add(next, tile);
                queue.Enqueue(next);
            }
        }

        if (!destination.HasValue)
            return false;
        Vector2Int current = destination.Value;
        lastDestination[current] = step;
        path.Clear();
        while (parents[current] != current)
        {
            path.Add(current);
            current = parents[current];
        }
        if ((WorldPoint(current, position.y) - position).sqrMagnitude > 0.0036f)
            path.Add(current);
        path.Reverse();
        pathIndex = 0;
        lastProgress = step;
        bestDistance = float.PositiveInfinity;
        return path.Count > 0;
    }

    private bool CanStand(Vector2Int tile, Dictionary<Vector2Int, bool> available)
    {
        if (available.TryGetValue(tile, out bool fit))
            return fit;
        Vector3 point = WorldPoint(tile, capsule.Position.y);
        var grid = sensors.Grid;
        ModelMapCell cell = grid.ReadCell(grid.CellAt(point));
        Vector3 offset = point - capsule.Position;
        fit = (cell.Observed && !cell.Wall || surveyedFloor.Contains(tile)) && HasFloor(point);
        if (fit)
        {
            int count = Physics.OverlapCapsuleNonAlloc(capsule.Bottom + offset, capsule.Top + offset,
                capsule.Radius, overlaps, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (Obstacle(overlaps[i])) { fit = false; break; }
        }
        available.Add(tile, fit);
        return fit;
    }

    private void SurveyFloor(Vector3 position, Vector2Int tile, int step)
    {
        if (tile == lastSurveyTile && step - lastSurveyAt < 30)
            return;
        lastSurveyTile = tile;
        lastSurveyAt = step;
        float range = Mathf.Min(sensors.RayRange, 8f);
        int radius = Mathf.CeilToInt(range);
        Vector3 eye = position + Vector3.up * 0.6f;
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            var candidate = new Vector2Int(tile.x + x, tile.y + z);
            if (surveyedFloor.Contains(candidate))
                continue;
            Vector3 point = WorldPoint(candidate, position.y);
            if ((point - position).sqrMagnitude > range * range)
                continue;
            // Horizontal rays can straddle the center of a one-tile opening.
            // Verify the center itself is in view before looking for footing there.
            if (Physics.Linecast(eye, point + Vector3.up * 0.6f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore))
                continue;
            if (HasFloor(point))
                surveyedFloor.Add(candidate);
        }
    }

    private bool PassageClear(Vector3 from, Vector3 to)
    {
        Vector3 delta = to - from;
        if (delta.sqrMagnitude < 0.0025f)
            return true;
        Vector3 shift = from - capsule.Position;
        int count = Physics.CapsuleCastNonAlloc(capsule.Bottom + shift, capsule.Top + shift, capsule.Radius,
            delta.normalized, hits, delta.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (Obstacle(hits[i].collider)) return false;
        return true;
    }

    public bool HasFloor(Vector3 point)
    {
        int count = Physics.RaycastNonAlloc(point + Vector3.up * 0.3f, Vector3.down, hits, 1.8f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (hits[i].collider.CompareTag("Floor")) return true;
        return false;
    }

    public bool CanMoveTo(Vector3 point)
    {
        capsule = new QaNavigationCapsule(actor);
        return HasFloor(point) && PassageClear(capsule.Position, point);
    }

    private bool Obstacle(Collider hit) =>
        !hit.transform.IsChildOf(actor.transform) && !hit.CompareTag("Floor") &&
        hit.GetComponentInParent<QaLootPickup>() == null;

    private static Vector2Int TileAt(Vector3 point) =>
        new Vector2Int(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.z));

    private static Vector3 WorldPoint(Vector2Int tile, float height) => new Vector3(tile.x, height, tile.y);
}
