using UnityEngine;

[CreateAssetMenu(
    fileName = "New Tool Data",
    menuName = "Dig A Mountain/Tools/Tool Data")]
public sealed class ToolData : ScriptableObject
{
    [Header("Identification")]
    public string toolName = "Tool";
    public Sprite icon;

    [Header("Prefabs")]
    [Tooltip("World pickup prefab. Used when dropping this tool during a swap.")]
    public GameObject worldPickupPrefab;
    [Tooltip("Optional first-person prefab. If empty, the picked-up object is reused.")]
    public GameObject heldPrefab;

    [Header("First-Person Pose")]
    public Vector3 heldLocalPosition = new Vector3(0.28f, -0.22f, 0.5f);
    public Vector3 heldLocalRotation;
    public Vector3 heldLocalScale = Vector3.one;
    public bool castShadows;

    [Header("Mining")]
    [Tooltip("Maximum reach for this tool, capped by the controller's Mining Distance.")]
    [Min(0.1f)] public float miningDistance = 5f;
    [Tooltip("Time between mining attempts while this tool is equipped.")]
    [Min(0.01f)] public float miningInterval = 0.2f;
    [Tooltip("Amount of terrain removed per hit. Larger values process more terrain cells per hit.")]
    [Min(0.01f)] public float digRadius = 0.18f;

    [Header("Activation Animation")]
    public bool playBreakingAnimation = true;
    [Min(0.05f)] public float activationDuration = 0.42f;
    [Range(0.05f, 0.8f)] public float preparationFraction = 0.3f;
    [Range(0.05f, 0.6f)] public float recoveryFraction = 0.3f;
    public Vector3 preparationPosition = new Vector3(0f, -0.04f, -0.08f);
    public Vector3 preparationRotation = new Vector3(-25f, -8f, 0f);
    public Vector3 activationPosition = new Vector3(0f, -0.05f, 0.13f);
    public Vector3 activationRotation = new Vector3(60f, 0f, -12f);
    public Vector3 impactPosition = new Vector3(0f, 0f, -0.025f);
    public Vector3 impactRotation = new Vector3(-12f, 0f, 0f);
    [Min(0f)] public float idleMovementIntensity;
    [Min(0f)] public float idleMovementFrequency = 1.5f;

    public string displayName
    {
        get
        {
            string itemName = string.IsNullOrWhiteSpace(toolName)
                ? name
                : toolName;

            return "PrimitiveTools - " + itemName;
        }
    }
}
