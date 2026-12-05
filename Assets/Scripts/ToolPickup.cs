using UnityEngine;

[DisallowMultipleComponent]
public sealed class ToolPickup : MonoBehaviour
{
    [Tooltip("The individual configuration used when this pickup is equipped.")]
    public ToolData toolData;

    private bool hasBeenPickedUp;

    public bool IsAvailable =>
        isActiveAndEnabled &&
        !hasBeenPickedUp &&
        toolData != null;

    public string displayName =>
        toolData != null ? toolData.displayName : string.Empty;

    public void Initialize(ToolData data)
    {
        toolData = data;
        hasBeenPickedUp = false;
        enabled = true;
    }

    public bool TryMarkPickedUp()
    {
        if (!IsAvailable)
            return false;

        hasBeenPickedUp = true;
        enabled = false;
        return true;
    }
}
