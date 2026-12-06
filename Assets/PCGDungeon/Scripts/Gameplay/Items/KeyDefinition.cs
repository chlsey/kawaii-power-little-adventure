using UnityEngine;

// Opens the locked exit room. Assign one to Settings' exitKey to give it a model;
// without one the generator spawns a gold placeholder.
[CreateAssetMenu(fileName = "Key", menuName = "PCG Dungeon/Items/Key")]
public sealed class KeyDefinition : ItemDefinition
{
}
