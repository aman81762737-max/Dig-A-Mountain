using UnityEngine;

namespace AlpineGiant
{
    /// <summary>
    /// Minimal free-fly camera for the underground sandbox (WASD + QE, Shift = fast, Esc toggles the mouse cursor).
    /// Works with the new Input System and with the legacy Input Manager (whichever your project uses).
    /// </summary>
    public class VoxelFlyCamera : MonoBehaviour
    {
        public float speed = 22f;
        public float fastMultiplier = 6f;
        public float lookSensitivity = 0.12f;

        float yaw;
        float pitch;
        bool locked;

        void Start()
        {
            Vector3 e = transform.eulerAngles;
            yaw = e.y;
            pitch = e.x > 180f ? e.x - 360f : e.x;
            SetLock(true);
        }

        void OnDisable()
        {
            SetLock(false);
        }

        void SetLock(bool on)
        {
            locked = on;
            Cursor.lockState = on ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !on;
        }

        void Update()
        {
            float lookX = 0f, lookY = 0f, fwd = 0f, right = 0f, up = 0f;
            bool fast = false, esc = false;
#if ENABLE_INPUT_SYSTEM
            UnityEngine.InputSystem.Mouse m = UnityEngine.InputSystem.Mouse.current;
            UnityEngine.InputSystem.Keyboard k = UnityEngine.InputSystem.Keyboard.current;
            if (m == null || k == null) return;
            Vector2 d = m.delta.ReadValue();
            lookX = d.x * lookSensitivity;
            lookY = d.y * lookSensitivity;
            fwd = (k.wKey.isPressed ? 1f : 0f) - (k.sKey.isPressed ? 1f : 0f);
            right = (k.dKey.isPressed ? 1f : 0f) - (k.aKey.isPressed ? 1f : 0f);
            up = (k.eKey.isPressed ? 1f : 0f) - (k.qKey.isPressed ? 1f : 0f);
            fast = k.leftShiftKey.isPressed;
            esc = k.escapeKey.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
            lookX = Input.GetAxis("Mouse X") * lookSensitivity * 20f;
            lookY = Input.GetAxis("Mouse Y") * lookSensitivity * 20f;
            fwd = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            right = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            up = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
            fast = Input.GetKey(KeyCode.LeftShift);
            esc = Input.GetKeyDown(KeyCode.Escape);
#endif
            if (esc) SetLock(!locked);
            if (locked)
            {
                yaw += lookX;
                pitch = Mathf.Clamp(pitch - lookY, -89f, 89f);
                transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
            float s = speed * (fast ? fastMultiplier : 1f) * Time.deltaTime;
            transform.position += (transform.forward * fwd + transform.right * right + Vector3.up * up) * s;
        }
    }
}
