using UnityEngine;
using DigAMountain.Items;

namespace DigAMountain.Items
{
    public class WeaponBehavior : ItemBehavior
    {
        [Header("Weapon Settings")]
        [SerializeField] private float damage = 25f;
        [SerializeField] private float attackRange = 3f;
        [SerializeField] private float attackCooldown = 0.5f;
        [SerializeField] private AudioClip attackSound;

        private float nextAttackTime;

        public override void OnEquipped()
        {
            Debug.Log($"Equipped weapon: {itemData.displayName}");
        }

        public override void OnUnequipped()
        {
            Debug.Log($"Unequipped weapon: {itemData.displayName}");
        }

        public override void OnUse(Vector3 hitPoint, Vector3 hitNormal)
        {
            if (!CanUse())
                return;

            // Find target at hit point
            Collider[] hits = Physics.OverlapSphere(hitPoint, 0.5f);
            foreach (Collider hit in hits)
            {
                var damageable = hit.GetComponentInParent<IDamageable>();
                if (damageable != null)
                {
                    damageable.TakeDamage(damage, transform.position);
                    break;
                }
            }

            if (attackSound != null)
            {
                AudioSource.PlayClipAtPoint(attackSound, hitPoint);
            }

            nextAttackTime = Time.time + attackCooldown;
        }

        public override bool CanUse()
        {
            return Time.time >= nextAttackTime;
        }
    }
}
