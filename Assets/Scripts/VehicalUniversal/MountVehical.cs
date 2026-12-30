using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections.Generic;

public class MountVehicalPlayer : MonoBehaviour
{
    private const int ExitDirectionCount = 32;
    private const float ExitGroundClearance = 0.03f;

    public bool InRange;
    public bool IsDriving;
    public GameObject PlayerRoot;

    [SerializeField] private Camera playerCamera;
    [SerializeField, Min(0.5f)] private float exitDistance = 3f;
    [SerializeField, Min(0.01f)] private float exitCapsuleRadius = 0.4f;
    [SerializeField, Min(0.5f)] private float exitCapsuleHeight = 1.8f;
    [SerializeField, Min(0.1f)] private float groundProbeHeight = 3f;
    [SerializeField, Min(0.1f)] private float groundProbeDistance = 12f;
    [SerializeField] private LayerMask exitCollisionLayers = Physics.DefaultRaycastLayers;
    [SerializeField, Range(0f, 60f)] private float maximumExitGroundSlope = 45f;

    private const int MaxExitOverlaps = 128;
    private const int MaxGroundHits = 64;
    private readonly Collider[] exitOverlaps = new Collider[MaxExitOverlaps];
    private readonly RaycastHit[] groundHits = new RaycastHit[MaxGroundHits];
    private readonly Dictionary<VehicleCameraMount, HashSet<Collider>> vehicleTriggerOverlaps =
        new Dictionary<VehicleCameraMount, HashSet<Collider>>();
    private VehicleCameraMount currentVehicle;
    private Vector3 playerCapsuleFootOffset;
    private int preferredExitSide = 1;
    private StarterAssets.FirstPersonController firstPersonController;
    private StarterAssets.ThirdPersonController movementController;
    private CubeMiningController miningController;
    private PlayerInput playerInput;
    private CharacterController characterController;
    private Renderer[] playerRenderers = new Renderer[0];
    private bool[] playerRendererStates;
    private Collider[] playerColliders = new Collider[0];
    private bool[] playerColliderStates;
    private bool playerCameraWasEnabled;
    private bool miningControllerWasEnabled;
    private bool playerInputWasEnabled;
    private bool firstPersonControllerWasEnabled;
    private bool movementControllerWasEnabled;
    private bool characterControllerWasEnabled;
    private float cameraTransitionTimer;
    private bool isCameraTransitioning;
    private Camera transitioningFromCamera;
    private Camera transitioningToCamera;
    private float transitioningToAlpha;

    private void Awake()
    {
        if (PlayerRoot == null)
            PlayerRoot = transform.root.gameObject;

        if (PlayerRoot != null)
        {
            firstPersonController =
                PlayerRoot.GetComponentInChildren<StarterAssets.FirstPersonController>(true);
            movementController =
                PlayerRoot.GetComponentInChildren<StarterAssets.ThirdPersonController>(true);
            miningController =
                PlayerRoot.GetComponentInChildren<CubeMiningController>(true);
            playerInput = PlayerRoot.GetComponentInChildren<PlayerInput>(true);
            characterController =
                PlayerRoot.GetComponentInChildren<CharacterController>(true);
            GameObject playerCharacterObject = characterController != null &&
                                               characterController.gameObject != PlayerRoot
                ? characterController.gameObject
                : movementController != null &&
                  movementController.gameObject != PlayerRoot
                    ? movementController.gameObject
                    : gameObject != PlayerRoot
                        ? gameObject
                        : PlayerRoot;

            if (playerCharacterObject != null)
            {
                playerRenderers = PlayerRoot.GetComponentsInChildren<Renderer>(true);
                playerRendererStates = new bool[playerRenderers.Length];
                playerColliders = playerCharacterObject.GetComponentsInChildren<Collider>(true);
                playerColliderStates = new bool[playerColliders.Length];
            }
        }

        if (playerCamera == null && PlayerRoot != null)
        {
            if (miningController != null)
                playerCamera = miningController.playerCamera;
        }

        if (playerCamera == null && PlayerRoot != null)
            playerCamera = PlayerRoot.GetComponentInChildren<Camera>(true);

        if (playerCamera == null)
            playerCamera = Camera.main;

        if (playerCamera == null)
            Debug.LogError("MountRockbreaker: Assign the player's Camera.", this);

        CachePlayerCapsuleSize();
    }

    private void Update()
    {
        if (isCameraTransitioning)
        {
            UpdateCameraTransition();
            return;
        }

        if (currentVehicle != null)
            return;

        if (PlayerRoot == null)
        {
            Debug.LogError("MountRockbreaker: Assign PlayerRoot before entering a vehicle.", this);
            InRange = false;
            return;
        }

        VehicleCameraMount nearest = FindNearestVehicle();
        InRange = nearest != null;

        if (!WasVehicleTogglePressedThisFrame())
            return;

        VehicleCameraMount selected = nearest;

        if (selected == null)
        {
            Debug.LogWarning(
                "MountRockbreaker: F was pressed, but the player is not within range of an available vehicle.",
                this
            );
            return;
        }

        TryEnterVehicle(selected);
    }

    private void UpdateCameraTransition()
    {
        cameraTransitionTimer += Time.deltaTime;
        float duration = currentVehicle != null
            ? currentVehicle.CameraTransitionDuration
            : 0.3f;

        if (duration <= 0f)
        {
            CompleteCameraTransition();
            return;
        }

        float t = Mathf.Clamp01(cameraTransitionTimer / duration);
        transitioningToAlpha = t;

        // Simple fade effect - could be enhanced with a UI overlay
        if (t >= 1f)
        {
            CompleteCameraTransition();
        }
    }

    private void CompleteCameraTransition()
    {
        isCameraTransitioning = false;
        transitioningFromCamera = null;
        transitioningToCamera = null;
        transitioningToAlpha = 0f;
    }

    private void StartCameraTransition(Camera from, Camera to, VehicleCameraMount vehicle)
    {
        if (vehicle.CameraTransitionDuration <= 0f)
            return;

        isCameraTransitioning = true;
        cameraTransitionTimer = 0f;
        transitioningFromCamera = from;
        transitioningToCamera = to;
        transitioningToAlpha = 0f;
    }

    internal static bool WasVehicleTogglePressedThisFrame()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.fKey.wasPressedThisFrame)
            return true;
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.F);
#else
        return false;
#endif
    }

    private void OnTriggerEnter(Collider other)
    {
        RegisterVehicleTrigger(other);
    }

    private void OnTriggerStay(Collider other)
    {
        RegisterVehicleTrigger(other);
    }

    private void OnTriggerExit(Collider other)
    {
        if (other == null || !other.isTrigger)
            return;

        VehicleCameraMount mount = other.GetComponentInParent<VehicleCameraMount>();
        if (mount == null ||
            !vehicleTriggerOverlaps.TryGetValue(mount, out HashSet<Collider> overlaps))
        {
            return;
        }

        overlaps.Remove(other);
        if (overlaps.Count == 0)
            vehicleTriggerOverlaps.Remove(mount);
    }

    private void RegisterVehicleTrigger(Collider other)
    {
        if (other == null || !other.isTrigger)
            return;

        VehicleCameraMount mount = other.GetComponentInParent<VehicleCameraMount>();
        if (mount == null)
            return;

        if (!vehicleTriggerOverlaps.TryGetValue(mount, out HashSet<Collider> overlaps))
        {
            overlaps = new HashSet<Collider>();
            vehicleTriggerOverlaps.Add(mount, overlaps);
        }

        overlaps.Add(other);
    }

    private VehicleCameraMount FindNearestVehicle()
    {
        Vector3 playerPosition = PlayerRoot.transform.position;
        VehicleCameraMount nearest = null;
        float nearestDistance = float.PositiveInfinity;

        // Check range-based vehicles - find ALL VehicleCameraMount in scene
        VehicleCameraMount[] allMounts = FindObjectsByType<VehicleCameraMount>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (VehicleCameraMount mount in allMounts)
        {
            if (mount == null || !mount.gameObject.activeInHierarchy || mount.IsOccupied)
                continue;

            if (!mount.UseRangeMounting)
                continue;

            float distance = Vector3.Distance(playerPosition, mount.transform.position);
            if (distance <= mount.MountRange && distance < nearestDistance)
            {
                nearest = mount;
                nearestDistance = distance;
            }
        }

        // Check trigger-based vehicles
        foreach (KeyValuePair<VehicleCameraMount, HashSet<Collider>> overlap in vehicleTriggerOverlaps)
        {
            VehicleCameraMount candidate = overlap.Key;
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.IsOccupied)
                continue;

            if (candidate.UseRangeMounting)
                continue;

            bool hasActiveTrigger = false;
            foreach (Collider trigger in overlap.Value)
            {
                if (trigger != null && trigger.enabled && trigger.gameObject.activeInHierarchy && trigger.isTrigger)
                {
                    hasActiveTrigger = true;
                    break;
                }
            }

            if (!hasActiveTrigger)
                continue;

            float distance = (candidate.transform.position - playerPosition).sqrMagnitude;
            if (distance < nearestDistance)
            {
                nearest = candidate;
                nearestDistance = distance;
            }
        }

        return nearest;
    }

    private void TryEnterVehicle(VehicleCameraMount nearest)
    {
        if (playerCamera == null)
        {
            Debug.LogError("MountRockbreaker: Cannot enter without a player Camera.", this);
            return;
        }

        if (playerCamera == nearest.VehicleCamera)
        {
            Debug.LogError("MountRockbreaker: Player and vehicle cameras must be different.", this);
            return;
        }

        if (!nearest.TryOccupy(this))
            return;

        StartCameraTransition(playerCamera, nearest.VehicleCamera, nearest);

        currentVehicle = nearest;
        IsDriving = true;
        InRange = false;
        vehicleTriggerOverlaps.Clear();
        SuspendPlayerForDriving();
        nearest.LockCursorForDriving();
    }

    internal void ExitVehicle(VehicleCameraMount vehicle)
    {
        if (vehicle == null || vehicle != currentVehicle || PlayerRoot == null)
            return;

        Vector3 exitPosition;
        Quaternion exitRotation;
        RaycastHit exitGroundHit;
        if (!TryFindAutomaticExitPose(
                vehicle,
                out exitPosition,
                out exitRotation,
                out exitGroundHit
            ))
        {
            Debug.LogWarning(
                $"MountRockbreaker: Cannot exit {vehicle.name}; no safe position found within {vehicle.AutoExitSearchRadius:0.##} meters.",
                this
            );
            return;
        }

        vehicle.ReleaseOccupant(this);
        currentVehicle = null;
        IsDriving = false;

        if (movementController != null)
            movementController.Grounded = true;

        PlayerRoot.transform.SetPositionAndRotation(exitPosition, exitRotation);
        RestorePlayerAfterDriving();
        StartCameraTransition(vehicle.VehicleCamera, playerCamera, vehicle);

        Physics.SyncTransforms();

        if (characterController != null &&
            characterController.enabled &&
            exitGroundHit.collider != null)
        {
            Vector3 desiredCapsuleFoot =
                exitGroundHit.point + Vector3.up * ExitGroundClearance;
            Vector3 actualCapsuleFoot = GetCharacterControllerFootPosition();
            Vector3 correction = desiredCapsuleFoot - actualCapsuleFoot;
            if (correction.sqrMagnitude > 0.000001f)
            {
                PlayerRoot.transform.position += correction;
                Physics.SyncTransforms();
            }
        }

        Vector3 capsuleFoot = characterController != null && characterController.enabled
            ? GetCharacterControllerFootPosition()
            : PlayerRoot.transform.position + exitRotation * playerCapsuleFootOffset;
        Collider groundCollider = exitGroundHit.collider;
        string groundName = groundCollider != null
            ? $"{groundCollider.name} (layer {LayerMask.LayerToName(groundCollider.gameObject.layer)})"
            : "unknown";
        Debug.Log(
            $"MountRockbreaker: Player exited {vehicle.name} at root {PlayerRoot.transform.position:F2} within the automatic {vehicle.AutoExitSearchRadius:0.##}m search radius. Ground: {groundName} at {exitGroundHit.point:F2}; capsule foot: {capsuleFoot:F2}.",
            this
        );

        InRange = false;
    }

    private bool TryFindAutomaticExitPose(
        VehicleCameraMount vehicle,
        out Vector3 exitPosition,
        out Quaternion exitRotation,
        out RaycastHit groundHit
    )
    {
        exitPosition = default;
        exitRotation = Quaternion.identity;
        groundHit = default;

        Transform vehicleRoot = vehicle.transform;
        Vector3 vehiclePosition = vehicleRoot.position;
        Vector3 vehicleRight = Vector3.ProjectOnPlane(vehicleRoot.right, Vector3.up);
        if (vehicleRight.sqrMagnitude < 0.001f)
            vehicleRight = Vector3.right;
        else
            vehicleRight.Normalize();

        Vector3[] directions = new Vector3[ExitDirectionCount];
        float angleOffset = preferredExitSide < 0 ? 180f : 0f;
        float maximumRadius = vehicle.AutoExitSearchRadius;
        float step = vehicle.AutoExitSearchStep;
        float minimumRadius = Mathf.Min(
            Mathf.Max(exitCapsuleRadius + 0.15f, 0.5f),
            maximumRadius
        );
        float preferredRadius = Mathf.Clamp(exitDistance, minimumRadius, maximumRadius);

        for (int i = 0; i < ExitDirectionCount; i++)
        {
            float angle = angleOffset + i * (360f / ExitDirectionCount);
            Vector3 direction =
                Quaternion.AngleAxis(angle, Vector3.up) * vehicleRight;
            directions[i] = direction;
        }

        for (int pass = 0; pass < 2; pass++)
        {
            bool searchOutward = pass == 0;
            float radius = searchOutward
                ? preferredRadius
                : Mathf.Max(minimumRadius, preferredRadius - step);
            while (searchOutward
                       ? radius <= maximumRadius + 0.001f
                       : radius >= minimumRadius - 0.001f)
            {
                for (int i = 0; i < ExitDirectionCount; i++)
                {
                    Vector3 candidate = vehiclePosition + directions[i] * radius;
                    if (!TryGetExitPose(
                            candidate,
                            vehiclePosition,
                            vehicle,
                            out exitPosition,
                            out exitRotation,
                            out groundHit
                        ))
                    {
                        continue;
                    }

                    preferredExitSide *= -1;
                    return true;
                }

                if (searchOutward)
                {
                    if (radius >= maximumRadius)
                        break;

                    radius = Mathf.Min(radius + step, maximumRadius);
                }
                else
                {
                    if (radius <= minimumRadius)
                        break;

                    radius = Mathf.Max(radius - step, minimumRadius);
                }
            }
        }

        return false;
    }

    private bool TryGetExitPose(
        Vector3 candidate,
        Vector3 vehiclePosition,
        VehicleCameraMount vehicle,
        out Vector3 exitPosition,
        out Quaternion exitRotation,
        out RaycastHit groundHit
    )
    {
        exitPosition = default;
        exitRotation = Quaternion.identity;
        groundHit = default;

        if (!TryFindGroundPosition(
                candidate,
                vehicle,
                out Vector3 groundedPosition,
                out RaycastHit candidateGroundHit
            ))
        {
            return false;
        }

        Vector3 facingVehicle = Vector3.ProjectOnPlane(
            vehiclePosition - groundedPosition,
            Vector3.up
        );
        exitRotation = facingVehicle.sqrMagnitude > 0.001f
            ? Quaternion.LookRotation(facingVehicle.normalized, Vector3.up)
            : vehicle.transform.rotation;
        if (!IsExitSpaceClear(
                groundedPosition,
                candidateGroundHit.collider,
                vehicle
            ))
        {
            return false;
        }

        exitPosition = GetPlayerRootPosition(groundedPosition, exitRotation);
        groundHit = candidateGroundHit;
        return true;
    }

    private bool TryFindGroundPosition(
        Vector3 candidate,
        VehicleCameraMount vehicle,
        out Vector3 groundPosition,
        out RaycastHit groundHit
    )
    {
        groundPosition = default;
        groundHit = default;
        Vector3 rayOrigin = candidate + Vector3.up * groundProbeHeight;
        int hitCount = Physics.RaycastNonAlloc(
            rayOrigin,
            Vector3.down,
            groundHits,
            groundProbeDistance,
            exitCollisionLayers,
            QueryTriggerInteraction.Ignore
        );
        float nearestHit = float.PositiveInfinity;
        float minimumGroundNormal = Mathf.Cos(maximumExitGroundSlope * Mathf.Deg2Rad);

        for (int i = 0; i < hitCount; i++)
        {
            Transform hitTransform = groundHits[i].transform;
            if (BelongsToVehicle(hitTransform, vehicle) || BelongsToPlayer(hitTransform))
                continue;

            if (Vector3.Dot(groundHits[i].normal, Vector3.up) < minimumGroundNormal)
                continue;

            if (groundHits[i].distance < nearestHit)
            {
                nearestHit = groundHits[i].distance;
                groundHit = groundHits[i];
            }
        }

        if (groundHit.collider == null)
            return false;

        if (Mathf.Abs(groundHit.point.y - candidate.y) > groundProbeHeight)
            return false;

        groundPosition = groundHit.point + Vector3.up * ExitGroundClearance;
        return true;
    }

    private Vector3 GetPlayerRootPosition(Vector3 groundPosition, Quaternion playerRotation)
    {
        return groundPosition - playerRotation * playerCapsuleFootOffset;
    }

    private Vector3 GetCharacterControllerFootPosition()
    {
        Bounds bounds = characterController.bounds;
        return new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
    }

    private void SuspendPlayerForDriving()
    {
        playerCameraWasEnabled = playerCamera != null && playerCamera.enabled;
        miningControllerWasEnabled =
            miningController != null && miningController.enabled;
        playerInputWasEnabled = playerInput != null && playerInput.enabled;
        firstPersonControllerWasEnabled =
            firstPersonController != null && firstPersonController.enabled;
        movementControllerWasEnabled =
            movementController != null && movementController.enabled;
        characterControllerWasEnabled =
            characterController != null && characterController.enabled;

        if (playerCamera != null)
            playerCamera.enabled = false;
        if (miningController != null)
            miningController.enabled = false;
        if (playerInput != null)
            playerInput.enabled = false;
        if (firstPersonController != null)
            firstPersonController.enabled = false;
        if (movementController != null)
            movementController.enabled = false;
        if (characterController != null)
            characterController.enabled = false;

        for (int i = 0; i < playerRenderers.Length; i++)
        {
            Renderer renderer = playerRenderers[i];
            if (renderer == null)
                continue;

            playerRendererStates[i] = renderer.enabled;
            renderer.enabled = false;
        }

        for (int i = 0; i < playerColliders.Length; i++)
        {
            Collider collider = playerColliders[i];
            if (collider == null)
                continue;

            playerColliderStates[i] = collider.enabled;
            if (collider != characterController)
                collider.enabled = false;
        }
    }

    private void RestorePlayerAfterDriving()
    {
        for (int i = 0; i < playerRenderers.Length; i++)
        {
            if (playerRenderers[i] != null)
                playerRenderers[i].enabled = playerRendererStates[i];
        }

        for (int i = 0; i < playerColliders.Length; i++)
        {
            if (playerColliders[i] != null)
                playerColliders[i].enabled = playerColliderStates[i];
        }

        if (characterController != null)
            characterController.enabled = characterControllerWasEnabled;
        if (movementController != null)
            movementController.enabled = movementControllerWasEnabled;
        if (firstPersonController != null)
            firstPersonController.enabled = firstPersonControllerWasEnabled;
        if (miningController != null)
            miningController.enabled = miningControllerWasEnabled;
        if (playerInput != null)
            playerInput.enabled = playerInputWasEnabled;
        if (playerCamera != null)
            playerCamera.enabled = playerCameraWasEnabled;
    }

    private bool IsExitSpaceClear(
        Vector3 capsuleFoot,
        Collider groundCollider,
        VehicleCameraMount exitingVehicle
    )
    {
        float radius = exitCapsuleRadius;
        Vector3 bottom = capsuleFoot + Vector3.up * radius;
        Vector3 top = capsuleFoot +
                      Vector3.up * Mathf.Max(radius, exitCapsuleHeight - radius);

        int overlapCount = Physics.OverlapCapsuleNonAlloc(
            bottom,
            top,
            radius,
            exitOverlaps,
            exitCollisionLayers,
            QueryTriggerInteraction.Collide
        );

        if (overlapCount == exitOverlaps.Length)
            return false;

        for (int i = 0; i < overlapCount; i++)
        {
            Collider overlap = exitOverlaps[i];
            if (overlap == null || overlap == groundCollider ||
                BelongsToPlayer(overlap.transform))
                continue;

            VehicleCameraMount overlappedVehicle =
                overlap.GetComponentInParent<VehicleCameraMount>();
            if (overlap.isTrigger)
            {
                if (overlappedVehicle == null || overlappedVehicle == exitingVehicle)
                    continue;

                return false;
            }

            return false;
        }

        return true;
    }

    private void CachePlayerCapsuleSize()
    {
        if (PlayerRoot == null)
            return;

        if (characterController != null)
        {
            Vector3 scale = characterController.transform.lossyScale;
            exitCapsuleRadius = characterController.radius *
                                Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            exitCapsuleHeight = Mathf.Max(
                characterController.height * Mathf.Abs(scale.y),
                exitCapsuleRadius * 2f
            );
            Vector3 worldCenter = characterController.transform.TransformPoint(
                characterController.center
            );
            Vector3 capsuleFoot = worldCenter - Vector3.up * (exitCapsuleHeight * 0.5f);
            playerCapsuleFootOffset = PlayerRoot.transform.InverseTransformPoint(capsuleFoot);
            return;
        }

        CapsuleCollider capsule = PlayerRoot.GetComponentInChildren<CapsuleCollider>(true);
        if (capsule == null)
            return;

        Vector3 capsuleScale = capsule.transform.lossyScale;
        exitCapsuleRadius = capsule.radius *
                            Mathf.Max(Mathf.Abs(capsuleScale.x), Mathf.Abs(capsuleScale.z));
        exitCapsuleHeight = Mathf.Max(
            capsule.height * Mathf.Abs(capsuleScale.y),
            exitCapsuleRadius * 2f
        );
        Vector3 capsuleCenter = capsule.transform.TransformPoint(capsule.center);
        Vector3 capsuleColliderFoot =
            capsuleCenter - Vector3.up * (exitCapsuleHeight * 0.5f);
        playerCapsuleFootOffset =
            PlayerRoot.transform.InverseTransformPoint(capsuleColliderFoot);
    }

    private bool BelongsToVehicle(Transform candidate, VehicleCameraMount vehicle)
    {
        Transform vehicleRoot = vehicle.transform;
        return candidate == vehicleRoot || candidate.IsChildOf(vehicleRoot);
    }

    private bool BelongsToPlayer(Transform candidate)
    {
        Transform playerRoot = PlayerRoot.transform;
        return candidate == playerRoot || candidate.IsChildOf(playerRoot);
    }
}
