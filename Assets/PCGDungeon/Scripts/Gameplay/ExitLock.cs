using UnityEngine;

// Keeps a door into the exit room locked until the player uses it while holding
// RequiredKeys exit keys. Unlocking one opens every exit door, since the keys open
// the room. Added by Generator to each door on the exit room's outer entrances.
[RequireComponent(typeof(DungeonDoor))]
public sealed class ExitLock : MonoBehaviour, IInteractable
{
    private DungeonDoor door;

    public bool IsLocked { get => door.IsLocked; }
    // One per key room the generator placed (the cathedral's ExitKeyCount).
    public int RequiredKeys { get; set; } = 1;

    private void Awake()
    {
        door = GetComponent<DungeonDoor>();
        door.Lock();
    }

    public bool Interact(QaPlayerController player)
    {
        if (!IsLocked || player.Equipment.ExitKeys < Mathf.Max(1, RequiredKeys))
            return false;

        foreach (ExitLock exitLock in FindObjectsByType<ExitLock>(FindObjectsSortMode.None))
            exitLock.door.Unlock();

        return true;
    }
}
