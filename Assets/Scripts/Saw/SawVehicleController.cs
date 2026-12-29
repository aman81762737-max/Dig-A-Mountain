using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Rigidbody))]
[DisallowMultipleComponent]
public class SawVehicleController : MonoBehaviour, IVehicleController
{
    public enum SpinMouseButton
    {
        Left,
        Right,
        Middle
    }

    [Header("Vehicle Movement")]
    [SerializeField, Min(0f)] private float forwardSpeed = 8f;
    [SerializeField, Min(0f)] private float reverseSpeed = 4f;
    [SerializeField, Min(0f)] private float acceleration = 3f;
    [SerializeField, Min(0f)] private float braking = 7f;
    [SerializeField, Min(0f)] private float turnSpeed = 55f;
    [SerializeField] private Vector3 localForward = Vector3.forward;
    [SerializeField] private float steeringDirection = 1f;

    [Header("Movement Controls")]
    [SerializeField] private Key forwardKey = Key.W;
    [SerializeField] private Key forwardAlternateKey = Key.UpArrow;
    [SerializeField] private Key reverseKey = Key.S;
    [SerializeField] private Key reverseAlternateKey = Key.DownArrow;
    [SerializeField] private Key steerLeftKey = Key.A;
    [SerializeField] private Key steerLeftAlternateKey = Key.LeftArrow;
    [SerializeField] private Key steerRightKey = Key.D;
    [SerializeField] private Key steerRightAlternateKey = Key.RightArrow;

    [Header("Saw Blade")]
    [SerializeField] private Transform blade;
    [SerializeField] private BoxCollider bladeCutCollider;
    [SerializeField, Min(0f)] private float bladeRotationsPerSecond = 8f;
    [SerializeField] private SpinMouseButton spinMouseButton = SpinMouseButton.Left;
    [SerializeField] private Key lockSpinKey = Key.E;
    [SerializeField, Range(0.05f, 1f)] private float cuttingSpeedMultiplier = 0.08f;
    [SerializeField, Min(0f)] private float minimumCuttingSpeed = 0.2f;

    [Header("Physics")]
    [SerializeField, Min(0f)] private float groundDrag = 2f;
    [SerializeField, Min(0f)] private float movingDrag = 0.5f;

    private Rigidbody rb;
    private VehicleCameraMount cameraMount;
    private float throttleInput;
    private float steeringInput;
    private float currentSpeed;
    private float bladeAngle;
    private float currentBladeSpeed;
    private bool spinLocked;
    private bool treeContact;
    private readonly Collider[] overlapBuffer = new Collider[32];
    private Vector3 bladeRestEulerAngles;

    public float Speed01 =>
        forwardSpeed > 0f
            ? Mathf.Clamp01(Mathf.Abs(currentSpeed) / forwardSpeed)
            : 0f;

    public Vector3 WorldForward =>
        transform.TransformDirection(GetLocalForward()).normalized;

    private void Awake()
    {
        // Moving tracks and wheels: AutoTracks.cs follows however this vehicle moves.
        if (GetComponentInChildren<AutoTracks>(true) == null)
            gameObject.AddComponent<AutoTracks>();

        rb = GetComponent<Rigidbody>();
        cameraMount = GetComponentInParent<VehicleCameraMount>();
        if (cameraMount == null)
            cameraMount = GetComponentInChildren<VehicleCameraMount>(true);

        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.constraints |= RigidbodyConstraints.FreezeRotationX |
                          RigidbodyConstraints.FreezeRotationZ;
        rb.isKinematic = cameraMount == null || !cameraMount.IsOccupied;

        if (cameraMount == null)
        {
            Debug.LogError(
                "SawVehicleController: Add a VehicleCameraMount to the vehicle.",
                this
            );
        }

        if (blade == null)
            blade = FindNamedChild(transform, "blade");

        if (blade != null)
        {
            bladeRestEulerAngles = blade.localEulerAngles;
            if (bladeCutCollider == null)
                bladeCutCollider = blade.GetComponentInChildren<BoxCollider>(true);
            if (bladeCutCollider == null)
                bladeCutCollider = CreateBladeCutCollider(blade);
            if (bladeCutCollider != null)
                bladeCutCollider.isTrigger = true;
        }
        else
        {
            Debug.LogWarning(
                "SawVehicleController: Assign the saw blade transform to enable blade spin.",
                this
            );
        }

        if (bladeCutCollider == null)
        {
            Debug.LogWarning(
                "SawVehicleController: Could not find or create a blade BoxCollider.",
                this
            );
        }

    }

    private void Update()
    {
        if (!IsOccupied())
        {
            throttleInput = 0f;
            steeringInput = 0f;
            spinLocked = false;
            return;
        }

        ReadMovementInput();
        ReadBladeInput();
    }

    private void FixedUpdate()
    {
        if (!IsOccupied())
        {
            currentSpeed = 0f;
            treeContact = false;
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

        ProcessTreeContact();
        MoveVehicle();
        RotateVehicle();
        rb.linearDamping = Mathf.Abs(currentSpeed) < 0.1f
            ? groundDrag
            : movingDrag;
    }

    private void LateUpdate()
    {
        if (blade == null || !IsOccupied())
            return;

        Mouse mouse = Mouse.current;
        bool held = mouse != null && IsSpinButtonHeld(mouse);
        bool shouldSpin = held || spinLocked;

        // Smooth acceleration/deceleration
        float targetSpeed = shouldSpin ? bladeRotationsPerSecond : 0f;
        float accelerationRate = shouldSpin ? 8f : 4f; // Faster spin-up, slower spin-down
        currentBladeSpeed = Mathf.MoveTowards(
            currentBladeSpeed,
            targetSpeed,
            accelerationRate * Time.deltaTime
        );

        if (currentBladeSpeed > 0.01f)
        {
            bladeAngle = Mathf.Repeat(
                bladeAngle + currentBladeSpeed * 360f * Time.deltaTime,
                360f
            );
            blade.localEulerAngles = new Vector3(
                bladeRestEulerAngles.x + bladeAngle,
                bladeRestEulerAngles.y,
                bladeRestEulerAngles.z
            );
        }
    }

    private bool IsOccupied()
    {
        return cameraMount != null && cameraMount.IsOccupied;
    }

    private bool IsBladeSpinning
    {
        get
        {
            if (spinLocked)
                return true;
            Mouse mouse = Mouse.current;
            return mouse != null && IsSpinButtonHeld(mouse);
        }
    }

    private void ProcessTreeContact()
    {
        treeContact = false;

        if (bladeCutCollider == null || !bladeCutCollider.enabled)
        {
            return;
        }

        Vector3 scale = bladeCutCollider.transform.lossyScale;
        Vector3 halfExtents = Vector3.Scale(
            bladeCutCollider.size * 0.5f,
            new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))
        );
        Vector3 center = bladeCutCollider.transform.TransformPoint(bladeCutCollider.center);
        int hitCount = Physics.OverlapBoxNonAlloc(
            center,
            halfExtents,
            overlapBuffer,
            bladeCutCollider.transform.rotation,
            Physics.AllLayers,
            QueryTriggerInteraction.Collide
        );

        TreeSawFelling contactedTree = null;
        Vector3 hitPoint = center;
        float closestDistance = float.PositiveInfinity;
        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = overlapBuffer[i];
            overlapBuffer[i] = null;
            if (hit == null || hit.transform.IsChildOf(transform))
                continue;

            LODGroup lod = hit.GetComponentInParent<LODGroup>();
            if (lod == null || !lod.enabled || !lod.gameObject.activeInHierarchy)
                continue;

            TreeSawFelling tree = lod.GetComponent<TreeSawFelling>();
            if (tree != null && !tree.enabled)
                continue;

            if (tree == null)
                tree = lod.gameObject.AddComponent<TreeSawFelling>();
            tree.InitializeAsTree();
            if (tree.IsFelled)
                continue;

            Vector3 candidate = GetContactPoint(bladeCutCollider, hit, center);
            float distance = (candidate - center).sqrMagnitude;
            if (distance >= closestDistance)
                continue;

            closestDistance = distance;
            contactedTree = tree;
            hitPoint = candidate;
        }

        treeContact = contactedTree != null;
        if (!treeContact || throttleInput < -0.01f || !IsBladeSpinning ||
            Mathf.Abs(currentSpeed) < minimumCuttingSpeed)
        {
            return;
        }

        Vector3 fallDirection = WorldForward * Mathf.Sign(currentSpeed);
        contactedTree.AdvanceCut(
            Time.fixedDeltaTime,
            hitPoint,
            fallDirection
        );
    }

    private static Vector3 GetContactPoint(
        BoxCollider bladeCollider,
        Collider treeCollider,
        Vector3 bladeCenter
    )
    {
        Vector3 point = treeCollider.ClosestPoint(bladeCenter);
        if ((point - bladeCenter).sqrMagnitude > 0.000001f)
            return point;

        if (Physics.ComputePenetration(
            bladeCollider,
            bladeCollider.transform.position,
            bladeCollider.transform.rotation,
            treeCollider,
            treeCollider.transform.position,
            treeCollider.transform.rotation,
            out Vector3 separationDirection,
            out float separationDistance
        ))
        {
            Vector3 outsideBladeCenter = bladeCenter +
                separationDirection * (separationDistance + 0.001f);
            point = treeCollider.ClosestPoint(outsideBladeCenter);
        }

        return point;
    }

    private static BoxCollider CreateBladeCutCollider(Transform bladeTransform)
    {
        Renderer[] renderers = bladeTransform.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
            return null;

        bool hasBounds = false;
        Bounds localBounds = new Bounds();
        for (int i = 0; i < renderers.Length; i++)
        {
            Bounds worldBounds = renderers[i].bounds;
            Vector3 min = worldBounds.min;
            Vector3 max = worldBounds.max;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 worldPoint = new Vector3(
                    (corner & 1) == 0 ? min.x : max.x,
                    (corner & 2) == 0 ? min.y : max.y,
                    (corner & 4) == 0 ? min.z : max.z
                );
                Vector3 localPoint = bladeTransform.InverseTransformPoint(worldPoint);
                if (!hasBounds)
                {
                    localBounds = new Bounds(localPoint, Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    localBounds.Encapsulate(localPoint);
                }
            }
        }

        if (!hasBounds)
            return null;

        BoxCollider collider = bladeTransform.gameObject.AddComponent<BoxCollider>();
        collider.center = localBounds.center;
        collider.size = localBounds.size;
        collider.isTrigger = true;
        return collider;
    }

    private void ReadMovementInput()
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

    private void ReadBladeInput()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && lockSpinKey != Key.None &&
            keyboard[lockSpinKey].wasPressedThisFrame)
        {
            spinLocked = !spinLocked;
        }
    }

    private bool IsSpinButtonHeld(Mouse mouse)
    {
        switch (spinMouseButton)
        {
            case SpinMouseButton.Right:
                return mouse.rightButton.isPressed;
            case SpinMouseButton.Middle:
                return mouse.middleButton.isPressed;
            default:
                return mouse.leftButton.isPressed;
        }
    }

    private void MoveVehicle()
    {
        float targetSpeed = throttleInput > 0f
            ? throttleInput * forwardSpeed
            : throttleInput < 0f
                ? throttleInput * reverseSpeed
                : 0f;
        float rate = Mathf.Abs(throttleInput) > 0.01f
            ? acceleration
            : braking;
        if (treeContact)
        {
            if (throttleInput < -0.01f)
            {
                if (currentSpeed > 0.01f)
                {
                    targetSpeed = 0f;
                    rate = braking * 8f;
                }
                else
                {
                    targetSpeed = throttleInput * reverseSpeed;
                    rate = acceleration;
                }
            }
            else if (IsBladeSpinning)
            {
                targetSpeed *= cuttingSpeedMultiplier;
                rate = braking * 8f;
            }
            else
            {
                targetSpeed = 0f;
                currentSpeed = 0f;
            }
        }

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

        float speedFactor = Mathf.Clamp01(
            Mathf.Abs(currentSpeed) / Mathf.Max(1f, forwardSpeed * 0.25f)
        );
        if (speedFactor < 0.01f)
            return;

        float steeringAuthority = treeContact && IsBladeSpinning ? 0.08f : 1f;
        float forwardSign = Mathf.Sign(GetLocalForward().z);
        if (Mathf.Abs(forwardSign) < 0.01f)
            forwardSign = 1f;

        float yaw = -steeringInput *
                    steeringDirection *
                    forwardSign *
                    turnSpeed *
                    speedFactor *
                    steeringAuthority *
                    Time.fixedDeltaTime;

        rb.MoveRotation(rb.rotation * Quaternion.Euler(0f, yaw, 0f));
    }

    private Vector3 GetLocalForward()
    {
        return localForward.sqrMagnitude > 0.001f
            ? localForward.normalized
            : Vector3.forward;
    }

    private static bool IsPressed(Keyboard keyboard, Key primary, Key alternate)
    {
        return (primary != Key.None && keyboard[primary].isPressed) ||
               (alternate != Key.None && keyboard[alternate].isPressed);
    }

    private static Transform FindNamedChild(Transform root, string childName)
    {
        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            if (string.Equals(
                    children[i].name,
                    childName,
                    System.StringComparison.OrdinalIgnoreCase))
            {
                return children[i];
            }
        }

        return null;
    }

    private void OnValidate()
    {
        forwardSpeed = Mathf.Max(0f, forwardSpeed);
        reverseSpeed = Mathf.Max(0f, reverseSpeed);
        acceleration = Mathf.Max(0f, acceleration);
        braking = Mathf.Max(0f, braking);
        turnSpeed = Mathf.Max(0f, turnSpeed);
        bladeRotationsPerSecond = Mathf.Max(0f, bladeRotationsPerSecond);
        cuttingSpeedMultiplier = Mathf.Clamp(cuttingSpeedMultiplier, 0.05f, 1f);
        minimumCuttingSpeed = Mathf.Max(0f, minimumCuttingSpeed);
        groundDrag = Mathf.Max(0f, groundDrag);
        movingDrag = Mathf.Max(0f, movingDrag);
    }
}