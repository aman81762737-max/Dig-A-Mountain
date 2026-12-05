using UnityEditor;
using UnityEngine;

public static class JackhammerSetupMenu
{
    private const string SourceModelPath =
        "Assets/Tools/Model/Jackhammer.fbx";
    private const string OutputRoot =
        "Assets/Tools/Mechanical/Jackhammer";
    private const string DataPath =
        OutputRoot + "/Data/JackhammerData.asset";
    private const string HeldPrefabPath =
        OutputRoot + "/Prefabs/JackhammerHeld.prefab";
    private const string PickupPrefabPath =
        OutputRoot + "/Prefabs/JackhammerPickup.prefab";

    [MenuItem("Tools/Dig A Mountain/Jackhammer/Create Setup Assets")]
    private static void CreateSetupAssets()
    {
        GameObject sourceModel =
            AssetDatabase.LoadAssetAtPath<GameObject>(SourceModelPath);
        if (sourceModel == null)
        {
            Debug.LogError(
                "Could not load the Jackhammer model at " + SourceModelPath);
            return;
        }

        if (AssetDatabase.LoadAssetAtPath<JackhammerData>(DataPath) != null ||
            AssetDatabase.LoadAssetAtPath<GameObject>(HeldPrefabPath) != null ||
            AssetDatabase.LoadAssetAtPath<GameObject>(PickupPrefabPath) != null)
        {
            EditorUtility.DisplayDialog(
                "Jackhammer setup already exists",
                "The Jackhammer assets already exist. Edit their Data asset or prefabs instead of overwriting them.",
                "OK");
            return;
        }

        EnsureFolder(OutputRoot + "/Data");
        EnsureFolder(OutputRoot + "/Prefabs");

        JackhammerData data = ScriptableObject.CreateInstance<JackhammerData>();
        AssetDatabase.CreateAsset(data, DataPath);

        GameObject heldPrefab = CreateHeldPrefab(sourceModel);
        GameObject pickupPrefab = CreatePickupPrefab(sourceModel, data);

        data.heldModelPrefab = heldPrefab;
        data.worldPickupPrefab = pickupPrefab;

        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeObject = data;
        EditorGUIUtility.PingObject(data);
        Debug.Log(
            "Created Jackhammer Data, held-model, and pickup assets. " +
            "Place JackhammerPickup.prefab in a scene; its pickup component " +
            "will attach the Jackhammer controller to a Starter Assets player.");
    }

    private static GameObject CreateHeldPrefab(GameObject sourceModel)
    {
        GameObject root = new GameObject("Jackhammer Held");
        root.AddComponent<JackhammerHeldModel>();
        GameObject model = InstantiateModel(sourceModel, root.transform);
        ScaleModelToSize(model.transform, 0.62f);

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(
            root,
            HeldPrefabPath);
        Object.DestroyImmediate(root);

        if (prefab == null)
            throw new System.InvalidOperationException(
                "Unity could not save the Jackhammer held-model prefab.");

        return prefab;
    }

    private static GameObject CreatePickupPrefab(
        GameObject sourceModel,
        JackhammerData data)
    {
        GameObject root = new GameObject("Jackhammer Pickup");
        GameObject model = InstantiateModel(sourceModel, root.transform);
        ScaleModelToSize(model.transform, 0.8f);
        AlignModelToGround(model.transform, root.transform.position);

        if (!TryGetRendererBounds(root.transform, out Bounds bounds))
        {
            Object.DestroyImmediate(root);
            throw new System.InvalidOperationException(
                "The Jackhammer model has no Renderer to size its pickup collider.");
        }

        BoxCollider pickupCollider = root.AddComponent<BoxCollider>();
        pickupCollider.center =
            root.transform.InverseTransformPoint(bounds.center);
        pickupCollider.size = bounds.size + Vector3.one * 0.08f;

        Rigidbody body = root.AddComponent<Rigidbody>();
        body.mass = 4f;
        body.interpolation = RigidbodyInterpolation.Interpolate;

        JackhammerPickup pickup = root.AddComponent<JackhammerPickup>();
        pickup.Initialize(data);

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(
            root,
            PickupPrefabPath);
        Object.DestroyImmediate(root);

        if (prefab == null)
            throw new System.InvalidOperationException(
                "Unity could not save the Jackhammer pickup prefab.");

        return prefab;
    }

    private static GameObject InstantiateModel(
        GameObject sourceModel,
        Transform parent)
    {
        GameObject model = PrefabUtility.InstantiatePrefab(sourceModel)
            as GameObject;
        if (model == null)
            model = Object.Instantiate(sourceModel);

        model.name = sourceModel.name;
        model.transform.SetParent(parent, false);
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;
        return model;
    }

    private static void ScaleModelToSize(Transform model, float targetSize)
    {
        if (!TryGetRendererBounds(model, out Bounds bounds))
        {
            Debug.LogWarning(
                "Could not determine Jackhammer model bounds; keeping its imported scale.",
                model);
            return;
        }

        float currentSize = Mathf.Max(
            bounds.size.x,
            Mathf.Max(bounds.size.y, bounds.size.z));
        if (currentSize <= 0.0001f)
            return;

        model.localScale *= targetSize / currentSize;
    }

    private static void AlignModelToGround(
        Transform model,
        Vector3 rootPosition)
    {
        if (!TryGetRendererBounds(model, out Bounds bounds))
            return;

        float bottomOffset = bounds.min.y - rootPosition.y;
        model.localPosition -= Vector3.up * bottomOffset;
    }

    private static bool TryGetRendererBounds(
        Transform root,
        out Bounds bounds)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
        {
            bounds = default;
            return false;
        }

        bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);

        return true;
    }

    private static void EnsureFolder(string assetFolder)
    {
        if (AssetDatabase.IsValidFolder(assetFolder))
            return;

        int separator = assetFolder.LastIndexOf('/');
        if (separator <= 0)
            throw new System.InvalidOperationException(
                "Invalid Unity asset folder path: " + assetFolder);

        string parent = assetFolder.Substring(0, separator);
        string folderName = assetFolder.Substring(separator + 1);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, folderName);
    }
}
