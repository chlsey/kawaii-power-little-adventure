using System.Collections;
using UnityEngine;

// Solid, temporary shelter. One root collider serves movement, shots and QA rays.
[RequireComponent(typeof(BoxCollider))]
public sealed class BreakableCover : MonoBehaviour
{
    [SerializeField, Min(1f)] private float health = 6f;
    public float Health => health;
    public bool IsBroken { get; private set; }
    private Coroutine flash;

    public float DistanceFrom(Vector3 point)
    {
        if (IsBroken) return float.PositiveInfinity;
        Collider collider = GetComponent<Collider>();
        point.y = collider.bounds.center.y;
        return Vector3.Distance(point, collider.ClosestPoint(point));
    }

    public bool TakeDamage(float amount)
    {
        if (IsBroken || amount <= 0f) return false;
        health = Mathf.Max(0, health - amount);
        if (flash != null) StopCoroutine(flash);
        if (health > 0f) { flash = StartCoroutine(Flash()); return false; }
        IsBroken = true;
        foreach (Collider collider in GetComponentsInChildren<Collider>()) collider.enabled = false;
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        Material wood = renderers.Length > 0 ? renderers[0].sharedMaterial : null;
        foreach (Renderer renderer in renderers) renderer.enabled = false;
        Physics.SyncTransforms();
        StartCoroutine(Splinters(wood));
        return true;
    }

    private IEnumerator Flash()
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        var block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", Color.white);
        block.SetColor("_Color", Color.white);
        foreach (Renderer renderer in renderers) renderer.SetPropertyBlock(block);
        yield return new WaitForSeconds(0.08f);
        foreach (Renderer renderer in renderers) if (renderer != null) renderer.SetPropertyBlock(null);
        flash = null;
    }

    private IEnumerator Splinters(Material material)
    {
        var fragments = new Transform[10];
        var velocity = new Vector3[10];
        for (int i = 0; i < fragments.Length; i++)
        {
            GameObject piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
            piece.name = "Cover splinter";
            piece.GetComponent<Collider>().enabled = false;
            Destroy(piece.GetComponent<Collider>());
            piece.transform.SetParent(transform, true);
            piece.transform.position = transform.position + Vector3.up * 0.65f;
            piece.GetComponent<Renderer>().sharedMaterial = material;
            fragments[i] = piece.transform;
            float angle = i * Mathf.PI * 2f / fragments.Length;
            velocity[i] = new Vector3(Mathf.Cos(angle) * 1.8f, 2f + i % 3 * 0.3f, Mathf.Sin(angle) * 1.8f);
        }
        float elapsed = 0f;
        while (elapsed < 0.8f)
        {
            float dt = Time.deltaTime;
            elapsed += dt;
            for (int i = 0; i < fragments.Length; i++)
            {
                velocity[i] += Vector3.down * (6f * dt);
                fragments[i].position += velocity[i] * dt;
                fragments[i].Rotate(new Vector3(140, 70, 120) * dt);
                fragments[i].localScale = new Vector3(0.1f, 0.28f, 0.08f) * Mathf.Clamp01((0.8f - elapsed) / 0.3f);
            }
            yield return null;
        }
        Destroy(gameObject);
    }
}
