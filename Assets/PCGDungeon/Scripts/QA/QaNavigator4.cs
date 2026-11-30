using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Retained, physically checked instructions from local sightlines and remembered routes.</summary>
public sealed class QaNavigator4 : IQaMeasuredNavigator
{
    private enum Leg { Explore, Exit, MapFrontier, MapExit, Retreat, Doorway, DoorLineUp, DoorCross }
    private const float MinStep = 0.12f;
    private const float RecoveryRange = 4f;
    private readonly QaWaypointClearance clearance = new QaWaypointClearance();
    private readonly List<Vector3> visits = new List<Vector3>();
    private readonly List<double> timings = new List<double>();
    private readonly HashSet<Vector2Int> rejected = new HashSet<Vector2Int>();
    private readonly HashSet<(Vector2Int from, Vector2Int to)> rejectedApproaches = new();
    public bool RejectByApproach { get; }
    public int StallMemoryActions { get; set; }
    public float MinArrivalRadius { get; set; }
    public Func<Vector3?> VisibleDoorwayTarget { get; set; }
    public Func<Vector3?, bool, (Vector3 near, Vector3 far)?> VisiblePassage { get; set; }
    public Func<(Bounds? Target, bool ExitAvailable, float SearchSeparation)> InteractionObjective { get; set; }
    private Vector3 farDoorPoint;
    private readonly Dictionary<(Leg, Vector2Int), Vector3> failedDoorApproaches = new();
    public bool SteeringDoor => HasWaypoint && (leg == Leg.DoorLineUp || leg == Leg.DoorCross);
    public bool AssistStalledWaypoints { get; set; }
    public bool ExploreKnownFloor { get; set; }
    public int CoverageSearches { get; private set; }
    public bool CollectBlockingLoot { get; set; }
    public Collider WaypointLoot { get; private set; }
    public bool AssistingWaypoint { get; private set; }
    public int AssistAttempts { get; private set; }
    private readonly List<int> assistedArrivals = new();
    public IReadOnlyList<int> AssistedArrivals => assistedArrivals;
    public int DoorwayAssignments { get; private set; }
    public static float ArrivalRadius(float distance) => Mathf.Clamp(distance * 0.18f, 0.045f, 0.32f);

    public QaNavigator4(bool rejectByApproach = false) { RejectByApproach = rejectByApproach; }

    public QaAction DoorMovement() => GeometricMovement();

    public QaAction GeometricMovement()
    {
        Vector3 delta = Waypoint - position;
        // Ease off in the final half unit. Unity still applies the normal character-controller move.
        Vector2 input = Vector2.ClampMagnitude(new Vector2(delta.x, delta.z) / 0.5f, 1f);
        return new QaAction(input.x, input.y, false, false, 0);
    }

    private readonly HashSet<Vector2Int> frontiers = new HashSet<Vector2Int>();
    private readonly HashSet<Vector2Int> triedFrontiers = new HashSet<Vector2Int>();
    private readonly List<Vector3> mapRoute = new List<Vector3>();
    private readonly int[] visibleFrontiers = new int[ModelSensorPackage.NavigationRayCount];
    private readonly List<RayChoice> choices = new List<RayChoice>(ModelSensorPackage.NavigationRayCount);
    private readonly List<(Vector3 spot, Vector3 direction, int openCells, int obstacles, int recordedAction)> stalls = new();
    private int completedActions;
    private readonly List<Vector3> recentRepositions = new List<Vector3>();
    private ModelSensorPackage sensors;
    private ModelSensorGrid grid;
    private Vector3 position, heading, rejectionOrigin;
    private Bounds exitBounds;
    private Bounds? interactionBounds;
    private float interactionSearchSeparation;
    private bool knowsExit, usedRetreat, mapRouteIsPrefix, issuedPrefix, repositionNeeded;
    private Vector3 stallDirection, repositionOrigin;
    private Vector3? escapeOrigin;
    private QaWaypointMapSearch search;
    private int routeIndex, routeScan, choiceIndex, stalled, objectVersion, wallCount;
    private int rayExitJournal;
    private int discoveryCursor;
    private Vector2Int? approachedFrontier;
    private (int map, int objects, Vector2Int cell)? failedExit, failedFrontier, searchOrigin, choicesOrigin;
    private (int map, int objects, Vector2Int cell)? failedCoverage;
    private (int, int, Vector2Int) Here => (grid.NavigationVersion, objectVersion, grid.CellAt(position));
    private float bestDistance, tolerance;
    private float lastRadius;
    private Leg leg, routePurpose;

    private readonly struct RayChoice
    {
        public readonly Vector3 Point;
        public readonly float Score;
        public readonly int Index;
        public readonly bool Visited;
        public RayChoice(Vector3 point, float score, int index, bool visited = false)
        { Point = point; Score = score; Index = index; Visited = visited; }
    }

    public bool HasWaypoint { get; private set; }
    public Vector3 Waypoint { get; private set; }
    public int WaypointVersion { get; private set; }
    public string Status { get; private set; } = "reset";
    public float MaxWaypointDistance { get; set; } = 10f;
    public bool HasGoal => HasWaypoint || search != null;
    public bool GoalIsExit => !interactionBounds.HasValue &&
        (HasWaypoint ? IsExitLeg(leg) : search != null && search.ForExit);
    public Vector2Int GoalCell => grid == null ? default : grid.CellAt(GoalIsExit ? exitBounds.center :
        Route.Count > 0 ? Route[Route.Count - 1] : Waypoint);
    public List<Vector3> Route { get; } = new List<Vector3>();
    public event Action<string> DiagnosticEvent;
    public event Action<Vector3, string, Collider> RouteCheck;
    public int Replans { get; private set; }
    public int AbandonedGoals { get; private set; }
    public int PlannerBuilds { get; private set; }
    public int GoalSelections { get; private set; }
    public int RouteSearches { get; private set; }
    public int GoalSearchSkips { get; private set; }
    public int RefinementChecks { get; private set; }
    public int RefinedCells => 0;
    public int ExcludedCount => rejected.Count;
    public Vector3[] ExcludedFrontiers
    {
        get
        {
            var points = new List<Vector3>();
            foreach (Vector2Int cell in rejected) points.Add(grid.CenterOf(cell, position.y));
            return points.ToArray();
        }
    }
    public QaObservedRoutePlanner PlannerSnapshot => null;
    public IReadOnlyList<double> Timings => timings;
    public double PlanningMilliseconds { get; private set; }
    public int MaxQueries { get; private set; }
    public int MaxExpansions { get; private set; }
    public int InterruptedWaypoints { get; private set; }
    public int WaypointArrivals { get; private set; }
    public int RecoveryAttempts { get; private set; }
    public int LastQueries => clearance.Queries;
    public int LastExpansions { get; private set; }
    public int CandidateCursor => choiceIndex;
    public string SearchPhase => search == null ? "idle" : search.ForExit ? "exit_route" :
        search.ForCoverage ? "coverage_route" : "frontier_route";
    private float Range => Mathf.Min(MaxWaypointDistance, sensors.RayRange);
    private static bool IsExitLeg(Leg value) => value == Leg.Exit || value == Leg.MapExit;
    private static float Distance(Vector3 a, Vector3 b) => QaNavigationCoordinator.Distance(a, b);

    public void Reset()
    {
        grid = null; search = null; visits.Clear(); timings.Clear(); ClearRejections(); choices.Clear(); Route.Clear();
        frontiers.Clear(); triedFrontiers.Clear(); mapRoute.Clear(); discoveryCursor = 0; approachedFrontier = null;
        stalls.Clear(); completedActions = 0; escapeOrigin = null;
        recentRepositions.Clear(); issuedPrefix = repositionNeeded = false;
        position = Waypoint = heading = Vector3.zero;
        HasWaypoint = knowsExit = usedRetreat = mapRouteIsPrefix = false;
        interactionBounds = null;
        interactionSearchSeparation = 0f;
        Status = "reset"; failedExit = failedFrontier = searchOrigin = choicesOrigin = null; objectVersion = -1;
        leg = Leg.Explore; lastRadius = 0f; wallCount = rayExitJournal = choiceIndex = routeIndex = routeScan = stalled = 0;
        WaypointVersion = Replans = AbandonedGoals = PlannerBuilds = GoalSelections = RouteSearches = 0;
        DoorwayAssignments = 0;
        CoverageSearches = 0;
        failedCoverage = null;
        AssistingWaypoint = false;
        WaypointLoot = null;
        AssistAttempts = 0;
        assistedArrivals.Clear();
        failedDoorApproaches.Clear();
        MaxQueries = MaxExpansions = LastExpansions = RefinementChecks = GoalSearchSkips = 0;
        InterruptedWaypoints = WaypointArrivals = RecoveryAttempts = 0;
        PlanningMilliseconds = 0;
    }

    public void Advance(ModelSensorPackage perception, CharacterController actor, bool actionCompleted)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (grid != perception.Grid) { Reset(); grid = perception.Grid; PlannerBuilds++; }
        sensors = perception;
        sensors.TrackSemanticObjects = true;
        position = actor.transform.position;
        clearance.Begin(grid, actor);
        LastExpansions = 0;
        try { AdvanceCore(actionCompleted); }
        finally
        {
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            timings.Add(elapsed); PlanningMilliseconds += elapsed;
            RefinementChecks += LastQueries;
            MaxQueries = Math.Max(MaxQueries, LastQueries);
            MaxExpansions = Math.Max(MaxExpansions, LastExpansions);
        }
    }

    private void AdvanceCore(bool completed)
    {
        if (completed) completedActions++;
        if (StallMemoryActions > 0 && stalls.Count > 0 && completedActions - stalls[0].recordedAction >= StallMemoryActions)
        {
            int removed = stalls.RemoveAll(s => completedActions - s.recordedAction >= StallMemoryActions);
            // Routes that previously failed may now have a usable first edge, even at the same position.
            failedExit = failedFrontier = null;
            failedCoverage = null;
            search = null;
            choices.Clear();
            DiagnosticEvent?.Invoke($"stall_memory_expired count={removed}");
        }
        if (visits.Count == 0 || Distance(position, visits[visits.Count - 1]) >= 0.5f) visits.Add(position);
        while (discoveryCursor < grid.Discoveries.Count)
        {
            Vector2Int changed = grid.Discoveries[discoveryCursor++];
            RefreshFrontier(changed); RefreshFrontier(changed + Vector2Int.left); RefreshFrontier(changed + Vector2Int.right);
            RefreshFrontier(changed + Vector2Int.up); RefreshFrontier(changed + Vector2Int.down);
        }
        RememberObjective();
        if (Mathf.Abs(clearance.Radius - lastRadius) > 0.0001f)
        {
            lastRadius = clearance.Radius; failedExit = failedFrontier = null;
            choices.Clear(); ClearRejections(); triedFrontiers.Clear(); search = null;
        }
        if ((rejected.Count > 0 || rejectedApproaches.Count > 0) && Distance(position, rejectionOrigin) >= 1f) ClearRejections();
        if (objectVersion != sensors.Memory.Version || wallCount != grid.DiscoveredWallCellCount)
        {
            // A previously rejected transition can be reconsidered after obstacle evidence changes.
            ClearRejections(); choices.Clear();
            stalls.RemoveAll(s => LocalObstacles(s.spot) != s.obstacles);
            objectVersion = sensors.Memory.Version; wallCount = grid.DiscoveredWallCellCount;
        }
        // Switch directly from lining up to crossing as soon as the whole capsule can pass.
        if (HasWaypoint && leg == Leg.DoorLineUp && TryDoorLeg(farDoorPoint, Leg.DoorCross)) return;
        if (HasWaypoint)
        {
            float remaining = Distance(position, Waypoint);
            if (remaining <= tolerance) EndLeg(true, "waypoint_arrived");
            else if (remaining > Range + 0.001f || !clearance.TryLeg(Waypoint, false, out _,
                CollectBlockingLoot && (SteeringDoor || AssistStalledWaypoints))) FailLeg("segment_invalid");
            else
            {
                WaypointLoot = clearance.LootInPath;
                if (completed && bestDistance - remaining >= 0.05f) { bestDistance = remaining; stalled = 0; }
                else if (completed && ++stalled >= 20)
                {
                    // This same target just passed the full clearance check. Give it one assisted attempt.
                    if (AssistStalledWaypoints && !SteeringDoor && !AssistingWaypoint)
                    {
                        AssistingWaypoint = true;
                        AssistAttempts++;
                        bestDistance = remaining;
                        stalled = 0;
                    }
                    else FailLeg("progress_stalled");
                }
            }
        }

        if (SteeringDoor || AssistingWaypoint) return;
        if (repositionNeeded)
        {
            repositionNeeded = false;
            if (TryReposition()) return;
            // In a one-way passage there may be no distinct recovery direction.
            failedExit = failedFrontier = null;
        }
        if (HasWaypoint && leg == Leg.Retreat)
        {
            if (search != null) AdvanceSearch();
            return;
        }
        if (VisiblePassage != null)
        {
            Vector3? routeTarget = HasWaypoint ? Waypoint : (Vector3?)null;
            if (knowsExit && (!HasWaypoint || !IsExitLeg(leg))) routeTarget = exitBounds.center;
            var door = VisiblePassage(routeTarget, !knowsExit);
            if (door.HasValue)
            {
                farDoorPoint = door.Value.far;
                if (TryDoorLeg(farDoorPoint, Leg.DoorCross) || TryDoorLeg(door.Value.near, Leg.DoorLineUp)) return;
            }
        }
        // Replace an active exploration leg only after certifying the new exit instruction.
        if (knowsExit && (!HasWaypoint || !IsExitLeg(leg)) && TryDirectExit()) return;
        if (HasWaypoint && IsExitLeg(leg) && search == null) return;
        if (!knowsExit && VisibleDoorwayTarget != null)
        {
            if (HasWaypoint && leg == Leg.Doorway) return;
            var target = VisibleDoorwayTarget();
            if (target.HasValue && CanIssue(target.Value) && clearance.TryLeg(target.Value, false, out var through))
            {
                mapRoute.Clear(); routeIndex = 0; search = null; approachedFrontier = null;
                Publish(through, Leg.Doorway, "doorway_assigned");
                DoorwayAssignments++;
                return;
            }
        }
        if (routeIndex < mapRoute.Count && (!HasWaypoint || routePurpose == Leg.MapExit && !IsExitLeg(leg)) &&
            TryRouteLeg(routePurpose)) return;
        if (knowsExit && search == null && routeIndex >= mapRoute.Count && !FailedHere(true))
            StartSearch(true);
        if (search != null) AdvanceSearch();
        if (HasWaypoint || clearance.OriginBlocked) { if (!HasWaypoint) Status = "origin_blocked"; return; }
        if (routeIndex < mapRoute.Count && LastQueries + 3 > QaWaypointClearance.Budget)
        {
            Status = "checking_route_legs"; return;
        }
        if (search != null && (escapeOrigin.HasValue || search.ForCoverage)) { Status = SearchPhase; return; }

        // A key hunt can request a new viewpoint when nearby exploration stops revealing space.
        if (interactionSearchSeparation > 0f && search == null && routeIndex >= mapRoute.Count &&
            (!failedCoverage.HasValue || failedCoverage.Value != Here))
        {
            StartSearch(false, grid.CellAt(position), forCoverage: true, coverageSeparation: interactionSearchSeparation);
            if (LastExpansions == 0) AdvanceSearch();
            if (HasWaypoint) return;
            if (search != null) { Status = SearchPhase; return; }
        }

        if (FailedHere(false) && search == null)
        {
            // A new viewpoint on mapped floor can reveal space that the current rays cannot see.
            if (ExploreKnownFloor && (!failedCoverage.HasValue || failedCoverage.Value != Here))
            {
                StartSearch(false, grid.CellAt(position), forCoverage: true);
                Status = SearchPhase;
                return;
            }
            GoalSearchSkips++; Status = "observed_space_exhausted"; return;
        }
        // During escape, reserve the action budget for the route to another frontier.
        if (!escapeOrigin.HasValue && TryExplore()) return;
        if (clearance.OriginBlocked) { Status = "origin_blocked"; return; }
        if (choiceIndex < choices.Count) { Status = "checking_local_legs"; return; }
        Vector2Int? nearest = NearestFrontier();
        if (!escapeOrigin.HasValue && nearest.HasValue && TryFrontierApproach(nearest.Value)) return;
        if (search == null && !FailedHere(false))
        {
            if (nearest.HasValue)
            {
                StartSearch(false, nearest.Value);
                if (LastExpansions == 0) AdvanceSearch();
            }
            else failedFrontier = Here;
        }
        if (HasWaypoint) return;
        if (!escapeOrigin.HasValue && !usedRetreat && TryRetreat()) return;
        Status = clearance.OriginBlocked ? "origin_blocked" :
            search != null ? SearchPhase : "observed_space_exhausted";
    }

    private void RefreshFrontier(Vector2Int cell)
    {
        ModelMapCell value = grid.ReadCell(cell);
        bool boundary = value.Observed && !value.Wall &&
            (!grid.ReadCell(cell + Vector2Int.left).Observed || !grid.ReadCell(cell + Vector2Int.right).Observed ||
             !grid.ReadCell(cell + Vector2Int.up).Observed || !grid.ReadCell(cell + Vector2Int.down).Observed);
        if (boundary) frontiers.Add(cell); else frontiers.Remove(cell);
        triedFrontiers.Remove(cell);
    }

    private void RememberObjective()
    {
        if (InteractionObjective == null)
        {
            RememberExit();
            return;
        }

        var (target, exitAvailable, searchSeparation) = InteractionObjective();
        interactionSearchSeparation = !target.HasValue && !exitAvailable ? searchSeparation : 0f;
        if (target != interactionBounds || (!target.HasValue && !exitAvailable && knowsExit))
        {
            if (HasWaypoint && IsExitLeg(leg)) EndLeg(false, "interaction_objective_changed");
            if (search != null && search.ForExit) search = null;
            if (routePurpose == Leg.MapExit) { mapRoute.Clear(); routeIndex = 0; }
            failedExit = null;
            knowsExit = false;
            interactionBounds = target;
        }

        // Reuse the existing route to an observed objective's interaction area.
        if (target.HasValue)
        {
            exitBounds = target.Value;
            knowsExit = true;
        }
        else if (exitAvailable)
            RememberExit();
    }

    private void RememberExit()
    {
        // A trigger between two rays is still a legitimate line-of-sight semantic discovery.
        QaDiscoveryMemory.Record nearest = null;
        foreach (QaDiscoveryMemory.Record record in sensors.Memory.Records)
        {
            if (record.Kind != QaDiscoveryKind.Exit) continue;
            if (knowsExit && HasWaypoint && IsExitLeg(leg) && record.Bounds == exitBounds) return;
            if (nearest == null || Distance(record.Position, position) < Distance(nearest.Position, position))
                nearest = record;
        }
        if (nearest != null)
        {
            if (!knowsExit || nearest.Bounds != exitBounds)
            {
                exitBounds = nearest.Bounds; knowsExit = true; search = null; failedExit = null;
            }
            return;
        }
        // Legacy exit markers can be ray-only. Grid.ExitDiscoveryVersion tracks new hit cells.
        if (rayExitJournal == grid.ExitDiscoveryVersion) return;
        rayExitJournal = grid.ExitDiscoveryVersion;
        foreach (ModelSensorTrace trace in sensors.NavigationTraces)
            if (trace.HitId == QaObjectType.LevelEnd)
            {
                exitBounds = new Bounds(trace.Endpoint, Vector3.one * grid.CellWidth);
                knowsExit = true; failedExit = null; return;
            }
    }

    private bool TryDirectExit()
    {
        Vector3 target = exitBounds.center;
        target.y = position.y;
        Vector3 delta = target - position;
        Vector3 request = position + Vector3.ClampMagnitude(delta, Range);
        if (!clearance.TryLeg(request, true, out Vector3 point)) return false;
        float length = Distance(position, point);
        // Approaching an observed edge of the trigger is enough to actuate it in Unity.
        bool atTrigger = Distance(point, exitBounds.ClosestPoint(point)) < 0.08f;
        if (!atTrigger && (length < 0.6f || length < Distance(position, request) * 0.85f)) return false;
        if (length < 0.035f || !CanIssue(point)) return false;
        mapRoute.Clear(); routeIndex = 0; search = null;
        Publish(point, Leg.Exit, "exit_assigned");
        return true;
    }

    private bool TryDoorLeg(Vector3 target, Leg purpose)
    {
        const float doorTolerance = 0.035f;
        var approach = (purpose, grid.CellAt(target));
        if (failedDoorApproaches.TryGetValue(approach, out var previousStop) &&
            Distance(position, previousStop) < 1f) return false;
        if (Distance(position, target) <= doorTolerance) return false;
        if (!CanIssue(target))
        {
            RouteCheck?.Invoke(target, "door_approach_filtered", null);
            return false;
        }
        if (!clearance.TryLeg(target, false, out Vector3 point, CollectBlockingLoot))
        {
            RouteCheck?.Invoke(target, clearance.LastFailure, clearance.LastBlocker);
            return false;
        }
        failedDoorApproaches.Remove(approach);
        mapRoute.Clear(); routeIndex = 0; search = null; approachedFrontier = null;
        bool crossing = purpose == Leg.DoorCross;
        Publish(point, purpose, crossing ? "door_cross" : "door_line_up");
        WaypointLoot = clearance.LootInPath;
        tolerance = doorTolerance;
        Status = crossing ? "door_cross" : "door_line_up";
        if (crossing) DoorwayAssignments++;
        return true;
    }

    private void EndLeg(bool arrived, string reason)
    {
        if (AssistingWaypoint && arrived) assistedArrivals.Add(WaypointVersion);
        AssistingWaypoint = false;
        WaypointLoot = null;
        // Reaching the near point without a clear crossing, or stalling on a leg, requires a new approach.
        if (SteeringDoor && (leg == Leg.DoorLineUp && arrived || reason == "segment_invalid" || reason == "progress_stalled"))
            failedDoorApproaches[(leg, grid.CellAt(Waypoint))] = position;
        if (leg == Leg.Retreat && (arrived || reason == "segment_invalid"))
        {
            // Re-anchor unfinished frontier work when recovery lands beyond its old starting cell.
            // Any usable route already in hand still takes priority from the new position.
            if (arrived && search != null && !search.ForExit && routeIndex >= mapRoute.Count &&
                searchOrigin.HasValue && searchOrigin.Value.cell != grid.CellAt(position))
            {
                search = null;
                DiagnosticEvent?.Invoke("frontier_search_reanchored");
            }
            failedFrontier = failedExit = null;
        }
        if (approachedFrontier.HasValue && arrived)
        {
            triedFrontiers.Add(approachedFrontier.Value);
            escapeOrigin = null;
        }
        approachedFrontier = null;
        HasWaypoint = false;
        if (arrived) WaypointArrivals++; else InterruptedWaypoints++;
        DiagnosticEvent?.Invoke(reason);
        choices.Clear(); choiceIndex = 0; Route.Clear();
    }

    private void FailLeg(string reason)
    {
        if (reason == "progress_stalled")
        {
            stallDirection = (Waypoint - position).normalized;
            int openCells = grid.ViewedOpenCellCount;
            if (!escapeOrigin.HasValue && stalls.Exists(s => s.openCells == openCells &&
                Distance(s.spot, position) <= RecoveryRange))
                escapeOrigin = position;
            // Coalesce repeat failures at the same spot and heading.
            stalls.RemoveAll(s => Distance(s.spot, position) <= clearance.Radius &&
                Vector3.Dot(s.direction, stallDirection) > 0.8f);
            stalls.Add((position, stallDirection, openCells, LocalObstacles(position), completedActions));
            repositionNeeded = !escapeOrigin.HasValue;
        }
        else RejectApproach(Waypoint);
        // A provisional leg can fail while its complete route is still being computed or held.
        if (!issuedPrefix || mapRouteIsPrefix || escapeOrigin.HasValue) { mapRoute.Clear(); routeIndex = 0; }
        if (!issuedPrefix || escapeOrigin.HasValue) search = null;
        Replans++; AbandonedGoals++; failedExit = failedFrontier = null;
        EndLeg(false, reason);
    }

    private void ClearRejections()
    {
        rejected.Clear();
        rejectedApproaches.Clear();
    }

    private void RejectApproach(Vector3 target)
    {
        if (rejected.Count == 0 && rejectedApproaches.Count == 0) rejectionOrigin = position;
        Vector2Int to = grid.CellAt(target);
        if (RejectByApproach)
        {
            if (rejectedApproaches.Add((grid.CellAt(position), to)))
                RouteCheck?.Invoke(target, "directed_approach_rejected", null);
        }
        else rejected.Add(to);
    }

    private int LocalObstacles(Vector3 spot)
    {
        // Only changes in the body's vicinity invalidate a remembered approach.
        Vector3 extent = new Vector3(clearance.Radius, 0f, clearance.Radius);
        Vector2Int min = grid.CellAt(spot - extent), max = grid.CellAt(spot + extent);
        int signature = 0;
        for (int x = min.x; x <= max.x; x++)
        for (int z = min.y; z <= max.y; z++)
            if (grid.ReadCell(new Vector2Int(x, z)).Wall) signature++;
        foreach (var record in sensors.Memory.Records)
            if (record.Kind != QaDiscoveryKind.Exit && Distance(spot, record.Bounds.ClosestPoint(spot)) <= clearance.Radius)
                signature ^= (record.Id, record.State, record.Bounds).GetHashCode();
        return signature;
    }

    private bool AllowsApproach(Vector3 from, Vector3 to)
    {
        if (rejectedApproaches.Count > 0 && rejectedApproaches.Contains((grid.CellAt(from), grid.CellAt(to)))) return false;
        if (stalls.Count == 0) return true;
        Vector3 delta = to - from; delta.y = 0f;
        float length = delta.magnitude;
        if (length == 0f) return true;
        Vector3 direction = delta / length;
        foreach (var stall in stalls)
        {
            if (Vector3.Dot(stall.direction, direction) <= 0.8f) continue;
            float along = Mathf.Clamp(Vector3.Dot(stall.spot - from, direction), 0f, length);
            if (Distance(stall.spot, from + direction * along) <= clearance.Radius) return false;
        }
        return true;
    }

    private bool CanIssue(Vector3 target) =>
        !rejected.Contains(grid.CellAt(target)) && AllowsApproach(position, target);

    private void Publish(Vector3 target, Leg purpose, string reason)
    {
        if (HasWaypoint) EndLeg(false, IsExitLeg(purpose) ? "exit_route_ready" : "map_route_ready");
        float distance = Distance(position, target);
        Waypoint = target; HasWaypoint = true; WaypointVersion++;
        leg = purpose; bestDistance = distance; stalled = 0;
        issuedPrefix = mapRouteIsPrefix && (purpose == Leg.MapExit || purpose == Leg.MapFrontier);
        tolerance = Mathf.Max(MinArrivalRadius, ArrivalRadius(distance));
        if (purpose == Leg.Exit) tolerance = 0.06f;
        if (purpose != Leg.Retreat)
        {
            usedRetreat = false;
            heading = (target - position).normalized;
        }
        Status = IsExitLeg(purpose) ? (interactionBounds.HasValue ? "interaction" : "exit") :
            purpose == Leg.Retreat ? "recovering" : "exploring";
        Route.Clear(); Route.Add(target);
        if (purpose == Leg.MapExit || purpose == Leg.MapFrontier)
            for (int i = routeIndex; i < mapRoute.Count; i++) Route.Add(mapRoute[i]);
        choices.Clear(); choiceIndex = 0;
        DiagnosticEvent?.Invoke(reason);
    }

    private float VisitDistance(Vector3 point)
    {
        float best = (point - position).sqrMagnitude;
        foreach (Vector3 visit in visits)
        {
            float x = point.x - visit.x, z = point.z - visit.z;
            best = Mathf.Min(best, x * x + z * z);
        }
        return Mathf.Sqrt(best);
    }

    private bool FreshFrontier(Vector3 point) => FrontierExclusion(point) == null;

    private string FrontierExclusion(Vector3 point)
    {
        if (escapeOrigin.HasValue && Distance(escapeOrigin.Value, point) <= RecoveryRange) return "escape_radius";
        // In a bend, a neighbouring cell may be the only new vantage point.
        Vector2Int cell = grid.CellAt(point);
        if (triedFrontiers.Contains(cell)) return "tried";
        if (grid.ReadCell(cell).Visited) return "visited";
        if (VisitDistance(point) < MinStep) return "too_close";
        return null;
    }

    [Serializable] public struct FrontierCell { public int x, z; public string decision; }
    [Serializable] public struct RejectedApproach { public Vector2Int from, to; }
    [Serializable] public struct FailedApproach { public Vector3 spot, direction; }
    [Serializable] public sealed class FrontierSnapshot
    {
        public Vector3 position, escape_origin;
        public bool escaping, knows_exit, cached_failure;
        public float capsule_radius, cell_size;
        public int min_x, min_z;
        public string[] rows;
        public List<FrontierCell> frontiers = new();
        public List<Vector2Int> rejected_cells = new();
        public List<RejectedApproach> rejected_approaches = new();
        public List<FailedApproach> stalls = new();
    }

    // Read-only snapshot. Rows run from minimum to maximum Z, then left to right in X.
    public FrontierSnapshot CaptureFrontiers()
    {
        var snapshot = new FrontierSnapshot {
            position = position, escaping = escapeOrigin.HasValue, escape_origin = escapeOrigin.GetValueOrDefault(),
            knows_exit = knowsExit, cached_failure = FailedHere(false), capsule_radius = clearance.Radius,
            cell_size = grid.CellWidth, min_x = grid.MinCell.x, min_z = grid.MinCell.y, rows = new string[grid.Depth]
        };
        var row = new char[grid.Width];
        for (int z = 0; z < grid.Depth; z++)
        {
            for (int x = 0; x < row.Length; x++)
            {
                var cell = grid.ReadCell(grid.MinCell + new Vector2Int(x, z));
                row[x] = cell.Wall ? '#' : cell.Exit ? 'E' : cell.Visited ? 'v' : cell.Observed ? '.' : ' ';
            }
            snapshot.rows[z] = new string(row);
        }
        foreach (var cell in frontiers)
        {
            var point = grid.CenterOf(cell, position.y);
            string reason = rejected.Contains(cell) ? "rejected_cell" : FrontierExclusion(point);
            snapshot.frontiers.Add(new FrontierCell { x = cell.x, z = cell.y, decision = reason ?? "eligible" });
        }
        snapshot.rejected_cells.AddRange(rejected);
        foreach (var edge in rejectedApproaches)
            snapshot.rejected_approaches.Add(new RejectedApproach { from = edge.from, to = edge.to });
        foreach (var s in stalls) snapshot.stalls.Add(new FailedApproach { spot = s.spot, direction = s.direction });
        return snapshot;
    }

    private void RankSightlines()
    {
        GoalSelections++; choiceIndex = 0; choices.Clear(); choicesOrigin = Here;
        ModelSensorTrace[] rays = sensors.NavigationTraces;
        const int sectorRadius = ModelSensorPackage.NavigationRayCount / 32; // 11.25 degrees either side
        // A maximum-range ray can cross an entirely mapped room. Require actual boundary evidence
        // in this angular sector, including the end of the ray and the mouths of narrow passages.
        for (int i = 0; i < rays.Length; i++)
        {
            Vector3 delta = rays[i].Endpoint - rays[i].Origin; delta.y = 0f;
            float length = delta.magnitude;
            Vector3 direction = delta.normalized;
            int count = 0;
            for (float d = 0.25f; d < length; d += 0.5f)
                if (frontiers.Contains(grid.CellAt(position + d * direction))) count++;
            if (frontiers.Contains(grid.CellAt(rays[i].Endpoint))) count++;
            visibleFrontiers[i] = count;
        }
        for (int i = 0; i < rays.Length; i++)
        {
            Vector3 delta = rays[i].Endpoint - rays[i].Origin; delta.y = 0f;
            float rayLength = delta.magnitude;
            if (rayLength <= MinStep) continue;
            Vector3 direction = delta / rayLength;
            float distance = Mathf.Min(Range, rayLength);
            if (rays[i].HitId == QaObjectType.Wall) distance = Mathf.Min(distance, rayLength - clearance.Radius - 0.10f);
            if (distance < MinStep) continue;
            Vector3 point = position + distance * direction;
            float novelty = VisitDistance(point);
            if (novelty < MinStep || rejected.Contains(grid.CellAt(point))) continue;
            // A wide visible sector has room for the learned controller's lateral movement.
            int left = (i + rays.Length - sectorRadius) % rays.Length, right = (i + sectorRadius) % rays.Length;
            float width = Mathf.Min(Distance(rays[left].Origin, rays[left].Endpoint),
                Distance(rays[right].Origin, rays[right].Endpoint));
            int frontierSamples = visibleFrontiers[i];
            for (int offset = -sectorRadius; offset <= sectorRadius; offset++)
                frontierSamples = Mathf.Max(frontierSamples, visibleFrontiers[(i + offset + rays.Length) % rays.Length]);
            if (frontierSamples == 0) continue;
            float score = 2f * novelty + 0.25f * distance + 0.15f * Mathf.Min(width, distance) +
                0.6f * Vector3.Dot(direction, heading) + 0.12f * Mathf.Min(frontierSamples, 8);
            if (knowsExit) score += Distance(position, exitBounds.center) - Distance(point, exitBounds.center);
            choices.Add(new RayChoice(point, score, i));
        }
        choices.Sort((a, b) =>
        {
            int order = b.Score.CompareTo(a.Score);
            return order == 0 ? a.Index.CompareTo(b.Index) : order;
        });
    }

    private bool TryExplore()
    {
        if (choices.Count == 0 || !choicesOrigin.HasValue || !choicesOrigin.Value.Equals(Here)) RankSightlines();
        while (choiceIndex < choices.Count && LastQueries + 3 <= QaWaypointClearance.Budget)
        {
            Vector3 request = choices[choiceIndex++].Point;
            if (!clearance.TryLeg(request, true, out Vector3 point))
            { if (clearance.OriginBlocked) break; continue; }
            float distance = Distance(position, point);
            if (distance < MinStep || VisitDistance(point) < MinStep || !CanIssue(point)) continue;
            // An oblique ray can clip a wall long before its endpoint. Prefer a full, useful leg.
            if (distance < 0.55f * Distance(position, request)) continue;
            if (VisitDistance(point) < 0.65f && !FreshFrontier(point)) continue;
            Publish(point, Leg.Explore, "sightline_assigned");
            return true;
        }
        return false;
    }

    private Vector2Int? NearestFrontier()
    {
        Vector2Int? nearest = null;
        float best = float.PositiveInfinity;
        foreach (Vector2Int cell in frontiers)
        {
            Vector3 point = grid.CenterOf(cell, position.y);
            float distance = (point - position).sqrMagnitude;
            if (distance > best || rejected.Contains(cell) || !FreshFrontier(point)) continue;
            if (distance == best && nearest.HasValue &&
                (cell.x > nearest.Value.x || cell.x == nearest.Value.x && cell.y >= nearest.Value.y)) continue;
            nearest = cell; best = distance;
        }
        return nearest;
    }

    private bool TryFrontierApproach(Vector2Int nearest)
    {
        Vector3 target = grid.CenterOf(nearest, position.y);
        Vector3 request = position + Vector3.ClampMagnitude(target - position, Range);
        if (!clearance.TryLeg(request, true, out Vector3 approach)) return false;
        float length = Distance(position, approach);
        if (length < MinStep || length < 0.8f * Distance(position, request) || !CanIssue(approach)) return false;
        Publish(approach, Leg.Explore, "frontier_approach_assigned");
        if (Distance(approach, target) < 0.35f) approachedFrontier = nearest;
        return true;
    }

    private bool FailedHere(bool forExit)
    {
        var failure = forExit ? failedExit : failedFrontier;
        return failure.HasValue && failure.Value.Equals(Here);
    }

    private void StartSearch(bool forExit, Vector2Int preferred = default, bool forCoverage = false,
        float coverageSeparation = 1f)
    {
        if (forExit) preferred = grid.CellAt(exitBounds.center);
        Func<Vector3, bool> destination = FreshFrontier;
        if (forCoverage)
        {
            CoverageSearches++;
            destination = point => VisitDistance(point) >= coverageSeparation;
        }
        search = new QaWaypointMapSearch(grid, position, forExit, exitBounds, preferred, rejected.Contains, destination, AllowsApproach, forCoverage);
        RouteSearches++; searchOrigin = Here;
    }

    private void AdvanceSearch()
    {
        search.Advance();
        LastExpansions += search.LastExpansions;
        if (!search.Finished)
        {
            if (!HasWaypoint && routeIndex >= mapRoute.Count && search.TryCopyPrefix(mapRoute))
            {
                PrepareMapRoute(search.ForExit, true);
                TryRouteLeg(routePurpose);
            }
            return;
        }
        var finished = search; search = null;
        DiagnosticEvent?.Invoke($"search_finished {(finished.ForExit ? "exit" : "frontier")} reached={finished.ReachedCells} path={finished.Path.Count}");
        if (finished.Path.Count > 0)
        {
            mapRoute.Clear(); mapRoute.AddRange(finished.Path);
            PrepareMapRoute(finished.ForExit, false);
            if (HasWaypoint && (!finished.ForExit || IsExitLeg(leg) || leg == Leg.Retreat)) return;
            if (TryRouteLeg(routePurpose) || routeIndex < mapRoute.Count) return;
            // The first leg was rejected. Search around it before declaring the map exhausted.
            if (escapeOrigin.HasValue && !finished.ForCoverage)
            {
                StartSearch(finished.ForExit, grid.CellAt(finished.Path[finished.Path.Count - 1]));
                return;
            }
        }
        if (finished.ForExit) failedExit = searchOrigin;
        else if (finished.ForCoverage) failedCoverage = searchOrigin;
        else failedFrontier = searchOrigin;
        DiagnosticEvent?.Invoke(finished.ForExit ? "exit_route_unavailable" : "frontier_route_unavailable");
    }

    private void PrepareMapRoute(bool forExit, bool prefix)
    {
        routePurpose = forExit ? Leg.MapExit : Leg.MapFrontier;
        mapRouteIsPrefix = prefix;
        routeIndex = routeScan = 0;
        // Keep the first edge the search chose when trying a different approach from this cell.
        if (RejectByApproach && searchOrigin.HasValue && searchOrigin.Value.cell == grid.CellAt(position)) return;
        float best = float.PositiveInfinity;
        for (int i = 0; i < mapRoute.Count; i++)
        {
            float distance = (mapRoute[i] - position).sqrMagnitude;
            if (distance <= best) { best = distance; routeIndex = i; }
        }
        routeScan = routeIndex;
    }

    private bool TryRouteLeg(Leg purpose)
    {
        // Re-anchor a completed search to the current body. Only publish a usable, visible prefix.
        int selected = -1;
        for (int i = Mathf.Max(routeIndex, routeScan); i < mapRoute.Count; i++)
        {
            float distance = Distance(position, mapRoute[i]);
            if (distance > Range) { if (selected >= 0) break; continue; }
            if (distance < MinStep || !CanIssue(mapRoute[i]))
            {
                RouteCheck?.Invoke(mapRoute[i], distance < MinStep ? "too_close" : "approach_filtered", null);
                continue;
            }
            if (LastQueries + 3 > QaWaypointClearance.Budget)
            {
                if (selected < 0) { routeScan = i; return false; }
                break;
            }
            if (!clearance.TryLeg(mapRoute[i], false, out _))
            {
                RouteCheck?.Invoke(mapRoute[i], clearance.LastFailure, clearance.LastBlocker);
                if (RejectByApproach) RejectApproach(mapRoute[i]);
                if (selected >= 0) break;
                continue;
            }
            selected = i;
        }
        if (selected >= 0)
        {
            routeIndex = routeScan = selected + 1;
            Publish(mapRoute[selected], purpose, mapRouteIsPrefix ? "route_prefix_assigned" : "map_leg_assigned");
            if (!mapRouteIsPrefix && purpose == Leg.MapFrontier && routeIndex == mapRoute.Count)
                approachedFrontier = grid.CellAt(mapRoute[selected]);
            return true;
        }
        if (routeIndex < mapRoute.Count)
        {
            // A re-anchored route can begin in the player's cell. Exclude only its failed departure.
            int first = routeIndex;
            if (RejectByApproach)
            {
                var start = grid.CellAt(position);
                while (first < mapRoute.Count && grid.CellAt(mapRoute[first]) == start) first++;
            }
            else RouteCheck?.Invoke(mapRoute[first], "route_cell_rejected", null);
            if (first < mapRoute.Count) RejectApproach(mapRoute[first]);
        }
        mapRoute.Clear(); routeIndex = 0;
        return false;
    }

    private bool TryReposition()
    {
        if (recentRepositions.Count == 0 || Distance(position, repositionOrigin) > 2f)
        { recentRepositions.Clear(); repositionOrigin = position; }
        var alternatives = new List<RayChoice>();
        ModelSensorTrace[] rays = sensors.NavigationTraces;
        for (int i = visits.Count - 1; i >= 0; i--)
        {
            float distance = Distance(position, visits[i]);
            if (distance >= 2f && distance <= Mathf.Min(RecoveryRange, Range))
                AddReposition(alternatives, visits[i], rays.Length + i, true);
        }
        for (int i = 0; i < rays.Length; i++)
        {
            Vector3 delta = rays[i].Endpoint - rays[i].Origin; delta.y = 0f;
            float length = Mathf.Min(RecoveryRange, Mathf.Min(Range, delta.magnitude - clearance.Radius - 0.1f));
            if (length >= 0.65f) AddReposition(alternatives, position + delta.normalized * length, i, false);
        }
        alternatives.Sort((a,b) => a.Score == b.Score ? a.Index.CompareTo(b.Index) : b.Score.CompareTo(a.Score));
        foreach (RayChoice choice in alternatives)
        {
            if (LastQueries + 3 > QaWaypointClearance.Budget) break;
            if (!clearance.TryLeg(choice.Point, !choice.Visited, out Vector3 point) || !CanIssue(point) ||
                Distance(position, point) < Mathf.Max(0.65f, 0.7f * Distance(position, choice.Point)))
                continue;
            recentRepositions.Add(point);
            if (recentRepositions.Count > 3) recentRepositions.RemoveAt(0);
            usedRetreat = true; RecoveryAttempts++;
            Publish(point, Leg.Retreat, choice.Visited ? "visited_retreat_assigned" : "stall_reposition_assigned");
            return true;
        }
        return false;
    }

    private void AddReposition(List<RayChoice> choicesToScore, Vector3 point, int index, bool visited)
    {
        if (!CanIssue(point)) return;
        // Prefer space away from observed wall surfaces. A prior position wins a close tie.
        float wallDistance = 4f;
        foreach (ModelSensorTrace ray in sensors.NavigationTraces)
            if (ray.HitId == QaObjectType.Wall) wallDistance = Mathf.Min(wallDistance, Distance(point, ray.Endpoint));
        Vector3 direction = (point - position).normalized;
        float turn = Mathf.Abs(Vector3.Dot(stallDirection, direction));
        float score = 2f * wallDistance + 0.25f * Distance(position, point) - turn;
        if (visited) score += 0.4f;
        foreach (Vector3 previous in recentRepositions)
            if (Distance(point, previous) < 1.25f) { score -= 4f; break; }
        choicesToScore.Add(new RayChoice(point, score, index, visited));
    }

    private bool TryRetreat()
    {
        for (int i = visits.Count - 1; i >= 0 && LastQueries + 3 <= QaWaypointClearance.Budget; i--)
        {
            float distance = Distance(position, visits[i]);
            if (distance < 0.7f || distance > Mathf.Min(RecoveryRange, Range) || !CanIssue(visits[i])) continue;
            if (!clearance.TryLeg(visits[i], false, out Vector3 point)) continue;
            usedRetreat = true; RecoveryAttempts++;
            Publish(point, Leg.Retreat, "visited_retreat_assigned");
            return true;
        }
        return false;
    }
}
