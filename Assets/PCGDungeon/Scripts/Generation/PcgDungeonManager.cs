using UnityEngine;
using UnityEngine.InputSystem;

public class PcgDungeonManager : MonoBehaviour
{
    [SerializeField] private Generator dungeonGenerator;
    [SerializeField] private PcgPolicyRunner policyRunner;
    [SerializeField] private DungeonValidator validator;
    [SerializeField] private QaPolicyRunner qaPolicyRunner;

    [SerializeField] private bool generateOnStart = true;
    [SerializeField] private float qaStepIntervalSeconds = 1f;
    [SerializeField] private int maxQaSteps = 1000;
    [SerializeField] private float autoResetIntervalSeconds;
    [SerializeField] private int maxQaRuns;

    // Tab toggles between the QA policy and keyboard play (WASD or arrows move, Space
    // attack, E interact). Both drive the same QaPlayerController.ApplyAction.
    [SerializeField] private bool manualControl;
    [SerializeField] private float manualStepIntervalSeconds = 0.1f;

    private QaPlayerController activePlayer;
    private ModelSensorPackage activeSensors;
    private float qaStepTimer;
    private float autoResetTimer;
    private bool remoteControlActive;
    private PcgGenerationParameters activeParameters;
    private DungeonQaAdapter qaAdapter;
    private int completedQaRuns;
    private bool manualAttackQueued;
    private bool manualInteractQueued;
    private DungeonCamera dungeonCamera;

    // The spawned QA player for the current episode, ready for ApplyAction calls. Null until a dungeon is accepted.
    public QaPlayerController ActivePlayer => activePlayer;
    public int ActiveSeed => activeParameters.Seed;
    public string PlayerEpisodeEndReason { get; private set; }
    public int CompletedQaRuns => completedQaRuns;
    public bool QaTestingComplete => maxQaRuns > 0 && completedQaRuns >= maxQaRuns;
    public Vector3 ExitPosition => dungeonGenerator.BossSpawnRoom.transform.position;
    public GenerationSettings GenerationSettings => dungeonGenerator.GenerationSettings;
    public int GeneratedRoomCount => dungeonGenerator.GetComponentsInChildren<Room>().Length;

    // Keep the boss's separate dimensions out of the regular-room training metric.
    public Vector2 GeneratedRegularRoomSize
    {
        get
        {
            Vector2 total = Vector2.zero;
            int count = 0;
            foreach (Room room in dungeonGenerator.GetComponentsInChildren<Room>())
            {
                if (room == dungeonGenerator.BossSpawnRoom)
                    continue;

                Vector2Int size = room.GeneratedSize;
                total += new Vector2(size.x, size.y);
                count++;
            }
            if (count == 0)
                return Vector2.zero;
            return total / count;
        }
    }

    // A demo owns round progression: R, Tab, auto reset and the step cap are off, and only keyboard play is
    // stepped here (the demo steps its own bot).
    public bool DemoControl { get; set; }
    public bool ManualControl
    {
        get => manualControl;
        set
        {
            manualControl = value;
            qaStepTimer = 0f;
            manualAttackQueued = manualInteractQueued = false;
        }
    }

    // External RL training owns stepping while enabled; local play stays idle.
    public bool RemoteControlActive
    {
        get => remoteControlActive;
        set
        {
            remoteControlActive = value;
            if (value)
                EndPlayerEpisode("reset");
        }
    }

    private void Awake()
    {
        if (qaPolicyRunner == null)
            qaPolicyRunner = GetComponent<QaPolicyRunner>() ?? gameObject.AddComponent<QaPolicyRunner>();
    }

    private void Start()
    {
        if (generateOnStart)
            StartEpisode();
    }

    private void Update()
    {
        if (remoteControlActive)
            return;

        if (DemoControl)
        {
            if (manualControl)
                DriveQaPlayer();
            return;
        }

        if (activePlayer != null && maxQaSteps > 0 && activePlayer.Metrics.StepCount >= maxQaSteps)
            EndPlayerEpisode("max_steps");

        if (QaTestingComplete)
            return;

        // Continue the testing schedule even after the current attempt has ended.
        if (autoResetIntervalSeconds > 0f)
        {
            autoResetTimer += Time.deltaTime;
            if (autoResetTimer >= autoResetIntervalSeconds)
            {
                StartEpisode();
                return;
            }
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            StartEpisode();

        if (keyboard != null && keyboard.tabKey.wasPressedThisFrame)
        {
            manualControl = !manualControl;
            qaStepTimer = 0f;
            Debug.Log(manualControl ? "Manual control (WASD, Space attack, E interact, hold Q block)" : "QA policy control");
        }

        DriveQaPlayer();
    }

    // Steps the QA bot at a fixed cadence rather than once per frame, so
    // gameplay timing matches QaPlayerController's StepDurationSeconds assumption.
    private void DriveQaPlayer()
    {
        if (activePlayer == null || !activePlayer.EpisodeActive)
            return;

        Keyboard keyboard = Keyboard.current;
        if (manualControl && keyboard != null)
        {
            // Latch presses between steps so a quick tap isn't missed.
            manualAttackQueued |= keyboard.spaceKey.wasPressedThisFrame;
            manualInteractQueued |= keyboard.eKey.wasPressedThisFrame;
        }

        bool waypointGameplay = !manualControl && qaPolicyRunner.UsesWaypointGameplay;
        float interval = qaStepIntervalSeconds;
        if (manualControl) interval = manualStepIntervalSeconds;
        else if (waypointGameplay) interval = QaPlayerController.StepDurationSeconds;
        qaStepTimer += Time.deltaTime;
        if (qaStepTimer < interval)
            return;

        qaStepTimer = 0f;
        if (waypointGameplay)
        {
            qaPolicyRunner.GameplayAgent.Step();
            return;
        }

        ModelSensorPackage sensors = activeSensors;
        sensors.Capture();
        QaAction action;
        if (manualControl)
            action = ReadManualAction(keyboard);
        else
            action = qaPolicyRunner.Decide(activePlayer.Observe(), sensors.ReadSnapshot());
        activePlayer.ApplyAction(action);
        sensors.Capture();
    }

    private QaAction ReadManualAction(Keyboard keyboard)
    {
        if (keyboard == null)
            return QaAction.Noop;

        // WASD or the arrow keys.
        float right = (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed ? 1f : 0f)
            - (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed ? 1f : 0f);
        float forward = (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed ? 1f : 0f)
            - (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed ? 1f : 0f);

        // W moves up the screen: rotate input by the follow camera's fixed yaw when there is one.
        Vector3 move = new Vector3(right, 0f, forward);
        if (dungeonCamera == null && Camera.main != null)
            dungeonCamera = Camera.main.GetComponent<DungeonCamera>();
        if (dungeonCamera != null)
            move = dungeonCamera.PlanarRight * right + dungeonCamera.PlanarForward * forward;
        if (move.sqrMagnitude > 1f)
            move.Normalize();

        float moveX = move.x;
        float moveY = move.z;
        bool attack = manualAttackQueued || keyboard.spaceKey.isPressed;
        bool interact = manualInteractQueued;
        // Hold Q to keep the shield up.
        int ability = keyboard.qKey.isPressed ? QaAction.BlockAbility : 0;

        manualAttackQueued = false;
        manualInteractQueued = false;
        return new QaAction(moveX, moveY, attack, interact, ability);
    }

    [ContextMenu("Start Episode")]
    public void StartEpisode()
    {
        if (remoteControlActive || QaTestingComplete)
            return;

        int seed = Random.Range(0, int.MaxValue);
        StartPlayerEpisode(seed);
    }

    // Generates a seeded dungeon and initializes its player for local play or external training.
    public bool StartPlayerEpisode(int seed)
    {
        if (QaTestingComplete)
            return false;

        PcgGenerationParameters parameters =
            policyRunner.Decide(seed);

        return StartPlayerEpisode(parameters);
    }

    // Controlled evaluations can supply layout parameters without invoking the PCG policy.
    public bool StartPlayerEpisode(PcgGenerationParameters parameters)
    {
        if (QaTestingComplete)
            return false;

        if (!GenerateDungeon(parameters))
        {
            if (!QaTestingComplete)
                Debug.Log("Dungeon generation failed for seed " + parameters.Seed);
            return false;
        }

        Debug.Log("Dungeon accepted (seed " + parameters.Seed + ", policy rooms " + parameters.RoomCount
            + ", generated rooms " + GeneratedRoomCount + ")");

        activeParameters = parameters;
        activePlayer = SpawnOrReuseQaPlayer();
        activeSensors = activePlayer.GetComponent<ModelSensorPackage>();
        activePlayer.BeginTest();
        Physics.SyncTransforms();
        activeSensors.BeginAttempt();
        activePlayer.EpisodeEnded += OnPlayerEpisodeEnded;
        PlayerEpisodeEndReason = "";
        // QA reporting is opt-in: developers attach the adapter in the scenes that record it.
        qaAdapter = GetComponent<DungeonQaAdapter>();
        if (qaAdapter != null)
            qaAdapter.StartUnit("dungeon-" + parameters.Seed);
        qaPolicyRunner.BeginEpisode(parameters.Seed);
        if (qaPolicyRunner.UsesWaypointGameplay)
        {
            int keys = dungeonGenerator.ExitGate != null ? dungeonGenerator.ExitGate.RequiredKeys :
                dungeonGenerator.ExitLocks.Count > 0 ? 1 : 0;
            int puzzles = dungeonGenerator.GetComponentsInChildren<RoomPuzzle>().Length;
            int arenas = dungeonGenerator.GetComponentsInChildren<BossRoomEncounter>().Length;
            qaPolicyRunner.BeginGameplayEpisode(activePlayer, activeSensors, keys, puzzles, arenas,
                dungeonGenerator.GenerationSettings.generation.dungeonType);
        }
        qaStepTimer = 0f;
        return true;
    }

    private void OnPlayerEpisodeEnded()
    {
        if (activePlayer.Metrics.Completed)
            EndPlayerEpisode("completed");
        else
            EndPlayerEpisode("player_died");
    }

    // Capture the final player state before regeneration can destroy its components.
    public void EndPlayerEpisode(string reason)
    {
        if (activePlayer == null)
            return;

        PlayerEpisodeEndReason = reason;
        activeSensors.EndAttempt();
        if (qaAdapter != null)
            qaAdapter.EndUnit();
        qaPolicyRunner.EndGameplayEpisode();
        activePlayer.EpisodeEnded -= OnPlayerEpisodeEnded;
        activePlayer = null;
        activeSensors = null;
        completedQaRuns++;
        if (QaTestingComplete)
            Debug.Log("QA testing complete: " + completedQaRuns + " attempts.", this);
    }

    // Training uses the same generation path without spawning or stepping a QA player.
    public bool GenerateDungeon(PcgGenerationParameters parameters)
    {
        EndPlayerEpisode("reset");
        autoResetTimer = 0f;
        if (QaTestingComplete)
            return false;
        if (!dungeonGenerator.RunProgram(parameters))
        {
            return false;
        }

        return validator.Validate(dungeonGenerator).IsValid;
    }

    // The checked-in generation settings currently ship no player prefab, so
    // this falls back to a capsule placeholder rather than leaving nothing to play with.
    private QaPlayerController SpawnOrReuseQaPlayer()
    {
        GameObject playerObject = dungeonGenerator.Player;
        if (playerObject == null)
        {
            playerObject = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            playerObject.transform.localScale = new Vector3(0.6f, 1f, 0.6f);
            playerObject.name = "QaPlayer (Placeholder)";
            playerObject.transform.SetParent(dungeonGenerator.transform);
            playerObject.transform.position = dungeonGenerator.PlayerSpawnRoom.transform.position + Vector3.up;
            DestroyImmediate(playerObject.GetComponent<CapsuleCollider>());
            // CharacterController's radius/height are independent of transform scale and
            // default to 0.5/2 - exactly a full 1-unit grid tile with no clearance at all.
            CharacterController controller = playerObject.AddComponent<CharacterController>();
            controller.radius = 0.3f;
            controller.height = 1.6f;
            controller.center = new Vector3(0f, 0.8f, 0f);
        }

        QaPlayerController qaPlayer = playerObject.GetComponent<QaPlayerController>();
        if (qaPlayer == null)
            qaPlayer = playerObject.AddComponent<QaPlayerController>();
        if (playerObject.GetComponent<ModelSensorPackage>() == null)
            playerObject.AddComponent<ModelSensorPackage>();
        return qaPlayer;
    }
}
