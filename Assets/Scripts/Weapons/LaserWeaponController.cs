using System.Collections.Generic;
using UnityEngine;
using StylizedLasers;
using DigAMountain.Items;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DigAMountain.Weapons
{
    public enum LaserFireMode
    {
        Pink = 0,
        Yellow = 1,
        BlueLightning = 2
    }

    /// <summary>
    /// Controls the Apex-V Photonic Carbine's 3 stylized laser modes when equipped:
    ///   - Default mode: Pink (continuous automatic beam; digs MineableTerrain; cuts trees at exact hit & sweep shape using TreeGradientFade)
    ///   - E: cycle laser (Pink -> Yellow -> Blue Lightning -> Pink)
    ///   - Q: drop weapon cleanly via CubeMiningController
    ///   - Left Click:
    ///       * Pink: hold for continuous beam
    ///       * Yellow: semi-auto click (cooldown); spawns blast prefab + damages terrain + breaks trees using TreeDissolve
    ///       * Blue Lightning: semi-auto click (bigger cooldown); spreads crawling surface lightning -> charge-up -> big explosion
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LaserWeaponController : MonoBehaviour
    {
        [Header("Laser VFX Prefabs (3-part StylizedLasers)")]
        [SerializeField] private GameObject pinkLaserPrefab;
        [SerializeField] private GameObject yellowLaserPrefab;
        [SerializeField] private GameObject blueLightningLaserPrefab;
        [SerializeField] private LaserQualityTier laserQuality = LaserQualityTier.High;

        [Header("Muzzle & Aiming")]
        [SerializeField] private Transform muzzlePoint;
        [SerializeField, Min(1f)] private float maxRange = 55f;
        [SerializeField] private LayerMask hitLayers = ~0;
        [SerializeField] private float viewmodelMuzzleDepth = 0.78f;

        [Header("Nozzle & Beam Visual Scaling (keeps blob inside gun nozzle!)")]
        [SerializeField, Range(0.02f, 0.5f)] private float muzzleVfxScale = 0.042f;
        [SerializeField, Range(0.08f, 1f)] private float beamWidthScale = 0.22f;
        [SerializeField, Range(0.1f, 1f)] private float impactVfxScale = 0.42f;

        [Header("Controls")]
        [SerializeField] private LaserFireMode defaultMode = LaserFireMode.Pink;
        [SerializeField] private bool showModeHUD = true;

        [Header("Pink Laser (Continuous Automatic)")]
        [SerializeField, Min(0.02f)] private float pinkTerrainDigInterval = 0.09f;
        [SerializeField, Min(0.05f)] private float pinkTerrainDigRadius = 0.36f;
        [SerializeField, Min(0.15f)] private float pinkTreeCutSeconds = 0.72f;
        [SerializeField, Min(0f)] private float pinkDamagePerSecond = 45f;

        [Header("Yellow Laser (Semi-Auto Bullet Bolt + Blast)")]
        [SerializeField] private GameObject yellowBlastPrefab;
        [SerializeField, Min(10f)] private float yellowBoltSpeed = 75f;
        [SerializeField, Min(0.1f)] private float yellowBlastScale = 1.15f;
        [SerializeField, Min(0.1f)] private float yellowCooldown = 0.75f;
        [SerializeField, Min(0.02f)] private float yellowMuzzleFlashDuration = 0.09f;
        [SerializeField, Min(0.2f)] private float yellowCraterRadius = 1.15f;
        [SerializeField, Min(0.5f)] private float yellowTreeFellRadius = 3.2f;
        [SerializeField, Min(0.5f)] private float yellowBlastRadius = 4.5f;
        [SerializeField, Min(0f)] private float yellowBlastImpulse = 900f;
        [SerializeField, Min(0f)] private float yellowDamage = 90f;
        [SerializeField] private AnimationCurve treeDissolveCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
        [SerializeField] private Color treeDissolveLeafColor = new Color(0.3f, 0.6f, 0.2f);

        [Header("Blue Lightning Laser (Semi-Auto Spread -> Boom)")]
        [SerializeField] private GameObject blueBigExplosionPrefab;
        [SerializeField, Min(0.2f)] private float blueExplosionScale = 2.0f;
        [SerializeField, Min(0.5f)] private float blueCooldown = 2.5f;
        [SerializeField, Min(0.05f)] private float blueBeamDuration = 0.32f;
        [SerializeField, Min(0.6f)] private float blueChargeDuration = 2.4f;
        [SerializeField, Range(0.25f, 0.75f)] private float blueSpreadPhaseFraction = 0.52f;
        [SerializeField, Min(0.8f)] private float blueMaxSpreadRadius = 4.2f;
        [SerializeField, Min(0.4f)] private float blueCraterRadius = 2.35f;
        [SerializeField, Min(1f)] private float blueTreeFellRadius = 5.5f;
        [SerializeField, Min(1f)] private float blueBlastRadius = 8.5f;
        [SerializeField, Min(0f)] private float blueBlastImpulse = 1900f;
        [SerializeField, Min(0f)] private float blueDamage = 180f;

        private CubeMiningController miningController;
        private Camera mainCam;
        private Camera viewmodelCam;

        private LaserFireMode activeMode;
        private StylizedLaserController[] beamInstances = new StylizedLaserController[3];
        private StylizedLaserController activeBeam;
        private Transform beamHolder;

        private float nextYellowTime;
        private float nextBlueTime;
        private float nextPinkDigTime;
        private float pulseRemaining;
        private Vector3 pulseAimTarget;
        private bool pulseActive;
        private bool armedInWorld;
        private bool suppressUntilRelease = true;

        private GUIStyle hudTitleStyle;
        private GUIStyle hudSubStyle;

        public LaserFireMode ActiveMode => activeMode;

        private void Awake()
        {
            activeMode = defaultMode;
            if (muzzlePoint == null)
            {
                WeaponIKAnchors anchors = GetComponent<WeaponIKAnchors>();
                if (anchors != null && anchors.muzzlePoint != null)
                    muzzlePoint = anchors.muzzlePoint;
                else
                    muzzlePoint = transform.Find("MuzzlePoint");
            }
        }

        private void Start()
        {
            miningController = FindAnyObjectByType<CubeMiningController>();
            mainCam = miningController != null && miningController.playerCamera != null
                ? miningController.playerCamera
                : Camera.main;

            if (mainCam != null)
            {
                Transform vmT = mainCam.transform.Find("ViewmodelCamera");
                if (vmT != null) viewmodelCam = vmT.GetComponent<Camera>();
            }

            // Only activate beam holder when actually equipped as held weapon (never on world pickup prefab)
            armedInWorld = GetComponentInParent<ToolPickup>() == null && mainCam != null && transform.IsChildOf(mainCam.transform);
            if (armedInWorld)
            {
                EnsureBeamInstances();
                SelectMode(defaultMode, true);
            }
        }

        private void OnEnable()
        {
            suppressUntilRelease = true;
        }

        private void EnsureBeamInstances()
        {
            if (beamHolder != null)
                return;

            // Keep beams in world space on Default layer 0 so they clip against world depth properly!
            GameObject holder = new GameObject("ApexV_LaserBeams");
            holder.layer = 0;
            beamHolder = holder.transform;

            beamInstances[0] = SpawnBeam(pinkLaserPrefab, "PinkBeam");
            beamInstances[1] = SpawnBeam(yellowLaserPrefab, "YellowBeam");
            beamInstances[2] = SpawnBeam(blueLightningLaserPrefab, "BlueLightningBeam");
        }

        private StylizedLaserController SpawnBeam(GameObject prefab, string name)
        {
            if (prefab == null)
                return null;

            GameObject go = Instantiate(prefab, beamHolder);
            go.name = name;
            SetLayerRecursively(go.transform, 0);

            StylizedLaserController ctrl = go.GetComponent<StylizedLaserController>();
            if (ctrl != null)
            {
                ctrl.autoPlayOnStart = false;
                ctrl.isFiring = false;
                ctrl.enableRaycast = true;
                ctrl.maxLength = maxRange;
                ctrl.hitLayers = hitLayers;
                ctrl.baseWidth *= beamWidthScale;
                ctrl.arcAmplitude *= beamWidthScale * 1.4f;
                ctrl.baseMuzzleLightIntensity *= 0.35f;
                ctrl.baseImpactLightIntensity *= 0.65f;
                ScaleParticleGroup(ctrl.muzzleParticles, muzzleVfxScale);
                ScaleParticleGroup(ctrl.beamParticles, beamWidthScale * 1.35f);
                ScaleParticleGroup(ctrl.impactParticles, impactVfxScale);
                ScaleTransformList(ctrl.spinningMuzzleRings, muzzleVfxScale * 1.2f);
                ScaleTransformList(ctrl.spinningImpactRings, impactVfxScale);
                ctrl.SetQualityTier(laserQuality);
            }
            go.SetActive(false);
            return ctrl;
        }

        private static void ScaleParticleGroup(ParticleSystem[] group, float scale)
        {
            if (group == null) return;
            for (int i = 0; i < group.Length; i++)
            {
                ParticleSystem ps = group[i];
                if (ps == null) continue;
                var main = ps.main;
                main.startSize = ScaleCurve(main.startSize, scale);
                main.startSpeed = ScaleCurve(main.startSpeed, scale);

                var sh = ps.shape;
                sh.radius *= scale;
                sh.scale *= scale;
            }
        }

        private static ParticleSystem.MinMaxCurve ScaleCurve(ParticleSystem.MinMaxCurve c, float scale)
        {
            // NEVER scale both constant and constantMax (they alias the same field when mode == Constant!)
            switch (c.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    c.constant *= scale;
                    break;
                case ParticleSystemCurveMode.TwoConstants:
                    c.constantMin *= scale;
                    c.constantMax *= scale;
                    break;
                case ParticleSystemCurveMode.Curve:
                case ParticleSystemCurveMode.TwoCurves:
                    c.curveMultiplier *= scale;
                    break;
            }
            return c;
        }

        private static void ScaleTransformList(Transform[] list, float scale)
        {
            if (list == null) return;
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i] != null)
                    list[i].localScale *= scale;
            }
        }

        /// <summary>
        /// Spawns ANY explosion prefab strictly ONCE (forces looping=false on all child ParticleSystems
        /// so ParticlePack demo explosions never replay repeatedly) and destroys it cleanly when finished.
        /// </summary>
        public static GameObject SpawnOneShotExplosion(GameObject prefab, Vector3 position, Vector3 normal, float scale)
        {
            if (prefab == null) return null;
            Quaternion rot = Quaternion.FromToRotation(Vector3.up, normal) * prefab.transform.rotation;
            GameObject fx = Instantiate(prefab, position, rot);
            float safeScale = Mathf.Max(0.1f, scale);
            fx.transform.localScale *= safeScale;

            float maxLife = 1.5f;
            ParticleSystem[] systems = fx.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem ps = systems[i];
                if (ps == null) continue;
                var main = ps.main;
                main.loop = false;
                main.stopAction = ParticleSystemStopAction.None;
                if (!Mathf.Approximately(safeScale, 1f))
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;

                float life = main.duration + (main.startLifetime.mode == ParticleSystemCurveMode.TwoConstants
                    ? main.startLifetime.constantMax
                    : main.startLifetime.constant);
                if (life > maxLife) maxLife = life;
                ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                ps.Play(false);
            }

            Destroy(fx, Mathf.Clamp(maxLife + 0.35f, 1.0f, 10.0f));
            return fx;
        }

        public void SelectMode(LaserFireMode mode, bool silent = false)
        {
            activeMode = mode;
            pulseActive = false;
            pulseRemaining = 0f;

            for (int i = 0; i < beamInstances.Length; i++)
            {
                StylizedLaserController b = beamInstances[i];
                if (b == null) continue;
                b.SetActiveLaser(false);
                b.gameObject.SetActive(false);
            }

            activeBeam = beamInstances[(int)activeMode];
            if (activeBeam != null)
                activeBeam.gameObject.SetActive(true);
        }

        public void CycleLaserMode()
        {
            int next = ((int)activeMode + 1) % 3;
            SelectMode((LaserFireMode)next, false);
        }

        private void Update()
        {
            if (!armedInWorld || mainCam == null)
                return;

            // 1. Read Q (drop) & E (cycle laser) & LMB (fire)
            ReadInputs(out bool dropPressed, out bool cyclePressed, out bool firePressed, out bool fireHeld);

            if (dropPressed)
            {
                if (miningController != null)
                    miningController.DropEquippedTool();
                return;
            }

            if (cyclePressed)
            {
                CycleLaserMode();
            }

            if (suppressUntilRelease || (miningController != null && miningController.IsAttackSuppressed))
            {
                if (!fireHeld)
                    suppressUntilRelease = false;
                StopContinuousBeam();
                UpdatePulseDecay();
                return;
            }

            switch (activeMode)
            {
                case LaserFireMode.Pink:
                    UpdatePinkLaser(fireHeld);
                    break;
                case LaserFireMode.Yellow:
                    if (firePressed) TryFireYellowLaser();
                    UpdatePulseDecay();
                    break;
                case LaserFireMode.BlueLightning:
                    if (firePressed) TryFireBlueLightningLaser();
                    UpdatePulseDecay();
                    break;
            }
        }

        private void UpdatePinkLaser(bool fireHeld)
        {
            if (!fireHeld)
            {
                StopContinuousBeam();
                return;
            }

            Ray aimRay = mainCam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            bool didHit = Physics.Raycast(aimRay, out RaycastHit hit, maxRange, hitLayers, QueryTriggerInteraction.Ignore);
            Vector3 targetWS = didHit ? hit.point : aimRay.GetPoint(maxRange);

            OrientActiveBeam(targetWS, true);

            if (!didHit || hit.collider == null)
                return;

            float dt = Time.deltaTime;

            // 1. Mineable terrain continuous destruction
            MineableTerrain mt = hit.collider.GetComponentInParent<MineableTerrain>();
            if (mt != null && mt.isActiveAndEnabled && Time.time >= nextPinkDigTime)
            {
                nextPinkDigTime = Time.time + pinkTerrainDigInterval;
                Vector3 digPos = hit.point - hit.normal * (pinkTerrainDigRadius * 0.42f);
                mt.Dig(digPos, pinkTerrainDigRadius);
            }

            // 2. Exact laser-hit & sweep-shape dynamic mesh tree cutter (fades with TreeGradientFade!)
            if (LaserTreeCutter.CanCutCollider(hit.collider, out GameObject treeRoot))
            {
                LaserTreeCutter cutter = LaserTreeCutter.GetOrAdd(treeRoot);
                cutter.Configure(pinkTreeCutSeconds);
                cutter.AdvanceLaserCut(dt, hit.point, aimRay.direction, hit.normal);
            }

            // 3. Universal explosive trigger (C4, ILaserExplosive, LaserExplosiveHook, active Lightning overload!)
            LaserExplosiveTrigger.TryTriggerCollider(hit.collider, hit.point, hit.normal, LaserFireMode.Pink);

            // 4. Damageable props
            IDamageable dmg = hit.collider.GetComponentInParent<IDamageable>();
            if (dmg != null)
                dmg.TakeDamage(pinkDamagePerSecond * dt, hit.point);
        }

        private void TryFireYellowLaser()
        {
            if (Time.time < nextYellowTime)
                return;

            nextYellowTime = Time.time + yellowCooldown;

            Ray aimRay = mainCam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            bool didHit = Physics.Raycast(aimRay, out RaycastHit aimHit, maxRange, hitLayers, QueryTriggerInteraction.Ignore);
            Vector3 targetPoint = didHit ? aimHit.point : aimRay.GetPoint(maxRange);

            Vector3 spawnPos = GetAlignedWorldMuzzle();
            Vector3 boltDir = (targetPoint - spawnPos).normalized;

            // Crisp tight nozzle flash + fast bullet projectile (NO beam line, NO floating impact blob!)
            LaserBoltProjectile.SpawnMuzzleFlash(spawnPos, yellowMuzzleFlashDuration);
            CameraShake.Shake(0.22f, 0f);

            // Launch real fast yellow bullet bolt — explosion & destruction happen ON IMPACT!
            LaserBoltProjectile.Spawn(spawnPos, boltDir, yellowBoltSpeed, maxRange + 5f, hitLayers, OnYellowBoltImpact);
        }

        private void OnYellowBoltImpact(RaycastHit hit)
        {
            Vector3 hitPoint = hit.point;
            Vector3 hitNormal = hit.normal;
            CameraShake.Shake(0.32f, 0f);

            // 1. Summon Inspector-assignable blast prefab ONCE (never loops!)
            if (yellowBlastPrefab != null)
                SpawnOneShotExplosion(yellowBlastPrefab, hitPoint, hitNormal, yellowBlastScale);

            // 2. Crater mineable terrain
            CarveBlastCrater(hitPoint, hitNormal, yellowCraterRadius);

            // 3. Trigger C4 and ANY other explosive directly hit or caught in Yellow blast radius!
            LaserExplosiveTrigger.TryTriggerCollider(hit.collider, hitPoint, hitNormal, LaserFireMode.Yellow);
            LaserExplosiveTrigger.TryTriggerInRadius(hitPoint, yellowBlastRadius, hitLayers, LaserFireMode.Yellow);

            // 4. Break trees using TreeDissolve shader (like C4!) + radial blast impulse + damage
            Collider[] cols = Physics.OverlapSphere(hitPoint, Mathf.Max(yellowBlastRadius, yellowTreeFellRadius), hitLayers, QueryTriggerInteraction.Ignore);
            HashSet<GameObject> doneTrees = new HashSet<GameObject>();
            HashSet<Rigidbody> pushed = new HashSet<Rigidbody>();
            HashSet<IDamageable> damaged = new HashSet<IDamageable>();

            for (int i = 0; i < cols.Length; i++)
            {
                Collider c = cols[i];
                if (c == null) continue;

                float dist = Vector3.Distance(hitPoint, c.ClosestPoint(hitPoint));
                if (dist <= yellowTreeFellRadius && LaserTreeCutter.CanCutCollider(c, out GameObject treeRoot) && doneTrees.Add(treeRoot))
                {
                    LaserTreeCutter.BreakTreeWithDissolve(treeRoot, hitPoint, 5.2f, yellowTreeFellRadius, treeDissolveCurve, treeDissolveLeafColor);
                }

                if (dist <= yellowBlastRadius)
                {
                    IDamageable dmg = c.GetComponentInParent<IDamageable>();
                    if (dmg != null && damaged.Add(dmg))
                    {
                        float f = Mathf.Clamp01(1f - dist / Mathf.Max(0.1f, yellowBlastRadius));
                        dmg.TakeDamage(yellowDamage * Mathf.Lerp(0.35f, 1f, f), hitPoint);
                    }

                    Rigidbody rb = c.attachedRigidbody;
                    if (rb != null && !rb.isKinematic && pushed.Add(rb))
                    {
                        float falloff = Mathf.Clamp01(1f - dist / Mathf.Max(0.1f, yellowBlastRadius));
                        falloff *= falloff;
                        Vector3 dir = ((rb.worldCenterOfMass - hitPoint).normalized + Vector3.up * 0.35f).normalized;
                        rb.AddForce(dir * Mathf.Min(yellowBlastImpulse * falloff / Mathf.Max(0.5f, rb.mass), 16f), ForceMode.VelocityChange);
                    }
                }
            }
        }

        private void TryFireBlueLightningLaser()
        {
            if (Time.time < nextBlueTime)
                return;

            nextBlueTime = Time.time + blueCooldown;

            Ray aimRay = mainCam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            bool didHit = Physics.Raycast(aimRay, out RaycastHit hit, maxRange, hitLayers, QueryTriggerInteraction.Ignore);
            Vector3 hitPoint = didHit ? hit.point : aimRay.GetPoint(maxRange);
            Vector3 hitNormal = didHit ? hit.normal : -aimRay.direction;

            TriggerPulse(hitPoint, blueBeamDuration);
            CameraShake.Shake(0.38f, 0f);

            if (!didHit || hit.collider == null)
                return;

            // Trigger C4 and ANY other explosive hit directly by the Blue Lightning beam!
            if (LaserExplosiveTrigger.TryTriggerCollider(hit.collider, hitPoint, hitNormal, LaserFireMode.BlueLightning))
                return;

            // Attach spreading surface lightning -> charge-up -> BIG explosion!
            LightningOverloadEffect.Config cfg = new LightningOverloadEffect.Config
            {
                bigExplosionPrefab = blueBigExplosionPrefab,
                explosionScale = blueExplosionScale,
                chargeDuration = blueChargeDuration,
                spreadPhaseFraction = blueSpreadPhaseFraction,
                maxSpreadRadius = blueMaxSpreadRadius,
                craterRadius = blueCraterRadius,
                blastRadius = blueBlastRadius,
                blastImpulse = blueBlastImpulse,
                damage = blueDamage,
                treeFellRadius = blueTreeFellRadius,
                hitLayers = hitLayers
            };
            LightningOverloadEffect.SpawnOrBoost(hit.collider, hitPoint, hitNormal, cfg);
        }

        private void CarveBlastCrater(Vector3 point, Vector3 normal, float radius)
        {
            if (radius <= 0.05f) return;
            HashSet<MineableTerrain> terrains = new HashSet<MineableTerrain>();
            foreach (Collider hit in Physics.OverlapSphere(point, radius * 1.1f, hitLayers, QueryTriggerInteraction.Ignore))
            {
                MineableTerrain mt = hit.GetComponentInParent<MineableTerrain>();
                if (mt != null && mt.isActiveAndEnabled)
                    terrains.Add(mt);
            }
            if (terrains.Count == 0) return;

            Vector3 right = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
            Vector3 fwd = Vector3.Cross(right, normal);
            float depth = radius * 0.45f;

            void Scoop(float dist, float ang, float size, float scoopDepth)
            {
                Vector3 side = right * Mathf.Cos(ang) + fwd * Mathf.Sin(ang);
                Vector3 center = point + side * dist + normal * (size - scoopDepth);
                foreach (MineableTerrain t in terrains)
                    t.Dig(center, size);
            }

            Scoop(0f, 0f, radius * 0.65f, depth);
            for (int i = 0; i < 4; i++)
            {
                float ang = i * Mathf.PI * 0.5f + Random.Range(-0.25f, 0.25f);
                Scoop(radius * 0.42f, ang, radius * 0.46f, depth * 0.68f);
            }
        }

        private void TriggerPulse(Vector3 aimTargetWS, float duration)
        {
            pulseActive = true;
            pulseRemaining = Mathf.Max(0.05f, duration);
            pulseAimTarget = aimTargetWS;
            OrientActiveBeam(pulseAimTarget, true);
        }

        private void UpdatePulseDecay()
        {
            if (!pulseActive)
                return;

            pulseRemaining -= Time.deltaTime;
            if (pulseRemaining <= 0f)
            {
                pulseActive = false;
                StopContinuousBeam();
                return;
            }
            OrientActiveBeam(pulseAimTarget, true);
        }

        private void StopContinuousBeam()
        {
            if (activeBeam != null)
                activeBeam.SetActiveLaser(false);
        }

        private void OrientActiveBeam(Vector3 targetWS, bool firing)
        {
            if (activeBeam == null)
                return;

            // Project ViewmodelCamera's muzzle screen position cleanly into MainCamera world space so the beam
            // visually starts dead-center inside the gun lens across ALL gameplay FOVs (40/60/90/etc.)!
            Vector3 worldMuzzle = GetAlignedWorldMuzzle();
            Vector3 delta = targetWS - worldMuzzle;
            Vector3 dir = delta.sqrMagnitude > 0.0001f ? delta.normalized : mainCam.transform.forward;

            activeBeam.transform.SetPositionAndRotation(worldMuzzle, Quaternion.LookRotation(dir));
            activeBeam.maxLength = Mathf.Clamp(delta.magnitude + 0.5f, 0.5f, maxRange);
            activeBeam.SetActiveLaser(firing);
        }

        private Vector3 GetAlignedWorldMuzzle()
        {
            if (muzzlePoint == null || mainCam == null)
                return mainCam != null ? mainCam.transform.position + mainCam.transform.forward * 0.6f : transform.position;

            if (viewmodelCam != null)
            {
                Vector3 vp = viewmodelCam.WorldToViewportPoint(muzzlePoint.position);
                if (vp.z > 0.01f)
                    return mainCam.ViewportToWorldPoint(new Vector3(vp.x, vp.y, viewmodelMuzzleDepth));
            }
            return muzzlePoint.position;
        }

        private static void ReadInputs(out bool dropPressed, out bool cyclePressed, out bool firePressed, out bool fireHeld)
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            Mouse ms = Mouse.current;
            dropPressed = kb != null && kb.qKey.wasPressedThisFrame;
            cyclePressed = kb != null && kb.eKey.wasPressedThisFrame;
            firePressed = ms != null && ms.leftButton.wasPressedThisFrame;
            fireHeld = ms != null && ms.leftButton.isPressed;
#else
            dropPressed = Input.GetKeyDown(KeyCode.Q);
            cyclePressed = Input.GetKeyDown(KeyCode.E);
            firePressed = Input.GetMouseButtonDown(0);
            fireHeld = Input.GetMouseButton(0);
#endif
        }

        private void OnGUI()
        {
            if (!showModeHUD || !armedInWorld)
                return;

            if (hudTitleStyle == null)
            {
                hudTitleStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 14,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleRight
                };
                hudSubStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 11,
                    alignment = TextAnchor.MiddleRight,
                    normal = { textColor = new Color(0.86f, 0.88f, 0.94f, 0.9f) }
                };
            }

            string label;
            Color accent;
            float cdFrac = 0f;
            string fireHint;

            switch (activeMode)
            {
                case LaserFireMode.Pink:
                    label = "PINK PLASMA  [AUTO]";
                    accent = new Color(1.0f, 0.35f, 0.88f);
                    fireHint = "LMB Hold: Cut Tree / Dig  |  E: Switch  |  Q: Drop";
                    break;
                case LaserFireMode.Yellow:
                    label = "YELLOW BLAST  [SEMI]";
                    accent = new Color(1.0f, 0.72f, 0.2f);
                    cdFrac = Mathf.Clamp01((nextYellowTime - Time.time) / Mathf.Max(0.01f, yellowCooldown));
                    fireHint = cdFrac > 0.01f ? $"Recharging...  {(nextYellowTime - Time.time):F1}s" : "LMB Click: Blast / Dissolve Tree  |  E: Switch  |  Q: Drop";
                    break;
                default:
                    label = "BLUE LIGHTNING  [HEAVY]";
                    accent = new Color(0.32f, 0.78f, 1.0f);
                    cdFrac = Mathf.Clamp01((nextBlueTime - Time.time) / Mathf.Max(0.01f, blueCooldown));
                    fireHint = cdFrac > 0.01f ? $"Overcharging...  {(nextBlueTime - Time.time):F1}s" : "LMB Click: Spread Overload Boom  |  E: Switch  |  Q: Drop";
                    break;
            }

            float w = 310f;
            float h = 50f;
            Rect box = new Rect(Screen.width - w - 22f, Screen.height - h - 22f, w, h);

            Color prev = GUI.color;
            GUI.color = new Color(0.04f, 0.05f, 0.08f, 0.68f);
            GUI.Box(box, GUIContent.none);

            GUI.color = accent;
            GUI.DrawTexture(new Rect(box.x + 10f, box.y + box.height - 6f, (box.width - 20f) * (1f - cdFrac), 3f), Texture2D.whiteTexture);

            hudTitleStyle.normal.textColor = accent;
            GUI.color = Color.white;
            GUI.Label(new Rect(box.x, box.y + 4f, box.width - 12f, 20f), label, hudTitleStyle);
            GUI.Label(new Rect(box.x, box.y + 23f, box.width - 12f, 18f), fireHint, hudSubStyle);
            GUI.color = prev;
        }

        private void OnDestroy()
        {
            if (beamHolder != null)
                Destroy(beamHolder.gameObject);
        }

        private static void SetLayerRecursively(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            for (int i = 0; i < root.childCount; i++)
                SetLayerRecursively(root.GetChild(i), layer);
        }
    }
}
