using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Rigidbody))]
public class RockbreakerController : MonoBehaviour, IVehicleController, IVehicleEngine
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

    [Header("Vehicle Controls")]
    [SerializeField] private Key forwardKey = Key.W;
    [SerializeField] private Key forwardAlternateKey = Key.UpArrow;
    [SerializeField] private Key reverseKey = Key.S;
    [SerializeField] private Key reverseAlternateKey = Key.DownArrow;
    [SerializeField] private Key steerLeftKey = Key.A;
    [SerializeField] private Key steerLeftAlternateKey = Key.LeftArrow;
    [SerializeField] private Key steerRightKey = Key.D;
    [SerializeField] private Key steerRightAlternateKey = Key.RightArrow;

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

    [Header("Rig Controls")]
    [SerializeField] private Key swingLeftKey = Key.Q;
    [SerializeField] private Key swingRightKey = Key.E;
    [SerializeField] private Key boomUpKey = Key.R;
    [SerializeField] private Key boomDownKey = Key.B;
    [SerializeField] private Key breakerUpKey = Key.T;
    [SerializeField] private Key breakerDownKey = Key.G;

    [Header("Physics")]
    [SerializeField] private float groundDrag = 2f;
    [SerializeField] private float movingDrag = 0.5f;

    [Header("Engine")]
    [SerializeField] private Key engineToggleKey = Key.I;
    [SerializeField, Min(0.1f)] private float engineStartDuration = 4.2f;
    [SerializeField, Min(0.1f)] private float engineStopDuration = 2.4f;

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

    private bool engineRunning;
    private bool engineCranking;
    private bool engineStopping;
    private float engineTimer;

    public float CurrentSpeed => currentSpeed;

    public float Speed01 =>
        forwardSpeed > 0f
            ? Mathf.Clamp01(Mathf.Abs(currentSpeed) / forwardSpeed)
            : 0f;

    public Vector3 WorldForward =>
        transform.TransformDirection(GetLocalForward()).normalized;

    public bool EngineRunning => engineRunning;
    public bool EngineStarting => engineCranking;

    private void Awake()
    {
        // Moving tracks and wheels: AutoTracks.cs follows however this vehicle moves.
        if (GetComponentInChildren<AutoTracks>(true) == null)
            gameObject.AddComponent<AutoTracks>();

        rb = GetComponent<Rigidbody>();
        if (rb.mass < 2500f)
            rb.mass = 12000f;
        cameraMount = GetComponentInParent<VehicleCameraMount>();
        if (cameraMount == null)
            cameraMount = GetComponentInChildren<VehicleCameraMount>(true);

        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.constraints |= RigidbodyConstraints.FreezeRotationX |
                          RigidbodyConstraints.FreezeRotationZ;
        rb.isKinematic = cameraMount == null || !cameraMount.IsOccupied;

        if (cameraMount == null)
            Debug.LogError(
                "RockbreakerController: Add VehicleCameraMount to this vehicle before controlling it.",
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
                "RockbreakerController: Assign the existing breaker transform to enable T/G rotation.",
                this
            );

        if (boom == null)
            Debug.LogError("RockbreakerController: Boom pivot is not assigned!", this);

        if (swing == null)
            Debug.LogWarning("RockbreakerController: Swing pivot is not assigned.", this);
    }

    private void Update()
    {
        TickEngine();

        if (!IsOccupied())
        {
            ClearInput();
            return;
        }

        ReadVehicleInput();
        ReadArmInput();
        ReadEngineInput();
        AnimateExcavator();

        if (!engineRunning)
            ClearInput();
    }

    private void TickEngine()
    {
        if (engineCranking)
        {
            engineTimer -= Time.deltaTime;
            if (engineTimer <= 0f)
            {
                engineCranking = false;
                engineRunning = true;
            }
        }
        else if (engineStopping)
        {
            engineTimer -= Time.deltaTime;
            if (engineTimer <= 0f)
                engineStopping = false;
        }
    }

    private void ReadEngineInput()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || engineToggleKey == Key.None ||
            !keyboard[engineToggleKey].wasPressedThisFrame ||
            engineCranking || engineStopping)
        {
            return;
        }

        if (engineRunning)
        {
            engineRunning = false;
            engineStopping = true;
            engineTimer = engineStopDuration;
        }
        else
        {
            engineCranking = true;
            engineTimer = engineStartDuration;
        }
    }

    private void FixedUpdate()
    {
        if (!IsOccupied() || !engineRunning)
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

        if (IsPressed(keyboard, forwardKey, forwardAlternateKey))
            throttleInput += 1f;

        if (IsPressed(keyboard, reverseKey, reverseAlternateKey))
            throttleInput -= 1f;

        steeringInput = 0f;

        if (IsPressed(keyboard, steerLeftKey, steerLeftAlternateKey))
            steeringInput -= 1f;

        if (IsPressed(keyboard, steerRightKey, steerRightAlternateKey))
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

        if (IsPressed(keyboard, swingLeftKey)) swingInput -= 1f;
        if (IsPressed(keyboard, swingRightKey)) swingInput += 1f;

        if (IsPressed(keyboard, boomUpKey)) boomInput += 1f;
        if (IsPressed(keyboard, boomDownKey)) boomInput -= 1f;

        if (IsPressed(keyboard, breakerUpKey)) breakerInput += 1f;
        if (IsPressed(keyboard, breakerDownKey)) breakerInput -= 1f;
    }

    private static bool IsPressed(Keyboard keyboard, Key primary, Key alternate = Key.None)
    {
        return (primary != Key.None && keyboard[primary].isPressed) ||
               (alternate != Key.None && keyboard[alternate].isPressed);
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