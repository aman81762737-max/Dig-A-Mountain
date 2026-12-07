using UnityEngine;

[DisallowMultipleComponent]
public class VehicleCameraMount : MonoBehaviour
{
    [SerializeField] private Camera vehicleCamera;

    [Header("Automatic Exit Search")]
    [SerializeField, Min(0.5f)] private float autoExitSearchRadius = 6f;
    [SerializeField, Min(0.1f)] private float autoExitSearchStep = 0.5f;

    private MountRockbreaker occupant;
    private int occupiedFrame;
    private CursorLockMode previousCursorLockState;
    private bool previousCursorVisibility;
    private bool hasSavedCursorState;

    public bool IsOccupied => occupant != null;
    internal Camera VehicleCamera => vehicleCamera;
    internal float AutoExitSearchRadius => autoExitSearchRadius;
    internal float AutoExitSearchStep => autoExitSearchStep;

    private void Awake()
    {
        if (vehicleCamera == null)
            vehicleCamera = GetComponentInChildren<Camera>(true);

        if (vehicleCamera == null)
            vehicleCamera = FindControllerCamera();

        if (vehicleCamera == null)
        {
            Debug.LogError(
                "VehicleCameraMount: Assign this vehicle's Camera, add it as a child, or link its VehicleCameraController to this vehicle's controller.",
                this
            );
            return;
        }

        vehicleCamera.enabled = false;
    }

    private Camera FindControllerCamera()
    {
        RockbreakerController vehicleController =
            GetComponentInParent<RockbreakerController>();
        if (vehicleController == null)
            vehicleController = GetComponentInChildren<RockbreakerController>(true);

        SawVehicleController sawVehicleController =
            GetComponentInParent<SawVehicleController>();
        if (sawVehicleController == null)
            sawVehicleController = GetComponentInChildren<SawVehicleController>(true);

        if (vehicleController == null && sawVehicleController == null)
            return null;

        VehicleCameraController[] cameraControllers =
            FindObjectsByType<VehicleCameraController>();

        for (int i = 0; i < cameraControllers.Length; i++)
        {
            VehicleCameraController cameraController = cameraControllers[i];
            if (cameraController != null &&
                ((vehicleController != null &&
                  cameraController.VehicleController == vehicleController) ||
                 (sawVehicleController != null &&
                  cameraController.SawVehicleController == sawVehicleController)))
            {
                return cameraController.GetComponent<Camera>();
            }
        }

        return null;
    }

    private void Update()
    {
        if (occupant == null || Time.frameCount == occupiedFrame)
            return;

        if (MountRockbreaker.WasVehicleTogglePressedThisFrame())
            occupant.ExitVehicle(this);
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus && occupant != null)
            LockCursorForDriving();
    }

    internal bool TryOccupy(MountRockbreaker player)
    {
        if (player == null || vehicleCamera == null || !vehicleCamera.gameObject.activeInHierarchy)
        {
            Debug.LogError(
                "VehicleCameraMount: Assign an active vehicle Camera before entering.",
                this
            );
            return false;
        }

        if (occupant != null && occupant != player)
            return false;

        previousCursorLockState = Cursor.lockState;
        previousCursorVisibility = Cursor.visible;
        hasSavedCursorState = true;
        occupant = player;
        occupiedFrame = Time.frameCount;
        vehicleCamera.enabled = true;
        return true;
    }

    internal void ReleaseOccupant(MountRockbreaker player)
    {
        if (occupant != player)
            return;

        occupant = null;
        if (vehicleCamera != null)
            vehicleCamera.enabled = false;

        if (hasSavedCursorState)
        {
            Cursor.lockState = previousCursorLockState;
            Cursor.visible = previousCursorVisibility;
            hasSavedCursorState = false;
        }
    }

    internal void LockCursorForDriving()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void OnValidate()
    {
        autoExitSearchRadius = Mathf.Max(0.5f, autoExitSearchRadius);
        autoExitSearchStep = Mathf.Max(0.1f, autoExitSearchStep);
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 center = transform.position + Vector3.up * 0.05f;
        Vector3 right = Vector3.ProjectOnPlane(transform.right, Vector3.up);
        if (right.sqrMagnitude < 0.001f)
            right = Vector3.right;
        else
            right.Normalize();

        Color previousColor = Gizmos.color;
        Gizmos.color = new Color(0.1f, 0.85f, 1f, 1f);
        Vector3 previousPoint = center + right * autoExitSearchRadius;
        const int segments = 48;

        for (int i = 1; i <= segments; i++)
        {
            float angle = i * (360f / segments);
            Vector3 point = center +
                            Quaternion.AngleAxis(angle, Vector3.up) *
                            (right * autoExitSearchRadius);
            Gizmos.DrawLine(previousPoint, point);
            previousPoint = point;
        }

        Gizmos.DrawWireSphere(center, 0.15f);
        Gizmos.color = previousColor;
    }
}
