using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// A chest that opens with Interact and throws its contents out in front of it as
// pickups. The chest art is two separate meshes, closed and open, so opening
// squashes the chest, swaps the closed model for the open one at the bottom of
// the squash, and springs it back up. Items land along the chest's forward (blue) axis.
[RequireComponent(typeof(BoxCollider))]
public sealed class TreasureChest : MonoBehaviour, IInteractable
{
    [SerializeField] private GameObject closedModel;
    [SerializeField] private GameObject openModel;

    [Header("Contents")]
    // Spawned left to right in front of the chest. Empty entries are skipped.
    [SerializeField] private List<ItemDefinition> contents = new List<ItemDefinition>();
    // For items with no pickup prefab of their own. The generator fills it from the settings when empty.
    [SerializeField] private GameObject fallbackPickup;
    [SerializeField] private float dropDistance = 1f;
    [SerializeField] private float dropSpacing = 0.8f;

    [Header("Animation")]
    [SerializeField] private float openSeconds = 0.35f;
    [SerializeField] private float launchSeconds = 0.45f;
    [SerializeField] private float launchHeight = 1f;

    private Vector3 baseScale;

    public bool IsOpen { get; private set; }
    public GameObject FallbackPickup { get => fallbackPickup; set => fallbackPickup = value; }
    // How many pickups opening the chest spills, for loot-collection rates.
    public int ItemCount => contents.FindAll(item => item != null).Count;

    private void Awake()
    {
        baseScale = transform.localScale;
        ShowModel(false);
    }

    public bool Interact(QaPlayerController player)
    {
        if (IsOpen)
            return false;

        IsOpen = true;
        StartCoroutine(OpenAndSpill());
        return true;
    }

    private IEnumerator OpenAndSpill()
    {
        const float SquashPart = 0.4f;
        bool swapped = false;

        for (float t = 0f; t < 1f; t += Time.deltaTime / Mathf.Max(openSeconds, 0.01f))
        {
            float squash;
            if (t < SquashPart)
            {
                squash = t / SquashPart;
            }
            else
            {
                if (!swapped)
                {
                    ShowModel(true);
                    swapped = true;
                }

                // Eases out of the squash and overshoots a little before settling.
                float u = (t - SquashPart) / (1f - SquashPart);
                squash = (1f - u) - 0.75f * Mathf.Sin(u * Mathf.PI);
            }

            transform.localScale = Vector3.Scale(baseScale, new Vector3(1f + 0.1f * squash, 1f - 0.2f * squash, 1f + 0.1f * squash));
            yield return null;
        }

        transform.localScale = baseScale;
        ShowModel(true);
        Spill();
    }

    private void Spill()
    {
        List<ItemDefinition> items = contents.FindAll(item => item != null);
        for (int i = 0; i < items.Count; i++)
        {
            float across = (i - (items.Count - 1) / 2f) * dropSpacing;
            Vector3 floor = transform.position + transform.forward * dropDistance + transform.right * across;
            QaLootPickup pickup = QaLootPickup.Spawn(items[i], fallbackPickup, floor, transform.parent);
            StartCoroutine(Launch(pickup.transform));
        }
    }

    // Arcs a pickup from the chest's mouth to where it was spawned.
    private IEnumerator Launch(Transform pickup)
    {
        Vector3 end = pickup.position;
        Vector3 start = transform.position + Vector3.up * 0.5f;

        for (float t = 0f; t < 1f; t += Time.deltaTime / Mathf.Max(launchSeconds, 0.01f))
        {
            // The player can grab it mid-air, which destroys it.
            if (pickup == null)
                yield break;

            pickup.position = Vector3.Lerp(start, end, t) + Vector3.up * (launchHeight * 4f * t * (1f - t));
            yield return null;
        }

        if (pickup != null)
            pickup.position = end;
    }

    private void ShowModel(bool open)
    {
        if (closedModel != null)
            closedModel.SetActive(!open);
        if (openModel != null)
            openModel.SetActive(open);
    }
}
