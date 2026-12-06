using UnityEngine;

// The see-through yellow bubble shown around the player while they block.
// QaPlayerController adds it to itself, so it needs no setup. Assign a material
// to replace the built-in transparent yellow one.
[RequireComponent(typeof(QaPlayerController))]
public sealed class PlayerShieldBubble : MonoBehaviour
{
    [SerializeField] private Material material;
    [SerializeField] private Color color = new Color(1f, 0.85f, 0.2f, 0.25f);
    // World-space diameter, before the pulse.
    [SerializeField] private float diameter = 2f;
    [SerializeField] private float pulseAmount = 0.04f;
    [SerializeField] private float pulseSpeed = 6f;

    private QaPlayerController player;
    private Transform bubble;

    private void Awake()
    {
        player = GetComponent<QaPlayerController>();
        bubble = CreateBubble().transform;
        bubble.gameObject.SetActive(false);
    }

    private void LateUpdate()
    {
        bool show = player.IsBlocking && !player.IsDead;
        if (bubble.gameObject.activeSelf != show)
            bubble.gameObject.SetActive(show);
        if (!show)
            return;

        // Undo the player's own scale (the placeholder capsule is squashed) so the bubble stays round.
        float size = diameter * (1f + pulseAmount * Mathf.Sin(Time.time * pulseSpeed));
        Vector3 parentScale = transform.lossyScale;
        bubble.localScale = new Vector3(size / parentScale.x, size / parentScale.y, size / parentScale.z);
    }

    private GameObject CreateBubble()
    {
        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "Shield Bubble";
        // Visual only: enemies, rays and pickups must not hit it.
        Destroy(sphere.GetComponent<Collider>());
        sphere.transform.SetParent(transform, false);

        CharacterController controller = GetComponent<CharacterController>();
        sphere.transform.localPosition = controller != null ? controller.center : Vector3.up;

        Renderer sphereRenderer = sphere.GetComponent<Renderer>();
        sphereRenderer.sharedMaterial = material != null ? material : CreateTransparentMaterial(color);
        sphereRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        sphereRenderer.receiveShadows = false;
        return sphere;
    }

    // URP's unlit shader switched to alpha-blended transparency, as its material inspector would set it.
    private static Material CreateTransparentMaterial(Color color)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");

        Material transparent = new Material(shader) { name = "Shield Bubble (Runtime)" };
        transparent.SetFloat("_Surface", 1f);
        transparent.SetFloat("_Blend", 0f);
        transparent.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        transparent.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        transparent.SetFloat("_ZWrite", 0f);
        transparent.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        transparent.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        transparent.SetColor("_BaseColor", color);
        transparent.color = color;
        return transparent;
    }
}
