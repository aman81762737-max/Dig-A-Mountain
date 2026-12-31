using System.Collections.Generic;
using UnityEngine;

public enum TitanJoint { Boom, Stick, Bucket }

/// <summary>
/// The joints of the Titan Digger. In the imported model the boom, stick and bucket are not
/// children of each other, so this builds a real chain when the game starts:
/// swing > boom > stick > bucket, with hydraulic rams and a working bucket linkage.
/// Right-click the component > "Auto Place Joints", then drag the joint markers if needed.
/// </summary>
public class ExcavatorRig : MonoBehaviour
{
    [Header("Joint markers (made by Auto Place Joints)")]
    public Transform slewPin;
    public Transform boomPin, stickPin, bucketPin;
    public Transform boomRamBase, boomRamEye;
    public Transform stickRamBase, stickRamEye;
    public Transform bucketRamBase, bucketRamEye;
    public Transform rockerPin, linkPin;

    [Header("Angle limits, degrees from the modelled pose (x = lowest, y = highest)")]
    public Vector2 boomLimits = new Vector2(-30f, 30f);
    public Vector2 stickLimits = new Vector2(-40f, 45f);
    public Vector2 bucketLimits = new Vector2(-45f, 75f);

    [Header("Fixes")]
    public bool flipForward;
    public bool invertBoom, invertStick, invertBucket;
    public bool stopRamsAtFullStroke = true;
    public bool armCollidersAreTriggers = true;

    public Transform ModelRoot { get; private set; }
    public float TrackWidth { get; private set; }
    public Vector3 TrackCenterLocal { get; private set; }   // from this object, unscaled
    public Vector3 LocalForward => localForward;
    public Vector3 Forward => transform.TransformDirection(localForward).normalized;
    public Vector3 Up => transform.TransformDirection(localUp).normalized;
    public Vector3 Right => Vector3.Cross(Up, Forward).normalized;
    public Quaternion Basis => Quaternion.LookRotation(Forward, Up);
    public float SlewAngle { get; private set; }

    Vector3 localForward = Vector3.forward;
    Vector3 localUp = Vector3.up;

    Transform slew, boom, stick, bucket, rocker, conrod;
    Quaternion slewRest;
    readonly float[] angles = new float[3];
    readonly List<Ram> boomRams = new List<Ram>();
    Ram stickRam, bucketRam;

    // bucket linkage, in the stick's local space (x right, y up, z forward)
    bool hasLinkage;
    Vector3 pinA, joint, jointRest, pinCInBucket, cRest;
    float rockerLength, linkLength, linkX, bucketRodX;

    class Groups
    {
        public readonly List<Transform> upper = new List<Transform>();
        public readonly List<Transform> boom = new List<Transform>();
        public readonly List<Transform> stick = new List<Transform>();
        public readonly List<Transform> bucket = new List<Transform>();
        public readonly List<Transform> boomBody = new List<Transform>();
        public readonly List<Transform> stickBody = new List<Transform>();
        public readonly List<Transform> boomBarrels = new List<Transform>();
        public readonly List<Transform> boomRods = new List<Transform>();
        public readonly List<Transform> stickBarrel = new List<Transform>();
        public readonly List<Transform> stickRod = new List<Transform>();
        public readonly List<Transform> bucketBarrel = new List<Transform>();
        public readonly List<Transform> bucketRod = new List<Transform>();
        public Transform rocker, link;
    }

    class Ram
    {
        public Transform barrel, rod;
        public Vector3 barrelAxis, rodAxis;
        public float min, max;

        public float Excess
        {
            get
            {
                float length = Vector3.Distance(barrel.position, rod.position);
                return Mathf.Max(0f, Mathf.Max(min - length, length - max));
            }
        }

        public void Aim()
        {
            Point(barrel, rod.position, barrelAxis);
            Point(rod, barrel.position, rodAxis);
        }

        static void Point(Transform piece, Vector3 target, Vector3 restAxis)
        {
            Vector3 now = piece.parent.InverseTransformPoint(target) - piece.localPosition;
            piece.localRotation = Quaternion.FromToRotation(restAxis, now);
        }
    }

    // ------------------------------------------------------------------ reading the model

bool ReadFrame()
{
    // Search the complete hierarchy, including inactive objects.
    Transform hierarchyRoot = transform;
    while (hierarchyRoot.parent != null)
        hierarchyRoot = hierarchyRoot.parent;

    Transform digger = null;
    Transform[] allTransforms =
        hierarchyRoot.GetComponentsInChildren<Transform>(true);

    foreach (Transform candidate in allTransforms)
    {
        if (candidate.name == "TITAN_DIGGER_ROOT")
        {
            digger = candidate;
            break;
        }
    }

    if (digger == null)
    {
        Debug.LogError(
            "ExcavatorRig: Could not find TITAN_DIGGER_ROOT under " +
            hierarchyRoot.name, this);
        return false;
    }

    // The parent is the imported Excavator model container.
    ModelRoot = digger.parent;

    Transform left = ExcavatorParts.Find(digger, "CTRL_LEFT_TRACK");
    Transform right = ExcavatorParts.Find(digger, "CTRL_RIGHT_TRACK");
    Transform bucketMesh = ExcavatorParts.Find(ModelRoot, "BUCKET_ASSEMBLY");

    if (left == null || right == null || bucketMesh == null)
    {
        Debug.LogError(
            "ExcavatorRig: Could not find CTRL_LEFT_TRACK, " +
            "CTRL_RIGHT_TRACK or BUCKET_ASSEMBLY.", this);
        return false;
    }

    Vector3 leftCentre = ExcavatorParts.BoundsOf(left).center;
    Vector3 rightCentre = ExcavatorParts.BoundsOf(right).center;

    Vector3 centre = (leftCentre + rightCentre) * 0.5f;
    Vector3 across = Vector3.ProjectOnPlane(
        rightCentre - leftCentre, Vector3.up);

    Vector3 forward = Vector3.Cross(across, Vector3.up).normalized;

    if (Vector3.Dot(
        forward,
        ExcavatorParts.BoundsOf(bucketMesh).center - centre) < 0f)
    {
        forward = -forward;
    }

    if (flipForward)
        forward = -forward;

    localForward = transform.InverseTransformDirection(forward);
    localUp = transform.InverseTransformDirection(Vector3.up);

    TrackWidth = across.magnitude;

    Rigidbody body = GetComponent<Rigidbody>();
    Transform physicsRoot = body != null ? body.transform : transform;

    TrackCenterLocal = physicsRoot.InverseTransformPoint(centre);

    return true;
}

    // Sorts the flat model into the pieces that move together.
    Groups Sort()
    {
        var g = new Groups();
        var parts = new List<Transform>();
        foreach (Transform child in ModelRoot) parts.Add(child);
        Transform hoseRoot = ExcavatorParts.Find(ModelRoot, "TITAN_DIGGER_ROOT");
        if (hoseRoot != null)
            foreach (Transform child in hoseRoot) parts.Add(child);

        foreach (Transform part in parts)
        {
            string key = part.name;
            if ((key.StartsWith("Node_") || key.StartsWith("_instance_")) && part.childCount > 0)
                key = part.GetChild(0).name;

            if (key == "TITAN_DIGGER" ||
                key == "TITAN_DIGGER_ROOT" ||
                key == "CTRL_TITAN_ROOT" ||
                key == "BUCKET_LINKAGE" ||
                key.StartsWith("RIG_"))
                continue;

            if (key.StartsWith("BOOM_CYL")) (key.Contains("BARREL") ? g.boomBarrels : g.boomRods).Add(part);
            else if (key.StartsWith("STICK_CYL_BARREL")) g.stickBarrel.Add(part);
            else if (key.StartsWith("STICK_CYL_ROD")) g.stickRod.Add(part);
            else if (key.StartsWith("BUCKET_CYL_BARREL")) g.bucketBarrel.Add(part);
            else if (key.StartsWith("BUCKET_CYL_ROD")) g.bucketRod.Add(part);
            else if (key.StartsWith("MAIN_BOOM")) { g.boom.Add(part); g.boomBody.Add(part); }
            else if (key.StartsWith("BOOM_HYDRAULICS") || key.StartsWith("LIGHT_BOOM") ||
                     key == "HOSES_BOOM_STICK" || key == "HOSES_STICK_CYL" || key == "HOSES_BOOM_FOOT")
                g.boom.Add(part);
            else if (key.StartsWith("STICK_ASSEMBLY")) { g.stick.Add(part); g.stickBody.Add(part); }
            else if (key.StartsWith("STICK_HYDRAULICS") || key.StartsWith("LIGHT_BUCKET") ||
                     key == "HOSES_BUCKET_CYL")
                g.stick.Add(part);
            else if (key == "CTRL_BUCKET" || key.StartsWith("BUCKET_ASSEMBLY")) g.bucket.Add(part);
            else g.upper.Add(part);
        }
        g.rocker = ExcavatorParts.Find(ModelRoot, "LINK_ROCKER");
        g.link = ExcavatorParts.Find(ModelRoot, "LINK_CONROD");
        return g;
    }

    // ------------------------------------------------------------------ joint estimates

    [ContextMenu("Auto Place Joints")]
    public void AutoPlaceJoints()
    {
        if (Application.isPlaying || !ReadFrame()) return;
        PlaceJoints(Sort());
#if UNITY_EDITOR
        // Makes sure the positions are saved when the excavator is a prefab.
        UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(this);
        foreach (Transform marker in transform.Find("RIG_JOINTS"))
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
        UnityEditor.EditorUtility.SetDirty(this);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        Debug.Log("TitanDiggerRig: joints placed. Look from the side and drag any marker that is off its pin.", this);
    }

    Vector3 Flat(Vector3 v) => Vector3.ProjectOnPlane(v, Right);

    void RamEnds(List<Transform> barrels, List<Transform> rods, float band, float inset,
        out Vector3 baseEnd, out Vector3 eyeEnd)
    {
        Vector3 axis = Flat(ExcavatorParts.BoundsOf(rods).center - ExcavatorParts.BoundsOf(barrels).center).normalized;
        baseEnd = ExcavatorParts.EndPoint(ExcavatorParts.Points(barrels), -axis, band, inset);
        eyeEnd = ExcavatorParts.EndPoint(ExcavatorParts.Points(rods), axis, band, inset);
    }

    void PlaceJoints(Groups g)
    {
        Vector3 f = Forward;
        List<Vector3> boomPoints = ExcavatorParts.Points(g.boomBody);
        List<Vector3> stickPoints = ExcavatorParts.Points(g.stickBody);
        float size = ExcavatorParts.Length(boomPoints, f);
        float band = size * 0.03f, inset = size * 0.025f;

        Vector3 foot = ExcavatorParts.EndPoint(boomPoints, -f, band, inset);
        Vector3 tip = ExcavatorParts.EndPoint(boomPoints, f, band, inset);
        Vector3 bucketCentre = ExcavatorParts.BoundsOf(g.bucket).center;
        Vector3 wrist = ExcavatorParts.EndPoint(stickPoints, Flat(bucketCentre - tip), band, inset);

        Transform ring = ExcavatorParts.Find(ModelRoot, "SLEWING_ASSEMBLY");
        Vector3 swingCentre = ring != null
            ? ExcavatorParts.BoundsOf(ring).center
            : transform.position + transform.rotation * TrackCenterLocal;

        Vector3 boomBase, boomEye, stickBase, stickEye, bucketBase, bucketEye;
        RamEnds(g.boomBarrels, g.boomRods, band, inset, out boomBase, out boomEye);
        RamEnds(g.stickBarrel, g.stickRod, band, inset, out stickBase, out stickEye);
        RamEnds(g.bucketBarrel, g.bucketRod, band, inset, out bucketBase, out bucketEye);

        Vector3 rockerEnd = bucketEye, linkEnd = wrist;
        if (g.rocker != null)
            rockerEnd = ExcavatorParts.EndPoint(ExcavatorParts.Points(new List<Transform> { g.rocker }),
                Flat(ExcavatorParts.BoundsOf(g.rocker).center - bucketEye), band, inset);
        if (g.link != null)
            linkEnd = ExcavatorParts.EndPoint(ExcavatorParts.Points(new List<Transform> { g.link }),
                Flat(ExcavatorParts.BoundsOf(g.link).center - bucketEye), band, inset);

        Transform holder = transform.Find("RIG_JOINTS");
        if (holder == null)
        {
            holder = new GameObject("RIG_JOINTS").transform;
            holder.SetParent(transform, false);
        }
        slewPin = Marker(holder, "Swing", swingCentre);
        boomPin = Marker(holder, "BoomFoot", foot);
        stickPin = Marker(holder, "StickPin", tip);
        bucketPin = Marker(holder, "BucketPin", wrist);
        boomRamBase = Marker(holder, "BoomRamBase", boomBase);
        boomRamEye = Marker(holder, "BoomRamEye", boomEye);
        stickRamBase = Marker(holder, "StickRamBase", stickBase);
        stickRamEye = Marker(holder, "StickRamEye", stickEye);
        bucketRamBase = Marker(holder, "BucketRamBase", bucketBase);
        bucketRamEye = Marker(holder, "BucketRamEye", bucketEye);
        rockerPin = Marker(holder, "RockerPin", rockerEnd);
        linkPin = Marker(holder, "LinkPin", linkEnd);
    }

    static Transform Marker(Transform holder, string markerName, Vector3 position)
    {
        Transform marker = holder.Find(markerName);
        if (marker == null)
        {
            marker = new GameObject(markerName).transform;
            marker.SetParent(holder, false);
        }
        marker.position = position;
        return marker;
    }

    // ------------------------------------------------------------------ building the chain

    public bool Build()
    {
        if (!ReadFrame()) return false;
        Groups g = Sort();
        foreach (Transform marker in new[]
                 {
                     slewPin, boomPin, stickPin, bucketPin, boomRamBase, boomRamEye,
                     stickRamBase, stickRamEye, bucketRamBase, bucketRamEye, rockerPin, linkPin
                 })
        {
            if (marker == null) { PlaceJoints(g); break; }
        }

        Quaternion basis = Basis;
        Vector3 r = Right;

        slew = ExcavatorParts.NewPivot("RIG_Swing", ModelRoot, slewPin.position, basis);
        boom = ExcavatorParts.NewPivot("RIG_Boom", slew, boomPin.position, basis, g.boom.ToArray());
        stick = ExcavatorParts.NewPivot("RIG_Stick", boom, stickPin.position, basis, g.stick.ToArray());
        bucket = ExcavatorParts.NewPivot("RIG_Bucket", stick, bucketPin.position, basis, g.bucket.ToArray());
        slewRest = slew.localRotation;

        // Only meshes swing with the upper body; helpers such as cameras or ground colliders stay put.
        foreach (Transform part in g.upper)
            if (part.GetComponentInChildren<Renderer>() != null) part.SetParent(slew, true);

        // Left and right boom rams.
        Vector3 middle = ExcavatorParts.BoundsOf(g.boomBarrels).center;
        foreach (float side in new[] { -1f, 1f })
        {
            List<Transform> barrels = g.boomBarrels.FindAll(
                t => Mathf.Sign(Vector3.Dot(ExcavatorParts.BoundsOf(t).center - middle, r)) == side);
            List<Transform> rods = g.boomRods.FindAll(
                t => Mathf.Sign(Vector3.Dot(ExcavatorParts.BoundsOf(t).center - middle, r)) == side);
            if (barrels.Count == 0 || rods.Count == 0) continue;

            Vector3 offset = r * Vector3.Dot(ExcavatorParts.BoundsOf(barrels).center - boomRamBase.position, r);
            boomRams.Add(MakeRam(slew, boom, boomRamBase.position + offset, boomRamEye.position + offset,
                barrels, rods));
        }
        stickRam = MakeRam(boom, stick, stickRamBase.position, stickRamEye.position, g.stickBarrel, g.stickRod);
        bucketRam = MakeRam(stick, stick, bucketRamBase.position, bucketRamEye.position,
            g.bucketBarrel, g.bucketRod);

        // Bucket linkage.
        if (g.rocker != null) rocker = ExcavatorParts.NewPivot("RIG_Rocker", stick, rockerPin.position, basis, g.rocker);
        if (g.link != null) conrod = ExcavatorParts.NewPivot("RIG_Link", stick, bucketRamEye.position, basis, g.link);

        pinA = stick.InverseTransformPoint(rockerPin.position);
        jointRest = stick.InverseTransformPoint(bucketRamEye.position);
        cRest = stick.InverseTransformPoint(linkPin.position);
        pinCInBucket = bucket.InverseTransformPoint(linkPin.position);
        linkX = jointRest.x;
        bucketRodX = bucketRam.rod.localPosition.x;
        pinA.x = jointRest.x = cRest.x = 0f;
        joint = jointRest;
        rockerLength = Vector3.Distance(pinA, jointRest);
        linkLength = Vector3.Distance(jointRest, cRest);
        hasLinkage = rockerLength > 0.01f && linkLength > 0.01f;

        if (armCollidersAreTriggers)
            foreach (Collider c in boom.GetComponentsInChildren<Collider>(true))
                if (!(c is MeshCollider meshCollider) || meshCollider.convex) c.isTrigger = true;

        SolveLinkage();
        AimRams();
        return true;
    }

    Ram MakeRam(Transform barrelParent, Transform rodParent, Vector3 basePos, Vector3 eyePos,
        List<Transform> barrelParts, List<Transform> rodParts)
    {
        Vector3 axis = (eyePos - basePos).normalized;
        float barrelLength = barrelParts.Count > 0 ? ExcavatorParts.Length(ExcavatorParts.Points(barrelParts), axis) : 0f;
        float rodLength = rodParts.Count > 0 ? ExcavatorParts.Length(ExcavatorParts.Points(rodParts), axis) : 0f;
        float rest = Vector3.Distance(basePos, eyePos);

        var ram = new Ram
        {
            barrel = ExcavatorParts.NewPivot("RIG_RamBarrel", barrelParent, basePos, Basis, barrelParts.ToArray()),
            rod = ExcavatorParts.NewPivot("RIG_RamRod", rodParent, eyePos, Basis, rodParts.ToArray()),
            min = Mathf.Min(Mathf.Max(barrelLength, rodLength) * 1.02f, rest * 0.85f),
            max = Mathf.Max((barrelLength + rodLength) * 0.97f, rest * 1.15f)
        };
        ram.barrelAxis = ram.barrel.parent.InverseTransformPoint(eyePos) - ram.barrel.localPosition;
        ram.rodAxis = ram.rod.parent.InverseTransformPoint(basePos) - ram.rod.localPosition;
        return ram;
    }

    // ------------------------------------------------------------------ moving

    public float Angle(TitanJoint j) => angles[(int)j];

    public Vector2 Limits(TitanJoint j) =>
        j == TitanJoint.Boom ? boomLimits : j == TitanJoint.Stick ? stickLimits : bucketLimits;

    /// <summary>Turns a positive joint value (up / out / curl) into a Unity rotation direction.</summary>
    public float Sign(TitanJoint j)
    {
        if (j == TitanJoint.Boom) return invertBoom ? 1f : -1f;
        if (j == TitanJoint.Stick) return invertStick ? 1f : -1f;
        return invertBucket ? -1f : 1f;
    }

    public void Swing(float degrees)
    {
        SlewAngle = Mathf.Repeat(SlewAngle + degrees, 360f);
        slew.localRotation = slewRest * Quaternion.AngleAxis(SlewAngle, Vector3.up);
    }

    /// <summary>Moves one joint. Returns false if an end stop or the linkage blocks it.</summary>
    public bool TryMove(TitanJoint j, float delta)
    {
        int i = (int)j;
        Vector2 limits = Limits(j);
        float old = angles[i];
        float next = Mathf.Clamp(old + delta, limits.x, limits.y);
        if (next == old) return delta == 0f;

        float before = Excess(j);
        angles[i] = next;
        ApplyAngles();
        bool ok = SolveLinkage() && (!stopRamsAtFullStroke || Excess(j) <= before + 0.0001f);
        if (!ok)
        {
            angles[i] = old;
            ApplyAngles();
            SolveLinkage();
        }
        AimRams();
        return ok;
    }

    float Excess(TitanJoint j)
    {
        if (j == TitanJoint.Stick) return stickRam.Excess;
        if (j == TitanJoint.Bucket) return bucketRam.Excess;
        float worst = 0f;
        foreach (Ram ram in boomRams) worst = Mathf.Max(worst, ram.Excess);
        return worst;
    }

    void ApplyAngles()
    {
        boom.localRotation = Quaternion.AngleAxis(angles[0] * Sign(TitanJoint.Boom), Vector3.right);
        stick.localRotation = Quaternion.AngleAxis(angles[1] * Sign(TitanJoint.Stick), Vector3.right);
        bucket.localRotation = Quaternion.AngleAxis(angles[2] * Sign(TitanJoint.Bucket), Vector3.right);
    }

    void AimRams()
    {
        foreach (Ram ram in boomRams) ram.Aim();
        stickRam.Aim();
        bucketRam.Aim();
    }

    // The rocker and the link must still meet for the bucket to be where it is asked to be.
    bool SolveLinkage()
    {
        if (!hasLinkage) return true;
        Vector3 c = stick.InverseTransformPoint(bucket.TransformPoint(pinCInBucket));
        c.x = 0f;
        Vector3 ac = c - pinA;
        float d = ac.magnitude;
        if (d < 0.0001f || d > rockerLength + linkLength || d < Mathf.Abs(rockerLength - linkLength))
            return false;

        float along = (rockerLength * rockerLength - linkLength * linkLength + d * d) / (2f * d);
        float height = Mathf.Sqrt(Mathf.Max(0f, rockerLength * rockerLength - along * along));
        Vector3 mid = pinA + ac * (along / d);
        Vector3 normal = new Vector3(0f, -ac.z, ac.y) / d;
        Vector3 first = mid + normal * height, second = mid - normal * height;
        joint = (first - joint).sqrMagnitude < (second - joint).sqrMagnitude ? first : second;

        if (rocker != null) rocker.localRotation = Turn(jointRest - pinA, joint - pinA);
        if (conrod != null)
        {
            conrod.localPosition = new Vector3(linkX, joint.y, joint.z);
            conrod.localRotation = Turn(cRest - jointRest, c - joint);
        }
        bucketRam.rod.localPosition = new Vector3(bucketRodX, joint.y, joint.z);
        return true;
    }

    static Quaternion Turn(Vector3 from, Vector3 to)
    {
        float a = Mathf.Atan2(from.z, from.y), b = Mathf.Atan2(to.z, to.y);
        return Quaternion.AngleAxis((b - a) * Mathf.Rad2Deg, Vector3.right);
    }

    // ------------------------------------------------------------------ editor drawing

#if UNITY_EDITOR
    void OnDrawGizmos()
    {
        if (Application.isPlaying || Event.current == null || Event.current.type != EventType.Repaint) return;
        if (boomPin == null || stickPin == null || bucketPin == null) return;

        UnityEditor.Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
        float size = Vector3.Distance(boomPin.position, stickPin.position) * 0.025f;
        Draw(Color.yellow, size, slewPin);
        Draw(Color.yellow, size, boomPin, stickPin, bucketPin);
        Draw(Color.cyan, size, boomRamBase, boomRamEye);
        Draw(Color.green, size, stickRamBase, stickRamEye);
        Draw(Color.red, size, bucketRamBase, bucketRamEye);
        Draw(Color.magenta, size, rockerPin, bucketRamEye, linkPin, bucketPin);
    }

    static void Draw(Color color, float size, params Transform[] points)
    {
        UnityEditor.Handles.color = color;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] == null) continue;
            UnityEditor.Handles.SphereHandleCap(0, points[i].position, Quaternion.identity, size, EventType.Repaint);
            UnityEditor.Handles.Label(points[i].position, points[i].name);
            if (i > 0 && points[i - 1] != null)
                UnityEditor.Handles.DrawAAPolyLine(3f, points[i - 1].position, points[i].position);
        }
    }
#endif
}
