using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Added to every C4 debris chunk. It starts dissolving THE MOMENT it spawns
// and crumbles away over its whole flight, paced by the C4's dissolve curve —
// so rubble never just pops out of existence. Each chunk keeps its own
// texture/color through per-material dissolve copies.
public class DebrisDissolve : MonoBehaviour
{
    private Renderer[] renderers;
    private readonly List<Material> dissolveMaterials = new List<Material>();
    private float lifetime;
    private float elapsed;
    private AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
    private Color leafColor = new Color(0.3f, 0.6f, 0.2f);
    private bool started;

    public void Initialize(float totalLifetime, AnimationCurve dissolveCurve, Color foliageColor)
    {
        lifetime = totalLifetime;
        if (dissolveCurve != null)
            curve = dissolveCurve;
        leafColor = foliageColor;
    }

    private void Awake()
    {
        renderers = GetComponentsInChildren<Renderer>(true);
    }

    private void Update()
    {
        elapsed += Time.deltaTime;

        if (!started)
        {
            started = true;
            StartDissolve();
        }

        if (dissolveMaterials.Count > 0)
        {
            float progress = Mathf.Clamp01(curve.Evaluate(elapsed / lifetime));
            for (int i = 0; i < dissolveMaterials.Count; i++)
                DissolveFx.SetProgress(dissolveMaterials[i], progress);
        }

        if (elapsed >= lifetime)
            Destroy(gameObject);
    }

    private void StartDissolve()
    {
        if (!DissolveFx.IsAvailable)
            return; // no dissolve shader: still destroyed on schedule

        // One dissolve copy per unique source material, assigned per slot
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
                    bool isFoliage = DissolveFx.IsFoliageMaterial(source);
                    dissolve = DissolveFx.CreateMaterial(source, edgeScale: 0.7f,
                        solidColor: isFoliage ? (Color?)leafColor : null);
                    cache[source] = dissolve;
                    dissolveMaterials.Add(dissolve);
                }
                swapped[j] = dissolve;
            }

            renderer.sharedMaterials = swapped;
        }
    }

    private void OnDestroy()
    {
        for (int i = 0; i < dissolveMaterials.Count; i++)
        {
            if (dissolveMaterials[i] != null)
                Destroy(dissolveMaterials[i]);
        }
    }
}
