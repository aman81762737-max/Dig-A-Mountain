using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
public class TitanRockbreakerChiselMiner : MonoBehaviour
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
    [Tooltip("How far ahead of the chisel tip to detect mineable terrain, in world units.")]
    [SerializeField, Min(0f)] private float miningRange = 1.5f;
    [SerializeField, Min(0f)] private float tipRayBackstep = 0.05f;
    [SerializeField, Min(0f)] private float collisionSkin = 0.005f;

    private const int MaxQueryHits = 32;
    private readonly RaycastHit[] queryHits = new RaycastHit[MaxQueryHits];

    private Collider chiselCollider;
    private BoxCollider chiselBox;
    private Renderer chiselRenderer;
    private Transform chiselBodyRoot;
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
                "TitanRockbreakerChiselMiner: Assign the existing Chisel transform or add this component to the TitanRockbreaker root.",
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
                "TitanRockbreakerChiselMiner: Chisel needs a collider or renderer so terrain contact can be checked.",
                chisel
            );
            enabled = false;
            return;
        }

        if (localStrikeAxis.sqrMagnitude < 0.001f)
        {
            Debug.LogError(
                "TitanRockbreakerChiselMiner: Local Strike Axis must point along the chisel.",
                this
            );
            enabled = false;
            return;
        }

        localStrikeAxis.Normalize();
        Rigidbody chiselBody = chisel.GetComponentInParent<Rigidbody>();
        chiselBodyRoot = chiselBody != null ? chiselBody.transform : chisel.root;
        chiselRestLocalPosition = chisel.localPosition;
    }

    private void Update()
    {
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
        float backstep = Mathf.Max(0f, tipRayBackstep);
        float castDistance = backstep + Mathf.Max(0f, miningRange);
        if (castDistance <= 0f)
            return false;

        Vector3 castOrigin = tipPosition - strikeDirection * backstep;
        int hitCount = Physics.SphereCastNonAlloc(
            castOrigin,
            tipContactRadius,
            strikeDirection,
            queryHits,
            castDistance,
            mineableLayers,
            QueryTriggerInteraction.Ignore
        );

        int nearestHitIndex = -1;
        float nearestDistance = float.PositiveInfinity;
        for (int i = 0; i < hitCount; i++)
        {
            Collider hitCollider = queryHits[i].collider;
            if (hitCollider == null ||
                IsChiselVehicleCollider(hitCollider) ||
                queryHits[i].distance >= nearestDistance)
                continue;

            nearestDistance = queryHits[i].distance;
            nearestHitIndex = i;
        }

        if (nearestHitIndex < 0 ||
            !TryGetMineableTerrain(queryHits[nearestHitIndex].collider, out terrain))
        {
            return false;
        }

        digPosition = queryHits[nearestHitIndex].point;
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
        Gizmos.DrawLine(
            tipPosition - direction * tipRayBackstep,
            tipPosition + direction * miningRange
        );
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
        tipRayBackstep = Mathf.Max(0f, tipRayBackstep);
        collisionSkin = Mathf.Max(0f, collisionSkin);
    }
}
