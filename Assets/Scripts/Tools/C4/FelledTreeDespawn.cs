using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Attached to trees felled by the C4. The moment the blast hits, every
// material (bark, leaves, ...) is swapped for a dissolve-material copy
// carrying that material's texture/color, and the whole tree dissolves out
// WHILE it crashes down — no stump, no trunk left behind. dissolveCurve
// (passed from the C4) shapes how fast the dissolve progresses.
public class FelledTreeDespawn : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float dissolveDuration = 5f;

    private Renderer[] renderers;
    private readonly List<Material> dissolveMaterials = new List<Material>();
    private AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
    private Color leafColor = new Color(0.3f, 0.6f, 0.2f);
    private bool started;

    private void Awake()
    {
        renderers = GetComponentsInChildren<Renderer>(true);
    }

    public void Begin(AnimationCurve dissolveCurve, Color foliageColor)
    {
        if (started || !isActiveAndEnabled)
            return;

        started = true;
        if (dissolveCurve != null)
            curve = dissolveCurve;
        leafColor = foliageColor;

        StartCoroutine(DissolveAndRemove());
    }

    private IEnumerator DissolveAndRemove()
    {
        if (!DissolveFx.IsAvailable)
        {
            Destroy(gameObject, dissolveDuration);
            yield break;
        }

        // Swap every material slot for a dissolve copy of that exact material.
        // One dissolve instance per unique source material, so the trunk's
        // bark and the leaves' foliage each keep their own texture and color
        var cache = new Dictionary<Material, Material>();
        dissolveMaterials.Clear();

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null)
                continue;

            Material[] sources = renderer.sharedMaterials;
            if (sources == null || sources.Length == 0)
                continue;

            Material[] swapped = new Material[sources.Length];
            for (int j = 0; j < sources.Length; j++)
            {
                Material source = sources[j];
                if (source == null)
                    continue;

                if (!cache.TryGetValue(source, out Material dissolve))
                {
                    // Foliage dissolves as flat inspector-green — leaf
                    // shadergraph colors never survive the swap anyway.
                    // edge glow stays subtle so it doesn't read as red
                    bool isFoliage = DissolveFx.IsFoliageMaterial(source);
                    dissolve = DissolveFx.CreateMaterial(source, edgeScale: 0.3f,
                        solidColor: isFoliage ? (Color?)leafColor : null);
                    cache[source] = dissolve;
                    dissolveMaterials.Add(dissolve);
                }
                swapped[j] = dissolve;
            }

            renderer.sharedMaterials = swapped;
        }

        // Dissolve runs while the tree is still falling — colliders and the
        // rigidbody stay live the whole time
        float elapsed = 0f;

        while (elapsed < dissolveDuration)
        {
            float progress = Mathf.Clamp01(curve.Evaluate(elapsed / dissolveDuration));
            for (int i = 0; i < dissolveMaterials.Count; i++)
                DissolveFx.SetProgress(dissolveMaterials[i], progress);

            elapsed += Time.deltaTime;
            yield return null;
        }

        for (int i = 0; i < dissolveMaterials.Count; i++)
        {
            if (dissolveMaterials[i] != null)
                Destroy(dissolveMaterials[i]);
        }

        Destroy(gameObject);
    }
}
