using UnityEngine;

// Minimal marker component for a generated powerup/loot object.
// QaPlayerController collects it via Interact rather than on contact.
// With no item assigned it is a plain QA powerup that only counts toward powerupCount.
public sealed class QaLootPickup : MonoBehaviour
{
    [SerializeField] private ItemDefinition item;

    private bool collected;

    public ItemDefinition Item { get => item; set => item = value; }

    // Creates a pickup for item standing on floor: the item's own pickup prefab, else
    // fallbackPrefab, else a placeholder cube in the item's colour. Null item makes a plain QA powerup.
    public static QaLootPickup Spawn(ItemDefinition item, GameObject fallbackPrefab, Vector3 floor, Transform parent)
    {
        GameObject prefab = item != null && item.PickupPrefab != null ? item.PickupPrefab : fallbackPrefab;

        GameObject pickupObject;
        if (prefab != null)
        {
            // Like other generated objects, the prefab's own Y is its height above the floor.
            pickupObject = Instantiate(prefab, floor + Vector3.up * prefab.transform.position.y, Quaternion.identity, parent);
        }
        else
        {
            pickupObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pickupObject.transform.SetParent(parent);
            // Sized/positioned to straddle QaPlayerController's ray sensor height (0.6);
            // the previous 0.4-scale cube at y=0.3 topped out at y=0.5, just under the
            // rays, so it was invisible to Sense() no matter how close the player got.
            pickupObject.transform.localScale = Vector3.one * 0.6f;
            pickupObject.transform.position = floor + Vector3.up * 0.5f;
            pickupObject.GetComponent<Renderer>().material.color = item != null ? item.PickupColor : Color.green;
        }

        pickupObject.name = item != null ? item.DisplayName : "QaPowerup (Placeholder)";
        QaLootPickup pickup = pickupObject.GetComponent<QaLootPickup>();
        if (pickup == null)
            pickup = pickupObject.AddComponent<QaLootPickup>();
        pickup.Item = item;
        return pickup;
    }

    // Returns true the first time it is collected; false on any further call.
    public bool TryCollect()
    {
        if (collected)
            return false;

        collected = true;
        Destroy(gameObject);
        return true;
    }
}
