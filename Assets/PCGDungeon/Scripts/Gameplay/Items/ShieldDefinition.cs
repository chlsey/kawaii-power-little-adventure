using UnityEngine;

[CreateAssetMenu(fileName = "Shield", menuName = "PCG Dungeon/Items/Shield")]
public sealed class ShieldDefinition : ItemDefinition
{
    // Fraction of incoming damage removed while equipped.
    [SerializeField, Range(0f, 1f)] private float damageReduction = 0.3f;
    // Damage the raised shield (Q) can stop before it breaks: 10 enemy hits at 1 damage each.
    [SerializeField, Min(1f)] private float blockCapacity = 10f;

    public float DamageReduction { get => damageReduction; }
    public float BlockCapacity { get => blockCapacity; }
}
