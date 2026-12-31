using System;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Titan Digger controller: crawler driving, swing, boom, stick and bucket with a hydraulic feel,
/// engine, bucket levelling, one-button poses and gamepad support.
/// Add it to the Excavator object; the rig and tracks scripts are added for you.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(ExcavatorRig), typeof(ExcavatorTracks))]
public class ExcavatorController : MonoBehaviour, IVehicleController
{
    public enum EngineState { Off, Starting, Running }

    [Serializable]
    public struct ArmPose { public float boom, stick, bucket; }

    [Header("Driving (metres per second)")]
    [SerializeField, Min(0f)] private float lowSpeed = 2.2f;
    [SerializeField, Min(0f)] private float highSpeed = 4f;
    [SerializeField, Min(0.1f)] private float trackAcceleration = 1.6f;
    [SerializeField, Min(0.1f)] private float trackBraking = 4f;
    [SerializeField, Min(0f)] private float maxTurnRate = 30f;

    [Header("Hydraulics (degrees per second)")]
    [SerializeField, Min(0f)] private float swingSpeed = 40f;
    [SerializeField, Min(0f)] private float boomSpeed = 22f;
    [SerializeField, Min(0f)] private float stickSpeed = 30f;
    [SerializeField, Min(0f)] private float bucketSpeed = 55f;
    [Tooltip("Higher = snappier. Lower = heavier.")]
    [SerializeField, Min(0.5f)] private float hydraulicResponse = 2.5f;
    [SerializeField, Min(0f)] private float softStopAngle = 6f;
    [SerializeField, Range(0.1f, 1f)] private float precisionScale = 0.35f;

    [Header("Engine")]
    [SerializeField] private bool startEngineOnEnter = true;
    [SerializeField, Min(0f)] private float idleRpm = 800f;
    [SerializeField, Min(0f)] private float workRpm = 1800f;
    [SerializeField, Min(0f)] private float autoIdleDelay = 4f;

    [Header("One-button poses (degrees from the modelled pose)")]
    [SerializeField] private ArmPose travelPose = new ArmPose { boom = 12f, stick = -30f, bucket = 55f };
    [SerializeField] private ArmPose digPose = new ArmPose { boom = -10f, stick = 15f, bucket = -15f };
    [SerializeField] private ArmPose dumpPose = new ArmPose { boom = 20f, stick = 30f, bucket = -40f };

    [Header("Keys: driving (arrow keys also drive)")]
    [SerializeField] private Key forwardKey = Key.W;
    [SerializeField] private Key reverseKey = Key.S;
    [SerializeField] private Key leftKey = Key.A;
    [SerializeField] private Key rightKey = Key.D;
    [SerializeField] private Key fastKey = Key.LeftShift;
    [SerializeField] private Key stopKey = Key.Space;

    [Header("Keys: arm")]
    [SerializeField] private Key swingLeftKey = Key.Q;
    [SerializeField] private Key swingRightKey = Key.E;
    [SerializeField] private Key boomUpKey = Key.R;
    [SerializeField] private Key boomDownKey = Key.B;
    [SerializeField] private Key stickOutKey = Key.T;
    [SerializeField] private Key stickInKey = Key.G;
    [SerializeField] private Key bucketCurlKey = Key.Y;
    [SerializeField] private Key bucketDumpKey = Key.H;

    [Header("Keys: functions")]
    [SerializeField] private Key engineKey = Key.X;
    [SerializeField] private Key precisionKey = Key.Z;
    [SerializeField] private Key levelKey = Key.U;
    [SerializeField] private Key lightsKey = Key.L;
    [SerializeField] private Key beaconKey = Key.K;
    [SerializeField] private Key hornKey = Key.N;
    [SerializeField] private Key travelPoseKey = Key.Digit1;
    [SerializeField] private Key digPoseKey = Key.Digit2;
    [SerializeField] private Key dumpPoseKey = Key.Digit3;
    [SerializeField] private Key helpKey = Key.F1;

    [Header("Options")]
    [SerializeField] private bool gamepadEnabled = true;
    [Tooltip("For testing: respond to the controls without entering the vehicle.")]
    [SerializeField] private bool controlWithoutEntering;

    private Rigidbody rb;
    private VehicleCameraMount cameraMount;
    private ExcavatorRig rig;
    private ExcavatorTracks tracks;

    private bool ready, wasOccupied, posing, stopping;
    private float throttle, steer, swingInput, boomInput, stickInput, bucketInput;
    private float leftTrack, rightTrack;
    private float swingRate, boomRate, stickRate, bucketRate;
    private float crankTimer, idleTimer, poseTimer, levelPitch;
    private ArmPose pose;

    public EngineState Engine { get; private set; }
    public float Rpm { get; private set; }
    public float Load { get; private set; }
    public bool Precision { get; private set; }
    public bool BucketLevel { get; private set; }
    public bool HighGear { get; private set; }
    public bool Horn { get; private set; }
    public bool Beacon { get; private set; }
    public bool ShowHud { get; private set; } = true;
    public int LightMode { get; private set; }
    public float Rpm01 => Mathf.InverseLerp(idleRpm, workRpm, Rpm);
    public float SwingInput => swingInput;
    public float BoomInput => boomInput;
    public float StickInput => stickInput;
    public float BucketInput => bucketInput;
    public float SwingRate => swingRate;
    public bool Occupied => controlWithoutEntering || (cameraMount != null && cameraMount.IsOccupied);

    // IVehicleController, the same as your other vehicles.
    public float CurrentSpeed => (leftTrack + rightTrack) * 0.5f;
    public float Speed01 => highSpeed > 0f ? Mathf.Clamp01(Mathf.Abs(CurrentSpeed) / highSpeed) : 0f;
    public Vector3 WorldForward => rig != null ? rig.Forward : transform.forward;

    public string Help =>
        $"{forwardKey} {reverseKey} {leftKey} {rightKey} drive    {fastKey} fast    {stopKey} stop\n" +
        $"{swingLeftKey}/{swingRightKey} swing    {boomUpKey}/{boomDownKey} boom\n" +
        $"{stickOutKey}/{stickInKey} stick    {bucketCurlKey}/{bucketDumpKey} bucket\n" +
        $"{engineKey} engine    {precisionKey} precision    {levelKey} level bucket\n" +
        $"{lightsKey} lights    {beaconKey} beacon    {hornKey} horn\n" +
        $"{travelPoseKey} travel    {digPoseKey} dig    {dumpPoseKey} dump    {helpKey} hide";

    private void Awake()
    {
        // Physics belongs to the root or nearest parent Rigidbody.
        rb = GetComponent<Rigidbody>();

        // Excavator systems belong to this model object.
        rig = GetComponent<ExcavatorRig>();
        tracks = GetComponent<ExcavatorTracks>();

        if (rb == null)
        {
            Debug.LogError("TitanDiggerController: No Rigidbody found on this object or its parents.", this);
            enabled = false;
            return;
        }

        if (rig == null || tracks == null)
        {
            Debug.LogError("TitanDiggerController: ExcavatorRig or ExcavatorTracks is missing.", this);
            enabled = false;
            return;
        }
        cameraMount = GetComponentInParent<VehicleCameraMount>();
        if (cameraMount == null) cameraMount = GetComponentInChildren<VehicleCameraMount>(true);
        if (cameraMount == null && !controlWithoutEntering)
            Debug.LogError("TitanDiggerController: Add a VehicleCameraMount to the vehicle.", this);

        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.constraints |= RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
        rb.isKinematic = !Occupied;

        ready = rig.Build();
        if (!ready)
        {
            enabled = false;
            return;
        }
        rb.centerOfMass = rb.centerOfMass;   // keep it fixed while the arm moves
        tracks.Build(rig);
    }

    private void Update()
    {
        if (!ready) return;
        float dt = Time.deltaTime;
        ReadInput();
        UpdateEngine(dt);
        UpdateHydraulics(dt);
    }

    // ------------------------------------------------------------------ input

    private void ReadInput()
    {
        throttle = steer = swingInput = boomInput = stickInput = bucketInput = 0f;
        Horn = HighGear = stopping = false;
        if (!Occupied) return;

        Keyboard keys = Keyboard.current;
        if (keys != null)
        {
            throttle = Axis(keys, forwardKey, reverseKey) + Axis(keys, Key.UpArrow, Key.DownArrow);
            steer = Axis(keys, rightKey, leftKey) + Axis(keys, Key.RightArrow, Key.LeftArrow);
            swingInput = Axis(keys, swingRightKey, swingLeftKey);
            boomInput = Axis(keys, boomUpKey, boomDownKey);
            stickInput = Axis(keys, stickOutKey, stickInKey);
            bucketInput = Axis(keys, bucketCurlKey, bucketDumpKey);
            HighGear = Held(keys, fastKey);
            stopping = Held(keys, stopKey);
            Horn = Held(keys, hornKey);

            if (Tapped(keys, engineKey)) ToggleEngine();
            if (Tapped(keys, precisionKey)) Precision = !Precision;
            if (Tapped(keys, levelKey)) ToggleBucketLevel();
            if (Tapped(keys, lightsKey)) LightMode = (LightMode + 1) % 4;
            if (Tapped(keys, beaconKey)) Beacon = !Beacon;
            if (Tapped(keys, travelPoseKey)) StartPose(travelPose);
            if (Tapped(keys, digPoseKey)) StartPose(digPose);
            if (Tapped(keys, dumpPoseKey)) StartPose(dumpPose);
            if (Tapped(keys, helpKey)) ShowHud = !ShowHud;
        }

        // Gamepad uses the standard excavator (ISO) stick layout.
        Gamepad pad = gamepadEnabled ? Gamepad.current : null;
        if (pad != null)
        {
            Vector2 left = pad.leftStick.ReadValue();
            Vector2 right = pad.rightStick.ReadValue();
            swingInput += left.x;
            stickInput += left.y;       // push forward = stick out
            boomInput -= right.y;       // pull back = boom up
            bucketInput -= right.x;     // left = curl, right = dump
            throttle += pad.rightTrigger.ReadValue() - pad.leftTrigger.ReadValue();
            steer += pad.rightShoulder.ReadValue() - pad.leftShoulder.ReadValue();
            HighGear |= pad.leftStickButton.isPressed;
            stopping |= pad.buttonEast.isPressed;
            Horn |= pad.buttonNorth.isPressed;

            if (pad.startButton.wasPressedThisFrame) ToggleEngine();
            if (pad.buttonSouth.wasPressedThisFrame) Precision = !Precision;
            if (pad.buttonWest.wasPressedThisFrame) ToggleBucketLevel();
            if (pad.dpad.up.wasPressedThisFrame) LightMode = (LightMode + 1) % 4;
            if (pad.dpad.down.wasPressedThisFrame) Beacon = !Beacon;
            if (pad.dpad.left.wasPressedThisFrame) StartPose(travelPose);
            if (pad.dpad.right.wasPressedThisFrame) StartPose(digPose);
            if (pad.rightStickButton.wasPressedThisFrame) StartPose(dumpPose);
            if (pad.selectButton.wasPressedThisFrame) ShowHud = !ShowHud;
        }

        throttle = Mathf.Clamp(throttle, -1f, 1f);
        steer = Mathf.Clamp(steer, -1f, 1f);
        swingInput = Mathf.Clamp(swingInput, -1f, 1f);
        boomInput = Mathf.Clamp(boomInput, -1f, 1f);
        stickInput = Mathf.Clamp(stickInput, -1f, 1f);
        bucketInput = Mathf.Clamp(bucketInput, -1f, 1f);
    }

    private static bool Held(Keyboard keys, Key key) => key != Key.None && keys[key].isPressed;

    private static bool Tapped(Keyboard keys, Key key) => key != Key.None && keys[key].wasPressedThisFrame;

    private static float Axis(Keyboard keys, Key plus, Key minus) =>
        (Held(keys, plus) ? 1f : 0f) - (Held(keys, minus) ? 1f : 0f);

    // ------------------------------------------------------------------ engine

    private void ToggleEngine()
    {
        if (Engine == EngineState.Off)
        {
            Engine = EngineState.Starting;
            crankTimer = 1.4f;
        }
        else Engine = EngineState.Off;
    }

    private void UpdateEngine(float dt)
    {
        bool occupied = Occupied;
        if (occupied && !wasOccupied && startEngineOnEnter && Engine == EngineState.Off) ToggleEngine();
        if (!occupied && wasOccupied) Engine = EngineState.Off;
        wasOccupied = occupied;

        if (Engine == EngineState.Starting)
        {
            crankTimer -= dt;
            if (crankTimer <= 0f) Engine = EngineState.Running;
        }

        float demand = Mathf.Max(Mathf.Abs(throttle), Mathf.Abs(steer), Mathf.Abs(swingInput),
            Mathf.Abs(boomInput), Mathf.Abs(stickInput), Mathf.Abs(bucketInput), posing ? 0.7f : 0f);
        idleTimer = demand > 0.05f ? 0f : idleTimer + dt;

        bool running = Engine == EngineState.Running;
        Load = Mathf.MoveTowards(Load, running ? demand : 0f, 2f * dt);
        float targetRpm = 0f;
        if (Engine == EngineState.Starting) targetRpm = idleRpm * 0.4f;
        else if (running)
            targetRpm = idleTimer > autoIdleDelay ? idleRpm : Mathf.Lerp(workRpm * 0.8f, workRpm, Load);
        Rpm = Mathf.MoveTowards(Rpm, targetRpm, 1400f * dt);
    }

    // ------------------------------------------------------------------ arm

    private void UpdateHydraulics(float dt)
    {
        bool running = Engine == EngineState.Running;
        if (!running || stopping) posing = false;
        if (Mathf.Abs(boomInput) + Mathf.Abs(stickInput) + Mathf.Abs(bucketInput) > 0.1f) posing = false;

        float boom = boomInput, stick = stickInput, bucket = bucketInput;
        if (posing)
        {
            boom = Toward(TitanJoint.Boom, pose.boom);
            stick = Toward(TitanJoint.Stick, pose.stick);
            bucket = Toward(TitanJoint.Bucket, pose.bucket);
            levelPitch = BucketPitch();
            poseTimer += dt;
            if ((boom == 0f && stick == 0f && bucket == 0f) || poseTimer > 12f) posing = false;
        }
        else if (BucketLevel)
        {
            if (Mathf.Abs(bucketInput) > 0.1f) levelPitch = BucketPitch();
            else bucket = LevelCommand();
        }

        // The pumps share their flow: using several functions at once slows each one a little.
        int active = Count(swingInput) + Count(boom) + Count(stick) + Count(bucket);
        float share = active > 1 ? 1f / (1f + 0.15f * (active - 1)) : 1f;
        float flow = running ? Mathf.Lerp(0.65f, 1f, Rpm01) : 0f;
        float scale = flow * share * (Precision ? precisionScale : 1f);

        swingRate = Ramped(swingRate, swingInput * swingSpeed * scale, swingSpeed, dt);
        boomRate = Ramped(boomRate, boom * boomSpeed * scale, boomSpeed, dt);
        stickRate = Ramped(stickRate, stick * stickSpeed * scale, stickSpeed, dt);
        bucketRate = Ramped(bucketRate, bucket * bucketSpeed * scale, bucketSpeed, dt);

        if (Mathf.Abs(swingRate) > 0.001f) rig.Swing(swingRate * dt);
        MoveJoint(TitanJoint.Boom, ref boomRate, dt);
        MoveJoint(TitanJoint.Stick, ref stickRate, dt);
        MoveJoint(TitanJoint.Bucket, ref bucketRate, dt);
    }

    private float Ramped(float rate, float target, float maxSpeed, float dt)
    {
        if (Engine != EngineState.Running || stopping) return 0f;
        return Mathf.MoveTowards(rate, target, maxSpeed * hydraulicResponse * dt);
    }

    // Slows gently into the end stops.
    private void MoveJoint(TitanJoint joint, ref float rate, float dt)
    {
        if (Mathf.Abs(rate) < 0.001f) return;
        Vector2 limits = rig.Limits(joint);
        float room = rate > 0f ? limits.y - rig.Angle(joint) : rig.Angle(joint) - limits.x;
        float cushion = softStopAngle > 0f ? Mathf.Clamp(room / softStopAngle, 0.15f, 1f) : 1f;
        if (!rig.TryMove(joint, rate * cushion * dt)) rate = 0f;
    }

    private static int Count(float input) => Mathf.Abs(input) > 0.05f ? 1 : 0;

    private float Toward(TitanJoint joint, float target)
    {
        Vector2 limits = rig.Limits(joint);
        float gap = Mathf.Clamp(target, limits.x, limits.y) - rig.Angle(joint);
        return Mathf.Abs(gap) < 0.5f ? 0f : Mathf.Clamp(gap / 10f, -1f, 1f);
    }

    private void StartPose(ArmPose target)
    {
        pose = target;
        posing = true;
        poseTimer = 0f;
    }

    private void ToggleBucketLevel()
    {
        BucketLevel = !BucketLevel;
        levelPitch = BucketPitch();
    }

    // Angle of the bucket to the ground.
    private float BucketPitch()
    {
        return rig.Sign(TitanJoint.Boom) * rig.Angle(TitanJoint.Boom)
             + rig.Sign(TitanJoint.Stick) * rig.Angle(TitanJoint.Stick)
             + rig.Sign(TitanJoint.Bucket) * rig.Angle(TitanJoint.Bucket);
    }

    private float LevelCommand()
    {
        float error = levelPitch - BucketPitch();
        return Mathf.Clamp(error * rig.Sign(TitanJoint.Bucket) / 3f, -1f, 1f);
    }

    // ------------------------------------------------------------------ driving

    private void FixedUpdate()
    {
        if (!ready) return;
        if (!Occupied)
        {
            leftTrack = rightTrack = 0f;
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
            }
            return;
        }
        if (rb.isKinematic) rb.isKinematic = false;

        float dt = Time.fixedDeltaTime;
        float top = HighGear ? highSpeed : lowSpeed;
        if (Precision) top *= 0.5f;
        if (Engine != EngineState.Running || stopping) top = 0f;

        // Each track is driven on its own, so the machine can turn on the spot.
        leftTrack = TrackRamp(leftTrack, Mathf.Clamp(throttle + steer, -1f, 1f) * top, dt);
        rightTrack = TrackRamp(rightTrack, Mathf.Clamp(throttle - steer, -1f, 1f) * top, dt);

        float speed = CurrentSpeed;
        float yawRate = Mathf.Clamp(
            (leftTrack - rightTrack) / Mathf.Max(0.5f, rig.TrackWidth) * Mathf.Rad2Deg,
            -maxTurnRate, maxTurnRate);

        // Turn around the middle of the tracks, wherever the object's origin is.
        Vector3 forward = rig.Forward;
        Vector3 fromCentre = -(rb.rotation * rig.TrackCenterLocal);
        Vector3 orbit = Vector3.Cross(Vector3.up * (yawRate * Mathf.Deg2Rad), fromCentre);

        Vector3 velocity = rb.linearVelocity;
        velocity.x = forward.x * speed + orbit.x;
        velocity.z = forward.z * speed + orbit.z;
        rb.linearVelocity = velocity;
        rb.angularVelocity = Vector3.zero;
        rb.MoveRotation(Quaternion.AngleAxis(yawRate * dt, Vector3.up) * rb.rotation);
    }

    private float TrackRamp(float current, float target, float dt)
    {
        bool braking = Mathf.Abs(target) < Mathf.Abs(current) || current * target < 0f;
        return Mathf.MoveTowards(current, target, (braking ? trackBraking : trackAcceleration) * dt);
    }
}