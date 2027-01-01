using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using DigAMountain.Items;

namespace DigAMountain.Weapons
{
    /// <summary>
    /// Attached to an object (or world anchor on terrain) hit by the Blue / Lightning Laser.
    /// Phase 1: Branching electric tendrils crawl across the hit object's real 3D surface contours
    ///          plus sparse partial-coverage crackling shader veins (never fully covering the object).
    /// Phase 2: Tendrils strobe faster, glow white-cyan, sparks crackle, light pulses, and the object
    ///          subtly vibrates as it nears critical overload.
    /// Phase 3: BOOM — big explosion prefab, camera shake, ragged MineableTerrain crater,
    ///          C4-style TreeDissolve tree destruction, radial physics impulse, and IDamageable hit.
    /// </summary>
    public sealed class LightningOverloadEffect : MonoBehaviour
    {
        public struct Config
        {
            public GameObject bigExplosionPrefab;
            public float explosionScale;
            public float chargeDuration;
            public float spreadPhaseFraction;
            public float maxSpreadRadius;
            public float craterRadius;
            public float blastRadius;
            public float blastImpulse;
            public float damage;
            public float treeFellRadius;
            public LayerMask hitLayers;
        }

        private struct Tendril
        {
            public LineRenderer line;
            public Vector3[] fullPoints;
            public Vector3[] drawPoints;
            public float lengthBias;
            public float jitterPhase;
            public bool isBranch;
        }

        private Config cfg;
        private Transform targetTransform;
        private Collider targetCollider;
        private Vector3 localHitPoint;
        private Vector3 localHitNormal;
        private bool isStaticOrTerrain;
        private bool isTreeTarget;
        private Bounds fullTargetBounds;
        private float effectiveMaxSpread;
        private Vector3 originalTargetLocalPos;
        private bool canVibrate;

        private readonly List<Tendril> tendrils = new List<Tendril>();
        private readonly List<GameObject> spawnedOverlays = new List<GameObject>();
        private readonly List<Material> ownedMaterials = new List<Material>();
        private readonly List<Material> overlayMaterials = new List<Material>();
        private Material boltMaterial;
        private Material overlayMaterial;
        private ParticleSystem crackleSparks;
        private Light overloadLight;
        private GameObject coreFlashBall;

        private float elapsed;
        private float currentSpread;
        private float nextBoltRebuild;
        private bool active;
        private bool detonated;
        private int seed;

        private static readonly int PropOriginWS = Shader.PropertyToID("_OriginWS");
        private static readonly int PropSpreadRadius = Shader.PropertyToID("_SpreadRadius");
        private static readonly int PropChargeProgress = Shader.PropertyToID("_ChargeProgress");
        private static readonly int PropCoverage = Shader.PropertyToID("_Coverage");
        private static readonly int PropEdgeWidth = Shader.PropertyToID("_EdgeWidth");

        public static LightningOverloadEffect SpawnOrBoost(
            Collider hitCol,
            Vector3 hitPointWS,
            Vector3 hitNormalWS,
            Config config)
        {
            if (hitCol != null)
            {
                // Avoid stacking multiple overloads on the exact same small prop/tree — speed it up instead!
                bool isTerrain = hitCol.GetComponentInParent<MineableTerrain>() != null;
                if (!isTerrain)
                {
                    GameObject root = FindLogicalTargetRoot(hitCol);
                    LightningOverloadEffect existing = root.GetComponent<LightningOverloadEffect>();
                    if (existing != null && !existing.detonated)
                    {
                        existing.BoostCharge(0.55f);
                        return existing;
                    }
                    LightningOverloadEffect eff = root.AddComponent<LightningOverloadEffect>();
                    eff.Initialize(root.transform, hitCol, hitPointWS, hitNormalWS, config, false);
                    return eff;
                }
            }

            // World-space anchor for MineableTerrain or ground slabs (so we never vibrate the whole mountain!)
            GameObject anchor = new GameObject("LightningOverloadAnchor");
            anchor.transform.position = hitPointWS;
            anchor.transform.rotation = Quaternion.LookRotation(hitNormalWS.sqrMagnitude > 0.001f ? hitNormalWS : Vector3.up);
            LightningOverloadEffect terrainEff = anchor.AddComponent<LightningOverloadEffect>();
            terrainEff.Initialize(anchor.transform, hitCol, hitPointWS, hitNormalWS, config, true);
            return terrainEff;
        }

        private static GameObject FindLogicalTargetRoot(Collider col)
        {
            TreeSawFelling saw = col.GetComponentInParent<TreeSawFelling>();
            if (saw != null) return saw.gameObject;
            LaserSliceablePiece piece = col.GetComponentInParent<LaserSliceablePiece>();
            if (piece != null) return piece.gameObject;
            LODGroup lod = col.GetComponentInParent<LODGroup>();
            if (lod != null && lod.enabled) return lod.gameObject;
            Rigidbody rb = col.attachedRigidbody;
            if (rb != null) return rb.gameObject;
            return col.gameObject;
        }

        public void BoostCharge(float extraSeconds)
        {
            elapsed = Mathf.Min(cfg.chargeDuration * 0.96f, elapsed + extraSeconds);
        }

        private void Initialize(
            Transform target,
            Collider hitCol,
            Vector3 hitPointWS,
            Vector3 hitNormalWS,
            Config config,
            bool terrainAnchor)
        {
            cfg = config;
            targetTransform = target;
            targetCollider = hitCol;
            isStaticOrTerrain = terrainAnchor ||
                (hitCol != null && (hitCol.GetComponentInParent<MineableTerrain>() != null || hitCol.gameObject.isStatic));
            isTreeTarget = !terrainAnchor && targetTransform != null &&
                (targetTransform.GetComponent<TreeSawFelling>() != null ||
                 targetTransform.GetComponent<LaserSliceablePiece>() != null ||
                 (targetTransform.GetComponent<LODGroup>() != null && targetTransform.GetComponentInChildren<CapsuleCollider>(true) != null));
            fullTargetBounds = ComputeFullTargetBounds(targetTransform, hitCol, hitPointWS);
            effectiveMaxSpread = isTreeTarget
                ? Mathf.Max(cfg.maxSpreadRadius, fullTargetBounds.size.magnitude * 1.15f)
                : Mathf.Max(0.8f, cfg.maxSpreadRadius);

            localHitPoint = targetTransform.InverseTransformPoint(hitPointWS);
            localHitNormal = targetTransform.InverseTransformDirection(hitNormalWS.sqrMagnitude > 0.001f ? hitNormalWS : Vector3.up).normalized;
            seed = Random.Range(1, 999999);

            // Allow gentle overload jitter only on small/dynamic/tree non-terrain objects
            if (!isStaticOrTerrain)
            {
                Rigidbody rb = targetTransform.GetComponent<Rigidbody>();
                canVibrate = (rb == null || rb.isKinematic) &&
                             targetTransform.GetComponentInParent<MineableTerrain>() == null &&
                             targetTransform.gameObject.layer != LayerMask.NameToLayer("Viewmodel");
                originalTargetLocalPos = targetTransform.localPosition;
            }

            CreateMaterials();
            BuildSurfaceTendrils(hitPointWS, hitNormalWS.sqrMagnitude > 0.001f ? hitNormalWS.normalized : Vector3.up);
            if (!terrainAnchor)
                AttachPartialSurfaceOverlays();
            CreateCoreFX(hitPointWS, hitNormalWS);
            UpdateTendrils(0.22f, 0f);
            active = true;
        }

        private void CreateMaterials()
        {
            // Glowing white-cyan core + soft electric blue halo using ElectricBoltLine shader!
            Shader boltSh = Shader.Find("DigAMountain/ElectricBoltLine");
            if (boltSh == null) boltSh = Shader.Find("Universal Render Pipeline/Unlit");
            boltMaterial = new Material(boltSh);
            boltMaterial.name = "LightningCrawl_BoltMat";
            if (boltMaterial.HasProperty("_CoreColor"))
            {
                boltMaterial.SetColor("_CoreColor", new Color(2.4f, 3.6f, 5.5f, 1f));
                boltMaterial.SetColor("_GlowColor", new Color(0.12f, 0.68f, 4.2f, 1f));
            }
            else if (boltMaterial.HasProperty("_BaseColor"))
            {
                boltMaterial.SetColor("_BaseColor", new Color(0.4f, 1.4f, 3.8f, 1f));
            }
            boltMaterial.renderQueue = (int)RenderQueue.Transparent + 20;
            ownedMaterials.Add(boltMaterial);

            Shader ovSh = Shader.Find("DigAMountain/SurfaceLightningOverlay");
            if (ovSh != null)
            {
                overlayMaterial = new Material(ovSh);
                overlayMaterial.name = "LightningCrawl_OverlayMat";
                overlayMaterial.SetColor("_CoreColor", new Color(1.6f, 2.8f, 4.5f, 1f));
                overlayMaterial.SetColor("_GlowColor", new Color(0.10f, 0.72f, 3.6f, 1f));
                overlayMaterial.SetFloat("_VeinScale", isTreeTarget ? 2.4f : 3.1f);
                overlayMaterial.SetFloat("_VeinThreshold", isTreeTarget ? 0.115f : 0.10f);
                overlayMaterial.SetFloat(PropCoverage, isTreeTarget ? 1.0f : 0.0f);
                overlayMaterial.SetFloat("_EdgeWidth", isTreeTarget ? 0.85f : 0.45f);
                ownedMaterials.Add(overlayMaterial);
                overlayMaterials.Add(overlayMaterial);
            }
        }

        private static Bounds ComputeFullTargetBounds(Transform root, Collider fallbackCol, Vector3 fallbackCenter)
        {
            Bounds b = new Bounds(fallbackCenter, Vector3.one);
            bool init = false;
            if (root != null)
            {
                LODGroup lod = root.GetComponent<LODGroup>();
                if (lod != null && lod.GetLODs().Length > 0)
                {
                    foreach (Renderer r in lod.GetLODs()[0].renderers)
                    {
                        if (r == null || !r.enabled || r is LineRenderer) continue;
                        if (!init) { b = r.bounds; init = true; }
                        else b.Encapsulate(r.bounds);
                    }
                }
                else
                {
                    foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
                    {
                        if (r == null || !r.enabled || r is LineRenderer) continue;
                        if (!init) { b = r.bounds; init = true; }
                        else b.Encapsulate(r.bounds);
                    }
                }
            }
            if (!init && fallbackCol != null)
                b = fallbackCol.bounds;
            return b;
        }

        private void BuildSurfaceTendrils(Vector3 originWS, Vector3 normalWS)
        {
            if (isTreeTarget)
            {
                BuildTreeFullCoverageTendrils(originWS, normalWS);
                return;
            }

            int primaryCount = 10;
            int branchCount = 6;
            float maxR = Mathf.Max(0.8f, effectiveMaxSpread);

            // Compute object surface span so tendrils don't fly miles past tiny crates
            if (targetCollider != null && !isStaticOrTerrain)
            {
                Bounds b = targetCollider.bounds;
                float span = Mathf.Max(b.size.x, b.size.y, b.size.z);
                maxR = Mathf.Clamp(span * 0.62f, 0.75f, effectiveMaxSpread);
            }

            Vector3 refAxis = Mathf.Abs(Vector3.Dot(normalWS, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
            Vector3 tanU = Vector3.Cross(normalWS, refAxis).normalized;
            Vector3 tanV = Vector3.Cross(normalWS, tanU).normalized;

            for (int i = 0; i < primaryCount; i++)
            {
                float baseAngle = (i / (float)primaryCount) * Mathf.PI * 2f + Random.Range(-0.22f, 0.22f);
                Vector3 dir = (tanU * Mathf.Cos(baseAngle) + tanV * Mathf.Sin(baseAngle)).normalized;
                float len = maxR * Random.Range(0.55f, 1.0f);
                Vector3[] path = TraceSurfacePath(originWS, normalWS, dir, len, 14, i * 31 + seed);
                tendrils.Add(CreateTendril($"LightningTendril_{i}", path, false, Random.Range(0.7f, 1.0f)));

                // Branch off mid-way for organic crawling arc forks (leaving wide untouched gaps!)
                if (i < branchCount && path.Length > 6)
                {
                    int splitIdx = Random.Range(3, path.Length / 2 + 2);
                    Vector3 bStart = path[splitIdx];
                    Vector3 bDir = Quaternion.AngleAxis(Random.Range(35f, 65f) * (i % 2 == 0 ? 1f : -1f), normalWS) * dir;
                    Vector3[] bPath = TraceSurfacePath(bStart, normalWS, bDir.normalized, len * Random.Range(0.38f, 0.58f), 8, i * 73 + seed + 901);
                    tendrils.Add(CreateTendril($"LightningBranch_{i}", bPath, true, Random.Range(0.45f, 0.85f)));
                }
            }
        }

        private void BuildTreeFullCoverageTendrils(Vector3 originWS, Vector3 normalWS)
        {
            Bounds b = fullTargetBounds;
            float trunkSpan = b.size.y;
            float crownRadius = Mathf.Max(b.extents.x, b.extents.z);
            Vector3 center = b.center;

            // 1. Climb ALL the way up & down the trunk and wrap around the bark
            int trunkArcs = 12;
            for (int i = 0; i < trunkArcs; i++)
            {
                float angle = (i / (float)trunkArcs) * Mathf.PI * 2f + Random.Range(-0.18f, 0.18f);
                bool goingUp = i < 8;
                float targetY = goingUp
                    ? Mathf.Lerp(originWS.y, b.max.y, Random.Range(0.65f, 1.0f))
                    : Mathf.Lerp(b.min.y, originWS.y, Random.Range(0.0f, 0.35f));
                Vector3 endPt = new Vector3(
                    center.x + Mathf.Cos(angle) * (goingUp ? crownRadius * Random.Range(0.3f, 0.92f) : 0.35f),
                    targetY,
                    center.z + Mathf.Sin(angle) * (goingUp ? crownRadius * Random.Range(0.3f, 0.92f) : 0.35f));
                Vector3[] path = BuildArcPath(originWS, endPt, 14, i * 41 + seed, 0.35f);
                tendrils.Add(CreateTendril($"TreeLightningTrunk_{i}", path, false, Random.Range(0.55f, 0.95f)));

                if (i < 8 && path.Length > 6)
                {
                    Vector3 split = path[Random.Range(3, path.Length - 3)];
                    float bAng = angle + Random.Range(0.6f, 1.4f) * (i % 2 == 0 ? 1f : -1f);
                    Vector3 bEnd = new Vector3(
                        center.x + Mathf.Cos(bAng) * crownRadius * Random.Range(0.45f, 1.0f),
                        Mathf.Clamp(split.y + Random.Range(-0.9f, 1.4f), b.min.y + 0.15f, b.max.y),
                        center.z + Mathf.Sin(bAng) * crownRadius * Random.Range(0.45f, 1.0f));
                    tendrils.Add(CreateTendril($"TreeLightningBranch_{i}", BuildArcPath(split, bEnd, 9, i * 83 + seed + 313, 0.28f), true, Random.Range(0.45f, 0.9f)));
                }
            }

            // 2. Wrap arcs directly across the outer leafy canopy so the WHOLE tree crackles before BOOM
            int canopyArcs = 8;
            for (int i = 0; i < canopyArcs; i++)
            {
                float a0 = (i / (float)canopyArcs) * Mathf.PI * 2f + Random.Range(-0.25f, 0.25f);
                float a1 = a0 + Random.Range(1.2f, 2.5f);
                float y0 = Mathf.Lerp(b.min.y + trunkSpan * 0.40f, b.max.y - 0.1f, Random.value);
                float y1 = Mathf.Lerp(b.min.y + trunkSpan * 0.45f, b.max.y, Random.value);
                Vector3 p0 = new Vector3(center.x + Mathf.Cos(a0) * crownRadius * Random.Range(0.65f, 1.02f), y0, center.z + Mathf.Sin(a0) * crownRadius * Random.Range(0.65f, 1.02f));
                Vector3 p1 = new Vector3(center.x + Mathf.Cos(a1) * crownRadius * Random.Range(0.5f, 1.02f), y1, center.z + Mathf.Sin(a1) * crownRadius * Random.Range(0.5f, 1.02f));
                tendrils.Add(CreateTendril($"TreeLightningCanopy_{i}", BuildArcPath(p0, p1, 10, i * 59 + seed + 701, 0.4f), i % 2 == 1, Random.Range(0.6f, 1.0f)));
            }
        }

        private Vector3[] BuildArcPath(Vector3 start, Vector3 end, int steps, int pathSeed, float lateralAmp)
        {
            Vector3[] pts = new Vector3[steps];
            Vector3 delta = end - start;
            Vector3 dir = delta.sqrMagnitude > 0.0001f ? delta.normalized : Vector3.up;
            Vector3 refUp = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
            Vector3 u = Vector3.Cross(dir, refUp).normalized;
            Vector3 v = Vector3.Cross(dir, u).normalized;

            for (int s = 0; s < steps; s++)
            {
                float f = s / (float)Mathf.Max(1, steps - 1);
                float env = Mathf.Sin(f * Mathf.PI);
                Vector3 p = Vector3.Lerp(start, end, f);
                if (s > 0 && s < steps - 1)
                {
                    p += (u * PseudoSigned(pathSeed + s * 17) + v * PseudoSigned(pathSeed + s * 29 + 5)) * (lateralAmp * env);
                }
                pts[s] = p;
            }
            return pts;
        }

        private Vector3[] TraceSurfacePath(Vector3 startWS, Vector3 baseNormal, Vector3 startDir, float totalLen, int steps, int pathSeed)
        {
            Vector3[] pts = new Vector3[steps];
            Vector3 cur = startWS + baseNormal * 0.03f;
            Vector3 curNormal = baseNormal;
            Vector3 curDir = startDir.normalized;
            float stepLen = totalLen / Mathf.Max(1, steps - 1);
            pts[0] = cur;

            for (int s = 1; s < steps; s++)
            {
                // Slight jagged wander tangent to surface
                float yaw = PseudoSigned(pathSeed + s * 17) * 34f;
                curDir = Vector3.ProjectOnPlane(Quaternion.AngleAxis(yaw, curNormal) * curDir, curNormal).normalized;
                if (curDir.sqrMagnitude < 0.001f) curDir = startDir;

                Vector3 candidate = cur + curDir * stepLen;

                // Project back onto the REAL hit object surface via short inward raycast (follows cylinders, rocks, slopes!)
                Vector3 castOrigin = candidate + curNormal * (stepLen * 1.4f + 0.18f);
                if (TryHitTarget(castOrigin, -curNormal, stepLen * 3.4f + 0.45f, out RaycastHit hit))
                {
                    curNormal = hit.normal;
                    cur = hit.point + curNormal * (0.025f + Random.Range(0f, 0.035f));
                }
                else if (TryHitTarget(candidate + curDir * 0.05f + Vector3.up * 0.35f, Vector3.down, 0.9f, out RaycastHit downHit))
                {
                    curNormal = downHit.normal;
                    cur = downHit.point + curNormal * 0.035f;
                }
                else
                {
                    // Gently curl slightly around collider edge (wraps tree trunks & crates!)
                    if (targetCollider != null)
                    {
                        Vector3 closest = targetCollider.ClosestPoint(candidate);
                        Vector3 outN = (candidate - closest);
                        if (outN.sqrMagnitude > 0.0001f) curNormal = outN.normalized;
                        cur = closest + curNormal * 0.03f;
                    }
                    else
                    {
                        cur = candidate;
                    }
                }

                // Store in local space if attached to movable target? We store world space here then offset relative to hitDelta
                pts[s] = cur;
            }
            return pts;
        }

        private bool TryHitTarget(Vector3 origin, Vector3 dir, float maxDist, out RaycastHit hit)
        {
            if (targetCollider != null && !isStaticOrTerrain)
                return targetCollider.Raycast(new Ray(origin, dir), out hit, maxDist);

            return Physics.Raycast(origin, dir, out hit, maxDist, cfg.hitLayers, QueryTriggerInteraction.Ignore);
        }

        private Tendril CreateTendril(string name, Vector3[] worldPoints, bool isBranch, float bias)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.numCapVertices = 2;
            lr.numCornerVertices = 2;
            lr.sharedMaterial = boltMaterial;
            lr.startWidth = isBranch ? 0.032f : 0.055f;
            lr.endWidth = isBranch ? 0.008f : 0.015f;
            lr.positionCount = 2;
            lr.SetPosition(0, worldPoints[0]);
            lr.SetPosition(1, worldPoints[0]);

            return new Tendril
            {
                line = lr,
                fullPoints = worldPoints,
                drawPoints = new Vector3[worldPoints.Length],
                lengthBias = bias,
                jitterPhase = Random.Range(0f, 100f),
                isBranch = isBranch
            };
        }

        private void AttachPartialSurfaceOverlays()
        {
            if (overlayMaterial == null)
                return;

            // Attach partial crackling overlay to visible non-huge meshes on the hit object
            HashSet<MeshFilter> seen = new HashSet<MeshFilter>();
            LODGroup lod = targetTransform.GetComponent<LODGroup>();
            if (lod != null && lod.GetLODs().Length > 0)
            {
                foreach (Renderer r in lod.GetLODs()[0].renderers)
                {
                    if (r == null) continue;
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null) seen.Add(mf);
                }
            }
            else
            {
                foreach (MeshFilter mf in targetTransform.GetComponentsInChildren<MeshFilter>(false))
                    if (mf != null) seen.Add(mf);
            }

            foreach (MeshFilter mf in seen)
            {
                if (mf.sharedMesh == null || mf.sharedMesh.vertexCount > 40000) continue;
                MeshRenderer srcMr = mf.GetComponent<MeshRenderer>();
                if (srcMr == null || !srcMr.enabled) continue;

                GameObject ov = new GameObject("LightningSurfaceOverlay");
                ov.transform.SetParent(mf.transform, false);
                ov.transform.localPosition = Vector3.zero;
                ov.transform.localRotation = Quaternion.identity;
                ov.transform.localScale = Vector3.one * 1.003f;
                MeshFilter ovMf = ov.AddComponent<MeshFilter>();
                ovMf.sharedMesh = mf.sharedMesh;
                MeshRenderer ovMr = ov.AddComponent<MeshRenderer>();
                ovMr.shadowCastingMode = ShadowCastingMode.Off;
                ovMr.receiveShadows = false;
                int slots = Mathf.Max(1, mf.sharedMesh.subMeshCount);
                Material[] srcMats = srcMr.sharedMaterials;
                Material[] mats = new Material[slots];
                for (int i = 0; i < slots; i++)
                {
                    Material srcMat = (srcMats != null && i < srcMats.Length) ? srcMats[i] : null;
                    bool needsAlphaClip = srcMat != null && (
                        (srcMat.HasProperty("_AlphaClip") && srcMat.GetFloat("_AlphaClip") > 0.5f) ||
                        srcMat.IsKeywordEnabled("_ALPHATEST_ON") ||
                        srcMat.renderQueue >= (int)RenderQueue.AlphaTest);
                    if (needsAlphaClip)
                    {
                        Material clipMat = new Material(overlayMaterial) { name = $"LightningCrawl_{srcMat.name}" };
                        string texProp = srcMat.HasProperty("_BaseMap") && srcMat.GetTexture("_BaseMap") != null ? "_BaseMap"
                            : srcMat.HasProperty("_Albedo") && srcMat.GetTexture("_Albedo") != null ? "_Albedo"
                            : srcMat.HasProperty("_MainTex") && srcMat.GetTexture("_MainTex") != null ? "_MainTex" : null;
                        if (texProp != null)
                        {
                            clipMat.SetTexture("_BaseMap", srcMat.GetTexture(texProp));
                            clipMat.SetTextureScale("_BaseMap", srcMat.GetTextureScale(texProp));
                            clipMat.SetTextureOffset("_BaseMap", srcMat.GetTextureOffset(texProp));
                            clipMat.SetFloat("_AlphaClip", 1f);
                            clipMat.SetFloat("_Cutoff", srcMat.HasProperty("_Cutoff") ? srcMat.GetFloat("_Cutoff") : 0.4f);
                        }
                        ownedMaterials.Add(clipMat);
                        overlayMaterials.Add(clipMat);
                        mats[i] = clipMat;
                    }
                    else
                    {
                        mats[i] = overlayMaterial;
                    }
                }
                ovMr.sharedMaterials = mats;
                spawnedOverlays.Add(ov);
            }
        }

        private void CreateCoreFX(Vector3 hitPointWS, Vector3 hitNormalWS)
        {
            GameObject lightGo = new GameObject("LightningOverloadLight");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.position = hitPointWS + hitNormalWS * 0.25f;
            overloadLight = lightGo.AddComponent<Light>();
            overloadLight.type = LightType.Point;
            overloadLight.color = new Color(0.35f, 0.78f, 1.0f);
            overloadLight.range = Mathf.Max(isTreeTarget ? 8f : 5f, effectiveMaxSpread * 2.1f);
            overloadLight.intensity = isTreeTarget ? 4.5f : 3.0f;

            // Small glowing crackling core sphere right at the epicenter that grows & strobes before boom!
            coreFlashBall = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            coreFlashBall.name = "LightningCoreOrb";
            coreFlashBall.transform.SetParent(transform, false);
            coreFlashBall.transform.position = hitPointWS + hitNormalWS * 0.06f;
            coreFlashBall.transform.localScale = Vector3.one * 0.14f;
            Collider c = coreFlashBall.GetComponent<Collider>();
            if (c != null) Destroy(c);
            MeshRenderer mr = coreFlashBall.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                // Dedicated unlit cyan sphere material (avoids ElectricBoltLine ribbon uv.y band on sphere poles!)
                Shader orbSh = Shader.Find("Universal Render Pipeline/Unlit");
                if (orbSh != null)
                {
                    Material orbMat = new Material(orbSh) { name = "LightningCoreOrbMat" };
                    orbMat.SetColor("_BaseColor", new Color(1.6f, 2.8f, 5.5f, 1f));
                    ownedMaterials.Add(orbMat);
                    mr.sharedMaterial = orbMat;
                }
                else
                {
                    mr.sharedMaterial = boltMaterial;
                }
            }

            // Crackle sparks emitter
            GameObject psGo = new GameObject("LightningCrackleSparks");
            psGo.transform.SetParent(transform, false);
            psGo.transform.position = hitPointWS + hitNormalWS * 0.08f;
            crackleSparks = psGo.AddComponent<ParticleSystem>();
            var main = crackleSparks.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.48f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, 6.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.035f, 0.09f);
            main.startColor = new Color(0.65f, 1.4f, 3.2f, 1f);
            main.gravityModifier = 0.35f;
            main.maxParticles = 90;
            var em = crackleSparks.emission;
            em.rateOverTime = 24f;
            var sh = crackleSparks.shape;
            sh.shapeType = ParticleSystemShapeType.Sphere;
            sh.radius = 0.25f;
            var psr = psGo.GetComponent<ParticleSystemRenderer>();
            Shader sparkSh = Shader.Find("DigAMountain/SoftSmokeParticle");
            if (sparkSh != null)
            {
                Material sparkMat = new Material(sparkSh) { name = "LightningSparkDotMat" };
                sparkMat.SetTexture("_BaseMap", Texture2D.whiteTexture);
                sparkMat.SetColor("_BaseColor", Color.white);
                sparkMat.SetFloat("_Intensity", 3.0f);
                ownedMaterials.Add(sparkMat);
                psr.sharedMaterial = sparkMat;
            }
            else
            {
                psr.sharedMaterial = boltMaterial;
            }
        }

        private void Update()
        {
            if (!active || detonated)
                return;

            float dt = Time.deltaTime;
            elapsed += dt;
            float t = Mathf.Clamp01(elapsed / Mathf.Max(0.25f, cfg.chargeDuration));
            float spreadFrac = Mathf.Clamp(cfg.spreadPhaseFraction, 0.2f, 0.8f);
            float spreadT = Mathf.Clamp01(t / spreadFrac);
            float chargeT = Mathf.Clamp01((t - spreadFrac) / (1f - spreadFrac));

            currentSpread = Mathf.Lerp(0.15f, effectiveMaxSpread, 1f - Mathf.Pow(1f - spreadT, 2.2f));
            Vector3 hitWS = targetTransform != null ? targetTransform.TransformPoint(localHitPoint) : transform.position;

            // Update ALL surface overlay material copies (trunk + alpha-clipped leaf cards!)
            for (int mi = 0; mi < overlayMaterials.Count; mi++)
            {
                Material m = overlayMaterials[mi];
                if (m == null) continue;
                m.SetVector(PropOriginWS, hitWS);
                m.SetFloat(PropSpreadRadius, currentSpread);
                m.SetFloat(PropChargeProgress, chargeT);
                m.SetFloat(PropCoverage, isTreeTarget ? 1.0f : 0.0f);
                m.SetFloat(PropEdgeWidth, isTreeTarget ? 0.85f : 0.45f);
            }

            // Rebuild jagged flickering tendril geometry faster and faster as overload approaches!
            float jitterInterval = Mathf.Lerp(0.075f, 0.022f, t);
            if (Time.time >= nextBoltRebuild)
            {
                nextBoltRebuild = Time.time + jitterInterval;
                UpdateTendrils(spreadT, chargeT);
            }

            // Escalate lights, core orb, sparks, vibration & subtle pre-boom camera rumble
            float flicker = 0.65f + 0.35f * Mathf.Sin(Time.time * Mathf.Lerp(16f, 68f, t));
            if (overloadLight != null)
            {
                overloadLight.intensity = Mathf.Lerp(2.8f, 16f, t * t) * flicker;
                overloadLight.color = Color.Lerp(new Color(0.25f, 0.72f, 1f), new Color(0.85f, 0.96f, 1f), chargeT);
            }

            if (coreFlashBall != null)
            {
                // Pulse up then briefly contract right before BOOM!
                float orbScale = chargeT < 0.85f
                    ? Mathf.Lerp(0.12f, 0.52f, t * 0.9f) * (0.85f + 0.28f * flicker)
                    : Mathf.Lerp(0.55f, 0.16f, (chargeT - 0.85f) / 0.15f);
                coreFlashBall.transform.localScale = Vector3.one * orbScale;
            }

            if (crackleSparks != null)
            {
                var em = crackleSparks.emission;
                em.rateOverTime = Mathf.Lerp(isTreeTarget ? 28f : 18f, isTreeTarget ? 110f : 75f, t);
                var sh = crackleSparks.shape;
                if (isTreeTarget)
                {
                    sh.shapeType = ParticleSystemShapeType.Box;
                    crackleSparks.transform.position = Vector3.Lerp(hitWS, fullTargetBounds.center, spreadT);
                    sh.scale = Vector3.Lerp(Vector3.one * 0.5f, fullTargetBounds.size * 0.9f, spreadT);
                }
                else
                {
                    sh.radius = Mathf.Lerp(0.25f, Mathf.Min(2.0f, currentSpread * 0.55f), spreadT);
                }
            }

            if (canVibrate && targetTransform != null && chargeT > 0.05f)
            {
                float jAmp = 0.045f * chargeT * chargeT;
                targetTransform.localPosition = originalTargetLocalPos + Random.insideUnitSphere * jAmp;
            }

            if (chargeT > 0.25f)
                CameraShake.Shake(0.08f * chargeT, 0f);

            if (elapsed >= cfg.chargeDuration)
                Detonate();
        }

        private void UpdateTendrils(float spreadT, float chargeT)
        {
            float jitterAmp = Mathf.Lerp(0.035f, 0.11f, chargeT);
            Color glowCol = Color.Lerp(new Color(0.35f, 1.6f, 4.8f, 1f), new Color(2.4f, 3.6f, 6.2f, 1f), chargeT);
            float pulse = 0.8f + 0.55f * Random.value;

            for (int ti = 0; ti < tendrils.Count; ti++)
            {
                Tendril td = tendrils[ti];
                if (td.line == null) continue;

                float reach = Mathf.Clamp01(spreadT / Mathf.Max(0.2f, td.lengthBias));
                if (td.isBranch)
                    reach = Mathf.Clamp01((spreadT - 0.22f) / 0.65f);

                // Leave sporadic flickering gaps so it feels truly electric & unstable
                bool visible = reach > 0.05f && (chargeT > 0.5f || Random.value > 0.12f);
                td.line.enabled = visible;
                if (!visible) continue;

                int maxCount = Mathf.Clamp(Mathf.CeilToInt(td.fullPoints.Length * reach), 2, td.fullPoints.Length);
                for (int p = 0; p < maxCount; p++)
                {
                    Vector3 pt = td.fullPoints[p];
                    if (p > 0)
                        pt += Random.insideUnitSphere * jitterAmp;
                    td.drawPoints[p] = pt;
                }

                td.line.positionCount = maxCount;
                for (int p = 0; p < maxCount; p++)
                    td.line.SetPosition(p, td.drawPoints[p]);

                float wScale = Mathf.Lerp(0.85f, 1.65f, chargeT) * pulse * (isTreeTarget ? 1.55f : 1.0f);
                td.line.startWidth = (td.isBranch ? 0.032f : 0.058f) * wScale;
                td.line.endWidth = (td.isBranch ? 0.006f : 0.014f) * wScale;
                td.line.startColor = glowCol * 1.4f;
                td.line.endColor = glowCol * 0.6f;
            }
        }

        private void Detonate()
        {
            if (detonated) return;
            detonated = true;

            if (canVibrate && targetTransform != null)
                targetTransform.localPosition = originalTargetLocalPos;

            Vector3 boomPos = targetTransform != null ? targetTransform.TransformPoint(localHitPoint) : transform.position;
            Vector3 boomNormal = targetTransform != null ? targetTransform.TransformDirection(localHitNormal).normalized : Vector3.up;

            // Cleanup visual spread before spawning explosion
            CleanupFX();

            // 1. One-shot Big Explosion prefab (forces looping=false so it NEVER repeats!) + flash + strong shake!
            if (cfg.bigExplosionPrefab != null)
                LaserWeaponController.SpawnOneShotExplosion(cfg.bigExplosionPrefab, boomPos, boomNormal, Mathf.Max(0.25f, cfg.explosionScale));
            SpawnFlashLight(boomPos + boomNormal * 0.5f, new Color(0.55f, 0.85f, 1.0f), 42f, cfg.blastRadius * 3f, 0.45f);
            CameraShake.Shake(0.85f, 0f);

            // 2. Carve ragged multi-scoop crater on MineableTerrain!
            CarveCrater(boomPos, boomNormal, cfg.craterRadius);

            // 2b. Chain-trigger C4 and ANY other explosive caught in the Blue Lightning big explosion!
            LaserExplosiveTrigger.TryTriggerInRadius(boomPos, cfg.blastRadius, cfg.hitLayers, LaserFireMode.BlueLightning, exclude: this);

            // 3. Break & dissolve nearby trees using existing C4 TreeDissolve shader!
            HashSet<GameObject> felledRoots = new HashSet<GameObject>();
            Collider[] cols = Physics.OverlapSphere(boomPos, Mathf.Max(cfg.blastRadius, cfg.treeFellRadius), cfg.hitLayers, QueryTriggerInteraction.Ignore);
            HashSet<Rigidbody> pushedBodies = new HashSet<Rigidbody>();
            HashSet<IDamageable> damaged = new HashSet<IDamageable>();

            for (int i = 0; i < cols.Length; i++)
            {
                Collider c = cols[i];
                if (c == null) continue;

                float dist = Vector3.Distance(boomPos, c.ClosestPoint(boomPos));
                if (dist <= cfg.treeFellRadius && LaserTreeCutter.CanCutCollider(c, out GameObject treeRoot) && felledRoots.Add(treeRoot))
                {
                    LaserTreeCutter.BreakTreeWithDissolve(
                        treeRoot,
                        boomPos,
                        6.8f,
                        cfg.treeFellRadius,
                        AnimationCurve.EaseInOut(0f, 0f, 1f, 1f),
                        new Color(0.3f, 0.6f, 0.2f),
                        electricBlue: true);
                }

                if (dist <= cfg.blastRadius)
                {
                    IDamageable dmg = c.GetComponentInParent<IDamageable>();
                    if (dmg != null && damaged.Add(dmg))
                    {
                        float f = Mathf.Clamp01(1f - dist / Mathf.Max(0.1f, cfg.blastRadius));
                        dmg.TakeDamage(cfg.damage * Mathf.Lerp(0.3f, 1f, f), boomPos);
                    }

                    Rigidbody rb = c.attachedRigidbody;
                    if (rb != null && !rb.isKinematic && pushedBodies.Add(rb))
                    {
                        float falloff = Mathf.Clamp01(1f - dist / Mathf.Max(0.1f, cfg.blastRadius));
                        falloff *= falloff;
                        Vector3 dir = ((rb.worldCenterOfMass - boomPos).normalized + Vector3.up * 0.4f).normalized;
                        float speed = Mathf.Min(cfg.blastImpulse * falloff / Mathf.Max(0.5f, rb.mass), 22f);
                        if (FallenTreeStabilizer.IsFallenTreeBody(rb))
                        {
                            rb.AddForce(dir * (speed * 0.35f), ForceMode.VelocityChange);
                        }
                        else
                        {
                            rb.AddForce(dir * speed, ForceMode.VelocityChange);
                            rb.AddTorque(Random.insideUnitSphere * speed * 0.6f, ForceMode.VelocityChange);
                        }
                    }
                }
            }

            if (isStaticOrTerrain)
                Destroy(gameObject);
            else
                Destroy(this);
        }

        private void CarveCrater(Vector3 point, Vector3 normal, float radius)
        {
            if (radius <= 0.05f) return;
            HashSet<MineableTerrain> terrains = new HashSet<MineableTerrain>();
            foreach (Collider hit in Physics.OverlapSphere(point, radius * 1.15f, cfg.hitLayers, QueryTriggerInteraction.Ignore))
            {
                MineableTerrain mt = hit.GetComponentInParent<MineableTerrain>();
                if (mt != null && mt.isActiveAndEnabled)
                    terrains.Add(mt);
            }
            if (terrains.Count == 0) return;

            Vector3 right = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
            Vector3 fwd = Vector3.Cross(right, normal);
            float depth = radius * 0.52f;

            void Scoop(float dist, float ang, float size, float scoopDepth)
            {
                Vector3 side = right * Mathf.Cos(ang) + fwd * Mathf.Sin(ang);
                Vector3 center = point + side * dist + normal * (size - scoopDepth);
                foreach (MineableTerrain t in terrains)
                    t.Dig(center, size);
            }

            Scoop(0f, 0f, radius * 0.68f, depth);
            for (int i = 0; i < 6; i++)
            {
                float ang = (i + Random.Range(-0.2f, 0.2f)) * Mathf.PI * 2f / 6f;
                Scoop(radius * Random.Range(0.38f, 0.56f), ang, radius * Random.Range(0.42f, 0.54f), depth * 0.72f);
            }
        }

        private static void SpawnFlashLight(Vector3 pos, Color col, float intensity, float range, float duration)
        {
            GameObject go = new GameObject("LightningBoomFlash");
            go.transform.position = pos;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.intensity = intensity;
            l.range = range;
            var fader = go.AddComponent<TransientFlashLight>();
            fader.Begin(l, intensity, duration);
        }

        private static float PseudoSigned(int n)
        {
            n = (n << 13) ^ n;
            return 1f - ((n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff) / 1073741824f;
        }

        private void CleanupFX()
        {
            for (int i = 0; i < tendrils.Count; i++)
                if (tendrils[i].line != null) Destroy(tendrils[i].line.gameObject);
            tendrils.Clear();

            for (int i = 0; i < spawnedOverlays.Count; i++)
                if (spawnedOverlays[i] != null) Destroy(spawnedOverlays[i]);
            spawnedOverlays.Clear();

            if (overloadLight != null) { Destroy(overloadLight.gameObject); overloadLight = null; }
            if (coreFlashBall != null) { Destroy(coreFlashBall); coreFlashBall = null; }
            if (crackleSparks != null) { Destroy(crackleSparks.gameObject); crackleSparks = null; }
        }

        private void OnDestroy()
        {
            CleanupFX();
            overlayMaterials.Clear();
            for (int i = 0; i < ownedMaterials.Count; i++)
                if (ownedMaterials[i] != null) Destroy(ownedMaterials[i]);
            ownedMaterials.Clear();
        }
    }

    public sealed class TransientFlashLight : MonoBehaviour
    {
        private Light targetLight;
        private float startIntensity;
        private float duration;
        private float elapsed;

        public void Begin(Light l, float intensity, float dur)
        {
            targetLight = l;
            startIntensity = intensity;
            duration = Mathf.Max(0.05f, dur);
        }

        private void Update()
        {
            if (targetLight == null) { Destroy(gameObject); return; }
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            targetLight.intensity = startIntensity * (1f - t) * (1f - t);
            if (t >= 1f) Destroy(gameObject);
        }
    }
}
