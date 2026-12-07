using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class TreeVehiclePassThrough : MonoBehaviour
{
    private const string VehicleTag = "Vehical";

    private readonly HashSet<Collider> solidTreeColliders = new HashSet<Collider>();
    private readonly Dictionary<Transform, HashSet<Collider>> contactsByVehicle =
        new Dictionary<Transform, HashSet<Collider>>();
    private readonly Dictionary<Transform, HashSet<Collider>> collidersByVehicle =
        new Dictionary<Transform, HashSet<Collider>>();
    private readonly Dictionary<Collider, Transform> vehicleByContactCollider =
        new Dictionary<Collider, Transform>();

    public void SetSolidColliders(params Collider[] colliders)
    {
        SetAllVehicleCollisions(false);

        solidTreeColliders.Clear();
        if (colliders != null)
        {
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider collider = colliders[i];
                if (collider != null && !collider.isTrigger)
                    solidTreeColliders.Add(collider);
            }
        }

        SetAllVehicleCollisions(true);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other == null || !TryGetVehicleRoot(other.transform, out Transform vehicleRoot))
            return;

        if (!contactsByVehicle.TryGetValue(vehicleRoot, out HashSet<Collider> contacts))
        {
            contacts = new HashSet<Collider>();
            contactsByVehicle.Add(vehicleRoot, contacts);

            HashSet<Collider> vehicleColliders = new HashSet<Collider>(
                vehicleRoot.GetComponentsInChildren<Collider>(true)
            );
            collidersByVehicle.Add(vehicleRoot, vehicleColliders);
            foreach (Collider vehicleCollider in vehicleColliders)
                SetCollisionIgnored(vehicleCollider, true);
        }

        if (contacts.Add(other))
            vehicleByContactCollider[other] = vehicleRoot;
    }

    private void OnTriggerExit(Collider other)
    {
        if (other == null ||
            !vehicleByContactCollider.TryGetValue(other, out Transform vehicleRoot))
            return;

        vehicleByContactCollider.Remove(other);
        if (!contactsByVehicle.TryGetValue(vehicleRoot, out HashSet<Collider> contacts))
            return;

        contacts.Remove(other);
        if (contacts.Count > 0)
            return;

        if (collidersByVehicle.TryGetValue(vehicleRoot, out HashSet<Collider> vehicleColliders))
        {
            foreach (Collider vehicleCollider in vehicleColliders)
                SetCollisionIgnored(vehicleCollider, false);
            collidersByVehicle.Remove(vehicleRoot);
        }
        contactsByVehicle.Remove(vehicleRoot);
    }

    private void OnDisable()
    {
        SetAllVehicleCollisions(false);
        contactsByVehicle.Clear();
        collidersByVehicle.Clear();
        vehicleByContactCollider.Clear();
    }

    private bool TryGetVehicleRoot(Transform candidate, out Transform vehicleRoot)
    {
        for (Transform current = candidate; current != null; current = current.parent)
        {
            if (current.CompareTag(VehicleTag))
            {
                vehicleRoot = current;
                return true;
            }
        }

        vehicleRoot = null;
        return false;
    }

    private void SetAllVehicleCollisions(bool ignored)
    {
        foreach (HashSet<Collider> vehicleColliders in collidersByVehicle.Values)
        {
            foreach (Collider vehicleCollider in vehicleColliders)
                SetCollisionIgnored(vehicleCollider, ignored);
        }
    }

    private void SetCollisionIgnored(Collider vehicleCollider, bool ignored)
    {
        if (vehicleCollider == null)
            return;

        foreach (Collider treeCollider in solidTreeColliders)
        {
            if (treeCollider != null && treeCollider != vehicleCollider)
                Physics.IgnoreCollision(vehicleCollider, treeCollider, ignored);
        }
    }
}
