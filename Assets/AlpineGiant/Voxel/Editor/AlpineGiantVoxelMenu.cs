using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AlpineGiant.EditorTools
{
    /// <summary>Alpine Giant > Create Underground Sandbox: voxel chunks + digging + caves, camera parked at a cave entrance.</summary>
    public static class AlpineGiantVoxelMenu
    {
        const string Root = "Assets/AlpineGiant";
        const string MatDir = Root + "/Generated/Materials";

        [MenuItem("Alpine Giant/Create Underground Sandbox (dig + caves)")]
        public static void Create()
        {
            TextAsset hTa = AssetDatabase.LoadAssetAtPath<TextAsset>(Root + "/Data/AlpineGiant_Height.bytes");
            TextAsset wTa = AssetDatabase.LoadAssetAtPath<TextAsset>(Root + "/Data/AlpineGiant_World.json");
            if (hTa == null || wTa == null)
            {
                EditorUtility.DisplayDialog("Alpine Giant", "Data files not found in " + Root + "/Data.", "OK");
                return;
            }
            if (GameObject.Find("Alpine Giant") == null)
                Debug.LogWarning("[AlpineGiant] The terrain is not in this scene yet. Run Alpine Giant > Build Mountain first, otherwise you will only see the voxel region.");

            WorldData world = JsonUtility.FromJson<WorldData>(wTa.text);
            if (!AssetDatabase.IsValidFolder(Root + "/Generated")) AssetDatabase.CreateFolder(Root, "Generated");
            if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder(Root + "/Generated", "Materials");

            GameObject old = GameObject.Find("Voxel Mountain");
            if (old != null) Undo.DestroyObjectImmediate(old);

            GameObject go = new GameObject("Voxel Mountain");
            Undo.RegisterCreatedObjectUndo(go, "Create Voxel Mountain");
            VoxelMountain vm = go.AddComponent<VoxelMountain>();
            vm.heightData = hTa;
            vm.worldJson = wTa;
            vm.materials = MakeMaterials();

            Camera cam = Camera.main;
            if (cam == null)
            {
                GameObject cg = new GameObject("Sandbox Camera");
                cg.tag = "MainCamera";
                cam = cg.AddComponent<Camera>();
                cg.AddComponent<AudioListener>();
                Undo.RegisterCreatedObjectUndo(cg, "Create Camera");
            }
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, 20000f);
            cam.nearClipPlane = 0.2f;
            if (cam.GetComponent<VoxelFlyCamera>() == null) cam.gameObject.AddComponent<VoxelFlyCamera>();

            // park the camera in front of the first cave entrance, looking in
            if (world.caves != null && world.caves.Length > 0 && world.caves[0].nodes != null && world.caves[0].nodes.Length >= 8)
            {
                float[] n = world.caves[0].nodes;
                Vector3 p0 = new Vector3(n[0], n[1], n[2]);
                Vector3 p1 = new Vector3(n[4], n[5], n[6]);
                Vector3 outDir = new Vector3(p0.x - p1.x, 0f, p0.z - p1.z).normalized;
                cam.transform.position = p0 + outDir * 14f + Vector3.up * 3f;
                cam.transform.LookAt(p1);
            }
            else
            {
                cam.transform.position = new Vector3(0f, world.summit * 0.6f, -900f);
            }
            vm.follow = cam.transform;
            Selection.activeGameObject = go;
            Debug.Log("[AlpineGiant] Underground sandbox ready. Press Play: LMB dig, RMB fill, WASD fly, Shift fast, Esc frees the cursor.");
        }

        static Texture2D Tex(string name)
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Textures/" + name);
        }

        static Material Mat(string name, string albedo, string normal, Color tint, float metallic, float smooth, Color emission)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            Material m = new Material(sh);
            m.name = name;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            Texture2D a = Tex(albedo);
            if (a != null)
            {
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", a);
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", a);
            }
            Texture2D nm = Tex(normal);
            if (nm != null)
            {
                if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", nm);
                m.EnableKeyword("_NORMALMAP");
            }
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
            if (emission.maxColorComponent > 0.001f)
            {
                m.EnableKeyword("_EMISSION");
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", emission);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
            string path = MatDir + "/Voxel_" + name + ".mat";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static Material[] MakeMaterials()
        {
            Color none = Color.black;
            Material[] m = new Material[Rock.Count];
            m[Rock.Granite] = Mat("Granite", "granite_albedo.jpg", "granite_normal.png", Color.white, 0f, 0.15f, none);
            m[Rock.Weathered] = Mat("Weathered", "weathered_albedo.jpg", "weathered_normal.png", Color.white, 0f, 0.12f, none);
            m[Rock.Layered] = Mat("Layered", "layered_albedo.jpg", "layered_normal.png", Color.white, 0f, 0.12f, none);
            m[Rock.Soil] = Mat("Soil", "forest_floor_albedo.jpg", "forest_floor_normal.png", Color.white, 0f, 0.05f, none);
            m[Rock.Snow] = Mat("Snow", "snow_albedo.jpg", "snow_normal.png", Color.white, 0f, 0.35f, none);
            m[Rock.Iron] = Mat("Iron", "granite_albedo.jpg", "granite_normal.png", new Color(0.75f, 0.42f, 0.30f), 0.35f, 0.30f, none);
            m[Rock.Copper] = Mat("Copper", "granite_albedo.jpg", "granite_normal.png", new Color(0.95f, 0.55f, 0.28f), 0.7f, 0.40f, none);
            m[Rock.Coal] = Mat("Coal", "granite_albedo.jpg", "granite_normal.png", new Color(0.12f, 0.12f, 0.13f), 0.0f, 0.45f, none);
            m[Rock.Gold] = Mat("Gold", "granite_albedo.jpg", "granite_normal.png", new Color(1.0f, 0.82f, 0.25f), 0.9f, 0.55f, none);
            m[Rock.Crystal] = Mat("Crystal", "granite_albedo.jpg", "granite_normal.png", new Color(0.35f, 0.95f, 0.85f), 0.1f, 0.8f, new Color(0.10f, 0.55f, 0.48f));
            return m;
        }
    }
}
