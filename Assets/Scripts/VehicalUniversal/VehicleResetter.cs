using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Auto-initializes at runtime and lets the player press [R] to reset fallen/flipped vehicles upright.
/// Safe with RockbreakerController's R (Boom Up): while driving an upright Rockbreaker, R still
/// raises the boom; on foot or while inside a tipped/fallen vehicle, R resets the vehicle upright.
/// </summary>
[DisallowMultipleComponent]
public sealed class VehicleResetter : MonoBehaviour
{
    private const float FallenDotThreshold = 0.82f;   // tilted more than ~35 degrees = fallen
    private const float DrivingResetDot = 0.78f;      // inside vehicle: tilted > ~38 degrees -> R resets
    private const float UprightSearchRadius = 15f;    // fallback reset radius if mildly stuck/crooked
    private const float GroundClearance = 0.30f;

    private static VehicleResetter instance;

    private float toastTimer;
    private string toastMessage = string.Empty;
    private bool showPrompt;
    private GUIStyle promptStyle;
    private GUIStyle toastStyle;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoCreate()
    {
        if (instance != null)
            return;

        VehicleResetter existing = FindAnyObjectByType<VehicleResetter>();
        if (existing != null)
        {
            instance = existing;
            return;
        }

        GameObject go = new GameObject("VehicleResetter");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<VehicleResetter>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }
        instance = this;
    }

    private void Start()
    {
        HardenVehiclePhysics();
    }

    /// <summary>
    /// Ensures parked heavy machinery can never be pushed backward by the player's CharacterController.
    /// </summary>
    public static void HardenVehiclePhysics()
    {
        List<Transform> vehicles = CollectVehicles();
        for (int i = 0; i < vehicles.Count; i++)
        {
            Transform v = vehicles[i];
            if (v == null) continue;
            Rigidbody rb = v.GetComponent<Rigidbody>();
            if (rb == null) continue;

            if (rb.mass < 2500f)
                rb.mass = 15000f;

            rb.constraints |= RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

            VehicleCameraMount mount = v.GetComponentInChildren<VehicleCameraMount>(true);
            bool occupied = mount != null && mount.IsOccupied;
            if (!occupied)
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.isKinematic = true;
            }
        }
    }

    private void Update()
    {
        if (toastTimer > 0f)
            toastTimer -= Time.deltaTime;

        Transform target = FindResetTarget(out bool targetIsFallen, out bool playerDrivingThis);
        showPrompt = target != null && targetIsFallen;

        if (!WasResetKeyPressed())
            return;

        if (target == null)
            return;

        // Preserve Rockbreaker's R=BoomUp binding when driving an upright Rockbreaker
        if (playerDrivingThis && !targetIsFallen && target.GetComponentInChildren<RockbreakerController>(true) != null)
            return;

        ResetVehicle(target);
    }

    private static bool WasResetKeyPressed()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard kb = Keyboard.current;
        if (kb != null && kb.rKey.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.R);
#else
        return false;
#endif
    }

    private Transform FindResetTarget(out bool targetIsFallen, out bool playerDrivingThis)
    {
        targetIsFallen = false;
        playerDrivingThis = false;

        List<Transform> vehicles = CollectVehicles();
        if (vehicles.Count == 0)
            return null;

        // 1. If player is actively driving a vehicle, inspect it first
        for (int i = 0; i < vehicles.Count; i++)
        {
            Transform v = vehicles[i];
            VehicleCameraMount mount = v.GetComponentInChildren<VehicleCameraMount>(true);
            if (mount != null && mount.IsOccupied)
            {
                playerDrivingThis = true;
                bool tilted = Vector3.Dot(v.up, Vector3.up) < DrivingResetDot;
                targetIsFallen = tilted;
                return tilted ? v : (v.GetComponentInChildren<RockbreakerController>(true) != null ? v : null);
            }
        }

        // 2. Player is on foot -> prioritize nearest fallen/flipped vehicle anywhere in the scene
        Vector3 refPos = GetPlayerPosition();
        Transform bestFallen = null;
        float bestFallenDistSq = float.PositiveInfinity;
        Transform bestNearby = null;
        float bestNearbyDistSq = UprightSearchRadius * UprightSearchRadius;

        for (int i = 0; i < vehicles.Count; i++)
        {
            Transform v = vehicles[i];
            float distSq = (v.position - refPos).sqrMagnitude;
            if (Vector3.Dot(v.up, Vector3.up) < FallenDotThreshold)
            {
                if (distSq < bestFallenDistSq)
                {
                    bestFallenDistSq = distSq;
                    bestFallen = v;
                }
            }
            else if (distSq < bestNearbyDistSq)
            {
                bestNearbyDistSq = distSq;
                bestNearby = v;
            }
        }

        if (bestFallen != null)
        {
            targetIsFallen = true;
            return bestFallen;
        }

        return bestNearby;
    }

    public bool ResetVehicle(Transform vehicleRoot)
    {
        if (vehicleRoot == null)
            return false;

        // Preserve horizontal heading (yaw) cleanly even if upside down
        Vector3 flatFwd = Vector3.ProjectOnPlane(vehicleRoot.forward, Vector3.up);
        if (flatFwd.sqrMagnitude < 0.001f)
            flatFwd = Vector3.ProjectOnPlane(vehicleRoot.up, Vector3.up);
        if (flatFwd.sqrMagnitude < 0.001f)
            flatFwd = Vector3.forward;
        flatFwd.Normalize();

        Quaternion uprightRot = Quaternion.LookRotation(flatFwd, Vector3.up);
        Vector3 origin = vehicleRoot.position;

        // Find real ground beneath the vehicle (ignoring itself and player)
        float groundY = origin.y;
        bool foundGround = false;
        RaycastHit[] hits = Physics.RaycastAll(origin + Vector3.up * 8f, Vector3.down, 28f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float bestDist = float.PositiveInfinity;
        for (int i = 0; i < hits.Length; i++)
        {
            Collider c = hits[i].collider;
            if (c == null) continue;
            if (c.transform == vehicleRoot || c.transform.IsChildOf(vehicleRoot)) continue;
            if (c is CharacterController || c.CompareTag("Player")) continue;
            if (hits[i].distance < bestDist)
            {
                bestDist = hits[i].distance;
                groundY = hits[i].point.y;
                foundGround = true;
            }
        }

        Rigidbody rb = vehicleRoot.GetComponent<Rigidbody>();
        bool wasKinematic = rb != null && rb.isKinematic;
        if (rb != null && !wasKinematic)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        // Rotate upright first so collider bounds reflect upright height accurately
        vehicleRoot.SetPositionAndRotation(new Vector3(origin.x, foundGround ? groundY + 1.5f : origin.y + 1.5f, origin.z), uprightRot);
        Physics.SyncTransforms();

        // Measure bottom of solid vehicle colliders and seat cleanly above ground
        Collider[] cols = vehicleRoot.GetComponentsInChildren<Collider>(true);
        float minY = float.PositiveInfinity;
        for (int i = 0; i < cols.Length; i++)
        {
            Collider c = cols[i];
            if (c == null || !c.enabled || c.isTrigger) continue;
            if (c.bounds.min.y < minY)
                minY = c.bounds.min.y;
        }

        Vector3 finalPos = vehicleRoot.position;
        if (foundGround && minY < float.PositiveInfinity)
            finalPos.y += (groundY + GroundClearance) - minY;
        else if (!foundGround)
            finalPos.y = origin.y + 1.25f;

        vehicleRoot.SetPositionAndRotation(finalPos, uprightRot);
        if (rb != null)
        {
            rb.position = finalPos;
            rb.rotation = uprightRot;
            rb.constraints |= RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
            if (!wasKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.WakeUp();
            }
        }
        Physics.SyncTransforms();

        toastMessage = $"Vehicle Reset: {vehicleRoot.name}";
        toastTimer = 2.0f;
        Debug.Log($"VehicleResetter: Reset '{vehicleRoot.name}' upright at {finalPos:F2}.", vehicleRoot);
        return true;
    }

    private static List<Transform> CollectVehicles()
    {
        List<Transform> list = new List<Transform>();
        HashSet<Transform> seen = new HashSet<Transform>();

        VehicleCameraMount[] mounts = FindObjectsByType<VehicleCameraMount>();
        for (int i = 0; i < mounts.Length; i++)
        {
            if (mounts[i] == null) continue;
            Transform root = FindVehicleRoot(mounts[i].transform);
            if (root != null && seen.Add(root))
                list.Add(root);
        }

        GameObject[] tagged;
        try
        {
            tagged = GameObject.FindGameObjectsWithTag("Vehical");
        }
        catch
        {
            tagged = null;
        }

        if (tagged != null)
        {
            for (int i = 0; i < tagged.Length; i++)
            {
                if (tagged[i] == null) continue;
                Transform root = FindVehicleRoot(tagged[i].transform);
                if (root != null && root.GetComponent<Rigidbody>() != null && seen.Add(root))
                    list.Add(root);
            }
        }

        return list;
    }

    private static Transform FindVehicleRoot(Transform t)
    {
        Rigidbody rb = t.GetComponentInParent<Rigidbody>();
        if (rb != null) return rb.transform;
        return t.root;
    }

    private static Vector3 GetPlayerPosition()
    {
        CharacterController cc = FindAnyObjectByType<CharacterController>();
        if (cc != null) return cc.transform.position;
        Camera cam = Camera.main;
        if (cam != null) return cam.transform.position;
        return Vector3.zero;
    }

    private void OnGUI()
    {
        if (!showPrompt && toastTimer <= 0f)
            return;

        if (promptStyle == null)
        {
            promptStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(1f, 0.92f, 0.45f, 1f) }
            };
            toastStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.55f, 1f, 0.65f, 1f) }
            };
        }

        Color prev = GUI.color;
        if (toastTimer > 0f)
        {
            Rect r = new Rect((Screen.width - 280f) * 0.5f, 24f, 280f, 34f);
            GUI.color = new Color(0.04f, 0.06f, 0.05f, 0.72f);
            GUI.Box(r, GUIContent.none);
            GUI.color = Color.white;
            GUI.Label(r, toastMessage, toastStyle);
        }
        else if (showPrompt)
        {
            Rect r = new Rect((Screen.width - 300f) * 0.5f, Screen.height - 96f, 300f, 32f);
            GUI.color = new Color(0.06f, 0.05f, 0.02f, 0.72f);
            GUI.Box(r, GUIContent.none);
            GUI.color = Color.white;
            GUI.Label(r, "Press [R] to Reset Fallen Vehicle", promptStyle);
        }
        GUI.color = prev;
    }
}
