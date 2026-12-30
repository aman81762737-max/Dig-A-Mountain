using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class C4Detonator : MonoBehaviour
{
    private const float SpeedOfSound = 343f;

    [Header("Detonation")]
    [SerializeField] private KeyCode detonateKey = KeyCode.G;
    [SerializeField] private bool requireLineOfSight = false;
    [SerializeField] private float maxDetonationDistance = 50f;
    [SerializeField] private Transform playerTransform;

    [Header("Charge size (scales crater, blast, trees and effects)")]
    [SerializeField, Range(0.5f, 25f)] private float chargeKg = 5f;

    [Header("Effects")]
    [SerializeField] private GameObject mainExplosionPrefab;
    [SerializeField] private GameObject debrisPrefab;      // dust and smoke
    [SerializeField] private GameObject shockwavePrefab;
    [SerializeField] private GameObject scorchDecalPrefab; // optional burn mark
    [SerializeField] private float explosionScale = 1f;
    [SerializeField] private float explosionLifetime = 5f;
    [SerializeField] private float flashIntensity = 20f;

    [Header("Audio")]
    [SerializeField] private AudioClip explosionSound;
    [SerializeField] private float explosionVolume = 1f;

    [Header("Crater")]
    [SerializeField] private bool destroyTerrain = true;
    [SerializeField] private LayerMask terrainLayer = -1;
    [SerializeField] private float craterSize = 1.4f;                      // crater radius for a 1 kg charge
    [SerializeField, Range(0.2f, 0.8f)] private float craterDepth = 0.45f; // depth as a share of the radius

    [Header("Flying rubble")]
    [SerializeField] private GameObject[] rubblePrefabs; // optional rocks, colliders must be convex
    [SerializeField] private Material rubbleMaterial;    // empty = copy the ground's material
    [SerializeField] private int rubbleCount = 35;
    [SerializeField] private float rubbleSpeed = 11f;

    [Header("Blast physics")]
    [SerializeField] private bool applyExplosionForce = true;
    [SerializeField] private float blastSize = 6f;       // push radius for a 1 kg charge
    [SerializeField] private float blastImpulse = 1500f; // heavy objects move less
    [SerializeField] private float maxBlastSpeed = 18f;

    [Header("Trees")]
    [SerializeField] private bool destroyTrees = true;
    [SerializeField] private LayerMask treeLayer = -1;
    [SerializeField] private float treeFellSize = 3f;    // felling radius for a 1 kg charge
    [SerializeField] private float treePushSpeed = 4f;

    [Header("Fire (a C4 blast leaves very little)")]
    [SerializeField] private GameObject[] firePrefabs;
    [SerializeField] private Vector2Int fireCount = new Vector2Int(1, 3);
    [SerializeField] private float fireSpreadRadius = 3f;
    [SerializeField] private float fireMinLifetime = 10f;
    [SerializeField] private float fireMaxLifetime = 30f;
    [SerializeField] private float fireCoolDownRate = 0.5f;
    [SerializeField] private LayerMask groundLayer = -1;

    private bool hasDetonated;

    // Real blasts grow with the cube root of the charge weight
    private float ChargeRoot => Mathf.Pow(chargeKg, 1f / 3f);
    private float CraterRadius => craterSize * ChargeRoot;
    private float BlastRadius => blastSize * ChargeRoot;
    private float TreeFellRadius => treeFellSize * ChargeRoot;

    private void Awake()
    {
        if (playerTransform == null)
        {
            GameObject player = GameObject.FindGameObjectWithTag("Player");
            if (player != null)
                playerTransform = player.transform;
        }
    }

    private void Update()
    {
        if (!hasDetonated && Input.GetKeyDown(detonateKey) && CanDetonate())
            Detonate();
    }

    private bool CanDetonate()
    {
        if (playerTransform == null)
            return true;

        Vector3 toCharge = transform.position - playerTransform.position;
        if (toCharge.magnitude > maxDetonationDistance)
            return false;

        if (requireLineOfSight &&
            Physics.Raycast(playerTransform.position, toCharge, out RaycastHit hit, toCharge.magnitude, ~0, QueryTriggerInteraction.Ignore))
        {
            return hit.collider.transform.IsChildOf(transform);
        }

        return true;
    }

    public void Detonate()
    {
        if (hasDetonated)
            return;

        hasDetonated = true;
        StartCoroutine(Explode());
    }

    private IEnumerator Explode()
    {
        // Hide the charge but keep it alive until every delayed part has run
        HideCharge();

        bool onSurface = FindSurface(out Vector3 point, out Vector3 normal, out Material ground);
        Vector3 origin = point + normal * 0.5f; // just off the surface, so the floor doesn't block the blast

        if (destroyTerrain && onSurface) CarveCrater(point, normal);
        if (applyExplosionForce) ApplyBlast(origin);
        if (destroyTrees) FellTrees(origin);

        SpawnEffects(point, normal);

        if (onSurface)
        {
            SpawnRubble(point, normal, ground);

            if (scorchDecalPrefab != null)
                Instantiate(scorchDecalPrefab, point + normal * 0.5f,
                    Quaternion.LookRotation(-normal) * Quaternion.Euler(0f, 0f, Random.Range(0f, 360f)));
        }

        PlaySoundAndShake(origin);

        yield return Flash(origin);
        yield return new WaitForSeconds(0.2f); // fires catch a moment after the blast
        SpawnFire(point);

        Destroy(gameObject);
    }

    private void HideCharge()
    {
        foreach (Renderer r in GetComponentsInChildren<Renderer>()) r.enabled = false;
        foreach (Collider c in GetComponentsInChildren<Collider>()) c.enabled = false;
        foreach (Light l in GetComponentsInChildren<Light>()) l.enabled = false;

        if (TryGetComponent(out Rigidbody body))
            body.isKinematic = true;
    }

    // Finds the ground or wall the charge is stuck to, so the blast faces the right way
    private bool FindSurface(out Vector3 point, out Vector3 normal, out Material material)
    {
        const float backOff = 0.5f;
        const float reach = 1.5f;

        point = transform.position;
        normal = Vector3.up;
        material = null;
        float best = float.MaxValue;

        Vector3[] directions =
        {
            -transform.up, transform.up,
            transform.forward, -transform.forward,
            transform.right, -transform.right
        };

        foreach (Vector3 direction in directions)
        {
            Vector3 start = transform.position - direction * backOff;
            if (!Physics.Raycast(start, direction, out RaycastHit hit, backOff + reach, ~0, QueryTriggerInteraction.Ignore))
                continue;

            float gap = Mathf.Abs(hit.distance - backOff);
            if (gap >= best)
                continue;

            best = gap;
            point = hit.point;
            normal = hit.normal;
            material = hit.collider.TryGetComponent(out Renderer surface) ? surface.sharedMaterial : null;
        }

        return best < float.MaxValue;
    }

    // One wide, ragged bowl made from many overlapping digs
    private void CarveCrater(Vector3 point, Vector3 normal)
    {
        float radius = CraterRadius;

        // A set, so terrain with many colliders is only dug once
        var terrains = new HashSet<MineableTerrain>();
        foreach (Collider hit in Physics.OverlapSphere(point, radius, terrainLayer, QueryTriggerInteraction.Ignore))
        {
            MineableTerrain terrain = hit.GetComponentInParent<MineableTerrain>();
            if (terrain != null && terrain.isActiveAndEnabled)
                terrains.Add(terrain);
        }

        if (terrains.Count == 0)
            return;

        // Two axes lying flat on the surface, so walls and slopes work too
        Vector3 right = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
        Vector3 forward = Vector3.Cross(right, normal);
        float depth = radius * craterDepth;

        // Removes a rounded scoop, "scoopDepth" deep, "distance" away from the centre
        void Scoop(float distance, float angle, float size, float scoopDepth)
        {
            Vector3 side = right * Mathf.Cos(angle) + forward * Mathf.Sin(angle);
            Vector3 centre = point + side * distance + normal * (size - scoopDepth);

            foreach (MineableTerrain terrain in terrains)
                terrain.Dig(centre, size);
        }

        // 1. Deep middle
        Scoop(0f, 0f, radius * 0.6f, depth);

        // 2. Overlapping ring that widens the middle into one bowl
        for (int i = 0; i < 7; i++)
        {
            float angle = (i + Random.Range(-0.2f, 0.2f)) * Mathf.PI * 2f / 7f;
            Scoop(radius * Random.Range(0.4f, 0.55f), angle, radius * Random.Range(0.45f, 0.52f), depth * 0.7f);
        }

        // 3. Small random bites, so the edge is broken instead of a perfect circle
        for (int i = 0; i < 9; i++)
        {
            float size = radius * Random.Range(0.2f, 0.3f);
            Scoop(radius * Random.Range(0.65f, 0.85f), Random.Range(0f, Mathf.PI * 2f), size, size * 0.5f);
        }
    }

    private void ApplyBlast(Vector3 origin)
    {
        float radius = BlastRadius;
        var pushed = new HashSet<Rigidbody>(); // one push per body, however many colliders it has

        foreach (Collider hit in Physics.OverlapSphere(origin, radius, ~0, QueryTriggerInteraction.Ignore))
        {
            Rigidbody body = hit.attachedRigidbody;
            if (body == null || body.isKinematic || !pushed.Add(body))
                continue;

            Vector3 target = body.worldCenterOfMass;
            float falloff = Mathf.Clamp01(1f - Vector3.Distance(origin, target) / radius);
            falloff *= falloff; // force drops off fast with distance

            // Cover: something solid in the way soaks up most of the blast
            if (Physics.Linecast(origin, target, out RaycastHit cover, ~0, QueryTriggerInteraction.Ignore) && cover.rigidbody != body)
                falloff *= 0.2f;

            float speed = Mathf.Min(blastImpulse * falloff / body.mass, maxBlastSpeed);
            Vector3 direction = ((target - origin).normalized + Vector3.up * 0.35f).normalized;

            body.AddForce(direction * speed, ForceMode.VelocityChange);
            body.AddTorque(Random.insideUnitSphere * speed, ForceMode.VelocityChange);
        }
    }

    private void FellTrees(Vector3 origin)
    {
        float radius = TreeFellRadius;
        var done = new HashSet<Transform>();

        foreach (Collider hit in Physics.OverlapSphere(origin, radius, treeLayer, QueryTriggerInteraction.Ignore))
        {
            TreeSawFelling tree = hit.GetComponentInParent<TreeSawFelling>();
            Transform target;

            if (tree != null && tree.isActiveAndEnabled && !tree.IsFelled)
                target = tree.transform;
            else if (tree == null && hit.GetComponent<LODGroup>() != null &&
                     (hit.attachedRigidbody == null || hit.attachedRigidbody.isKinematic))
                target = hit.transform;
            else
                continue;

            if (!done.Add(target))
                continue;

            Vector3 away = Vector3.ProjectOnPlane(target.position - origin, Vector3.up).normalized;
            float closeness = 1f - Mathf.Clamp01(Vector3.Distance(origin, hit.ClosestPointOnBounds(origin)) / radius);

            if (!target.TryGetComponent(out Rigidbody body))
            {
                body = target.gameObject.AddComponent<Rigidbody>();
                body.mass = tree != null ? 100f : 50f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            }
            body.isKinematic = false;

            if (tree != null)
                tree.AdvanceCut(1f, target.position, away);

            // Tip the top away from the blast. Closer trees go over harder.
            float push = treePushSpeed * (0.25f + closeness);
            body.AddForce(away * push, ForceMode.VelocityChange);
            body.AddTorque(Vector3.Cross(Vector3.up, away) * (push * 0.4f), ForceMode.VelocityChange);
        }
    }

    private void SpawnRubble(Vector3 point, Vector3 normal, Material ground)
    {
        Material material = rubbleMaterial != null ? rubbleMaterial : ground;

        for (int i = 0; i < rubbleCount; i++)
        {
            // Thrown out in a wide cone from the surface
            Vector3 direction = (normal + Random.insideUnitSphere * 0.9f).normalized;
            Vector3 position = point + normal * 0.3f
                             + Vector3.ProjectOnPlane(Random.insideUnitSphere, normal) * (CraterRadius * 0.4f);

            GameObject prefab = rubblePrefabs != null && rubblePrefabs.Length > 0
                ? rubblePrefabs[Random.Range(0, rubblePrefabs.Length)]
                : null;

            GameObject chunk;
            if (prefab != null)
            {
                chunk = Instantiate(prefab, position, Random.rotation);
                chunk.transform.localScale *= Random.Range(0.5f, 1.5f);
                if (chunk.GetComponentsInChildren<Collider>().Length == 0)
                    chunk.AddComponent<BoxCollider>();
            }
            else
            {
                // Mostly small stones, only a few big ones
                float size = Mathf.Lerp(0.08f, 0.35f, Random.value * Random.value);

                chunk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chunk.transform.SetPositionAndRotation(position, Random.rotation);
                chunk.transform.localScale = new Vector3(size, size * Random.Range(0.5f, 1f), size * Random.Range(0.7f, 1.3f));
                if (material != null)
                    chunk.GetComponent<Renderer>().sharedMaterial = material;
            }

            if (!chunk.TryGetComponent(out Rigidbody body))
                body = chunk.AddComponent<Rigidbody>();

            body.mass = 0.5f; // light, so rubble doesn't shove the player around
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.AddForce(direction * (rubbleSpeed * Random.Range(0.4f, 1.2f)), ForceMode.VelocityChange);
            body.AddTorque(Random.insideUnitSphere * 10f, ForceMode.VelocityChange);

            Destroy(chunk, Random.Range(6f, 10f));
        }
    }

    private void SpawnEffects(Vector3 point, Vector3 normal)
    {
        float scale = explosionScale * Mathf.Pow(chargeKg / 5f, 1f / 3f);
        Quaternion tilt = Quaternion.FromToRotation(Vector3.up, normal);

        SpawnParticles(mainExplosionPrefab, point, tilt, scale, explosionLifetime);
        SpawnParticles(debrisPrefab, point, tilt, scale, explosionLifetime * 2f); // dust hangs in the air
        SpawnParticles(shockwavePrefab, point, tilt, scale, explosionLifetime * 0.5f);
    }

    // lifetime 0 = don't destroy
    private static GameObject SpawnParticles(GameObject prefab, Vector3 position, Quaternion tilt, float scale, float lifetime)
    {
        if (prefab == null)
            return null;

        GameObject effect = Instantiate(prefab, position, tilt * prefab.transform.rotation);
        effect.transform.localScale *= scale;

        foreach (ParticleSystem ps in effect.GetComponentsInChildren<ParticleSystem>())
        {
            ParticleSystem.MainModule main = ps.main;
            main.loop = false;
            if (!Mathf.Approximately(scale, 1f))
                main.scalingMode = ParticleSystemScalingMode.Hierarchy; // otherwise children ignore the scale

            ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Play(false);
        }

        if (lifetime > 0f)
            Destroy(effect, lifetime);

        return effect;
    }

    private void PlaySoundAndShake(Vector3 origin)
    {
        Camera view = CameraShake.ActiveCamera;
        Transform ear = view != null ? view.transform : playerTransform;
        float distance = ear != null ? Vector3.Distance(ear.position, origin) : 0f;
        float delay = distance / SpeedOfSound; // far away, you see the flash before you hear the bang

        CameraShake.Shake(1f - distance / (BlastRadius * 4f), delay);

        if (explosionSound == null)
            return;

        // A separate object, so the sound isn't cut off when the charge is destroyed
        var speaker = new GameObject("C4 Audio");
        speaker.transform.position = origin;

        AudioSource source = speaker.AddComponent<AudioSource>();
        source.clip = explosionSound;
        source.volume = explosionVolume;
        source.spatialBlend = 1f;
        source.minDistance = 15f;
        source.maxDistance = 500f;
        source.pitch = Random.Range(0.92f, 1.05f);

        // Far blasts sound muffled
        AudioLowPassFilter muffle = speaker.AddComponent<AudioLowPassFilter>();
        muffle.cutoffFrequency = Mathf.Lerp(22000f, 1200f, distance / 150f);

        source.PlayDelayed(delay);
        Destroy(speaker, delay + explosionSound.length / source.pitch + 0.1f);
    }

    private IEnumerator Flash(Vector3 position)
    {
        var flashObject = new GameObject("C4 Flash");
        flashObject.transform.position = position;

        Light flash = flashObject.AddComponent<Light>();
        flash.type = LightType.Point;
        flash.color = new Color(1f, 0.78f, 0.5f);
        flash.range = BlastRadius * 2f;
        Destroy(flashObject, 1f);

        const float duration = 0.15f;
        for (float t = 0f; t < duration; t += Time.deltaTime)
        {
            flash.intensity = flashIntensity * (1f - t / duration);
            yield return null;
        }
        flash.intensity = 0f;
    }

    private void SpawnFire(Vector3 point)
    {
        if (firePrefabs == null || firePrefabs.Length == 0)
            return;

        int count = Random.Range(fireCount.x, fireCount.y + 1);
        for (int i = 0; i < count; i++)
        {
            GameObject prefab = firePrefabs[Random.Range(0, firePrefabs.Length)];
            if (prefab == null)
                continue;

            Vector2 offset = Random.insideUnitCircle * fireSpreadRadius;
            Vector3 above = point + new Vector3(offset.x, 2f, offset.y);

            // No ground below means no floating flames
            if (!Physics.Raycast(above, Vector3.down, out RaycastHit ground, CraterRadius + 4f, groundLayer, QueryTriggerInteraction.Ignore)
                || ground.rigidbody != null)
                continue;

            GameObject fire = SpawnParticles(prefab, ground.point, Quaternion.identity, 1f, 0f);

            if (!fire.TryGetComponent(out FireCooling cooling))
                cooling = fire.AddComponent<FireCooling>();

            cooling.Initialize(fireMinLifetime, fireMaxLifetime, fireCoolDownRate);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, CraterRadius);

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, TreeFellRadius);

        Gizmos.color = Color.blue;
        Gizmos.DrawWireSphere(transform.position, BlastRadius);

        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(transform.position, fireSpreadRadius);
    }
}