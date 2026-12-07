using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
public class RockbreakerChiselMiner : MonoBehaviour
{
    [Header("Chisel")]
    [SerializeField] private Transform chisel;
    [Tooltip("Local axis from the chisel body toward its cutting end.")]
    [SerializeField] private Vector3 localStrikeAxis = Vector3.back;
    [SerializeField, Min(0f)] private float strokeDistance = 0.2f;
    [SerializeField, Min(0.1f)] private float strokesPerSecond = 6f;
    [SerializeField, Min(0.1f)] private float retractSpeed = 0.6f;

    [Header("Tip Mining")]
    [SerializeField] private LayerMask mineableLayers = ~0;
    [SerializeField, Min(0.01f)] private float digRadius = 0.18f;
    [SerializeField, Min(0.01f)] private float miningInterval = 0.12f;
    [SerializeField, Min(0.001f)] private float tipContactRadius = 0.035f;
    [FormerlySerializedAs("tipReach")]
    [Tooltip("How far from the chisel tip mineable terrain can be, in world units.")]
    [SerializeField, Min(0f)] private float miningRange = 1.5f;
    [SerializeField, Min(0f)] private float collisionSkin = 0.005f;

    private const int MaxQueryHits = 32;
    private readonly RaycastHit[] queryHits = new RaycastHit[MaxQueryHits];
    private Collider[] overlapHits = new Collider[MaxQueryHits];

    private Collider chiselCollider;
    private BoxCollider chiselBox;
    private Renderer chiselRenderer;
    private Transform chiselBodyRoot;
    private VehicleCameraMount vehicleMount;
    private Vector3 chiselRestLocalPosition;
    private float strokePhase;
    private float currentStroke;
    private float nextMiningTime;
    private bool wasStriking;

    private void Awake()
    {
        Transform visibleChisel = FindChisel();
        if (visibleChisel != null)
            chisel = visibleChisel;

        if (chisel == null)
        {
            Debug.LogError(
                "RockbreakerChiselMiner: Assign the existing Chisel transform or add this component to the rockbreaker root.",
                this
            );
            enabled = false;
            return;
        }

        chiselCollider = chisel.GetComponent<Collider>();
        chiselBox = chiselCollider as BoxCollider;
        chiselRenderer = chisel.GetComponent<Renderer>();
        if (chiselCollider == null && chiselRenderer == null)
        {
            Debug.LogError(
                "RockbreakerChiselMiner: Chisel needs a collider or renderer so terrain contact can be checked.",
                chisel
            );
            enabled = false;
            return;
        }

        if (localStrikeAxis.sqrMagnitude < 0.001f)
        {
            Debug.LogError(
                "RockbreakerChiselMiner: Local Strike Axis must point along the chisel.",
                this
            );
            enabled = false;
            return;
        }

        localStrikeAxis.Normalize();
        vehicleMount = GetComponentInParent<VehicleCameraMount>();
        if (vehicleMount == null)
        {
            Debug.LogError(
                "RockbreakerChiselMiner: Add this miner under the vehicle's VehicleCameraMount so it can stop when the player exits.",
                this
            );
            enabled = false;
            return;
        }

        Rigidbody chiselBody = chisel.GetComponentInParent<Rigidbody>();
        chiselBodyRoot = chiselBody != null ? chiselBody.transform : chisel.root;
        chiselRestLocalPosition = chisel.localPosition;
    }

    private void Update()
    {
        if (!vehicleMount.IsOccupied)
        {
            strokePhase = 0f;
            currentStroke = 0f;
            wasStriking = false;
            chisel.localPosition = chiselRestLocalPosition;
            return;
        }

        Mouse mouse = Mouse.current;
        bool striking = mouse != null && mouse.leftButton.isPressed;

        AnimateChisel(striking, Time.deltaTime);

        if (!striking || Time.time < nextMiningTime)
            return;

        if (!TryFindMineable(out MineableTerrain terrain, out Vector3 digPosition))
            return;

        terrain.Dig(digPosition, digRadius);
        nextMiningTime = Time.time + miningInterval;
    }

    private void AnimateChisel(bool striking, float deltaTime)
    {
        if (striking)
        {
            if (!wasStriking)
                strokePhase = 0f;

            strokePhase += strokesPerSecond * Mathf.PI * 2f * deltaTime;
            currentStroke = strokeDistance * (0.5f - 0.5f * Mathf.Cos(strokePhase));
        }
        else
        {
            strokePhase = 0f;
            currentStroke = Mathf.MoveTowards(
                currentStroke,
                0f,
                retractSpeed * deltaTime
            );
        }

        wasStriking = striking;
        Vector3 parentAxis = chisel.localRotation * localStrikeAxis;
        Vector3 targetLocalPosition =
            chiselRestLocalPosition + parentAxis * currentStroke;
        MoveChiselWithoutPenetrating(targetLocalPosition);
    }

    private void MoveChiselWithoutPenetrating(Vector3 targetLocalPosition)
    {
        Vector3 localDelta = targetLocalPosition - chisel.localPosition;
        Transform chiselParent = chisel.parent;
        Vector3 worldDelta = chiselParent != null
            ? chiselParent.TransformVector(localDelta)
            : localDelta;
        float requestedDistance = worldDelta.magnitude;

        if (requestedDistance <= 0.0001f)
            return;

        Vector3 direction = worldDelta / requestedDistance;
        GetChiselBox(out Vector3 center, out Vector3 halfExtents, out Quaternion rotation);

        int hitCount = Physics.BoxCastNonAlloc(
            center,
            halfExtents,
            direction,
            queryHits,
            rotation,
            requestedDistance + collisionSkin,
            mineableLayers,
            QueryTriggerInteraction.Ignore
        );

        float allowedDistance = requestedDistance;
        for (int i = 0; i < hitCount; i++)
        {
            Collider hitCollider = queryHits[i].collider;
            if (hitCollider == null || !TryGetMineableTerrain(hitCollider, out _))
                continue;

            allowedDistance = Mathf.Min(
                allowedDistance,
                Mathf.Max(0f, queryHits[i].distance - collisionSkin)
            );
        }

        Vector3 safeWorldDelta = direction * allowedDistance;
        chisel.localPosition += chiselParent != null
            ? chiselParent.InverseTransformVector(safeWorldDelta)
            : safeWorldDelta;
    }

    private bool TryFindMineable(
        out MineableTerrain terrain,
        out Vector3 digPosition
    )
    {
        terrain = null;
        digPosition = default;

        Vector3 strikeDirection = chisel.TransformDirection(localStrikeAxis).normalized;
        Vector3 tipPosition = GetTipPosition(strikeDirection);
        float allowedRange = miningRange + tipContactRadius;
        float allowedRangeSquared = allowedRange * allowedRange;
        int overlapCount;
        while (true)
        {
            overlapCount = Physics.OverlapSphereNonAlloc(
                tipPosition,
                allowedRange,
                overlapHits,
                mineableLayers,
                QueryTriggerInteraction.Ignore
            );

            if (overlapCount < overlapHits.Length)
                break;

            Array.Resize(ref overlapHits, overlapHits.Length * 2);
        }

        Collider nearestTerrainCollider = null;
        Vector3 nearestSurfacePoint = default;
        float nearestDistanceSquared = float.PositiveInfinity;
        for (int i = 0; i < overlapCount; i++)
        {
            Collider hitCollider = overlapHits[i];
            if (hitCollider == null ||
                IsChiselVehicleCollider(hitCollider) ||
                !TryGetMineableTerrain(hitCollider, out _))
            {
                continue;
            }

            Vector3 surfacePoint = hitCollider.ClosestPoint(tipPosition);
            float distanceSquared = (surfacePoint - tipPosition).sqrMagnitude;
            if (distanceSquared > allowedRangeSquared ||
                distanceSquared >= nearestDistanceSquared)
                continue;

            nearestTerrainCollider = hitCollider;
            nearestSurfacePoint = surfacePoint;
            nearestDistanceSquared = distanceSquared;
        }

        if (nearestTerrainCollider == null ||
            !TryGetMineableTerrain(nearestTerrainCollider, out terrain))
            return false;

        digPosition = nearestSurfacePoint;
        return true;
    }

    private Vector3 GetTipPosition(Vector3 strikeDirection)
    {
        if (chiselBox != null)
        {
            Vector3 halfSize = chiselBox.size * 0.5f;
            Vector3 absoluteAxis = new Vector3(
                Mathf.Abs(localStrikeAxis.x),
                Mathf.Abs(localStrikeAxis.y),
                Mathf.Abs(localStrikeAxis.z)
            );
            float halfLength = Vector3.Dot(halfSize, absoluteAxis);
            Vector3 localTip = chiselBox.center + localStrikeAxis * halfLength;
            return chisel.TransformPoint(localTip);
        }

        Bounds bounds = chiselCollider != null
            ? chiselCollider.bounds
            : chiselRenderer.bounds;
        float worldHalfLength =
            Mathf.Abs(strikeDirection.x) * bounds.extents.x +
            Mathf.Abs(strikeDirection.y) * bounds.extents.y +
            Mathf.Abs(strikeDirection.z) * bounds.extents.z;
        return bounds.center + strikeDirection * worldHalfLength;
    }

    private void GetChiselBox(
        out Vector3 center,
        out Vector3 halfExtents,
        out Quaternion rotation
    )
    {
        if (chiselBox != null)
        {
            Vector3 scale = chiselBox.transform.lossyScale;
            scale = new Vector3(
                Mathf.Abs(scale.x),
                Mathf.Abs(scale.y),
                Mathf.Abs(scale.z)
            );
            center = chiselBox.transform.TransformPoint(chiselBox.center);
            halfExtents = Vector3.Scale(chiselBox.size * 0.5f, scale);
            rotation = chiselBox.transform.rotation;
            return;
        }

        Bounds bounds = chiselCollider != null
            ? chiselCollider.bounds
            : chiselRenderer.bounds;
        center = bounds.center;
        halfExtents = bounds.extents;
        rotation = Quaternion.identity;
    }

    private bool TryGetMineableTerrain(
        Collider candidate,
        out MineableTerrain terrain
    )
    {
        terrain = null;
        if (candidate == chiselCollider || candidate.transform == chisel ||
            candidate.transform.IsChildOf(chisel))
        {
            return false;
        }

        terrain = candidate.GetComponentInParent<MineableTerrain>();
        return terrain != null && terrain.isActiveAndEnabled;
    }

    private bool IsChiselVehicleCollider(Collider candidate)
    {
        return candidate.transform == chiselBodyRoot ||
               candidate.transform.IsChildOf(chiselBodyRoot);
    }

    private Transform FindChisel()
    {
        if (string.Equals(name, "Chisel", StringComparison.Ordinal))
            return transform;

        Transform[] children = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            if (string.Equals(children[i].name, "Chisel", StringComparison.Ordinal))
                return children[i];
        }

        for (int i = 0; i < children.Length; i++)
        {
            if (string.Equals(
                    children[i].name,
                    "Chisel",
                    StringComparison.OrdinalIgnoreCase))
            {
                return children[i];
            }
        }

        return null;
    }

    private void OnDrawGizmosSelected()
    {
        Transform movingChisel = chisel != null ? chisel : FindChisel();
        if (movingChisel == null)
            return;

        Vector3 axis = localStrikeAxis.sqrMagnitude > 0.001f
            ? localStrikeAxis.normalized
            : Vector3.back;
        Vector3 direction = movingChisel.TransformDirection(axis);
        Vector3 tipPosition = movingChisel.position;
        Collider collider = movingChisel.GetComponent<Collider>();
        BoxCollider box = collider as BoxCollider;
        if (box != null)
        {
            Vector3 halfSize = box.size * 0.5f;
            Vector3 absoluteAxis = new Vector3(
                Mathf.Abs(axis.x),
                Mathf.Abs(axis.y),
                Mathf.Abs(axis.z)
            );
            tipPosition = movingChisel.TransformPoint(
                box.center + axis * Vector3.Dot(halfSize, absoluteAxis)
            );
        }

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(tipPosition, tipContactRadius);
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(tipPosition, miningRange);
    }

    private void OnValidate()
    {
        if (localStrikeAxis.sqrMagnitude < 0.001f)
            localStrikeAxis = Vector3.back;

        strokeDistance = Mathf.Max(0f, strokeDistance);
        strokesPerSecond = Mathf.Max(0.1f, strokesPerSecond);
        retractSpeed = Mathf.Max(0.1f, retractSpeed);
        digRadius = Mathf.Max(0.01f, digRadius);
        miningInterval = Mathf.Max(0.01f, miningInterval);
        tipContactRadius = Mathf.Max(0.001f, tipContactRadius);
        miningRange = Mathf.Max(0f, miningRange);
        collisionSkin = Mathf.Max(0f, collisionSkin);
    }
}
