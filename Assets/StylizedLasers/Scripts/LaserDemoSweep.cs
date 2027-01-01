using UnityEngine;

namespace StylizedLasers
{
    /// <summary>
    /// Simple optional showcase script that gently sweeps a laser across walls to demonstrate live raycast clipping.
    /// </summary>
    public class LaserDemoSweep : MonoBehaviour
    {
        public float sweepAngle = 26f;
        public float sweepSpeed = 0.65f;
        private Quaternion _baseRot;

        private void Start()
        {
            _baseRot = transform.localRotation;
        }

        private void Update()
        {
            float yaw = Mathf.Sin(Time.time * sweepSpeed) * sweepAngle;
            transform.localRotation = _baseRot * Quaternion.Euler(0f, yaw, 0f);
        }
    }
}
