using StarterAssets;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[DefaultExecutionOrder(-1000)]
[DisallowMultipleComponent]
public sealed class JackhammerPlayerController : MonoBehaviour
{
    [SerializeField] private Camera playerCamera;
    [SerializeField] private LayerMask interactionLayers = ~0;

    private const float PickupDistance = 2.5f;

    private FirstPersonController firstPersonController;
    private CubeMiningController legacyMiningController;
    private Transform legacyToolHolder;
    private Transform jackhammerHolder;
    private Transform heldModel;
    private Transform chiselTip;
    private JackhammerHeldModel heldModelSetup;
    private Transform gripSection;
    private Transform mainHousing;
    private Transform lowerAssembly;
    private Transform chiselAssembly;
    private JackhammerData heldData;
    private JackhammerPickup targetedPickup;
    private ToolPickup targetedOtherTool;
    private RaycastHit targetHit;
    private bool hasTargetHit;
    private bool legacyControllerWasEnabled;
    private bool disabledLegacyController;
    private bool awaitButtonRelease;
    private float batteryRemaining;
    private float motorLevel;
    private float impactPhase;
    private float batchTimer;
    private float accumulatedImpactPower;
    private int accumulatedImpactCount;
    private float recoilStrength;
    private float recoilElapsed;
    private float impactShakeStrength;
    private float impactShakeElapsed;
    private float animationPhase;
    private Vector3 modelBasePosition;
    private Quaternion modelBaseRotation;
    private Vector3 modelBaseScale;
    private PartRestPose gripRestPose;
    private PartRestPose housingRestPose;
    private PartRestPose lowerRestPose;
    private PartRestPose chiselRestPose;
    private bool useCombinedMeshMotion;
    private GameObject crosshairObject;
    private bool crosshairWasActive;
    private bool crosshairVisibilityChanged;
    private GUIStyle hudStyle;
    private string pickupPrompt;

    private void Start()
    {
        firstPersonController = GetComponent<FirstPersonController>();
        legacyMiningController = GetComponent<CubeMiningController>();

        if (playerCamera == null && legacyMiningController != null)
            playerCamera = legacyMiningController.playerCamera;
        if (playerCamera == null)
            playerCamera = GetComponentInChildren<Camera>();
        if (playerCamera == null)
            playerCamera = Camera.main;

        if (playerCamera == null)
        {
            Debug.LogError(
                "JackhammerPlayerController requires a player camera.",
                this);
            enabled = false;
        }
    }

    private void Update()
    {
        if (playerCamera == null)
            return;

        ReadAttackInput(out bool attackPressed, out bool attackHeld);
        UpdateTargeting();

        if (awaitButtonRelease)
        {
            if (!attackHeld)
                awaitButtonRelease = false;

            UpdateMotor(false);
            return;
        }

        if (attackPressed && targetedPickup != null)
        {
            TryEquip(targetedPickup);
            return;
        }

        if (heldData != null && attackPressed && targetedOtherTool != null)
        {
            DropCurrentJackhammer();
            return;
        }

        if (heldData == null)
            return;

        SetCrosshairVisible(
            chiselTip == null || !heldData.hideCrosshairWhileEquipped);

        MineableTerrain terrain = GetTargetTerrain();
        bool hasTerrainContact = terrain != null;
        float resistance = GetTargetResistance(terrain);
        bool operationRequested =
            attackHeld && batteryRemaining > 0f && chiselTip != null;

        SetLegacyMiningSuppressed(true);

        if (operationRequested)
        {
            float resistanceDrain = 0.5f + resistance * 0.5f;
            batteryRemaining = Mathf.Max(
                0f,
                batteryRemaining -
                heldData.batteryDrainPerSecond *
                resistanceDrain *
                Time.deltaTime);
        }

        UpdateMotor(operationRequested);

        if (!operationRequested || !hasTerrainContact)
        {
            ClearAccumulatedImpacts();
            return;
        }

        AccumulateImpacts(resistance);
        ProcessImpactBatch(terrain, resistance);
    }

    private void LateUpdate()
    {
        if (heldData == null)
            return;

        modelBasePosition = heldData.heldLocalPosition;
        modelBaseRotation = Quaternion.Euler(heldData.heldLocalRotation);
        modelBaseScale = heldData.heldLocalScale;

        float motionScale = heldData.reducedMotion ? 0.35f : 1f;
        float motorEnvelope = EvaluateCurve(
            heldData.motorEnvelopeCurve,
            motorLevel,
            Mathf.SmoothStep(0f, 1f, motorLevel));

        if (heldModel != null && !heldData.enableProceduralAnimation)
        {
            heldModel.localPosition = modelBasePosition;
            heldModel.localRotation = modelBaseRotation;
            heldModel.localScale = modelBaseScale;
            if (useCombinedMeshMotion && heldModelSetup != null)
            {
                heldModelSetup.ApplyCombinedMeshMotion(
                    heldData,
                    animationPhase,
                    0f,
                    0f);
            }
            RestorePartPose(gripRestPose);
            RestorePartPose(housingRestPose);
            RestorePartPose(lowerRestPose);
            RestorePartPose(chiselRestPose);
            recoilStrength = 0f;
        }
        else if (heldModel != null)
        {
            float intensity = motorEnvelope * motionScale;
            animationPhase +=
                Time.deltaTime * Mathf.Max(1f, heldData.impactsPerSecond);

            Vector3 axis = GetChiselAxis();
            Vector3 sideAxis = Vector3.Cross(axis, Vector3.up);
            if (sideAxis.sqrMagnitude < 0.001f)
                sideAxis = Vector3.right;
            else
                sideAxis.Normalize();

            float recoilProgress = Mathf.Clamp01(
                recoilElapsed / Mathf.Max(0.05f, heldData.recoilDuration));
            float recoilOffset = recoilStrength * EvaluateCurve(
                heldData.recoilEnvelopeCurve,
                recoilProgress,
                EvaluateImpulseEnvelope(recoilProgress));
            recoilElapsed += Time.deltaTime;
            if (recoilElapsed >= heldData.recoilDuration)
                recoilStrength = 0f;

            float reciprocalMotion =
                Mathf.Sin(animationPhase * Mathf.PI * 2f) *
                heldData.chiselStroke *
                intensity;

            Vector3 vibration = new Vector3(
                Mathf.Sin(animationPhase * 3.1f),
                Mathf.Sin(animationPhase * 4.7f + 0.8f),
                Mathf.Sin(animationPhase * 5.3f + 1.6f));

            float gripScale = heldData.gripMotionScale;
            Vector3 gripVibration =
                vibration * heldData.vibrationPosition * intensity * gripScale;
            float gripRotationScale =
                heldData.vibrationRotation * intensity * gripScale;
            heldModel.localPosition = modelBasePosition +
                gripVibration -
                axis * recoilOffset * gripScale;
            heldModel.localRotation = modelBaseRotation * Quaternion.Euler(
                Mathf.Sin(animationPhase * 4.1f) * gripRotationScale,
                Mathf.Sin(animationPhase * 4.7f + 0.5f) * gripRotationScale,
                Mathf.Sin(animationPhase * 5.3f + 1f) * gripRotationScale);
            heldModel.localScale = modelBaseScale;

            if (useCombinedMeshMotion && heldModelSetup != null)
            {
                heldModelSetup.ApplyCombinedMeshMotion(
                    heldData,
                    animationPhase,
                    intensity,
                    recoilOffset);
            }
            else
            {
                AnimatePart(
                    gripRestPose,
                    vibration,
                    sideAxis,
                    axis,
                    reciprocalMotion,
                    recoilOffset,
                    intensity,
                    gripScale);
                AnimatePart(
                    housingRestPose,
                    vibration,
                    sideAxis,
                    axis,
                    reciprocalMotion,
                    recoilOffset,
                    intensity,
                    heldData.mainHousingMotionScale);
                AnimatePart(
                    lowerRestPose,
                    vibration,
                    sideAxis,
                    axis,
                    reciprocalMotion,
                    recoilOffset,
                    intensity,
                    heldData.lowerAssemblyMotionScale);
                AnimatePart(
                    chiselRestPose,
                    vibration,
                    sideAxis,
                    axis,
                    reciprocalMotion,
                    recoilOffset,
                    intensity,
                    heldData.chiselAssemblyMotionScale,
                    true);
            }
        }

        UpdateCameraFeedback(motorEnvelope);
    }

    private struct PartRestPose
    {
        public Transform transform;
        public Vector3 localPosition;
        public Quaternion localRotation;
    }

    private PartRestPose CapturePartPose(Transform part)
    {
        if (part == null)
            return default;

        if (part == heldModel || !part.IsChildOf(heldModel))
        {
            Debug.LogWarning(
                "Jackhammer animation parts must be child transforms of the held-model root.",
                part);
            return default;
        }

        return new PartRestPose
        {
            transform = part,
            localPosition = part.localPosition,
            localRotation = part.localRotation
        };
    }

    private static void RestorePartPose(PartRestPose restPose)
    {
        if (restPose.transform == null)
            return;

        restPose.transform.localPosition = restPose.localPosition;
        restPose.transform.localRotation = restPose.localRotation;
    }

    private void AnimatePart(
        PartRestPose restPose,
        Vector3 vibration,
        Vector3 sideAxis,
        Vector3 chiselAxis,
        float reciprocalMotion,
        float recoilOffset,
        float intensity,
        float motionScale,
        bool reciprocates = false)
    {
        if (restPose.transform == null)
            return;

        float positionAmplitude =
            heldData.vibrationPosition * intensity * motionScale;
        float rotationAmplitude =
            heldData.vibrationRotation * intensity * motionScale;
        Vector3 positionOffset = vibration * positionAmplitude;
        if (reciprocates)
        {
            positionOffset += sideAxis * reciprocalMotion * motionScale;
        }

        positionOffset -= chiselAxis * recoilOffset * motionScale;
        restPose.transform.localPosition =
            restPose.localPosition + positionOffset;
        restPose.transform.localRotation =
            restPose.localRotation * Quaternion.Euler(
                Mathf.Sin(animationPhase * 4.1f) * rotationAmplitude,
                Mathf.Sin(animationPhase * 4.7f + 0.5f) * rotationAmplitude,
                Mathf.Sin(animationPhase * 5.3f + 1f) * rotationAmplitude);
    }

    private void OnDisable()
    {
        SetLegacyMiningSuppressed(false);
        SetCrosshairVisible(true);
        if (heldData == null)
            SetLegacyToolHolderVisible(true);
    }

    public void RechargeBattery(float secondsToRestore)
    {
        if (heldData == null)
        {
            Debug.LogWarning(
                "Cannot recharge a Jackhammer when none is equipped.",
                this);
            return;
        }

        if (secondsToRestore < 0f)
        {
            Debug.LogWarning(
                "Battery recharge amount cannot be negative.",
                this);
            return;
        }

        batteryRemaining = Mathf.Min(
            heldData.batteryCapacitySeconds,
            batteryRemaining + secondsToRestore);
    }

    private void UpdateTargeting()
    {
        targetedPickup = null;
        targetedOtherTool = null;
        hasTargetHit = false;
        targetHit = default;
        pickupPrompt = null;

        Ray pickupRay = playerCamera.ViewportPointToRay(
            new Vector3(0.5f, 0.5f, 0f));
        if (!Physics.Raycast(
                pickupRay,
                out RaycastHit pickupHit,
                PickupDistance,
                interactionLayers,
                QueryTriggerInteraction.Ignore))
        {
            if (heldData == null || chiselTip == null)
                return;
        }
        else
        {
            JackhammerPickup jackhammer =
                pickupHit.collider.GetComponentInParent<JackhammerPickup>();

            if (jackhammer != null && jackhammer.IsAvailable)
            {
                targetedPickup = jackhammer;
                pickupPrompt = "Pick up";
            }
            else
            {
                ToolPickup otherTool =
                    pickupHit.collider.GetComponentInParent<ToolPickup>();
                if (otherTool != null && otherTool.IsAvailable)
                    targetedOtherTool = otherTool;
            }
        }

        if (heldData == null || chiselTip == null)
            return;

        Vector3 tipDirection = chiselTip.forward;
        if (tipDirection.sqrMagnitude < 0.001f)
            tipDirection = playerCamera.transform.forward;

        float backstep = Mathf.Max(0f, heldData.tipRayBackstep);
        Ray tipRay = new Ray(
            chiselTip.position - tipDirection.normalized * backstep,
            tipDirection.normalized);
        float contactRadius = Mathf.Max(0f, heldData.tipContactRadius);
        float castDistance =
            heldData.effectiveRange + backstep + contactRadius;
        hasTargetHit = contactRadius > 0.001f
            ? Physics.SphereCast(
                tipRay,
                contactRadius,
                out targetHit,
                castDistance,
                interactionLayers,
                QueryTriggerInteraction.Ignore)
            : Physics.Raycast(
                tipRay,
                out targetHit,
                castDistance,
                interactionLayers,
                QueryTriggerInteraction.Ignore);
    }

    private MineableTerrain GetTargetTerrain()
    {
        if (chiselTip == null || !hasTargetHit)
            return null;

        float tipSurfaceDistance =
            Vector3.Distance(chiselTip.position, targetHit.point) -
            Mathf.Max(0f, heldData.tipContactRadius);
        if (tipSurfaceDistance > heldData.effectiveRange)
        {
            return null;
        }

        MineableTerrain terrain =
            targetHit.collider.GetComponentInParent<MineableTerrain>();

        return terrain != null && terrain.isActiveAndEnabled
            ? terrain
            : null;
    }

    private float GetTargetResistance(MineableTerrain terrain)
    {
        if (terrain == null)
            return 1f;

        JackhammerSurface surface =
            targetHit.collider.GetComponentInParent<JackhammerSurface>();

        return surface != null
            ? Mathf.Max(0.1f, surface.resistance)
            : 1f;
    }

    private void UpdateMotor(bool requested)
    {
        if (heldData == null)
        {
            motorLevel = 0f;
            return;
        }

        float duration = requested
            ? heldData.startupDuration
            : heldData.shutdownDuration;
        float transitionSpeed = 1f / Mathf.Max(0.01f, duration);

        motorLevel = Mathf.MoveTowards(
            motorLevel,
            requested ? 1f : 0f,
            transitionSpeed * Time.deltaTime);
    }

    private void AccumulateImpacts(float resistance)
    {
        float resistanceSpeedScale =
            Mathf.Clamp(
                1f / Mathf.Sqrt(Mathf.Max(0.1f, resistance)),
                0.4f,
                1.5f);
        impactPhase += heldData.impactsPerSecond *
            motorLevel *
            resistanceSpeedScale *
            Time.deltaTime;

        int impactEvents = Mathf.FloorToInt(impactPhase);
        if (impactEvents <= 0)
            return;

        impactPhase -= impactEvents;
        accumulatedImpactCount += impactEvents;
        accumulatedImpactPower +=
            impactEvents * heldData.impactStrength /
            Mathf.Max(0.1f, resistance);
    }

    private void ProcessImpactBatch(
        MineableTerrain terrain,
        float resistance)
    {
        if (accumulatedImpactCount <= 0)
            return;

        batchTimer += Time.deltaTime;
        if (batchTimer < heldData.terrainBatchInterval)
            return;

        int impactsToApply = Mathf.Min(
            accumulatedImpactCount,
            Mathf.Max(1, heldData.maximumImpactsPerBatch));
        float averagePowerPerImpact =
            accumulatedImpactPower / accumulatedImpactCount;
        float batchPower = averagePowerPerImpact * impactsToApply;

        accumulatedImpactCount -= impactsToApply;
        accumulatedImpactPower = Mathf.Max(
            0f,
            accumulatedImpactPower - batchPower);
        batchTimer = 0f;

        bool precisionAiming = IsPrecisionAimHeld();
        float precisionScale = precisionAiming
            ? heldData.precisionAimScale
            : 1f;

        float expectedPower = Mathf.Max(
            0.1f,
            heldData.impactsPerSecond *
            heldData.terrainBatchInterval *
            heldData.impactStrength);
        float normalizedPower = batchPower / expectedPower;
        float radiusScale = Mathf.Clamp(
            0.45f + normalizedPower * 0.55f,
            0.35f,
            1.25f);
        float radius = Mathf.Max(
            0.01f,
            heldData.impactRadius * radiusScale * precisionScale);
        Vector3 impactPoint = targetHit.point;
        Vector3 impactNormal = targetHit.normal;
        JackhammerSurface surface =
            targetHit.collider.GetComponentInParent<JackhammerSurface>();
        float fractureScale = surface != null
            ? surface.fractureFeedbackMultiplier
            : 1f;
        Vector3 digPosition =
            impactPoint - impactNormal * (radius * 0.45f);

        terrain.Dig(digPosition, radius);
        ApplyImpactFeedback(
            resistance,
            batchPower,
            expectedPower,
            fractureScale);
    }

    private void ApplyImpactFeedback(
        float resistance,
        float batchPower,
        float expectedPower,
        float fractureScale)
    {
        float powerScale = Mathf.Clamp(
            batchPower / Mathf.Max(0.1f, expectedPower),
            0.25f,
            1.5f);

        recoilStrength = Mathf.Max(
            recoilStrength,
            heldData.recoilDistance *
            Mathf.Clamp(resistance, 0.5f, 2.2f) *
            powerScale *
            fractureScale);
        recoilElapsed = 0f;

        if (heldData.enableCameraShake &&
            firstPersonController != null)
        {
            impactShakeStrength = Mathf.Max(
                impactShakeStrength,
                heldData.impactShakeIntensity *
                Mathf.Clamp(resistance, 0.5f, 2f) *
                powerScale *
                fractureScale);
            impactShakeElapsed = 0f;
        }
    }

    private void UpdateCameraFeedback(float motorEnvelope)
    {
        if (!heldData.enableCameraShake || firstPersonController == null)
        {
            impactShakeStrength = 0f;
            return;
        }

        float shakeMotionScale = heldData.reducedMotion ? 0.2f : 1f;
        if (motorLevel > 0.01f)
        {
            firstPersonController.AddCameraShake(
                heldData.continuousShakeIntensity *
                motorEnvelope *
                shakeMotionScale,
                0.1f);
        }

        if (impactShakeStrength <= 0f)
            return;

        float progress = Mathf.Clamp01(
            impactShakeElapsed /
            Mathf.Max(0.05f, heldData.impactShakeDuration));
        float envelope = EvaluateCurve(
            heldData.impactShakeEnvelopeCurve,
            progress,
            EvaluateImpulseEnvelope(progress));
        firstPersonController.AddCameraShake(
            impactShakeStrength * envelope * shakeMotionScale,
            heldData.impactShakeDuration);

        impactShakeElapsed += Time.deltaTime;
        if (impactShakeElapsed >= heldData.impactShakeDuration)
            impactShakeStrength = 0f;
    }

    private static float EvaluateCurve(
        AnimationCurve curve,
        float progress,
        float fallback)
    {
        if (curve == null || curve.length == 0)
            return Mathf.Clamp01(fallback);

        return Mathf.Clamp01(curve.Evaluate(Mathf.Clamp01(progress)));
    }

    private static float EvaluateImpulseEnvelope(float progress)
    {
        progress = Mathf.Clamp01(progress);
        const float peakTime = 0.15f;

        if (progress <= peakTime)
        {
            return Mathf.SmoothStep(
                0f,
                1f,
                progress / peakTime);
        }

        return 1f - Mathf.SmoothStep(
            0f,
            1f,
            (progress - peakTime) / (1f - peakTime));
    }

    private void TryEquip(JackhammerPickup pickup)
    {
        if (pickup == null || !pickup.IsAvailable)
            return;

        JackhammerData newData = pickup.data;
        if (newData == null || newData.heldModelPrefab == null)
        {
            Debug.LogWarning(
                "JackhammerData must have a held model prefab assigned.",
                pickup);
            return;
        }

        if (!HasValidPickupPrefab(newData) ||
            (heldData != null && !HasValidPickupPrefab(heldData)))
            return;

        EnsureJackhammerHolder();
        GameObject newHeldModel = Instantiate(
            newData.heldModelPrefab,
            jackhammerHolder,
            false);
        PrepareHeldModel(newHeldModel);

        if (!pickup.TryMarkPickedUp())
        {
            Destroy(newHeldModel);
            return;
        }

        if (heldData != null && !SpawnWorldPickup(heldData))
        {
            pickup.Initialize(newData);
            Destroy(newHeldModel);
            return;
        }

        if (heldModel != null)
            Destroy(heldModel.gameObject);

        heldData = newData;
        heldModel = newHeldModel.transform;
        heldModelSetup =
            newHeldModel.GetComponent<JackhammerHeldModel>();
        if (heldModelSetup == null)
            heldModelSetup = newHeldModel.AddComponent<JackhammerHeldModel>();
        chiselTip = FindChiselTip(newHeldModel);
        if (heldModelSetup != null && heldModelSetup.chiselTip == null)
            heldModelSetup.chiselTip = chiselTip;
        gripSection = heldModelSetup != null
            ? heldModelSetup.gripSection
            : null;
        mainHousing = heldModelSetup != null
            ? heldModelSetup.mainHousing
            : null;
        lowerAssembly = heldModelSetup != null
            ? heldModelSetup.lowerAssembly
            : null;
        chiselAssembly = heldModelSetup != null
            ? heldModelSetup.chiselAssembly
            : null;
        gripRestPose = CapturePartPose(gripSection);
        housingRestPose = CapturePartPose(mainHousing);
        lowerRestPose = CapturePartPose(lowerAssembly);
        chiselRestPose = CapturePartPose(chiselAssembly);
        useCombinedMeshMotion =
            gripSection == null &&
            mainHousing == null &&
            lowerAssembly == null &&
            chiselAssembly == null &&
            heldModelSetup.InitializeCombinedMeshMotion(chiselTip);

        if (!useCombinedMeshMotion &&
            gripSection == null &&
            mainHousing == null &&
            lowerAssembly == null &&
            chiselAssembly == null)
        {
            Debug.LogWarning(
                "Jackhammer could not find a deformable mesh under its held model. It will use reduced whole-tool vibration. Assign a ChiselTip and include a MeshFilter for automatic layered motion.",
                newHeldModel);
        }
        if (chiselTip == null)
        {
            Debug.LogWarning(
                "Jackhammer mining needs a ChiselTip Transform. Add an empty child named ChiselTip at the chisel end, or assign it on JackhammerHeldModel.",
                newHeldModel);
        }

        modelBasePosition = heldData.heldLocalPosition;
        modelBaseRotation = Quaternion.Euler(heldData.heldLocalRotation);
        modelBaseScale = heldData.heldLocalScale;
        heldModel.localPosition = modelBasePosition;
        heldModel.localRotation = modelBaseRotation;
        heldModel.localScale = modelBaseScale;
        batteryRemaining = heldData.batteryCapacitySeconds;
        motorLevel = 0f;
        impactPhase = 0f;
        animationPhase = 0f;
        recoilStrength = 0f;
        recoilElapsed = 0f;
        impactShakeStrength = 0f;
        impactShakeElapsed = 0f;
        ClearAccumulatedImpacts();
        awaitButtonRelease = true;

        SetLegacyMiningSuppressed(true);
        SetLegacyToolHolderVisible(false);
        SetCrosshairVisible(
            chiselTip == null || !heldData.hideCrosshairWhileEquipped);
        Destroy(pickup.gameObject);
    }

    private static void PrepareHeldModel(GameObject model)
    {
        Collider[] colliders =
            model.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = false;

        Rigidbody[] rigidbodies =
            model.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < rigidbodies.Length; i++)
        {
            rigidbodies[i].isKinematic = true;
            rigidbodies[i].useGravity = false;
            rigidbodies[i].detectCollisions = false;
        }

        int ignoreRaycastLayer = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycastLayer >= 0)
            SetLayerRecursively(model.transform, ignoreRaycastLayer);
    }

    private static void SetLayerRecursively(Transform root, int layer)
    {
        root.gameObject.layer = layer;
        for (int i = 0; i < root.childCount; i++)
            SetLayerRecursively(root.GetChild(i), layer);
    }

    private static Transform FindChiselTip(GameObject model)
    {
        JackhammerHeldModel heldModelSetup =
            model.GetComponent<JackhammerHeldModel>();
        if (heldModelSetup != null &&
            heldModelSetup.chiselTip != null &&
            heldModelSetup.chiselTip != model.transform &&
            heldModelSetup.chiselTip.IsChildOf(model.transform))
        {
            return heldModelSetup.chiselTip;
        }

        Transform[] childTransforms =
            model.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < childTransforms.Length; i++)
        {
            if (childTransforms[i] != model.transform &&
                string.Equals(
                    childTransforms[i].name.Trim(),
                    "ChiselTip",
                    System.StringComparison.OrdinalIgnoreCase))
            {
                return childTransforms[i];
            }
        }

        return null;
    }

    private void EnsureJackhammerHolder()
    {
        if (jackhammerHolder != null)
            return;

        GameObject holder = new GameObject("Jackhammer Holder");
        jackhammerHolder = holder.transform;
        jackhammerHolder.SetParent(playerCamera.transform, false);
        jackhammerHolder.localPosition = Vector3.zero;
        jackhammerHolder.localRotation = Quaternion.identity;
        jackhammerHolder.localScale = Vector3.one;
    }

    private bool DropCurrentJackhammer()
    {
        if (heldData == null)
            return true;

        JackhammerData droppedData = heldData;
        if (!HasValidPickupPrefab(droppedData))
            return false;

        if (!SpawnWorldPickup(droppedData))
            return false;

        SetLegacyMiningSuppressed(false);
        if (heldModel != null)
            Destroy(heldModel.gameObject);

        heldModel = null;
        chiselTip = null;
        heldData = null;
        motorLevel = 0f;
        batteryRemaining = 0f;
        impactPhase = 0f;
        recoilStrength = 0f;
        impactShakeStrength = 0f;
        ClearAccumulatedImpacts();
        SetLegacyToolHolderVisible(true);
        SetCrosshairVisible(true);
        return true;
    }

    private bool SpawnWorldPickup(JackhammerData data)
    {
        if (!HasValidPickupPrefab(data))
            return false;

        Transform cameraTransform = playerCamera.transform;
        Vector3 dropOrigin =
            transform.position +
            cameraTransform.forward * 0.65f +
            Vector3.up * 0.6f;
        Vector3 dropPosition = dropOrigin;

        if (Physics.Raycast(
                dropOrigin,
                Vector3.down,
                out RaycastHit groundHit,
                4f,
                interactionLayers,
                QueryTriggerInteraction.Ignore))
        {
            dropPosition = groundHit.point + Vector3.up * 0.15f;
        }

        Quaternion dropRotation = Quaternion.Euler(
            0f,
            cameraTransform.eulerAngles.y,
            0f);
            GameObject droppedPickup = Instantiate(
            data.worldPickupPrefab,
            dropPosition,
            dropRotation);

        JackhammerPickup pickup =
            droppedPickup.GetComponent<JackhammerPickup>();
        if (pickup == null)
        {
            Destroy(droppedPickup);
            Debug.LogError(
                "Jackhammer world pickup prefab is missing JackhammerPickup.",
                droppedPickup);
            return false;
        }

        pickup.Initialize(data);
        return true;
    }

    private bool HasValidPickupPrefab(JackhammerData data)
    {
        if (data == null)
        {
            Debug.LogWarning(
                "JackhammerData is missing; the pickup cannot be equipped or dropped.",
                this);
            return false;
        }

        if (data.worldPickupPrefab == null)
        {
            Debug.LogWarning(
                "JackhammerData must have a world pickup prefab assigned before it can be equipped or dropped.",
                data);
            return false;
        }

        if (data.worldPickupPrefab.GetComponent<JackhammerPickup>() == null)
        {
            Debug.LogError(
                "The Jackhammer world pickup prefab must have JackhammerPickup on its root object.",
                data.worldPickupPrefab);
            return false;
        }

        return true;
    }

    private void SetLegacyMiningSuppressed(bool suppressed)
    {
        if (legacyMiningController == null)
            return;

        if (suppressed)
        {
            if (legacyMiningController.enabled)
            {
                legacyControllerWasEnabled = true;
                disabledLegacyController = true;
                legacyMiningController.enabled = false;
            }

            return;
        }

        if (!disabledLegacyController)
            return;

        legacyMiningController.enabled = legacyControllerWasEnabled;
        disabledLegacyController = false;
    }

    private void SetLegacyToolHolderVisible(bool visible)
    {
        if (legacyToolHolder == null && playerCamera != null)
            legacyToolHolder = playerCamera.transform.Find("Tool Holder");

        if (legacyToolHolder != null &&
            legacyToolHolder.gameObject.activeSelf != visible)
        {
            legacyToolHolder.gameObject.SetActive(visible);
        }
    }

    private void SetCrosshairVisible(bool visible)
    {
        if (visible)
        {
            if (!crosshairVisibilityChanged)
                return;

            if (crosshairObject != null)
                crosshairObject.SetActive(crosshairWasActive);

            crosshairVisibilityChanged = false;
            return;
        }

        if (crosshairObject == null)
            crosshairObject = GameObject.Find("Crosshair");
        if (crosshairObject == null)
            return;

        if (!crosshairVisibilityChanged)
        {
            crosshairWasActive = crosshairObject.activeSelf;
            crosshairVisibilityChanged = true;
        }

        if (crosshairObject.activeSelf)
            crosshairObject.SetActive(false);
    }

    private void ClearAccumulatedImpacts()
    {
        accumulatedImpactPower = 0f;
        accumulatedImpactCount = 0;
        batchTimer = 0f;
        impactPhase = 0f;
    }

    private Vector3 GetChiselAxis()
    {
        Vector3 axis = heldData.chiselAxis;
        if (axis.sqrMagnitude < 0.001f)
            return Vector3.forward;

        return axis.normalized;
    }

    private static void ReadAttackInput(
        out bool pressed,
        out bool held)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        pressed = mouse != null && mouse.leftButton.wasPressedThisFrame;
        held = mouse != null && mouse.leftButton.isPressed;
#else
        pressed = Input.GetMouseButtonDown(0);
        held = Input.GetMouseButton(0);
#endif
    }

    private static bool IsPrecisionAimHeld()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        return mouse != null && mouse.rightButton.isPressed;
#else
        return Input.GetMouseButton(1);
#endif
    }

    private void OnGUI()
    {
        if (heldData == null && string.IsNullOrEmpty(pickupPrompt))
            return;

        if (hudStyle == null)
        {
            hudStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };
        }

        if (!string.IsNullOrEmpty(pickupPrompt))
        {
            Rect promptRect = new Rect(
                (Screen.width - 300f) * 0.5f,
                Screen.height * 0.5f + 32f,
                300f,
                34f);
            GUI.Box(promptRect, GUIContent.none);
            GUI.Label(promptRect, pickupPrompt, hudStyle);
        }

        if (heldData == null)
            return;

        if (chiselTip == null)
        {
            GUI.Label(
                new Rect(24f, Screen.height - 138f, 360f, 22f),
                "Set ChiselTip on the held model to enable mining.",
                hudStyle);
        }

        float batteryFraction = heldData.batteryCapacitySeconds <= 0f
            ? 0f
            : Mathf.Clamp01(
                batteryRemaining / heldData.batteryCapacitySeconds);
        Rect background = new Rect(24f, Screen.height - 58f, 170f, 22f);
        Rect fill = new Rect(
            background.x + 2f,
            background.y + 2f,
            (background.width - 4f) * batteryFraction,
            background.height - 4f);

        GUI.color = new Color(0f, 0f, 0f, 0.75f);
        GUI.Box(background, GUIContent.none);
        GUI.color = batteryFraction <= heldData.lowBatteryThreshold
            ? new Color(0.85f, 0.18f, 0.12f, 0.95f)
            : new Color(0.25f, 0.75f, 0.35f, 0.95f);
        GUI.DrawTexture(fill, Texture2D.whiteTexture);
        GUI.color = Color.white;

        string batteryText =
            "BATTERY " + Mathf.CeilToInt(batteryFraction * 100f) + "%";
        GUI.Label(
            new Rect(24f, Screen.height - 82f, 170f, 22f),
            batteryText,
            hudStyle);

        if (batteryFraction <= heldData.lowBatteryThreshold &&
            batteryFraction > 0f)
        {
            GUI.color = new Color(1f, 0.45f, 0.2f, 1f);
            GUI.Label(
                new Rect(24f, Screen.height - 110f, 220f, 22f),
                "LOW BATTERY",
                hudStyle);
            GUI.color = Color.white;
        }
    }
}
