using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public class C4Detonator : MonoBehaviour, DigAMountain.Weapons.ILaserExplosive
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
    [SerializeField] private Material rubbleMaterial;    // empty = copy the surface's material per chunk
    [SerializeField] private int rubbleCount = 35;       // per 1 kg charge, scaled by chargeKg^(1/3)
    [SerializeField] private float rubbleSpeed = 11f;
    [SerializeField, Range(0.1f, 8f)] private float debrisUVTiling = 1f; // world-units per texture repeat
    [SerializeField] private int treeDebrisCount = 8;  // wood chunks per felled tree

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

    [Header("Dissolve")]
    [SerializeField] private AnimationCurve dissolveCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
    [SerializeField] private Color leafDissolveColor = new Color(0.3f, 0.6f, 0.2f);

    [Header("Fire")]
    [SerializeField] private GameObject[] firePrefabs;
    [SerializeField] private Vector2Int fireCount = new Vector2Int(2, 5); // scaled by chargeKg^(1/3)
    [SerializeField] private float fireSpreadRadius = 3f;  // for a 1 kg charge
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

    public void TriggerByLaser(Vector3 hitPoint, Vector3 hitNormal, DigAMountain.Weapons.LaserFireMode sourceMode)
    {
        Detonate();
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
            SpawnRubble(point, normal, ground);

        PlaySoundAndShake(origin);

        yield return Flash(origin);
        yield return new WaitForSeconds(0.2f); // fires catch a moment after the blast
        SpawnFire(point, normal);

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

            // The collider may sit on a child object (e.g. the terrain's
            // physics colliders) while the renderer is on a parent
            Renderer surface = hit.collider.GetComponentInParent<Renderer>();
            material = surface != null ? surface.sharedMaterial : null;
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

            if (FallenTreeStabilizer.IsFallenTreeBody(body))
            {
                // Push fallen trees softly without spinning them like a ball
                body.AddForce(direction * (speed * 0.35f), ForceMode.VelocityChange);
            }
            else
            {
                body.AddForce(direction * speed, ForceMode.VelocityChange);
                body.AddTorque(Random.insideUnitSphere * speed, ForceMode.VelocityChange);
            }
        }
    }

    private void FellTrees(Vector3 origin)
    {
        float radius = TreeFellRadius;
        var done = new HashSet<Transform>();

        foreach (Collider hit in Physics.OverlapSphere(origin, radius, treeLayer, QueryTriggerInteraction.Ignore))
        {
            TreeSawFelling tree = hit.GetComponentInParent<TreeSawFelling>();
            LODGroup group = hit.GetComponentInParent<LODGroup>();
            Transform target;

            if (tree != null && tree.isActiveAndEnabled && !tree.IsFelled)
                target = tree.transform;
            else if (tree == null && group != null &&
                     (hit.attachedRigidbody == null || hit.attachedRigidbody.isKinematic))
                target = group.transform; // root, so the WHOLE tree falls and fades
            else
                continue;

            if (!done.Add(target))
                continue;

            // Already falling and fading out from a previous blast
            if (target.GetComponent<FelledTreeDespawn>() != null)
                continue;

            Vector3 away = Vector3.ProjectOnPlane(target.position - origin, Vector3.up).normalized;
            float closeness = 1f - Mathf.Clamp01(Vector3.Distance(origin, hit.ClosestPointOnBounds(origin)) / radius);

            // Wood and leaf chunks torn off by the blast, using the tree's
            // own materials so debris matches bark and foliage
            SpawnTreeDebris(target, origin, hit.bounds.center);

            if (!target.TryGetComponent(out Rigidbody body))
            {
                body = target.gameObject.AddComponent<Rigidbody>();
                body.mass = tree != null ? 100f : 50f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            }
            body.isKinematic = false;

            // Tip cleanly away from the blast with single-axis fall control + no ball-rolling + player pass-through!
            float push = treePushSpeed * (0.25f + closeness);
            if (away.sqrMagnitude < 0.001f)
                away = Vector3.ProjectOnPlane(target.forward, Vector3.up).normalized;
            body.useGravity = true;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.AddForce(away * (push * 0.60f) + Vector3.down * 0.5f, ForceMode.VelocityChange);
            FallenTreeStabilizer.Attach(target.gameObject, away, Mathf.Clamp(2.65f + closeness * 0.95f, 2.65f, 3.8f), hinged: false);

            // Like the saw: the tree crashes down, then fades out and is
            // destroyed — no trunk or stump left behind
            FelledTreeDespawn despawn = target.GetComponent<FelledTreeDespawn>();
            if (despawn == null)
                despawn = target.gameObject.AddComponent<FelledTreeDespawn>();
            despawn.Begin(dissolveCurve, leafDissolveColor);
        }
    }

    private void SpawnRubble(Vector3 point, Vector3 normal, Material ground)
    {
        Material fallbackMaterial = rubbleMaterial != null ? rubbleMaterial : ground;
        int count = Mathf.Max(8, Mathf.RoundToInt(rubbleCount * ChargeRoot));

        // Axes lying flat on the surface, for scattering debris around the crater
        Vector3 right = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
        Vector3 forward = Vector3.Cross(right, normal);

        // First pass: choose where each piece lands and what it broke from,
        // BEFORE any debris exists to interfere with the surface raycasts
        var spawns = new List<(Vector3 position, Vector3 normal, Material material)>(count);

        for (int i = 0; i < count; i++)
        {
            float angle = Random.Range(0f, Mathf.PI * 2f);
            float radius = CraterRadius * Mathf.Sqrt(Random.value) * 1.15f;
            Vector3 spawn = point
                + (right * Mathf.Cos(angle) + forward * Mathf.Sin(angle)) * radius
                + normal * Random.Range(0.1f, CraterRadius * 0.5f);

            Vector3 chunkNormal = normal;
            Material chunkMaterial = fallbackMaterial;

            // Cast back onto whatever surface is actually there: crater floor,
            // crater wall, or a nearby object. Each piece then carries the
            // material of the spot it came from, not the charge's surface.
            if (Physics.Raycast(spawn + normal * 0.5f, -normal, out RaycastHit hit,
                    CraterRadius * 2f + 2f, ~0, QueryTriggerInteraction.Ignore)
                && hit.collider.GetComponentInParent<C4Detonator>() == null)
            {
                spawn = hit.point + hit.normal * 0.12f;
                chunkNormal = hit.normal;

                Renderer source = hit.collider.GetComponentInParent<Renderer>();
                if (source != null)
                    chunkMaterial = source.sharedMaterial;
            }

            spawns.Add((spawn, chunkNormal, chunkMaterial));
        }

        for (int i = 0; i < spawns.Count; i++)
        {
            (Vector3 position, Vector3 chunkNormal, Material chunkMaterial) = spawns[i];

            // Thrown out in a wide cone from the surface it landed on
            Vector3 direction = (chunkNormal + Random.insideUnitSphere * 0.9f).normalized;

            float size = Mathf.Lerp(0.08f, 0.35f, Random.value * Random.value);
            SpawnDebrisChunk(position, direction, chunkMaterial, size, wood: false);
        }
    }

    // Wood/leaf chunks torn off a blasted tree, using the tree's own materials
    private void SpawnTreeDebris(Transform tree, Vector3 blastOrigin, Vector3 hitPoint)
    {
        var materials = new List<Material>();
        Bounds bounds = new Bounds(hitPoint, Vector3.zero);
        bool hasBounds = false;

        foreach (Renderer renderer in tree.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;

            foreach (Material material in renderer.sharedMaterials)
            {
                if (material != null && !materials.Contains(material))
                    materials.Add(material);
            }

            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (materials.Count == 0)
            return;

        int count = Mathf.Max(2, treeDebrisCount);
        for (int i = 0; i < count; i++)
        {
            // Spawn through the lower half of the trunk/branches
            Vector3 position = new Vector3(
                bounds.center.x + Random.Range(-0.6f, 0.6f) * bounds.extents.x,
                Mathf.Lerp(bounds.min.y, bounds.max.y, Random.Range(0.05f, 0.45f)),
                bounds.center.z + Random.Range(-0.6f, 0.6f) * bounds.extents.z
            );

            Vector3 flat = position - blastOrigin;
            flat.y = 0f;
            Vector3 direction = (flat.sqrMagnitude > 0.001f
                ? flat.normalized
                : Vector3.ProjectOnPlane(tree.forward, Vector3.up).normalized) + Vector3.up * Random.Range(0.4f, 1f);

            float size = Mathf.Lerp(0.05f, 0.25f, Random.value * Random.value);
            SpawnDebrisChunk(position, direction.normalized,
                materials[Random.Range(0, materials.Count)], size, wood: true);
        }
    }

    // Spawns one debris chunk: a rubble prefab when assigned, otherwise a
    // unique procedurally generated mesh with its own material
    private void SpawnDebrisChunk(Vector3 position, Vector3 direction, Material material, float size, bool wood)
    {
        GameObject prefab = rubblePrefabs != null && rubblePrefabs.Length > 0
            ? rubblePrefabs[Random.Range(0, rubblePrefabs.Length)]
            : null;

        GameObject chunk;
        Mesh debrisMesh = null;

        if (prefab != null)
        {
            chunk = Instantiate(prefab, position, Random.rotation);
            chunk.transform.localScale *= Random.Range(0.5f, 1.5f);
            if (chunk.GetComponentsInChildren<Collider>().Length == 0)
                chunk.AddComponent<BoxCollider>();
        }
        else
        {
            chunk = new GameObject("C4 Debris");
            chunk.transform.SetPositionAndRotation(position, Random.rotation);
            chunk.transform.localScale = new Vector3(
                size,
                size * Random.Range(0.5f, 1f),
                size * Random.Range(0.7f, 1.3f));

            debrisMesh = CreateChunkMesh(chunk.transform, wood);

            MeshFilter filter = chunk.AddComponent<MeshFilter>();
            filter.sharedMesh = debrisMesh;
            chunk.AddComponent<MeshRenderer>();

            Material debrisMaterial = material != null
                ? material
                : GetComponentInChildren<Renderer>()?.sharedMaterial;

            if (debrisMaterial != null)
                chunk.GetComponent<MeshRenderer>().sharedMaterial = debrisMaterial;

            MeshCollider collider = chunk.AddComponent<MeshCollider>();
            collider.convex = true; // rocks are thrown, so they need a hull
        }

        if (!chunk.TryGetComponent(out Rigidbody body))
            body = chunk.AddComponent<Rigidbody>();

        body.mass = 0.5f; // light, so rubble doesn't shove the player around
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.AddForce(direction * (rubbleSpeed * Random.Range(0.4f, 1.2f)), ForceMode.VelocityChange);
        body.AddTorque(Random.insideUnitSphere * 10f, ForceMode.VelocityChange);

        float lifetime = Random.Range(6f, 10f);

        // DebrisDissolve owns the whole life: it starts dissolving instantly
        // and crumbles away over the chunk's lifetime
        DebrisDissolve dissolve = chunk.AddComponent<DebrisDissolve>();
        dissolve.Initialize(lifetime, dissolveCurve, leafDissolveColor);

        // Runtime-generated meshes aren't freed with their GameObject
        if (debrisMesh != null)
            Destroy(debrisMesh, lifetime);
    }

    // Builds a unique debris chunk. The archetype is picked semi-randomly —
    // biased by what broke (wood throws splinters and bark slabs, stone throws
    // rocks, slabs, shards and blobs) — and every parameter is randomized
    // continuously, so no two chunks share a silhouette. UVs are baked from
    // the chunk's WORLD position, so the surface texture continues across
    // debris: a two-tone ground throws chunks showing both tones.
    private Mesh CreateChunkMesh(Transform chunkTransform, bool wood)
    {
        float roll = Random.value;
        int shape = wood
            ? (roll < 0.45f ? 2 : roll < 0.75f ? 1 : roll < 0.9f ? 0 : 3)
            : (roll < 0.35f ? 0 : roll < 0.6f ? 1 : roll < 0.85f ? 2 : 3);
        int seed = Random.Range(0, int.MaxValue);

        // Per-chunk fracture dent shared by every archetype
        bool hasDent = Random.value < 0.5f;
        Vector3 dentCenter = Random.onUnitSphere * 0.5f;
        float dentRadius = Random.Range(0.35f, 0.6f);
        float dentPull = Random.Range(0.15f, 0.35f);

        Vector3 noiseOffset = new Vector3(seed * 0.013f, seed * 0.017f, seed * 0.019f);

        float NoiseAt(Vector3 p)
        {
            // Domain-warped two-octave value noise in [0,1]: the warp bends the
            // field so lumps swirl organically instead of lining up on a grid
            float wx = ValueNoise(p * 0.9f + noiseOffset * 3.1f, seed + 3) - 0.5f;
            float wy = ValueNoise(p * 0.9f + noiseOffset * 3.1f + new Vector3(31f, 57f, 11f), seed + 5) - 0.5f;
            float wz = ValueNoise(p * 0.9f + noiseOffset * 3.1f + new Vector3(77f, 13f, 43f), seed + 9) - 0.5f;
            Vector3 warped = p + new Vector3(wx, wy, wz) * 0.9f;
            return ValueNoise(warped * 1.6f + noiseOffset, seed) * 0.7f
                 + ValueNoise(warped * 4.6f + noiseOffset * 2.3f, seed + 7) * 0.3f;
        }

        Vector3 Dent(Vector3 p)
        {
            if (!hasDent)
                return p;
            float d = (p - dentCenter).magnitude;
            if (d >= dentRadius)
                return p;
            return Vector3.Lerp(p, dentCenter, dentPull * (1f - d / dentRadius));
        }

        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        var projNormals = new List<Vector3>();

        switch (shape)
        {
            case 0: // jagged rock — nearly random proportions
                BuildBoxChunk(vertices, triangles, projNormals, Dent, NoiseAt,
                    Random.Range(3, 5), Random.Range(0.28f, 0.42f), Random.Range(0.03f, 0.07f),
                    Random.Range(0.7f, 1f), Random.Range(1f, 1.6f), Random.Range(0f, 3f));
                break;
            case 1: // flat shattered slab — squashed on a random axis
                BuildBoxChunk(vertices, triangles, projNormals, Dent, NoiseAt,
                    Random.Range(2, 4), Random.Range(0.35f, 0.5f), Random.Range(0.04f, 0.08f),
                    Random.Range(0.4f, 0.65f), Random.Range(1f, 1.8f), Random.Range(0f, 2f));
                break;
            case 2: // stretched, twisted splinter — long on a random axis
                BuildBoxChunk(vertices, triangles, projNormals, Dent, NoiseAt,
                    Random.Range(2, 4), Random.Range(0.18f, 0.3f), Random.Range(0.02f, 0.05f),
                    Random.Range(0.7f, 1.1f), Random.Range(2f, 3.4f), Random.Range(4f, 8f));
                break;
            default: // round lumpy blob
                BuildBlobChunk(vertices, triangles, projNormals, Dent, NoiseAt,
                    Random.Range(0.3f, 0.5f), Random.Range(0.01f, 0.04f));
                break;
        }

        // Box-project UVs from WORLD space: each vertex samples the texture at
        // the position it actually occupies, so a chunk keeps the colors of
        // the surface it broke from and texture regions continue across pieces
        var uvs = new List<Vector2>(vertices.Count);
        for (int i = 0; i < vertices.Count; i++)
        {
            Vector3 world = chunkTransform.TransformPoint(vertices[i]);
            Vector3 wNormal = chunkTransform.TransformDirection(projNormals[i]).normalized;
            Vector3 an = new Vector3(Mathf.Abs(wNormal.x), Mathf.Abs(wNormal.y), Mathf.Abs(wNormal.z));
            Vector2 uv = an.x >= an.y && an.x >= an.z ? new Vector2(world.z, world.y)
                    : an.y >= an.z ? new Vector2(world.x, world.z)
                    : new Vector2(world.x, world.y);
            uvs.Add(uv * debrisUVTiling);
        }

        var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // Subdivided cube surface, deformed per archetype. flatten squashes one
    // random axis (slabs), stretch elongates another (splinters) and twist
    // rotates around the stretched axis — all axes chosen per chunk, so the
    // same archetype still yields a different silhouette every time
    private static void BuildBoxChunk(
        List<Vector3> vertices, List<int> triangles, List<Vector3> projNormals,
        System.Func<Vector3, Vector3> dent, System.Func<Vector3, float> noise,
        int quadsPerEdge, float noiseAmp, float shrink,
        float flatten, float stretch, float twist)
    {
        int gridSize = quadsPerEdge + 1;

        int flattenAxis = Random.Range(0, 3);
        int stretchAxis = Random.Range(0, 3);
        while (stretchAxis == flattenAxis)
            stretchAxis = Random.Range(0, 3);
        int u1 = (stretchAxis + 1) % 3;
        int u2 = (stretchAxis + 2) % 3;

        Vector3[] faceAxes =
        {
            Vector3.back,    Vector3.forward,
            Vector3.down,    Vector3.up,
            Vector3.left,    Vector3.right
        };

        foreach (Vector3 faceNormal in faceAxes)
        {
            Vector3 uAxis = Vector3.Cross(faceNormal, Mathf.Abs(faceNormal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
            Vector3 vAxis = Vector3.Cross(faceNormal, uAxis);

            int[,] grid = new int[gridSize, gridSize];

            for (int y = 0; y < gridSize; y++)
            for (int x = 0; x < gridSize; x++)
            {
                float fu = x / (float)quadsPerEdge - 0.5f;
                float fv = y / (float)quadsPerEdge - 0.5f;
                Vector3 p = faceNormal * 0.5f + uAxis * fu + vAxis * fv;

                Vector3 q = p;
                q[flattenAxis] *= flatten;
                q[stretchAxis] *= stretch;

                if (twist != 0f)
                {
                    float ang = q[stretchAxis] * twist;
                    float c = Mathf.Cos(ang), s = Mathf.Sin(ang);
                    float c1 = q[u1], c2 = q[u2];
                    q[u1] = c1 * c - c2 * s;
                    q[u2] = c1 * s + c2 * c;
                }

                float n = noise(q);

                // Displace along the RADIAL direction, not the face normal:
                // the offset is then a pure function of position, so the two
                // faces sharing an edge compute the identical displaced point
                // and the surface stays watertight instead of cracking open
                Vector3 radial = q.normalized;
                q += radial * ((n - 0.5f) * noiseAmp - shrink);
                q = dent(q);

                grid[x, y] = vertices.Count;
                vertices.Add(q);
                projNormals.Add(radial);
            }

            for (int y = 0; y < quadsPerEdge; y++)
            for (int x = 0; x < quadsPerEdge; x++)
            {
                int a = grid[x, y];
                int b = grid[x + 1, y];
                int c = grid[x + 1, y + 1];
                int d = grid[x, y + 1];

                TryAddTriangle(vertices, triangles, a, b, c, faceNormal);
                TryAddTriangle(vertices, triangles, a, c, d, faceNormal);
            }
        }
    }

    // Latitude/longitude sphere with a lumpy radius — the "circlies" debris
    private static void BuildBlobChunk(
        List<Vector3> vertices, List<int> triangles, List<Vector3> projNormals,
        System.Func<Vector3, Vector3> dent, System.Func<Vector3, float> noise,
        float noiseAmp, float shrink)
    {
        const int latSeg = 7, lonSeg = 10;
        int[,] grid = new int[latSeg + 1, lonSeg + 1];

        for (int iy = 0; iy <= latSeg; iy++)
        {
            float theta = iy * Mathf.PI / latSeg;
            for (int ix = 0; ix <= lonSeg; ix++)
            {
                float phi = ix * Mathf.PI * 2f / lonSeg;
                Vector3 dir = new Vector3(
                    Mathf.Sin(theta) * Mathf.Cos(phi),
                    Mathf.Cos(theta),
                    Mathf.Sin(theta) * Mathf.Sin(phi));

                float n = noise(dir * 0.5f);
                Vector3 q = dir * (0.5f + (n - 0.5f) * noiseAmp - shrink);
                q = dent(q);

                grid[iy, ix] = vertices.Count;
                vertices.Add(q);
                projNormals.Add(dir);
            }
        }

        for (int iy = 0; iy < latSeg; iy++)
        for (int ix = 0; ix < lonSeg; ix++)
        {
            int a = grid[iy, ix];
            int b = grid[iy, ix + 1];
            int c = grid[iy + 1, ix + 1];
            int d = grid[iy + 1, ix];

            // Sphere is centred on the origin, so the triangle centroid
            // points outward — safe winding reference for a convex-ish blob
            TryAddTriangle(vertices, triangles, a, b, c,
                vertices[a] + vertices[b] + vertices[c]);
            TryAddTriangle(vertices, triangles, a, c, d,
                vertices[a] + vertices[c] + vertices[d]);
        }
    }

    // Adds a triangle wound so its face points along "outward", skipping
    // degenerate triangles (sphere poles, collapsed dents). Using the face
    // normal / radial direction instead of the centroid keeps every quad
    // facing out, so chunks never render see-through "open" faces
    private static void TryAddTriangle(List<Vector3> vertices, List<int> triangles,
        int a, int b, int c, Vector3 outward)
    {
        Vector3 geo = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
        if (geo.sqrMagnitude < 0.000000000001f)
            return;

        if (Vector3.Dot(geo, outward) < 0f)
        {
            int t = b; b = c; c = t;
        }

        triangles.Add(a); triangles.Add(b); triangles.Add(c);
    }

    // Trilinear value noise in [0,1], hashed so every seed gives a new shape
    private static float ValueNoise(Vector3 p, int seed)
    {
        Vector3 cell = new Vector3(
            Mathf.Floor(p.x), Mathf.Floor(p.y), Mathf.Floor(p.z));
        Vector3 f = p - cell;
        // smoothstep, component-wise: f * f * (3 - 2f)
        f = Vector3.Scale(Vector3.Scale(f, f), new Vector3(3f, 3f, 3f) - f * 2f);

        float c000 = Hash(cell, seed);
        float c100 = Hash(cell + Vector3.right, seed);
        float c010 = Hash(cell + Vector3.up, seed);
        float c110 = Hash(cell + Vector3.right + Vector3.up, seed);
        float c001 = Hash(cell + Vector3.forward, seed);
        float c101 = Hash(cell + Vector3.right + Vector3.forward, seed);
        float c011 = Hash(cell + Vector3.up + Vector3.forward, seed);
        float c111 = Hash(cell + Vector3.right + Vector3.up + Vector3.forward, seed);

        return Mathf.Lerp(
            Mathf.Lerp(Mathf.Lerp(c000, c100, f.x), Mathf.Lerp(c010, c110, f.x), f.y),
            Mathf.Lerp(Mathf.Lerp(c001, c101, f.x), Mathf.Lerp(c011, c111, f.x), f.y),
            f.z);
    }

    private static float Hash(Vector3 cell, int seed)
    {
        unchecked
        {
            int h = seed;
            h = h * 374761393 + (int)cell.x * 73856093;
            h = h * 374761393 + (int)cell.y * 19349663;
            h = h * 374761393 + (int)cell.z * 83492791;
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0x7fffffff) / (float)int.MaxValue;
        }
    }

    private void SpawnEffects(Vector3 point, Vector3 normal)
    {
        float scale = explosionScale * Mathf.Pow(chargeKg / 5f, 1f / 3f);
        Quaternion tilt = Quaternion.FromToRotation(Vector3.up, normal);

        SpawnParticles(mainExplosionPrefab, point, tilt, scale, explosionLifetime);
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

    // Places fire on real ground: probes several random spots over the blast
    // area, keeps the first that lands on a static surface (terrain counts,
    // flying debris does not), stands the fire upright on that surface's
    // normal, and always falls back to the charge's own surface so a blast
    // never leaves without fire
    private void SpawnFire(Vector3 point, Vector3 normal)
    {
        if (firePrefabs == null || firePrefabs.Length == 0)
            return;

        float scale = explosionScale * Mathf.Pow(chargeKg / 5f, 1f / 3f);
        float spread = fireSpreadRadius * ChargeRoot;
        int count = Mathf.RoundToInt(Random.Range(fireCount.x, fireCount.y + 1) * ChargeRoot);

        // Axes lying flat on the blast surface, so fires spread across walls too
        Vector3 right = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward).normalized;
        Vector3 forward = Vector3.Cross(right, normal);

        for (int i = 0; i < count; i++)
        {
            GameObject prefab = firePrefabs[Random.Range(0, firePrefabs.Length)];
            if (prefab == null)
                continue;

            Vector3 position = point + normal * 0.1f;
            Vector3 surfaceNormal = normal;
            bool placed = false;

            // A few tries per fire: random spot on the surface plane, then a
            // probe that finds whatever is really there
            for (int attempt = 0; attempt < 4 && !placed; attempt++)
            {
                float angle = Random.Range(0f, Mathf.PI * 2f);
                float radius = spread * Mathf.Sqrt(Random.value);
                Vector3 candidate = point
                    + (right * Mathf.Cos(angle) + forward * Mathf.Sin(angle)) * radius;

                if (!TryFindFireSurface(candidate, normal, out RaycastHit hit))
                    continue;

                position = hit.point + hit.normal * 0.08f;
                surfaceNormal = hit.normal;
                placed = true;
            }

            // Stand the fire upright on the surface it landed on
            Quaternion tilt = Quaternion.FromToRotation(Vector3.up, surfaceNormal);
            GameObject fire = SpawnParticles(prefab, position, tilt, scale, 0f);

            if (fire == null)
                continue;

            FireCooling cooling = fire.GetComponentInChildren<FireCooling>();
            if (cooling == null)
                cooling = fire.AddComponent<FireCooling>();

            cooling.Initialize(fireMinLifetime, fireMaxLifetime, fireCoolDownRate);
        }
    }

    // Finds solid ground under a candidate point: first tries the ground
    // below, then the blast surface itself. Terrain collider boxes report a
    // rigidbody, so MineableTerrain hits are explicitly allowed; only truly
    // dynamic bodies (debris, falling trees) are rejected
    private bool TryFindFireSurface(Vector3 candidate, Vector3 blastNormal, out RaycastHit hit)
    {
        float probeHeight = Mathf.Max(CraterRadius, fireSpreadRadius * ChargeRoot) + 6f;

        // Ground below the candidate point
        if (Physics.Raycast(candidate + Vector3.up * probeHeight, Vector3.down,
                out hit, probeHeight * 1.5f, groundLayer, QueryTriggerInteraction.Ignore) &&
            IsStaticEnough(hit.collider))
            return true;

        // The blast surface itself (covers wall-mounted charges)
        if (Physics.Raycast(candidate + blastNormal * 1.5f, -blastNormal,
                out hit, probeHeight, groundLayer, QueryTriggerInteraction.Ignore) &&
            IsStaticEnough(hit.collider))
            return true;

        hit = default;
        return false;
    }

    private static bool IsStaticEnough(Collider collider)
    {
        Rigidbody body = collider.attachedRigidbody;
        if (body == null || body.isKinematic)
            return true;

        // The mineable terrain simulates as one body but is still "ground"
        return collider.GetComponentInParent<MineableTerrain>() != null;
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