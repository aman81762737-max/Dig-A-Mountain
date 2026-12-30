using UnityEngine;
using DigAMountain.Items;

[CreateAssetMenu(
    fileName = "New Item Data",
    menuName = "Dig A Mountain/Items/Item Data")]
public sealed class ToolData : ScriptableObject
{
    [Header("Identification")]
    public string toolName = "Tool";
    public Sprite icon;
    public ItemType itemType = ItemType.Tool;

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

    [Header("Mining (Only used for Tool type)")]
    [Tooltip("Maximum reach for this tool, capped by the controller's Mining Distance.")]
    [Min(0.1f)] public float miningDistance = 5f;
    [Tooltip("Time between mining attempts while this tool is equipped.")]
    [Min(0.01f)] public float miningInterval = 0.2f;
    [Tooltip("Amount of terrain removed per hit. Larger values process more terrain cells per hit.")]
    [Min(0.01f)] public float digRadius = 0.18f;

    [Header("Weapon (Only used for Weapon type)")]
    [Min(0f)] public float damage = 25f;
    [Min(0.1f)] public float attackRange = 3f;
    [Min(0.1f)] public float attackCooldown = 0.5f;
    public AudioClip attackSound;

    [Header("Consumable (Only used for Consumable type)")]
    [Min(0f)] public float healAmount = 50f;
    [Min(0f)] public float consumeTime = 2f;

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

            return "Dig A Mountain - " + itemName;
        }
    }

    public bool IsMiningTool => itemType == ItemType.Tool;
    public bool IsWeapon => itemType == ItemType.Weapon;
    public bool IsConsumable => itemType == ItemType.Consumable;
    public bool IsKey => itemType == ItemType.Key;
    public bool IsQuest => itemType == ItemType.Quest;
    public bool IsAmmo => itemType == ItemType.Ammo;
}
