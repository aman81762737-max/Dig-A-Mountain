using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Turns the wheels and runs the track chains to match however the vehicle moves.
/// Add one to each vehicle (the rigged FBX object, or a parent holding only that vehicle).
/// No animation clip is needed: each side follows the movement of its own "track" bone,
/// so forward, reverse and turning all work, whatever script or physics moves the vehicle.
/// Works with RockBreaker_Rigged.fbx and SAW_Rigged.fbx.
/// </summary>
[DefaultExecutionOrder(100)] // after the Animator and most movement scripts
public class AutoTracks : MonoBehaviour
{
    [Tooltip("Most the chain may visibly move in one frame, in links. Above half a link it seems to run backwards.")]
    [Range(0.1f, 0.45f)] public float maxLinksPerFrame = 0.4f;

    [Tooltip("A jump longer than this in one frame (metres) is treated as a teleport and ignored.")]
    public float teleportDistance = 2f;

    class Wheel
    {
        public Transform bone;
        public Quaternion restRotation;
        public float radius; // track bone local units
        public float angle;  // degrees
    }

    class Link
    {
        public Transform bone;
        public Quaternion restRotation; // relative to the track bone
        public float restArc;           // distance along the loop at rest
        public float restAngle;         // chain direction at rest, degrees
        public float sideways;
    }

    class Side
    {
        public Transform track;
        public Vector3 lastPosition;
        public Vector3 rear, forward, up, right; // track bone local space
        public float length, radius, loop, pitch, travelled;
        public readonly List<Wheel> wheels = new List<Wheel>();
        public readonly List<Link> links = new List<Link>();

        public void AddWheel(Transform bone, float wheelRadius)
        {
            wheels.Add(new Wheel { bone = bone, restRotation = bone.localRotation, radius = wheelRadius });
        }

        // The chain loop, measured forward along the top run, starting above the sprocket.
        public void PointOnLoop(float arc, out float along, out float height, out float angle)
        {
            arc = Mathf.Repeat(arc, loop);
            float bend = Mathf.PI * radius;
            if (arc < length) // top run
            {
                along = arc; height = radius; angle = 0f;
            }
            else if (arc < length + bend) // around the idler
            {
                float a = (arc - length) / radius;
                along = length + radius * Mathf.Sin(a); height = radius * Mathf.Cos(a); angle = a * Mathf.Rad2Deg;
            }
            else if (arc < 2f * length + bend) // bottom run
            {
                along = length - (arc - length - bend); height = -radius; angle = 180f;
            }
            else // around the sprocket
            {
                float a = Mathf.PI + (arc - 2f * length - bend) / radius;
                along = radius * Mathf.Sin(a); height = radius * Mathf.Cos(a); angle = a * Mathf.Rad2Deg;
            }
        }

        public void Move(float distance)
        {
            travelled = Mathf.Repeat(travelled + distance, loop);

            foreach (Wheel w in wheels)
            {
                w.angle = Mathf.Repeat(w.angle + distance / w.radius * Mathf.Rad2Deg, 360f);
                w.bone.localRotation = Quaternion.AngleAxis(w.angle, right) * w.restRotation;
            }

            foreach (Link l in links)
            {
                PointOnLoop(l.restArc + travelled, out float along, out float height, out float angle);
                Vector3 position = rear + forward * along + up * height + right * l.sideways;
                Quaternion rotation = Quaternion.AngleAxis(angle - l.restAngle, right) * l.restRotation;
                l.bone.SetPositionAndRotation(track.TransformPoint(position), track.rotation * rotation);
            }
        }
    }

    readonly List<Side> sides = new List<Side>();

    void Awake()
    {
        var bones = new Dictionary<string, Transform>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true)) bones[t.name] = t;

        foreach (string s in new[] { "L", "R" })
        {
            Side side = Build(bones, s);
            if (side == null)
            {
                Debug.LogError("AutoTracks: rig bones not found. Use the _Rigged FBX and keep 'Optimize Game Objects' off.", this);
                sides.Clear();
                enabled = false;
                return;
            }
            sides.Add(side);
        }
    }

    static Side Build(Dictionary<string, Transform> bones, string s)
    {
        Transform track, sprocket, idler, wheel1, roller1, bone;
        if (!bones.TryGetValue("track_" + s, out track) ||
            !bones.TryGetValue("sprocket_" + s, out sprocket) ||
            !bones.TryGetValue("idler_" + s, out idler) ||
            !bones.TryGetValue("roadwheel_" + s + "_1", out wheel1) ||
            !bones.TryGetValue("roller_" + s + "_1", out roller1) ||
            !bones.TryGetValue("tracklink_" + s + "_00", out bone))
            return null;

        var side = new Side { track = track, lastPosition = track.position };

        // Read the layout from the bones, so Unity's axis and scale conversion do not matter.
        side.rear = track.InverseTransformPoint(sprocket.position);
        Vector3 front = track.InverseTransformPoint(idler.position);
        side.length = Vector3.Distance(front, side.rear);
        side.forward = (front - side.rear) / side.length;
        Vector3 lowToHigh = track.InverseTransformPoint(roller1.position) - track.InverseTransformPoint(wheel1.position);
        side.up = Vector3.ProjectOnPlane(lowToHigh, side.forward).normalized;
        side.right = Vector3.Cross(side.up, side.forward);

        var chain = new List<Transform>();
        while (bones.TryGetValue("tracklink_" + s + "_" + chain.Count.ToString("00"), out bone)) chain.Add(bone);

        // Chain radius = how far the straight runs sit above and below the wheel centres.
        foreach (Transform t in chain)
        {
            float height = Vector3.Dot(track.InverseTransformPoint(t.position) - side.rear, side.up);
            side.radius = Mathf.Max(side.radius, Mathf.Abs(height));
        }
        side.loop = 2f * side.length + 2f * Mathf.PI * side.radius;
        side.pitch = side.loop / chain.Count;

        for (int k = 0; k < chain.Count; k++)
        {
            float arc = k * side.pitch;
            side.PointOnLoop(arc, out _, out _, out float angle);
            side.links.Add(new Link
            {
                bone = chain[k],
                restRotation = Quaternion.Inverse(track.rotation) * chain[k].rotation,
                restArc = arc,
                restAngle = angle,
                sideways = Vector3.Dot(track.InverseTransformPoint(chain[k].position) - side.rear, side.right)
            });
        }

        // Wheel sizes, in link lengths. SAW has 60 links a side, RockBreaker 64.
        bool saw = chain.Count == 60;
        float roadRadius = (saw ? 1.026f : 1.141f) * side.pitch;
        float rollerRadius = (saw ? 0.724f : 0.841f) * side.pitch;
        float endRadius = 20f * side.pitch / (2f * Mathf.PI); // 10 teeth x 2 links per turn

        side.AddWheel(sprocket, endRadius);
        side.AddWheel(idler, endRadius);
        for (int i = 1; bones.TryGetValue("roadwheel_" + s + "_" + i, out bone); i++) side.AddWheel(bone, roadRadius);
        for (int i = 1; bones.TryGetValue("roller_" + s + "_" + i, out bone); i++) side.AddWheel(bone, rollerRadius);
        return side;
    }

    void OnEnable()
    {
        foreach (Side side in sides) side.lastPosition = side.track.position;
    }

    void LateUpdate()
    {
        foreach (Side side in sides)
        {
            Vector3 moved = side.track.position - side.lastPosition;
            side.lastPosition = side.track.position;

            // How far this track moved along the vehicle's own forward direction.
            float distance = moved.magnitude > teleportDistance
                ? 0f
                : Vector3.Dot(side.track.InverseTransformVector(moved), side.forward);

            float limit = maxLinksPerFrame * side.pitch;
            // Always write the pose, even when still, so an Animator clip cannot override it.
            side.Move(Mathf.Clamp(distance, -limit, limit));
        }
    }
}
