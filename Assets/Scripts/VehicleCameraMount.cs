using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
public class VehicleCameraMount : MonoBehaviour
{
    [SerializeField] private Camera vehicleCamera;

    private MountRockbreaker occupant;
    private int occupiedFrame;
    private CursorLockMode previousCursorLockState;
    private bool previousCursorVisibility;
    private bool hasSavedCursorState;

    public bool IsOccupied => occupant != null;
    internal Camera VehicleCamera => vehicleCamera;

    private void Awake()
    {
        if (vehicleCamera == null)
        {
            Debug.LogError("VehicleCameraMount: Assign this vehicle's Camera.", this);
            return;
        }

        vehicleCamera.enabled = false;
    }

    private void Update()
    {
        if (occupant == null || Time.frameCount == occupiedFrame)
            return;

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.fKey.wasPressedThisFrame)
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
        LockCursorForDriving();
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
}
