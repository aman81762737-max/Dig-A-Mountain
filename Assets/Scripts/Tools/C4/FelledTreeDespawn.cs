using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Attached to trees felled by the C4. Each material is swapped for a dissolve
// copy that colours itself the same way the original does (palette mask or
// plain albedo), so the tree keeps its on-screen colours while it crashes
// down and dissolves. No stump or trunk is left behind.
public class FelledTreeDespawn : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float dissolveDuration = 5f;

    private static readonly int DissolveId = Shader.PropertyToID("_Dissolve");
    private static readonly int EdgeColorId = Shader.PropertyToID("_EdgeColor");
    private static readonly int EdgeWidthId = Shader.PropertyToID("_EdgeWidth");
    private static readonly int BurnAlphaFadeId = Shader.PropertyToID("_AlphaFade");
    private static readonly int BurnHeatId = Shader.PropertyToID("_Heat");
    private static Shader dissolveShader;

    private readonly List<Material> dissolveMaterials = new List<Material>();
    private readonly List<Material> burnOverlayMats = new List<Material>();
    private AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
    private bool started;
    private bool electricBlueMode;

    // foliageColor is no longer used; it stays so C4Detonator needs no change
    public void Begin(AnimationCurve dissolveCurve, Color foliageColor)
    {
        Begin(dissolveCurve, foliageColor, false);
    }

    public void Begin(AnimationCurve dissolveCurve, Color foliageColor, bool electricBlue)
    {
        if (started || !isActiveAndEnabled)
            return;

        started = true;
        electricBlueMode = electricBlue;
        if (dissolveCurve != null)
            curve = dissolveCurve;

        // The saw must not cut a tree that is already disappearing
        if (TryGetComponent(out TreeSawFelling saw))
            saw.enabled = false;

        // Safety net: ensure player never gets stuck on ANY dissolving tree and it never rolls like a ball
        if (GetComponent<FallenTreeStabilizer>() == null && GetComponent<Rigidbody>() != null)
            FallenTreeStabilizer.Attach(gameObject, transform.forward, 1.85f, hinged: false);
        else
            FallenTreeStabilizer.IgnorePlayerCollisions(gameObject);

        StartCoroutine(DissolveAndRemove());
    }

    private IEnumerator DissolveAndRemove()
    {
        if (dissolveShader == null)
            dissolveShader = Resources.Load<Shader>("TreeDissolve");

        if (dissolveShader != null)
            SwapMaterials();
        else
            Debug.LogWarning("FelledTreeDespawn: put TreeDissolve.shader in a Resources folder.", this);

        for (float elapsed = 0f; elapsed < dissolveDuration; elapsed += Time.deltaTime)
        {
            float t = elapsed / dissolveDuration;
            float progress = Mathf.Clamp01(curve.Evaluate(t));
            foreach (Material material in dissolveMaterials)
                material.SetFloat(DissolveId, progress);

            // Fade any attached burn marks right along with the dissolving tree!
            float burnFade = Mathf.Clamp01(1f - progress * 1.25f);
            for (int i = 0; i < burnOverlayMats.Count; i++)
            {
                Material bm = burnOverlayMats[i];
                if (bm == null) continue;
                if (bm.HasProperty(BurnAlphaFadeId)) bm.SetFloat(BurnAlphaFadeId, burnFade);
                if (bm.HasProperty(BurnHeatId)) bm.SetFloat(BurnHeatId, burnFade);
            }
            yield return null;
        }

        Destroy(gameObject);
    }

    private void SwapMaterials()
    {
        // One copy per source material, so bark and leaves keep their own look
        var copies = new Dictionary<Material, Material>();

        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
        {
            // Saw cut marks would otherwise hang in the air
            if (renderer is LineRenderer)
            {
                renderer.enabled = false;
                continue;
            }

            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                continue;

            // Skip burn/lightning overlays — fade burn marks smoothly with the dissolve instead of swapping shaders
            if (renderer.name.StartsWith("TreeBurnOverlay") || renderer.name.StartsWith("LightningSurfaceOverlay"))
            {
                if (renderer.name.StartsWith("TreeBurnOverlay"))
                {
                    foreach (Material bm in renderer.sharedMaterials)
                    {
                        if (bm != null && bm.HasProperty(BurnAlphaFadeId) && !burnOverlayMats.Contains(bm))
                            burnOverlayMats.Add(bm);
                    }
                }
                continue;
            }

            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null)
                    continue;

                if (source.shader != null && source.shader.name == "DigAMountain/TreeBurnMarkOverlay")
                {
                    if (!burnOverlayMats.Contains(source))
                        burnOverlayMats.Add(source);
                    continue;
                }

                if (!copies.TryGetValue(source, out Material copy))
                {
                    copy = CreateDissolveMaterial(source, electricBlueMode);
                    copies.Add(source, copy);
                    dissolveMaterials.Add(copy);
                }
                materials[i] = copy;
            }
            renderer.sharedMaterials = materials;
        }
    }

    private static Material CreateDissolveMaterial(Material source, bool electricBlue)
    {
        var material = new Material(dissolveShader) { name = source.name + (electricBlue ? " (blue lightning dissolve)" : " (dissolve)") };

        if (electricBlue)
        {
            material.SetColor(EdgeColorId, new Color(0.28f, 1.75f, 5.5f, 1f));
            material.SetFloat(EdgeWidthId, 0.06f);
        }

        CopyTexture(source, material, "_BaseMap", "_BaseMap", "_Albedo", "_BaseColorMap", "_MainTex");
        CopyTexture(source, material, "_BumpMap", "_Normal", "_BumpMap", "_NormalMap");
        if (CopyTexture(source, material, "_SpecularMap", "_Specular", "_SpecGlossMap", "_SpecularMap"))
            material.SetFloat("_UseSpecularMap", 1f);

        CopyFloat(source, material, "_BumpScale", "_Strength", "_NormalStrength", "_Normal_Strength", "_BumpScale");
        CopyFloat(source, material, "_Smoothness", "_Smoothness", "_Glossiness");
        CopyFloat(source, material, "_Cutoff", "_Cutoff");
        CopyFloat(source, material, "_Cull", "_Cull");

        bool alphaClip = (source.HasFloat("_AlphaClip") && source.GetFloat("_AlphaClip") > 0.5f) ||
                         source.IsKeywordEnabled("_ALPHATEST_ON") ||
                         source.renderQueue >= (int)RenderQueue.AlphaTest;
        material.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);

        if (source.HasColor("_BaseColor"))
            material.SetColor("_BaseColor", source.GetColor("_BaseColor"));
        else if (source.HasColor("_Color"))
            material.SetColor("_BaseColor", source.GetColor("_Color"));

        // Palette trees: the texture is only a red/green/blue mask, and these
        // three colours are what the player actually sees
        if (source.HasColor("_Primary_Color") && source.HasColor("_Secondary_Color") &&
            source.HasColor("_Tertiary_Color"))
        {
            Color primary = source.GetColor("_Primary_Color");
            Color secondary = source.GetColor("_Secondary_Color");
            Color tertiary = source.GetColor("_Tertiary_Color");
            material.SetColor("_Primary_Color", primary);
            material.SetColor("_Secondary_Color", secondary);
            material.SetColor("_Tertiary_Color", tertiary);

            bool anyColor = primary.maxColorComponent > 0.001f ||
                            secondary.maxColorComponent > 0.001f ||
                            tertiary.maxColorComponent > 0.001f;
            material.SetFloat("_UseColorPalette", anyColor ? 1f : 0f);
        }

        return material;
    }

    // Copies the first of the listed source textures that exists
    private static bool CopyTexture(Material source, Material target, string targetName,
        params string[] sourceNames)
    {
        foreach (string sourceName in sourceNames)
        {
            if (!source.HasTexture(sourceName) || source.GetTexture(sourceName) == null)
                continue;

            target.SetTexture(targetName, source.GetTexture(sourceName));
            target.SetTextureScale(targetName, source.GetTextureScale(sourceName));
            target.SetTextureOffset(targetName, source.GetTextureOffset(sourceName));
            return true;
        }

        return false;
    }

    private static void CopyFloat(Material source, Material target, string targetName,
        params string[] sourceNames)
    {
        foreach (string sourceName in sourceNames)
        {
            if (!source.HasFloat(sourceName))
                continue;

            target.SetFloat(targetName, source.GetFloat(sourceName));
            return;
        }
    }

    private void OnDestroy()
    {
        foreach (Material material in dissolveMaterials)
            Destroy(material);
    }
}
