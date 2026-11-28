using Kcccr.UnityReinforcementLearning;
using UnityEngine;

/// <summary>Trains the existing QA player to find a randomly placed exit in one fixed room.</summary>
[AddComponentMenu("Reinforcement Learning/QA Single Room Environment")]
[DisallowMultipleComponent]
public sealed class QaSingleRoomRlEnvironment : RlEnvironmentBehaviour
{
    [SerializeField] private BoxCollider roomFloor;
    [SerializeField] private QaPlayerController player;
    [SerializeField] private Transform exit;
    [SerializeField] private bool movementOnly;
    [SerializeField] private bool localVision;
    [SerializeField] private bool waypointNavigation;
    [SerializeField] private bool navigator3;
    [SerializeField] private bool navigator4;
    [SerializeField] private bool disableWaypointNavigatorForEvaluation;
    [SerializeField] private bool nearbyExit;
    [SerializeField, Min(0f)] private float minExitDistance = 3f;
    [SerializeField, Min(0f)] private float maxExitDistance = 6f;
    [SerializeField] private float completionReward = 50f;
    [SerializeField] private float timeCostPerSecond = 0.01f;
    [SerializeField] private float visibleExitProgressRewardPerUnit = 0.1f;
    [SerializeField, Min(0f)] private float viewDiscoveryRewardPerCell = 0.001f;
    [SerializeField, Min(0f)] private float maxViewDiscoveryRewardPerAction = 0.02f;
    [SerializeField, Min(0f)] private float maxViewDiscoveryRewardPerAttempt = 2f;
    [SerializeField, Min(0f)] private float stuckDistanceThreshold = 0.05f;
    [SerializeField, Min(1)] private int stuckStepThreshold = 20;
    [SerializeField, Min(0f)] private float stuckPenaltyPerSecond = 0.1f;
    [SerializeField] private float maxEpisodeSeconds = 100f;

    private CharacterController character;
    private bool attemptEnded;
    private ModelSensorPackage sensors;
    private bool hasSensedExit;
    private Vector3 sensedExitPoint;
    private float closestSensedExitDistance;
    private bool exitVisibleForAction;
    private float actionEndTime;
    private int viewDiscoveryBaseline;
    private float explorationRewardEarned;
    private Vector3 stuckAnchorPosition;
    private int stationaryMovementSteps;
    private bool movementRequested;
    private float stuckPenaltyTotal;
    private int stuckPenaltySteps;
    private IQaNavigator navigation = new QaNavigationCoordinator();
    private readonly QaWaypointRewardTracker waypointRewards = new QaWaypointRewardTracker();
    public IQaNavigator Navigation => navigation;
    public bool NavigatorDisabled => disableWaypointNavigatorForEvaluation;
    public float WaypointCompletionBonus => waypointRewards.CompletionBonus;
    // Optional evaluation observers read actions before movement and before navigation handoff.
    public event System.Action<float[]> ActionStarting;
    public event System.Action<bool> ActionMeasured;
    public string PolicyVersion => waypointNavigation ? QaWaypointPolicyMapping.Version : QaLocalMovementPolicyMapping.Version;

    public void ResetNavigation()
    {
        navigation.Reset();
        // Route recovery may restart navigation, but only a new attempt refills its reward budget.
        waypointRewards.Assign(false, 0, Vector3.zero, player.transform.position);
        AdvanceNavigation(false);
    }

    private void AdvanceNavigation(bool actionCompleted)
    {
        // Preserve the waypoint observation contract, but supply no assignment in the evaluation control.
        if (!waypointNavigation || disableWaypointNavigatorForEvaluation) return;
        navigation.Advance(sensors, character, actionCompleted);
        waypointRewards.Assign(navigation.HasWaypoint, navigation.WaypointVersion, navigation.Waypoint, player.transform.position);
    }

    public override int ObservationSize
    {
        get
        {
            if (waypointNavigation || localVision)
                return QaLocalMovementPolicyMapping.ObservationSize;
            return QaPlayerPolicyMapping.ObservationSize;
        }
    }
    public override int ActionSize
    {
        get
        {
            if (waypointNavigation || localVision || movementOnly)
                return 2;
            return QaPlayerPolicyMapping.ActionSize;
        }
    }

    public QaPlayerController Player => player;
    public ModelSensorPackage Sensors => sensors;
    public int ActiveSeed { get; private set; }
    public Vector3 SpawnPosition { get; private set; }
    public Vector3 ExitPosition => exit.position;
    public bool InitialExitVisible { get; private set; }
    public float ExplorationRewardEarned => explorationRewardEarned;
    public float StuckPenaltyTotal => stuckPenaltyTotal;
    public int StuckPenaltySteps => stuckPenaltySteps;

    private void Awake()
    {
        character = player.GetComponent<CharacterController>();
        sensors = player.GetComponent<ModelSensorPackage>();
        if (navigator4) navigation = new QaNavigator4();
        else if (navigator3) navigation = new QaNavigator3();
        sensors.TrackSemanticObjects = navigator4 || navigator3;
        Application.runInBackground = true;
    }

    public override void ResetEpisode(int seed)
    {
        if (waypointNavigation && completionReward <= waypointRewards.PositiveRewardBudget)
            throw new System.InvalidOperationException("Local completion reward must exceed the total waypoint reward budget.");
        // Reuse the room and actors; only their seeded positions and tracking reset.
        sensors.EndAttempt();
        player.EpisodeEnded -= OnPlayerEnded;
        var random = new System.Random(seed);
        Vector3 spawn;
        Vector3 goal;
        if (nearbyExit)
        {
            // Choose direction first, then fit both actors inside the room without direction bias.
            float angle = (float)random.NextDouble() * Mathf.PI * 2f;
            float distance = Mathf.Lerp(minExitDistance, maxExitDistance, (float)random.NextDouble());
            Vector3 offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;
            Bounds bounds = roomFloor.bounds;
            Vector3 min = bounds.min + new Vector3(1.5f, 0f, 1.5f);
            Vector3 max = bounds.max - new Vector3(1.5f, 0f, 1.5f);
            float x = Mathf.Lerp(Mathf.Max(min.x, min.x - offset.x),
                Mathf.Min(max.x, max.x - offset.x), (float)random.NextDouble());
            float z = Mathf.Lerp(Mathf.Max(min.z, min.z - offset.z),
                Mathf.Min(max.z, max.z - offset.z), (float)random.NextDouble());
            spawn = new Vector3(x, bounds.max.y + 0.01f, z);
            goal = spawn + offset;
        }
        else
        {
            spawn = SampleFloorPosition(random);
            do
            {
                goal = SampleFloorPosition(random);
            }
            while (Vector3.Distance(spawn, goal) < 3f);
        }

        character.enabled = false;
        exit.gameObject.SetActive(false);
        player.transform.SetPositionAndRotation(spawn, Quaternion.identity);
        exit.position = goal;
        character.enabled = true;
        exit.gameObject.SetActive(true);
        Physics.SyncTransforms();
        player.BeginTest();
        player.EpisodeEnded += OnPlayerEnded;
        sensors.BeginAttempt();
        InitialExitVisible = sensors.ExitVisible;
        ActiveSeed = seed;
        SpawnPosition = spawn;
        attemptEnded = false;
        hasSensedExit = false;
        exitVisibleForAction = false;
        sensedExitPoint = Vector3.zero;
        closestSensedExitDistance = 0f;
        viewDiscoveryBaseline = sensors.ViewedOpenCellCount;
        explorationRewardEarned = 0f;
        stuckAnchorPosition = player.transform.position;
        stationaryMovementSteps = 0;
        movementRequested = false;
        stuckPenaltyTotal = 0f;
        stuckPenaltySteps = 0;
        actionEndTime = Time.fixedTime;
        if (waypointNavigation && InitialExitVisible)
            throw new System.InvalidOperationException("Waypoint task requires an initially unseen exit.");
        waypointRewards.Reset();
        ResetNavigation();
    }

    private Vector3 SampleFloorPosition(System.Random random, float margin = 1.5f)
    {
        Bounds bounds = roomFloor.bounds;
        float x = Mathf.Lerp(bounds.min.x + margin, bounds.max.x - margin, (float)random.NextDouble());
        float z = Mathf.Lerp(bounds.min.z + margin, bounds.max.z - margin, (float)random.NextDouble());
        return new Vector3(x, bounds.max.y + 0.01f, z);
    }

    private void OnPlayerEnded()
    {
        attemptEnded = true;
        sensors.EndAttempt();
    }

    public override float[] CollectObservation()
    {
        if (waypointNavigation)
            return QaWaypointPolicyMapping.Observe(player.Observe(), sensors, navigation, player.transform.position);
        if (localVision)
            return QaLocalMovementPolicyMapping.Observe(player.Observe(), sensors.Rays);
        return QaPlayerPolicyMapping.Observe(player.Observe(), sensors.ReadSnapshot());
    }

    public override void ApplyAction(float[] action)
    {
        ActionStarting?.Invoke(action);
        movementRequested = false;
        exitVisibleForAction = false;
        sensors.Capture();
        viewDiscoveryBaseline = sensors.ViewedOpenCellCount;
        // A death or exit callback can end the episode between trainer requests.
        if (!attemptEnded && player.EpisodeActive)
        {
            if (!waypointNavigation) SenseExitBeforeAction();
            QaAction command;
            if (waypointNavigation || localVision || movementOnly)
                command = QaLocalMovementPolicyMapping.Decode(action);
            else
                command = QaPlayerPolicyMapping.Decode(action);
            if ((navigator4 || navigator3) && waypointNavigation && !navigation.HasWaypoint)
                command = QaLocalMovementPolicyMapping.Decode(new float[2]);
            movementRequested = new Vector2(command.MoveX, command.MoveY).sqrMagnitude > 0.0001f;
            player.ApplyAction(command);
        }
        actionEndTime = Time.fixedTime + QaPlayerController.StepDurationSeconds;
    }

    public override bool IsActionRunning()
    {
        // Let physics deliver exit/death callbacks before returning the step to Python.
        return Time.fixedTime < actionEndTime;
    }

    public override float CalculateReward(out bool isDone)
    {
        // The host requests reward before observation, so map the completed action here.
        sensors.Capture();
        int newViewedCells = sensors.ViewedOpenCellCount - viewDiscoveryBaseline;
        viewDiscoveryBaseline = sensors.ViewedOpenCellCount;
        QaEpisodeMetrics metrics = player.Metrics;
        float reward = -timeCostPerSecond * QaPlayerController.StepDurationSeconds;
        if (waypointNavigation)
            reward += waypointRewards.Measure(player.transform.position);
        else if (hasSensedExit)
        {
            float distance = DistanceToSensedExit();
            if (exitVisibleForAction && distance < closestSensedExitDistance)
                reward += (closestSensedExitDistance - distance) * visibleExitProgressRewardPerUnit;

            // Consume hidden progress too, so visibility changes cannot pay for old movement.
            closestSensedExitDistance = Mathf.Min(closestSensedExitDistance, distance);
        }

        if (!waypointNavigation && !metrics.Completed && !exitVisibleForAction && !sensors.ExitVisible)
        {
            float explorationReward = Mathf.Min(newViewedCells * viewDiscoveryRewardPerCell,
                maxViewDiscoveryRewardPerAction,
                Mathf.Max(0f, maxViewDiscoveryRewardPerAttempt - explorationRewardEarned));
            reward += explorationReward;
            explorationRewardEarned += explorationReward;
        }

        if (!metrics.Completed && !metrics.PlayerDied)
            reward -= CalculateStuckPenalty();

        isDone = metrics.Completed || metrics.PlayerDied || metrics.ElapsedSeconds >= maxEpisodeSeconds;
        if (metrics.Completed)
        {
            reward += completionReward;
        }
        if (isDone && !metrics.Completed && !metrics.PlayerDied)
        {
            attemptEnded = true;
            sensors.EndAttempt();
        }
        ActionMeasured?.Invoke(isDone);
        if (waypointNavigation && !isDone) AdvanceNavigation(true);
        return reward;
    }

    private float CalculateStuckPenalty()
    {
        Vector3 displacement = player.transform.position - stuckAnchorPosition;
        displacement.y = 0f;
        // Track continuous blocked movement; sliding away or stopping resets the timer.
        if (!movementRequested || displacement.sqrMagnitude >= stuckDistanceThreshold * stuckDistanceThreshold)
        {
            stuckAnchorPosition = player.transform.position;
            stationaryMovementSteps = 0;
            return 0f;
        }

        stationaryMovementSteps++;
        if (stationaryMovementSteps < stuckStepThreshold)
            return 0f;

        float penalty = stuckPenaltyPerSecond * QaPlayerController.StepDurationSeconds;
        stuckPenaltyTotal += penalty;
        stuckPenaltySteps++;
        return penalty;
    }

    private void SenseExitBeforeAction()
    {
        QaRayObservation[] rays = sensors.Rays;
        int nearestExitRay = -1;
        float nearestDistance = float.PositiveInfinity;
        for (int i = 0; i < rays.Length; i++)
        {
            if (rays[i].HitId == QaObjectType.LevelEnd && rays[i].Distance01 < nearestDistance)
            {
                nearestExitRay = i;
                nearestDistance = rays[i].Distance01;
            }
        }

        exitVisibleForAction = nearestExitRay >= 0;
        if (exitVisibleForAction && !hasSensedExit)
        {
            // Keep the first sensed point fixed; changing rays must not manufacture progress.
            sensedExitPoint = sensors.Traces[nearestExitRay].Endpoint;
            closestSensedExitDistance = DistanceToSensedExit();
            hasSensedExit = true;
        }

        if (hasSensedExit)
            closestSensedExitDistance = Mathf.Min(closestSensedExitDistance, DistanceToSensedExit());
    }

    private float DistanceToSensedExit()
    {
        Vector3 difference = player.transform.position - sensedExitPoint;
        difference.y = 0f;
        return difference.magnitude;
    }
}
