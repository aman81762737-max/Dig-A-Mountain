using UnityEngine;

[CreateAssetMenu(
    fileName = "JackhammerData",
    menuName = "Dig A Mountain/Tools/Mechanical/Jackhammer Data")]
public sealed class JackhammerData : ScriptableObject
{
    [Header("Pickup")]
    public string pickupName = "Jackhammer";
    public GameObject worldPickupPrefab;
    public GameObject heldModelPrefab;
    public bool hideCrosshairWhileEquipped = true;

    [Header("Held Pose")]
    public Vector3 heldLocalPosition = new Vector3(0.32f, -0.24f, 0.52f);
    public Vector3 heldLocalRotation;
    public Vector3 heldLocalScale = Vector3.one;
    public Vector3 chiselAxis = Vector3.forward;

    [Header("Impact Mining")]
    [Range(25f, 35f)] public float impactsPerSecond = 30f;
    [Tooltip("Maximum surface distance measured from ChiselTip to the target. A hit outside this range never mines.")]
    [Min(0.1f)] public float effectiveRange = 2.5f;
    [Tooltip("Radius of the chisel-tip contact cast. Set to zero for a precise ray.")]
    [Min(0f)] public float tipContactRadius = 0.035f;
    [Min(0f)] public float tipRayBackstep = 0.05f;
    [Min(0.01f)] public float impactRadius = 0.16f;
    [Min(0.01f)] public float impactStrength = 1f;
    [Tooltip("Impacts are accumulated and applied to terrain at this interval.")]
    [Min(0.05f)] public float terrainBatchInterval = 0.2f;
    [Min(1)] public int maximumImpactsPerBatch = 16;
    [Range(0.01f, 1f)] public float precisionAimScale = 0.65f;

    [Header("Motor Timing")]
    [Min(0.01f)] public float startupDuration = 0.3f;
    [Min(0.01f)] public float shutdownDuration = 0.25f;

    [Header("Procedural Motion")]
    public bool enableProceduralAnimation = true;
    public AnimationCurve motorEnvelopeCurve =
        AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
    [Min(0f)] public float chiselStroke = 0.045f;
    [Min(0f)] public float vibrationPosition = 0.006f;
    [Min(0f)] public float vibrationRotation = 1.2f;
    [Range(0f, 1f)] public float gripMotionScale = 0.12f;
    [Range(0f, 2f)] public float mainHousingMotionScale = 1f;
    [Range(0f, 1f)] public float lowerAssemblyMotionScale = 0.2f;
    [Range(0f, 2f)] public float chiselAssemblyMotionScale = 0.6f;
    [Min(0f)] public float recoilDistance = 0.025f;
    [Min(0.05f)] public float recoilDuration = 0.22f;
    public AnimationCurve recoilEnvelopeCurve = new AnimationCurve(
        new Keyframe(0f, 0f),
        new Keyframe(0.15f, 1f),
        new Keyframe(1f, 0f));

    [Header("Electric Battery")]
    [Min(1f)] public float batteryCapacitySeconds = 75f;
    [Min(0f)] public float batteryDrainPerSecond = 1f;
    [Range(0.01f, 0.5f)] public float lowBatteryThreshold = 0.2f;

    [Header("Camera Feedback")]
    public bool enableCameraShake = true;
    [Range(0f, 1f)] public float continuousShakeIntensity = 0.025f;
    [Range(0f, 1f)] public float impactShakeIntensity = 0.055f;
    [Min(0.05f)] public float impactShakeDuration = 0.22f;
    public AnimationCurve impactShakeEnvelopeCurve = new AnimationCurve(
        new Keyframe(0f, 0f),
        new Keyframe(0.15f, 1f),
        new Keyframe(1f, 0f));
    public bool reducedMotion;

    public string displayName =>
        string.IsNullOrWhiteSpace(pickupName) ? name : pickupName;
}
