using UnityEngine;
using DigAMountain.Items;

namespace DigAMountain.Items
{
    public class ConsumableBehavior : ItemBehavior
    {
        [Header("Consumable Settings")]
        [SerializeField] private float healAmount = 50f;
        [SerializeField] private float consumeTime = 2f;

        private bool isConsuming;
        private float consumeTimer;

        public override void OnEquipped()
        {
            Debug.Log($"Equipped consumable: {itemData.displayName}");
            isConsuming = false;
            consumeTimer = 0f;
        }

        public override void OnUnequipped()
        {
            Debug.Log($"Unequipped consumable: {itemData.displayName}");
            isConsuming = false;
        }

        public override void OnUse(Vector3 hitPoint, Vector3 hitNormal)
        {
            if (!CanUse() || isConsuming)
                return;

            isConsuming = true;
            consumeTimer = 0f;
            StartCoroutine(ConsumeRoutine());
        }

        private System.Collections.IEnumerator ConsumeRoutine()
        {
            while (consumeTimer < consumeTime)
            {
                consumeTimer += Time.deltaTime;
                yield return null;
            }

            // Apply effect (example: heal player)
            ApplyEffect();
            isConsuming = false;
        }

        private void ApplyEffect()
        {
            // Example: Heal player if they have health system
            var health = FindFirstObjectByType<MonoBehaviour>();
            if (health != null)
            {
                var healMethod = health.GetType().GetMethod("Heal");
                if (healMethod != null)
                {
                    healMethod.Invoke(health, new object[] { healAmount });
                }
            }

            Debug.Log($"Consumed {itemData.displayName} for {healAmount} health");
        }

        public override bool CanUse()
        {
            return !isConsuming;
        }
    }
}
