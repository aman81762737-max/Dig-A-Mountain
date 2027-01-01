using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DigAMountain.Weapons
{
    /// <summary>
    /// Dynamically binds a first-person rigged Arms mesh (Unity Animation Rigging TwoBoneIKConstraints)
    /// to whatever weapon with <see cref="WeaponIKAnchors"/> is currently equipped via
    /// <see cref="CubeMiningController"/>. Handles:
    ///   - Ensuring the URP Viewmodel Overlay Camera stays stacked on MainCamera
    ///   - Ensuring RigBuilder's PlayableGraph is always playing on cold start
    ///   - Same-frame IK target syncing (ExecutionOrder 100, right after weapon pose in Update)
    ///   - Smooth 50% forearm twist distribution onto ForeArmRoll_L / ForeArmRoll_R
    ///   - Deterministic 3-phalanx finger posing (supports ApexV_FPS_Arms and Mixamo naming)
    /// </summary>
    [DefaultExecutionOrder(100)]
    [DisallowMultipleComponent]
    public sealed class FPSArmsRigController : MonoBehaviour
    {
        private struct FingerBones
        {
            public Transform b1, b2, b3;
            public Quaternion r1, r2, r3;

            public void Capture(Transform t1, Transform t2, Transform t3)
            {
                b1 = t1; b2 = t2; b3 = t3;
                if (b1 != null) r1 = b1.localRotation;
                if (b2 != null) r2 = b2.localRotation;
                if (b3 != null) r3 = b3.localRotation;
            }

            public void Apply(FingerChainPose pose, float blend)
            {
                if (b1 != null) b1.localRotation = r1 * Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(pose.bone1), blend);
                if (b2 != null) b2.localRotation = r2 * Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(pose.bone2), blend);
                if (b3 != null) b3.localRotation = r3 * Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(pose.bone3), blend);
            }
        }

        [Header("Core References")]
        [SerializeField] private CubeMiningController miningController;
        [SerializeField] private RigBuilder rigBuilder;
        [SerializeField] private Rig weaponIKRig;
        [SerializeField] private TwoBoneIKConstraint leftArmIK;
        [SerializeField] private TwoBoneIKConstraint rightArmIK;
        [SerializeField] private Renderer armsRenderer;

        [Header("Optional Forearm Roll Twist Bones (anti-candy-wrapper)")]
        [SerializeField] private Transform leftForeArmRoll;
        [SerializeField] private Transform rightForeArmRoll;
        [SerializeField] private Transform leftHandBone;
        [SerializeField] private Transform rightHandBone;
        [SerializeField, Range(0f, 1f)] private float forearmTwistRatio = 0.5f;

        [Header("Rig Target Transforms (children of WeaponIKRig)")]
        [SerializeField] private Transform leftHandTargetProxy;
        [SerializeField] private Transform leftElbowHintProxy;
        [SerializeField] private Transform rightHandTargetProxy;
        [SerializeField] private Transform rightElbowHintProxy;

        [Header("Dynamic Viewmodel Layer")]
        [SerializeField] private string viewmodelLayerName = "Viewmodel";
        [SerializeField] private bool hideArmsWhenUnarmed = true;
        [SerializeField] private bool disableArmShadows = true;

        private WeaponIKAnchors activeAnchors;
        private int viewmodelLayer = -1;
        private bool bonesCached;
        private Quaternion lRollRest = Quaternion.identity;
        private Quaternion rRollRest = Quaternion.identity;
        private FingerBones lThumb, lIndex, lMiddle, lRing, lPinky;
        private FingerBones rThumb, rIndex, rMiddle, rRing, rPinky;

        public WeaponIKAnchors ActiveAnchors => activeAnchors;
        public bool HasBoundWeapon => activeAnchors != null;

        private void Awake()
        {
            viewmodelLayer = LayerMask.NameToLayer(viewmodelLayerName);
            if (armsRenderer == null)
                armsRenderer = GetComponentInChildren<SkinnedMeshRenderer>(true);

            if (disableArmShadows && armsRenderer != null)
                armsRenderer.shadowCastingMode = ShadowCastingMode.Off;

            if (viewmodelLayer >= 0)
                SetLayerRecursively(transform, viewmodelLayer);

            CacheBones();
            EnsureViewmodelOverlayInStack();

            if (miningController == null)
                miningController = FindAnyObjectByType<CubeMiningController>();

            ApplyUnarmedState();
        }

        private void Start()
        {
            EnsureRigGraphPlaying();
            if (miningController != null && miningController.HeldToolTransform != null && activeAnchors == null)
                HandleToolEquipped(miningController.HeldToolTransform.gameObject, miningController.EquippedTool);
        }

        private void OnEnable()
        {
            if (miningController == null)
                miningController = FindAnyObjectByType<CubeMiningController>();

            if (miningController != null)
            {
                miningController.OnToolEquipped += HandleToolEquipped;
                miningController.OnToolDropped += HandleToolDropped;

                if (miningController.HeldToolTransform != null)
                    HandleToolEquipped(miningController.HeldToolTransform.gameObject, miningController.EquippedTool);
            }
        }

        private void OnDisable()
        {
            if (miningController != null)
            {
                miningController.OnToolEquipped -= HandleToolEquipped;
                miningController.OnToolDropped -= HandleToolDropped;
            }
        }

        private void EnsureViewmodelOverlayInStack()
        {
            Transform parent = transform.parent;
            if (parent == null)
                return;

            Camera baseCam = parent.GetComponent<Camera>();
            if (baseCam == null)
                return;

            UniversalAdditionalCameraData baseData = baseCam.GetComponent<UniversalAdditionalCameraData>();
            if (baseData == null)
                return;

            Transform vmT = parent.Find("ViewmodelCamera");
            if (vmT == null)
                return;

            Camera vmCam = vmT.GetComponent<Camera>();
            if (vmCam != null && !baseData.cameraStack.Contains(vmCam))
                baseData.cameraStack.Add(vmCam);
        }

        private void EnsureRigGraphPlaying()
        {
            if (rigBuilder == null)
                return;

            if (!rigBuilder.graph.IsValid())
                rigBuilder.Build();

            if (rigBuilder.graph.IsValid() && !rigBuilder.graph.IsPlaying())
                rigBuilder.graph.Play();
        }

        private void HandleToolEquipped(GameObject heldObj, ToolData toolData)
        {
            if (heldObj == null)
            {
                UnbindWeapon();
                return;
            }

            WeaponIKAnchors anchors = heldObj.GetComponentInChildren<WeaponIKAnchors>(true);
            if (anchors == null)
            {
                UnbindWeapon();
                return;
            }

            if (viewmodelLayer >= 0)
                SetLayerRecursively(heldObj.transform, viewmodelLayer);

            BindWeapon(anchors);
        }

        private void HandleToolDropped()
        {
            UnbindWeapon();
        }

        public void BindWeapon(WeaponIKAnchors anchors)
        {
            activeAnchors = anchors;
            if (activeAnchors == null)
            {
                ApplyUnarmedState();
                return;
            }

            EnsureRigGraphPlaying();
            transform.localPosition = activeAnchors.armsRootLocalPosition;
            transform.localRotation = Quaternion.Euler(activeAnchors.armsRootLocalRotation);

            if (armsRenderer != null)
                armsRenderer.enabled = true;

            SyncIKTargets();
            SetRigWeights();
            ApplyFingerPoses();
        }

        public void UnbindWeapon()
        {
            activeAnchors = null;
            ApplyUnarmedState();
        }

        private void ApplyUnarmedState()
        {
            if (leftArmIK != null) leftArmIK.weight = 0f;
            if (rightArmIK != null) rightArmIK.weight = 0f;
            if (weaponIKRig != null) weaponIKRig.weight = 0f;
            if (hideArmsWhenUnarmed && armsRenderer != null)
                armsRenderer.enabled = false;
        }

        private void SetRigWeights()
        {
            if (leftArmIK != null)
                leftArmIK.weight = activeAnchors.useLeftHandIK && activeAnchors.leftHandTarget != null ? 1f : 0f;
            if (rightArmIK != null)
                rightArmIK.weight = activeAnchors.useRightHandIK && activeAnchors.rightHandTarget != null ? 1f : 0f;
            if (weaponIKRig != null)
                weaponIKRig.weight = 1f;
        }

        private void Update()
        {
            if (activeAnchors == null)
                return;

            EnsureRigGraphPlaying();
            transform.localPosition = activeAnchors.armsRootLocalPosition;
            transform.localRotation = Quaternion.Euler(activeAnchors.armsRootLocalRotation);

            SyncIKTargets();
            SetRigWeights();
        }

        private void LateUpdate()
        {
            if (activeAnchors == null)
                return;

            ApplyForearmTwist();
            ApplyFingerPoses();
        }

        private void SyncIKTargets()
        {
            if (activeAnchors.leftHandTarget != null && leftHandTargetProxy != null)
                leftHandTargetProxy.SetPositionAndRotation(activeAnchors.leftHandTarget.position, activeAnchors.leftHandTarget.rotation);
            if (activeAnchors.leftElbowHint != null && leftElbowHintProxy != null)
                leftElbowHintProxy.SetPositionAndRotation(activeAnchors.leftElbowHint.position, activeAnchors.leftElbowHint.rotation);

            if (activeAnchors.rightHandTarget != null && rightHandTargetProxy != null)
                rightHandTargetProxy.SetPositionAndRotation(activeAnchors.rightHandTarget.position, activeAnchors.rightHandTarget.rotation);
            if (activeAnchors.rightElbowHint != null && rightElbowHintProxy != null)
                rightElbowHintProxy.SetPositionAndRotation(activeAnchors.rightElbowHint.position, activeAnchors.rightElbowHint.rotation);
        }

        private void ApplyForearmTwist()
        {
            if (forearmTwistRatio <= 0.001f)
                return;

            DistributeTwist(leftForeArmRoll, leftHandBone, lRollRest);
            DistributeTwist(rightForeArmRoll, rightHandBone, rRollRest);
        }

        private void DistributeTwist(Transform rollBone, Transform handBone, Quaternion rollRest)
        {
            if (rollBone == null || handBone == null)
                return;

            // Preserve world hand rotation while sharing pure forearm-axis (local Y) twist via swing-twist decomposition!
            Quaternion handWorld = handBone.rotation;
            rollBone.localRotation = rollRest;
            Quaternion qRel = Quaternion.Inverse(rollBone.rotation) * handWorld;
            // Swing-twist around local Y axis (arm bone direction on Mixamo & ApexV rigs) — gimbal-free!
            Vector3 twistAxis = new Vector3(0f, qRel.y, 0f);
            float mag = twistAxis.magnitude;
            Quaternion twistQ;
            if (mag > 1e-5f)
            {
                twistQ = new Quaternion(0f, qRel.y, 0f, qRel.w);
                float norm = Mathf.Sqrt(twistQ.y * twistQ.y + twistQ.w * twistQ.w);
                twistQ.y /= norm;
                twistQ.w /= norm;
                if (twistQ.w < 0f) { twistQ.y = -twistQ.y; twistQ.w = -twistQ.w; }
            }
            else
            {
                twistQ = Quaternion.identity;
            }
            rollBone.localRotation = rollRest * Quaternion.Slerp(Quaternion.identity, twistQ, forearmTwistRatio);
            handBone.rotation = handWorld;
        }

        private void ApplyFingerPoses()
        {
            if (!bonesCached)
                CacheBones();

            if (activeAnchors.useLeftHandIK)
            {
                lThumb.Apply(activeAnchors.leftFingers.thumb, 1f);
                lIndex.Apply(activeAnchors.leftFingers.index, 1f);
                lMiddle.Apply(activeAnchors.leftFingers.middle, 1f);
                lRing.Apply(activeAnchors.leftFingers.ring, 1f);
                lPinky.Apply(activeAnchors.leftFingers.pinky, 1f);
            }

            if (activeAnchors.useRightHandIK)
            {
                rThumb.Apply(activeAnchors.rightFingers.thumb, 1f);
                rIndex.Apply(activeAnchors.rightFingers.index, 1f);
                rMiddle.Apply(activeAnchors.rightFingers.middle, 1f);
                rRing.Apply(activeAnchors.rightFingers.ring, 1f);
                rPinky.Apply(activeAnchors.rightFingers.pinky, 1f);
            }
        }

        private void CacheBones()
        {
            Transform[] all = GetComponentsInChildren<Transform>(true);
            Transform FindAny(params string[] names)
            {
                for (int n = 0; n < names.Length; n++)
                {
                    string target = names[n];
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i].name == target || all[i].name.EndsWith(target))
                            return all[i];
                    }
                }
                return null;
            }

            if (leftForeArmRoll == null) leftForeArmRoll = FindAny("LeftForeArmRoll", "ForeArmRoll_L");
            if (rightForeArmRoll == null) rightForeArmRoll = FindAny("RightForeArmRoll", "ForeArmRoll_R");
            if (leftHandBone == null) leftHandBone = FindAny("Hand_L", "LeftHand");
            if (rightHandBone == null) rightHandBone = FindAny("Hand_R", "RightHand");
            if (leftForeArmRoll != null) lRollRest = leftForeArmRoll.localRotation;
            if (rightForeArmRoll != null) rRollRest = rightForeArmRoll.localRotation;

            lThumb.Capture(FindAny("Thumb_L_1", "LeftHandThumb1"), FindAny("Thumb_L_2", "LeftHandThumb2"), FindAny("Thumb_L_3", "LeftHandThumb3"));
            lIndex.Capture(FindAny("Index_L_1", "LeftHandIndex1"), FindAny("Index_L_2", "LeftHandIndex2"), FindAny("Index_L_3", "LeftHandIndex3"));
            lMiddle.Capture(FindAny("Middle_L_1", "LeftHandMiddle1"), FindAny("Middle_L_2", "LeftHandMiddle2"), FindAny("Middle_L_3", "LeftHandMiddle3"));
            lRing.Capture(FindAny("Ring_L_1", "LeftHandRing1"), FindAny("Ring_L_2", "LeftHandRing2"), FindAny("Ring_L_3", "LeftHandRing3"));
            lPinky.Capture(FindAny("Pinky_L_1", "LeftHandPinky1"), FindAny("Pinky_L_2", "LeftHandPinky2"), FindAny("Pinky_L_3", "LeftHandPinky3"));

            rThumb.Capture(FindAny("Thumb_R_1", "RightHandThumb1"), FindAny("Thumb_R_2", "RightHandThumb2"), FindAny("Thumb_R_3", "RightHandThumb3"));
            rIndex.Capture(FindAny("Index_R_1", "RightHandIndex1"), FindAny("Index_R_2", "RightHandIndex2"), FindAny("Index_R_3", "RightHandIndex3"));
            rMiddle.Capture(FindAny("Middle_R_1", "RightHandMiddle1"), FindAny("Middle_R_2", "RightHandMiddle2"), FindAny("Middle_R_3", "RightHandMiddle3"));
            rRing.Capture(FindAny("Ring_R_1", "RightHandRing1"), FindAny("Ring_R_2", "RightHandRing2"), FindAny("Ring_R_3", "RightHandRing3"));
            rPinky.Capture(FindAny("Pinky_R_1", "RightHandPinky1"), FindAny("Pinky_R_2", "RightHandPinky2"), FindAny("Pinky_R_3", "RightHandPinky3"));

            bonesCached = true;
        }

        private static void SetLayerRecursively(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            for (int i = 0; i < root.childCount; i++)
                SetLayerRecursively(root.GetChild(i), layer);
        }
    }
}
