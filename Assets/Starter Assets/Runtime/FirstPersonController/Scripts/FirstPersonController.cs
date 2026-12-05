
using UnityEngine;
using Unity.Cinemachine;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace StarterAssets
{
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(StarterAssetsInputs))]
    public class FirstPersonController : MonoBehaviour
    {
        [Header("PLAYER MOVEMENT")]
        public float MoveSpeed = 4f;
        public float SprintSpeed = 6.5f;
        public float CrouchSpeed = 2.2f;
        public float SpeedChangeRate = 14f;
        [Range(0f, 1f)] public float AirControl = 0.65f;

        [Header("GRAVITY")]
        public float Gravity = -15f;
        public float TerminalVelocity = -53f;
        [Range(0.5f, 3f)] public float FallingGravityMultiplier = 1.6f;
        [Range(1f, 4f)] public float JumpCutMultiplier = 2.5f;

        [Header("JUMPING")]
        public bool EnableJumping = true;
        public float JumpHeight = 1.2f;
        [Min(0f)] public float CoyoteTime = 0.12f;
        [Min(0f)] public float JumpBufferTime = 0.12f;
        [Range(0, 3)] public int MaxAirJumps = 0;
        public bool EnableVariableJumpHeight = true;

        [Header("GROUND DETECTION")]
        public bool Grounded = true;
        public float GroundedOffset = -0.14f;
        public float GroundedRadius = 0.5f;
        public LayerMask GroundLayers;

        [Header("CAMERA REFERENCES")]
        public Transform CinemachineCameraTarget;
        public CinemachineCamera CinemachineCamera;

        [Header("CAMERA CLIPPING")]
        [Min(0.01f)] public float NearClipPlane = 0.05f;
        [Min(0.1f)] public float FarClipPlane = 1000f;

        public float TopClamp = 89f;
        public float BottomClamp = -89f;

        [Header("MOUSE SENSITIVITY")]
        [Range(0.01f, 5f)]
        public float HorizontalSensitivity = 1f;

        [Range(0.01f, 5f)]
        public float VerticalSensitivity = 1f;

        public bool InvertY = false;

        [Header("FIELD OF VIEW")]
        [Range(50f, 120f)]
        public float DefaultFOV = 85f;

        [Range(50f, 120f)]
        public float SprintFOV = 95f;

        public float FOVTransitionSpeed = 8f;

        [Header("CROUCHING")]
        public bool EnableCrouching = true;
        public float StandingHeight = 2f;
        public float CrouchingHeight = 1.2f;
        public float CrouchTransitionSpeed = 12f;

        [Header("HEAD BOB")]
        public bool EnableHeadBob = true;
        public float WalkBobFrequency = 8f;
        public float SprintBobFrequency = 12f;
        public float WalkBobAmount = 0.035f;
        public float SprintBobAmount = 0.055f;
        public float BobTransitionSpeed = 10f;
        public float BobHorizontalAmount = 0.018f;
        public float BobCrouchAmountMultiplier = 0.45f;

        [Header("CAMERA POLISH")]
        public bool EnableCameraSway = true;
        public float CameraSwayAmount = 0.08f;
        public float CameraSwaySharpness = 8f;
        public bool EnableSprintLean = true;
        [Range(0f, 12f)] public float SprintLeanAngle = 2.5f;
        [Range(0f, 12f)] public float StrafeLeanAngle = 1.2f;
        public float CameraLeanSpeed = 8f;
        public bool EnableIdleBreathing = true;
        public float BreathingAmount = 0.006f;
        public float BreathingSpeed = 1.35f;

        [Header("JUMP & LAND CAMERA")]
        public bool EnableJumpCameraKick = true;
        [Range(0f, 3f)] public float JumpCameraKick = 0.7f;
        [Range(0f, 3f)] public float JumpCameraRecovery = 8f;
        [Range(0f, 12f)] public float FallCameraAngle = 1.5f;
        [Range(0f, 8f)] public float LandingCameraShake = 1.8f;

        [Header("SPEED CAMERA")]
        public bool EnableSpeedFOV = true;
        [Range(0f, 30f)] public float MaxSpeedFOVBoost = 6f;
        [Range(0f, 20f)] public float FallFOVBoost = 3f;
        [Range(0f, 30f)] public float CrouchFOVOffset = -2f;

        [Header("LANDING EFFECT")]
        public bool EnableLandingEffect = true;
        public float LandingImpactAmount = 0.07f;
        public float LandingRecoverySpeed = 12f;
        public float CameraImpactScale = 0.1f;

        [Header("OPTIONAL IMPACT FX")]
        public AudioClip JumpAudioClip;
        public AudioClip LandingAudioClip;
        public AudioClip[] FootstepAudioClips;
        [Range(0f, 1f)] public float FootstepVolume = 0.45f;
        [Range(0f, 1f)] public float JumpVolume = 0.55f;
        [Range(0f, 1f)] public float LandingVolume = 0.7f;
        public ParticleSystem JumpDust;
        public ParticleSystem LandingDust;
        [Min(0.1f)] public float FootstepDistance = 1.5f;

        [Header("CURSOR")]
        public bool LockCursor = true;
        public bool UnlockCursorWithEscape = true;

        // Components
        private CharacterController _controller;
        private StarterAssetsInputs _input;

        // Movement
        private float _speed;
        private float _verticalVelocity;
        private float _cameraPitch;
        private float _coyoteTimeCounter;
        private float _jumpBufferCounter;
        private int _airJumpCount;

        // Camera
        private float _currentFOV;
        private float _bobTimer;
        private float _bobOffset;
        private float _landingOffset;
        private float _jumpKickOffset;
        private float _landingShakeOffset;
        private float _cameraLeanRoll;
        private float _cameraLeanYaw;
        private float _swayX;
        private float _swayY;
        private float _distanceTravelled;
        private float _breathingTimer;
        private AudioSource _audioSource;
        private float _landingImpactVelocity;

        private Vector3 _cameraInitialPosition;
        private Vector3 _standingCenter;

        private bool _wasGrounded;
        private bool _isCrouching;

        private const float Threshold = 0.01f;

        private void Awake()
        {
            _controller = GetComponent<CharacterController>();
            _input = GetComponent<StarterAssetsInputs>();
            _audioSource = GetComponent<AudioSource>();

            if (_audioSource == null)
                _audioSource = gameObject.AddComponent<AudioSource>();

            _audioSource.playOnAwake = false;
            _audioSource.spatialBlend = 0f;

            StandingHeight = _controller.height;
            _standingCenter = _controller.center;

            if (CinemachineCameraTarget != null)
            {
                _cameraInitialPosition =
                    CinemachineCameraTarget.localPosition;
            }
        }

        private void Start()
        {
            _currentFOV = DefaultFOV;

            SetCursorState(LockCursor);

            if (CinemachineCamera != null)
            {
                var lens = CinemachineCamera.Lens;
                lens.FieldOfView = DefaultFOV;
                lens.NearClipPlane = Mathf.Max(0.01f, NearClipPlane);
                lens.FarClipPlane = Mathf.Max(
                    NearClipPlane + 0.01f,
                    FarClipPlane);
                CinemachineCamera.Lens = lens;
            }

            if (CinemachineCameraTarget == null)
                Debug.LogError("Assign PlayerCameraRoot!", this);

            if (CinemachineCamera == null)
                Debug.LogError("Assign PlayerFollowCamera!", this);
        }

        private void OnValidate()
        {
            NearClipPlane = Mathf.Max(0.01f, NearClipPlane);
            FarClipPlane = Mathf.Max(NearClipPlane + 0.01f, FarClipPlane);
        }

        private void Update()
        {
            HandleCursor();
            GroundedCheck();

            HandleJumping();
            ApplyGravity();

            Move();

            HandleCrouching();

            HandleLanding();
        }

        private void LateUpdate()
        {
            CameraRotation();

            UpdateCameraEffects();

            UpdateFOV();
        }

        // =====================================
        // ORIGINAL-STYLE GROUND DETECTION
        // =====================================

        private void GroundedCheck()
        {
            Vector3 spherePosition = new Vector3(
                transform.position.x,
                transform.position.y - GroundedOffset,
                transform.position.z
            );

            // Preserve the original Starter Assets check.
            Grounded = Physics.CheckSphere(
                spherePosition,
                GroundedRadius,
                GroundLayers,
                QueryTriggerInteraction.Ignore
            ) || _controller.isGrounded;
        }

        // =====================================
        // JUMPING
        // =====================================

        private void HandleJumping()
        {
            bool jumpPressed = _input.jumpPressed;

#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                jumpPressed |= Keyboard.current.spaceKey.wasPressedThisFrame;
            }
#else
            jumpPressed |= Input.GetKeyDown(KeyCode.Space);
#endif

            _input.ConsumeJump();

            if (!EnableJumping)
            {
                _jumpBufferCounter = 0f;
                _coyoteTimeCounter = 0f;
                return;
            }

            if (Grounded)
            {
                _coyoteTimeCounter = CoyoteTime;
                _airJumpCount = 0;
            }
            else
            {
                _coyoteTimeCounter -= Time.deltaTime;
                _coyoteTimeCounter = Mathf.Max(
                    0f,
                    _coyoteTimeCounter
                );
            }

            if (jumpPressed)
                _jumpBufferCounter = JumpBufferTime;
            else
                _jumpBufferCounter -= Time.deltaTime;

            _jumpBufferCounter = Mathf.Max(
                0f,
                _jumpBufferCounter
            );

            if (_jumpBufferCounter <= 0f)
                return;

            bool canGroundJump =
                Grounded || _coyoteTimeCounter > 0f;

            bool canAirJump = !Grounded &&
                MaxAirJumps > 0 &&
                _airJumpCount < MaxAirJumps;

            if (!canGroundJump && !canAirJump)
                return;

            if (_isCrouching)
            {
                if (!CanStandUp())
                    return;

                _isCrouching = false;
            }

            _verticalVelocity = Mathf.Sqrt(
                JumpHeight * -2f * Gravity
            );

            if (EnableJumpCameraKick)
                _jumpKickOffset = JumpCameraKick;

            PlayAudio(JumpAudioClip, JumpVolume);
            PlayParticle(JumpDust);

            if (!Grounded)
                _airJumpCount++;

            _coyoteTimeCounter = 0f;
            _jumpBufferCounter = 0f;
        }

        // =====================================
        // GRAVITY
        // =====================================

        private void ApplyGravity()
        {
            if (Grounded)
            {
                if (_verticalVelocity < 0f)
                {
                    _landingImpactVelocity = _verticalVelocity;
                    _verticalVelocity = -2f;
                }
            }

            if (_verticalVelocity > TerminalVelocity)
            {
                float gravityMultiplier = 1f;

                if (!Grounded)
                {
                    if (_verticalVelocity < 0f)
                        gravityMultiplier = FallingGravityMultiplier;
                    else if (
                        EnableVariableJumpHeight &&
                        !IsJumpHeld()
                    )
                    {
                        gravityMultiplier = JumpCutMultiplier;
                    }
                }

                _verticalVelocity +=
                    Gravity *
                    gravityMultiplier *
                    Time.deltaTime;

                _verticalVelocity = Mathf.Max(
                    _verticalVelocity,
                    TerminalVelocity
                );
            }
        }

        private bool IsJumpHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return _input.jump ||
                (Keyboard.current != null &&
                 Keyboard.current.spaceKey.isPressed);
#else
            return _input.jump || Input.GetKey(KeyCode.Space);
#endif
        }

        public void RequestJump()
        {
            if (!EnableJumping)
                return;

            _jumpBufferCounter = Mathf.Max(
                _jumpBufferCounter,
                JumpBufferTime
            );
        }

        // =====================================
        // MOVEMENT
        // =====================================

        private void Move()
        {
            float targetSpeed = _input.sprint && !_isCrouching
                ? SprintSpeed
                : (_isCrouching ? CrouchSpeed : MoveSpeed);

            if (_input.move == Vector2.zero)
                targetSpeed = 0f;

            float currentHorizontalSpeed = new Vector3(
                _controller.velocity.x,
                0f,
                _controller.velocity.z
            ).magnitude;

            float inputMagnitude = _input.analogMovement
                ? _input.move.magnitude
                : 1f;

            float acceleration = Grounded
                ? SpeedChangeRate
                : SpeedChangeRate * AirControl;

            if (currentHorizontalSpeed <
                    targetSpeed - Threshold ||
                currentHorizontalSpeed >
                    targetSpeed + Threshold)
            {
                _speed = Mathf.Lerp(
                    currentHorizontalSpeed,
                    targetSpeed * inputMagnitude,
                    Time.deltaTime * acceleration
                );

                _speed = Mathf.Round(_speed * 1000f) / 1000f;
            }
            else
            {
                _speed = targetSpeed;
            }

            Vector3 inputDirection = new Vector3(
                _input.move.x,
                0f,
                _input.move.y
            ).normalized;

            if (_input.move != Vector2.zero)
            {
                inputDirection =
                    transform.right * _input.move.x +
                    transform.forward * _input.move.y;
            }

            _controller.Move(
                inputDirection.normalized *
                (_speed * Time.deltaTime) +

                new Vector3(
                    0f,
                    _verticalVelocity,
                    0f
                ) * Time.deltaTime
            );

            if (Grounded && _speed > 0.5f)
            {
                _distanceTravelled +=
                    (_controller.velocity.magnitude * Time.deltaTime);

                float stepDistance = FootstepDistance *
                    (_isCrouching ? 1.25f : (_input.sprint ? 0.82f : 1f));

                if (_distanceTravelled >= stepDistance)
                {
                    _distanceTravelled = 0f;
                    PlayFootstep();
                }
            }
            else
            {
                _distanceTravelled = Mathf.Lerp(
                    _distanceTravelled,
                    0f,
                    Time.deltaTime * 4f
                );
            }
        }

        // =====================================
        // CAMERA ROTATION
        // =====================================

        private void CameraRotation()
        {
            if (CinemachineCameraTarget == null)
                return;

            if (_input.look.sqrMagnitude >= Threshold)
            {
                float deltaMultiplier = _input.lookFromTouch
                    ? Time.deltaTime
                    : 1f;

                float mouseX = _input.look.x *
                    HorizontalSensitivity * deltaMultiplier;

                float mouseY = _input.look.y *
                    VerticalSensitivity * deltaMultiplier;

                if (InvertY)
                    mouseY = -mouseY;

                _cameraPitch -= mouseY;

                _cameraPitch = Mathf.Clamp(
                    _cameraPitch,
                    BottomClamp,
                    TopClamp
                );

                transform.Rotate(Vector3.up * mouseX);
            }

            float swayStrength =
                EnableCameraSway && Cursor.lockState == CursorLockMode.Locked
                    ? CameraSwayAmount
                    : 0f;

            float targetSwayX = _input.look.x *
                swayStrength;
            float targetSwayY = _input.look.y *
                swayStrength;

            _swayX = Mathf.Lerp(
                _swayX,
                targetSwayX,
                CameraSwaySharpness * Time.deltaTime
            );

            _swayY = Mathf.Lerp(
                _swayY,
                targetSwayY,
                CameraSwaySharpness * Time.deltaTime
            );

            float rollTarget = 0f;
            float yawTarget = 0f;

            if (EnableSprintLean &&
                Grounded &&
                _input.sprint &&
                _input.move.sqrMagnitude > Threshold)
            {
                rollTarget -= Mathf.Clamp(
                    _input.move.x,
                    -1f,
                    1f
                ) * StrafeLeanAngle;
                rollTarget -= Mathf.Clamp(
                    _input.move.x,
                    -1f,
                    1f
                ) * SprintLeanAngle * 0.25f;
                yawTarget = Mathf.Clamp(
                    _input.move.x,
                    -1f,
                    1f
                ) * StrafeLeanAngle * 0.15f;
            }
            else
            {
                rollTarget = Mathf.Clamp(
                    _input.move.x,
                    -1f,
                    1f
                ) * StrafeLeanAngle * 0.25f;
            }

            _cameraLeanRoll = Mathf.Lerp(
                _cameraLeanRoll,
                rollTarget,
                CameraLeanSpeed * Time.deltaTime
            );

            _cameraLeanYaw = Mathf.Lerp(
                _cameraLeanYaw,
                yawTarget,
                CameraLeanSpeed * Time.deltaTime
            );
        }

        // =====================================
        // FIELD OF VIEW
        // =====================================

        private void UpdateFOV()
        {
            if (CinemachineCamera == null)
                return;

            bool sprinting =
                _input.sprint &&
                _input.move.sqrMagnitude > Threshold &&
                !_isCrouching;

            float targetFOV = sprinting ? SprintFOV : DefaultFOV;

            if (EnableSpeedFOV)
            {
                float maxSpeed = Mathf.Max(MoveSpeed, SprintSpeed);
                float speedPercent = Mathf.InverseLerp(
                    MoveSpeed,
                    Mathf.Max(maxSpeed, MoveSpeed + 0.01f),
                    _speed
                );

                targetFOV += speedPercent * MaxSpeedFOVBoost;

                if (!Grounded && _verticalVelocity < -8f)
                {
                    targetFOV += Mathf.InverseLerp(
                        -8f,
                        TerminalVelocity,
                        _verticalVelocity
                    ) * FallFOVBoost;
                }

                if (_isCrouching)
                    targetFOV += CrouchFOVOffset;
            }

            _currentFOV = Mathf.Lerp(
                _currentFOV,
                targetFOV,
                FOVTransitionSpeed * Time.deltaTime
            );

            var lens = CinemachineCamera.Lens;
            lens.FieldOfView = _currentFOV;
            CinemachineCamera.Lens = lens;
        }

        // =====================================
        // CROUCHING
        // =====================================

        private void HandleCrouching()
        {
            if (!EnableCrouching)
                return;

            bool crouchPressed = false;

#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                crouchPressed =
                    Keyboard.current.leftCtrlKey.isPressed;
            }
#else
            crouchPressed = Input.GetKey(KeyCode.LeftControl);
#endif

            if (crouchPressed)
                _isCrouching = true;
            else if (CanStandUp())
                _isCrouching = false;

            float targetHeight = _isCrouching
                ? CrouchingHeight
                : StandingHeight;

            _controller.height = Mathf.MoveTowards(
                _controller.height,
                targetHeight,
                CrouchTransitionSpeed * Time.deltaTime
            );

            Vector3 targetCenter = _standingCenter;

            targetCenter.y -=
                (StandingHeight - _controller.height) * 0.5f;

            _controller.center = Vector3.Lerp(
                _controller.center,
                targetCenter,
                CrouchTransitionSpeed * Time.deltaTime
            );
        }

        private bool CanStandUp()
        {
            float radius = Mathf.Max(
                0.05f,
                _controller.radius - _controller.skinWidth
            );

            Vector3 center = transform.TransformPoint(
                _standingCenter
            );

            Vector3 bottom = center +
                Vector3.down * (StandingHeight * 0.5f - radius);

            Vector3 top = center +
                Vector3.up * (StandingHeight * 0.5f - radius);

            Collider[] hits = Physics.OverlapCapsule(
                bottom,
                top,
                radius,
                ~0,
                QueryTriggerInteraction.Ignore
            );

            foreach (Collider hit in hits)
            {
                if (hit == _controller ||
                    hit.transform.IsChildOf(transform))
                    continue;

                return false;
            }

            return true;
        }

        // =====================================
        // CAMERA EFFECTS
        // =====================================

        private void UpdateCameraEffects()
        {
            if (CinemachineCameraTarget == null)
                return;

            bool moving =
                Grounded &&
                _input.move.sqrMagnitude > 0.01f;

            float targetBob = 0f;
            float bobHorizontal = 0f;

            if (EnableHeadBob && moving && !_isCrouching)
            {
                float frequency = _input.sprint
                    ? SprintBobFrequency
                    : WalkBobFrequency;

                float amount = _input.sprint
                    ? SprintBobAmount
                    : WalkBobAmount;
                if (_isCrouching)
                    amount *= BobCrouchAmountMultiplier;

                _bobTimer += Time.deltaTime * frequency;

                targetBob = Mathf.Sin(_bobTimer) * amount;
                bobHorizontal = Mathf.Cos(
                    _bobTimer * 0.5f
                ) * BobHorizontalAmount * (
                    _input.sprint ? 1.25f : 1f
                );
            }
            else
            {
                _bobTimer = 0f;
            }

            _bobOffset = Mathf.Lerp(
                _bobOffset,
                targetBob,
                BobTransitionSpeed * Time.deltaTime
            );

            _landingOffset = Mathf.Lerp(
                _landingOffset,
                0f,
                LandingRecoverySpeed * Time.deltaTime
            );

            _jumpKickOffset = Mathf.Lerp(
                _jumpKickOffset,
                0f,
                JumpCameraRecovery * Time.deltaTime
            );

            _landingShakeOffset = Mathf.Lerp(
                _landingShakeOffset,
                0f,
                LandingRecoverySpeed * Time.deltaTime
            );

            _breathingTimer +=
                Time.deltaTime * BreathingSpeed;

            float breathingOffset =
                EnableIdleBreathing && Grounded && !moving
                    ? Mathf.Sin(_breathingTimer) *
                      BreathingAmount
                    : 0f;

            float crouchOffset = _isCrouching
                ? -(StandingHeight - CrouchingHeight) * 0.5f
                : 0f;

            Vector3 targetPosition = _cameraInitialPosition;

            targetPosition.y +=
                crouchOffset +
                _bobOffset -
                _landingOffset +
                breathingOffset;
            targetPosition.x +=
                bobHorizontal - _swayX;
            targetPosition.z +=
                -_swayY * 0.25f;

            CinemachineCameraTarget.localPosition = Vector3.Lerp(
                CinemachineCameraTarget.localPosition,
                targetPosition,
                BobTransitionSpeed * Time.deltaTime
            );

            float fallAngle = 0f;
            if (!Grounded)
            {
                fallAngle = Mathf.InverseLerp(
                    -8f,
                    TerminalVelocity,
                    _verticalVelocity
                ) * -FallCameraAngle;
            }

            float shakePitch = 0f;
            float shakeYaw = 0f;
            float shakeRoll = 0f;

            if (_landingShakeOffset > 0.001f)
            {
                float noiseTime = Time.time * 42f;
                shakePitch = (Mathf.PerlinNoise(noiseTime, 3f) - 0.5f) *
                    _landingShakeOffset;
                shakeYaw = (Mathf.PerlinNoise(noiseTime, 9f) - 0.5f) *
                    _landingShakeOffset;
                shakeRoll = (Mathf.PerlinNoise(noiseTime, 17f) - 0.5f) *
                    _landingShakeOffset * 0.5f;
            }

            CinemachineCameraTarget.localRotation =
                Quaternion.Euler(
                    _cameraPitch +
                    fallAngle -
                    _jumpKickOffset +
                    shakePitch,
                    _cameraLeanYaw +
                    _swayX * 0.4f +
                    shakeYaw,
                    _cameraLeanRoll -
                    _swayY * 0.25f +
                    shakeRoll
                );
        }

        // =====================================
        // LANDING
        // =====================================

        private void HandleLanding()
        {
            if (Grounded && !_wasGrounded)
            {
                if (EnableLandingEffect &&
                    _landingImpactVelocity < -5f)
                {
                    _landingOffset = Mathf.Clamp(
                        Mathf.Abs(_landingImpactVelocity) *
                        LandingImpactAmount * 0.1f,
                        0f,
                        LandingImpactAmount
                    );

                    _landingShakeOffset = Mathf.Clamp(
                        Mathf.Abs(_landingImpactVelocity) *
                        LandingCameraShake *
                        CameraImpactScale,
                        0f,
                        LandingCameraShake
                    );

                    float normalizedImpact = Mathf.InverseLerp(
                        -5f,
                        TerminalVelocity,
                        _landingImpactVelocity
                    );

                    PlayAudio(
                        LandingAudioClip,
                        LandingVolume * Mathf.Lerp(
                            0.35f,
                            1f,
                            normalizedImpact
                        )
                    );
                    PlayParticle(LandingDust);
                }
            }

            if (Grounded)
                _landingImpactVelocity = 0f;

            _wasGrounded = Grounded;
        }

        private void PlayFootstep()
        {
            if (FootstepAudioClips == null ||
                FootstepAudioClips.Length == 0)
            {
                return;
            }

            AudioClip clip = FootstepAudioClips[
                Random.Range(0, FootstepAudioClips.Length)
            ];
            PlayAudio(clip, FootstepVolume);
        }

        private void PlayAudio(AudioClip clip, float volume)
        {
            if (clip == null)
                return;

            _audioSource.PlayOneShot(
                clip,
                Mathf.Clamp01(volume)
            );
        }

        private void PlayParticle(ParticleSystem particle)
        {
            if (particle == null)
                return;

            particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            particle.Play(true);
        }

        public void AddCameraShake(
            float amount,
            float duration = 0.18f
        )
        {
            amount = Mathf.Max(0f, amount);
            _landingShakeOffset = Mathf.Max(
                _landingShakeOffset,
                amount
            );
        }

        // =====================================
        // SETTINGS API
        // =====================================

        public void SetMouseSensitivity(float value)
        {
            HorizontalSensitivity = Mathf.Clamp(value, 0.01f, 5f);
            VerticalSensitivity = Mathf.Clamp(value, 0.01f, 5f);
        }

        public void SetHorizontalSensitivity(float value)
        {
            HorizontalSensitivity = Mathf.Clamp(value, 0.01f, 5f);
        }

        public void SetVerticalSensitivity(float value)
        {
            VerticalSensitivity = Mathf.Clamp(value, 0.01f, 5f);
        }

        public void SetFieldOfView(float value)
        {
            DefaultFOV = Mathf.Clamp(value, 50f, 120f);
        }

        public void SetSprintFOV(float value)
        {
            SprintFOV = Mathf.Clamp(value, 50f, 120f);
        }

        public void SetJumpHeight(float value)
        {
            JumpHeight = Mathf.Max(0f, value);
        }

        public void SetCoyoteTime(float value)
        {
            CoyoteTime = Mathf.Max(0f, value);
        }

        public void SetJumpBufferTime(float value)
        {
            JumpBufferTime = Mathf.Max(0f, value);
        }

        public void SetMaxAirJumps(int value)
        {
            MaxAirJumps = Mathf.Clamp(value, 0, 3);
        }

        // =====================================
        // CURSOR
        // =====================================

        private void HandleCursor()
        {
#if ENABLE_INPUT_SYSTEM
            if (UnlockCursorWithEscape &&
                Keyboard.current != null &&
                Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                SetCursorState(false);
            }

            if (Cursor.lockState != CursorLockMode.Locked &&
                Mouse.current != null &&
                Mouse.current.leftButton.wasPressedThisFrame)
            {
                SetCursorState(LockCursor);
            }
#endif
        }

        private void SetCursorState(bool locked)
        {
            Cursor.lockState = locked
                ? CursorLockMode.Locked
                : CursorLockMode.None;

            Cursor.visible = !locked;

            if (_input != null)
                _input.cursorLocked = locked;
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus)
                SetCursorState(LockCursor);
        }

        private void OnEnable()
        {
            _jumpBufferCounter = 0f;
        }

        private void OnDisable()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        // =====================================
        // DEBUG
        // =====================================

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Grounded
                ? new Color(0f, 1f, 0f, 0.35f)
                : new Color(1f, 0f, 0f, 0.35f);

            Gizmos.DrawSphere(
                new Vector3(
                    transform.position.x,
                    transform.position.y - GroundedOffset,
                    transform.position.z
                ),
                GroundedRadius
            );
        }
    }
}
