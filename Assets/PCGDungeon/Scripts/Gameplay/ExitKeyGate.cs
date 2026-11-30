using UnityEngine;

// Keeps the level exit shut, glowing red, until the player holds RequiredKeys exit
// keys. For levels with no doors to lock (the catacombs): while locked, a solid
// barrier a little larger than the exit's trigger stops the player reaching it, and
// QaExitZone ignores the player anyway. Added by Generator to the exit zone.
[RequireComponent(typeof(QaExitZone))]
public sealed class ExitKeyGate : MonoBehaviour
{
    private static readonly Color LockedColor = new Color(0.9f, 0.1f, 0.08f);
    // The barrier is this much wider than the trigger, so the player never touches the
    // trigger while locked and walks into it fresh once it opens.
    private const float BarrierMargin = 0.4f;

    private QaPlayerController player;
    private Renderer[] renderers;
    private Color[] colors;
    private Color[] emissions;
    private Light[] lights;
    private Color[] lightColors;
    private GameObject barrier;
    private bool applied;

    public int RequiredKeys { get; set; } = 1;
    public bool IsLocked { get; private set; } = true;
    public int KeysHeld { get => player != null ? player.Equipment.ExitKeys : 0; }

    private void Start()
    {
        renderers = GetComponentsInChildren<Renderer>();
        colors = new Color[renderers.Length];
        emissions = new Color[renderers.Length];
        for (int i = 0; i < renderers.Length; i++)
        {
            Material material = renderers[i].material;
            colors[i] = material.HasProperty("_BaseColor") || material.HasProperty("_Color") ? material.color : Color.white;
            emissions[i] = material.HasProperty("_EmissionColor") ? material.GetColor("_EmissionColor") : Color.black;
        }

        lights = GetComponentsInChildren<Light>();
        lightColors = new Color[lights.Length];
        for (int i = 0; i < lights.Length; i++)
            lightColors[i] = lights[i].color;

        Apply(true);
    }

    private void Update()
    {
        if (player == null)
            player = FindFirstObjectByType<QaPlayerController>();

        // Locks again if an episode restart takes the keys away.
        bool locked = KeysHeld < RequiredKeys;
        if (locked != IsLocked || !applied)
            Apply(locked);
    }

    private void Apply(bool locked)
    {
        IsLocked = locked;
        applied = true;

        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null || (barrier != null && renderers[i].transform.IsChildOf(barrier.transform)))
                continue;

            Material material = renderers[i].material;
            material.color = locked ? LockedColor : colors[i];
            if (material.HasProperty("_EmissionColor"))
                material.SetColor("_EmissionColor", locked ? LockedColor * 2f : emissions[i]);
        }

        for (int i = 0; i < lights.Length; i++)
        {
            if (lights[i] != null)
                lights[i].color = locked ? LockedColor : lightColors[i];
        }

        if (locked && barrier == null)
            barrier = CreateBarrier();
        else if (!locked && barrier != null)
        {
            Destroy(barrier);
            barrier = null;
        }
    }

    // A solid box around the exit's trigger. Tagged Exit so the ray sensors still
    // report the exit while it is shut.
    private GameObject CreateBarrier()
    {
        // Collider.bounds can still be empty just after the collider was added; fall back
        // to the size Generator gives an exit without a collider of its own.
        Bounds trigger = GetComponent<Collider>().bounds;
        if (trigger.size == Vector3.zero)
            trigger = new Bounds(transform.position + Vector3.up * 1.5f, new Vector3(2f, 3f, 2f));
        GameObject wall = new GameObject("Exit Barrier (Locked)");
        wall.tag = "Exit";
        wall.transform.SetParent(transform, false);
        wall.transform.position = trigger.center;
        wall.transform.rotation = Quaternion.identity;

        BoxCollider box = wall.AddComponent<BoxCollider>();
        Vector3 scale = wall.transform.lossyScale;
        Vector3 size = trigger.size + new Vector3(BarrierMargin, 0f, BarrierMargin) * 2f;
        box.size = new Vector3(size.x / Mathf.Max(scale.x, 0.0001f), size.y / Mathf.Max(scale.y, 0.0001f), size.z / Mathf.Max(scale.z, 0.0001f));
        return wall;
    }
}
