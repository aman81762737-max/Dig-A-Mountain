using System;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class JackhammerHeldModel : MonoBehaviour
{
    [Header("Mining Contact")]
    public Transform chiselTip;

    [Header("Optional Procedural Part Animation")]
    [Tooltip("Optional: assign a separate visible grip child. Otherwise grip movement is generated automatically from the combined mesh.")]
    public Transform gripSection;
    [Tooltip("Optional: assign a separate visible motor/housing child. Combined meshes are deformed automatically when no part references are assigned.")]
    public Transform mainHousing;
    [Tooltip("Optional: assign a separate lower barrel/guide transform.")]
    public Transform lowerAssembly;
    [Tooltip("Optional: assign a separate visible chisel mesh for reciprocation. Do not assign the ChiselTip marker.")]
    public Transform chiselAssembly;

    private sealed class CombinedMeshState
    {
        public MeshFilter filter;
        public Mesh sourceMesh;
        public Mesh mesh;
        public Vector3[] originalVertices;
        public Vector3[] rootSpaceVertices;
        public Vector3[] animatedVertices;
    }

    private CombinedMeshState[] combinedMeshes =
        Array.Empty<CombinedMeshState>();
    private Transform motionRoot;
    private Vector3 motionAxis;
    private Vector3 axisOrigin;
    private float minimumAxialPosition;
    private float maximumAxialPosition;

    public bool InitializeCombinedMeshMotion(Transform tip)
    {
        motionRoot = transform;
        if (tip == null || tip == motionRoot || !tip.IsChildOf(motionRoot))
            return false;

        motionAxis = motionRoot.InverseTransformDirection(tip.forward);
        if (motionAxis.sqrMagnitude < 0.001f)
            return false;
        motionAxis.Normalize();
        axisOrigin = motionRoot.InverseTransformPoint(tip.position);

        MeshFilter[] filters =
            motionRoot.GetComponentsInChildren<MeshFilter>(true);
        CombinedMeshState[] candidates =
            new CombinedMeshState[filters.Length];
        int candidateCount = 0;
        minimumAxialPosition = float.PositiveInfinity;
        maximumAxialPosition = float.NegativeInfinity;

        for (int filterIndex = 0; filterIndex < filters.Length; filterIndex++)
        {
            MeshFilter filter = filters[filterIndex];
            if (filter == null || filter.sharedMesh == null)
                continue;

            Mesh sourceMesh = filter.sharedMesh;
            if (!sourceMesh.isReadable)
            {
                Debug.LogWarning(
                    "Jackhammer combined-mesh animation requires its source mesh to be Read/Write enabled in the model import settings.",
                    filter);
                continue;
            }

            Mesh mesh = Instantiate(sourceMesh);
            mesh.name = sourceMesh.name + " (Jackhammer Runtime)";
            filter.sharedMesh = mesh;
            Vector3[] vertices = mesh.vertices;
            if (vertices.Length == 0)
            {
                Destroy(mesh);
                filter.sharedMesh = sourceMesh;
                continue;
            }

            Vector3[] rootVertices = new Vector3[vertices.Length];
            for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
            {
                Vector3 rootVertex = motionRoot.InverseTransformPoint(
                    filter.transform.TransformPoint(vertices[vertexIndex]));
                rootVertices[vertexIndex] = rootVertex;
                float axialPosition =
                    Vector3.Dot(rootVertex - axisOrigin, motionAxis);
                minimumAxialPosition =
                    Mathf.Min(minimumAxialPosition, axialPosition);
                maximumAxialPosition =
                    Mathf.Max(maximumAxialPosition, axialPosition);
            }

            candidates[candidateCount++] = new CombinedMeshState
            {
                filter = filter,
                sourceMesh = sourceMesh,
                mesh = mesh,
                originalVertices = vertices,
                rootSpaceVertices = rootVertices,
                animatedVertices = new Vector3[vertices.Length]
            };
        }

        if (candidateCount == 0 ||
            maximumAxialPosition - minimumAxialPosition < 0.01f)
        {
            for (int i = 0; i < candidateCount; i++)
            {
                if (candidates[i].filter != null)
                    candidates[i].filter.sharedMesh = candidates[i].sourceMesh;
                Destroy(candidates[i].mesh);
            }
            combinedMeshes = Array.Empty<CombinedMeshState>();
            return false;
        }

        combinedMeshes = new CombinedMeshState[candidateCount];
        Array.Copy(candidates, combinedMeshes, candidateCount);
        return true;
    }

    public void ApplyCombinedMeshMotion(
        JackhammerData data,
        float phase,
        float intensity,
        float recoilOffset)
    {
        if (data == null || combinedMeshes.Length == 0)
            return;

        float axialLength =
            maximumAxialPosition - minimumAxialPosition;
        if (axialLength < 0.01f)
            return;

        Vector3 vibration = new Vector3(
            Mathf.Sin(phase * 3.1f),
            Mathf.Sin(phase * 4.7f + 0.8f),
            Mathf.Sin(phase * 5.3f + 1.6f));

        for (int meshIndex = 0; meshIndex < combinedMeshes.Length; meshIndex++)
        {
            CombinedMeshState state = combinedMeshes[meshIndex];
            if (state.filter == null || state.mesh == null)
                continue;

            for (int vertexIndex = 0;
                 vertexIndex < state.originalVertices.Length;
                 vertexIndex++)
            {
                Vector3 rootVertex = state.rootSpaceVertices[vertexIndex];
                float axialPosition =
                    Vector3.Dot(rootVertex - axisOrigin, motionAxis);
                float normalizedPosition = Mathf.Clamp01(
                    (axialPosition - minimumAxialPosition) / axialLength);

                float gripWeight =
                    1f - Mathf.SmoothStep(0.08f, 0.28f, normalizedPosition);
                float housingWeight =
                    Mathf.SmoothStep(0.18f, 0.34f, normalizedPosition) *
                    (1f - Mathf.SmoothStep(0.56f, 0.72f, normalizedPosition));
                float lowerWeight =
                    Mathf.SmoothStep(0.56f, 0.72f, normalizedPosition) *
                    (1f - Mathf.SmoothStep(0.8f, 0.91f, normalizedPosition));
                float chiselWeight =
                    Mathf.SmoothStep(0.78f, 0.95f, normalizedPosition);

                float motionScale =
                    gripWeight * data.gripMotionScale +
                    housingWeight * data.mainHousingMotionScale +
                    lowerWeight * data.lowerAssemblyMotionScale +
                    chiselWeight * data.chiselAssemblyMotionScale;

                float pivotPosition =
                    (gripWeight * data.gripMotionScale * 0.15f +
                     housingWeight * data.mainHousingMotionScale * 0.46f +
                     lowerWeight * data.lowerAssemblyMotionScale * 0.75f +
                     chiselWeight * data.chiselAssemblyMotionScale * 0.96f) /
                    Mathf.Max(0.001f, motionScale);
                Vector3 pivot = axisOrigin + motionAxis *
                    Mathf.Lerp(
                        minimumAxialPosition,
                        maximumAxialPosition,
                        pivotPosition);

                float rotationScale =
                    data.vibrationRotation * intensity * motionScale;
                Quaternion rotation = Quaternion.Euler(
                    Mathf.Sin(phase * 4.1f) * rotationScale,
                    Mathf.Sin(phase * 4.7f + 0.5f) * rotationScale,
                    Mathf.Sin(phase * 5.3f + 1f) * rotationScale);

                Vector3 deformedRootVertex =
                    pivot + rotation * (rootVertex - pivot);
                deformedRootVertex +=
                    vibration *
                    data.vibrationPosition *
                    intensity *
                    motionScale;
                deformedRootVertex += motionAxis *
                    (Mathf.Sin(phase * Mathf.PI * 2f) *
                         data.chiselStroke *
                         intensity *
                         chiselWeight *
                         data.chiselAssemblyMotionScale -
                     recoilOffset * motionScale);

                Vector3 worldVertex =
                    motionRoot.TransformPoint(deformedRootVertex);
                state.animatedVertices[vertexIndex] =
                    state.filter.transform.InverseTransformPoint(worldVertex);
            }

            state.mesh.vertices = state.animatedVertices;
            state.mesh.RecalculateBounds();
        }
    }

    private void OnDestroy()
    {
        for (int i = 0; i < combinedMeshes.Length; i++)
        {
            if (combinedMeshes[i] != null &&
                combinedMeshes[i].mesh != null)
            {
                Destroy(combinedMeshes[i].mesh);
            }
        }
    }

    private void OnDrawGizmosSelected()
    {
        if (chiselTip == null)
            return;

        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(chiselTip.position, 0.015f);
        Gizmos.DrawLine(
            chiselTip.position,
            chiselTip.position + chiselTip.forward * 0.15f);
    }
}
