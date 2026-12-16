using System;
using UnityEngine;

// Applies gameplay commands and records player state and episode metrics.
// Unity policies and the RL training adapter use the same controller.
[RequireComponent(typeof(CharacterController))]
public sealed class QaPlayerController : MonoBehaviour
{
    public const float StepDurationSeconds = 0.1f;

    [SerializeField] private float moveSpeed = 4f;
    [SerializeField] private float turnDegreesPerSecond = 720f;
    [SerializeField] private float attackRange = 1.25f;
    [SerializeField] private float attackDamage = 1f;
    [SerializeField] private float interactRange = 1.25f;
    [SerializeField] private float maxHealth = 10f;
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
    public event Action EpisodeEnded;
    public event Action<QaLootPickup> ItemCollected;
    internal event Action<QaEnemy> EnemyDefeated;
    public PlayerEquipment Equipment => equipment;
    // Name of the last item used and when, so the HUD can confirm a pickup did something.
    public string LastPickupName { get; private set; }
    public float LastPickupTime { get; private set; }
    public float Health => health;
    public float MaxHealth => maxHealth;
    public float CurrentAttackRange => equipment.AttackRange(attackRange);
    public float CurrentMoveSpeed => equipment.MoveSpeed(moveSpeed);
    public int PuzzlesSolved { get; private set; }
    public int ArenasCleared { get; private set; }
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
        health = maxHealth;
        powerupCount = 0;
        previousAction = QaAction.Noop;
        metrics = new QaEpisodeMetrics();
        stuckCheckPosition = transform.position;
        stepsSinceStuckCheck = 0;
        attackCooldownRemaining = 0f;
        IsBlocking = false;
        PuzzlesSolved = 0;
        ArenasCleared = 0;
        equipment.ResetLoadout();
        episodeActive = true;
    }

    // Returns gameplay state without acting. Model perception is collected separately.
    public QaObservation Observe()
    {
        return new QaObservation(Mathf.Clamp01(health / maxHealth), powerupCount, previousAction);
    }

    // Applies one QA command and returns the resulting observation, matching QAEnvironment.step.
    public QaObservation ApplyAction(QaAction action) => ApplyAction(action, true);

    internal QaObservation ApplyAction(QaAction action, bool allowExitInteraction)
    {
        if (!episodeActive)
            throw new InvalidOperationException("Call BeginTest before applying actions.");

        // Exit/death callbacks can publish this action's final state during movement.
        metrics.StepCount++;
        metrics.ElapsedSeconds = metrics.StepCount * StepDurationSeconds;
        equipment.Tick(StepDurationSeconds);
        attackCooldownRemaining -= StepDurationSeconds;

        Move(action);

        IsBlocking = action.Block && equipment.CanBlock;
        if (action.Attack && !IsBlocking && attackCooldownRemaining <= 0f)
            PerformAttack();

        if (action.Interact)
            PerformInteract(allowExitInteraction);

        UpdateStuckTracking();

        previousAction = action;
        return Observe();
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
            {
                metrics.EnemiesKilled++;
                EnemyDefeated?.Invoke(enemy);
            }
            BreakableCover cover = hit.GetComponentInParent<BreakableCover>();
            if (cover != null && damaged.Add(cover)) cover.TakeDamage(damage);
        }
    }

    private void PerformInteract(bool allowExitInteraction)
    {
        Collider[] hits = Physics.OverlapSphere(transform.position, interactRange);
        var used = new System.Collections.Generic.HashSet<IInteractable>();
        foreach (Collider hit in hits)
        {
            // An object with several colliders is still only used once per Interact.
            IInteractable interactable = hit.GetComponentInParent<IInteractable>();
            if (!allowExitInteraction && interactable is QaExitZone)
                continue;
            if (interactable != null && used.Add(interactable))
                interactable.Interact(this);

            CollectLoot(hit);
        }
    }

    internal void ReportPuzzleSolved() => PuzzlesSolved++;

    internal void ReportArenaCleared() => ArenasCleared++;

    public bool TryCollectLootInReach(Collider hit)
    {
        return hit != null && (hit.ClosestPoint(transform.position) - transform.position).sqrMagnitude <=
            interactRange * interactRange && CollectLoot(hit);
    }

    private bool CollectLoot(Collider hit)
    {
        QaLootPickup loot = hit.GetComponentInParent<QaLootPickup>();
        if (loot == null || !loot.TryCollect()) return false;
        powerupCount++;
        metrics.PowerupsUsed++;
        UseItem(loot.Item);
        ItemCollected?.Invoke(loot);
        return true;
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
            EpisodeEnded?.Invoke();
        }
    }

    // Called by QaExitZone when the player reaches the level's designated exit.
    public void ReportExitReached()
    {
        if (!episodeActive)
            return;

        metrics.Completed = true;
        episodeActive = false;
        EpisodeEnded?.Invoke();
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
}
