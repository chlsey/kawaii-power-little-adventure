using System;
using System.Collections.Generic;
using UnityEngine;

// Keeps the trained waypoint actor's 134-input/two-output contract. The
// gameplay layer works from local observations and issues normal player actions.
public sealed class QaGameplayAgent : IDisposable
{
    public static readonly Vector2 CathedralActionDeviation = new Vector2(0.6868822f, 0.7168502f);
    private static readonly float[] DodgeAngles = { 0f, -45f, 45f, -90f, 90f };
    private readonly QaPlayerController player;
    private readonly CharacterController actor;
    private readonly ModelSensorPackage sensors;
    private readonly Func<float[], float[]> predict;
    private readonly System.Random random;
    private readonly Vector2 actionDeviation;
    private readonly HashSet<int> collected = new HashSet<int>();
    private readonly Dictionary<int, int> retryAt = new Dictionary<int, int>();
    private readonly Dictionary<int, int> enemyRetryAt = new Dictionary<int, int>();
    private readonly QaObservedFloorRecovery recovery;
    private readonly bool gameplay;
    private readonly bool surveyCatacombs;
    private readonly int requiredKeys, requiredPuzzles, requiredArenas;
    private QaDiscoveryMemory.Record objective;
    private float closestObjective = float.PositiveInfinity;
    private int lastObjectiveProgress;
    private int lastSurvey;
    private int surveyedCells;
    private bool needsViewpoint;
    private bool wasFighting;
    private bool exitAvailable;
    private bool interact;
    private Bounds? rememberedExit;
    private readonly List<Vector3> exitTrail = new List<Vector3>();
    private float closestExitView = float.PositiveInfinity;
    private float closestExitApproach = float.PositiveInfinity;
    private int lastExitProgress;
    private int trailIndex = -1;
    private int trailProgressAt;
    private int trailAttempts;
    private int combatTargetId;
    private int combatProgressAt;
    private float combatTargetHealth;

    public QaNavigator4 Navigator { get; }
    public int PolicyActions { get; private set; }
    public int AssistedActions { get; private set; }
    public int CombatActions { get; private set; }
    public int RecoveryActions { get; private set; }
    public int ExitTrailActions { get; private set; }
    public string Objective => objective == null ? "" : objective.Kind.ToString();

    // Simulated player skill for PCG training. The defaults (0 and 1) keep the agent as evaluated.
    // ReactionSeconds: an enemy must stay within attack reach this long before the player swings at it,
    // and a windup must have run this long before the player dodges or blocks it.
    public float ReactionSeconds { get; set; }
    // Fraction of full movement speed, in (0, 1]. Every move command is scaled by it.
    public float MoveSpeedScale { get; set; } = 1f;
    // Swings held back because the enemy in reach had not been there for ReactionSeconds yet.
    public int AttacksWithheld { get; private set; }
    private int enemyInReachSteps;

    public QaGameplayAgent(QaPlayerController player, ModelSensorPackage sensors,
        Func<float[], float[]> predict, int seed, Vector2 actionDeviation,
        int requiredKeys, int requiredPuzzles, int requiredArenas, bool gameplay = true, bool surveyCatacombs = false)
    {
        this.player = player;
        this.sensors = sensors;
        this.predict = predict;
        this.actionDeviation = actionDeviation;
        this.gameplay = gameplay;
        this.surveyCatacombs = surveyCatacombs;
        this.requiredKeys = requiredKeys;
        this.requiredPuzzles = requiredPuzzles;
        this.requiredArenas = requiredArenas;
        actor = player.GetComponent<CharacterController>();
        recovery = new QaObservedFloorRecovery(actor, sensors, surveyCatacombs);
        random = new System.Random(seed);
        Navigator = new QaNavigator4(true)
        {
            AssistStalledWaypoints = true,
            CollectBlockingLoot = true,
            ExploreKnownFloor = true,
            StallMemoryActions = 60
        };

        sensors.TrackSemanticObjects = true;
        sensors.TrackGameplayObjects = gameplay;
        sensors.BeginAttempt(0.25f);
        if (gameplay)
        {
            Navigator.InteractionObjective = ChooseNavigationGoal;
            player.ItemCollected += RememberPickup;
        }
    }

    public void Dispose()
    {
        player.ItemCollected -= RememberPickup;
    }

    public void Step()
    {
        QaAction action = ApplySkill(Decide());
        player.ApplyAction(action, !gameplay || exitAvailable);
    }

    // Distance one action moves the (possibly slowed) player.
    private float MoveDistance =>
        player.CurrentMoveSpeed * Mathf.Clamp(MoveSpeedScale, 0.01f, 1f) * QaPlayerController.StepDurationSeconds;

    private QaAction ApplySkill(QaAction action)
    {
        bool attack = action.Attack;
        if (ReactionSeconds > 0f)
        {
            // Swings with no enemy in reach (breaking crates) are not reactions and stay as decided.
            float reach = player.CurrentAttackRange * 1.5f + 0.25f;
            bool inReach = false;
            foreach (QaEnemy enemy in sensors.VisibleEnemies)
            {
                if (enemy != null && Flat(enemy.transform.position - actor.transform.position).sqrMagnitude <= reach * reach)
                {
                    inReach = true;
                    break;
                }
            }
            enemyInReachSteps = inReach ? enemyInReachSteps + 1 : 0;
            if (inReach && attack && enemyInReachSteps * QaPlayerController.StepDurationSeconds <= ReactionSeconds)
            {
                attack = false;
                AttacksWithheld++;
            }
        }
        float moveX = action.MoveX, moveY = action.MoveY;
        if (MoveSpeedScale < 1f)
        {
            // Normalize first, as the controller does, so diagonal moves slow down as much as straight ones.
            var move = new Vector2(moveX, moveY);
            if (move.sqrMagnitude > 1f) move.Normalize();
            move *= Mathf.Clamp(MoveSpeedScale, 0.01f, 1f);
            moveX = move.x;
            moveY = move.y;
        }
        return new QaAction(moveX, moveY, attack, action.Interact, action.Ability);
    }

    private QaAction Decide()
    {
        sensors.Capture();
        if (gameplay)
        {
            SelectObjective();
            if (TryFight(out QaAction combat))
            {
                wasFighting = true;
                CombatActions++;
                return combat;
            }
            if (TryFollowExitTrail(out QaAction returnAction))
            {
                wasFighting = true;
                ExitTrailActions++;
                return returnAction;
            }
            if (TryRecover(out QaAction recovered))
            {
                wasFighting = true;
                RecoveryActions++;
                return recovered;
            }
        }

        // Combat can hold the player in place for many actions. The next
        // navigation decision rechecks the route without counting that pause as a stall.
        Navigator.Advance(sensors, actor, player.Metrics.StepCount > 0 && !wasFighting);
        wasFighting = false;
        QaAction movement = QaAction.Noop;
        if (Navigator.AssistingWaypoint || Navigator.SteeringDoor)
        {
            movement = Navigator.GeometricMovement();
            AssistedActions++;
        }
        else if (Navigator.HasWaypoint)
        {
            movement = SampleMovement();
            PolicyActions++;
        }

        if (gameplay && !HasGround(new Vector3(movement.MoveX, 0f, movement.MoveY)))
        {
            movement = Navigator.HasWaypoint ? Navigator.GeometricMovement() : QaAction.Noop;
            if (!HasGround(new Vector3(movement.MoveX, 0f, movement.MoveY)))
                movement = QaAction.Noop;
        }

        // Attacks can also clear a breakable prop in the path.
        return new QaAction(movement.MoveX, movement.MoveY, true, !gameplay || interact ||
            Navigator.WaypointLoot != null, 0);
    }

    private QaAction SampleMovement()
    {
        var observation = QaWaypointPolicyMapping.Observe(player.Observe(), sensors, Navigator, actor.transform.position);
        float[] output = predict(observation);
        if (actionDeviation == Vector2.zero)
            return QaLocalMovementPolicyMapping.Decode(output);

        double radius = Math.Sqrt(-2.0 * Math.Log(1.0 - random.NextDouble()));
        double angle = 2.0 * Math.PI * random.NextDouble();
        Vector2 deviation = actionDeviation;
        if (needsViewpoint)
            deviation *= 0.5f;
        return new QaAction(output[0] + deviation.x * (float)(radius * Math.Cos(angle)),
            output[1] + deviation.y * (float)(radius * Math.Sin(angle)), false, false, 0);
    }

    private void RememberPickup(QaLootPickup pickup)
    {
        collected.Add(pickup.GetInstanceID());
    }

    private (Bounds? Target, bool ExitAvailable, float SearchSeparation) ChooseNavigationGoal()
    {
        float separation = 0f;
        if (needsViewpoint)
            separation = player.Metrics.StepCount >= 3600 ? 5f : 3f;
        return (objective?.Bounds, exitAvailable, separation);
    }

    private void SelectObjective()
    {
        int step = player.Metrics.StepCount;
        Vector3 position = actor.transform.position;
        interact = false;
        bool objectivesComplete = player.Equipment.ExitKeys >= requiredKeys &&
            player.PuzzlesSolved >= requiredPuzzles && player.ArenasCleared >= requiredArenas;
        exitAvailable = objectivesComplete;
        if (step - lastSurvey >= 100)
        {
            needsViewpoint = sensors.ViewedOpenCellCount - surveyedCells < 80;
            surveyedCells = sensors.ViewedOpenCellCount;
            lastSurvey = step;
        }

        if (objective != null)
        {
            float distance = Flat(objective.Bounds.ClosestPoint(position) - position).magnitude;
            if (!CanUseObjective(objective, step))
                objective = null;
            else if (distance + 0.25f < closestObjective)
            {
                closestObjective = distance;
                lastObjectiveProgress = step;
            }
            else if (step - lastObjectiveProgress >= 180)
            {
                retryAt[objective.Id] = step + 180;
                objective = null;
            }
        }

        QaDiscoveryMemory.Record best = null;
        float bestScore = float.PositiveInfinity;
        foreach (var record in sensors.Memory.Records)
        {
            bool seenNow = Mathf.Approximately(record.ObservedAt, Time.fixedTime);
            bool inReach = seenNow && record.Bounds.SqrDistance(position) <= 1.25f * 1.25f;
            if (record.Kind == QaDiscoveryKind.Exit)
            {
                rememberedExit = record.Bounds;
                interact |= exitAvailable && record.State == "open" && inReach;
                if (seenNow && trailIndex < 0)
                {
                    float view = Flat(record.Position - position).magnitude;
                    if (view < closestExitView - 0.25f)
                    {
                        closestExitView = view;
                        exitTrail.Clear();
                        exitTrail.Add(position);
                    }
                }
                continue;
            }
            if (collected.Contains(record.Id))
                continue;
            if (record.Kind == QaDiscoveryKind.Loot)
                interact |= inReach;
            if (!CanUseObjective(record, step))
                continue;

            interact |= inReach && record.Kind != QaDiscoveryKind.Arena;
            float score = Flat(record.Position - position).magnitude;
            if (record.Kind == QaDiscoveryKind.Chest)
                score += 4f;
            else if (record.Kind == QaDiscoveryKind.Switch)
                score -= 8f;
            else if (record.Kind == QaDiscoveryKind.Arena)
                score -= 5f;
            if (score < bestScore)
            {
                best = record;
                bestScore = score;
            }
        }

        if (trailIndex < 0 && exitTrail.Count > 0 &&
            Flat(position - exitTrail[exitTrail.Count - 1]).sqrMagnitude >= 0.25f)
        {
            int previous = exitTrail.FindLastIndex(point => Flat(position - point).sqrMagnitude < 0.16f);
            if (previous >= 0)
                exitTrail.RemoveRange(previous + 1, exitTrail.Count - previous - 1);
            else exitTrail.Add(position);
        }

        if (objective == null && best != null)
        {
            objective = best;
            closestObjective = float.PositiveInfinity;
            lastObjectiveProgress = step;
        }
    }

    private bool TryFollowExitTrail(out QaAction action)
    {
        action = QaAction.Noop;
        if (!exitAvailable || !rememberedExit.HasValue || objective != null)
        {
            trailIndex = -1;
            closestExitApproach = float.PositiveInfinity;
            return false;
        }

        int step = player.Metrics.StepCount;
        Vector3 position = actor.transform.position;
        float distance = Flat(rememberedExit.Value.center - position).magnitude;
        if (trailIndex < 0)
        {
            if (distance < closestExitApproach - 0.75f)
            {
                closestExitApproach = distance;
                lastExitProgress = step;
            }
            if (step - lastExitProgress < 200 || trailAttempts >= 2 || distance < 5f || exitTrail.Count < 3)
                return false;
            trailIndex = exitTrail.Count - 1;
            trailProgressAt = step;
            trailAttempts++;
        }

        if (distance < 3f || Flat(exitTrail[0] - position).sqrMagnitude < 0.3f ||
            step - trailProgressAt > 30)
        {
            trailIndex = -1;
            lastExitProgress = step;
            return false;
        }

        if (trailIndex > 0 && Flat(exitTrail[trailIndex] - position).sqrMagnitude < 0.045f)
        {
            trailIndex--;
            trailProgressAt = step;
            // Only skip points if the full character capsule can see the shortcut.
            for (int i = Mathf.Max(0, trailIndex - 5); i < trailIndex; i++)
            {
                if (!sensors.CanUseWaypoint(exitTrail[i], actor))
                    continue;
                trailIndex = i;
                break;
            }
        }

        float moveDistance = MoveDistance;
        Vector3 move = Vector3.ClampMagnitude(Flat(exitTrail[trailIndex] - position) / moveDistance, 1f);
        if (!HasGround(move))
        {
            trailIndex = -1;
            lastExitProgress = step;
            return false;
        }
        action = new QaAction(move.x, move.z, true, true, 0);
        return true;
    }

    private bool TryRecover(out QaAction action)
    {
        Bounds? goal = objective?.Bounds;
        if (!goal.HasValue && exitAvailable)
            goal = rememberedExit;
        float moveDistance = MoveDistance;
        bool exhausted = Navigator.Status == "observed_space_exhausted" || Navigator.Status == "origin_blocked";
        if (!exitAvailable && objective == null && needsViewpoint && player.Metrics.StepCount >= 2400)
            exhausted = true;
        if (surveyCatacombs && player.Metrics.StepCount >= 1200)
            exhausted = true;
        if (recovery.TryMove(goal, player.Metrics.StepCount, exhausted, moveDistance, out Vector3 move))
        {
            action = new QaAction(move.x, move.z, true, true, 0);
            return true;
        }
        action = QaAction.Noop;
        return false;
    }

    private bool CanUseObjective(QaDiscoveryMemory.Record record, int step)
    {
        if (collected.Contains(record.Id) || retryAt.TryGetValue(record.Id, out int retry) && step < retry)
            return false;
        return (record.Kind == QaDiscoveryKind.Switch && record.State != "solved") ||
            record.Kind == QaDiscoveryKind.Key ||
            (record.Kind == QaDiscoveryKind.Door && record.State == "key_locked" && player.Equipment.HasExitKey) ||
            (record.Kind == QaDiscoveryKind.Arena && record.State == "Waiting" && player.ArenasCleared < requiredArenas) ||
            (record.Kind == QaDiscoveryKind.Chest && record.State != "open" && player.Equipment.Weapon == null &&
                (!surveyCatacombs || !exitAvailable));
    }

    private bool TryFight(out QaAction action)
    {
        action = QaAction.Noop;
        Vector3 position = actor.transform.position;
        QaEnemy target = null;
        EnemyBrain imminent = null;
        float bestDistance = float.PositiveInfinity;
        float closestThreat = float.PositiveInfinity;
        int step = player.Metrics.StepCount;
        float chaseRange = exitAvailable && requiredKeys + requiredPuzzles + requiredArenas > 0 ? 3.5f : 7f;
        foreach (QaEnemy enemy in sensors.VisibleEnemies)
        {
            float distance = Flat(enemy.transform.position - position).magnitude;
            var brain = enemy.GetComponent<EnemyBrain>();
            if (brain != null && !brain.enabled)
                continue;
            bool mayPursue = !enemyRetryAt.TryGetValue(enemy.GetInstanceID(), out int retry) || step >= retry;
            var arena = enemy.GetComponentInParent<BossRoomEncounter>();
            float range = arena != null && !arena.IsCleared ? 7f : chaseRange;
            if (mayPursue && distance < range && distance < bestDistance)
            {
                target = enemy;
                bestDistance = distance;
            }
            if (brain != null && brain.RemainingWindup >= 0f && brain.RemainingWindup <= 0.30f &&
                brain.WindupTime - brain.RemainingWindup >= ReactionSeconds &&
                distance <= brain.AttackRange + 0.35f && distance - brain.AttackRange < closestThreat)
            {
                imminent = brain;
                closestThreat = distance - brain.AttackRange;
            }
        }
        if (target == null && imminent == null)
            return false;

        if (target != null)
        {
            int id = target.GetInstanceID();
            if (id != combatTargetId || target.Health < combatTargetHealth)
            {
                combatTargetId = id;
                combatTargetHealth = target.Health;
                combatProgressAt = step;
            }
            else if (imminent == null && step - combatProgressAt >= 50)
            {
                // A visible enemy can be protected by the corner or cover its
                // collider peeks around. Give exploration a turn after a stalemate.
                enemyRetryAt[id] = step + 70;
                combatTargetId = 0;
                return false;
            }
        }

        Vector3 direction = Vector3.zero;
        bool block = false;
        if (imminent != null)
        {
            Vector3 threat = Flat(imminent.transform.position - position).normalized;
            Vector3 evade = -threat;
            if (imminent.AttackStyle == EnemyBrain.AttackType.Projectile)
                evade = Vector3.Cross(Vector3.up, threat);
            direction = FindStep(evade);
            if (player.Equipment.CanBlock)
            {
                float moveDistance = MoveDistance;
                float distanceAfterStep = Flat(imminent.transform.position - position - direction * moveDistance).magnitude;
                block = direction == Vector3.zero || (imminent.AttackStyle == EnemyBrain.AttackType.Melee &&
                    distanceAfterStep < imminent.AttackRange && imminent.RemainingWindup <= 0.12f);
            }
        }
        else
        {
            Vector3 toward = Flat(target.transform.position - position).normalized;
            if (bestDistance > player.CurrentAttackRange * 1.12f)
                direction = FindStep(toward);
            else if (Vector3.Dot(toward, actor.transform.forward) < 0.7f)
                direction = FindStep(toward) * 0.35f;
        }

        // If the visible enemy is across a barrier, let navigation find the approach.
        if (imminent == null && direction == Vector3.zero && !block && bestDistance > player.CurrentAttackRange * 1.4f)
            return false;

        action = new QaAction(direction.x, direction.z, !block, true, block ? QaAction.BlockAbility : 0);
        return true;
    }

    private Vector3 FindStep(Vector3 direction)
    {
        float distance = MoveDistance;
        foreach (float angle in DodgeAngles)
        {
            Vector3 step = Quaternion.AngleAxis(angle, Vector3.up) * direction;
            Vector3 destination = actor.transform.position + step * distance;
            if (recovery.CanMoveTo(destination))
                return step;
        }
        return Vector3.zero;
    }

    private bool HasGround(Vector3 move)
    {
        if (move.sqrMagnitude < 0.0001f)
            return true;
        Vector3 at = actor.transform.position + Vector3.ClampMagnitude(move, 1f) *
            MoveDistance;
        return recovery.HasFloor(at);
    }

    private static Vector3 Flat(Vector3 vector)
    {
        vector.y = 0f;
        return vector;
    }
}
