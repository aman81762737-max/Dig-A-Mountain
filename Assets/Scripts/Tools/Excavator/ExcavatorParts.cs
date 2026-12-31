using System.Collections.Generic;
using UnityEngine;

/// <summary>Small helpers shared by the Titan Digger scripts.</summary>
public static class ExcavatorParts
{
    public static Transform Find(Transform root, string name)
    {
        if (root == null) return null;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == name) return t;
        return null;
    }

    /// <summary>World bounds of every visible mesh under the given parts.</summary>
    public static Bounds BoundsOf(params Transform[] parts)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Transform part in parts)
        {
            if (part == null) continue;
            foreach (Renderer r in part.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer) continue;
                if (!found) { bounds = r.bounds; found = true; }
                else bounds.Encapsulate(r.bounds);
            }
        }
        if (!found)
            foreach (Transform part in parts)
                if (part != null) { bounds = new Bounds(part.position, Vector3.zero); break; }
        return bounds;
    }

    public static Bounds BoundsOf(List<Transform> parts)
    {
        return BoundsOf(parts.ToArray());
    }

    /// <summary>World-space mesh points. Uses box corners for meshes Unity will not let us read.</summary>
    public static List<Vector3> Points(List<Transform> parts)
    {
        var points = new List<Vector3>();
        foreach (Transform part in parts)
        {
            if (part == null) continue;
            foreach (MeshFilter filter in part.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null) continue;
                Matrix4x4 world = filter.transform.localToWorldMatrix;
                Vector3[] vertices = mesh.isReadable || !Application.isPlaying ? mesh.vertices : null;
                if (vertices != null && vertices.Length > 0)
                {
                    foreach (Vector3 v in vertices) points.Add(world.MultiplyPoint3x4(v));
                    continue;
                }
                Vector3 c = mesh.bounds.center, e = mesh.bounds.extents;
                for (int i = 0; i < 8; i++)
                    points.Add(world.MultiplyPoint3x4(c + new Vector3(
                        (i & 1) == 0 ? -e.x : e.x,
                        (i & 2) == 0 ? -e.y : e.y,
                        (i & 4) == 0 ? -e.z : e.z)));
            }
        }
        if (points.Count == 0)
        {
            Bounds b = BoundsOf(parts);
            points.Add(b.min);
            points.Add(b.max);
        }
        return points;
    }

    /// <summary>Middle of the points reaching furthest along 'direction', pulled back by 'inset'.</summary>
    public static Vector3 EndPoint(List<Vector3> points, Vector3 direction, float band, float inset)
    {
        direction.Normalize();
        float far = float.MinValue;
        foreach (Vector3 p in points) far = Mathf.Max(far, Vector3.Dot(p, direction));

        Bounds tip = new Bounds();
        bool found = false;
        foreach (Vector3 p in points)
        {
            if (Vector3.Dot(p, direction) < far - band) continue;
            if (!found) { tip = new Bounds(p, Vector3.zero); found = true; }
            else tip.Encapsulate(p);
        }
        return tip.center + direction * (far - inset - Vector3.Dot(tip.center, direction));
    }

    /// <summary>How long the points are when measured along 'direction'.</summary>
    public static float Length(List<Vector3> points, Vector3 direction)
    {
        direction.Normalize();
        float min = float.MaxValue, max = float.MinValue;
        foreach (Vector3 p in points)
        {
            float d = Vector3.Dot(p, direction);
            min = Mathf.Min(min, d);
            max = Mathf.Max(max, d);
        }
        return max - min;
    }

    public static float Extent(Bounds b, Vector3 axis)
    {
        return Mathf.Abs(axis.x) * b.size.x + Mathf.Abs(axis.y) * b.size.y + Mathf.Abs(axis.z) * b.size.z;
    }

    /// <summary>Makes an empty pivot and moves the parts under it without shifting them.</summary>
    public static Transform NewPivot(string name, Transform parent, Vector3 position, Quaternion rotation,
        params Transform[] parts)
    {
        Transform pivot = new GameObject(name).transform;
        pivot.SetPositionAndRotation(position, rotation);
        pivot.SetParent(parent, true);
        foreach (Transform part in parts)
            if (part != null) part.SetParent(pivot, true);
        return pivot;
    }
}
