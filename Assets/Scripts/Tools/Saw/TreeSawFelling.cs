using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

[DisallowMultipleComponent]
public sealed class TreeSawFelling : MonoBehaviour
{
    [Header("Cut")]
    [SerializeField, Min(0.1f)] private float secondsToCut = 1.1f;
    [SerializeField, Range(0.05f, 0.45f)] private float maximumCutHeightFraction = 0.06f;
    [SerializeField, Range(0f, 20f)] private float maximumBendAngle = 12f;

    [Header("Completed Tree Prefab")]
    [SerializeField, Tooltip(
        "Drag the finished tree prefab asset here. Do not assign the source FBX."
    )]
    private GameObject completedTreePrefab;

    [Header("Fallen Tree")]
    [SerializeField, Min(0f)] private float fadeDelay = 2f;
    [SerializeField, Min(0.1f)] private float fadeDuration = 8f;
    [SerializeField, Min(0f)] private float fallImpulse = 22f;

    private const float PlaneEpsilon = 0.0001f;
    private static Material crackMaterial;
    private static Shader gradientFadeShader;

    // Lets other systems (e.g. C4-felled trees) reuse the gradient fade look
    public static Shader GradientFadeShader
    {
        get
        {
            if (gradientFadeShader == null)
            {
                gradientFadeShader = Resources.Load<Shader>("TreeGradientFade");
                if (gradientFadeShader == null)
                    gradientFadeShader = Shader.Find("DigAMountain/TreeGradientFade");
            }
            return gradientFadeShader;
        }
    }
    private static readonly int FadeProgressId = Shader.PropertyToID("_FadeProgress");
    private static readonly int FadeMinYId = Shader.PropertyToID("_FadeMinY");
    private static readonly int FadeMaxYId = Shader.PropertyToID("_FadeMaxY");
    private static readonly int FadeWidthId = Shader.PropertyToID("_FadeWidth");
    private static readonly int CutHeightId = Shader.PropertyToID("_CutHeight");
    private static readonly int FadeRootPositionId = Shader.PropertyToID("_FadeRootPositionWS");
    private static readonly int FadeRootUpId = Shader.PropertyToID("_FadeRootUpWS");
    private static readonly int DistortionAmountId = Shader.PropertyToID("_DistortionAmount");
    private static readonly int GhostStrengthId = Shader.PropertyToID("_GhostStrength");
    private static readonly float[] FallDirectionAngles =
    {
        0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f
    };

    private LODGroup lodGroup;
    private TreeVehiclePassThrough vehiclePassThrough;
    private CapsuleCollider vehicleSensorCollider;
    private readonly List<LineRenderer> damageLines = new List<LineRenderer>();
    private readonly RaycastHit[] fallPathHits = new RaycastHit[32];
    private Bounds treeBounds;
    private Vector3 trunkCenter;
    private Vector3 cutDirection;
    private Vector3 crackRadial = Vector3.forward;
    private float trunkRadius = 0.25f;
    private float cutHeight;
    private float cutProgress;
    private Quaternion standingRotation;
    private bool initialized;
    private bool hasCutPlane;
    private bool hasStandingRotation;
    private bool felled;
    private bool warnedUnreadableMesh;
    private bool cannotSlice;

    public float CutProgress => cutProgress;
    public bool IsFelled => felled;

    private void Awake()
    {
        lodGroup = GetComponent<LODGroup>();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InitializeSceneTrees()
    {
        LODGroup[] groups = Object.FindObjectsByType<LODGroup>(FindObjectsSortMode.None);
        for (int i = 0; i < groups.Length; i++)
        {
            LODGroup group = groups[i];
            if (group == null || !group.enabled || !group.gameObject.activeInHierarchy ||
                group.GetLODs().Length == 0 ||
                group.GetComponentInChildren<CapsuleCollider>(true) == null ||
                group.GetComponentInChildren<MeshFilter>(true) == null ||
                BelongsToVehicle(group.transform))
                continue;

            TreeSawFelling tree = group.GetComponent<TreeSawFelling>();
            if (tree == null)
                tree = group.gameObject.AddComponent<TreeSawFelling>();
            tree.InitializeAsTree();
        }
    }

    private static bool BelongsToVehicle(Transform candidate)
    {
        for (Transform current = candidate; current != null; current = current.parent)
        {
            if (current.CompareTag("Vehical") ||
                current.GetComponent<VehicleCameraMount>() != null)
                return true;
        }

        return false;
    }

    public void InitializeAsTree()
    {
        if (initialized)
            return;

        initialized = true;
        if (lodGroup == null)
            lodGroup = GetComponent<LODGroup>();

        foreach (Collider treeCollider in GetComponentsInChildren<Collider>(true))
        {
            if (treeCollider != null)
                treeCollider.isTrigger = false;
        }

        CapsuleCollider capsule = GetComponentInChildren<CapsuleCollider>(true);
        if (capsule != null)
        {
            trunkCenter = ToTreeFrame(capsule.transform.TransformPoint(capsule.center));
            Vector3 scale = capsule.transform.lossyScale;
            trunkRadius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        }

        CalculateRendererBounds();
        EnsureVehiclePassThrough();
    }

    public bool AdvanceCut(float deltaTime, Vector3 hitPoint, Vector3 fallDirection)
    {
        if (!isActiveAndEnabled || !gameObject.activeInHierarchy ||
            (lodGroup != null && !lodGroup.enabled))
            return false;

        if (felled || cannotSlice || deltaTime <= 0f)
            return false;

        if (!hasCutPlane)
        {
            standingRotation = transform.rotation;
            hasStandingRotation = true;
            cutDirection = Vector3.ProjectOnPlane(fallDirection, Vector3.up).normalized;
            if (cutDirection.sqrMagnitude < 0.001f)
                cutDirection = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            if (cutDirection.sqrMagnitude < 0.001f)
                cutDirection = Vector3.forward;

            if (!TryBuildSources(out List<MeshSource> sources))
                return false;

            if (sources.Count == 0)
            {
                WarnOnce("No readable MeshFilter was found in the tree's highest LOD.");
                cannotSlice = true;
                return false;
            }

            CalculateBounds(sources);
            EnsureVehiclePassThrough();
            float minimum = treeBounds.min.y + 0.04f;
            float maximum = Mathf.Min(
                treeBounds.max.y - 0.04f,
                treeBounds.min.y + Mathf.Clamp(
                    treeBounds.size.y * maximumCutHeightFraction,
                    0.1f,
                    0.35f
                )
            );
            maximum = Mathf.Max(minimum, maximum);
            cutHeight = Mathf.Clamp(ToTreeFrame(hitPoint).y, minimum, maximum);
            Vector3 impactOffset = Vector3.ProjectOnPlane(
                ToTreeFrame(hitPoint) - trunkCenter,
                Vector3.up
            );
            if (impactOffset.sqrMagnitude < 0.0001f)
            {
                impactOffset = Vector3.ProjectOnPlane(
                    Quaternion.Inverse(transform.rotation) * -cutDirection,
                    Vector3.up
                );
            }
            crackRadial = impactOffset.sqrMagnitude > 0.0001f
                ? impactOffset.normalized
                : Vector3.forward;
            hasCutPlane = true;
        }

        cutProgress = Mathf.Min(1f, cutProgress + deltaTime / secondsToCut);
        ApplyCutBend(cutProgress);
        UpdateDamageLines(cutProgress);

        if (cutProgress < 1f)
            return true;

        if (TryFell())
        {
            felled = true;
            return true;
        }

        cutProgress = 0.99f;
        return false;
    }

    private void ApplyCutBend(float progress)
    {
        if (!hasStandingRotation || maximumBendAngle <= 0f)
            return;

        Vector3 bendAxis = Vector3.Cross(Vector3.up, cutDirection);
        if (bendAxis.sqrMagnitude < 0.0001f)
            return;

        float bend = maximumBendAngle * Mathf.SmoothStep(0f, 1f, progress);
        transform.rotation = Quaternion.AngleAxis(bend, bendAxis.normalized) * standingRotation;
    }

    private bool TryFell()
    {
        if (!TryBuildSources(out List<MeshSource> sources))
            return false;

        List<Mesh> stumpMeshes = new List<Mesh>();
        List<MeshSource> stumpSources = new List<MeshSource>();
        for (int i = 0; i < sources.Count; i++)
        {
            MeshSource source = sources[i];
            Mesh stumpMesh = BuildLowerMesh(source, cutHeight);
            if (stumpMesh != null && stumpMesh.vertexCount >= 3)
            {
                stumpMeshes.Add(stumpMesh);
                stumpSources.Add(source);
            }
            else if (stumpMesh != null)
            {
                Destroy(stumpMesh);
            }
        }

        if (stumpMeshes.Count == 0)
        {
            WarnOnce("The cut plane did not produce a visible stump.");
            cannotSlice = true;
            return false;
        }

        if (gradientFadeShader == null)
        {
            gradientFadeShader = Resources.Load<Shader>("TreeGradientFade");
            if (gradientFadeShader == null)
                gradientFadeShader = Shader.Find("DigAMountain/TreeGradientFade");
        }
        if (gradientFadeShader == null)
        {
            WarnOnce("The TreeGradientFade shader could not be found.");
            cannotSlice = true;
            for (int i = 0; i < stumpMeshes.Count; i++)
                Destroy(stumpMeshes[i]);
            return false;
        }

        GameObject fallenTree = InstantiateCompletedTreePrefab();
        if (fallenTree == null)
        {
            Debug.LogError(
                $"TreeSawFelling: '{name}' has no valid completed tree prefab. Assign the " +
                "finished prefab asset in Completed Tree Prefab; do not assign an FBX.",
                this
            );
            cannotSlice = true;
            for (int i = 0; i < stumpMeshes.Count; i++)
                Destroy(stumpMeshes[i]);
            return false;
        }

        GameObject stump = new GameObject($"{name}_Stump");
        stump.transform.SetPositionAndRotation(transform.position, transform.rotation);
        stump.transform.localScale = transform.lossyScale;
        List<MeshRenderer> stumpRenderers = new List<MeshRenderer>();
        for (int i = 0; i < stumpMeshes.Count; i++)
        {
            GameObject stumpPart = new GameObject($"StumpSection_{i}");
            stumpPart.transform.SetParent(stump.transform, false);
            MeshFilter filter = stumpPart.AddComponent<MeshFilter>();
            filter.sharedMesh = stumpMeshes[i];
            MeshRenderer renderer = stumpPart.AddComponent<MeshRenderer>();
            CopyRendererSettings(stumpSources[i].renderer, renderer);
            stumpRenderers.Add(renderer);
        }

        float stumpHeight = Mathf.Max(0.05f, cutHeight - treeBounds.min.y);
        CapsuleCollider stumpCollider = stump.AddComponent<CapsuleCollider>();
        stumpCollider.direction = 1;
        stumpCollider.center = new Vector3(
            trunkCenter.x,
            treeBounds.min.y + stumpHeight * 0.5f,
            trunkCenter.z
        );
        Vector3 sourceScale = transform.lossyScale;
        float horizontalScale = Mathf.Max(
            Mathf.Abs(sourceScale.x),
            Mathf.Abs(sourceScale.z),
            0.0001f
        );
        float localTrunkRadius = trunkRadius / horizontalScale;
        stumpCollider.height = Mathf.Max(stumpHeight, localTrunkRadius * 2f);
        stumpCollider.radius = Mathf.Max(0.08f, localTrunkRadius);
        Rigidbody stumpBody = stump.AddComponent<Rigidbody>();
        stumpBody.isKinematic = true;
        stumpBody.useGravity = false;

        LODGroup[] duplicateLodGroups =
            fallenTree.GetComponentsInChildren<LODGroup>(true);
        for (int i = 0; i < duplicateLodGroups.Length; i++)
        {
            LODGroup duplicateLodGroup = duplicateLodGroups[i];
            if (duplicateLodGroup == null)
                continue;

            PinToHighestDetailLOD(duplicateLodGroup);

            TreeSawFelling duplicateFelling =
                duplicateLodGroup.GetComponent<TreeSawFelling>();
            if (duplicateFelling == null)
                duplicateFelling = duplicateLodGroup.gameObject.AddComponent<TreeSawFelling>();
            duplicateFelling.enabled = false;
        }

        foreach (MonoBehaviour behaviour in fallenTree.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (behaviour != null)
                behaviour.enabled = false;
        }

        foreach (Collider collider in fallenTree.GetComponentsInChildren<Collider>(true))
        {
            if (collider != null)
                collider.enabled = false;
        }

        Renderer[] duplicateRenderers = fallenTree.GetComponentsInChildren<Renderer>(true);
        MeshFilter[] duplicateFilters = fallenTree.GetComponentsInChildren<MeshFilter>(true);
        List<Material> generatedMaterials = new List<Material>();
        List<Renderer> fadingRenderers = new List<Renderer>();
        HashSet<Renderer> configuredFadingRenderers = new HashSet<Renderer>();
        List<Renderer> echoRenderers = new List<Renderer>();
        List<Transform> echoTransforms = new List<Transform>();
        List<Vector3> echoBasePositions = new List<Vector3>();
        List<Vector3> echoBlurDirections = new List<Vector3>();
        bool allSourcesMapped = true;

        for (int i = 0; i < sources.Count; i++)
        {
            MeshSource source = sources[i];
            MeshFilter duplicateFilter = FindMatchingPrefabFilter(duplicateFilters, source);
            if (duplicateFilter == null)
            {
                allSourcesMapped = false;
                continue;
            }

            Renderer duplicateRenderer = duplicateFilter.GetComponent<Renderer>();
            if (duplicateRenderer == null)
            {
                allSourcesMapped = false;
                continue;
            }

            duplicateRenderer.sharedMaterials = MakeGradientFadeMaterials(
                source.materials,
                generatedMaterials
            );
            if (configuredFadingRenderers.Add(duplicateRenderer))
                fadingRenderers.Add(duplicateRenderer);

            GameObject echoObject = new GameObject($"FadeEcho_{i}");
            echoObject.transform.SetParent(duplicateFilter.transform, false);
            MeshFilter echoFilter = echoObject.AddComponent<MeshFilter>();
            echoFilter.sharedMesh = duplicateFilter.sharedMesh;
            MeshRenderer echoRenderer = echoObject.AddComponent<MeshRenderer>();
            CopyRendererSettings(duplicateRenderer, echoRenderer);
            echoRenderer.shadowCastingMode = ShadowCastingMode.Off;
            echoRenderer.receiveShadows = false;
            echoRenderer.sharedMaterials = MakeGradientFadeMaterials(
                source.materials,
                generatedMaterials
            );
            echoRenderer.enabled = false;
            echoRenderers.Add(echoRenderer);
            echoTransforms.Add(echoObject.transform);
            echoBasePositions.Add(echoObject.transform.localPosition);
            echoBlurDirections.Add(
                duplicateFilter.transform.InverseTransformDirection(cutDirection).normalized
            );
        }

        for (int i = 0; i < duplicateRenderers.Length; i++)
        {
            Renderer duplicateRenderer = duplicateRenderers[i];
            if (duplicateRenderer == null ||
                !configuredFadingRenderers.Add(duplicateRenderer))
                continue;

            duplicateRenderer.sharedMaterials = MakeGradientFadeMaterials(
                duplicateRenderer.sharedMaterials,
                generatedMaterials
            );
            fadingRenderers.Add(duplicateRenderer);
        }

        if (allSourcesMapped)
        {
            for (int i = 0; i < stumpSources.Count; i++)
            {
                MeshFilter prefabFilter = FindMatchingPrefabFilter(
                    duplicateFilters,
                    stumpSources[i]
                );
                Renderer prefabRenderer = prefabFilter != null
                    ? prefabFilter.GetComponent<Renderer>()
                    : null;
                if (prefabRenderer == null)
                {
                    allSourcesMapped = false;
                    break;
                }

                CopyRendererSettings(stumpSources[i].renderer, stumpRenderers[i]);
                stumpRenderers[i].sharedMaterials = stumpSources[i].materials;
            }
        }

        if (!allSourcesMapped || fadingRenderers.Count == 0)
        {
            Debug.LogError(
                $"TreeSawFelling: The completed prefab '{fallenTree.name}' does not match " +
                "the tree hierarchy being cut; refusing to spawn an incomplete model.",
                this
            );
            cannotSlice = true;
            Destroy(stump);
            Destroy(fallenTree);
            for (int i = 0; i < stumpMeshes.Count; i++)
                Destroy(stumpMeshes[i]);
            for (int i = 0; i < generatedMaterials.Count; i++)
                Destroy(generatedMaterials[i]);
            return false;
        }

        Rigidbody body = fallenTree.AddComponent<Rigidbody>();
        body.mass = Mathf.Clamp(treeBounds.size.y * trunkRadius * 5f, 15f, 1200f);
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.angularDamping = 0.08f;
        body.maxAngularVelocity = 8f;
        body.solverIterations = 12;
        body.solverVelocityIterations = 12;
        Vector3 rootScale = fallenTree.transform.lossyScale;
        body.centerOfMass = new Vector3(
            trunkCenter.x / Mathf.Max(Mathf.Abs(rootScale.x), 0.0001f),
            ((cutHeight + treeBounds.max.y) * 0.5f) /
                Mathf.Max(Mathf.Abs(rootScale.y), 0.0001f),
            trunkCenter.z / Mathf.Max(Mathf.Abs(rootScale.z), 0.0001f)
        );

        CapsuleCollider fallingCollider = fallenTree.AddComponent<CapsuleCollider>();
        float fallingHeight = Mathf.Max(0.3f, treeBounds.max.y - cutHeight);
        fallingCollider.direction = 1;
        fallingCollider.center = body.centerOfMass;
        fallingCollider.height = Mathf.Max(
            fallingHeight / Mathf.Max(Mathf.Abs(rootScale.y), 0.0001f),
            trunkRadius * 2f
        );
        fallingCollider.radius = Mathf.Max(
            0.08f,
            trunkRadius / Mathf.Max(
                Mathf.Abs(rootScale.x),
                Mathf.Abs(rootScale.z),
                0.0001f
            )
        );

        MaterialPropertyBlock initialProperties = new MaterialPropertyBlock();
        for (int i = 0; i < fadingRenderers.Count; i++)
        {
            SetFadeProperties(
                fadingRenderers[i],
                initialProperties,
                0f,
                cutHeight,
                treeBounds.max.y,
                1f,
                0f,
                fallenTree.transform
            );
        }
        for (int i = 0; i < echoRenderers.Count; i++)
        {
            SetFadeProperties(
                echoRenderers[i],
                initialProperties,
                0f,
                cutHeight,
                treeBounds.max.y,
                0f,
                0f,
                fallenTree.transform
            );
        }

        DisableOriginalTree();
        RemoveDamageLines();
        Vector3 direction = Vector3.ProjectOnPlane(cutDirection, Vector3.up);
        if (direction.sqrMagnitude < 0.001f)
            direction = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (direction.sqrMagnitude < 0.001f)
            direction = Vector3.forward;
        direction.Normalize();
        Vector3 topPosition = ToWorldFrame(
            new Vector3(trunkCenter.x, treeBounds.max.y, trunkCenter.z)
        );
        direction = FindClearestFallDirection(
            direction,
            topPosition,
            treeBounds.max.y - cutHeight,
            Mathf.Max(0.1f, trunkRadius)
        );
        for (int i = 0; i < echoBlurDirections.Count; i++)
        {
            Transform echoParent = echoTransforms[i].parent;
            echoBlurDirections[i] = echoParent != null
                ? echoParent.InverseTransformDirection(direction).normalized
                : direction;
        }

        Vector3 fallAxis = Vector3.Cross(Vector3.up, direction).normalized;
        Vector3 localPivot = new Vector3(
            trunkCenter.x,
            cutHeight,
            trunkCenter.z
        );
        Vector3 localJointPivot = new Vector3(
            localPivot.x / Mathf.Max(Mathf.Abs(rootScale.x), 0.0001f),
            localPivot.y / Mathf.Max(Mathf.Abs(rootScale.y), 0.0001f),
            localPivot.z / Mathf.Max(Mathf.Abs(rootScale.z), 0.0001f)
        );

        HingeJoint hinge = fallenTree.AddComponent<HingeJoint>();
        hinge.autoConfigureConnectedAnchor = false;
        hinge.connectedBody = stumpBody;
        hinge.anchor = localJointPivot;
        hinge.connectedAnchor = localPivot;
        hinge.axis = fallenTree.transform.InverseTransformDirection(fallAxis).normalized;
        hinge.enableCollision = false;
        hinge.useLimits = true;
        JointLimits limits = hinge.limits;
        limits.min = -2f;
        limits.max = 95f;
        limits.bounciness = 0f;
        limits.contactDistance = 1f;
        hinge.limits = limits;

        Vector3 pushPoint = fallenTree.transform.TransformPoint(
            new Vector3(
                trunkCenter.x / Mathf.Max(Mathf.Abs(rootScale.x), 0.0001f),
                (cutHeight + trunkRadius) / Mathf.Max(Mathf.Abs(rootScale.y), 0.0001f),
                trunkCenter.z / Mathf.Max(Mathf.Abs(rootScale.z), 0.0001f)
            )
        );
        body.AddForceAtPosition(
            direction * fallImpulse * 0.12f,
            pushPoint,
            ForceMode.Impulse
        );
        body.AddTorque(fallAxis * fallImpulse, ForceMode.Impulse);
        FallenTreeStabilizer.Attach(fallenTree, direction, 2.2f, hinged: true);
        StartCoroutine(FadeAndDestroy(
            fallenTree,
            fadingRenderers,
            echoRenderers,
            echoTransforms,
            echoBasePositions,
            echoBlurDirections,
            cutHeight,
            treeBounds.max.y,
            generatedMaterials
        ));

        if (vehiclePassThrough != null)
        {
            vehiclePassThrough.SetSolidColliders(stumpCollider, fallingCollider);
            vehiclePassThrough.transform.SetParent(stump.transform, false);
            vehiclePassThrough.transform.localPosition = Vector3.zero;
            vehiclePassThrough.transform.localRotation = Quaternion.identity;
            vehiclePassThrough.transform.localScale = Vector3.one;
        }

        return true;
    }

    private Vector3 FindClearestFallDirection(
        Vector3 preferredDirection,
        Vector3 topPosition,
        float treeLength,
        float castRadius
    )
    {
        Vector3 bestDirection = preferredDirection;
        float bestClearance = -1f;
        float castDistance = Mathf.Max(0.1f, treeLength);

        for (int i = 0; i < FallDirectionAngles.Length; i++)
        {
            Vector3 candidate = Quaternion.AngleAxis(
                FallDirectionAngles[i],
                Vector3.up
            ) * preferredDirection;
            int hitCount = Physics.SphereCastNonAlloc(
                topPosition,
                castRadius,
                candidate,
                fallPathHits,
                castDistance,
                Physics.AllLayers,
                QueryTriggerInteraction.Collide
            );
            float clearance = castDistance;
            for (int hitIndex = 0; hitIndex < hitCount; hitIndex++)
            {
                Collider hit = fallPathHits[hitIndex].collider;
                if (hit == null || hit.GetComponentInParent<LODGroup>() == null)
                    continue;

                clearance = Mathf.Min(clearance, fallPathHits[hitIndex].distance);
            }

            if (clearance > bestClearance)
            {
                bestClearance = clearance;
                bestDirection = candidate;
            }

            if (clearance >= castDistance - 0.01f)
                return candidate;
        }

        return bestDirection;
    }

    private GameObject InstantiateCompletedTreePrefab()
    {
        GameObject prefab = completedTreePrefab;
        if (!IsCompletedTreePrefab(prefab))
            return null;

#if UNITY_EDITOR
        if (!IsPrefabAsset(prefab))
        {
            Debug.LogError(
                $"TreeSawFelling: '{prefab.name}' is not a prefab asset. Assign the finished " +
                "tree prefab from the Project window, not a scene object or FBX.",
                this
            );
            return null;
        }
#endif

        GameObject instance = Instantiate(
            prefab,
            transform.position,
            transform.rotation,
            null
        );
        instance.name = $"{name}_Felled";
        instance.transform.localScale = transform.lossyScale;
        return instance;
    }

    private static MeshFilter FindMatchingPrefabFilter(
        MeshFilter[] prefabFilters,
        MeshSource source
    )
    {
        int preferredIndex = source.filterIndex;
        if (preferredIndex >= 0 && preferredIndex < prefabFilters.Length &&
            prefabFilters[preferredIndex] != null &&
            prefabFilters[preferredIndex].sharedMesh == source.mesh)
            return prefabFilters[preferredIndex];

        for (int i = 0; i < prefabFilters.Length; i++)
        {
            if (prefabFilters[i] != null && prefabFilters[i].sharedMesh == source.mesh)
                return prefabFilters[i];
        }

        return null;
    }

#if UNITY_EDITOR
    private static bool IsPrefabAsset(GameObject candidate)
    {
        if (candidate == null)
            return false;

        string assetPath = UnityEditor.AssetDatabase.GetAssetPath(candidate);
        return System.IO.Path.GetExtension(assetPath).Equals(
            ".prefab",
            System.StringComparison.OrdinalIgnoreCase
        );
    }
#endif

    private static bool IsCompletedTreePrefab(GameObject candidate)
    {
        return candidate != null &&
               candidate.GetComponentInChildren<LODGroup>(true) != null &&
               candidate.GetComponentInChildren<CapsuleCollider>(true) != null &&
               candidate.GetComponentInChildren<MeshFilter>(true) != null;
    }

    private static void PinToHighestDetailLOD(LODGroup group)
    {
        LOD[] lods = group.GetLODs();
        if (lods.Length == 0)
            return;

        int highestDetailIndex = FindHighestDetailLODIndex(lods);
        HashSet<Renderer> highestDetailRenderers =
            new HashSet<Renderer>(lods[highestDetailIndex].renderers);
        HashSet<Renderer> allLodRenderers = new HashSet<Renderer>();

        for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
        {
            Renderer[] renderers = lods[lodIndex].renderers;
            for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
            {
                Renderer renderer = renderers[rendererIndex];
                if (renderer != null)
                    allLodRenderers.Add(renderer);
            }
        }

        foreach (Renderer renderer in allLodRenderers)
            renderer.enabled = highestDetailRenderers.Contains(renderer);

        group.enabled = false;
    }

    private static int FindHighestDetailLODIndex(LOD[] lods)
    {
        int highestDetailIndex = 0;
        ulong highestTriangleCount = 0;

        for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
        {
            ulong triangleCount = 0;
            Renderer[] renderers = lods[lodIndex].renderers;
            for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
                triangleCount += GetTriangleCount(renderers[rendererIndex]);

            if (triangleCount > highestTriangleCount)
            {
                highestTriangleCount = triangleCount;
                highestDetailIndex = lodIndex;
            }
        }

        return highestDetailIndex;
    }

    private static ulong GetTriangleCount(Renderer renderer)
    {
        if (renderer == null)
            return 0;

        Mesh mesh = null;
        SkinnedMeshRenderer skinnedRenderer = renderer as SkinnedMeshRenderer;
        if (skinnedRenderer != null)
        {
            mesh = skinnedRenderer.sharedMesh;
        }
        else
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter != null)
                mesh = filter.sharedMesh;
        }

        if (mesh == null)
            return 0;

        ulong triangleCount = 0;
        for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
        {
            if (mesh.GetTopology(subMeshIndex) == MeshTopology.Triangles)
                triangleCount += mesh.GetIndexCount(subMeshIndex) / 3;
        }

        return triangleCount;
    }

    private bool TryBuildSources(out List<MeshSource> sources)
    {
        sources = new List<MeshSource>();
        HashSet<MeshFilter> uniqueFilters = new HashSet<MeshFilter>();
        MeshFilter[] hierarchyFilters = GetComponentsInChildren<MeshFilter>(true);
        Dictionary<MeshFilter, int> filterIndices = new Dictionary<MeshFilter, int>();
        for (int i = 0; i < hierarchyFilters.Length; i++)
        {
            if (hierarchyFilters[i] != null)
                filterIndices[hierarchyFilters[i]] = i;
        }

        if (lodGroup == null)
            lodGroup = GetComponent<LODGroup>();

        if (lodGroup != null)
        {
            LOD[] lods = lodGroup.GetLODs();
            if (lods.Length > 0)
            {
                Renderer[] renderers = lods[FindHighestDetailLODIndex(lods)].renderers;
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null)
                        continue;

                    MeshFilter filter = renderers[i].GetComponent<MeshFilter>();
                    if (filter != null)
                        uniqueFilters.Add(filter);
                }
            }
        }
        else
        {
            foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
                uniqueFilters.Add(filter);
        }

        foreach (MeshFilter filter in uniqueFilters)
        {
            Mesh mesh = filter.sharedMesh;
            Renderer renderer = filter.GetComponent<Renderer>();
            if (mesh == null || renderer == null ||
                !filterIndices.TryGetValue(filter, out int filterIndex))
                continue;

            if (!mesh.isReadable)
            {
                WarnOnce(
                    $"Tree mesh '{mesh.name}' is not readable. Enable Read/Write in its model import settings."
                );
                cannotSlice = true;
                sources.Clear();
                return false;
            }

            Vector3[] vertices = mesh.vertices;
            Vector2[] uvs = mesh.uv;
            Vector3[] treeVertices = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                treeVertices[i] = ToTreeFrame(filter.transform.TransformPoint(vertices[i]));
            }

            sources.Add(new MeshSource
            {
                mesh = mesh,
                vertices = treeVertices,
                uvs = uvs,
                materials = renderer.sharedMaterials,
                renderer = renderer,
                filterIndex = filterIndex
            });
        }

        return true;
    }

    private void CalculateBounds(List<MeshSource> sources)
    {
        bool hasBounds = false;
        for (int s = 0; s < sources.Count; s++)
        {
            Vector3[] vertices = sources[s].vertices;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!hasBounds)
                {
                    treeBounds = new Bounds(vertices[i], Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    treeBounds.Encapsulate(vertices[i]);
                }
            }
        }
    }

    private void CalculateRendererBounds()
    {
        Renderer[] renderers = null;
        if (lodGroup != null)
        {
            LOD[] lods = lodGroup.GetLODs();
            if (lods.Length > 0)
                renderers = lods[FindHighestDetailLODIndex(lods)].renderers;
        }

        if (renderers == null)
            renderers = GetComponentsInChildren<Renderer>(true);

        bool hasBounds = false;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null)
                continue;

            Bounds bounds = renderer.bounds;
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 worldPoint = new Vector3(
                    (corner & 1) == 0 ? min.x : max.x,
                    (corner & 2) == 0 ? min.y : max.y,
                    (corner & 4) == 0 ? min.z : max.z
                );
                Vector3 point = ToTreeFrame(worldPoint);
                if (!hasBounds)
                {
                    treeBounds = new Bounds(point, Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    treeBounds.Encapsulate(point);
                }
            }
        }
    }

    private Mesh BuildLowerMesh(MeshSource source, float plane)
    {
        return BuildTreeSection(source, plane, false, true, "Stump");
    }

    private Mesh BuildTreeSection(
        MeshSource source,
        float plane,
        bool keepAbove,
        bool reverseCapWinding,
        string suffix
    )
    {
        MeshAssembly output = new MeshAssembly(source.mesh.subMeshCount);
        List<PlaneSegment>[] capSegments = new List<PlaneSegment>[source.mesh.subMeshCount];
        Vertex[] polygonA = new Vertex[8];
        Vertex[] polygonB = new Vertex[8];
        Vector3[] crossings = new Vector3[3];

        for (int submesh = 0; submesh < source.mesh.subMeshCount; submesh++)
        {
            capSegments[submesh] = new List<PlaneSegment>();
            int[] indices = source.mesh.GetTriangles(submesh);
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                polygonA[0] = GetVertex(source, indices[i]);
                polygonA[1] = GetVertex(source, indices[i + 1]);
                polygonA[2] = GetVertex(source, indices[i + 2]);
                int crossingCount = 0;
                CollectPlaneSegment(
                    polygonA[0].position,
                    polygonA[1].position,
                    polygonA[2].position,
                    plane,
                    crossings,
                    ref crossingCount
                );
                if (crossingCount == 2)
                {
                    capSegments[submesh].Add(
                        new PlaneSegment(crossings[0], crossings[1])
                    );
                }

                int polygonCount = ClipByHeight(
                    polygonA,
                    3,
                    polygonB,
                    plane,
                    keepAbove
                );
                output.AddPolygon(submesh, polygonB, polygonCount);
            }
        }

        int capSubmesh = FindCapSubmesh(source.materials, capSegments);
        AddCaps(
            output,
            capSegments[capSubmesh],
            capSubmesh,
            reverseCapWinding
        );
        return output.CreateMesh($"{source.mesh.name}_{suffix}");
    }

    private static int ClipByHeight(
        Vertex[] input,
        int inputCount,
        Vertex[] output,
        float height,
        bool keepAbove
    )
    {
        if (inputCount == 0)
            return 0;

        int outputCount = 0;
        Vertex previous = input[inputCount - 1];
        bool previousInside = IsInside(previous.position.y, height, keepAbove);

        for (int i = 0; i < inputCount; i++)
        {
            Vertex current = input[i];
            bool currentInside = IsInside(current.position.y, height, keepAbove);
            if (currentInside != previousInside)
            {
                float denominator = current.position.y - previous.position.y;
                if (Mathf.Abs(denominator) > PlaneEpsilon)
                {
                    float t = Mathf.Clamp01((height - previous.position.y) / denominator);
                    output[outputCount++] = Vertex.Lerp(previous, current, t);
                }
            }

            if (currentInside)
                output[outputCount++] = current;

            previous = current;
            previousInside = currentInside;
        }

        return outputCount;
    }

    private static bool IsInside(float y, float height, bool keepAbove)
    {
        return keepAbove ? y >= height - PlaneEpsilon : y <= height + PlaneEpsilon;
    }

    private static void CollectPlaneSegment(
        Vector3 a,
        Vector3 b,
        Vector3 c,
        float plane,
        Vector3[] points,
        ref int pointCount
    )
    {
        AddIntersection(a, b, plane, points, ref pointCount);
        AddIntersection(b, c, plane, points, ref pointCount);
        AddIntersection(c, a, plane, points, ref pointCount);
    }

    private static void AddIntersection(
        Vector3 a,
        Vector3 b,
        float plane,
        Vector3[] points,
        ref int pointCount
    )
    {
        float da = a.y - plane;
        float db = b.y - plane;
        if (Mathf.Abs(da) <= PlaneEpsilon)
            AddUniquePoint(points, new Vector3(a.x, plane, a.z), ref pointCount);
        if (Mathf.Abs(db) <= PlaneEpsilon)
            AddUniquePoint(points, new Vector3(b.x, plane, b.z), ref pointCount);

        if ((da < -PlaneEpsilon && db > PlaneEpsilon) ||
            (da > PlaneEpsilon && db < -PlaneEpsilon))
        {
            float t = da / (da - db);
            Vector3 point = Vector3.LerpUnclamped(a, b, t);
            point.y = plane;
            AddUniquePoint(points, point, ref pointCount);
        }
    }

    private static void AddUniquePoint(
        Vector3[] points,
        Vector3 point,
        ref int pointCount
    )
    {
        for (int i = 0; i < pointCount; i++)
        {
            if ((points[i] - point).sqrMagnitude <= PlaneEpsilon * PlaneEpsilon)
                return;
        }

        points[pointCount++] = point;
    }

    private static int FindCapSubmesh(
        Material[] materials,
        List<PlaneSegment>[] segmentsBySubmesh
    )
    {
        int bestSubmesh = 0;
        int mostSegments = -1;

        for (int i = 0; i < segmentsBySubmesh.Length; i++)
        {
            if (materials != null && i < materials.Length && materials[i] != null)
            {
                string materialName = materials[i].name.ToLowerInvariant();
                if (segmentsBySubmesh[i].Count > 0 &&
                    (materialName.Contains("bark") ||
                     materialName.Contains("trunk") ||
                     materialName.Contains("wood")))
                {
                    return i;
                }
            }

            int count = segmentsBySubmesh[i].Count;
            if (count > mostSegments)
            {
                mostSegments = count;
                bestSubmesh = i;
            }
        }

        return bestSubmesh;
    }

    private static void AddCaps(
        MeshAssembly output,
        List<PlaneSegment> segments,
        int submesh,
        bool reverseWinding
    )
    {
        bool[] used = new bool[segments.Count];
        for (int start = 0; start < segments.Count; start++)
        {
            if (used[start])
                continue;

            List<Vector3> loop = new List<Vector3> { segments[start].a, segments[start].b };
            used[start] = true;
            Vector3 end = segments[start].b;

            for (int step = 0; step < segments.Count; step++)
            {
                if ((end - loop[0]).sqrMagnitude <= 0.000001f)
                    break;

                int next = -1;
                bool reverse = false;
                for (int candidate = 0; candidate < segments.Count; candidate++)
                {
                    if (used[candidate])
                        continue;
                    if ((segments[candidate].a - end).sqrMagnitude <= 0.000001f)
                    {
                        next = candidate;
                        break;
                    }
                    if ((segments[candidate].b - end).sqrMagnitude <= 0.000001f)
                    {
                        next = candidate;
                        reverse = true;
                        break;
                    }
                }

                if (next < 0)
                    break;

                used[next] = true;
                end = reverse ? segments[next].a : segments[next].b;
                if ((end - loop[0]).sqrMagnitude > 0.000001f)
                    loop.Add(end);
            }

            if (loop.Count >= 3 && (end - loop[0]).sqrMagnitude <= 0.000001f)
                output.AddCap(loop, submesh, reverseWinding);
        }
    }

    private IEnumerator FadeAndDestroy(
        GameObject fallenTree,
        List<Renderer> renderers,
        List<Renderer> echoRenderers,
        List<Transform> echoTransforms,
        List<Vector3> echoBasePositions,
        List<Vector3> echoBlurDirections,
        float fadeMinY,
        float fadeMaxY,
        List<Material> materials
    )
    {
        if (fadeDelay > 0f)
            yield return new WaitForSeconds(fadeDelay);

        MaterialPropertyBlock properties = new MaterialPropertyBlock();
        float elapsed = 0f;

        while (elapsed < fadeDuration)
        {
            float progress = Mathf.Clamp01(elapsed / fadeDuration);
            float distortion = 0.025f * Mathf.Sin(progress * Mathf.PI);
            for (int i = 0; i < renderers.Count; i++)
            {
                if (renderers[i] == null)
                    continue;

                SetFadeProperties(
                    renderers[i],
                    properties,
                    progress,
                    fadeMinY,
                    fadeMaxY,
                    1f,
                    distortion,
                    fallenTree.transform
                );
            }

            for (int i = 0; i < echoRenderers.Count; i++)
            {
                if (echoRenderers[i] == null)
                    continue;

                float ghostStrength = 0.12f * Mathf.Sin(progress * Mathf.PI);
                echoRenderers[i].enabled = ghostStrength > 0.001f;
                SetFadeProperties(
                    echoRenderers[i],
                    properties,
                    progress,
                    fadeMinY,
                    fadeMaxY,
                    ghostStrength,
                    distortion,
                    fallenTree.transform
                );
                echoTransforms[i].localPosition = echoBasePositions[i] +
                    echoBlurDirections[i] * (0.015f + progress * 0.04f);
            }

            elapsed += Time.deltaTime;
            yield return null;
        }

        Destroy(fallenTree);
        for (int i = 0; i < materials.Count; i++)
            Destroy(materials[i]);
        Destroy(gameObject);
    }

    private void UpdateDamageLines(float progress)
    {
        EnsureDamageLines();
        if (damageLines.Count == 0)
            return;

        const int ringSegments = 48;
        LineRenderer ring = damageLines[0];
        LineRenderer exposedWood = damageLines[1];
        ring.positionCount = ringSegments;
        exposedWood.positionCount = ringSegments;
        ring.widthMultiplier = Mathf.Lerp(0.026f, 0.045f, progress);
        exposedWood.widthMultiplier = Mathf.Lerp(0.008f, 0.016f, progress);
        float radius = trunkRadius * 1.08f + 0.025f;
        for (int i = 0; i < ringSegments; i++)
        {
            float angle = Mathf.PI * 2f * i / ringSegments;
            Vector3 radial = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            Vector3 outer = trunkCenter + radial * radius;
            ring.SetPosition(i, ToTreeLocalFrame(outer + Vector3.up * cutHeight));
            exposedWood.SetPosition(i, ToTreeLocalFrame(
                trunkCenter + radial * (radius - 0.012f) +
                Vector3.up * (cutHeight + 0.002f)
            ));
        }

        int crackCount = damageLines.Count - 2;
        float crackLength = Mathf.Lerp(
            0.12f,
            Mathf.Min(1.5f, treeBounds.size.y * 0.2f),
            progress
        );
        Vector3 radialDirection = crackRadial.sqrMagnitude > 0.0001f
            ? crackRadial.normalized
            : Vector3.forward;
        Vector3 tangent = new Vector3(-radialDirection.z, 0f, radialDirection.x);
        float crackRadius = trunkRadius + Mathf.Max(0.005f, trunkRadius * 0.015f);
        for (int i = 0; i < crackCount; i++)
        {
            float branchOffset = (i - (crackCount - 1) * 0.5f) *
                Mathf.Max(0.035f, trunkRadius * 0.18f);
            LineRenderer crack = damageLines[i + 2];
            crack.widthMultiplier = Mathf.Lerp(0.018f, 0.032f, progress);
            crack.positionCount = 7;
            for (int point = 0; point < 7; point++)
            {
                float along = crackLength * point / 6f;
                float zigzag = (point % 2 == 0 ? 0f : 0.025f) * progress;
                float surfaceOffset = branchOffset + zigzag;
                float radialOffset = Mathf.Sqrt(Mathf.Max(
                    0f,
                    crackRadius * crackRadius - surfaceOffset * surfaceOffset
                ));
                Vector3 local = trunkCenter +
                                radialDirection * radialOffset +
                                tangent * surfaceOffset +
                                Vector3.up * (cutHeight + along);
                crack.SetPosition(point, ToTreeLocalFrame(local));
            }

            crack.enabled = progress > 0.015f;
        }
    }

    private void EnsureDamageLines()
    {
        if (damageLines.Count > 0)
            return;

        CreateDamageLine(
            "SawCut",
            0.03f,
            Color.black,
            damageLines
        );
        CreateDamageLine(
            "ExposedWood",
            0.012f,
            new Color(0.42f, 0.23f, 0.09f, 0.95f),
            damageLines
        );
        damageLines[0].loop = true;
        damageLines[1].loop = true;
        for (int i = 0; i < 3; i++)
        {
            CreateDamageLine(
                $"TreeCrack_{i}",
                0.025f,
                Color.black,
                damageLines
            );
        }

        for (int i = 2; i < damageLines.Count; i++)
            damageLines[i].enabled = false;
    }

    private void CreateDamageLine(
        string lineName,
        float width,
        Color color,
        List<LineRenderer> list
    )
    {
        GameObject lineObject = new GameObject(lineName);
        lineObject.transform.SetParent(transform, false);
        LineRenderer line = lineObject.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.loop = false;
        line.alignment = LineAlignment.View;
        line.widthMultiplier = width;
        line.numCapVertices = 2;
        line.numCornerVertices = 3;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.sharedMaterial = GetCrackMaterial();
        line.startColor = color;
        line.endColor = color;
        list.Add(line);
    }

    private void RemoveDamageLines()
    {
        for (int i = 0; i < damageLines.Count; i++)
        {
            if (damageLines[i] != null)
                Destroy(damageLines[i].gameObject);
        }
        damageLines.Clear();
    }

    private void DisableOriginalTree()
    {
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            renderer.enabled = false;
        foreach (Collider treeCollider in GetComponentsInChildren<Collider>(true))
            treeCollider.enabled = false;
    }

    private void EnsureVehiclePassThrough()
    {
        if (vehiclePassThrough == null)
        {
            GameObject sensorObject = new GameObject($"{name}_VehiclePassThrough");
            sensorObject.transform.SetPositionAndRotation(transform.position, transform.rotation);
            vehicleSensorCollider = sensorObject.AddComponent<CapsuleCollider>();
            vehiclePassThrough = sensorObject.AddComponent<TreeVehiclePassThrough>();
            vehiclePassThrough.SetSolidColliders(GetComponentsInChildren<Collider>(true));
        }

        vehicleSensorCollider.direction = 1;
        vehicleSensorCollider.isTrigger = true;
        vehicleSensorCollider.center = new Vector3(
            trunkCenter.x,
            (treeBounds.min.y + treeBounds.max.y) * 0.5f,
            trunkCenter.z
        );
        vehicleSensorCollider.radius = Mathf.Max(0.35f, trunkRadius + 1f);
        vehicleSensorCollider.height = Mathf.Max(
            treeBounds.size.y + 1f,
            vehicleSensorCollider.radius * 2f
        );
        vehiclePassThrough.transform.SetPositionAndRotation(
            transform.position,
            transform.rotation
        );
    }

    private void OnDestroy()
    {
        if (vehiclePassThrough != null && vehiclePassThrough.transform.parent == null)
            Destroy(vehiclePassThrough.gameObject);
    }

    private void WarnOnce(string message)
    {
        if (warnedUnreadableMesh)
            return;
        warnedUnreadableMesh = true;
        Debug.LogWarning($"TreeSawFelling: {message}", this);
    }

    private Vector3 ToTreeFrame(Vector3 worldPosition)
    {
        return Quaternion.Inverse(transform.rotation) * (worldPosition - transform.position);
    }

    private Vector3 ToWorldFrame(Vector3 treeFramePosition)
    {
        return transform.position + transform.rotation * treeFramePosition;
    }

    private Vector3 ToTreeLocalFrame(Vector3 treeFramePosition)
    {
        return transform.InverseTransformPoint(ToWorldFrame(treeFramePosition));
    }

    private static Vertex GetVertex(MeshSource source, int index)
    {
        return new Vertex(source.vertices[index], GetUv(source.uvs, index));
    }

    private static Vector2 GetUv(Vector2[] uvs, int index)
    {
        return uvs != null && index < uvs.Length ? uvs[index] : Vector2.zero;
    }

    public static Material[] MakeGradientFadeMaterials(
        Material[] sourceMaterials,
        List<Material> generatedMaterials
    )
    {
        if (sourceMaterials == null)
            return new Material[0];

        Shader fadeShader = GradientFadeShader;
        if (fadeShader == null)
            return (Material[])sourceMaterials.Clone();

        Material[] result = new Material[sourceMaterials.Length];
        for (int i = 0; i < sourceMaterials.Length; i++)
        {
            Material source = sourceMaterials[i];
            Material material = new Material(fadeShader);
            material.name = source != null
                ? $"{source.name}_TreeGradientFade"
                : "TreeGradientFade";
            if (source != null)
            {
                string textureProperty = GetSourceTextureProperty(source);
                if (textureProperty != null)
                {
                    material.SetTexture("_BaseMap", source.GetTexture(textureProperty));
                    material.SetTextureScale(
                        "_BaseMap",
                        source.GetTextureScale(textureProperty)
                    );
                    material.SetTextureOffset(
                        "_BaseMap",
                        source.GetTextureOffset(textureProperty)
                    );
                }

                bool alphaClip = source.HasProperty("_AlphaClip") &&
                                 source.GetFloat("_AlphaClip") > 0.5f;
                alphaClip |= source.IsKeywordEnabled("_ALPHATEST_ON");
                material.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);
                material.SetFloat(
                    "_Cutoff",
                    source.HasProperty("_Cutoff") ? source.GetFloat("_Cutoff") : 0.5f
                );

                bool useColorPalette = source.HasProperty("_Primary_Color") &&
                                       source.HasProperty("_Secondary_Color") &&
                                       source.HasProperty("_Tertiary_Color");
                if (useColorPalette)
                {
                    Color primaryColor = source.GetColor("_Primary_Color");
                    Color secondaryColor = source.GetColor("_Secondary_Color");
                    Color tertiaryColor = source.GetColor("_Tertiary_Color");
                    useColorPalette = primaryColor.r > 0.001f ||
                                      primaryColor.g > 0.001f ||
                                      primaryColor.b > 0.001f ||
                                      secondaryColor.r > 0.001f ||
                                      secondaryColor.g > 0.001f ||
                                      secondaryColor.b > 0.001f ||
                                      tertiaryColor.r > 0.001f ||
                                      tertiaryColor.g > 0.001f ||
                                      tertiaryColor.b > 0.001f;
                    material.SetColor("_Primary_Color", primaryColor);
                    material.SetColor("_Secondary_Color", secondaryColor);
                    material.SetColor("_Tertiary_Color", tertiaryColor);
                }
                material.SetFloat("_UseColorPalette", useColorPalette ? 1f : 0f);

                Color color = source.HasProperty("_BaseColor")
                    ? source.GetColor("_BaseColor")
                    : source.HasProperty("_Color")
                        ? source.GetColor("_Color")
                        : Color.white;
                material.SetColor("_BaseColor", color);
            }

            material.renderQueue = (int)RenderQueue.Transparent;
            generatedMaterials.Add(material);
            result[i] = material;
        }
        return result;
    }

    private static string GetSourceTextureProperty(Material source)
    {
        if (source.HasProperty("_BaseMap") && source.GetTexture("_BaseMap") != null)
            return "_BaseMap";
        if (source.HasProperty("_Albedo") && source.GetTexture("_Albedo") != null)
            return "_Albedo";
        if (source.HasProperty("_BaseColorMap") &&
            source.GetTexture("_BaseColorMap") != null)
            return "_BaseColorMap";
        if (source.HasProperty("_MainTex") && source.GetTexture("_MainTex") != null)
            return "_MainTex";

        return null;
    }

    public static void SetFadeProperties(
        Renderer renderer,
        MaterialPropertyBlock properties,
        float progress,
        float fadeMinY,
        float fadeMaxY,
        float ghostStrength,
        float distortion,
        Transform fadeRoot
    )
    {
        properties.Clear();
        properties.SetFloat(FadeProgressId, progress);
        properties.SetFloat(FadeMinYId, fadeMinY);
        properties.SetFloat(FadeMaxYId, fadeMaxY);
        properties.SetFloat(FadeWidthId, 0.35f);
        properties.SetFloat(CutHeightId, fadeMinY);
        properties.SetVector(FadeRootPositionId, fadeRoot.position);
        properties.SetVector(FadeRootUpId, fadeRoot.up);
        properties.SetFloat(GhostStrengthId, ghostStrength);
        properties.SetFloat(DistortionAmountId, distortion);
        renderer.SetPropertyBlock(properties);
    }

    private static void CopyRendererSettings(Renderer source, Renderer destination)
    {
        if (source == null)
            return;
        destination.shadowCastingMode = source.shadowCastingMode;
        destination.receiveShadows = source.receiveShadows;
        destination.lightProbeUsage = source.lightProbeUsage;
        destination.reflectionProbeUsage = source.reflectionProbeUsage;
        destination.motionVectorGenerationMode = source.motionVectorGenerationMode;
    }

    private static Material GetCrackMaterial()
    {
        if (crackMaterial != null)
            return crackMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");
        if (shader == null)
            return null;

        crackMaterial = new Material(shader);
        Color color = new Color(0.025f, 0.008f, 0.003f, 1f);
        if (crackMaterial.HasProperty("_BaseColor"))
            crackMaterial.SetColor("_BaseColor", color);
        if (crackMaterial.HasProperty("_Color"))
            crackMaterial.SetColor("_Color", color);
        crackMaterial.renderQueue = (int)RenderQueue.Transparent;
        return crackMaterial;
    }

    private void OnValidate()
    {
        secondsToCut = Mathf.Max(0.1f, secondsToCut);
        maximumCutHeightFraction = Mathf.Clamp(maximumCutHeightFraction, 0.05f, 0.45f);
        fadeDelay = Mathf.Max(0f, fadeDelay);
        fadeDuration = Mathf.Max(0.1f, fadeDuration);
        fallImpulse = Mathf.Max(0f, fallImpulse);
    }

    private sealed class MeshSource
    {
        public Mesh mesh;
        public Vector3[] vertices;
        public Vector2[] uvs;
        public Material[] materials;
        public Renderer renderer;
        public int filterIndex;
    }

    private sealed class MeshAssembly
    {
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Vector2> uvs = new List<Vector2>();
        private readonly List<int>[] triangles;

        public MeshAssembly(int submeshCount)
        {
            triangles = new List<int>[Mathf.Max(1, submeshCount)];
            for (int i = 0; i < triangles.Length; i++)
                triangles[i] = new List<int>();
        }

        public void AddPolygon(int submesh, Vertex[] polygon, int polygonCount)
        {
            if (polygon == null || polygonCount < 3)
                return;

            int start = vertices.Count;
            for (int i = 0; i < polygonCount; i++)
            {
                vertices.Add(polygon[i].position);
                uvs.Add(polygon[i].uv);
            }

            List<int> indices = triangles[Mathf.Clamp(submesh, 0, triangles.Length - 1)];
            for (int i = 1; i + 1 < polygonCount; i++)
            {
                indices.Add(start);
                indices.Add(start + i);
                indices.Add(start + i + 1);
            }
        }

        public void AddCap(List<Vector3> loop, int submesh, bool reverseWinding)
        {
            Vector3 center = Vector3.zero;
            for (int i = 0; i < loop.Count; i++)
                center += loop[i];
            center /= loop.Count;

            float signedArea = 0f;
            for (int i = 0; i < loop.Count; i++)
            {
                Vector3 current = loop[i];
                Vector3 next = loop[(i + 1) % loop.Count];
                signedArea += current.x * next.z - next.x * current.z;
            }

            List<int> capTriangles = triangles[Mathf.Clamp(submesh, 0, triangles.Length - 1)];
            for (int i = 0; i < loop.Count; i++)
            {
                int centerIndex = vertices.Count;
                vertices.Add(center);
                uvs.Add(new Vector2(center.x, center.z));
                int firstIndex = vertices.Count;
                vertices.Add(loop[i]);
                uvs.Add(new Vector2(loop[i].x, loop[i].z));
                int secondIndex = vertices.Count;
                vertices.Add(loop[(i + 1) % loop.Count]);
                uvs.Add(new Vector2(loop[(i + 1) % loop.Count].x, loop[(i + 1) % loop.Count].z));

                capTriangles.Add(centerIndex);
                if ((signedArea >= 0f) != reverseWinding)
                {
                    capTriangles.Add(firstIndex);
                    capTriangles.Add(secondIndex);
                }
                else
                {
                    capTriangles.Add(secondIndex);
                    capTriangles.Add(firstIndex);
                }
            }
        }

        public Mesh CreateMesh(string meshName)
        {
            if (vertices.Count < 3)
                return null;

            Mesh mesh = new Mesh
            {
                name = meshName,
                indexFormat = vertices.Count > 65535
                    ? IndexFormat.UInt32
                    : IndexFormat.UInt16
            };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = triangles.Length;
            for (int i = 0; i < triangles.Length; i++)
                mesh.SetTriangles(triangles[i], i, false);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    private struct Vertex
    {
        public Vector3 position;
        public Vector2 uv;

        public Vertex(Vector3 position, Vector2 uv)
        {
            this.position = position;
            this.uv = uv;
        }

        public static Vertex Lerp(Vertex a, Vertex b, float t)
        {
            return new Vertex(
                Vector3.LerpUnclamped(a.position, b.position, t),
                Vector2.LerpUnclamped(a.uv, b.uv, t)
            );
        }
    }

    private struct PlaneSegment
    {
        public Vector3 a;
        public Vector3 b;

        public PlaneSegment(Vector3 a, Vector3 b)
        {
            this.a = a;
            this.b = b;
        }
    }
}
