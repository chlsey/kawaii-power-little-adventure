using UnityEngine;

// Small reusable mesh/material variations; colliders stay aligned to the walkability grid.
public sealed class CaveVisuals : MonoBehaviour
{
    private readonly Mesh[] rocks = new Mesh[8];
    private Material floor, rock, lava, wood;
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    public void Initialize(Data settings, Mesh cathedralWallMesh)
    {
        floor = Copy(settings.caveFloorMaterial, new Color(0.29f, 0.24f, 0.18f));
        rock = Copy(settings.caveRockMaterial, new Color(0.24f, 0.23f, 0.25f));
        lava = Copy(settings.caveLavaMaterial, new Color(1f, 0.18f, 0.015f));
        wood = Copy(settings.caveWoodMaterial, new Color(0.36f, 0.19f, 0.07f));
        lava.EnableKeyword("_EMISSION");
        for (int i = 0; i < rocks.Length; i++)
        {
            rocks[i] = Instantiate(cathedralWallMesh);
            rocks[i].name = "Rough cave rock " + i;
            Vector3[] vertices = rocks[i].vertices;
            for (int j = 0; j < vertices.Length; j++)
            {
                Vector3 p = vertices[j];
                float noise = Mathf.Sin(p.x * 31f + p.y * 17f + p.z * 23f + i * 7f);
                float taper = p.y > 0f ? 0.82f : 1.08f;
                vertices[j] = new Vector3(p.x * taper + noise * 0.08f, p.y * (1.35f + noise * 0.25f), p.z * taper + noise * 0.07f);
            }
            rocks[i].vertices = vertices;
            rocks[i].RecalculateNormals();
            rocks[i].RecalculateBounds();
        }
    }

    private static Material Copy(Material source, Color fallback)
    {
        return source != null ? new Material(source) : new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = fallback };
    }

    public void Floor(GameObject tile, int x, int y)
    {
        Renderer renderer = tile.GetComponentInChildren<Renderer>();
        renderer.sharedMaterial = floor;
        Tint(renderer, floor.color * (0.85f + Hash(x, y) * 0.25f));
    }

    public void Rock(GameObject tile, int x, int y)
    {
        tile.GetComponentInChildren<MeshFilter>().sharedMesh = rocks[(x * 17 + y * 31) % rocks.Length];
        Renderer renderer = tile.GetComponentInChildren<Renderer>();
        renderer.sharedMaterial = rock;
        Tint(renderer, rock.color * (0.8f + Hash(y, x) * 0.4f));
        BoxCollider collider = tile.GetComponent<BoxCollider>();
        if (collider != null) { collider.size = new Vector3(1f, 1.5f, 1f); collider.center = Vector3.zero; }
    }

    public void LavaTile(Vector3 position, bool bridge)
    {
        GameObject tile = GameObject.CreatePrimitive(PrimitiveType.Cube);
        tile.name = "Lava (blocked)";
        tile.tag = "Wall"; // Existing QA rays report impassable lava as an obstacle.
        tile.transform.SetParent(transform, false);
        tile.transform.position = position;
        tile.GetComponent<Renderer>().sharedMaterial = lava;
        // Flatten just the mesh; the invisible collision volume remains tall enough to block walking.
        MeshFilter filter = tile.GetComponent<MeshFilter>();
        if (lavaMesh == null)
        {
            lavaMesh = Instantiate(filter.sharedMesh);
            Vector3[] vertices = lavaMesh.vertices;
            for (int i = 0; i < vertices.Length; i++) vertices[i].y *= 0.04f;
            lavaMesh.vertices = vertices;
            lavaMesh.RecalculateBounds();
        }
        filter.sharedMesh = lavaMesh;
        BoxCollider collider = tile.GetComponent<BoxCollider>();
        collider.size = new Vector3(1f, 1.3f, 1f);
        collider.center = Vector3.up * 0.6f;
        collider.enabled = !bridge;
        if (!bridge)
            tile.AddComponent<ModelSensorTarget>().HitId = QaObjectType.Wall;
    }

    private Mesh lavaMesh;

    public void BridgeTile(Vector3 position, bool riverAlongX)
    {
        for (int i = 0; i < 4; i++)
        {
            GameObject plank = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plank.name = "Wooden bridge plank";
            plank.transform.SetParent(transform, false);
            Vector3 offset = riverAlongX ? new Vector3(0f, 0f, (i - 1.5f) * 0.25f) : new Vector3((i - 1.5f) * 0.25f, 0f, 0f);
            plank.transform.position = position + offset;
            plank.transform.localScale = riverAlongX ? new Vector3(0.98f, 0.06f, 0.22f) : new Vector3(0.22f, 0.06f, 0.98f);
            plank.GetComponent<Renderer>().sharedMaterial = wood;
            // The reused floor tile beneath the bridge provides its collision surface.
            plank.GetComponent<Collider>().enabled = false;
            Destroy(plank.GetComponent<Collider>());
        }
    }

    public void PoolLight(Vector3 position)
    {
        var obj = new GameObject("Lava glow");
        obj.transform.SetParent(transform, false);
        obj.transform.position = position;
        Light light = obj.AddComponent<Light>();
        light.color = new Color(1f, 0.3f, 0.05f);
        light.range = 9f;
        light.intensity = 2.2f;
    }

    private static float Hash(int x, int y) => Mathf.Abs(Mathf.Sin(x * 12.9898f + y * 78.233f));

    private static void Tint(Renderer renderer, Color color)
    {
        var block = new MaterialPropertyBlock();
        block.SetColor(BaseColor, color);
        block.SetColor(ColorId, color);
        renderer.SetPropertyBlock(block);
    }

    private void Update()
    {
        if (lava != null) lava.SetColor("_EmissionColor", new Color(1f, 0.12f, 0.005f) * (1.8f + Mathf.Sin(Time.time * 1.8f) * 0.25f));
    }

    private void OnDestroy()
    {
        foreach (Mesh mesh in rocks) Release(mesh);
        Release(lavaMesh);
        Release(floor); Release(rock); Release(lava); Release(wood);
    }

    private static void Release(Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying) Destroy(obj); else DestroyImmediate(obj);
    }
}
