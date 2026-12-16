using UnityEngine;

// Simple steering AI for a generated enemy: wait in its room, chase the player
// on sight, wind up and hit when in range, and walk home when the player leaves.
// Enemies are leashed to the room they spawned in (its trigger BoxCollider), so
// they never need pathfinding through corridors. Everything runs on the fixed
// timestep with no randomness, so a seeded episode plays out identically.
[RequireComponent(typeof(QaEnemy), typeof(Rigidbody))]
public sealed class EnemyBrain : MonoBehaviour
{
    public enum AttackType { Melee, Projectile }
    private enum State { Idle, Chase, Attack, Return }

    [Header("Senses")]
    // Enemies see all the way around them, up to this far, when no wall is in the way.
    [SerializeField] private float aggroRange = 6f;
    // How far past the walls of its own room an enemy still notices and chases the
    // player. Zero keeps it to its room.
    [SerializeField] private float leashPadding = 0f;
    [SerializeField] private float eyeHeight = 0.6f;
    [SerializeField] private LayerMask obstacleMask = ~0;

    [Header("Movement")]
    [SerializeField] private float moveSpeed = 2f;
    [SerializeField] private float turnSpeed = 540f;
    [SerializeField] private float bodyRadius = 0.35f;
    [SerializeField] private float lookAhead = 0.75f;

    [Header("Attack")]
    [SerializeField] private float attackRange = 1.1f;
    [SerializeField] private float attackDamage = 1f;
    [SerializeField, Min(0f)] private float coverDamage = 1f;
    [SerializeField] private float windupTime = 0.4f;
    [SerializeField] private float cooldownTime = 1f;
    [SerializeField] private AttackType attackType;
    [SerializeField] private EnemyProjectile projectilePrefab;
    [SerializeField] private GameObject attackIndicator;

    // Rotations tried, in order, when the straight path is blocked.
    private static readonly float[] SteerAngles = { 0f, 45f, -45f, 90f, -90f };
    private const float PlayerSearchInterval = 1f;

    private Rigidbody body;
    private QaPlayerController player;
    private Bounds leash;
    private bool hasLeash;
    private Vector3 homePosition;
    private State state = State.Idle;
    private float stateTimer;
    private float strikeTimer = -1f;
    private float nextPlayerSearch;
    private Vector3 aimedPosition;

    public string StateName { get => state.ToString(); }
    public AttackType AttackStyle => attackType;
    public float MoveSpeed => moveSpeed;
    public float CoverDamage => coverDamage;
    // Damage one attack deals to the player, melee or shot (the player state's damage-threatened measure).
    public float AttackDamage => attackDamage;
    public float AttackRange => attackRange;
    public float RemainingWindup => strikeTimer >= 0f ? Mathf.Max(0f, stateTimer - cooldownTime) : -1f;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
    }

    private void Start()
    {
        homePosition = transform.position;

        // The generator parents enemies to their room. Build the leash from the room's size and
        // position rather than its trigger collider: Collider.bounds can still be empty on the
        // frame a collider was added, which would make the player look permanently out of reach.
        Room room = GetComponentInParent<Room>();
        if (room != null && room.GeneratedSize != Vector2Int.zero)
        {
            float padding = 2f * Mathf.Max(0f, leashPadding);
            leash = new Bounds(room.transform.position, new Vector3(room.GeneratedSize.x - 1 + padding, 4f, room.GeneratedSize.y - 1 + padding));
            hasLeash = true;
        }
    }

    // Lets a level make its enemies more aggressive. Call before the enemy's first
    // frame, since the leash is built in Start.
    public float WindupTime => windupTime;

    // Level tuning (Catacombs EnemyWindupScale): more or less time to dodge each attack.
    public void ScaleWindup(float scale)
    {
        windupTime *= Mathf.Max(0.05f, scale);
    }

    public void ConfigureSenses(float sightRange, float chasePastRoom)
    {
        aggroRange = sightRange;
        leashPadding = chasePastRoom;
    }

    private void FixedUpdate()
    {
        FindPlayer();
        stateTimer -= Time.fixedDeltaTime;

        switch (state)
        {
            case State.Idle:
                if (CanSeePlayer())
                    state = State.Chase;
                break;

            case State.Chase:
                BreakableCover cover = CoverBetweenPlayer();
                if (!CanSeePlayer())
                    state = State.Return;
                else if ((cover != null ? cover.DistanceFrom(transform.position) : FlatDistanceTo(player.transform.position)) <= attackRange)
                    BeginAttack();
                else
                    MoveTowards(cover != null ? cover.transform.position : player.transform.position);
                break;

            case State.Attack:
                if (strikeTimer >= 0f && stateTimer <= cooldownTime)
                {
                    strikeTimer = -1f;
                    Strike();
                }
                FaceTowards(player != null ? player.transform.position : transform.position + transform.forward);
                if (stateTimer <= 0f)
                    state = CanSeePlayer() ? State.Chase : State.Return;
                break;

            case State.Return:
                if (CanSeePlayer())
                    state = State.Chase;
                else if (FlatDistanceTo(homePosition) <= 0.1f)
                    state = State.Idle;
                else
                    MoveTowards(homePosition);
                break;
        }
    }

    private void BeginAttack()
    {
        state = State.Attack;
        stateTimer = windupTime + cooldownTime;
        strikeTimer = windupTime;
        aimedPosition = player != null ? player.transform.position : transform.position + transform.forward;
        if (attackIndicator != null) attackIndicator.SetActive(true);
    }

    // Lands at the end of the windup, so the player can dodge by stepping out of range.
    private void Strike()
    {
        if (attackIndicator != null) attackIndicator.SetActive(false);
        if (attackType == AttackType.Projectile)
        {
            if (projectilePrefab != null && player != null && !player.IsDead && CanSeePlayer())
            {
                Vector3 direction = Flat(aimedPosition - transform.position).normalized;
                if (direction.sqrMagnitude < 0.001f) direction = transform.forward;
                Vector3 origin = transform.position + Vector3.up * eyeHeight;
                EnemyProjectile projectile = Instantiate(projectilePrefab, origin, Quaternion.LookRotation(direction), transform.parent);
                projectile.Launch(direction, attackDamage, coverDamage);
            }
            return;
        }
        BreakableCover cover = CoverBetweenPlayer();
        if (cover != null)
        {
            if (cover.DistanceFrom(transform.position) <= attackRange) cover.TakeDamage(coverDamage);
            return; // A melee strike cannot hit the player through intact cover.
        }
        if (player != null && FlatDistanceTo(player.transform.position) <= attackRange)
            player.ReportDamage(attackDamage);
    }

    private void FindPlayer()
    {
        if (player != null || Time.fixedTime < nextPlayerSearch)
            return;

        player = FindFirstObjectByType<QaPlayerController>();
        nextPlayerSearch = Time.fixedTime + PlayerSearchInterval;
    }

    // In range, inside this enemy's room (plus its leash padding), and not behind a wall.
    private bool CanSeePlayer()
    {
        if (player == null)
            return false;

        Vector3 target = player.transform.position;
        if (FlatDistanceTo(target) > aggroRange)
            return false;
        if (hasLeash && !leash.Contains(new Vector3(target.x, leash.center.y, target.z)))
            return false;

        Vector3 eye = transform.position + Vector3.up * eyeHeight;
        Vector3 toPlayer = Flat(target - eye);
        if (!Physics.Raycast(eye, toPlayer.normalized, out RaycastHit hit, toPlayer.magnitude, obstacleMask, QueryTriggerInteraction.Ignore))
            return true;

        // A crate buys time but does not make enemies abandon the encounter forever.
        return hit.collider.GetComponentInParent<QaPlayerController>() != null
            || (coverDamage > 0f && hit.collider.GetComponentInParent<BreakableCover>() != null);
    }

    private BreakableCover CoverBetweenPlayer()
    {
        if (player == null) return null;
        Vector3 eye = transform.position + Vector3.up * eyeHeight;
        Vector3 delta = Flat(player.transform.position - transform.position);
        if (Physics.Raycast(eye, delta.normalized, out RaycastHit hit, delta.magnitude, obstacleMask, QueryTriggerInteraction.Ignore))
            return hit.collider.GetComponentInParent<BreakableCover>();
        return null;
    }

    private void MoveTowards(Vector3 target)
    {
        Vector3 desired = Flat(target - transform.position);
        if (desired.sqrMagnitude < 0.0001f)
            return;

        Vector3 direction = ChooseDirection(desired.normalized);
        if (direction == Vector3.zero)
            return;

        float step = Mathf.Min(moveSpeed * Time.fixedDeltaTime, desired.magnitude);
        Vector3 next = transform.position + direction * step;
        if (hasLeash)
        {
            next.x = Mathf.Clamp(next.x, leash.min.x, leash.max.x);
            next.z = Mathf.Clamp(next.z, leash.min.z, leash.max.z);
        }

        body.MovePosition(next);
        FaceTowards(transform.position + direction);
    }

    // Steers around props by trying the straight path first, then wider angles.
    private Vector3 ChooseDirection(Vector3 desired)
    {
        Vector3 origin = transform.position + Vector3.up * eyeHeight;
        foreach (float angle in SteerAngles)
        {
            Vector3 candidate = Quaternion.Euler(0f, angle, 0f) * desired;
            if (!Physics.SphereCast(origin, bodyRadius, candidate, out RaycastHit hit, lookAhead, obstacleMask, QueryTriggerInteraction.Ignore)
                || hit.collider.GetComponentInParent<QaPlayerController>() != null)
                return candidate;
        }

        return Vector3.zero;
    }

    private void FaceTowards(Vector3 target)
    {
        Vector3 direction = Flat(target - transform.position);
        if (direction.sqrMagnitude < 0.0001f)
            return;

        Quaternion look = Quaternion.LookRotation(direction);
        body.MoveRotation(Quaternion.RotateTowards(transform.rotation, look, turnSpeed * Time.fixedDeltaTime));
    }

    private float FlatDistanceTo(Vector3 target)
    {
        return Flat(target - transform.position).magnitude;
    }

    private static Vector3 Flat(Vector3 vector)
    {
        vector.y = 0f;
        return vector;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, aggroRange);
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRange);
    }

    private void OnDisable()
    {
        if (attackIndicator != null) attackIndicator.SetActive(false);
    }
}
