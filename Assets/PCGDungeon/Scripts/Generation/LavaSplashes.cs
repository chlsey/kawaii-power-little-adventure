using System;
using System.Collections;
using UnityEngine;

// Caves hazard: each time the player steps onto a land tile next to lava there is a set chance that lava
// splashes onto that tile. A glowing disc marks the spot for WarningSeconds, then the splash lands and hurts
// the player if they are still on it (shields and armour apply, as for enemy hits). Seeded per level.
public sealed class LavaSplashes : MonoBehaviour
{
    public const float WarningSeconds = 0.6f;
    private const float HitRadius = 0.75f;

    // Raised when a splash starts, with its damage: the round trackers count it as threatened damage.
    public static event Action<float> SplashStarted;

    private CaveLayout plan;
    private float chance, damage;
    private System.Random random;
    private Material material;
    private Generator generator;
    private QaPlayerController player;
    private Vector2Int lastTile = new Vector2Int(int.MinValue, int.MinValue);

    public int Splashes { get; private set; }
    public int Hits { get; private set; }
    public float DamageDealt { get; private set; }

    public void Initialize(CaveLayout layout, float splashChance, float splashDamage, int seed, Material lava)
    {
        plan = layout;
        chance = Mathf.Clamp(splashChance, 0f, 0.5f);
        damage = Mathf.Clamp(splashDamage, 0.5f, 3f);
        random = new System.Random(unchecked(seed * 31 + 17));
        material = lava;
        generator = GetComponentInParent<Generator>();
    }

    private void Update()
    {
        if (plan == null || chance <= 0f) return;
        if (player == null)
        {
            if (generator == null || generator.Player == null) return;
            player = generator.Player.GetComponent<QaPlayerController>();
            if (player == null) return;
        }
        if (!player.gameObject.activeInHierarchy || player.IsDead) return;
        Vector3 position = player.transform.position;
        var tile = new Vector2Int(Mathf.RoundToInt(position.x), Mathf.RoundToInt(position.z));
        if (tile == lastTile) return;
        lastTile = tile;
        if (!plan.Walkable(tile.x, tile.y) || !NextToLava(tile)) return;
        if (random.NextDouble() >= chance) return;
        StartCoroutine(Splash(tile));
    }

    private bool NextToLava(Vector2Int tile)
    {
        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
        {
            int x = tile.x + dx, y = tile.y + dy;
            if (x >= 0 && y >= 0 && x < plan.Width && y < plan.Height && plan.Lava[x, y] && !plan.Bridge[x, y]) return true;
        }
        return false;
    }

    private IEnumerator Splash(Vector2Int tile)
    {
        Splashes++;
        SplashStarted?.Invoke(damage);
        GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        marker.name = "Lava Splash";
        Destroy(marker.GetComponent<Collider>());
        marker.transform.SetParent(transform, false);
        marker.transform.position = new Vector3(tile.x, 0.08f, tile.y);
        if (material != null) marker.GetComponent<Renderer>().sharedMaterial = material;
        for (float t = 0f; t < WarningSeconds; t += Time.deltaTime)
        {
            float size = Mathf.Lerp(0.2f, 0.95f, t / WarningSeconds);
            marker.transform.localScale = new Vector3(size, 0.02f, size);
            yield return null;
        }
        if (player != null && player.gameObject.activeInHierarchy && !player.IsDead)
        {
            Vector3 offset = player.transform.position - marker.transform.position;
            offset.y = 0f;
            if (offset.magnitude <= HitRadius)
            {
                float before = player.Health;
                player.ReportDamage(damage);
                Hits++;
                DamageDealt += before - player.Health;
            }
        }
        // The splash itself: a short burst upwards.
        for (float t = 0f; t < 0.25f; t += Time.deltaTime)
        {
            marker.transform.localScale = new Vector3(1f - t * 2f, 0.02f + t * 2f, 1f - t * 2f);
            yield return null;
        }
        Destroy(marker);
    }
}
