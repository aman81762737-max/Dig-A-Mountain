
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Rigidbody))]
public class TitanRockbreakerController : MonoBehaviour
{
    [Header("Vehicle Movement")]
    [SerializeField] private float forwardSpeed = 8f;
    [SerializeField] private float reverseSpeed = 4f;
    [SerializeField] private float acceleration = 3f;
    [SerializeField] private float braking = 7f;
    [SerializeField] private float turnSpeed = 65f;

    [Tooltip("Vehicle front: local +Z = (0,0,1), local -Z = (0,0,-1).")]
    [SerializeField] private Vector3 localForward = Vector3.forward;

    [SerializeField] private float steeringDirection = 1f;

    [Header("Excavator Rig - Assign Actual Pivot Transforms")]
    [SerializeField] private Transform swing;
    [SerializeField] private Transform boom;
    [Tooltip("The existing breaker transform. If empty, the controller finds a child named breaker.")]
    [SerializeField] private Transform breakerPivot;

    [Header("Swing Settings")]
    [SerializeField] private Vector3 swingRotationAxis = Vector3.up;
    [SerializeField] private float swingSpeed = 45f;

    [Header("Boom Settings")]
    [Tooltip("Usually local X, but check your model's pivot axes.")]
    [SerializeField] private Vector3 boomRotationAxis = Vector3.right;
    [Tooltip("Hold R to raise the boom and B to lower it. F exits the vehicle.")]
    [SerializeField] private float boomSpeed = 30f;
    [SerializeField] private float minBoomAngle = -25f;
    [SerializeField] private float maxBoomAngle = 45f;
    [SerializeField] private float boomDirection = 1f;

    [Header("Breaker Settings")]
    [Tooltip("T rotates the breaker up and G rotates it down around local X.")]
    [SerializeField] private Vector3 breakerRotationAxis = Vector3.right;
    [SerializeField] private float breakerSpeed = 35f;
    [SerializeField] private float minBreakerAngle = -45f;
    [SerializeField] private float maxBreakerAngle = 45f;
    [SerializeField] private float breakerDirection = 1f;

    [Header("Physics")]
    [SerializeField] private float groundDrag = 2f;
    [SerializeField] private float movingDrag = 0.5f;

    private Rigidbody rb;
    private VehicleCameraMount cameraMount;

    private float throttleInput;
    private float steeringInput;
    private float currentSpeed;

    private float swingInput;
    private float boomInput;
    private float breakerInput;

    private float currentSwingAngle;
    private float currentBoomAngle;
    private float currentBreakerAngle;

    private Quaternion swingRestRotation;
    private Quaternion boomRestRotation;
    private Quaternion breakerRestRotation;

    public float CurrentSpeed => currentSpeed;

    public float Speed01 =>
        forwardSpeed > 0f
            ? Mathf.Clamp01(Mathf.Abs(currentSpeed) / forwardSpeed)
            : 0f;

    public Vector3 WorldForward =>
        transform.TransformDirection(GetLocalForward()).normalized;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        cameraMount = GetComponentInParent<VehicleCameraMount>();

        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.constraints |= RigidbodyConstraints.FreezeRotationX |
                          RigidbodyConstraints.FreezeRotationZ;
        rb.isKinematic = cameraMount == null || !cameraMount.IsOccupied;

        if (cameraMount == null)
            Debug.LogError(
                "TitanRockbreaker: Add VehicleCameraMount to this vehicle before controlling it.",
                this
            );

        // Capture the original rig poses.
        if (swing != null)
            swingRestRotation = swing.localRotation;

        if (boom != null)
            boomRestRotation = boom.localRotation;

        if (breakerPivot == null)
            breakerPivot = FindBreakerTransform();

        if (breakerPivot != null)
            breakerRestRotation = breakerPivot.localRotation;
        else
            Debug.LogWarning(
                "TitanRockbreaker: Assign the existing breaker transform to enable T/G rotation.",
                this
            );

        if (boom == null)
            Debug.LogError("TitanRockbreaker: Boom pivot is not assigned!", this);

        if (swing == null)
            Debug.LogWarning("TitanRockbreaker: Swing pivot is not assigned.", this);
    }

    private void Update()
    {
        if (!IsOccupied())
        {
            ClearInput();
            return;
        }

        ReadVehicleInput();
        ReadArmInput();
        AnimateExcavator();
    }

    private void FixedUpdate()
    {
        if (!IsOccupied())
        {
            ClearInput();
            currentSpeed = 0f;

            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
            }

            return;
        }

        if (rb.isKinematic)
            rb.isKinematic = false;

        MoveVehicle();
        RotateVehicle();
        UpdateDrag();
    }

    private bool IsOccupied()
    {
        return cameraMount != null && cameraMount.IsOccupied;
    }

    private void ClearInput()
    {
        throttleInput = 0f;
        steeringInput = 0f;
        swingInput = 0f;
        boomInput = 0f;
        breakerInput = 0f;
    }

    private void ReadVehicleInput()
    {
        Keyboard keyboard = Keyboard.current;

        if (keyboard == null)
        {
            throttleInput = 0f;
            steeringInput = 0f;
            return;
        }

        throttleInput = 0f;

        if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed)
            throttleInput += 1f;

        if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed)
            throttleInput -= 1f;

        steeringInput = 0f;

        if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed)
            steeringInput -= 1f;

        if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed)
            steeringInput += 1f;
    }

    private void ReadArmInput()
    {
        Keyboard keyboard = Keyboard.current;

        swingInput = 0f;
        boomInput = 0f;
        breakerInput = 0f;

        if (keyboard == null)
            return;

        if (keyboard.qKey.isPressed) swingInput -= 1f;
        if (keyboard.eKey.isPressed) swingInput += 1f;

        if (keyboard.rKey.isPressed) boomInput += 1f;
        if (keyboard.bKey.isPressed) boomInput -= 1f;

        if (keyboard.tKey.isPressed) breakerInput += 1f;
        if (keyboard.gKey.isPressed) breakerInput -= 1f;
    }

    private void MoveVehicle()
    {
        float targetSpeed = 0f;

        if (throttleInput > 0f)
            targetSpeed = throttleInput * forwardSpeed;
        else if (throttleInput < 0f)
            targetSpeed = throttleInput * reverseSpeed;

        float rate = Mathf.Abs(throttleInput) > 0.01f
            ? acceleration
            : braking;

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            rate * Time.fixedDeltaTime
        );

        Vector3 velocity = rb.linearVelocity;
        Vector3 forward = rb.rotation * GetLocalForward();
        velocity.x = forward.x * currentSpeed;
        velocity.z = forward.z * currentSpeed;
        rb.linearVelocity = velocity;
    }

    private void RotateVehicle()
    {
        if (Mathf.Abs(steeringInput) < 0.01f)
            return;

        float speedFactor = Mathf.Clamp(
            Mathf.Abs(currentSpeed) /
            Mathf.Max(1f, forwardSpeed * 0.25f),
            0.25f,
            1f
        );

        float forwardSign = Mathf.Sign(GetLocalForward().z);

        if (Mathf.Abs(forwardSign) < 0.01f)
            forwardSign = 1f;

        float yaw =
            -steeringInput *
            steeringDirection *
            forwardSign *
            turnSpeed *
            speedFactor *
            Time.fixedDeltaTime;

        rb.MoveRotation(
            rb.rotation * Quaternion.Euler(0f, yaw, 0f)
        );
    }

    private void UpdateDrag()
    {
        rb.linearDamping = Mathf.Abs(currentSpeed) < 0.1f
            ? groundDrag
            : movingDrag;
    }

    private void AnimateExcavator()
    {
        float dt = Time.deltaTime;

        // Swing: always calculate from the original pose.
        if (swing != null)
        {
            currentSwingAngle += swingInput * swingSpeed * dt;

            swing.localRotation =
                swingRestRotation *
                Quaternion.AngleAxis(
                    currentSwingAngle,
                    swingRotationAxis.normalized
                );
        }

        // Boom: maintain an independent angle instead of reading Euler angles.
        if (boom != null)
        {
            currentBoomAngle = Mathf.Clamp(
                currentBoomAngle +
                boomInput * boomSpeed * boomDirection * dt,
                minBoomAngle,
                maxBoomAngle
            );

            boom.localRotation =
                boomRestRotation *
                Quaternion.AngleAxis(
                    currentBoomAngle,
                    boomRotationAxis.normalized
                );
        }

        if (breakerPivot != null)
        {
            currentBreakerAngle = Mathf.Clamp(
                currentBreakerAngle +
                breakerInput * breakerSpeed * breakerDirection * dt,
                minBreakerAngle,
                maxBreakerAngle
            );

            breakerPivot.localRotation =
                breakerRestRotation *
                Quaternion.AngleAxis(
                    currentBreakerAngle,
                    breakerRotationAxis.normalized
                );
        }
    }

    private Transform FindBreakerTransform()
    {
        Transform[] children = transform.GetComponentsInChildren<Transform>(true);

        for (int i = 0; i < children.Length; i++)
        {
            if (string.Equals(
                    children[i].name,
                    "breaker",
                    System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    children[i].name,
                    "breakerPivot",
                    System.StringComparison.OrdinalIgnoreCase))
            {
                return children[i];
            }
        }

        return null;
    }

    private Vector3 GetLocalForward()
    {
        if (localForward.sqrMagnitude < 0.001f)
            return Vector3.forward;

        return localForward.normalized;
    }
}
