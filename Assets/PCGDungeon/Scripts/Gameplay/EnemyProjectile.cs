using UnityEngine;

// Slow, non-homing shot. Sweep collision prevents tunnelling and lets walls stop it.
public sealed class EnemyProjectile : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float speed = 4f;
    [SerializeField, Min(0.1f)] private float lifetime = 3f;
    [SerializeField, Min(0.01f)] private float radius = 0.15f;
    private Vector3 direction;
    private float damage;
    private float coverDamage;
    private float remaining;
    public bool IsSpent { get; private set; }
    public void Cancel() { IsSpent = true; Destroy(gameObject); }

    public void Launch(Vector3 heading, float attackDamage, float damageToCover = 1f)
    {
        direction = heading.normalized;
        damage = attackDamage;
        coverDamage = damageToCover;
        remaining = lifetime;
        IsSpent = false;
    }

    private void FixedUpdate()
    {
        if (IsSpent) return;
        remaining -= Time.fixedDeltaTime;
        if (remaining <= 0f) { IsSpent = true; Destroy(gameObject); return; }
        float distance = speed * Time.fixedDeltaTime;
        if (Physics.SphereCast(transform.position, radius, direction, out RaycastHit hit, distance, ~0, QueryTriggerInteraction.Ignore))
        {
            IsSpent = true;
            BreakableCover cover = hit.collider.GetComponentInParent<BreakableCover>();
            if (cover != null) cover.TakeDamage(coverDamage);
            QaPlayerController player = hit.collider.GetComponentInParent<QaPlayerController>();
            if (player != null) player.ReportDamage(damage);
            Destroy(gameObject);
            return;
        }
        transform.position += direction * distance;
    }
}
