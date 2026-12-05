using UnityEngine;
using UnityEngine.InputSystem;

public class MountRockbreaker : MonoBehaviour
{
    public bool InRange;
    public bool IsDriving;
    public GameObject PlayerRoot;

    [SerializeField] private Camera playerCamera;
    [SerializeField, Min(0.1f)] private float vehicleInteractionRange = 6f;
    [SerializeField] private LayerMask vehicleDetectionLayers = Physics.DefaultRaycastLayers;
    [SerializeField, Min(0.5f)] private float exitDistance = 3f;
    [SerializeField, Min(0.01f)] private float exitCapsuleRadius = 0.4f;
    [SerializeField, Min(0.5f)] private float exitCapsuleHeight = 1.8f;
    [SerializeField, Min(0.1f)] private float groundProbeHeight = 3f;
    [SerializeField, Min(0.1f)] private float groundProbeDistance = 12f;
    [SerializeField] private LayerMask exitCollisionLayers = Physics.DefaultRaycastLayers;

    private const int MaxExitOverlaps = 32;
    private const int MaxGroundHits = 16;
    private const int MaxNearbyColliders = 64;
    private readonly Collider[] exitOverlaps = new Collider[MaxExitOverlaps];
    private readonly RaycastHit[] groundHits = new RaycastHit[MaxGroundHits];
    private readonly Collider[] nearbyColliders = new Collider[MaxNearbyColliders];

    private VehicleCameraMount currentVehicle;
    private int preferredExitSide = 1;

    private void Awake()
    {
        if (PlayerRoot == null)
            PlayerRoot = transform.root.gameObject;

        if (playerCamera == null && PlayerRoot != null)
        {
            CubeMiningController miningController =
                PlayerRoot.GetComponentInChildren<CubeMiningController>(true);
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
        if (currentVehicle != null)
            return;

        if (PlayerRoot == null)
        {
            Debug.LogError("MountRockbreaker: Assign PlayerRoot before entering a vehicle.", this);
            InRange = false;
            return;
        }

        VehicleCameraMount nearest = FindNearestAvailableVehicle();
        InRange = nearest != null;

        Keyboard keyboard = Keyboard.current;
        if (nearest != null && keyboard != null && keyboard.fKey.wasPressedThisFrame)
            TryEnterVehicle(nearest);
    }

    private VehicleCameraMount FindNearestAvailableVehicle()
    {
        Vector3 playerPosition = PlayerRoot.transform.position;
        int colliderCount = Physics.OverlapSphereNonAlloc(
            playerPosition,
            vehicleInteractionRange,
            nearbyColliders,
            vehicleDetectionLayers,
            QueryTriggerInteraction.Collide
        );

        VehicleCameraMount nearest = null;
        float nearestDistance = float.PositiveInfinity;

        for (int i = 0; i < colliderCount; i++)
        {
            Collider nearbyCollider = nearbyColliders[i];
            if (nearbyCollider == null)
                continue;

            VehicleCameraMount candidate =
                nearbyCollider.GetComponentInParent<VehicleCameraMount>();
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.IsOccupied)
                continue;

            float candidateDistance =
                (candidate.transform.position - playerPosition).sqrMagnitude;
            if (candidateDistance < nearestDistance)
            {
                nearest = candidate;
                nearestDistance = candidateDistance;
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

        currentVehicle = nearest;
        IsDriving = true;
        InRange = false;

        if (playerCamera != null)
            playerCamera.enabled = false;

        PlayerRoot.SetActive(false);
        nearest.LockCursorForDriving();
    }

    internal void ExitVehicle(VehicleCameraMount vehicle)
    {
        if (vehicle == null || vehicle != currentVehicle || PlayerRoot == null)
            return;

        Vector3 exitPosition = FindExitPosition(vehicle);
        Vector3 facingVehicle = vehicle.transform.position - exitPosition;
        facingVehicle = Vector3.ProjectOnPlane(facingVehicle, Vector3.up);
        Quaternion exitRotation = facingVehicle.sqrMagnitude > 0.001f
            ? Quaternion.LookRotation(facingVehicle.normalized, Vector3.up)
            : PlayerRoot.transform.rotation;

        vehicle.ReleaseOccupant(this);
        currentVehicle = null;
        IsDriving = false;

        PlayerRoot.transform.SetPositionAndRotation(exitPosition, exitRotation);
        PlayerRoot.SetActive(true);

        if (playerCamera != null)
            playerCamera.enabled = true;

        InRange = false;
    }

    private Vector3 FindExitPosition(VehicleCameraMount vehicle)
    {
        Vector3 vehiclePosition = vehicle.transform.position;
        Vector3 vehicleRight = Vector3.ProjectOnPlane(vehicle.transform.right, Vector3.up);
        if (vehicleRight.sqrMagnitude < 0.001f)
            vehicleRight = Vector3.right;
        else
            vehicleRight.Normalize();

        float distance = Mathf.Max(exitDistance, GetVehicleSideClearance(vehicle) + exitCapsuleRadius);
        Vector3 fallback = vehiclePosition + vehicleRight * (preferredExitSide * distance);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            int side = attempt == 0 ? preferredExitSide : -preferredExitSide;
            Vector3 candidate = vehiclePosition + vehicleRight * (side * distance);
            candidate = FindGroundPosition(candidate, vehicle);

            if (IsExitSpaceClear(candidate, vehicle))
            {
                preferredExitSide = -side;
                return candidate;
            }
        }

        Debug.LogWarning(
            "MountRockbreaker: Both vehicle exit sides are obstructed; using the preferred side.",
            this
        );
        preferredExitSide *= -1;
        return FindGroundPosition(fallback, vehicle);
    }

    private Vector3 FindGroundPosition(Vector3 candidate, VehicleCameraMount vehicle)
    {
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
        Vector3 groundPoint = candidate;
        bool foundGround = false;

        for (int i = 0; i < hitCount; i++)
        {
            Transform hitTransform = groundHits[i].transform;
            if (BelongsToVehicle(hitTransform, vehicle) || BelongsToPlayer(hitTransform))
                continue;

            if (groundHits[i].distance < nearestHit)
            {
                nearestHit = groundHits[i].distance;
                groundPoint = groundHits[i].point;
                foundGround = true;
            }
        }

        return foundGround ? groundPoint + Vector3.up * 0.03f : candidate;
    }

    private bool IsExitSpaceClear(Vector3 playerPosition, VehicleCameraMount vehicle)
    {
        float radius = exitCapsuleRadius;
        Vector3 bottom = playerPosition + Vector3.up * (radius + 0.03f);
        Vector3 top = playerPosition +
                      Vector3.up * Mathf.Max(radius + 0.03f, exitCapsuleHeight - radius);

        int overlapCount = Physics.OverlapCapsuleNonAlloc(
            bottom,
            top,
            radius,
            exitOverlaps,
            exitCollisionLayers,
            QueryTriggerInteraction.Ignore
        );

        if (overlapCount == exitOverlaps.Length)
            return false;

        for (int i = 0; i < overlapCount; i++)
        {
            Transform overlapTransform = exitOverlaps[i].transform;
            if (!BelongsToVehicle(overlapTransform, vehicle) &&
                !BelongsToPlayer(overlapTransform))
                return false;
        }

        return true;
    }

    private float GetVehicleSideClearance(VehicleCameraMount vehicle)
    {
        Collider[] vehicleColliders = vehicle.transform.GetComponentsInChildren<Collider>();
        Vector3 right = Vector3.ProjectOnPlane(vehicle.transform.right, Vector3.up);
        if (right.sqrMagnitude < 0.001f)
            right = Vector3.right;
        else
            right.Normalize();
        float sideExtent = 0f;

        foreach (Collider vehicleCollider in vehicleColliders)
        {
            if (vehicleCollider == null || vehicleCollider.isTrigger)
                continue;

            Bounds bounds = vehicleCollider.bounds;
            Vector3 extents = bounds.extents;
            float projectedExtent =
                Mathf.Abs(right.x) * extents.x +
                Mathf.Abs(right.y) * extents.y +
                Mathf.Abs(right.z) * extents.z;
            float centerOffset = Mathf.Abs(
                Vector3.Dot(bounds.center - vehicle.transform.position, right)
            );
            sideExtent = Mathf.Max(sideExtent, centerOffset + projectedExtent);
        }

        return sideExtent + 0.5f;
    }

    private void CachePlayerCapsuleSize()
    {
        if (PlayerRoot == null)
            return;

        CharacterController characterController =
            PlayerRoot.GetComponentInChildren<CharacterController>(true);
        if (characterController != null)
        {
            Vector3 scale = characterController.transform.lossyScale;
            exitCapsuleRadius = characterController.radius *
                                Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            exitCapsuleHeight = Mathf.Max(
                characterController.height * Mathf.Abs(scale.y),
                exitCapsuleRadius * 2f
            );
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
