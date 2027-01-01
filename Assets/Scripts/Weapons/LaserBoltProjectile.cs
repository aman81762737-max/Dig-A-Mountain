using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace DigAMountain.Weapons
{
    /// <summary>
    /// Fast glowing yellow-orange laser projectile fired like a bullet (NOT a continuous beam)
    /// when shooting the Yellow Blast Laser mode. Swept raycast prevents tunneling.
    /// </summary>
    public sealed class LaserBoltProjectile : MonoBehaviour
    {
        private Vector3 velocity;
        private float maxDistance;
        private float traveled;
        private LayerMask hitLayers;
        private Action<RaycastHit> onImpact;
        private bool impacted;
        private static Material boltCoreMat;
        private static Material boltGlowMat;

        public static LaserBoltProjectile Spawn(
            Vector3 startPos,
            Vector3 direction,
            float speed,
            float maxDist,
            LayerMask layers,
            Action<RaycastHit> impactCallback)
        {
            GameObject go = new GameObject("YellowLaserBolt");
            go.layer = 0;
            go.transform.position = startPos;
            Vector3 dir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
            go.transform.rotation = Quaternion.LookRotation(dir);

            BuildVisuals(go.transform);

            LaserBoltProjectile proj = go.AddComponent<LaserBoltProjectile>();
            proj.velocity = dir * Mathf.Max(10f, speed);
            proj.maxDistance = Mathf.Max(1f, maxDist);
            proj.hitLayers = layers;
            proj.onImpact = impactCallback;
            return proj;
        }

        public static void SpawnMuzzleFlash(Vector3 pos, float duration)
        {
            EnsureMaterials();
            GameObject flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flash.name = "YellowMuzzleFlash";
            flash.transform.position = pos;
            flash.transform.localScale = Vector3.one * 0.065f;
            Collider c = flash.GetComponent<Collider>();
            if (c != null) Destroy(c);
            MeshRenderer mr = flash.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sharedMaterial = boltCoreMat;

            Light l = flash.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1.0f, 0.78f, 0.25f);
            l.range = 4.0f;
            l.intensity = 3.2f;

            Destroy(flash, Mathf.Max(0.04f, duration));
        }

        private static void BuildVisuals(Transform root)
        {
            EnsureMaterials();

            // Inner white-yellow blazing needle core
            GameObject core = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            core.name = "BoltCore";
            core.transform.SetParent(root, false);
            core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            core.transform.localScale = new Vector3(0.045f, 0.36f, 0.045f);
            Collider cc = core.GetComponent<Collider>();
            if (cc != null) Destroy(cc);
            MeshRenderer cmr = core.GetComponent<MeshRenderer>();
            cmr.shadowCastingMode = ShadowCastingMode.Off;
            cmr.receiveShadows = false;
            cmr.sharedMaterial = boltCoreMat;

            // Outer warm amber-orange elongated energy halo
            GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            glow.name = "BoltGlow";
            glow.transform.SetParent(root, false);
            glow.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            glow.transform.localScale = new Vector3(0.11f, 0.52f, 0.11f);
            Collider gc = glow.GetComponent<Collider>();
            if (gc != null) Destroy(gc);
            MeshRenderer gmr = glow.GetComponent<MeshRenderer>();
            gmr.shadowCastingMode = ShadowCastingMode.Off;
            gmr.receiveShadows = false;
            gmr.sharedMaterial = boltGlowMat;

            // Small dynamic warm light following the bolt
            GameObject lg = new GameObject("BoltLight");
            lg.transform.SetParent(root, false);
            Light l = lg.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1.0f, 0.72f, 0.22f);
            l.range = 4.5f;
            l.intensity = 2.6f;

            // Short crisp fiery spark trail
            TrailRenderer tr = root.gameObject.AddComponent<TrailRenderer>();
            tr.time = 0.09f;
            tr.startWidth = 0.095f;
            tr.endWidth = 0.005f;
            tr.numCapVertices = 2;
            tr.shadowCastingMode = ShadowCastingMode.Off;
            tr.receiveShadows = false;
            tr.sharedMaterial = boltGlowMat;
            tr.startColor = new Color(1.0f, 0.8f, 0.25f, 0.9f);
            tr.endColor = new Color(1.0f, 0.35f, 0.02f, 0f);
        }

        private static void EnsureMaterials()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) unlit = Shader.Find("Sprites/Default");

            if (boltCoreMat == null)
            {
                boltCoreMat = new Material(unlit);
                boltCoreMat.name = "YellowBoltCoreMat";
                if (boltCoreMat.HasProperty("_BaseColor"))
                    boltCoreMat.SetColor("_BaseColor", new Color(4.5f, 3.8f, 1.4f, 1f));
                boltCoreMat.renderQueue = (int)RenderQueue.Transparent + 12;
            }

            if (boltGlowMat == null)
            {
                boltGlowMat = new Material(unlit);
                boltGlowMat.name = "YellowBoltGlowMat";
                if (boltGlowMat.HasProperty("_BaseColor"))
                    boltGlowMat.SetColor("_BaseColor", new Color(3.2f, 1.3f, 0.12f, 0.78f));
                if (boltGlowMat.HasProperty("_Surface"))
                    boltGlowMat.SetFloat("_Surface", 1f);
                if (boltGlowMat.HasProperty("_SrcBlend"))
                    boltGlowMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                if (boltGlowMat.HasProperty("_DstBlend"))
                    boltGlowMat.SetFloat("_DstBlend", (float)BlendMode.One);
                if (boltGlowMat.HasProperty("_ZWrite"))
                    boltGlowMat.SetFloat("_ZWrite", 0f);
                boltGlowMat.renderQueue = (int)RenderQueue.Transparent + 11;
            }
        }

        private void Update()
        {
            if (impacted) return;

            float step = velocity.magnitude * Time.deltaTime;
            Vector3 dir = velocity.normalized;

            if (Physics.Raycast(transform.position, dir, out RaycastHit hit, step, hitLayers, QueryTriggerInteraction.Ignore))
            {
                impacted = true;
                transform.position = hit.point;
                onImpact?.Invoke(hit);
                Destroy(gameObject);
                return;
            }

            transform.position += dir * step;
            traveled += step;
            if (traveled >= maxDistance)
                Destroy(gameObject);
        }
    }
}
