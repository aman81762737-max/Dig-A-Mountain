using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Attached to EVERY felled or falling tree (C4, Yellow/Blue blast, Pink Laser cut, Saw felling).
/// Guarantees:
///   1. Tree topples cleanly around a single horizontal fall axis (never drops straight down,
///      never spins/twists like a ball or helicopter).
///   2. Once fallen/settled on the ground, X/Y/Z rotation is PERMANENTLY frozen so nothing
///      (even follow-up explosions) can ever roll or rotate it like a ball.
///   3. All colliders on the fallen tree ignore collisions with Player / CharacterController
///      so the player can never get stuck near or inside fallen trees.
/// </summary>
[DisallowMultipleComponent]
public sealed class FallenTreeStabilizer : MonoBehaviour
{
    private Rigidbody rb;
    private Vector3 fallAxis = Vector3.right;
    private float initialToppleSpeed = 1.9f;
    private bool isHinged;
    private bool configured;
    private bool rotationLocked;
    private bool hasHitGround;
    private float elapsed;
    private float nextPlayerIgnoreCheck;
    private readonly HashSet<(Collider, Collider)> ignoredPairs = new HashSet<(Collider, Collider)>();

    private const float MaxFallingSeconds = 2.0f;
    private const float GroundSettleDelay = 0.45f;
    private const float LockDotUpThreshold = 0.20f; // ~78 degrees tilted (flat on ground!)
    private const float ExtraFallGravity = 14.0f;   // punchy video-game gravity (adds to -9.81 m/s^2 while falling)

    public bool IsRotationLocked => rotationLocked;

    public static FallenTreeStabilizer Attach(
        GameObject treeObject,
        Vector3 fallDirectionWS,
        float toppleAngularSpeed = 1.95f,
        bool hinged = false)
    {
        if (treeObject == null)
            return null;

        FallenTreeStabilizer stab = treeObject.GetComponent<FallenTreeStabilizer>();
        if (stab == null)
            stab = treeObject.AddComponent<FallenTreeStabilizer>();

        stab.Configure(fallDirectionWS, toppleAngularSpeed, hinged);
        return stab;
    }

    public static bool IsFallenTreeBody(Rigidbody body)
    {
        if (body == null)
            return false;

        if (body.GetComponent<FallenTreeStabilizer>() != null ||
            body.GetComponent<FelledTreeDespawn>() != null ||
            body.GetComponent<DigAMountain.Weapons.LaserSliceablePiece>() != null)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ignores collisions between every collider under <paramref name="root"/> and all
    /// active Player / CharacterController colliders so the player never gets stuck.
    /// </summary>
    public static void IgnorePlayerCollisions(GameObject root, HashSet<(Collider, Collider)> cache = null)
    {
        if (root == null)
            return;

        Collider[] treeCols = root.GetComponentsInChildren<Collider>(true);
        if (treeCols.Length == 0)
            return;

        List<Collider> playerCols = CollectPlayerColliders();
        if (playerCols.Count == 0)
            return;

        for (int i = 0; i < treeCols.Length; i++)
        {
            Collider tc = treeCols[i];
            if (tc == null || !tc.enabled || tc.isTrigger)
                continue;

            for (int j = 0; j < playerCols.Count; j++)
            {
                Collider pc = playerCols[j];
                if (pc == null || !pc.enabled || pc == tc)
                    continue;

                if (cache != null && !cache.Add((tc, pc)))
                    continue;

                Physics.IgnoreCollision(tc, pc, true);
            }
        }
    }

    private static List<Collider> CollectPlayerColliders()
    {
        List<Collider> result = new List<Collider>(8);
        HashSet<Collider> seen = new HashSet<Collider>();

        CharacterController[] controllers = FindObjectsByType<CharacterController>();
        for (int i = 0; i < controllers.Length; i++)
        {
            CharacterController cc = controllers[i];
            if (cc != null && seen.Add(cc))
                result.Add(cc);
        }

        GameObject[] players;
        try
        {
            players = GameObject.FindGameObjectsWithTag("Player");
        }
        catch
        {
            players = null;
        }

        if (players != null)
        {
            for (int i = 0; i < players.Length; i++)
            {
                GameObject p = players[i];
                if (p == null) continue;
                Collider[] cols = p.GetComponentsInChildren<Collider>(true);
                for (int j = 0; j < cols.Length; j++)
                {
                    Collider c = cols[j];
                    if (c != null && !c.isTrigger && seen.Add(c))
                        result.Add(c);
                }
            }
        }

        return result;
    }

    private void Configure(Vector3 fallDirectionWS, float toppleAngularSpeed, bool hinged)
    {
        rb = GetComponent<Rigidbody>();
        isHinged = hinged;
        initialToppleSpeed = Mathf.Clamp(toppleAngularSpeed, 0.5f, 4.0f);

        Vector3 flatDir = Vector3.ProjectOnPlane(fallDirectionWS, Vector3.up);
        if (flatDir.sqrMagnitude < 0.0001f)
            flatDir = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (flatDir.sqrMagnitude < 0.0001f)
            flatDir = Vector3.forward;
        flatDir.Normalize();

        fallAxis = Vector3.Cross(Vector3.up, flatDir).normalized;
        if (fallAxis.sqrMagnitude < 0.0001f)
            fallAxis = Vector3.right;

        configured = true;
        rotationLocked = false;
        hasHitGround = false;
        elapsed = 0f;

        if (rb != null)
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.constraints = RigidbodyConstraints.None;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.angularDamping = 0.02f; // crisp, heavy gravity fall (zero slow-motion!)
            rb.linearDamping = 0.02f;
            rb.maxAngularVelocity = 12.0f;
            rb.WakeUp();

            // Kick a snappy single-axis topple right away so the tree tips over cleanly and never drops straight down
            if (Vector3.Dot(transform.up, Vector3.up) > 0.55f)
            {
                rb.angularVelocity = fallAxis * Mathf.Max(initialToppleSpeed, 2.75f);
            }
        }

        // Ignore neighboring trees while falling so nearby forest trunks/leaves don't stall it in mid-air!
        IgnoreNeighborTreeCollisions();
        IgnorePlayerCollisions(gameObject, ignoredPairs);
        nextPlayerIgnoreCheck = Time.time + 0.35f;
    }

    private void IgnoreNeighborTreeCollisions()
    {
        Collider[] myCols = GetComponentsInChildren<Collider>(true);
        if (myCols.Length == 0) return;

        TreeSawFelling[] otherTrees = FindObjectsByType<TreeSawFelling>();
        for (int ti = 0; ti < otherTrees.Length; ti++)
        {
            TreeSawFelling other = otherTrees[ti];
            if (other == null || other.gameObject == gameObject) continue;
            Collider[] otherCols = other.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < myCols.Length; i++)
            {
                Collider mc = myCols[i];
                if (mc == null || !mc.enabled || mc.isTrigger) continue;
                for (int j = 0; j < otherCols.Length; j++)
                {
                    Collider oc = otherCols[j];
                    if (oc == null || !oc.enabled || oc.isTrigger) continue;
                    Physics.IgnoreCollision(mc, oc, true);
                }
            }
        }
    }

    private void Start()
    {
        IgnorePlayerCollisions(gameObject, ignoredPairs);
    }

    private void FixedUpdate()
    {
        if (!configured)
            return;

        if (Time.time >= nextPlayerIgnoreCheck)
        {
            // Re-run briefly in case the player exited a vehicle and re-enabled CharacterController
            IgnorePlayerCollisions(gameObject, ignoredPairs);
            nextPlayerIgnoreCheck = Time.time + 0.6f;
        }

        if (rb == null)
            return;

        elapsed += Time.fixedDeltaTime;

        if (rotationLocked)
        {
            if (rb.angularVelocity.sqrMagnitude > 0.00001f)
                rb.angularVelocity = Vector3.zero;

            // Quickly bleed horizontal skid once down so fallen trunks rest heavily instead of sliding around
            Vector3 v = rb.linearVelocity;
            v.x *= 0.90f;
            v.z *= 0.90f;
            rb.linearVelocity = v;
            return;
        }

        // Real accelerating pendulum gravity around the single horizontal fall axis + extra downward pull
        float currentUpDot = Vector3.Dot(transform.up, Vector3.up);
        float sinTilt = Mathf.Sqrt(Mathf.Clamp01(1f - currentUpDot * currentUpDot));
        float gravityAccel = 3.2f + sinTilt * 11.5f;

        if (!hasHitGround)
            rb.AddForce(Vector3.down * ExtraFallGravity, ForceMode.Acceleration);

        if (!isHinged)
        {
            float alongFall = Vector3.Dot(rb.angularVelocity, fallAxis);
            float boosted = Mathf.Clamp(alongFall + gravityAccel * Time.fixedDeltaTime, Mathf.Max(initialToppleSpeed, 2.2f), 9.5f);
            rb.angularVelocity = fallAxis * boosted;
        }
        else if (currentUpDot > LockDotUpThreshold)
        {
            float alongFall = Vector3.Dot(rb.angularVelocity, fallAxis);
            float boosted = Mathf.Clamp(alongFall + gravityAccel * Time.fixedDeltaTime, Mathf.Max(initialToppleSpeed, 2.0f), 9.5f);
            rb.angularVelocity = fallAxis * boosted;
        }

        bool tiltedDown = currentUpDot <= LockDotUpThreshold;
        bool settledOnGround = hasHitGround && elapsed >= GroundSettleDelay && currentUpDot < 0.42f;
        bool timedOut = elapsed >= MaxFallingSeconds;

        if (tiltedDown || settledOnGround || timedOut)
        {
            LockRotationNow();
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (collision == null || collision.collider == null)
            return;

        // Ignore collisions with player just in case a collider was created late
        if (collision.collider is CharacterController ||
            collision.collider.CompareTag("Player"))
        {
            IgnorePlayerCollisions(gameObject, ignoredPairs);
            return;
        }

        // Only count real ground/flat-surface impacts (normal pointing mostly up) once tree is actually falling!
        if (elapsed > 0.18f && collision.contactCount > 0 && collision.GetContact(0).normal.y > 0.55f)
            hasHitGround = true;
    }

    private void LockRotationNow()
    {
        if (rotationLocked)
            return;
        rotationLocked = true;

        if (rb == null)
            return;

        // Remove any HingeJoint before locking rotation so PhysX doesn't fight itself
        HingeJoint hj = GetComponent<HingeJoint>();
        if (hj != null)
            Destroy(hj);

        rb.angularVelocity = Vector3.zero;
        rb.constraints |= RigidbodyConstraints.FreezeRotation;
        rb.linearDamping = 3.5f;
        rb.angularDamping = 10f;
    }
}
