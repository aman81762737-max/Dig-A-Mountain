using System.Collections;
using UnityEngine;

public class FireCooling : MonoBehaviour
{
    [Header("Fire Lifetime")]
    private float minLifetime = 10f;
    private float maxLifetime = 30f;
    private float coolDownRate = 0.5f;

    [Header("Visual Effects")]
    [SerializeField] private bool shrinkWhenCooling = true;
    [SerializeField] private float startScale = 1f;
    [SerializeField] private float minScale = 0.3f;

    private float currentLifetime;
    private float totalLifetime;
    private bool isCooling;
    private Vector3 originalScale;
    private Renderer[] renderers;
    private float[] originalAlpha;

    public void Initialize(float minLife, float maxLife, float coolRate)
    {
        minLifetime = minLife;
        maxLifetime = maxLife;
        coolDownRate = coolRate;
        StartCooling();
    }

    private void Awake()
    {
        originalScale = transform.localScale;
        startScale = originalScale.magnitude;

        renderers = GetComponentsInChildren<Renderer>();
        originalAlpha = new float[renderers.Length];
        for (int i = 0; i < renderers.Length; i++)
        {
            Material mat = renderers[i].material;
            if (mat.HasProperty("_Color"))
            {
                Color color = mat.color;
                originalAlpha[i] = color.a;
            }
            else
            {
                originalAlpha[i] = 1f;
            }
        }
    }

    private void Start()
    {
        if (minLifetime > 0f && maxLifetime > minLifetime)
        {
            currentLifetime = Random.Range(minLifetime, maxLifetime);
            totalLifetime = currentLifetime;
            isCooling = true;
        }
    }

    private void StartCooling()
    {
        if (minLifetime > 0f && maxLifetime > minLifetime)
        {
            currentLifetime = Random.Range(minLifetime, maxLifetime);
            totalLifetime = currentLifetime;
            isCooling = true;
        }
    }

    private void Update()
    {
        if (!isCooling)
            return;

        currentLifetime -= Time.deltaTime;
        float progress = totalLifetime > 0f ? Mathf.Clamp01(1f - currentLifetime / totalLifetime) : 1f;

        // Shrink effect
        if (shrinkWhenCooling && progress > 0.7f)
        {
            float shrinkProgress = (progress - 0.7f) / 0.3f;
            float scaleMultiplier = Mathf.Lerp(1f, minScale, shrinkProgress);
            transform.localScale = originalScale * scaleMultiplier;
        }

        // Fade effect
        if (progress > 0.5f)
        {
            float fadeProgress = (progress - 0.5f) / 0.5f;
            SetAlpha(1f - fadeProgress);
        }

        // Cool down rate accelerates over time
        float rateMultiplier = 1f + (progress * coolDownRate);
        currentLifetime -= Time.deltaTime * (rateMultiplier - 1f);

        if (currentLifetime <= 0f)
        {
            Destroy(gameObject);
        }
    }

    private void SetAlpha(float alpha)
    {
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null)
                continue;

            Material mat = renderers[i].material;
            if (mat.HasProperty("_Color"))
            {
                Color color = mat.color;
                color.a = originalAlpha[i] * alpha;
                mat.color = color;
            }
            else if (mat.HasProperty("_BaseColor"))
            {
                Color color = mat.GetColor("_BaseColor");
                color.a = originalAlpha[i] * alpha;
                mat.SetColor("_BaseColor", color);
            }
        }
    }

    private void OnDestroy()
    {
        // Clean up any spawned particles or effects
        ParticleSystem[] particles = GetComponentsInChildren<ParticleSystem>();
        foreach (ParticleSystem ps in particles)
        {
            if (ps != null)
            {
                var main = ps.main;
                main.loop = false;
                ps.Stop();
            }
        }
    }
}
