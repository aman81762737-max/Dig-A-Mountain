using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace DigAMountain.Weapons
{
    /// <summary>
    /// Implement on ANY explosive (C4, barrel, landmine, propane tank, etc.) so ANY laser
    /// (Pink beam, Yellow bolt/blast, Blue Lightning beam/overload explosion) triggers it immediately.
    /// </summary>
    public interface ILaserExplosive
    {
        void TriggerByLaser(Vector3 hitPoint, Vector3 hitNormal, LaserFireMode sourceMode);
    }

    /// <summary>
    /// Drop-in component for future explosive prefabs without writing code:
    /// attach it and wire your Detonate/Explode method in OnLaserTriggered.
    /// </summary>
    public sealed class LaserExplosiveHook : MonoBehaviour, ILaserExplosive
    {
        [SerializeField] private bool triggerOnce = true;
        public UnityEvent onLaserTriggered = new UnityEvent();

        private bool triggered;

        public void TriggerByLaser(Vector3 hitPoint, Vector3 hitNormal, LaserFireMode sourceMode)
        {
            if (triggerOnce && triggered)
                return;
            triggered = true;
            onLaserTriggered?.Invoke();
        }
    }

    /// <summary>
    /// Central helper called by all lasers and laser blasts to detonate C4, ILaserExplosive
    /// components, and any future explosives (with chain-reaction radius support).
    /// </summary>
    public static class LaserExplosiveTrigger
    {
        /// <summary>
        /// Triggers any explosive attached to (or parent of) the hit collider.
        /// Returns true if an explosive was triggered.
        /// </summary>
        public static bool TryTriggerCollider(
            Collider hitCol,
            Vector3 hitPoint,
            Vector3 hitNormal,
            LaserFireMode mode)
        {
            if (hitCol == null)
                return false;

            bool triggeredAny = false;

            // 1. Standard extensible interface (any future explosive implementing ILaserExplosive)
            ILaserExplosive[] custom = hitCol.GetComponentsInParent<ILaserExplosive>(true);
            for (int i = 0; i < custom.Length; i++)
            {
                if (custom[i] == null) continue;
                custom[i].TriggerByLaser(hitPoint, hitNormal, mode);
                triggeredAny = true;
            }

            // 2. Existing C4Detonator (in case subclass/prefab wasn't checked via interface)
            C4Detonator c4 = hitCol.GetComponentInParent<C4Detonator>();
            if (c4 != null)
            {
                c4.Detonate();
                triggeredAny = true;
            }

            // 3. Chain-trigger an active Blue Lightning overload early if hit directly by another laser!
            LightningOverloadEffect overload = hitCol.GetComponentInParent<LightningOverloadEffect>();
            if (overload != null)
            {
                overload.BoostCharge(0.75f);
                triggeredAny = true;
            }

            return triggeredAny;
        }

        /// <summary>
        /// Triggers all explosives inside a blast radius (chain reactions for Yellow/Blue explosions!).
        /// </summary>
        public static int TryTriggerInRadius(
            Vector3 center,
            float radius,
            LayerMask layers,
            LaserFireMode mode,
            Component exclude = null)
        {
            if (radius <= 0.05f)
                return 0;

            int count = 0;
            HashSet<Object> seen = new HashSet<Object>();
            Collider[] cols = Physics.OverlapSphere(center, radius, layers, QueryTriggerInteraction.Collide);

            for (int i = 0; i < cols.Length; i++)
            {
                Collider c = cols[i];
                if (c == null) continue;
                if (exclude != null && (c.transform == exclude.transform || c.transform.IsChildOf(exclude.transform)))
                    continue;

                Vector3 closest = c.ClosestPoint(center);
                Vector3 normal = (center - closest).sqrMagnitude > 0.0001f ? (center - closest).normalized : Vector3.up;

                ILaserExplosive[] custom = c.GetComponentsInParent<ILaserExplosive>(true);
                for (int j = 0; j < custom.Length; j++)
                {
                    Object obj = custom[j] as Object;
                    if (custom[j] == null || (obj != null && !seen.Add(obj))) continue;
                    custom[j].TriggerByLaser(closest, normal, mode);
                    count++;
                }

                C4Detonator c4 = c.GetComponentInParent<C4Detonator>();
                if (c4 != null && seen.Add(c4))
                {
                    c4.Detonate();
                    count++;
                }

                LightningOverloadEffect overload = c.GetComponentInParent<LightningOverloadEffect>();
                if (overload != null && (exclude == null || overload != exclude) && seen.Add(overload))
                {
                    overload.BoostCharge(1.2f);
                    count++;
                }
            }

            return count;
        }
    }
}
