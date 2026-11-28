using UnityEngine;

// Keeps a door into the exit room locked until the player uses it while holding
// the exit key. Unlocking one opens every exit door, since the key opens the room.
// Added by Generator to each door on the exit room's outer entrances.
[RequireComponent(typeof(DungeonDoor))]
public sealed class ExitLock : MonoBehaviour, IInteractable
{
    private DungeonDoor door;

    public bool IsLocked { get => door.IsLocked; }

    private void Awake()
    {
        door = GetComponent<DungeonDoor>();
        door.Lock();
    }

    public bool Interact(QaPlayerController player)
    {
        if (!IsLocked || !player.Equipment.HasExitKey)
            return false;

        foreach (ExitLock exitLock in FindObjectsByType<ExitLock>(FindObjectsSortMode.None))
            exitLock.door.Unlock();

        return true;
    }
}
