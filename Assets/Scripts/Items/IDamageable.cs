using UnityEngine;

namespace DigAMountain.Items
{
    public interface IDamageable
    {
        void TakeDamage(float damage, Vector3 damageSource);
    }
}
