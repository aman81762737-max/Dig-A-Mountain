using UnityEngine;

namespace AlpineGiant
{
    /// <summary>Scrolls the streak texture of a waterfall ribbon downwards.</summary>
    public class WaterfallScroll : MonoBehaviour
    {
        public float speed = 1.1f;
        Renderer rend;
        Material mat;
        float offset;

        void Start()
        {
            rend = GetComponent<Renderer>();
            if (rend != null) mat = rend.material;   // instance, so the shared asset is never modified
        }

        void Update()
        {
            if (mat == null) return;
            offset -= speed * Time.deltaTime;
            Vector2 o = new Vector2(0f, offset);
            if (mat.HasProperty("_BaseMap")) mat.SetTextureOffset("_BaseMap", o);
            else mat.mainTextureOffset = o;
        }

        void OnDestroy()
        {
            if (mat != null) Destroy(mat);
        }
    }
}
