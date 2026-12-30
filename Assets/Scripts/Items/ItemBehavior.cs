using UnityEngine;

namespace DigAMountain.Items
{
    public abstract class ItemBehavior : MonoBehaviour
    {
        protected ToolData itemData;

        public void Initialize(ToolData data)
        {
            itemData = data;
        }

        public abstract void OnEquipped();
        public abstract void OnUnequipped();
        public abstract void OnUse(Vector3 hitPoint, Vector3 hitNormal);
        public abstract bool CanUse();

        protected virtual void Awake()
        {
            // Can be overridden by derived classes
        }

        protected virtual void Update()
        {
            // Can be overridden by derived classes
        }
    }
}
