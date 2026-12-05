using StarterAssets;
using UnityEngine;

[RequireComponent(typeof(Collider))]
[DisallowMultipleComponent]
public sealed class JackhammerPickup : MonoBehaviour
{
    public JackhammerData data;

    private bool hasBeenPickedUp;

    public bool IsAvailable =>
        isActiveAndEnabled && !hasBeenPickedUp && data != null;

    public string displayName =>
        data != null ? "OtherMachinery - " + data.displayName : string.Empty;

    private void Awake()
    {
        EnsurePlayerController();
    }

    public bool TryMarkPickedUp()
    {
        if (!IsAvailable)
            return false;

        hasBeenPickedUp = true;
        enabled = false;
        return true;
    }

    public void Initialize(JackhammerData pickupData)
    {
        data = pickupData;
        hasBeenPickedUp = false;
        enabled = true;
    }

    private void EnsurePlayerController()
    {
        if (FindAnyObjectByType<JackhammerPlayerController>() != null)
            return;

        FirstPersonController player =
            FindAnyObjectByType<FirstPersonController>();

        if (player == null)
        {
            Debug.LogError(
                "Jackhammer pickup requires a Starter Assets FirstPersonController in the scene.",
                this);
            return;
        }

        player.gameObject.AddComponent<JackhammerPlayerController>();
    }
}
