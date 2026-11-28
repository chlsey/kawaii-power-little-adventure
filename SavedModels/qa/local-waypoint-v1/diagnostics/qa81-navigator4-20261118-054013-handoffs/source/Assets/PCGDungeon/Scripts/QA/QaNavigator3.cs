using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Observed-space exploration, persistent discoveries, and retained exit routes.</summary>
public sealed class QaNavigator3 : IQaMeasuredNavigator
{
    public const int ExpansionBudget = 256, QueryBudget = 64;
    private const int MissingWaypointRecoverySteps = 10;
    private const float Step = 0.125f;
    private ModelSensorPackage sensors;
    private CharacterController actor;
    private ModelSensorGrid grid;
    private QaNavigationCapsule body;
    private int journal, queries, expansions, exitVersion, stalled, failures, routeIndex;
    private int objectVersion;
    private int assignmentCursor = -1;
    private int unguidedSteps;
    private float cachedRadius;
    private float bestRemaining;
    private bool recovering;
    private bool unguidedRetreatUsed;
    private Vector3 goal;
    private IEnumerator<int> search;
    private readonly HashSet<Vector2Int> frontier = new HashSet<Vector2Int>();
    private readonly Dictionary<Vector2Int, bool> occupancy = new Dictionary<Vector2Int, bool>();
    private readonly Dictionary<Edge, bool> edges = new Dictionary<Edge, bool>();
    private readonly List<Vector3> safePositions = new List<Vector3>();
    private readonly List<Deferred> deferred = new List<Deferred>();
    private readonly List<double> timings = new List<double>();
    public IReadOnlyList<double> Timings => timings;
    public int MaxExpansions { get; private set; }
    public int MaxQueries { get; private set; }
    public int GoalVersion { get; private set; }
    public int RouteVersion { get; private set; }
    public int InterruptedWaypoints { get; private set; }
    public int WaypointArrivals { get; private set; }
    public int RecoveryAttempts { get; private set; }
    public bool HasWaypoint { get; private set; }
    public Vector3 Waypoint { get; private set; }
    public int WaypointVersion { get; private set; }
    public string Status { get; private set; } = "reset";
    public float MaxWaypointDistance { get; set; } = 10f;
    public bool HasGoal { get; private set; }
    public bool GoalIsExit { get; private set; }
    public Vector2Int GoalCell => ModelSensorGrid.WorldToCell(goal);
    public List<Vector3> Route { get; } = new List<Vector3>();
    public event Action<string> DiagnosticEvent;
    public int Replans { get; private set; }
    public int AbandonedGoals { get; private set; }
    public int PlannerBuilds { get; private set; }
    public int GoalSelections { get; private set; }
    public int RouteSearches { get; private set; }
    public int GoalSearchSkips { get; private set; }
    public int RefinementChecks { get; private set; }
    public int RefinedCells { get; private set; }
    public int ExcludedCount => deferred.Count;
    public Vector3[] ExcludedFrontiers => deferred.ConvertAll(d => d.Position).ToArray();
    public double PlanningMilliseconds { get; private set; }
    public QaObservedRoutePlanner PlannerSnapshot => null;

    private sealed class Deferred { public Vector3 Position; public int Revision; }
    private readonly struct Edge : IEquatable<Edge>
    {
        private readonly Vector2Int a, b;
        public Edge(Vector2Int a, Vector2Int b) { this.a = a; this.b = b; }
        public bool Equals(Edge other) => a == other.a && b == other.b;
        public override bool Equals(object other) => other is Edge edge && Equals(edge);
        public override int GetHashCode() => a.GetHashCode() * 397 ^ b.GetHashCode();
    }

    public void Reset()
    {
        search?.Dispose(); search = null; grid = null; journal = 0;
        frontier.Clear(); occupancy.Clear(); edges.Clear(); safePositions.Clear(); deferred.Clear();
        Route.Clear(); timings.Clear(); HasGoal = HasWaypoint = GoalIsExit = recovering = false;
        Waypoint = goal = Vector3.zero; Status = "reset";
        WaypointVersion = GoalVersion = RouteVersion = Replans = AbandonedGoals = 0;
        PlannerBuilds = GoalSelections = RouteSearches = GoalSearchSkips = 0;
        RefinementChecks = RefinedCells = InterruptedWaypoints = WaypointArrivals = RecoveryAttempts = 0;
        MaxQueries = MaxExpansions = stalled = failures = exitVersion = routeIndex = 0;
        bestRemaining = float.PositiveInfinity; PlanningMilliseconds = 0; lastFailedRevision = -1;
        objectVersion = -1; cachedRadius = 0f;
        assignmentCursor = -1;
        unguidedSteps = 0;
        unguidedRetreatUsed = false;
    }

    public void Advance(ModelSensorPackage perception, CharacterController character, bool actionCompleted)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        queries = expansions = 0;
        try
        {
            if (grid != perception.Grid) { Reset(); grid = perception.Grid; PlannerBuilds++; }
            sensors = perception; actor = character; body = new QaNavigationCapsule(actor);
            sensors.TrackSemanticObjects = true;
            if (objectVersion != sensors.Memory.Version || Mathf.Abs(cachedRadius - body.Radius) > 0.0001f)
            {
                occupancy.Clear(); edges.Clear(); objectVersion = sensors.Memory.Version; cachedRadius = body.Radius;
                lastFailedRevision = -1;
            }
            UpdateKnowledge();
            AdvanceCore(actionCompleted);
        }
        finally
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            PlanningMilliseconds += ms; timings.Add(ms);
            MaxQueries = Math.Max(MaxQueries, queries); MaxExpansions = Math.Max(MaxExpansions, expansions);
        }
    }

    private void UpdateKnowledge()
    {
        // Only cells touched by discoveries and their neighbours can change frontier membership.
        while (journal < grid.Discoveries.Count)
        {
            Vector2Int changed = grid.Discoveries[journal++];
            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                Vector2Int cell = changed + new Vector2Int(x, z);
                ModelMapCell value = grid.ReadCell(cell);
                bool boundary = false;
                if (value.Observed && !value.Wall)
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (!grid.ReadCell(cell + new Vector2Int(dx, dz)).Observed) boundary = true;
                if (boundary) frontier.Add(cell); else frontier.Remove(cell);
            }
            // New obstacles invalidate nearby cached clearance; unrelated discoveries retain routes.
            if (grid.ReadCell(changed).Wall)
            {
                int extent = Mathf.CeilToInt((body.Radius + 0.4f) / Step);
                Vector2Int center = changed * 2 + Vector2Int.one;
                for (int z = -extent; z <= extent; z++)
                for (int x = -extent; x <= extent; x++) occupancy.Remove(center + new Vector2Int(x, z));
                edges.Clear();
            }
            deferred.RemoveAll(d => Distance(d.Position, Center(changed)) < 2f && d.Revision < grid.NavigationVersion);
        }
    }

    private void AdvanceCore(bool completed)
    {
        Vector3 position = body.Position;
        if (safePositions.Count == 0 || Distance(position, safePositions[safePositions.Count - 1]) >= 1f)
            safePositions.Add(position);
        if (HasWaypoint) unguidedSteps = 0;
        else if (completed && !unguidedRetreatUsed && ++unguidedSteps >= MissingWaypointRecoverySteps)
        {
            unguidedSteps = 0;
            // Reserve this update's clearance budget before a pending search can consume it.
            if (TryBacktrack(2f, 4f))
            {
                // Keep useful search progress; repeated retreats must not starve the pending route.
                unguidedRetreatUsed = true;
                lastFailedRevision = -1; RecoveryAttempts++;
                DiagnosticEvent?.Invoke("no_waypoint_recovery");
                return;
            }
        }
        if (sensors.Memory.ExitVersion != exitVersion)
        {
            exitVersion = sensors.Memory.ExitVersion;
            if (!GoalIsExit)
            {
                search?.Dispose(); search = null;
                // Search for the new exit while retaining a still-valid exploration instruction.
                StartSearch(false);
            }
        }
        if (HasWaypoint)
        {
            float tolerance = recovering ? 0.2f : 0.5f;
            if (GoalIsExit && routeIndex == Route.Count - 1) tolerance = 0.1f;
            bool arrived = Distance(position, Waypoint) <= tolerance;
            // At a corner, arrival also requires a clear handoff to the next route point.
            if (arrived && !recovering && routeIndex + 1 < Route.Count)
                arrived = Segment(position, Route[routeIndex + 1]) == 1;
            if (arrived)
            {
                WaypointArrivals++; HasWaypoint = false; stalled = 0;
                DiagnosticEvent?.Invoke("waypoint_arrived");
                if (recovering)
                {
                    recovering = false;
                    if (search == null) StartSearch(true);
                }
                else
                {
                    routeIndex++;
                    assignmentCursor = -1;
                    if (routeIndex >= Route.Count)
                    {
                        if (!GoalIsExit) { DeferGoal(); HasGoal = false; }
                        else Status = "awaiting_exit";
                    }
                }
            }
            else if (Segment(position, Waypoint) == 0)
            {
                Interrupt("segment_invalid"); edges.Clear(); occupancy.Clear(); StartSearch(true);
            }
            if (completed && HasWaypoint)
            {
                float remaining = RemainingDistance(position);
                if (bestRemaining - remaining >= 0.05f) { bestRemaining = remaining; stalled = 0; }
                else stalled++;
                if (stalled >= 20)
                {
                    Interrupt("progress_stalled"); stalled = 0;
                    failures++; RecoveryAttempts++;
                    if (failures == 1) { edges.Clear(); occupancy.Clear(); StartSearch(true); }
                    else if (failures == 2 && TryBacktrack()) return;
                    else { DeferGoal(); HasGoal = false; AbandonedGoals++; StartSearch(false); }
                }
            }
        }
        if (search != null)
        {
            if (!search.MoveNext()) { search.Dispose(); search = null; }
        }
        if (!HasWaypoint && HasGoal && routeIndex < Route.Count && search == null)
        {
            AssignWaypoint();
            if (!HasWaypoint && Status == "route_blocked")
            {
                failures++; RecoveryAttempts++;
                DiagnosticEvent?.Invoke("route_has_no_waypoint");
                if (failures == 1) { occupancy.Clear(); edges.Clear(); StartSearch(true); }
                else if (failures == 2 && TryBacktrack()) return;
                else
                {
                    DeferGoal(); HasGoal = false; Route.Clear(); AbandonedGoals++;
                    Status = "blocked"; lastFailedRevision = grid.NavigationVersion;
                }
            }
        }
        if (!HasWaypoint && search == null && (!HasGoal || routeIndex >= Route.Count))
        {
            if (Status == "blocked" && lastFailedRevision == grid.NavigationVersion) { GoalSearchSkips++; return; }
            StartSearch(false);
        }
    }

    private int lastFailedRevision = -1;
    private void StartSearch(bool retained)
    {
        search?.Dispose();
        if (retained) Replans++; else GoalSelections++;
        RouteSearches++;
        search = FindRoute(retained).GetEnumerator();
        if (!HasWaypoint) Status = "planning";
    }

    private sealed class Candidate
    {
        public Vector3 Point;
        public bool Exit;
        public int GroupSize;
        public Bounds Bounds;
    }

    private List<Candidate> Candidates(bool retained)
    {
        var result = new List<Candidate>();
        if (retained && HasGoal)
        {
            Bounds bounds = default;
            if (GoalIsExit)
                foreach (QaDiscoveryMemory.Record record in sensors.Memory.Records)
                    if (record.Kind == QaDiscoveryKind.Exit && Distance(record.Position, goal) < 0.01f) bounds = record.Bounds;
            result.Add(new Candidate { Point = goal, Exit = GoalIsExit, Bounds = bounds }); return result;
        }
        foreach (QaDiscoveryMemory.Record record in sensors.Memory.Records)
            if (record.Kind == QaDiscoveryKind.Exit && !IsDeferred(record.Position))
                result.Add(new Candidate { Point = record.Position, Exit = true, Bounds = record.Bounds });
        if (result.Count > 0) return result;
        var remaining = new HashSet<Vector2Int>(frontier);
        var queue = new Queue<Vector2Int>();
        while (remaining.Count > 0)
        {
            Vector2Int first = default;
            foreach (Vector2Int cell in remaining) { first = cell; break; }
            var group = new List<Vector2Int>(); queue.Enqueue(first); remaining.Remove(first);
            while (queue.Count > 0)
            {
                Vector2Int cell = queue.Dequeue(); group.Add(cell);
                for (int z = -1; z <= 1; z++)
                for (int x = -1; x <= 1; x++)
                {
                    Vector2Int next = cell + new Vector2Int(x, z);
                    if (remaining.Remove(next)) queue.Enqueue(next);
                }
            }
            foreach (Vector2Int cell in group)
            {
                Vector3 point = Center(cell);
                if (Distance(point, body.Position) < 1.5f || IsDeferred(point)) continue;
                bool visited = false;
                foreach (Vector3 old in safePositions)
                    if (Distance(point, old) < 1.5f) { visited = true; break; }
                if (!visited) result.Add(new Candidate { Point = point, GroupSize = group.Count });
            }
        }
        return result;
    }

    private IEnumerable<int> FindRoute(bool retained)
    {
        List<Candidate> candidates = Candidates(retained);
        if (candidates.Count == 0)
        {
            HasGoal = false; Status = "blocked"; lastFailedRevision = grid.NavigationVersion;
            DiagnosticEvent?.Invoke("exploration_blocked"); yield break;
        }
        var targets = new Dictionary<Vector2Int, Candidate>();
        bool exitSearch = candidates.Count > 0 && candidates[0].Exit;
        foreach (Candidate candidate in candidates)
        {
            Vector2Int node = Node(candidate.Point);
            if (candidate.Exit)
            {
                // Route into the observed exit trigger, rather than to a ray-hit surface.
                int extentX = Mathf.Max(2, Mathf.CeilToInt(candidate.Bounds.extents.x / Step));
                int extentZ = Mathf.Max(2, Mathf.CeilToInt(candidate.Bounds.extents.z / Step));
                for (int z = -extentZ; z <= extentZ; z++)
                for (int x = -extentX; x <= extentX; x++)
                    targets[node + new Vector2Int(x, z)] = candidate;
            }
            else
                for (int z = -2; z <= 2; z++)
                for (int x = -2; x <= 2; x++)
                {
                    Vector2Int approach = node + new Vector2Int(x, z);
                    if (Known(Point(approach)) && (!targets.TryGetValue(approach, out Candidate old) || old.GroupSize < candidate.GroupSize))
                        targets[approach] = candidate;
                }
        }
        var open = new Heap();
        var costs = new Dictionary<Vector2Int, float>();
        var parents = new Dictionary<Vector2Int, Vector2Int>();
        var closed = new HashSet<Vector2Int>();
        Vector3 origin = body.Position;
        Vector2Int start = ModelSensorGrid.WorldToCell(origin) * 2 + Vector2Int.one;
        for (int z = -2; z <= 2; z++)
        for (int x = -2; x <= 2; x++)
        {
            if ((x & 1) != 0 || (z & 1) != 0) continue;
            Vector2Int node = start + new Vector2Int(x, z);
            int valid;
            while ((valid = Stand(node)) == -1) yield return 0;
            if (valid == 0) continue;
            while ((valid = SearchSegment(origin, Point(node))) == -1) yield return 0;
            if (valid == 0) continue;
            float distance = Distance(origin, Point(node));
            costs[node] = distance; parents[node] = node;
            open.Push(node, distance + Heuristic(node, candidates, exitSearch));
        }
        while (open.Count > 0)
        {
            if (expansions >= ExpansionBudget) yield return 0;
            Vector2Int current = open.Pop();
            if (!closed.Add(current)) continue;
            expansions++;
            if (targets.TryGetValue(current, out Candidate selected))
            {
                var path = new List<Vector3>(); Vector2Int cursor = current;
                path.Add(Point(cursor));
                while (parents[cursor] != cursor) { cursor = parents[cursor]; path.Add(Point(cursor)); }
                path.Reverse();
                if (HasWaypoint) Interrupt("exit_discovered");
                bool sameGoal = HasGoal && GoalIsExit == selected.Exit && Distance(goal, selected.Point) < 0.01f;
                goal = selected.Point; GoalIsExit = selected.Exit; HasGoal = true;
                if (!sameGoal) { GoalVersion++; failures = 0; }
                Route.Clear(); Route.AddRange(path); routeIndex = 0; RouteVersion++;
                assignmentCursor = -1;
                bestRemaining = float.PositiveInfinity; stalled = 0;
                AssignWaypoint();
                yield break;
            }
            int stride = (current.x & 1) != 0 && (current.y & 1) != 0 ? 2 : 1;
            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                if (x == 0 && z == 0) continue;
                Vector2Int next = current + new Vector2Int(x * stride, z * stride);
                if (closed.Contains(next)) continue;
                int valid;
                while ((valid = Stand(next)) == -1) yield return 0;
                if (valid == 0 && stride == 2 && NearWall(Point(current)))
                {
                    // Refine only an ambiguous coarse connection, rather than all wall-adjacent space.
                    next = current + new Vector2Int(x, z);
                    while ((valid = Stand(next)) == -1) yield return 0;
                }
                if (valid == 0 || closed.Contains(next)) continue;
                var edge = new Edge(current, next);
                if (!edges.TryGetValue(edge, out bool clear))
                {
                    while ((valid = SearchSegment(Point(current), Point(next))) == -1) yield return 0;
                    clear = valid == 1; edges[edge] = clear;
                }
                if (!clear) continue;
                float cost = costs[current] + Distance(Point(current), Point(next));
                if (costs.TryGetValue(next, out float oldCost) && oldCost <= cost) continue;
                costs[next] = cost; parents[next] = current;
                float priority = cost + Heuristic(next, candidates, exitSearch);
                if (targets.TryGetValue(next, out Candidate tie)) priority -= Mathf.Min(0.0001f, tie.GroupSize * 0.000001f);
                open.Push(next, priority);
            }
        }
        if (exitSearch && candidates.Count > 0)
        {
            foreach (Candidate candidate in candidates) deferred.Add(new Deferred { Position = candidate.Point, Revision = grid.NavigationVersion });
            HasGoal = false; Status = "exit_blocked";
        }
        else
        {
            if (retained && HasGoal) DeferGoal();
            if (!HasWaypoint) { HasGoal = false; Route.Clear(); }
            Status = "blocked"; lastFailedRevision = grid.NavigationVersion;
            DiagnosticEvent?.Invoke("exploration_blocked");
        }
    }

    private float Heuristic(Vector2Int node, List<Candidate> candidates, bool exitSearch)
    {
        float bestSquared = float.PositiveInfinity;
        Vector3 point = Point(node);
        foreach (Candidate candidate in candidates)
        {
            float dx = point.x - candidate.Point.x, dz = point.z - candidate.Point.z;
            bestSquared = Mathf.Min(bestSquared, dx * dx + dz * dz);
        }
        float radius = 0.4f;
        if (exitSearch)
            foreach (Candidate candidate in candidates)
                radius = Mathf.Max(radius, candidate.Bounds.extents.magnitude);
        return Mathf.Max(0f, Mathf.Sqrt(bestSquared) - radius);
    }

    private void AssignWaypoint()
    {
        Vector3 position = body.Position;
        int selected = -1;
        int first = assignmentCursor < 0 ? Route.Count - 1 : assignmentCursor;
        for (int i = first; i >= routeIndex; i--)
        {
            if (Distance(position, Route[i]) > Mathf.Min(MaxWaypointDistance, sensors.RayRange)) continue;
            int valid = Segment(position, Route[i]);
            if (valid == -1)
            {
                // Resume this scan next action; restarting the far end can starve a valid corner forever.
                assignmentCursor = i; Status = "planning"; return;
            }
            if (valid == 1 && Distance(position, Route[i]) > 0.15f) { selected = i; break; }
        }
        assignmentCursor = -1;
        if (selected < 0) { Status = "route_blocked"; return; }
        routeIndex = selected; Waypoint = Route[selected]; HasWaypoint = true; WaypointVersion++;
        recovering = false; unguidedRetreatUsed = false;
        bestRemaining = RemainingDistance(position); stalled = 0;
        Status = GoalIsExit ? "exit" : "exploring";
        DiagnosticEvent?.Invoke("route_assigned");
    }

    private float RemainingDistance(Vector3 position)
    {
        if (recovering) return Distance(position, Waypoint);
        float length = Distance(position, Waypoint);
        for (int i = routeIndex + 1; i < Route.Count; i++) length += Distance(Route[i - 1], Route[i]);
        return length;
    }

    private bool TryBacktrack(float minimumDistance = 0.75f, float maximumDistance = 2f)
    {
        for (int i = safePositions.Count - 1; i >= 0; i--)
        {
            float distance = Distance(body.Position, safePositions[i]);
            if (distance < minimumDistance || distance > maximumDistance) continue;
            if (Segment(body.Position, safePositions[i]) != 1) continue;
            Waypoint = safePositions[i]; HasWaypoint = recovering = true; WaypointVersion++;
            bestRemaining = distance; Status = "recovering";
            DiagnosticEvent?.Invoke("escape_assigned"); return true;
        }
        return false;
    }

    private void Interrupt(string reason)
    {
        if (HasWaypoint) { InterruptedWaypoints++; HasWaypoint = false; DiagnosticEvent?.Invoke(reason); }
    }
    private void DeferGoal()
    {
        deferred.Add(new Deferred { Position = goal, Revision = grid.NavigationVersion });
    }
    private bool IsDeferred(Vector3 point)
    {
        foreach (Deferred old in deferred) if (Distance(old.Position, point) < 1.5f) return true;
        return false;
    }

    private Vector2Int Node(Vector3 point) => new Vector2Int(Mathf.RoundToInt(point.x / Step), Mathf.RoundToInt(point.z / Step));
    private Vector3 Point(Vector2Int node) => new Vector3(node.x * Step, body.Position.y, node.y * Step);
    private Vector3 Center(Vector2Int cell) => new Vector3((cell.x + 0.5f) * 0.25f, body.Position.y, (cell.y + 0.5f) * 0.25f);
    private static float Distance(Vector3 a, Vector3 b) => QaNavigationCoordinator.Distance(a, b);
    private bool Known(Vector3 point) => grid.ReadCell(ModelSensorGrid.WorldToCell(point)).Observed;
    private bool NearWall(Vector3 point)
    {
        foreach (QaDiscoveryMemory.Record record in sensors.Memory.Records)
            if (record.Kind != QaDiscoveryKind.Exit && Distance(point, record.Position) <
                Mathf.Max(record.Bounds.extents.x, record.Bounds.extents.z) + body.Radius + 0.25f)
                return true;
        Vector2Int cell = ModelSensorGrid.WorldToCell(point);
        int extent = Mathf.CeilToInt((body.Radius + 0.2f) / 0.25f);
        for (int z = -extent; z <= extent; z++)
        for (int x = -extent; x <= extent; x++)
            if (grid.ReadCell(cell + new Vector2Int(x, z)).Wall) return true;
        return false;
    }

    private int Stand(Vector2Int node)
    {
        Vector3 point = Point(node);
        if (!Known(point)) return 0;
        if (occupancy.TryGetValue(node, out bool clear)) return clear ? 1 : 0;
        if (!NearWall(point)) { occupancy[node] = true; return 1; }
        if (queries >= QueryBudget) return -1;
        queries++; RefinementChecks++;
        Vector3 shift = point - body.Position;
        clear = true;
        foreach (Collider hit in Physics.OverlapCapsule(body.Bottom + shift, body.Top + shift, body.Radius,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (Blocks(hit)) { clear = false; break; }
        occupancy[node] = clear;
        if (clear && grid.ReadCell(ModelSensorGrid.WorldToCell(point)).Wall) RefinedCells++;
        return clear ? 1 : 0;
    }

    // One physical-radius rule for routes, live waypoints, and backtracking. Unknown stays unknown.
    private int SearchSegment(Vector3 from, Vector3 to)
    {
        int samples = Mathf.Max(1, Mathf.CeilToInt(Distance(from, to) / (Step * 0.5f)));
        for (int i = 0; i <= samples; i++) if (!Known(Vector3.Lerp(from, to, i / (float)samples))) return 0;
        if (NearWall(from) || NearWall(to))
        {
            // Search already checked both endpoint occupancies; cache one sweep per edge.
            if (queries >= QueryBudget) return -1;
            queries++;
            Vector3 shift = from - body.Position, delta = to - from;
            foreach (RaycastHit hit in Physics.CapsuleCastAll(body.Bottom + shift, body.Top + shift, body.Radius,
                delta.normalized, delta.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (Blocks(hit.collider)) return 0;
        }
        return 1;
    }

    private int Segment(Vector3 from, Vector3 to)
    {
        int samples = Mathf.Max(1, Mathf.CeilToInt(Distance(from, to) / (Step * 0.5f)));
        for (int i = 0; i <= samples; i++) if (!Known(Vector3.Lerp(from, to, i / (float)samples))) return 0;
        if (queries + 3 > QueryBudget) return -1;
        Vector3 shift = from - body.Position, delta = to - from;
        queries++;
        foreach (Collider hit in Physics.OverlapCapsule(body.Bottom + shift, body.Top + shift, body.Radius,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) if (Blocks(hit)) return 0;
        queries++;
        foreach (RaycastHit hit in Physics.CapsuleCastAll(body.Bottom + shift, body.Top + shift, body.Radius,
            delta.normalized, delta.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (Blocks(hit.collider)) return 0;
        queries++;
        foreach (Collider hit in Physics.OverlapCapsule(body.Bottom + shift + delta, body.Top + shift + delta, body.Radius,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) if (Blocks(hit)) return 0;
        return 1;
    }

    private bool Blocks(Collider collider)
    {
        if (collider.transform.IsChildOf(actor.transform)) return false;
        ModelSensorTarget wall = collider.GetComponentInParent<ModelSensorTarget>();
        if (wall != null && wall.HitId == QaObjectType.Wall) return true;
        if (collider.GetComponentInParent<DungeonDoor>() != null) return true;
        QaSemanticTarget semantic = collider.GetComponentInParent<QaSemanticTarget>();
        return semantic != null && semantic.blocksNavigation;
    }

    // Binary min heap avoids scanning every open node for each search expansion.
    private sealed class Heap
    {
        private readonly List<(Vector2Int Node, float Cost)> values = new List<(Vector2Int, float)>();
        public int Count => values.Count;
        public void Push(Vector2Int node, float cost)
        {
            values.Add((node, cost)); int i = values.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (values[parent].Cost <= cost) break;
                values[i] = values[parent]; i = parent;
            }
            values[i] = (node, cost);
        }
        public Vector2Int Pop()
        {
            Vector2Int result = values[0].Node;
            var last = values[values.Count - 1]; values.RemoveAt(values.Count - 1);
            if (values.Count == 0) return result;
            int i = 0;
            while (i * 2 + 1 < values.Count)
            {
                int child = i * 2 + 1;
                if (child + 1 < values.Count && values[child + 1].Cost < values[child].Cost) child++;
                if (last.Cost <= values[child].Cost) break;
                values[i] = values[child]; i = child;
            }
            values[i] = last; return result;
        }
    }
}
