using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

// Shared access to the project's Dissolve material (the ParticlePack
// Dissolve.mat / Dissolve.shadergraph) so debris and felled trees dissolve
// out instead of popping out of existence.
//
// Usage: CreateMaterial(source) makes a runtime copy of the dissolve
// material carrying the source's albedo texture/color, SetProgress drives
// _Dissolve_Amount on that instance. Instances are normal Materials —
// destroy them when the owner is destroyed.
//
// The shadergraph remaps a threshold from _Dissolve_Amount (Vector2: min,max)
// and compares it against the dissolve noise texture. With _Speed = 0 the
// time input is frozen at 0; SetProgress writes (p-1, p) so the threshold is
// exactly 1-p — a linear sweep from solid to dissolved.
public static class DissolveFx
{
    private const string DissolveMaterialPath =
        "Assets/UnityTechnologies/ParticlePack/EffectExamples/Misc Effects/Materials/Dissolve.mat";
    private const string ShaderName = "Shader Graphs/Dissolve";

    private static Material template;
    private static Texture2D noiseTexture;
    private static bool warned;

    public static bool IsAvailable => Template != null;

    private static Material Template
    {
        get
        {
            if (template != null)
                return template;

#if UNITY_EDITOR
            // The real asset already has the noise texture, edge glow colors
            // and every graph property tuned exactly right
            template = AssetDatabase.LoadAssetAtPath<Material>(DissolveMaterialPath);
            if (template != null)
                return template;
#endif

            Shader shader = Shader.Find(ShaderName);
            if (shader == null)
                shader = Shader.Find("Dissolve");

            if (shader == null)
            {
                if (!warned)
                {
                    warned = true;
                    Debug.LogWarning("DissolveFx: the Dissolve shader was not found.");
                }
                return null;
            }

            template = new Material(shader) { name = "Dissolve (runtime)" };
            template.SetTexture("_Dissovle_Texture", NoiseTexture);
            return template;
        }
    }

    // A dissolve-material copy that keeps the source's albedo texture/color,
    // with the auto-cycle frozen so only SetProgress moves the dissolve.
    // edgeScale tones down the shader's orange edge glow (1 = full, 0 = off)
    // — at full strength it paints foliage red
    // solidColor, when set, ignores the source entirely: white texture + that
    // flat color (used for foliage, which reads better as plain green than
    // whatever a leaf shadergraph exposes)
    public static Material CreateMaterial(Material source, float edgeScale = 1f,
        Color? fallbackColor = null, Color? solidColor = null)
    {
        Material dissolve = new Material(Template) { name = "DissolveFx" };

        // Double-sided: leaves and thin debris are invisible from behind
        // otherwise once the tree has fallen over
        dissolve.SetFloat("_Cull", 0f);

        Texture texture;
        Color color;
        if (solidColor.HasValue)
        {
            texture = Texture2D.whiteTexture;
            color = solidColor.Value;
        }
        else
        {
            texture = FindTexture(source,
                "_MainTex", "_BaseMap", "_Main_Texture", "_BaseColorMap", "_Albedo",
                "_LeafTex", "_Leaf_Texture", "_LeavesTex", "_LeafMap");
            color = FindColor(source,
                "_BaseColor", "_Color", "_Main_Color", "_MainColor",
                "_LeafColor", "_Leaf_Color", "_TintColor", "_Tint", "_AlbedoColor")
                ?? fallbackColor ?? Color.white;
        }

        dissolve.SetTexture("_Main_Texture",
            texture != null ? texture : Texture2D.whiteTexture);
        dissolve.SetColor("_Main_Color", color);

        if (edgeScale < 0.999f && dissolve.HasProperty("_Edge_Color"))
        {
            Color edge = dissolve.GetColor("_Edge_Color");
            dissolve.SetColor("_Edge_Color",
                new Color(edge.r * edgeScale, edge.g * edgeScale, edge.b * edgeScale, edge.a));
        }

        dissolve.SetFloat("_Speed", 0f);
        dissolve.SetVector("_Dissolve_Amount", new Vector4(-1f, 0f, 0f, 0f));
        return dissolve;
    }

    // _Dissolve_Amount = (min, max) feeds a remap whose output is
    // -min / (max - min) with the time input frozen at 0. Writing (p-1, p)
    // makes that output exactly 1-p — a LINEAR dissolve sweep paced by the
    // caller's curve. The range is overdriven to 1.25x so the glow band's
    // leftover pixels also clear: at progress 1 the threshold is negative
    // and the object is fully gone BEFORE it is destroyed
    public static void SetProgress(Material dissolve, float progress)
    {
        if (dissolve != null)
        {
            float p = Mathf.Clamp01(progress) * 1.25f;
            dissolve.SetVector("_Dissolve_Amount", new Vector4(p - 1f, p, 0f, 0f));
        }
    }

    // Leaf/foliage/frond materials get treated specially by callers
    public static bool IsFoliageMaterial(Material source)
    {
        if (source == null)
            return false;

        string name = source.name.ToLowerInvariant();
        return name.Contains("leaf") || name.Contains("leaves") ||
               name.Contains("foliage") || name.Contains("frond");
    }

    private static Texture FindTexture(Material source, params string[] properties)
    {
        if (source == null)
            return null;

        for (int i = 0; i < properties.Length; i++)
        {
            if (source.HasProperty(properties[i]))
            {
                Texture texture = source.GetTexture(properties[i]);
                if (texture != null)
                    return texture;
            }
        }
        return null;
    }

    private static Color? FindColor(Material source, params string[] properties)
    {
        if (source == null)
            return null;

        for (int i = 0; i < properties.Length; i++)
        {
            if (source.HasProperty(properties[i]))
                return source.GetColor(properties[i]);
        }
        return null;
    }

    // Fallback dissolve noise for builds where the .mat asset can't be loaded:
    // a tileable value-noise texture, generated once
    private static Texture2D NoiseTexture
    {
        get
        {
            if (noiseTexture != null)
                return noiseTexture;

            const int size = 128;
            noiseTexture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                name = "DissolveFx Noise"
            };

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size;
                float v = y / (float)size;
                float n = Fbm(u * 4f, v * 4f, 4) * 0.7f + Fbm(u * 16f, v * 16f, 3) * 0.3f;
                pixels[y * size + x] = new Color(n, n, n, 1f);
            }
            noiseTexture.SetPixels(pixels);
            noiseTexture.Apply(true, false);
            return noiseTexture;
        }
    }

    private static float Fbm(float x, float y, int octaves)
    {
        float sum = 0f, amplitude = 0.5f, frequency = 1f;
        for (int i = 0; i < octaves; i++)
        {
            sum += ValueNoise(x * frequency, y * frequency) * amplitude;
            frequency *= 2f;
            amplitude *= 0.5f;
        }
        return sum;
    }

    private static float ValueNoise(float x, float y)
    {
        int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
        float xf = x - xi, yf = y - yi;
        xf = xf * xf * (3f - 2f * xf);
        yf = yf * yf * (3f - 2f * yf);

        float a = Hash(xi, yi), b = Hash(xi + 1, yi);
        float c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, xf), Mathf.Lerp(c, d, xf), yf);
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            int h = x * 374761393 + y * 668265263;
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0x7fffffff) / (float)0x7fffffff;
        }
    }
}
