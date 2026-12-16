using System;
using UnityEngine;

// Drives one QA gameplay episode on a generated level: applies QaAction
// commands, casts the ray sensors, and accumulates QaEpisodeMetrics. This is
// the in-engine half of the qa_framework contract; a future Unity transport
// adapter calls BeginTest/ApplyAction in place of FakeQAEnvironment.
[RequireComponent(typeof(CharacterController))]
public sealed class QaPlayerController : MonoBehaviour
{
    private const float StepDurationSeconds = 0.1f;

    [SerializeField] private float moveSpeed = 4f;
    [SerializeField] private float turnDegreesPerSecond = 720f;
    [SerializeField] private float attackRange = 1.25f;
    [SerializeField] private float attackDamage = 1f;
    [SerializeField] private float interactRange = 1.25f;
    [SerializeField] private float maxHealth = 10f;
    [SerializeField] private int rayCount = 16;
    [SerializeField] private float rayDistance = 12f;
    [SerializeField] private float rayHeight = 0.6f;
    [SerializeField] private float stuckDistanceThreshold = 0.05f;
    [SerializeField] private int stuckStepThreshold = 20;

    private CharacterController controller;
    private PlayerEquipment equipment;
    private float attackCooldownRemaining;
    private float health;
    private int powerupCount;
    private QaAction previousAction;
    private QaEpisodeMetrics metrics;
    private bool episodeActive;
    private Vector3 stuckCheckPosition;
    private int stepsSinceStuckCheck;

    public bool EpisodeActive => episodeActive;
    public QaEpisodeMetrics Metrics => metrics;
    public float DistanceMoved { get; private set; }
    public int EnemyAttacksStarted { get; private set; }
    public float DamageThreatened { get; private set; }
    public event Action StepCompleted;
    public event Action<ItemDefinition, Vector3> PickupCollected;
    public void ReportEnemyAttackStarted(float damage = 1f)
    {
        if (!episodeActive) return;
        EnemyAttacksStarted++;
        DamageThreatened += Mathf.Max(0, damage);
    }
    public PlayerEquipment Equipment => equipment;
    // Name of the last item used and when, so the HUD can confirm a pickup did something.
    public string LastPickupName { get; private set; }
    public float LastPickupTime { get; private set; }
    public float Health => health;
    public float MaxHealth => maxHealth;
    public bool IsDead => health <= 0f;
    // Held with the block ability while a shield is equipped. Stops incoming damage until
    // the shield breaks, but the player can't attack.
    public bool IsBlocking { get; private set; }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        equipment = GetComponent<PlayerEquipment>();
        if (equipment == null)
            equipment = gameObject.AddComponent<PlayerEquipment>();
        if (GetComponent<PlayerShieldBubble>() == null)
            gameObject.AddComponent<PlayerShieldBubble>();

        // Health is live from spawn, not only during a QA episode; BeginTest refills it.
        health = maxHealth;
        metrics = new QaEpisodeMetrics();
    }

    // Resets health, metrics and the previous action, matching QAEnvironment.reset semantics.
    public void BeginTest()
    {
        DistanceMoved = 0f;
        EnemyAttacksStarted = 0;
        DamageThreatened = 0;
        health = maxHealth;
        powerupCount = 0;
        previousAction = QaAction.Noop;
        metrics = new QaEpisodeMetrics();
        stuckCheckPosition = transform.position;
        stepsSinceStuckCheck = 0;
        attackCooldownRemaining = 0f;
        IsBlocking = false;
        equipment.ResetLoadout();
        episodeActive = true;
    }

    // Returns the current observation without acting, matching QAEnvironment.reset's
    // initial observation (sensed, but with no movement/attack/interact applied).
    public QaObservation Observe()
    {
        return Sense(previousAction);
    }

    // Applies one QA command and returns the resulting observation, matching QAEnvironment.step.
    public QaObservation ApplyAction(QaAction action)
    {
        if (!episodeActive)
            throw new InvalidOperationException("Call BeginTest before applying actions.");

        equipment.Tick(StepDurationSeconds);
        attackCooldownRemaining -= StepDurationSeconds;

        Vector3 beforeMove = transform.position;
        Move(action);
        Vector3 travelled = transform.position - beforeMove;
        DistanceMoved += new Vector2(travelled.x, travelled.z).magnitude;

        IsBlocking = action.Block && equipment.CanBlock;
        if (action.Attack && !IsBlocking && attackCooldownRemaining <= 0f)
            PerformAttack();

        if (action.Interact)
            PerformInteract();

        metrics.StepCount++;
        metrics.ElapsedSeconds = metrics.StepCount * StepDurationSeconds;
        UpdateStuckTracking();

        QaObservation observation = Sense(action);
        previousAction = action;
        StepCompleted?.Invoke();
        return observation;
    }

    private void Move(QaAction action)
    {
        Vector3 moveInput = new Vector3(action.MoveX, 0f, action.MoveY);
        if (moveInput.sqrMagnitude > 1f)
            moveInput.Normalize();

        Vector3 motion = moveInput * (equipment.MoveSpeed(moveSpeed) * StepDurationSeconds);
        motion += Physics.gravity * (StepDurationSeconds * StepDurationSeconds);
        controller.Move(motion);

        if (moveInput.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveInput, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation, targetRotation, turnDegreesPerSecond * StepDurationSeconds);
        }
    }

    private void PerformAttack()
    {
        float range = equipment.AttackRange(attackRange);
        float damage = equipment.AttackDamage(attackDamage);
        attackCooldownRemaining = equipment.AttackCooldown;

        Vector3 center = transform.position + transform.forward * (range * 0.5f);
        Collider[] hits = Physics.OverlapSphere(center, range);
        var damaged = new System.Collections.Generic.HashSet<UnityEngine.Object>();
        foreach (Collider hit in hits)
        {
            Vector3 target = hit.bounds.center;
            Vector3 origin = transform.position + Vector3.up * 0.6f;
            Vector3 delta = target - origin;
            bool blocked = Physics.Raycast(origin, delta.normalized, out RaycastHit obstacle, delta.magnitude, ~0, QueryTriggerInteraction.Ignore)
                && obstacle.collider != hit;
            if (blocked) continue;
            QaEnemy enemy = hit.GetComponentInParent<QaEnemy>();
            if (enemy != null && damaged.Add(enemy) && enemy.TakeDamage(damage))
                metrics.EnemiesKilled++;
            BreakableCover cover = hit.GetComponentInParent<BreakableCover>();
            if (cover != null && damaged.Add(cover)) cover.TakeDamage(damage);
        }
    }

    private void PerformInteract()
    {
        Collider[] hits = Physics.OverlapSphere(transform.position, interactRange);
        var used = new System.Collections.Generic.HashSet<IInteractable>();
        foreach (Collider hit in hits)
        {
            // An object with several colliders is still only used once per Interact.
            IInteractable interactable = hit.GetComponentInParent<IInteractable>();
            if (interactable != null && used.Add(interactable))
                interactable.Interact(this);

            QaLootPickup loot = hit.GetComponentInParent<QaLootPickup>();
            if (loot != null && loot.TryCollect())
            {
                powerupCount++;
                metrics.PowerupsUsed++;
                UseItem(loot.Item);
                PickupCollected?.Invoke(loot.Item, loot.transform.position);
            }
        }
    }

    private void UseItem(ItemDefinition item)
    {
        LastPickupName = item != null ? item.DisplayName : "Plain powerup (no effect)";
        LastPickupTime = Time.time;

        if (item is PowerupDefinition powerup && powerup.Effect == PowerupEffect.Heal)
            health = Mathf.Min(maxHealth, health + powerup.Amount);
        else if (item != null)
            equipment.Equip(item);
    }

    // Called by enemy attacks. A raised shield soaks the hit first, and whatever breaks
    // through is reduced by shields and powerups. Marks player death once health reaches zero.
    public void ReportDamage(float amount)
    {
        if (IsBlocking)
        {
            amount = equipment.Block(amount);
            IsBlocking = equipment.CanBlock;
            if (amount <= 0f)
                return;
        }

        amount = equipment.DamageTaken(amount);
        if (IsDead || amount <= 0f)
            return;

        health = Mathf.Max(0f, health - amount);
        if (!episodeActive)
            return;

        // Metrics only describe QA episodes.
        metrics.DamageTaken += amount;
        if (IsDead)
        {
            metrics.PlayerDied = true;
            episodeActive = false;
        }
    }

    // Called by QaExitZone when the player reaches the level's designated exit.
    public void ReportExitReached()
    {
        if (!episodeActive)
            return;

        metrics.Completed = true;
        episodeActive = false;
    }

    private void UpdateStuckTracking()
    {
        stepsSinceStuckCheck++;
        if (stepsSinceStuckCheck < stuckStepThreshold)
            return;

        float moved = Vector3.Distance(transform.position, stuckCheckPosition);
        if (moved < stuckDistanceThreshold)
            metrics.StuckEvents++;

        stuckCheckPosition = transform.position;
        stepsSinceStuckCheck = 0;
    }

    private QaObservation Sense(QaAction previous)
    {
        var rays = new QaRayObservation[rayCount];
        Vector3 origin = transform.position + Vector3.up * rayHeight;

        for (int i = 0; i < rayCount; i++)
        {
            float angle = i * (360f / rayCount);
            Vector3 direction = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;

            rays[i] = Physics.Raycast(origin, direction, out RaycastHit hit, rayDistance)
                ? new QaRayObservation(true, Mathf.Clamp01(hit.distance / rayDistance), ClassifyHit(hit.collider))
                : QaRayObservation.Miss;
        }

        return new QaObservation(Mathf.Clamp01(health / maxHealth), powerupCount, rays, previous);
    }

    private static QaObjectType ClassifyHit(Collider collider)
    {
        if (collider.CompareTag("Exit"))
            return QaObjectType.Exit;
        if (collider.GetComponentInParent<QaEnemy>() != null || collider.GetComponentInParent<EnemyProjectile>() != null)
            return QaObjectType.Enemy;
        if (collider.GetComponentInParent<QaLootPickup>() != null)
            return QaObjectType.Loot;
        if (collider.CompareTag("Wall") || collider.CompareTag("OuterCorner"))
            return QaObjectType.Obstacle;

        return QaObjectType.None;
    }
}
