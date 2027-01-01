using System;
using System.Collections.Generic;
using UnityEngine;

namespace StylizedLasers
{
    public enum LaserQualityTier
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    public enum LaserArcStyle
    {
        LightningJagged = 0,
        FlameHelix = 1,
        PlasmaTwist = 2
    }

    /// <summary>
    /// Controls a complete 3-part stylized laser VFX prefab (Muzzle FX + Dynamic Multi-Layer Beam + Impact FX)
    /// with live raycast wall clipping and runtime Low/Medium/High device quality scaling.
    /// </summary>
    [ExecuteAlways]
    public class StylizedLaserController : MonoBehaviour
    {
        [Header("Laser State & Raycast")]
        public bool autoPlayOnStart = true;
        public bool isFiring = true;
        public bool enableRaycast = true;
        public float maxLength = 30f;
        public LayerMask hitLayers = ~0;
        public float surfaceOffset = 0.04f;
        [Tooltip("Optional override target transform (if raycast is disabled, beam stretches to this point).")]
        public Transform targetOverride;

        [Header("Quality Scaling (Low-End vs High-End Devices)")]
        public LaserQualityTier qualityTier = LaserQualityTier.High;
        [Tooltip("If enabled, automatically syncs to StylizedLaserController.GlobalQualityTier.")]
        public bool useGlobalQuality = false;

        [Header("Visual Style")]
        public LaserArcStyle arcStyle = LaserArcStyle.LightningJagged;
        [ColorUsage(true, true)] public Color coreColor = new Color(1.8f, 2.5f, 4.0f, 1f);
        [ColorUsage(true, true)] public Color glowColor = new Color(0.20f, 0.62f, 3.6f, 1f);
        public float baseWidth = 0.24f;
        public float coreWidthRatio = 0.34f;
        public float beamScrollSpeed = 2.8f;
        public float arcJitterSpeed = 20f;
        public float arcAmplitude = 0.16f;
        public float arcFrequency = 1.7f;
        public float fadeSpeed = 12f;

        [Header("3 Parts Per Laser")]
        public Transform muzzleRoot;
        public Transform beamRoot;
        public Transform impactRoot;

        [Header("Beam Layers")]
        public LineRenderer coreLine;
        public LineRenderer glowLine;
        public LineRenderer arcLineA;
        public LineRenderer arcLineB;

        [Header("Dynamic Lights (auto-toggled by QualityTier)")]
        public Light muzzleLight;
        public Light impactLight;
        public float baseMuzzleLightIntensity = 3.2f;
        public float baseImpactLightIntensity = 4.6f;

        [Header("Particle Systems (scaled automatically by QualityTier)")]
        public ParticleSystem[] muzzleParticles;
        public ParticleSystem[] beamParticles;
        public ParticleSystem[] impactParticles;

        [Header("Spinning Rings / Arcs")]
        public Transform[] spinningMuzzleRings;
        public Transform[] spinningImpactRings;
        public float ringSpinSpeed = 220f;

        public static LaserQualityTier GlobalQualityTier { get; private set; } = LaserQualityTier.High;
        public static event Action<LaserQualityTier> OnGlobalQualityChanged;

        public static void SetGlobalQualityTier(LaserQualityTier tier)
        {
            GlobalQualityTier = tier;
            OnGlobalQualityChanged?.Invoke(tier);
        }

        public float CurrentLength => _currentLength;
        public bool IsHitting => _didHit;

        private float _currentIntensity = 1f;
        private float _currentLength = 10f;
        private bool _didHit = false;
        private float _arcTimer = 0f;
        private int _arcSeed = 0;
        private LaserQualityTier _appliedTier = (LaserQualityTier)(-1);
        private MaterialPropertyBlock _mpbCore;
        private MaterialPropertyBlock _mpbGlow;
        private MaterialPropertyBlock _mpbArc;
        private readonly Dictionary<ParticleSystem, float> _baseRates = new Dictionary<ParticleSystem, float>();
        private readonly Dictionary<ParticleSystem, int> _baseMaxParticles = new Dictionary<ParticleSystem, int>();
        private Vector3[] _arcPoints = new Vector3[32];

        private static readonly int PropBeamLength = Shader.PropertyToID("_BeamLength");
        private static readonly int PropIntensity = Shader.PropertyToID("_Intensity");
        private static readonly int PropDistort = Shader.PropertyToID("_DistortAmount");
        private static readonly int PropCoreColor = Shader.PropertyToID("_CoreColor");
        private static readonly int PropGlowColor = Shader.PropertyToID("_GlowColor");
        private static readonly int PropScrollSpeed = Shader.PropertyToID("_ScrollSpeed");

        private void Awake()
        {
            CacheParticleDefaults();
            EnsurePropertyBlocks();
        }

        private void OnEnable()
        {
            OnGlobalQualityChanged += HandleGlobalQualityChanged;
            if (Application.isPlaying)
                isFiring = autoPlayOnStart;
            _currentIntensity = isFiring ? 1f : 0f;
            CacheParticleDefaults();
            EnsurePropertyBlocks();
            ApplyQuality(GetEffectiveTier(), true);
            UpdateLaser(0f);
        }

        private void OnDisable()
        {
            OnGlobalQualityChanged -= HandleGlobalQualityChanged;
        }

        private void HandleGlobalQualityChanged(LaserQualityTier tier)
        {
            if (useGlobalQuality) ApplyQuality(tier, true);
        }

        public void SetActiveLaser(bool firing)
        {
            isFiring = firing;
        }

        public void SetQualityTier(LaserQualityTier tier)
        {
            useGlobalQuality = false;
            qualityTier = tier;
            ApplyQuality(tier, true);
        }

        private LaserQualityTier GetEffectiveTier()
        {
            return useGlobalQuality ? GlobalQualityTier : qualityTier;
        }

        private void EnsurePropertyBlocks()
        {
            if (_mpbCore == null) _mpbCore = new MaterialPropertyBlock();
            if (_mpbGlow == null) _mpbGlow = new MaterialPropertyBlock();
            if (_mpbArc == null) _mpbArc = new MaterialPropertyBlock();
        }

        private void CacheParticleDefaults()
        {
            void CacheArr(ParticleSystem[] arr)
            {
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    var ps = arr[i];
                    if (ps == null) continue;
                    if (!_baseRates.ContainsKey(ps))
                    {
                        var em = ps.emission;
                        _baseRates[ps] = em.rateOverTime.constant;
                    }
                    if (!_baseMaxParticles.ContainsKey(ps))
                    {
                        _baseMaxParticles[ps] = ps.main.maxParticles;
                    }
                }
            }
            CacheArr(muzzleParticles);
            CacheArr(beamParticles);
            CacheArr(impactParticles);
        }

        private void ApplyQuality(LaserQualityTier tier, bool force = false)
        {
            if (!force && _appliedTier == tier) return;
            _appliedTier = tier;

            float rateScale = tier == LaserQualityTier.High ? 1f : (tier == LaserQualityTier.Medium ? 0.55f : 0.25f);
            float maxScale = tier == LaserQualityTier.High ? 1f : (tier == LaserQualityTier.Medium ? 0.6f : 0.35f);

            void ScaleArr(ParticleSystem[] arr)
            {
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    var ps = arr[i];
                    if (ps == null) continue;
                    var em = ps.emission;
                    float br = _baseRates.TryGetValue(ps, out var rVal) ? rVal : em.rateOverTime.constant;
                    var r = em.rateOverTime;
                    r.constant = br * rateScale;
                    em.rateOverTime = r;

                    var main = ps.main;
                    int bm = _baseMaxParticles.TryGetValue(ps, out var mVal) ? mVal : main.maxParticles;
                    main.maxParticles = Mathf.Max(2, Mathf.RoundToInt(bm * maxScale));
                }
            }

            ScaleArr(muzzleParticles);
            ScaleArr(beamParticles);
            ScaleArr(impactParticles);

            if (arcLineA != null) arcLineA.enabled = (tier != LaserQualityTier.Low) && _currentIntensity > 0.01f;
            if (arcLineB != null) arcLineB.enabled = (tier == LaserQualityTier.High) && _currentIntensity > 0.01f;
            if (muzzleLight != null) muzzleLight.enabled = (tier == LaserQualityTier.High) && _currentIntensity > 0.01f;
            if (impactLight != null) impactLight.enabled = (tier != LaserQualityTier.Low) && _currentIntensity > 0.01f;
        }

        private void Update()
        {
            float dt = Application.isPlaying ? Time.deltaTime : 0.016f;
            var tier = GetEffectiveTier();
            if (tier != _appliedTier) ApplyQuality(tier);

            float targetI = isFiring ? 1f : 0f;
            _currentIntensity = Application.isPlaying
                ? Mathf.MoveTowards(_currentIntensity, targetI, fadeSpeed * dt)
                : targetI;

            UpdateLaser(dt);
        }

        private void UpdateLaser(float dt)
        {
            EnsurePropertyBlocks();
            var tier = GetEffectiveTier();

            Vector3 startPos = muzzleRoot != null ? muzzleRoot.position : transform.position;
            Vector3 dir = transform.forward;
            Vector3 endPos = startPos + dir * maxLength;
            Vector3 hitNormal = -dir;
            _didHit = false;

            if (enableRaycast)
            {
                if (Physics.Raycast(startPos, dir, out RaycastHit hit, maxLength, hitLayers, QueryTriggerInteraction.Ignore))
                {
                    _didHit = true;
                    endPos = hit.point;
                    hitNormal = hit.normal;
                }
            }
            else if (targetOverride != null)
            {
                endPos = targetOverride.position;
                Vector3 delta = endPos - startPos;
                if (delta.sqrMagnitude > 0.0001f)
                {
                    dir = delta.normalized;
                    hitNormal = -dir;
                    _didHit = true;
                }
            }

            _currentLength = Mathf.Max(0.1f, Vector3.Distance(startPos, endPos));
            Vector3 visualHitPos = _didHit ? (endPos + hitNormal * surfaceOffset) : endPos;
            bool visible = _currentIntensity > 0.01f;

            if (muzzleRoot != null) muzzleRoot.gameObject.SetActive(visible);

            if (impactRoot != null)
            {
                bool showHit = visible && (_didHit || !enableRaycast);
                impactRoot.gameObject.SetActive(showHit);
                impactRoot.position = visualHitPos;
                Vector3 upRef = Mathf.Abs(Vector3.Dot(hitNormal, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
                impactRoot.rotation = Quaternion.LookRotation(hitNormal, upRef);
            }

            float spinDelta = ringSpinSpeed * (Application.isPlaying ? dt : 0f);
            SpinArray(spinningMuzzleRings, spinDelta);
            SpinArray(spinningImpactRings, -spinDelta * 1.15f);

            bool emit = _currentIntensity > 0.05f;
            ToggleEmit(muzzleParticles, emit);
            ToggleEmit(impactParticles, emit && (_didHit || !enableRaycast));
            ToggleEmit(beamParticles, emit);

            if (beamParticles != null)
            {
                Vector3 mid = (startPos + endPos) * 0.5f;
                for (int i = 0; i < beamParticles.Length; i++)
                {
                    var ps = beamParticles[i];
                    if (ps == null) continue;
                    ps.transform.position = mid;
                    ps.transform.rotation = Quaternion.LookRotation(dir);
                    var sh = ps.shape;
                    if (sh.shapeType == ParticleSystemShapeType.Box)
                    {
                        var sc = sh.scale;
                        sc.z = _currentLength * 0.92f;
                        sh.scale = sc;
                    }
                }
            }

            float flicker = 0.88f + 0.12f * Mathf.Sin(GetTime() * 31f);
            if (muzzleLight != null)
            {
                muzzleLight.enabled = emit && tier == LaserQualityTier.High;
                muzzleLight.intensity = baseMuzzleLightIntensity * _currentIntensity * flicker;
            }
            if (impactLight != null)
            {
                impactLight.enabled = emit && (_didHit || !enableRaycast) && tier != LaserQualityTier.Low;
                impactLight.intensity = baseImpactLightIntensity * _currentIntensity * flicker;
            }

            float distortMult = tier == LaserQualityTier.High ? 1f : (tier == LaserQualityTier.Medium ? 0.55f : 0.12f);
            float pulse = 0.94f + 0.06f * Mathf.Sin(GetTime() * 24f);

            UpdateStraightLine(coreLine, startPos, endPos, baseWidth * coreWidthRatio * _currentIntensity * pulse,
                _mpbCore, _currentLength, distortMult * 0.85f, beamScrollSpeed * 1.55f);
            UpdateStraightLine(glowLine, startPos, endPos, baseWidth * _currentIntensity * pulse,
                _mpbGlow, _currentLength, distortMult * 1.2f, beamScrollSpeed);

            _arcTimer += dt * arcJitterSpeed;
            if (_arcTimer >= 1f)
            {
                _arcTimer = 0f;
                _arcSeed++;
            }

            int segs = tier == LaserQualityTier.High ? 48 : 24;
            if (arcLineA != null)
            {
                arcLineA.enabled = emit && tier != LaserQualityTier.Low;
                if (arcLineA.enabled)
                    UpdateArcLine(arcLineA, startPos, endPos, dir, segs, baseWidth * 0.42f * _currentIntensity, 0f, _arcSeed);
            }
            if (arcLineB != null)
            {
                arcLineB.enabled = emit && tier == LaserQualityTier.High;
                if (arcLineB.enabled)
                    UpdateArcLine(arcLineB, startPos, endPos, dir, segs, baseWidth * 0.30f * _currentIntensity, Mathf.PI, _arcSeed + 37);
            }
        }

        private void UpdateStraightLine(LineRenderer lr, Vector3 a, Vector3 b, float width,
            MaterialPropertyBlock mpb, float len, float distort, float scroll)
        {
            if (lr == null) return;
            lr.enabled = _currentIntensity > 0.01f;
            if (!lr.enabled) return;
            lr.useWorldSpace = true;
            if (lr.positionCount != 2) lr.positionCount = 2;
            lr.SetPosition(0, a);
            lr.SetPosition(1, b);
            lr.startWidth = width;
            lr.endWidth = width * 0.94f;

            lr.GetPropertyBlock(mpb);
            mpb.SetFloat(PropBeamLength, len);
            mpb.SetFloat(PropIntensity, _currentIntensity);
            mpb.SetFloat(PropDistort, distort);
            mpb.SetFloat(PropScrollSpeed, scroll);
            mpb.SetColor(PropCoreColor, coreColor);
            mpb.SetColor(PropGlowColor, glowColor);
            lr.SetPropertyBlock(mpb);
        }

        private void UpdateArcLine(LineRenderer lr, Vector3 a, Vector3 b, Vector3 dir, int segs,
            float width, float phase, int seed)
        {
            lr.useWorldSpace = true;
            if (_arcPoints.Length < segs) _arcPoints = new Vector3[segs];

            Vector3 upRef = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 right = Vector3.Cross(dir, upRef).normalized;
            Vector3 up = Vector3.Cross(right, dir).normalized;
            float tNow = GetTime();

            for (int i = 0; i < segs; i++)
            {
                float t = i / (float)(segs - 1);
                Vector3 p = Vector3.Lerp(a, b, t);
                float env = Mathf.Sin(t * Mathf.PI);

                if (arcStyle == LaserArcStyle.LightningJagged)
                {
                    // Correlated 1D fractal lightning displacement -> tight crackling arcs, zero wild triangles!
                    float ft = t * _currentLength * 2.2f;
                    float h1 = SmoothRand1D(ft, seed * 97) * 0.72f + (PseudoRand(seed * 41 + i * 13) * 2f - 1f) * 0.28f;
                    float h2 = SmoothRand1D(ft + 11.3f, seed * 131) * 0.72f + (PseudoRand(seed * 67 + i * 17) * 2f - 1f) * 0.28f;
                    float amp = arcAmplitude * env;
                    p += (right * h1 + up * h2) * amp;
                }
                else if (arcStyle == LaserArcStyle.FlameHelix)
                {
                    float ang = t * _currentLength * arcFrequency * 1.9f - tNow * 14f + phase;
                    float r = arcAmplitude * 0.85f * env * (0.78f + 0.22f * Mathf.Sin(ang * 2.0f));
                    p += (right * Mathf.Cos(ang) + up * Mathf.Sin(ang)) * r;
                }
                else
                {
                    float ang = t * _currentLength * arcFrequency * 1.35f - tNow * 9f + phase;
                    float r = arcAmplitude * 0.72f * env * (0.82f + 0.18f * Mathf.Sin(ang * 1.7f + tNow * 5f));
                    p += (right * Mathf.Cos(ang) + up * Mathf.Sin(ang)) * r;
                }
                _arcPoints[i] = p;
            }

            if (lr.positionCount != segs) lr.positionCount = segs;
            lr.SetPositions(_arcPoints);
            lr.startWidth = width;
            lr.endWidth = width * 0.85f;

            lr.GetPropertyBlock(_mpbArc);
            _mpbArc.SetFloat(PropBeamLength, _currentLength * 0.7f);
            _mpbArc.SetFloat(PropIntensity, _currentIntensity);
            _mpbArc.SetFloat(PropDistort, arcStyle == LaserArcStyle.LightningJagged ? 0.14f : 0.42f);
            _mpbArc.SetFloat(PropScrollSpeed, beamScrollSpeed * 1.9f);
            _mpbArc.SetColor(PropCoreColor, coreColor * 1.15f);
            _mpbArc.SetColor(PropGlowColor, glowColor);
            lr.SetPropertyBlock(_mpbArc);
        }

        private static void SpinArray(Transform[] arr, float deg)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null)
                    arr[i].Rotate(0f, 0f, deg * (i % 2 == 0 ? 1f : -0.82f), Space.Self);
            }
        }

        private static void ToggleEmit(ParticleSystem[] arr, bool enable)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                var ps = arr[i];
                if (ps == null) continue;
                var em = ps.emission;
                em.enabled = enable;
                if (enable && Application.isPlaying && !ps.isPlaying) ps.Play();
            }
        }

        private static float SmoothRand1D(float x, int seed)
        {
            int i0 = Mathf.FloorToInt(x);
            float f = x - i0;
            f = f * f * (3f - 2f * f);
            float a = PseudoRand(seed + i0 * 37) * 2f - 1f;
            float b = PseudoRand(seed + (i0 + 1) * 37) * 2f - 1f;
            return Mathf.Lerp(a, b, f);
        }

        private static float PseudoRand(int n)
        {
            n = (n << 13) ^ n;
            return 1f - ((n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff) / 1073741824f;
        }

        private static float GetTime()
        {
            return Application.isPlaying ? Time.time : (float)Time.realtimeSinceStartup;
        }
    }
}
