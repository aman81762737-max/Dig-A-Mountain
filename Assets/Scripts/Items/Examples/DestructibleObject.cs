using UnityEngine;
using DigAMountain.Items;

namespace DigAMountain.Items
{
    // Example implementation of damageable interface
    public class DestructibleObject : MonoBehaviour, IDamageable
    {
        [SerializeField] private float maxHealth = 100f;
        [SerializeField] private float currentHealth;

        private void Awake()
        {
            currentHealth = maxHealth;
        }

        public void TakeDamage(float damage, Vector3 damageSource)
        {
            currentHealth -= damage;
            Debug.Log($"{name} took {damage} damage. Health: {currentHealth}");

            if (currentHealth <= 0f)
            {
                Die();
            }
        }

        private void Die()
        {
            Debug.Log($"{name} died!");
            Destroy(gameObject);
        }
    }
}
