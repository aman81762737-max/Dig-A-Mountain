using StarterAssets;
using UnityEngine;
using UnityEngine.Rendering;
using DigAMountain.Items;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class CubeMiningController : MonoBehaviour
{
    [Header("References")]
    public Camera playerCamera;

    [Header("Targeting")]
    [Tooltip("Global maximum mining reach; each tool can set a shorter range in its ToolData.")]
    [Min(0.1f)] public float miningDistance = 10f;
    [Min(0.1f)] public float pickupDistance = 2.5f;
    public LayerMask interactionLayers = ~0;
    public QueryTriggerInteraction triggerInteraction =
        QueryTriggerInteraction.Ignore;

    [Header("Interaction Prompt")]
    public bool showPickupPrompt = true;

    public event System.Action<GameObject, ToolData> OnToolEquipped;
    public event System.Action OnToolDropped;

    public Transform HeldToolTransform => heldToolTransform;
    public ToolData EquippedTool => equippedTool;
    public bool IsAttackSuppressed => suppressMiningUntilAttackReleased;

    public void DropEquippedTool()
    {
        DropCurrentTool();
    }

    private StarterAssetsInputs playerInput;
    private Transform toolHolder;
    private Transform heldToolTransform;
    private ToolPickup targetedPickup;
    private ToolData equippedTool;
    private bool hasTargetHit;
    private RaycastHit targetHit;
    private bool isAnimating;
    private bool suppressMiningUntilAttackReleased;
    private float nextMineTime;
    private float activationElapsed;
    private float idleTime;
    private GUIStyle promptStyle;
    private ToolPickup promptPickup;
    private ToolData promptToolData;
    private readonly GUIContent promptContent = new GUIContent();

    private void Awake()
    {
        playerInput = GetComponent<StarterAssetsInputs>();

        if (playerCamera == null)
            playerCamera = GetComponentInChildren<Camera>();

        if (playerCamera == null)
            playerCamera = Camera.main;

        if (playerCamera == null)
        {
            Debug.LogError(
                "CubeMiningController requires a reference to the player's camera.",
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

        if (suppressMiningUntilAttackReleased)
        {
            if (!attackHeld)
                suppressMiningUntilAttackReleased = false;

            UpdateHeldToolPose();
            return;
        }

        if (attackPressed && targetedPickup != null)
        {
            if (TryInteractWithPickup(targetedPickup))
                suppressMiningUntilAttackReleased = true;

            UpdateHeldToolPose();
            return;
        }

        if (!attackHeld || equippedTool == null)
        {
            UpdateHeldToolPose();
            return;
        }

        // Handle based on item type
        switch (equippedTool.itemType)
        {
            case ItemType.Tool:
                HandleToolUsage(attackHeld);
                break;
            case ItemType.Weapon:
                if (heldToolTransform != null &&
                    heldToolTransform.GetComponentInChildren<DigAMountain.Weapons.LaserWeaponController>(true) != null)
                    break;
                HandleWeaponUsage(attackHeld);
                break;
            case ItemType.Consumable:
                HandleConsumableUsage(attackHeld);
                break;
            case ItemType.Key:
                HandleKeyUsage(attackHeld);
                break;
            case ItemType.Quest:
                HandleQuestUsage(attackHeld);
                break;
            case ItemType.Ammo:
                HandleAmmoUsage(attackHeld);
                break;
        }

        UpdateHeldToolPose();
    }

    private void HandleToolUsage(bool attackHeld)
    {
        if (Time.time < nextMineTime || !hasTargetHit)
            return;

        float effectiveMiningDistance = Mathf.Min(
            miningDistance,
            equippedTool.miningDistance);

        if (targetHit.distance > effectiveMiningDistance)
            return;

        MineableTerrain terrain =
            targetHit.collider.GetComponentInParent<MineableTerrain>();

        if (terrain == null || !terrain.isActiveAndEnabled)
            return;

        nextMineTime = Time.time + equippedTool.miningInterval;

        float digRadius = equippedTool.digRadius;
        Vector3 digPosition =
            targetHit.point -
            targetHit.normal * (digRadius * 0.5f);

        terrain.Dig(digPosition, digRadius);
        BeginToolActivation();
    }

    private void HandleWeaponUsage(bool attackHeld)
    {
        if (Time.time < nextMineTime || !hasTargetHit)
            return;

        float effectiveAttackRange = Mathf.Min(
            miningDistance,
            equippedTool.attackRange);

        if (targetHit.distance > effectiveAttackRange)
            return;

        nextMineTime = Time.time + equippedTool.attackCooldown;

        // Apply damage to target
        var damageable = targetHit.collider.GetComponentInParent<IDamageable>();
        if (damageable != null)
        {
            damageable.TakeDamage(equippedTool.damage, transform.position);
        }

        // Play attack sound
        if (equippedTool.attackSound != null)
        {
            AudioSource.PlayClipAtPoint(equippedTool.attackSound, targetHit.point);
        }

        BeginToolActivation();
    }

    private void HandleConsumableUsage(bool attackHeld)
    {
        // For now, consumables auto-use on equip
        // Could be extended for hold-to-consume mechanics
        Debug.Log($"Consumed {equippedTool.displayName}");
        DropCurrentTool();
    }

    private void HandleKeyUsage(bool attackHeld)
    {
        // Keys don't do anything when used, just informational
        Debug.Log($"This is a key: {equippedTool.displayName}");
    }

    private void HandleQuestUsage(bool attackHeld)
    {
        // Quest items are passive, just hold them
        Debug.Log($"Quest item: {equippedTool.displayName}");
    }

    private void HandleAmmoUsage(bool attackHeld)
    {
        // Ammo is passive, just hold it
        Debug.Log($"Ammo: {equippedTool.displayName}");
    }

    private void DropCurrentTool()
    {
        if (equippedTool == null)
            return;

        // Drop the current tool
        if (heldToolTransform != null)
        {
            SpawnWorldPickup(equippedTool);
            Destroy(heldToolTransform.gameObject);
        }

        equippedTool = null;
        heldToolTransform = null;
        OnToolDropped?.Invoke();
    }

    private void UpdateHeldToolPose()
    {
        if (heldToolTransform == null || equippedTool == null)
            return;

        idleTime += Time.deltaTime;

        Vector3 localPosition = equippedTool.heldLocalPosition;
        Quaternion localRotation =
            Quaternion.Euler(equippedTool.heldLocalRotation);

        if (equippedTool.idleMovementIntensity > 0f)
        {
            float idlePhase = idleTime * equippedTool.idleMovementFrequency;
            float idleOffset =
                Mathf.Sin(idlePhase) * equippedTool.idleMovementIntensity;

            localPosition.y += idleOffset;
            localRotation *= Quaternion.Euler(
                0f,
                0f,
                idleOffset * 20f);
        }

        if (isAnimating && equippedTool.playBreakingAnimation)
        {
            activationElapsed += Time.deltaTime;
            float duration = Mathf.Max(0.01f, equippedTool.activationDuration);
            float progress = Mathf.Clamp01(activationElapsed / duration);

            EvaluateActivationPose(
                equippedTool,
                progress,
                out Vector3 positionOffset,
                out Vector3 rotationOffset);

            localPosition += positionOffset;
            localRotation *= Quaternion.Euler(rotationOffset);

            if (progress >= 1f)
                isAnimating = false;
        }
        else if (!equippedTool.playBreakingAnimation)
        {
            isAnimating = false;
        }

        heldToolTransform.localPosition = localPosition;
        heldToolTransform.localRotation = localRotation;
        heldToolTransform.localScale = equippedTool.heldLocalScale;
    }

    private void UpdateTargeting()
    {
        targetedPickup = null;
        hasTargetHit = false;
        targetHit = default;

        Ray ray = playerCamera.ViewportPointToRay(
            new Vector3(0.5f, 0.5f, 0f));

        float toolMiningDistance = equippedTool != null
            ? Mathf.Min(miningDistance, equippedTool.miningDistance)
            : miningDistance;
        float targetDistance = Mathf.Max(
            toolMiningDistance,
            pickupDistance);
        if (!Physics.Raycast(
                ray,
                out targetHit,
                targetDistance,
                interactionLayers,
                triggerInteraction))
        {
            UpdatePrompt(null);
            return;
        }

        hasTargetHit = true;
        ToolPickup pickup =
            targetHit.collider.GetComponentInParent<ToolPickup>();

        if (pickup != null &&
            pickup.IsAvailable &&
            targetHit.distance <= pickupDistance)
        {
            targetedPickup = pickup;
        }

        UpdatePrompt(targetedPickup);
    }

    private void ReadAttackInput(out bool pressed, out bool held)
    {
        if (playerInput != null)
        {
            pressed = playerInput.attackPressed;
            held = playerInput.attack;
            playerInput.ConsumeAttack();
            return;
        }

#if ENABLE_INPUT_SYSTEM
        pressed = Mouse.current != null &&
            Mouse.current.leftButton.wasPressedThisFrame;
        held = Mouse.current != null &&
            Mouse.current.leftButton.isPressed;
#else
        pressed = Input.GetMouseButtonDown(0);
        held = Input.GetMouseButton(0);
#endif
    }

    private bool TryInteractWithPickup(ToolPickup pickup)
    {
        if (pickup == null || !pickup.IsAvailable)
            return false;

        ToolData newTool = pickup.toolData;
        if (newTool == null)
        {
            Debug.LogWarning(
                "This tool pickup has no ToolData assigned.",
                pickup);
            return false;
        }

        if (heldToolTransform != null &&
            equippedTool.worldPickupPrefab == null)
        {
            Debug.LogWarning(
                "The equipped tool cannot be replaced until its ToolData has a world pickup prefab.",
                equippedTool);
            return false;
        }

        EnsureToolHolder();

        bool reusePickupObject = newTool.heldPrefab == null;
        GameObject newHeldObject = reusePickupObject
            ? pickup.gameObject
            : Instantiate(newTool.heldPrefab, toolHolder, false);

        if (newHeldObject == null)
            return false;

        if (!pickup.TryMarkPickedUp())
        {
            if (!reusePickupObject)
                Destroy(newHeldObject);

            return false;
        }

        if (heldToolTransform != null)
        {
            SpawnWorldPickup(equippedTool);
            Destroy(heldToolTransform.gameObject);
        }

        newHeldObject.transform.SetParent(toolHolder, false);
        PrepareHeldModel(newHeldObject, pickup, newTool);

        heldToolTransform = newHeldObject.transform;
        equippedTool = newTool;
        activationElapsed = 0f;
        isAnimating = false;
        idleTime = 0f;

        if (reusePickupObject)
            Destroy(pickup);
        else
            Destroy(pickup.gameObject);

        OnToolEquipped?.Invoke(newHeldObject, newTool);
        return true;
    }

    private void EnsureToolHolder()
    {
        if (toolHolder != null)
            return;

        GameObject holder = new GameObject("Tool Holder");
        toolHolder = holder.transform;
        toolHolder.SetParent(playerCamera.transform, false);
        toolHolder.localPosition = Vector3.zero;
        toolHolder.localRotation = Quaternion.identity;
        toolHolder.localScale = Vector3.one;
    }

    private void PrepareHeldModel(
        GameObject heldObject,
        ToolPickup sourcePickup,
        ToolData tool)
    {
        heldObject.transform.localPosition = tool.heldLocalPosition;
        heldObject.transform.localRotation =
            Quaternion.Euler(tool.heldLocalRotation);

        Collider[] colliders =
            heldObject.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = false;

        Rigidbody[] rigidbodies =
            heldObject.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < rigidbodies.Length; i++)
        {
            rigidbodies[i].isKinematic = true;
            rigidbodies[i].useGravity = false;
            rigidbodies[i].detectCollisions = false;
        }

        ToolPickup[] pickups =
            heldObject.GetComponentsInChildren<ToolPickup>(true);
        for (int i = 0; i < pickups.Length; i++)
        {
            pickups[i].enabled = false;
            if (pickups[i] != sourcePickup)
                Destroy(pickups[i]);
        }

        Renderer[] renderers =
            heldObject.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (!tool.castShadows)
                renderers[i].shadowCastingMode = ShadowCastingMode.Off;
        }

        int ignoreRaycastLayer = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycastLayer >= 0)
            SetLayerRecursively(heldObject.transform, ignoreRaycastLayer);
    }

    private void SpawnWorldPickup(ToolData tool)
    {
        if (tool == null || tool.worldPickupPrefab == null)
            return;

        Transform cameraTransform = playerCamera.transform;
        Vector3 dropOrigin =
            cameraTransform.position + cameraTransform.forward * 0.8f;
        Vector3 dropPosition =
            transform.position +
            cameraTransform.forward * 0.8f +
            Vector3.up * 0.2f;

        if (Physics.Raycast(
                dropOrigin,
                Vector3.down,
                out RaycastHit groundHit,
                4f,
                interactionLayers,
                triggerInteraction))
        {
            dropPosition = groundHit.point + Vector3.up * 0.12f;
        }

        Quaternion dropRotation = Quaternion.Euler(
            0f,
            cameraTransform.eulerAngles.y,
            0f);

        GameObject droppedObject = Instantiate(
            tool.worldPickupPrefab,
            dropPosition,
            dropRotation);

        ToolPickup droppedPickup =
            droppedObject.GetComponent<ToolPickup>();
        if (droppedPickup == null)
            droppedPickup = droppedObject.AddComponent<ToolPickup>();

        droppedPickup.Initialize(tool);
    }

    private void BeginToolActivation()
    {
        if (isAnimating || !equippedTool.playBreakingAnimation)
            return;

        isAnimating = true;
        activationElapsed = 0f;
    }

    private static void EvaluateActivationPose(
        ToolData tool,
        float progress,
        out Vector3 position,
        out Vector3 rotation)
    {
        float preparationEnd = Mathf.Clamp(
            tool.preparationFraction,
            0.05f,
            0.8f);
        float impactStart = Mathf.Clamp(
            1f - tool.recoveryFraction,
            preparationEnd + 0.05f,
            0.95f);

        if (progress < preparationEnd)
        {
            float phase = SmoothPhase(progress / preparationEnd);
            position = Vector3.Lerp(
                Vector3.zero,
                tool.preparationPosition,
                phase);
            rotation = Vector3.Lerp(
                Vector3.zero,
                tool.preparationRotation,
                phase);
            return;
        }

        if (progress < impactStart)
        {
            float phase = SmoothPhase(
                (progress - preparationEnd) /
                (impactStart - preparationEnd));
            position = Vector3.Lerp(
                tool.preparationPosition,
                tool.activationPosition,
                phase);
            rotation = Vector3.Lerp(
                tool.preparationRotation,
                tool.activationRotation,
                phase);
            return;
        }

        float impactPhase = Mathf.Clamp01(
            (progress - impactStart) / (1f - impactStart));

        if (impactPhase < 0.3f)
        {
            float phase = SmoothPhase(impactPhase / 0.3f);
            position = Vector3.Lerp(
                tool.activationPosition,
                tool.impactPosition,
                phase);
            rotation = Vector3.Lerp(
                tool.activationRotation,
                tool.impactRotation,
                phase);
            return;
        }

        float recoveryPhase = SmoothPhase((impactPhase - 0.3f) / 0.7f);
        position = Vector3.Lerp(tool.impactPosition, Vector3.zero, recoveryPhase);
        rotation = Vector3.Lerp(tool.impactRotation, Vector3.zero, recoveryPhase);
    }

    private static float SmoothPhase(float phase)
    {
        phase = Mathf.Clamp01(phase);
        return phase * phase * (3f - 2f * phase);
    }

    private void UpdatePrompt(ToolPickup pickup)
    {
        ToolData data = pickup != null ? pickup.toolData : null;

        if (pickup == promptPickup && data == promptToolData)
            return;

        promptPickup = pickup;
        promptToolData = data;
        promptContent.text = pickup == null || !pickup.IsAvailable
            ? string.Empty
            : "Pick up";
    }

    private void OnGUI()
    {
        if (!showPickupPrompt || targetedPickup == null)
            return;

        if (promptStyle == null)
        {
            promptStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };
        }

        Rect promptRect = new Rect(
            (Screen.width - 240f) * 0.5f,
            Screen.height * 0.5f + 32f,
            240f,
            34f);

        Color previousColor = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.72f);
        GUI.Box(promptRect, GUIContent.none);
        GUI.color = Color.white;
        GUI.Label(promptRect, promptContent, promptStyle);
        GUI.color = previousColor;
    }

    private static void SetLayerRecursively(Transform root, int layer)
    {
        root.gameObject.layer = layer;
        for (int i = 0; i < root.childCount; i++)
            SetLayerRecursively(root.GetChild(i), layer);
    }
}
