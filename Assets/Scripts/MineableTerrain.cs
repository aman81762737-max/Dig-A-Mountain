
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections;

[RequireComponent(typeof(MeshRenderer))]
public class MineableTerrain : MonoBehaviour
{
    [Header("Terrain")]
    [Min(1)] public int chunksPerAxis = 2;
    [Range(8, 32)]
    public int resolutionPerChunk = 16;
    [Min(0.1f)] public float terrainSize = 1f;

    [Header("Mining")]
    [Tooltip("Default mining radius. Larger values process more terrain cells per hit.")]
    [Min(0.01f)] public float digRadius = 0.18f;

    private float[,,] density;
    private int totalCells;
    private float cellSize;
    private int supportPlaneY;
    private int initialSolidVoxelCount;
    private int remainingSolidVoxelCount;
    private Rigidbody terrainBody;
    private readonly List<GameObject> terrainColliderObjects =
        new List<GameObject>();
    private int[,,] colliderLabelsScratch;
    private bool[,,] colliderOccupiedScratch;
    private bool[,,] colliderMergedScratch;
    private int[,,] connectivityLabelsScratch;
    private readonly List<FragmentColliderBox> terrainColliderBoxesScratch =
        new List<FragmentColliderBox>();
    private readonly Queue<Vector3Int> connectivityQueueScratch =
        new Queue<Vector3Int>();
    private readonly List<SolidComponent> connectivityComponentsScratch =
        new List<SolidComponent>();

    private TerrainChunk[,,] chunks;
    private MeshRenderer sourceRenderer;

    private static readonly int[,] CubeEdges =
    {
        {0,1}, {1,2}, {2,3}, {3,0},
        {4,5}, {5,6}, {6,7}, {7,4},
        {0,4}, {1,5}, {2,6}, {3,7}
    };

    // Each face lists its four edges in perimeter order,
    // followed by its four corresponding corner indices.
    private static readonly int[,] FaceEdges =
    {
        {0,1,2,3},       // z-
        {4,5,6,7},       // z+
        {0,9,4,8},       // y-
        {2,10,6,11},     // y+
        {3,11,7,8},       // x-
        {1,10,5,9}        // x+
    };

    private static readonly int[,] FaceCorners =
    {
        {0,1,2,3},
        {4,5,6,7},
        {0,1,5,4},
        {3,2,6,7},
        {0,3,7,4},
        {1,2,6,5}
    };

    private static readonly int[] CubeCornerX =
        { 0, 1, 1, 0, 0, 1, 1, 0 };

    private static readonly int[] CubeCornerY =
        { 0, 0, 1, 1, 0, 0, 1, 1 };

    private static readonly int[] CubeCornerZ =
        { 0, 0, 0, 0, 1, 1, 1, 1 };

    private readonly Vector3[] cubePositionScratch = new Vector3[8];
    private readonly float[] cubeDensityScratch = new float[8];
    private readonly Vector3[] edgePositionScratch = new Vector3[12];
    private readonly bool[] edgeActiveScratch = new bool[12];
    private readonly int[,] edgeConnectionsScratch = new int[12, 2];
    private readonly int[] edgeConnectionCountScratch = new int[12];
    private readonly bool[] visitedEdgeScratch = new bool[12];
    private readonly List<int> polygonLoopScratch = new List<int>(12);

    [Header("Performance")]
    [Min(32)] public int cellsPerFrame = 4096;
    private readonly Queue<Vector3Int> rebuildQueue =
        new Queue<Vector3Int>();

    private readonly HashSet<Vector3Int> queuedChunks =
        new HashSet<Vector3Int>();

    private int[,,] chunkVersions;
    private Coroutine rebuildRoutine;
    private bool isRebuildingChunk;

    [Header("Falling Detached Pieces")]
    public bool enableFallingFragments = true;

    [Min(1)]
    public int minimumFragmentVoxelCount = 2;

    [Min(0f)]
    public float connectivityCheckDelay = 0f;

    [Range(1, 32)]
    public int maxFragmentsPerCheck = 32;

    [Tooltip("Only debris smaller than the persistent size threshold is cleaned up.")]
    [Min(1f)]
    public float fragmentLifetime = 2f;

    [Tooltip("Detached pieces this large persist. The dominant detached mass also persists if it outweighs the grounded base.")]
    [Range(0.01f, 1f)]
    public float persistentFragmentSizeRatio = 0.1f;

    [Min(0.1f)]
    public float fragmentMaterialDensity = 1800f;

    [Header("Depletion")]
    [Tooltip("Destroy this terrain once this fraction of its original solid voxels remains.")]
    [Range(0.01f, 0.25f)]
    public float destroyWhenRemainingRatio = 0.05f;

    [Min(0f)]
    public float fragmentKick = 0.5f;

    private Coroutine connectivityRoutine;
    private bool connectivityCheckPending;

    [Header("Shape Source")]
    public Mesh shapeMesh;
    [Range(1.05f, 1.5f)]
    public float shapeBoundsPadding = 1.2f;

    [Header("Shape Cache")]
    public bool useGeneratedCache = true;
    public bool regenerateCache;

    private Vector3 shapeCenter;
    private Vector3[] shapeVertices;
    private int[] shapeTriangles;

    private TriangleData[] bvhTriangles;
    private BVHNode bvhRoot;

    private const int CacheVersion = 1;

    private static readonly Vector3 InsideRayDirection =
        new Vector3(1f, 0.371f, 0.529f).normalized;

    private void Start()
    {
        sourceRenderer = GetComponent<MeshRenderer>();
        StartCoroutine(InitializeTerrain());
    }

    private IEnumerator InitializeTerrain()
    {
        MeshFilter meshFilter = GetComponent<MeshFilter>();

        Mesh mesh = shapeMesh != null
            ? shapeMesh
            : meshFilter != null ? meshFilter.sharedMesh : null;

        if (mesh == null)
        {
            Debug.LogError(
                "MineableTerrain requires a MeshFilter or an assigned Shape Mesh.",
                this);

            enabled = false;
            yield break;
        }

        shapeVertices = mesh.vertices;
        shapeTriangles = mesh.triangles;
        shapeCenter = mesh.bounds.center;

        if (shapeVertices.Length == 0 || shapeTriangles.Length < 3)
        {
            Debug.LogError("The source mesh has no usable triangles.", this);
            enabled = false;
            yield break;
        }

        float largestDimension = Mathf.Max(
            mesh.bounds.size.x,
            mesh.bounds.size.y,
            mesh.bounds.size.z
        );

        terrainSize = Mathf.Max(
            terrainSize,
            largestDimension * shapeBoundsPadding
        );

        totalCells = chunksPerAxis * resolutionPerChunk;
        cellSize = terrainSize / totalCells;
        InitializePhysicsScratchBuffers();

        BuildBVH();

        bool loadedFromCache = false;

        if (useGeneratedCache && !regenerateCache)
            loadedFromCache = LoadDensityCache(mesh);

        if (!loadedFromCache)
        {
            Debug.Log("Generating mineable shape...", this);

            density = new float[
                totalCells + 1,
                totalCells + 1,
                totalCells + 1
            ];

            int processed = 0;

            for (int x = 0; x <= totalCells; x++)
            for (int y = 0; y <= totalCells; y++)
            for (int z = 0; z <= totalCells; z++)
            {
                density[x, y, z] =
                    CalculateSignedDistance(GridPosition(x, y, z));

                processed++;

                if (processed >= cellsPerFrame)
                {
                    processed = 0;
                    yield return null;
                }
            }

            if (useGeneratedCache)
                SaveDensityCache(mesh);
        }

        CountInitialSolidVoxels();
        regenerateCache = false;

        foreach (Collider originalCollider in GetComponents<Collider>())
            originalCollider.enabled = false;

        CreateChunks();
        RebuildTerrainPhysicsColliders();

        chunkVersions = new int[
            chunksPerAxis,
            chunksPerAxis,
            chunksPerAxis
        ];

        for (int x = 0; x < chunksPerAxis; x++)
        for (int y = 0; y < chunksPerAxis; y++)
        for (int z = 0; z < chunksPerAxis; z++)
            QueueChunk(x, y, z);

        rebuildRoutine = StartCoroutine(ProcessRebuildQueue());

        while (rebuildQueue.Count > 0 ||
               queuedChunks.Count > 0 ||
               isRebuildingChunk)
        {
            yield return null;
        }

        sourceRenderer.enabled = false;

        Debug.Log(
            $"Mineable shape ready | Resolution: {totalCells}³ | Cache: {loadedFromCache}",
            this);
    }

    private string GetCachePath(Mesh mesh)
    {
        unchecked
        {
            ulong hash = 1469598103934665603UL;

            void Add(int value)
            {
                hash ^= (uint)value;
                hash *= 1099511628211UL;
            }

            Add(mesh.vertexCount);
            Add(mesh.triangles.Length);
            Add(totalCells);
            Add(chunksPerAxis);
            Add(resolutionPerChunk);
            Add(shapeBoundsPadding.GetHashCode());
            Add(terrainSize.GetHashCode());

            foreach (Vector3 v in mesh.vertices)
            {
                Add(v.x.GetHashCode());
                Add(v.y.GetHashCode());
                Add(v.z.GetHashCode());
            }

            foreach (int triangle in mesh.triangles)
                Add(triangle);

            return System.IO.Path.Combine(
                Application.persistentDataPath,
                $"MineableTerrain_{hash:X16}.bin"
            );
        }
    }

    private bool LoadDensityCache(Mesh mesh)
    {
        string path = GetCachePath(mesh);

        if (!System.IO.File.Exists(path))
            return false;

        try
        {
            using (var stream = System.IO.File.OpenRead(path))
            using (var reader = new System.IO.BinaryReader(stream))
            {
                if (reader.ReadInt32() != CacheVersion)
                    return false;

                if (reader.ReadInt32() != totalCells)
                    return false;

                int count = reader.ReadInt32();

                int expected = (totalCells + 1) *
                               (totalCells + 1) *
                               (totalCells + 1);

                if (count != expected)
                    return false;

                density = new float[
                    totalCells + 1,
                    totalCells + 1,
                    totalCells + 1
                ];

                for (int x = 0; x <= totalCells; x++)
                for (int y = 0; y <= totalCells; y++)
                for (int z = 0; z <= totalCells; z++)
                    density[x, y, z] = reader.ReadSingle();

                return true;
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning(
                $"Could not load terrain cache: {e.Message}",
                this);

            return false;
        }
    }

    private void SaveDensityCache(Mesh mesh)
    {
        string path = GetCachePath(mesh);
        string temporaryPath = path + ".tmp";

        try
        {
            using (var stream = System.IO.File.Create(temporaryPath))
            using (var writer = new System.IO.BinaryWriter(stream))
            {
                writer.Write(CacheVersion);
                writer.Write(totalCells);

                writer.Write(
                    (totalCells + 1) *
                    (totalCells + 1) *
                    (totalCells + 1)
                );

                for (int x = 0; x <= totalCells; x++)
                for (int y = 0; y <= totalCells; y++)
                for (int z = 0; z <= totalCells; z++)
                    writer.Write(density[x, y, z]);
            }

            if (System.IO.File.Exists(path))
                System.IO.File.Delete(path);

            System.IO.File.Move(temporaryPath, path);
            Debug.Log("Mineable shape cache saved.", this);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning(
                $"Could not save terrain cache: {e.Message}",
                this);

            if (System.IO.File.Exists(temporaryPath))
                System.IO.File.Delete(temporaryPath);
        }
    }
    private void InitializePhysicsScratchBuffers()
    {
        colliderLabelsScratch = new int[
            totalCells + 1,
            totalCells + 1,
            totalCells + 1
        ];

        colliderOccupiedScratch = new bool[
            totalCells,
            totalCells,
            totalCells
        ];

        colliderMergedScratch = new bool[
            totalCells,
            totalCells,
            totalCells
        ];

        connectivityLabelsScratch = new int[
            totalCells + 1,
            totalCells + 1,
            totalCells + 1
        ];
    }

    private Vector3 GridPosition(int x, int y, int z)
    {
        float half = terrainSize * 0.5f;

        return shapeCenter + new Vector3(
            -half + x * cellSize,
            -half + y * cellSize,
            -half + z * cellSize
        );
    }

    private void CountInitialSolidVoxels()
    {
        initialSolidVoxelCount = 0;
        remainingSolidVoxelCount = 0;
        supportPlaneY = totalCells + 1;

        for (int x = 0; x <= totalCells; x++)
        for (int y = 0; y <= totalCells; y++)
        for (int z = 0; z <= totalCells; z++)
        {
            if (density[x, y, z] > 0f)
            {
                initialSolidVoxelCount++;
                remainingSolidVoxelCount++;
                supportPlaneY = Mathf.Min(supportPlaneY, y);
            }
        }
    }

    private void CreateChunks()
    {
        chunks = new TerrainChunk[
            chunksPerAxis,
            chunksPerAxis,
            chunksPerAxis
        ];

        for (int x = 0; x < chunksPerAxis; x++)
        for (int y = 0; y < chunksPerAxis; y++)
        for (int z = 0; z < chunksPerAxis; z++)
        {
            GameObject chunkObject = new GameObject(
                $"TerrainChunk_{x}_{y}_{z}"
            );

            chunkObject.transform.SetParent(transform, false);
            chunkObject.transform.localPosition = Vector3.zero;
            chunkObject.transform.localRotation = Quaternion.identity;
            chunkObject.transform.localScale = Vector3.one;

            MeshFilter filter =
                chunkObject.AddComponent<MeshFilter>();

            MeshRenderer renderer =
                chunkObject.AddComponent<MeshRenderer>();

            renderer.sharedMaterial = sourceRenderer.sharedMaterial;

            chunks[x, y, z] = new TerrainChunk
            {
                filter = filter
            };
        }
    }

    private void RebuildTerrainPhysicsColliders()
    {
        List<FragmentColliderBox> boxes =
            BuildTerrainColliderBoxes(out int solidVoxelCount);

        for (int i = 0; i < boxes.Count; i++)
        {
            GameObject colliderObject = i < terrainColliderObjects.Count
                ? terrainColliderObjects[i]
                : null;

            if (colliderObject == null)
            {
                colliderObject = new GameObject(
                    "TerrainPhysicsCollider"
                );

                colliderObject.transform.SetParent(transform, false);

                if (i < terrainColliderObjects.Count)
                    terrainColliderObjects[i] = colliderObject;
                else
                    terrainColliderObjects.Add(colliderObject);
            }

            colliderObject.layer = gameObject.layer;
            colliderObject.transform.localPosition = boxes[i].center;
            colliderObject.transform.localRotation = Quaternion.identity;
            colliderObject.transform.localScale = Vector3.one;

            BoxCollider boxCollider =
                colliderObject.GetComponent<BoxCollider>();

            if (boxCollider == null)
                boxCollider = colliderObject.AddComponent<BoxCollider>();

            boxCollider.center = Vector3.zero;
            boxCollider.size = boxes[i].size;
            boxCollider.enabled = true;
        }

        for (int i = boxes.Count; i < terrainColliderObjects.Count; i++)
        {
            GameObject colliderObject = terrainColliderObjects[i];

            if (colliderObject == null)
                continue;

            BoxCollider boxCollider =
                colliderObject.GetComponent<BoxCollider>();

            if (boxCollider != null)
                boxCollider.enabled = false;
        }

        int colliderPoolLimit = Mathf.Max(64, boxes.Count * 2);

        if (terrainColliderObjects.Count > colliderPoolLimit)
        {
            for (int i = boxes.Count; i < terrainColliderObjects.Count; i++)
            {
                if (terrainColliderObjects[i] != null)
                    Destroy(terrainColliderObjects[i]);
            }

            terrainColliderObjects.RemoveRange(
                boxes.Count,
                terrainColliderObjects.Count - boxes.Count
            );
        }

        if (terrainBody == null)
            terrainBody = GetComponent<Rigidbody>();

        if (terrainBody == null)
            terrainBody = gameObject.AddComponent<Rigidbody>();

        terrainBody.isKinematic = false;
        terrainBody.useGravity = true;
        terrainBody.detectCollisions = true;
        terrainBody.constraints = RigidbodyConstraints.None;
        terrainBody.mass = Mathf.Clamp(
            solidVoxelCount *
            cellSize *
            cellSize *
            cellSize *
            Mathf.Abs(
                transform.lossyScale.x *
                transform.lossyScale.y *
                transform.lossyScale.z
            ) *
            fragmentMaterialDensity,
            0.1f,
            100000f
        );

        terrainBody.linearDamping = 0.05f;
        terrainBody.angularDamping = 0.1f;
        terrainBody.interpolation = RigidbodyInterpolation.Interpolate;
        terrainBody.collisionDetectionMode =
            CollisionDetectionMode.ContinuousSpeculative;
        terrainBody.solverIterations = 8;
        terrainBody.solverVelocityIterations = 2;
        terrainBody.WakeUp();
    }

    private List<FragmentColliderBox> BuildTerrainColliderBoxes(
        out int solidVoxelCount)
    {
        terrainColliderBoxesScratch.Clear();

        System.Array.Clear(
            colliderLabelsScratch,
            0,
            colliderLabelsScratch.Length
        );

        SolidComponent solid = null;

        for (int x = 0; x <= totalCells; x++)
        for (int y = 0; y <= totalCells; y++)
        for (int z = 0; z <= totalCells; z++)
        {
            if (density[x, y, z] <= 0f)
                continue;

            Vector3Int point = new Vector3Int(x, y, z);

            if (solid == null)
                solid = new SolidComponent(1, point);

            colliderLabelsScratch[x, y, z] = 1;
            solid.Add(point);
        }

        solidVoxelCount = solid != null ? solid.count : 0;

        if (solid == null)
            return terrainColliderBoxesScratch;

        return BuildComponentColliderBoxes(
            solid,
            colliderLabelsScratch,
            terrainColliderBoxesScratch
        );
    }

    public void Dig(Vector3 worldPoint)
    {
        Dig(worldPoint, digRadius);
    }

    public void Dig(Vector3 worldPoint, float radius)
    {
        if (density == null)
            return;

        radius = Mathf.Max(0.01f, radius);

        Vector3 localPoint =
            transform.InverseTransformPoint(worldPoint);

        // Convert the world-space mining radius into a conservative
        // local-space bounding box, including non-uniform object scale.
        float radiusX =
            transform.InverseTransformVector(Vector3.right * radius).magnitude;

        float radiusY =
            transform.InverseTransformVector(Vector3.up * radius).magnitude;

        float radiusZ =
            transform.InverseTransformVector(Vector3.forward * radius).magnitude;

        int minX = Mathf.Clamp(
            Mathf.FloorToInt((localPoint.x - shapeCenter.x - radiusX + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int maxX = Mathf.Clamp(
            Mathf.CeilToInt((localPoint.x - shapeCenter.x + radiusX + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int minY = Mathf.Clamp(
            Mathf.FloorToInt((localPoint.y - shapeCenter.y - radiusY + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int maxY = Mathf.Clamp(
            Mathf.CeilToInt((localPoint.y - shapeCenter.y + radiusY + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int minZ = Mathf.Clamp(
            Mathf.FloorToInt((localPoint.z - shapeCenter.z - radiusZ + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int maxZ = Mathf.Clamp(
            Mathf.CeilToInt((localPoint.z - shapeCenter.z + radiusZ + terrainSize * 0.5f) / cellSize),
            0, totalCells);

        int changedMinX = totalCells;
        int changedMinY = totalCells;
        int changedMinZ = totalCells;

        int changedMaxX = 0;
        int changedMaxY = 0;
        int changedMaxZ = 0;

        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        {
            Vector3 sampleLocal = GridPosition(x, y, z);
            Vector3 sampleWorld = transform.TransformPoint(sampleLocal);

            float distance = Vector3.Distance(sampleWorld, worldPoint);

            if (distance >= radius)
                continue;

            float newDensity = distance - radius;

            if (newDensity >= density[x, y, z])
                continue;

            if (density[x, y, z] > 0f && newDensity <= 0f)
                remainingSolidVoxelCount--;

            density[x, y, z] = newDensity;
            changed = true;

            changedMinX = Mathf.Min(changedMinX, x);
            changedMinY = Mathf.Min(changedMinY, y);
            changedMinZ = Mathf.Min(changedMinZ, z);

            changedMaxX = Mathf.Max(changedMaxX, x);
            changedMaxY = Mathf.Max(changedMaxY, y);
            changedMaxZ = Mathf.Max(changedMaxZ, z);
        }

        if (!changed)
            return;

        if (!enableFallingFragments && IsNearlyDepleted())
        {
            Destroy(gameObject);
            return;
        }

        // A changed grid sample can affect cells on either side of it.
        int chunkMinX = Mathf.Clamp((changedMinX - 1) / resolutionPerChunk, 0, chunksPerAxis - 1);
        int chunkMinY = Mathf.Clamp((changedMinY - 1) / resolutionPerChunk, 0, chunksPerAxis - 1);
        int chunkMinZ = Mathf.Clamp((changedMinZ - 1) / resolutionPerChunk, 0, chunksPerAxis - 1);

        int chunkMaxX = Mathf.Clamp(changedMaxX / resolutionPerChunk, 0, chunksPerAxis - 1);
        int chunkMaxY = Mathf.Clamp(changedMaxY / resolutionPerChunk, 0, chunksPerAxis - 1);
        int chunkMaxZ = Mathf.Clamp(changedMaxZ / resolutionPerChunk, 0, chunksPerAxis - 1);

        for (int x = chunkMinX; x <= chunkMaxX; x++)
        for (int y = chunkMinY; y <= chunkMaxY; y++)
        for (int z = chunkMinZ; z <= chunkMaxZ; z++)
            QueueChunk(x, y, z);

        RebuildTerrainPhysicsColliders();
        ScheduleConnectivityCheck();
    }

private void QueueChunk(int x, int y, int z)
{
    Vector3Int id = new Vector3Int(x, y, z);

    chunkVersions[x, y, z]++;

    if (queuedChunks.Add(id))
        rebuildQueue.Enqueue(id);
}

private IEnumerator ProcessRebuildQueue()
{
    while (true)
    {
        if (rebuildQueue.Count == 0)
        {
            yield return null;
            continue;
        }

        Vector3Int id = rebuildQueue.Dequeue();
        queuedChunks.Remove(id);

        int version = chunkVersions[id.x, id.y, id.z];

        isRebuildingChunk = true;

        yield return StartCoroutine(
            RebuildChunkOverFrames(id.x, id.y, id.z, version)
        );

        isRebuildingChunk = false;
    }
}

private IEnumerator RebuildChunkOverFrames(
    int chunkX,
    int chunkY,
    int chunkZ,
    int version)
{
    int startX = chunkX * resolutionPerChunk;
    int startY = chunkY * resolutionPerChunk;
    int startZ = chunkZ * resolutionPerChunk;

    int endX = startX + resolutionPerChunk;
    int endY = startY + resolutionPerChunk;
    int endZ = startZ + resolutionPerChunk;

    int initialVertexCapacity =
        resolutionPerChunk * resolutionPerChunk * 12;

    List<Vector3> vertices =
        new List<Vector3>(initialVertexCapacity);

    List<int> triangles =
        new List<int>(initialVertexCapacity);

    List<Vector3> normals =
        new List<Vector3>(initialVertexCapacity);

    Vector3[] p = cubePositionScratch;
    float[] d = cubeDensityScratch;

    int processed = 0;

    for (int x = startX; x < endX; x++)
    for (int y = startY; y < endY; y++)
    for (int z = startZ; z < endZ; z++)
    {
        p[0] = GridPosition(x, y, z);
        p[1] = GridPosition(x + 1, y, z);
        p[2] = GridPosition(x + 1, y + 1, z);
        p[3] = GridPosition(x, y + 1, z);
        p[4] = GridPosition(x, y, z + 1);
        p[5] = GridPosition(x + 1, y, z + 1);
        p[6] = GridPosition(x + 1, y + 1, z + 1);
        p[7] = GridPosition(x, y + 1, z + 1);

        d[0] = density[x, y, z];
        d[1] = density[x + 1, y, z];
        d[2] = density[x + 1, y + 1, z];
        d[3] = density[x, y + 1, z];
        d[4] = density[x, y, z + 1];
        d[5] = density[x + 1, y, z + 1];
        d[6] = density[x + 1, y + 1, z + 1];
        d[7] = density[x, y + 1, z + 1];

        PolygonizeCube(p, d, vertices, triangles, normals);

        processed++;

        if (processed >= cellsPerFrame)
        {
            processed = 0;

            yield return null;

            // Discard outdated work if another mining hit
            // changed this chunk while it was being rebuilt.
            if (chunkVersions[chunkX, chunkY, chunkZ] != version)
                yield break;
        }
    }

    if (chunkVersions[chunkX, chunkY, chunkZ] != version)
        yield break;

    TerrainChunk chunk = chunks[chunkX, chunkY, chunkZ];
    Mesh mesh = chunk.filter.sharedMesh;

    if (mesh == null)
        mesh = new Mesh();
    else
        mesh.Clear();

    mesh.indexFormat = IndexFormat.UInt32;
    mesh.SetVertices(vertices);
    mesh.SetTriangles(triangles, 0);
    mesh.SetNormals(normals);
    mesh.RecalculateBounds();

    chunk.filter.sharedMesh = mesh;
}

    private void PolygonizeCube(
        Vector3[] p,
        float[] d,
        List<Vector3> vertices,
        List<int> triangles,
        List<Vector3> normals)
    {
        Vector3[] edgePositions = edgePositionScratch;
        bool[] edgeActive = edgeActiveScratch;
        int[,] connections = edgeConnectionsScratch;
        int[] connectionCount = edgeConnectionCountScratch;
        bool[] visited = visitedEdgeScratch;

        System.Array.Clear(edgeActive, 0, edgeActive.Length);
        System.Array.Clear(connectionCount, 0, connectionCount.Length);
        System.Array.Clear(visited, 0, visited.Length);

        for (int e = 0; e < 12; e++)
        {
            int a = CubeEdges[e, 0];
            int b = CubeEdges[e, 1];

            bool insideA = d[a] > 0f;
            bool insideB = d[b] > 0f;

            if (insideA == insideB)
                continue;

            edgeActive[e] = true;
            edgePositions[e] = Interpolate(p[a], p[b], d[a], d[b]);
        }

        for (int face = 0; face < 6; face++)
        {
            int firstCrossed = -1;
            int secondCrossed = -1;
            int count = 0;

            for (int i = 0; i < 4; i++)
            {
                int edge = FaceEdges[face, i];

                if (edgeActive[edge])
                {
                    if (count == 0)
                        firstCrossed = i;
                    else if (count == 1)
                        secondCrossed = i;

                    count++;
                }
            }

            if (count == 2)
            {
                Connect(
                    FaceEdges[face, firstCrossed],
                    FaceEdges[face, secondCrossed],
                    connections,
                    connectionCount
                );
            }
            else if (count == 4)
            {
                int c0 = FaceCorners[face, 0];
                int c1 = FaceCorners[face, 1];
                int c2 = FaceCorners[face, 2];
                int c3 = FaceCorners[face, 3];

                float faceCenter =
                    (d[c0] + d[c1] + d[c2] + d[c3]) * 0.25f;

                bool centerInside = faceCenter > 0f;
                bool corner0Inside = d[c0] > 0f;

                if (centerInside == corner0Inside)
                {
                    Connect(FaceEdges[face, 0], FaceEdges[face, 1],
                        connections, connectionCount);

                    Connect(FaceEdges[face, 2], FaceEdges[face, 3],
                        connections, connectionCount);
                }
                else
                {
                    Connect(FaceEdges[face, 3], FaceEdges[face, 0],
                        connections, connectionCount);

                    Connect(FaceEdges[face, 1], FaceEdges[face, 2],
                        connections, connectionCount);
                }
            }
        }

        for (int start = 0; start < 12; start++)
        {
            if (!edgeActive[start] || visited[start] ||
                connectionCount[start] == 0)
                continue;

            List<int> loop = polygonLoopScratch;
            loop.Clear();

            int previous = -1;
            int current = start;

            for (int safety = 0; safety < 24; safety++)
            {
                if (visited[current] && current != start)
                    break;

                visited[current] = true;
                loop.Add(current);

                int next = -1;

                for (int n = 0; n < connectionCount[current]; n++)
                {
                    int candidate = connections[current, n];

                    if (candidate != previous)
                    {
                        next = candidate;
                        break;
                    }
                }

                if (next < 0 || next == start)
                    break;

                previous = current;
                current = next;
            }

            if (loop.Count >= 3)
                TriangulateLoop(loop, edgePositions, vertices, triangles, normals);
        }
    }

    private void Connect(
        int a,
        int b,
        int[,] connections,
        int[] connectionCount)
    {
        if (connectionCount[a] < 2)
            connections[a, connectionCount[a]++] = b;

        if (connectionCount[b] < 2)
            connections[b, connectionCount[b]++] = a;
    }

    private void TriangulateLoop(
        List<int> loop,
        Vector3[] edgePositions,
        List<Vector3> vertices,
        List<int> triangles,
        List<Vector3> normals)
    {
        Vector3 center = Vector3.zero;

        for (int i = 0; i < loop.Count; i++)
            center += edgePositions[loop[i]];

        center /= loop.Count;

        Vector3 centerNormal = SurfaceNormal(center);

        for (int i = 0; i < loop.Count; i++)
        {
            Vector3 a = edgePositions[loop[0]];
            Vector3 b = edgePositions[loop[i]];
            Vector3 c = edgePositions[loop[(i + 1) % loop.Count]];

            if (i == 0 || (b - c).sqrMagnitude < 0.0000001f)
                continue;

            if (Vector3.Dot(Vector3.Cross(b - a, c - a), centerNormal) < 0f)
            {
                Vector3 temp = b;
                b = c;
                c = temp;
            }

            int index = vertices.Count;

            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);

            normals.Add(SurfaceNormal(a));
            normals.Add(SurfaceNormal(b));
            normals.Add(SurfaceNormal(c));

            triangles.Add(index);
            triangles.Add(index + 1);
            triangles.Add(index + 2);
        }
    }

    private Vector3 Interpolate(
        Vector3 a,
        Vector3 b,
        float da,
        float db)
    {
        float denominator = da - db;

        if (Mathf.Abs(denominator) < 0.000001f)
            return (a + b) * 0.5f;

        return Vector3.Lerp(a, b, Mathf.Clamp01(da / denominator));
    }

    private Vector3 SurfaceNormal(Vector3 p)
    {
        float h = cellSize * 0.5f;

        Vector3 gradient = new Vector3(
            SampleDensity(p + Vector3.right * h) -
            SampleDensity(p - Vector3.right * h),

            SampleDensity(p + Vector3.up * h) -
            SampleDensity(p - Vector3.up * h),

            SampleDensity(p + Vector3.forward * h) -
            SampleDensity(p - Vector3.forward * h)
        );

        if (gradient.sqrMagnitude < 0.000001f)
            return Vector3.up;

        return -gradient.normalized;
    }

    private float SampleDensity(Vector3 p)
    {
        float gx = Mathf.Clamp(
            (p.x - shapeCenter.x + terrainSize * 0.5f) / cellSize,
            0, totalCells);
        float gy = Mathf.Clamp(
            (p.y - shapeCenter.y + terrainSize * 0.5f) / cellSize,
            0, totalCells);
        float gz = Mathf.Clamp(
            (p.z - shapeCenter.z + terrainSize * 0.5f) / cellSize,
            0, totalCells);

        int x0 = Mathf.FloorToInt(gx);
        int y0 = Mathf.FloorToInt(gy);
        int z0 = Mathf.FloorToInt(gz);

        int x1 = Mathf.Min(x0 + 1, totalCells);
        int y1 = Mathf.Min(y0 + 1, totalCells);
        int z1 = Mathf.Min(z0 + 1, totalCells);

        float tx = gx - x0;
        float ty = gy - y0;
        float tz = gz - z0;

        float a = Mathf.Lerp(density[x0, y0, z0], density[x1, y0, z0], tx);
        float b = Mathf.Lerp(density[x0, y1, z0], density[x1, y1, z0], tx);
        float c = Mathf.Lerp(density[x0, y0, z1], density[x1, y0, z1], tx);
        float d = Mathf.Lerp(density[x0, y1, z1], density[x1, y1, z1], tx);

        return Mathf.Lerp(
            Mathf.Lerp(a, b, ty),
            Mathf.Lerp(c, d, ty),
            tz
        );
    }

    private class SolidComponent
    {
        public int id;
        public int count;

        public int minX, minY, minZ;
        public int maxX, maxY, maxZ;

        public SolidComponent(int componentId, Vector3Int start)
        {
            id = componentId;

            minX = maxX = start.x;
            minY = maxY = start.y;
            minZ = maxZ = start.z;
        }

        public void Add(Vector3Int p)
        {
            count++;

            minX = Mathf.Min(minX, p.x);
            minY = Mathf.Min(minY, p.y);
            minZ = Mathf.Min(minZ, p.z);

            maxX = Mathf.Max(maxX, p.x);
            maxY = Mathf.Max(maxY, p.y);
            maxZ = Mathf.Max(maxZ, p.z);
        }
    }

    private class DetachedFragment
    {
        public Mesh mesh;
        public int voxelCount;
        public List<FragmentColliderBox> colliderBoxes;
        public int componentId;
    }

    private struct FragmentColliderBox
    {
        public Vector3 center;
        public Vector3 size;
    }

 private void ScheduleConnectivityCheck()
{
    if (!enableFallingFragments)
        return;

    connectivityCheckPending = true;

    if (connectivityRoutine == null)
    {
        connectivityRoutine =
            StartCoroutine(ConnectivityCheckDelay());
    }
}

private IEnumerator ConnectivityCheckDelay()
{
    while (connectivityCheckPending)
    {
        connectivityCheckPending = false;

        if (connectivityCheckDelay > 0f)
        {
            yield return new WaitForSeconds(
                connectivityCheckDelay
            );
        }

        yield return StartCoroutine(
            FindAndDetachFragments()
        );
    }

    connectivityRoutine = null;
}    private IEnumerator FindAndDetachFragments()
    {
        if (density == null || chunks == null || chunkVersions == null)
            yield break;

        int[,,] labels = connectivityLabelsScratch;
        System.Array.Clear(labels, 0, labels.Length);

        List<SolidComponent> components = connectivityComponentsScratch;
        components.Clear();

        Queue<Vector3Int> queue = connectivityQueueScratch;
        queue.Clear();

        int nextId = 0;
        int processed = 0;

        for (int x = 0; x <= totalCells; x++)
        for (int y = 0; y <= totalCells; y++)
        for (int z = 0; z <= totalCells; z++)
        {
            if (density[x, y, z] <= 0f ||
                labels[x, y, z] != 0)
                continue;

            nextId++;

            Vector3Int start = new Vector3Int(x, y, z);

            SolidComponent component =
                new SolidComponent(nextId, start);

            components.Add(component);

            labels[x, y, z] = nextId;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                Vector3Int p = queue.Dequeue();

                component.Add(p);

                TryVisitNeighbor(
                    p.x - 1, p.y, p.z, nextId, labels, queue);

                TryVisitNeighbor(
                    p.x + 1, p.y, p.z, nextId, labels, queue);

                TryVisitNeighbor(
                    p.x, p.y - 1, p.z, nextId, labels, queue);

                TryVisitNeighbor(
                    p.x, p.y + 1, p.z, nextId, labels, queue);

                TryVisitNeighbor(
                    p.x, p.y, p.z - 1, nextId, labels, queue);

                TryVisitNeighbor(
                    p.x, p.y, p.z + 1, nextId, labels, queue);

                processed++;

                if (processed >= cellsPerFrame)
                {
                    processed = 0;
                    yield return null;

                    if (density == null)
                        yield break;
                }
            }

            processed++;

            if (processed >= cellsPerFrame)
            {
                processed = 0;
                yield return null;
            }
        }

        bool hasGroundedComponent = false;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i].minY <= supportPlaneY)
            {
                hasGroundedComponent = true;
                break;
            }
        }

        if (components.Count <= 1 && hasGroundedComponent)
        {
            DestroyIfNearlyDepleted();
            yield break;
        }

        components.Sort(
            (a, b) => b.count.CompareTo(a.count)
        );

        int primaryDetachedComponentId = 0;
        int largestDetachedVoxelCount = 0;
        int largestGroundedVoxelCount = 0;
        for (int i = 0; i < components.Count; i++)
        {
            SolidComponent component = components[i];
            if (component.minY <= supportPlaneY)
            {
                largestGroundedVoxelCount = Mathf.Max(
                    largestGroundedVoxelCount,
                    component.count);
                continue;
            }

            if (component.count > largestDetachedVoxelCount)
            {
                primaryDetachedComponentId = component.id;
                largestDetachedVoxelCount = component.count;
            }
        }

        bool persistPrimaryDetachedComponent =
            !hasGroundedComponent ||
            largestDetachedVoxelCount >= largestGroundedVoxelCount;

        List<DetachedFragment> fragments =
            new List<DetachedFragment>();

        List<SolidComponent> detachedComponents =
            new List<SolidComponent>();

        int fragmentLimit = Mathf.Max(1, maxFragmentsPerCheck);
        bool moreDetachedComponents = false;

        for (int i = 0; i < components.Count; i++)
        {
            SolidComponent component = components[i];
            if (component.minY <= supportPlaneY)
                continue;

            if (component.count < minimumFragmentVoxelCount)
                continue;

            if (fragments.Count >= fragmentLimit)
            {
                moreDetachedComponents = true;
                break;
            }

            Mesh fragmentMesh = BuildComponentMesh(
                component,
                labels
            );

            if (fragmentMesh == null ||
                fragmentMesh.vertexCount < 3)
            {
                if (fragmentMesh != null)
                    Destroy(fragmentMesh);

                continue;
            }

            List<FragmentColliderBox> colliderBoxes =
                BuildComponentColliderBoxes(component, labels);

            fragments.Add(new DetachedFragment
            {
                mesh = fragmentMesh,
                voxelCount = component.count,
                colliderBoxes = colliderBoxes,
                componentId = component.id
            });

            detachedComponents.Add(component);
        }

        if (fragments.Count == 0)
        {
            DestroyIfNearlyDepleted();
            yield break;
        }

        foreach (SolidComponent component in detachedComponents)
        {
            for (int x = component.minX; x <= component.maxX; x++)
            for (int y = component.minY; y <= component.maxY; y++)
            for (int z = component.minZ; z <= component.maxZ; z++)
            {
                if (labels[x, y, z] != component.id)
                    continue;

                if (density[x, y, z] > 0f)
                    remainingSolidVoxelCount--;

                density[x, y, z] = -Mathf.Max(
                    Mathf.Abs(density[x, y, z]),
                    cellSize * 0.01f
                );
            }

            QueueChunksForBounds(
                component.minX,
                component.minY,
                component.minZ,
                component.maxX,
                component.maxY,
                component.maxZ
            );
        }

        RebuildTerrainPhysicsColliders();

        foreach (DetachedFragment fragment in fragments)
        {
            SpawnFallingFragment(
                fragment.mesh,
                fragment.voxelCount,
                fragment.colliderBoxes,
                persistPrimaryDetachedComponent &&
                fragment.componentId == primaryDetachedComponentId
            );
        }

        if (moreDetachedComponents)
            connectivityCheckPending = true;
        else
            DestroyIfNearlyDepleted();
    }

    private void DestroyIfNearlyDepleted()
    {
        if (IsNearlyDepleted())
            Destroy(gameObject);
    }

    private bool IsNearlyDepleted()
    {
        if (initialSolidVoxelCount <= 0)
            return false;

        int minimumRemainingVoxels = Mathf.CeilToInt(
            initialSolidVoxelCount * destroyWhenRemainingRatio
        );

        return remainingSolidVoxelCount <= minimumRemainingVoxels;
    }

    private void TryVisitNeighbor(
        int x,
        int y,
        int z,
        int componentId,
        int[,,] labels,
        Queue<Vector3Int> queue)
    {
        if (x < 0 || y < 0 || z < 0 ||
            x > totalCells ||
            y > totalCells ||
            z > totalCells)
            return;

        if (labels[x, y, z] != 0)
            return;

        if (density[x, y, z] <= 0f)
            return;

        labels[x, y, z] = componentId;
        queue.Enqueue(new Vector3Int(x, y, z));
    }

    private Mesh BuildComponentMesh(
        SolidComponent component,
        int[,,] labels)
    {
        int startX = Mathf.Max(0, component.minX - 1);
        int startY = Mathf.Max(0, component.minY - 1);
        int startZ = Mathf.Max(0, component.minZ - 1);

        int endX = Mathf.Min(totalCells - 1, component.maxX);
        int endY = Mathf.Min(totalCells - 1, component.maxY);
        int endZ = Mathf.Min(totalCells - 1, component.maxZ);

        int spanX = endX - startX + 1;
        int spanY = endY - startY + 1;
        int spanZ = endZ - startZ + 1;
        int initialVertexCapacity = Mathf.Max(
            256,
            (spanX * spanY + spanY * spanZ + spanZ * spanX) * 6
        );

        List<Vector3> vertices =
            new List<Vector3>(initialVertexCapacity);

        List<int> triangles =
            new List<int>(initialVertexCapacity);

        List<Vector3> normals =
            new List<Vector3>(initialVertexCapacity);

        Vector3[] p = cubePositionScratch;
        float[] d = cubeDensityScratch;

        for (int x = startX; x <= endX; x++)
        for (int y = startY; y <= endY; y++)
        for (int z = startZ; z <= endZ; z++)
        {
            p[0] = GridPosition(x, y, z);
            p[1] = GridPosition(x + 1, y, z);
            p[2] = GridPosition(x + 1, y + 1, z);
            p[3] = GridPosition(x, y + 1, z);
            p[4] = GridPosition(x, y, z + 1);
            p[5] = GridPosition(x + 1, y, z + 1);
            p[6] = GridPosition(x + 1, y + 1, z + 1);
            p[7] = GridPosition(x, y + 1, z + 1);

            for (int i = 0; i < 8; i++)
            {
                int sx = x + CubeCornerX[i];
                int sy = y + CubeCornerY[i];
                int sz = z + CubeCornerZ[i];
                float original = density[sx, sy, sz];

                if (labels[sx, sy, sz] == component.id)
                {
                    d[i] = original;
                }
                else
                {
                    d[i] = -Mathf.Max(
                        Mathf.Abs(original),
                        cellSize * 0.01f
                    );
                }
            }

            PolygonizeCube(p, d, vertices, triangles, normals);
        }

        if (vertices.Count < 3)
            return null;

        Mesh mesh = new Mesh
        {
            name = "DetachedTerrainFragment",
            indexFormat = vertices.Count > 65535
                ? IndexFormat.UInt32
                : IndexFormat.UInt16
        };

        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.SetNormals(normals);
        mesh.RecalculateBounds();

        return mesh;
    }

    private List<FragmentColliderBox> BuildComponentColliderBoxes(
        SolidComponent component,
        int[,,] labels,
        List<FragmentColliderBox> boxes = null)
    {
        int startX = Mathf.Max(0, component.minX - 1);
        int startY = Mathf.Max(0, component.minY - 1);
        int startZ = Mathf.Max(0, component.minZ - 1);

        int endX = Mathf.Min(totalCells - 1, component.maxX);
        int endY = Mathf.Min(totalCells - 1, component.maxY);
        int endZ = Mathf.Min(totalCells - 1, component.maxZ);

        System.Array.Clear(
            colliderOccupiedScratch,
            0,
            colliderOccupiedScratch.Length
        );

        System.Array.Clear(
            colliderMergedScratch,
            0,
            colliderMergedScratch.Length
        );

        for (int x = startX; x <= endX; x++)
        for (int y = startY; y <= endY; y++)
        for (int z = startZ; z <= endZ; z++)
        {
            float centerDensity = 0f;
            bool hasComponentCorner = false;

            for (int i = 0; i < 8; i++)
            {
                int sx = x + CubeCornerX[i];
                int sy = y + CubeCornerY[i];
                int sz = z + CubeCornerZ[i];
                float sample = density[sx, sy, sz];

                if (labels[sx, sy, sz] == component.id)
                {
                    hasComponentCorner = true;
                    centerDensity += sample;
                }
                else
                {
                    centerDensity -= Mathf.Max(
                        Mathf.Abs(sample),
                        cellSize * 0.01f
                    );
                }
            }

            colliderOccupiedScratch[x, y, z] =
                hasComponentCorner && centerDensity > 0f;
        }

        if (boxes == null)
            boxes = new List<FragmentColliderBox>();
        else
            boxes.Clear();

        for (int x = startX; x <= endX; x++)
        for (int y = startY; y <= endY; y++)
        for (int z = startZ; z <= endZ; z++)
        {
            if (!colliderOccupiedScratch[x, y, z] ||
                colliderMergedScratch[x, y, z])
                continue;

            int xEnd = x + 1;
            while (xEnd <= endX &&
                   colliderOccupiedScratch[xEnd, y, z] &&
                   !colliderMergedScratch[xEnd, y, z])
                xEnd++;

            int yEnd = y + 1;
            bool canExpandY = true;

            while (yEnd <= endY && canExpandY)
            {
                for (int xx = x; xx < xEnd; xx++)
                {
                    if (!colliderOccupiedScratch[xx, yEnd, z] ||
                        colliderMergedScratch[xx, yEnd, z])
                    {
                        canExpandY = false;
                        break;
                    }
                }

                if (canExpandY)
                    yEnd++;
            }

            int zEnd = z + 1;
            bool canExpandZ = true;

            while (zEnd <= endZ && canExpandZ)
            {
                for (int xx = x; xx < xEnd && canExpandZ; xx++)
                for (int yy = y; yy < yEnd; yy++)
                {
                    if (!colliderOccupiedScratch[xx, yy, zEnd] ||
                        colliderMergedScratch[xx, yy, zEnd])
                    {
                        canExpandZ = false;
                        break;
                    }
                }

                if (canExpandZ)
                    zEnd++;
            }

            for (int xx = x; xx < xEnd; xx++)
            for (int yy = y; yy < yEnd; yy++)
            for (int zz = z; zz < zEnd; zz++)
                colliderMergedScratch[xx, yy, zz] = true;

            Vector3 size = new Vector3(
                (xEnd - x) * cellSize,
                (yEnd - y) * cellSize,
                (zEnd - z) * cellSize
            );

            boxes.Add(new FragmentColliderBox
            {
                center = GridPosition(x, y, z) + size * 0.5f,
                size = size
            });
        }

        if (boxes.Count == 0 && component.count > 0)
        {
            Vector3 min = GridPosition(
                component.minX,
                component.minY,
                component.minZ
            );

            Vector3 max = GridPosition(
                component.maxX,
                component.maxY,
                component.maxZ
            );

            Vector3 size = new Vector3(
                Mathf.Max(cellSize, max.x - min.x + cellSize),
                Mathf.Max(cellSize, max.y - min.y + cellSize),
                Mathf.Max(cellSize, max.z - min.z + cellSize)
            );

            boxes.Add(new FragmentColliderBox
            {
                center = (min + max) * 0.5f,
                size = size
            });
        }

        return boxes;
    }

    private void QueueChunksForBounds(
        int minX,
        int minY,
        int minZ,
        int maxX,
        int maxY,
        int maxZ)
    {
        int chunkMinX = Mathf.Clamp(
            (minX - 1) / resolutionPerChunk,
            0, chunksPerAxis - 1);

        int chunkMinY = Mathf.Clamp(
            (minY - 1) / resolutionPerChunk,
            0, chunksPerAxis - 1);

        int chunkMinZ = Mathf.Clamp(
            (minZ - 1) / resolutionPerChunk,
            0, chunksPerAxis - 1);

        int chunkMaxX = Mathf.Clamp(
            maxX / resolutionPerChunk,
            0, chunksPerAxis - 1);

        int chunkMaxY = Mathf.Clamp(
            maxY / resolutionPerChunk,
            0, chunksPerAxis - 1);

        int chunkMaxZ = Mathf.Clamp(
            maxZ / resolutionPerChunk,
            0, chunksPerAxis - 1);

        for (int x = chunkMinX; x <= chunkMaxX; x++)
        for (int y = chunkMinY; y <= chunkMaxY; y++)
        for (int z = chunkMinZ; z <= chunkMaxZ; z++)
            QueueChunk(x, y, z);
    }

    private void SpawnFallingFragment(
        Mesh mesh,
        int voxelCount,
        List<FragmentColliderBox> colliderBoxes,
        bool isPrimaryDetachedComponent)
    {
        if (mesh == null)
            return;

        Rigidbody parentBody = GetComponent<Rigidbody>();
        Vector3[] vertices = mesh.vertices;
        Vector3[] normals = mesh.normals;

        Matrix4x4 normalMatrix =
            transform.localToWorldMatrix.inverse.transpose;

        // Convert the mesh into world coordinates first.
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = transform.TransformPoint(vertices[i]);

            if (i < normals.Length)
            {
                normals[i] =
                    normalMatrix.MultiplyVector(normals[i]).normalized;
            }
        }

        // Give the fragment a proper centre pivot.
        mesh.vertices = vertices;

        if (normals.Length == vertices.Length)
            mesh.normals = normals;

        mesh.RecalculateBounds();

        Vector3 worldCenter = mesh.bounds.center;

        for (int i = 0; i < vertices.Length; i++)
            vertices[i] -= worldCenter;

        mesh.vertices = vertices;
        mesh.RecalculateBounds();

        GameObject fragment = new GameObject(
            "FallingTerrainFragment"
        );

        fragment.layer = gameObject.layer;
        fragment.transform.position = worldCenter;
        fragment.transform.rotation = Quaternion.identity;
        fragment.transform.localScale = Vector3.one;

        MeshFilter filter = fragment.AddComponent<MeshFilter>();
        MeshRenderer renderer = fragment.AddComponent<MeshRenderer>();

        filter.sharedMesh = mesh;
        renderer.sharedMaterial = sourceRenderer.sharedMaterial;

        List<GameObject> generatedColliderObjects =
            new List<GameObject>();

        if (colliderBoxes != null && colliderBoxes.Count > 0)
        {
            Vector3 colliderScale = transform.lossyScale;

            foreach (FragmentColliderBox box in colliderBoxes)
            {
                GameObject colliderObject = new GameObject(
                    "TerrainCollision"
                );
                colliderObject.layer = fragment.layer;
                generatedColliderObjects.Add(colliderObject);

                colliderObject.transform.SetParent(
                    fragment.transform,
                    false
                );

                colliderObject.transform.localPosition =
                    transform.TransformPoint(box.center) - worldCenter;

                colliderObject.transform.localRotation =
                    transform.rotation;

                colliderObject.transform.localScale = new Vector3(
                    Mathf.Abs(colliderScale.x),
                    Mathf.Abs(colliderScale.y),
                    Mathf.Abs(colliderScale.z)
                );

                BoxCollider boxCollider =
                    colliderObject.AddComponent<BoxCollider>();

                boxCollider.size = box.size;
            }
        }
        else
        {
            GameObject colliderObject = new GameObject(
                "TerrainCollision"
            );
            colliderObject.layer = fragment.layer;
            generatedColliderObjects.Add(colliderObject);
            colliderObject.transform.SetParent(
                fragment.transform,
                false
            );

            BoxCollider fallbackCollider =
                colliderObject.AddComponent<BoxCollider>();

            fallbackCollider.center = mesh.bounds.center;
            fallbackCollider.size = Vector3.Max(
                mesh.bounds.size,
                Vector3.one * 0.05f
            );
        }

        Rigidbody body = fragment.AddComponent<Rigidbody>();

        body.mass = Mathf.Clamp(
            voxelCount *
            cellSize *
            cellSize *
            cellSize *
            Mathf.Abs(
                transform.lossyScale.x *
                transform.lossyScale.y *
                transform.lossyScale.z
            ) *
            fragmentMaterialDensity,
            0.1f,
            100000f
        );

        body.useGravity = true;
        body.linearDamping = 0.05f;
        body.angularDamping = 0.1f;

        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode =
            CollisionDetectionMode.ContinuousSpeculative;
        body.solverIterations = 8;
        body.solverVelocityIterations = 2;

        body.linearVelocity = parentBody != null
            ? parentBody.GetPointVelocity(worldCenter)
            : Vector3.zero;

        body.angularVelocity = parentBody != null
            ? parentBody.angularVelocity
            : Vector3.zero;

        int persistentVoxelThreshold = Mathf.CeilToInt(
            initialSolidVoxelCount * persistentFragmentSizeRatio
        );

        bool isPersistent =
            isPrimaryDetachedComponent ||
            (initialSolidVoxelCount > 0 &&
             voxelCount >= persistentVoxelThreshold);

        MineableTerrain fragmentTerrain =
            fragment.AddComponent<MineableTerrain>();

        fragmentTerrain.shapeMesh = mesh;
        fragmentTerrain.chunksPerAxis =
            isPersistent ? chunksPerAxis : 1;
        fragmentTerrain.resolutionPerChunk = isPersistent
            ? resolutionPerChunk
            : Mathf.Clamp(resolutionPerChunk, 8, 16);
        fragmentTerrain.cellsPerFrame = cellsPerFrame;
        fragmentTerrain.digRadius = digRadius;
        fragmentTerrain.enableFallingFragments = enableFallingFragments;
        fragmentTerrain.minimumFragmentVoxelCount =
            minimumFragmentVoxelCount;
        fragmentTerrain.connectivityCheckDelay = connectivityCheckDelay;
        fragmentTerrain.maxFragmentsPerCheck = maxFragmentsPerCheck;
        fragmentTerrain.fragmentLifetime = fragmentLifetime;
        fragmentTerrain.persistentFragmentSizeRatio =
            persistentFragmentSizeRatio;
        fragmentTerrain.fragmentMaterialDensity = fragmentMaterialDensity;
        fragmentTerrain.destroyWhenRemainingRatio =
            destroyWhenRemainingRatio;
        fragmentTerrain.fragmentKick = fragmentKick;
        fragmentTerrain.shapeBoundsPadding = shapeBoundsPadding;
        fragmentTerrain.useGeneratedCache = false;
        fragmentTerrain.terrainColliderObjects.AddRange(
            generatedColliderObjects
        );

        if (!isPersistent)
        {
            Destroy(fragment, fragmentLifetime);
            Destroy(mesh, fragmentLifetime + 0.5f);
        }
    }

    private void OnDestroy()
    {
        if (connectivityRoutine != null)
            StopCoroutine(connectivityRoutine);

        if (rebuildRoutine != null)
            StopCoroutine(rebuildRoutine);

        if (chunks == null)
            return;

        foreach (TerrainChunk chunk in chunks)
        {
            if (chunk != null && chunk.filter != null &&
                chunk.filter.sharedMesh != null)
            {
                Destroy(chunk.filter.sharedMesh);
            }
        }
    }

    private struct TriangleData
    {
        public Vector3 a;
        public Vector3 b;
        public Vector3 c;
        public Bounds bounds;
        public Vector3 center;
    }

    private class BVHNode
    {
        public Bounds bounds;
        public BVHNode left;
        public BVHNode right;
        public int start;
        public int count;

        public bool IsLeaf => left == null && right == null;
    }

    private class TriangleComparer :
        System.Collections.Generic.IComparer<TriangleData>
    {
        private readonly int axis;

        public TriangleComparer(int axis)
        {
            this.axis = axis;
        }

        public int Compare(TriangleData a, TriangleData b)
        {
            return a.center[axis].CompareTo(b.center[axis]);
        }
    }

    private void BuildBVH()
    {
        int triangleCount = shapeTriangles.Length / 3;
        bvhTriangles = new TriangleData[triangleCount];

        for (int i = 0; i < triangleCount; i++)
        {
            Vector3 a = shapeVertices[shapeTriangles[i * 3]];
            Vector3 b = shapeVertices[shapeTriangles[i * 3 + 1]];
            Vector3 c = shapeVertices[shapeTriangles[i * 3 + 2]];

            Bounds bounds = new Bounds(a, Vector3.zero);
            bounds.Encapsulate(b);
            bounds.Encapsulate(c);

            bvhTriangles[i] = new TriangleData
            {
                a = a,
                b = b,
                c = c,
                bounds = bounds,
                center = (a + b + c) / 3f
            };
        }

        bvhRoot = BuildBVHNode(0, triangleCount);
    }

    private BVHNode BuildBVHNode(int start, int count)
    {
        Bounds bounds = bvhTriangles[start].bounds;

        for (int i = start + 1; i < start + count; i++)
            bounds.Encapsulate(bvhTriangles[i].bounds);

        BVHNode node = new BVHNode
        {
            bounds = bounds,
            start = start,
            count = count
        };

        if (count <= 8)
            return node;

        Vector3 size = bounds.size;
        int axis = size.x >= size.y && size.x >= size.z
            ? 0
            : size.y >= size.z ? 1 : 2;

        System.Array.Sort(
            bvhTriangles,
            start,
            count,
            new TriangleComparer(axis)
        );

        int half = count / 2;
        node.left = BuildBVHNode(start, half);
        node.right = BuildBVHNode(start + half, count - half);

        return node;
    }

    private float CalculateSignedDistance(Vector3 point)
    {
        float minimumDistanceSquared = float.MaxValue;

        FindNearestTriangle(
            bvhRoot,
            point,
            ref minimumDistanceSquared
        );

        int intersections = CountRayIntersections(
            bvhRoot,
            point,
            InsideRayDirection
        );

        float distance = Mathf.Sqrt(minimumDistanceSquared);

        if (distance < 0.00001f)
            return 0f;

        bool inside = (intersections & 1) == 1;
        return inside ? distance : -distance;
    }

    private void FindNearestTriangle(
        BVHNode node,
        Vector3 point,
        ref float bestDistance)
    {
        if (node == null)
            return;

        if (node.bounds.SqrDistance(point) >= bestDistance)
            return;

        if (node.IsLeaf)
        {
            for (int i = node.start; i < node.start + node.count; i++)
            {
                TriangleData triangle = bvhTriangles[i];
                float distance = PointTriangleDistanceSquared(
                    point,
                    triangle.a,
                    triangle.b,
                    triangle.c
                );

                if (distance < bestDistance)
                    bestDistance = distance;
            }

            return;
        }

        float leftDistance = node.left.bounds.SqrDistance(point);
        float rightDistance = node.right.bounds.SqrDistance(point);

        if (leftDistance < rightDistance)
        {
            FindNearestTriangle(node.left, point, ref bestDistance);
            FindNearestTriangle(node.right, point, ref bestDistance);
        }
        else
        {
            FindNearestTriangle(node.right, point, ref bestDistance);
            FindNearestTriangle(node.left, point, ref bestDistance);
        }
    }

    private int CountRayIntersections(
        BVHNode node,
        Vector3 origin,
        Vector3 direction)
    {
        if (node == null)
            return 0;

        Ray ray = new Ray(origin, direction);

        if (!node.bounds.IntersectRay(ray))
            return 0;

        if (node.IsLeaf)
        {
            int count = 0;

            for (int i = node.start; i < node.start + node.count; i++)
            {
                TriangleData triangle = bvhTriangles[i];

                if (RayIntersectsTriangle(
                    origin,
                    direction,
                    triangle.a,
                    triangle.b,
                    triangle.c))
                {
                    count++;
                }
            }

            return count;
        }

        return CountRayIntersections(node.left, origin, direction) +
               CountRayIntersections(node.right, origin, direction);
    }

    private static bool RayIntersectsTriangle(
        Vector3 origin,
        Vector3 direction,
        Vector3 a,
        Vector3 b,
        Vector3 c)
    {
        Vector3 edge1 = b - a;
        Vector3 edge2 = c - a;
        Vector3 h = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, h);

        if (Mathf.Abs(determinant) < 0.000001f)
            return false;

        float inverse = 1f / determinant;
        Vector3 s = origin - a;
        float u = inverse * Vector3.Dot(s, h);

        if (u < 0f || u > 1f)
            return false;

        Vector3 q = Vector3.Cross(s, edge1);
        float v = inverse * Vector3.Dot(direction, q);

        if (v < 0f || u + v > 1f)
            return false;

        float distance = inverse * Vector3.Dot(edge2, q);
        return distance > 0.000001f;
    }

    private static float PointTriangleDistanceSquared(
        Vector3 p,
        Vector3 a,
        Vector3 b,
        Vector3 c)
    {
        Vector3 ab = b - a;
        Vector3 ac = c - a;
        Vector3 ap = p - a;

        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);

        if (d1 <= 0f && d2 <= 0f)
            return ap.sqrMagnitude;

        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);

        if (d3 >= 0f && d4 <= d3)
            return bp.sqrMagnitude;

        float vc = d1 * d4 - d3 * d2;

        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            Vector3 closest = a + v * ab;
            return (p - closest).sqrMagnitude;
        }

        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);

        if (d6 >= 0f && d5 <= d6)
            return cp.sqrMagnitude;

        float vb = d5 * d2 - d1 * d6;

        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            Vector3 closest = a + w * ac;
            return (p - closest).sqrMagnitude;
        }

        float va = d3 * d6 - d5 * d4;

        if (va <= 0f && (d4 - d3) >= 0f &&
            (d5 - d6) >= 0f)
        {
            float w = (d4 - d3) /
                      ((d4 - d3) + (d5 - d6));

            Vector3 closest = b + w * (c - b);
            return (p - closest).sqrMagnitude;
        }

        float denominator = 1f / (va + vb + vc);
        float finalV = vb * denominator;
        float finalW = vc * denominator;
        Vector3 finalClosest =
            a + ab * finalV + ac * finalW;

        return (p - finalClosest).sqrMagnitude;
    }
    private class TerrainChunk
    {
        public MeshFilter filter;
    }
}