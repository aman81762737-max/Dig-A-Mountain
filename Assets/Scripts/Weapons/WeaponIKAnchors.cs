using UnityEngine;

namespace DigAMountain.Weapons
{
    [System.Serializable]
    public struct FingerChainPose
    {
        public Vector3 bone1;
        public Vector3 bone2;
        public Vector3 bone3;

        public FingerChainPose(Vector3 b1, Vector3 b2, Vector3 b3)
        {
            bone1 = b1;
            bone2 = b2;
            bone3 = b3;
        }
    }

    [System.Serializable]
    public struct HandFingerPose
    {
        public FingerChainPose thumb;
        public FingerChainPose index;
        public FingerChainPose middle;
        public FingerChainPose ring;
        public FingerChainPose pinky;

        public static HandFingerPose Open => new HandFingerPose();
    }

    /// <summary>
    /// Lives on a first-person held weapon prefab. Stores exact IK grip anchors and finger curls
    /// in weapon-local space so any future weapon motion (bob, sway, recoil, ADS, reload) moves
    /// both arms automatically through Unity Animation Rigging.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WeaponIKAnchors : MonoBehaviour
    {
        [Header("Hand IK Targets (weapon-local children)")]
        public bool useRightHandIK = true;
        public Transform rightHandTarget;
        public Transform rightElbowHint;

        public bool useLeftHandIK = true;
        public Transform leftHandTarget;
        public Transform leftElbowHint;

        [Header("Weapon Reference Points")]
        public Transform muzzlePoint;

        [Header("Arms Shoulder Root Offset (in Viewmodel Camera space)")]
        public Vector3 armsRootLocalPosition = new Vector3(0.02f, -0.34f, -0.06f);
        public Vector3 armsRootLocalRotation = new Vector3(0f, 0f, 0f);

        [Header("Finger Pose Offsets (local Euler degrees from FBX rest pose)")]
        public HandFingerPose rightFingers = new HandFingerPose
        {
            thumb = new FingerChainPose(new Vector3(12f, -18f, 22f), new Vector3(18f, 0f, 0f), new Vector3(14f, 0f, 0f)),
            index = new FingerChainPose(new Vector3(32f, 0f, 0f), new Vector3(38f, 0f, 0f), new Vector3(24f, 0f, 0f)),
            middle = new FingerChainPose(new Vector3(72f, 0f, 0f), new Vector3(78f, 0f, 0f), new Vector3(48f, 0f, 0f)),
            ring = new FingerChainPose(new Vector3(76f, 0f, 0f), new Vector3(82f, 0f, 0f), new Vector3(50f, 0f, 0f)),
            pinky = new FingerChainPose(new Vector3(80f, 0f, 0f), new Vector3(84f, 0f, 0f), new Vector3(52f, 0f, 0f))
        };

        public HandFingerPose leftFingers = new HandFingerPose
        {
            thumb = new FingerChainPose(new Vector3(-16f, 18f, -18f), new Vector3(10f, 0f, 0f), new Vector3(10f, 0f, 0f)),
            index = new FingerChainPose(new Vector3(44f, 0f, 0f), new Vector3(42f, 0f, 0f), new Vector3(28f, 0f, 0f)),
            middle = new FingerChainPose(new Vector3(52f, 0f, 0f), new Vector3(48f, 0f, 0f), new Vector3(30f, 0f, 0f)),
            ring = new FingerChainPose(new Vector3(58f, 0f, 0f), new Vector3(52f, 0f, 0f), new Vector3(32f, 0f, 0f)),
            pinky = new FingerChainPose(new Vector3(62f, 0f, 0f), new Vector3(54f, 0f, 0f), new Vector3(34f, 0f, 0f))
        };

        [ContextMenu("Create Missing Anchors")]
        public void CreateMissingAnchors()
        {
            if (rightHandTarget == null) rightHandTarget = GetOrCreateChild("IK_RightHandTarget");
            if (rightElbowHint == null) rightElbowHint = GetOrCreateChild("IK_RightElbowHint");
            if (leftHandTarget == null) leftHandTarget = GetOrCreateChild("IK_LeftHandTarget");
            if (leftElbowHint == null) leftElbowHint = GetOrCreateChild("IK_LeftElbowHint");
            if (muzzlePoint == null) muzzlePoint = GetOrCreateChild("MuzzlePoint");
        }

        private Transform GetOrCreateChild(string childName)
        {
            Transform existing = transform.Find(childName);
            if (existing != null)
                return existing;

            GameObject go = new GameObject(childName);
            go.transform.SetParent(transform, false);
            return go.transform;
        }

        private void OnDrawGizmosSelected()
        {
            DrawAnchorGizmo(rightHandTarget, rightElbowHint, new Color(1f, 0.55f, 0.1f));
            DrawAnchorGizmo(leftHandTarget, leftElbowHint, new Color(0.15f, 0.85f, 1f));

            if (muzzlePoint != null)
            {
                Gizmos.color = new Color(0.35f, 0.9f, 1f);
                Gizmos.DrawWireSphere(muzzlePoint.position, 0.018f);
                Gizmos.DrawLine(muzzlePoint.position, muzzlePoint.position + muzzlePoint.forward * 0.15f);
            }
        }

        private static void DrawAnchorGizmo(Transform target, Transform hint, Color col)
        {
            if (target != null)
            {
                Gizmos.color = col;
                Gizmos.DrawWireSphere(target.position, 0.024f);
                Gizmos.color = Color.red;
                Gizmos.DrawLine(target.position, target.position + target.right * 0.06f);
                Gizmos.color = Color.green;
                Gizmos.DrawLine(target.position, target.position + target.up * 0.06f);
                Gizmos.color = Color.blue;
                Gizmos.DrawLine(target.position, target.position + target.forward * 0.06f);
            }

            if (hint != null)
            {
                Gizmos.color = new Color(col.r, col.g, col.b, 0.7f);
                Gizmos.DrawWireCube(hint.position, Vector3.one * 0.028f);
                if (target != null)
                    Gizmos.DrawLine(target.position, hint.position);
            }
        }
    }
}
