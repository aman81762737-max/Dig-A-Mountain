using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Camera))]
public class VehicleCameraController : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;
    [SerializeField] private IVehicleController vehicleController;

    [Header("Orbit")]
    [SerializeField, Min(0f)] private float distance = 7f;
    [SerializeField, Min(0f)] private float minDistance = 3f;
    [SerializeField, Min(0f)] private float maxDistance = 12f;
    [SerializeField, Min(0f)] private float zoomSensitivity = 1.5f;
    [SerializeField, Range(-89f, 0f)] private float minPitch = -85f;
    [SerializeField, Range(0f, 89f)] private float maxPitch = 85f;
    [SerializeField, Range(-89f, 89f)] private float startingPitch = 15f;
    [SerializeField, Min(0f)] private float mouseSensitivity = 0.12f;
    [SerializeField] private bool orbitOnlyWhileRightMouseHeld;
    [SerializeField, Min(0f)] private float recenterDelay = 2f;
    [SerializeField, Min(0f)] private float recenterSpeed = 4f;

    [Header("Framing")]
    [SerializeField, Min(0f)] private float targetHeight = 2.5f;
    [SerializeField] private float verticalOffset = 0.35f;
    [SerializeField] private float shoulderOffset = 0.9f;
    [SerializeField, Min(0f)] private float lookAhead = 0.5f;
    [SerializeField, Min(0f)] private float speedDistanceBoost = 1.25f;
    [SerializeField, Min(0f)] private float followSmoothTime = 0.12f;
    [SerializeField, Min(0f)] private float rotationSharpness = 12f;
    [SerializeField, Min(0f)] private float shoulderSwapSharpness = 8f;

    [Header("Speed Response")]
    [SerializeField, Min(0f)] private float speedFovBoost = 8f;
    [SerializeField, Min(1f)] private float maximumFieldOfView = 85f;
    [SerializeField, Min(0f)] private float fieldOfViewSmoothTime = 0.25f;

    [Header("Collision")]
    [SerializeField] private LayerMask collisionLayers = Physics.DefaultRaycastLayers;
    [SerializeField, Min(0.01f)] private float collisionRadius = 0.25f;
    [SerializeField, Min(0f)] private float collisionPadding = 0.12f;
    [SerializeField, Min(0.01f)] private float minimumCollisionDistance = 0.2f;

    private const int MaxCollisionHits = 16;
    private readonly RaycastHit[] collisionHits = new RaycastHit[MaxCollisionHits];

    private Camera controlledCamera;
    private Transform targetRoot;
    private float yaw;
    private float pitch;
    private float currentDistance;
    private float currentShoulderSide = 1f;
    private float desiredShoulderSide = 1f;
    private float timeSinceOrbitInput;
    private float baseFieldOfView;
    private float fieldOfViewVelocity;
    private float lastSpeed01;
    private Vector3 positionVelocity;
    private bool initialized;
    private bool hasCameraPose;
    private bool cameraWasActive;

    internal IVehicleController VehicleController
    {
        get
        {
            if (vehicleController != null)
                return vehicleController;

            if (target != null)
            {
                vehicleController = target.GetComponentInParent<IVehicleController>();
                if (vehicleController == null)
                    vehicleController = target.GetComponentInChildren<IVehicleController>(true);
            }
            else
            {
                vehicleController = FindVehicleControllerInAncestors();
            }

            return vehicleController;
        }
    }

    private IVehicleController FindVehicleControllerInAncestors()
    {
        for (Transform ancestor = transform.parent;
             ancestor != null;
             ancestor = ancestor.parent)
        {
            IVehicleController found =
                ancestor.GetComponentInChildren<IVehicleController>(true);
            if (found != null)
                return found;
        }

        return null;
    }

    private void Awake()
    {
        controlledCamera = GetComponent<Camera>();

        if (vehicleController == null)
        {
            if (target != null)
            {
                vehicleController = target.GetComponentInParent<IVehicleController>();
                if (vehicleController == null)
                    vehicleController = target.GetComponentInChildren<IVehicleController>(true);
            }
            else
            {
                vehicleController = FindVehicleControllerInAncestors();
            }
        }

        if (target == null && vehicleController != null)
            target = (vehicleController as Component)?.transform;

        if (target == null)
        {
            Debug.LogError("VehicleCameraController: Assign a target transform.", this);
            enabled = false;
            return;
        }

        targetRoot = vehicleController != null
            ? (vehicleController as Component)?.transform ?? target
            : target;

        Vector3 forward = GetTargetForward();
        yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        pitch = Mathf.Clamp(startingPitch, minPitch, maxPitch);
        currentDistance = Mathf.Clamp(distance, minDistance, maxDistance);
        baseFieldOfView = controlledCamera.fieldOfView;
        timeSinceOrbitInput = recenterDelay;
        initialized = true;
    }

    private void LateUpdate()
    {
        if (!initialized || target == null)
            return;

        if (!controlledCamera.enabled)
        {
            cameraWasActive = false;
            return;
        }

        if (!cameraWasActive)
        {
            hasCameraPose = false;
            positionVelocity = Vector3.zero;
            cameraWasActive = true;
        }

        ReadCameraInput();
        UpdateAutoRecenter();
        UpdateCamera(Time.deltaTime);
    }

    private void ReadCameraInput()
    {
        Mouse mouse = Mouse.current;

        if (mouse != null)
        {
            bool canOrbit = !orbitOnlyWhileRightMouseHeld ||
                            mouse.rightButton.isPressed;

            if (canOrbit)
            {
                Vector2 mouseDelta = mouse.delta.ReadValue();
                if (mouseDelta.sqrMagnitude > 0f)
                {
                    yaw += mouseDelta.x * mouseSensitivity;
                    pitch = Mathf.Clamp(
                        pitch - mouseDelta.y * mouseSensitivity,
                        minPitch,
                        maxPitch
                    );
                    timeSinceOrbitInput = 0f;
                }
            }

            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f)
                currentDistance = Mathf.Clamp(
                    currentDistance - scroll * zoomSensitivity * 0.01f,
                    minDistance,
                    maxDistance
                );
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard == null)
            return;

        if (keyboard.cKey.wasPressedThisFrame)
            timeSinceOrbitInput = recenterDelay;

        if (keyboard.xKey.wasPressedThisFrame)
            desiredShoulderSide *= -1f;
    }

    private void UpdateAutoRecenter()
    {
        Mouse mouse = Mouse.current;
        if (mouse != null &&
            (mouse.leftButton.isPressed ||
             mouse.rightButton.isPressed ||
             mouse.middleButton.isPressed ||
             mouse.forwardButton.isPressed ||
             mouse.backButton.isPressed))
        {
            timeSinceOrbitInput = 0f;
            return;
        }

        timeSinceOrbitInput += Time.deltaTime;
        if (timeSinceOrbitInput < recenterDelay)
            return;

        Vector3 forward = GetTargetForward();
        float targetYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        float blend = 1f - Mathf.Exp(-recenterSpeed * Time.deltaTime);
        yaw = Mathf.LerpAngle(yaw, targetYaw, blend);
    }

    private void UpdateCamera(float deltaTime)
    {
        if (deltaTime <= 0f)
            return;

        lastSpeed01 = vehicleController != null
            ? vehicleController.Speed01
            : 0f;

        currentShoulderSide = Mathf.Lerp(
            currentShoulderSide,
            desiredShoulderSide,
            1f - Mathf.Exp(-shoulderSwapSharpness * deltaTime)
        );

        Vector3 forward = GetTargetForward();
        Vector3 pivot = target.position + target.up * targetHeight;
        Vector3 focusPoint = pivot + forward * (lookAhead * lastSpeed01);
        Quaternion orbit = Quaternion.Euler(pitch, yaw, 0f);
        float followDistance = Mathf.Clamp(
            currentDistance + speedDistanceBoost * lastSpeed01,
            minDistance,
            maxDistance + speedDistanceBoost
        );

        Vector3 cameraOffset = orbit * new Vector3(
            shoulderOffset * currentShoulderSide,
            verticalOffset,
            -followDistance
        );
        Vector3 desiredPosition = pivot + cameraOffset;
        desiredPosition = ResolveObstruction(pivot, desiredPosition);

        float targetFov = Mathf.Min(
            baseFieldOfView + speedFovBoost * lastSpeed01,
            maximumFieldOfView
        );

        if (!hasCameraPose)
        {
            transform.position = desiredPosition;
            transform.rotation = Quaternion.LookRotation(
                focusPoint - transform.position,
                Vector3.up
            );
            controlledCamera.fieldOfView = targetFov;
            hasCameraPose = true;
            return;
        }

        Vector3 smoothedPosition = Vector3.SmoothDamp(
            transform.position,
            desiredPosition,
            ref positionVelocity,
            followSmoothTime,
            Mathf.Infinity,
            deltaTime
        );
        transform.position = ResolveObstruction(pivot, smoothedPosition);

        Quaternion desiredRotation = Quaternion.LookRotation(
            focusPoint - transform.position,
            Vector3.up
        );
        float rotationBlend = 1f - Mathf.Exp(-rotationSharpness * deltaTime);
        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            desiredRotation,
            rotationBlend
        );

        controlledCamera.fieldOfView = Mathf.SmoothDamp(
            controlledCamera.fieldOfView,
            targetFov,
            ref fieldOfViewVelocity,
            fieldOfViewSmoothTime,
            Mathf.Infinity,
            deltaTime
        );
    }

    private Vector3 ResolveObstruction(Vector3 origin, Vector3 desiredPosition)
    {
        Vector3 offset = desiredPosition - origin;
        float castDistance = offset.magnitude;
        if (castDistance <= minimumCollisionDistance)
            return desiredPosition;

        Vector3 direction = offset / castDistance;
        int hitCount = Physics.SphereCastNonAlloc(
            origin,
            collisionRadius,
            direction,
            collisionHits,
            castDistance,
            collisionLayers,
            QueryTriggerInteraction.Ignore
        );

        float nearestDistance = castDistance;
        bool obstructed = false;

        for (int i = 0; i < hitCount; i++)
        {
            Transform hitTransform = collisionHits[i].transform;
            if (hitTransform == targetRoot || hitTransform.IsChildOf(targetRoot))
                continue;

            if (collisionHits[i].distance < nearestDistance)
            {
                nearestDistance = collisionHits[i].distance;
                obstructed = true;
            }
        }

        if (!obstructed)
            return desiredPosition;

        float safeDistance = Mathf.Max(
            minimumCollisionDistance,
            nearestDistance - collisionPadding
        );
        return origin + direction * safeDistance;
    }

    private Vector3 GetTargetForward()
    {
        Vector3 forward = vehicleController != null
            ? vehicleController.WorldForward
            : target.forward;

        forward = Vector3.ProjectOnPlane(forward, Vector3.up);
        return forward.sqrMagnitude > 0.001f
            ? forward.normalized
            : Vector3.forward;
    }

    private void OnValidate()
    {
        minDistance = Mathf.Max(0f, minDistance);
        maxDistance = Mathf.Max(minDistance, maxDistance);
        distance = Mathf.Clamp(distance, minDistance, maxDistance);
        maxPitch = Mathf.Max(minPitch, maxPitch);
        maximumFieldOfView = Mathf.Clamp(maximumFieldOfView, 1f, 179f);
    }
}
