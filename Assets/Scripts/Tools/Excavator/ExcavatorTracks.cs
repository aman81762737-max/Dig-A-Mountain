using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runs the track chains and spins every wheel to match how far each track really moved,
/// so driving, turning on the spot and being blocked all look right.
/// </summary>
[DefaultExecutionOrder(100)]
public class ExcavatorTracks : MonoBehaviour
{
    [Tooltip("Most the chain may visibly move in one frame, in links. Above half a link it looks like it runs backwards.")]
    [Range(0.1f, 0.45f)] public float maxLinksPerFrame = 0.4f;
    public float teleportDistance = 2f;

    public float LeftSpeed => sides.Count > 0 ? sides[0].speed : 0f;
    public float RightSpeed => sides.Count > 1 ? sides[1].speed : 0f;

    class Link { public Transform pivot; public float arc, angle, x; }
    class Wheel { public Transform pivot; public float radius, angle; }

    class Side
    {
        public Transform frame;
        public Vector3 last;
        public float speed, travelled, total, pitch;
        public readonly List<Vector2> path = new List<Vector2>();   // x = forward, y = up
        public readonly List<float> starts = new List<float>();
        public readonly List<Link> links = new List<Link>();
        public readonly List<Wheel> wheels = new List<Wheel>();
    }

    readonly List<Side> sides = new List<Side>();

    public void Build(ExcavatorRig rig)
    {
        sides.Clear();
        foreach (string s in new[] { "L", "R" })
        {
            Side side = BuildSide(rig, s);
            if (side != null) sides.Add(side);
        }
    }

    Side BuildSide(ExcavatorRig rig, string s)
    {
        var links = new List<Transform>();
        while (true)
        {
            Transform link = ExcavatorParts.Find(rig.ModelRoot, "TRACK_LINK_" + s + "_" + links.Count.ToString("00"));
            if (link == null) break;
            links.Add(link);
        }
        int n = links.Count;
        if (n < 8)
        {
            Debug.LogWarning("TitanDiggerTracks: TRACK_LINK_" + s + "_00.. not found.", this);
            return null;
        }

        var centres = new Vector3[n];
        Vector3 middle = Vector3.zero;
        for (int i = 0; i < n; i++)
        {
            centres[i] = ExcavatorParts.BoundsOf(links[i]).center;
            middle += centres[i] / n;
        }

        var side = new Side
        {
            frame = ExcavatorParts.NewPivot("RIG_Track_" + s, links[0].parent, middle, rig.Basis)
        };
        side.last = side.frame.position;

        var local = new Vector3[n];
        var order = new List<int>();
        for (int i = 0; i < n; i++)
        {
            local[i] = side.frame.InverseTransformPoint(centres[i]);
            order.Add(i);
        }
        // Clockwise seen from the side (front on the right), so the top run moves forward.
        order.Sort((a, b) => Mathf.Atan2(local[b].y, local[b].z).CompareTo(Mathf.Atan2(local[a].y, local[a].z)));

        foreach (int i in order) side.path.Add(new Vector2(local[i].z, local[i].y));
        float arc = 0f;
        for (int k = 0; k < n; k++)
        {
            side.starts.Add(arc);
            arc += Vector2.Distance(side.path[k], side.path[(k + 1) % n]);
        }
        side.total = arc;
        side.pitch = arc / n;

        for (int k = 0; k < n; k++)
        {
            int i = order[k];
            Transform pivot = ExcavatorParts.NewPivot("RIG_Link", side.frame, centres[i], rig.Basis, links[i]);
            Vector2 unused;
            float angle;
            Sample(side, side.starts[k], out unused, out angle);
            side.links.Add(new Link { pivot = pivot, arc = side.starts[k], angle = angle, x = local[i].x });
        }

        AddWheel(side, rig, "SPROCKET_" + s);
        AddWheel(side, rig, "IDLER_" + s);
        for (int i = 1; i <= 12; i++)
        {
            AddWheel(side, rig, "ROLLER_" + s + "_" + i);
            AddWheel(side, rig, "CARRIER_ROLLER_" + s + "_" + i);
        }
        return side;
    }

    static void AddWheel(Side side, ExcavatorRig rig, string partName)
    {
        Transform part = ExcavatorParts.Find(rig.ModelRoot, partName);
        if (part == null) return;
        Bounds b = ExcavatorParts.BoundsOf(part);
        if (b.size.y < 0.01f) return;
        Transform pivot = ExcavatorParts.NewPivot("RIG_Spin", side.frame, b.center, rig.Basis, part);
        side.wheels.Add(new Wheel { pivot = pivot, radius = b.size.y * 0.5f });
    }

    // Point and direction on the closed chain path at distance 'arc' (smooth curve through the link spots).
    static void Sample(Side side, float arc, out Vector2 point, out float angle)
    {
        int n = side.path.Count;
        arc = Mathf.Repeat(arc, side.total);
        int k = n - 1;
        for (int i = 1; i < n; i++)
        {
            if (side.starts[i] > arc) { k = i - 1; break; }
        }
        float length = (k == n - 1 ? side.total : side.starts[k + 1]) - side.starts[k];
        float t = length > 0f ? (arc - side.starts[k]) / length : 0f;

        Vector2 a = side.path[(k + n - 1) % n], b = side.path[k];
        Vector2 c = side.path[(k + 1) % n], d = side.path[(k + 2) % n];
        Vector2 u = c - a, v = 2f * a - 5f * b + 4f * c - d, w = 3f * b - a - 3f * c + d;
        point = 0.5f * (2f * b + u * t + v * (t * t) + w * (t * t * t));
        Vector2 tangent = u + v * (2f * t) + w * (3f * t * t);
        angle = Mathf.Atan2(tangent.x, tangent.y) * Mathf.Rad2Deg;
    }

    void LateUpdate()
    {
        float dt = Time.deltaTime;
        foreach (Side side in sides)
        {
            Vector3 moved = side.frame.position - side.last;
            side.last = side.frame.position;
            float distance = moved.magnitude > teleportDistance ? 0f : Vector3.Dot(moved, side.frame.forward);
            side.speed = dt > 0f ? distance / dt : 0f;
            if (Mathf.Abs(distance) < 0.00001f) continue;

            float limit = side.pitch * maxLinksPerFrame;
            distance = Mathf.Clamp(distance, -limit, limit);
            side.travelled = Mathf.Repeat(side.travelled + distance, side.total);

            foreach (Link link in side.links)
            {
                Vector2 p;
                float angle;
                Sample(side, link.arc + side.travelled, out p, out angle);
                link.pivot.localPosition = new Vector3(link.x, p.y, p.x);
                link.pivot.localRotation = Quaternion.AngleAxis(angle - link.angle, Vector3.right);
            }
            foreach (Wheel wheel in side.wheels)
            {
                wheel.angle = Mathf.Repeat(wheel.angle + distance / wheel.radius * Mathf.Rad2Deg, 360f);
                wheel.pivot.localRotation = Quaternion.AngleAxis(wheel.angle, Vector3.right);
            }
        }
    }
}
