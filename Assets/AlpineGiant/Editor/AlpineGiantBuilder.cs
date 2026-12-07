using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace AlpineGiant.EditorTools
{
    /// <summary>
    /// Alpine Giant > Build Mountain
    /// Builds the 8 x 8 km mountain from the data files in Assets/AlpineGiant/Data:
    /// 4 x 4 Terrain tiles (16-bit heightmap), 8-material splat, ~340k pine trees, grass / bush / rock details,
    /// lakes, streams, waterfalls, sun + fog.  Everything it generates goes to Assets/AlpineGiant/Generated.
    /// </summary>
    public static class AlpineGiantBuilder
    {
        const string Root = "Assets/AlpineGiant";
        const string DataDir = Root + "/Data";
        const string TexDir = Root + "/Textures";
        const string GenDir = Root + "/Generated";
        const string RootName = "Alpine Giant";
        const int Tiles = 4;

        static readonly string[] LayerNames = { "granite", "weathered", "layered", "gravel", "alpine_grass", "forest_floor", "snow", "moss" };
        static readonly float[] LayerTile = { 14f, 12f, 10f, 5f, 7f, 6f, 9f, 6f };
        static readonly float[] LayerSmooth = { 0.15f, 0.12f, 0.12f, 0.20f, 0.05f, 0.05f, 0.35f, 0.10f };

        // ---- switches (change here if you want to skip a part) ----
        public static bool BuildTrees = true;
        public static bool BuildDetails = true;
        public static bool BuildWater = true;
        public static bool SetupAtmosphere = true;

        // ------------------------------------------------------------------------------------------------
        [MenuItem("Alpine Giant/Build Mountain")]
        public static void Build()
        {
            try
            {
                BuildInternal();
            }
            catch (Exception e)
            {
                Debug.LogError("[AlpineGiant] Build failed: " + e);
                EditorUtility.DisplayDialog("Alpine Giant", "Build failed:\n\n" + e.Message, "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        [MenuItem("Alpine Giant/Remove Built Mountain")]
        public static void Remove()
        {
            RemoveExisting();
            AssetDatabase.DeleteAsset(GenDir);
            AssetDatabase.Refresh();
            Debug.Log("[AlpineGiant] Removed the built mountain and its generated assets.");
        }

        static void Progress(string info, float p)
        {
            EditorUtility.DisplayProgressBar("Alpine Giant", info, p);
        }

        // ------------------------------------------------------------------------------------------------
        static void BuildInternal()
        {
            Progress("Loading data", 0.01f);
            TextAsset hTa = LoadText("AlpineGiant_Height.bytes");
            TextAsset sTa = LoadText("AlpineGiant_Splat.bytes");
            TextAsset tTa = LoadText("AlpineGiant_Trees.bytes");
            TextAsset wTa = LoadText("AlpineGiant_World.json");
            WorldData world = JsonUtility.FromJson<WorldData>(wTa.text);
            byte[] splat = sTa.bytes;
            byte[] treeBytes = tTa.bytes;
            HeightField hf = new HeightField(hTa.bytes, world.worldSize, world.heightRange);
            int M = world.splatRes;
            if (hf.N != world.heightRes || splat.Length != 3 * M * M)
                throw new InvalidOperationException("The data files do not match AlpineGiant_World.json. Re-import the package or re-run the generator.");

            int tileCells = (hf.N - 1) / Tiles;
            int tileRes = tileCells + 1;
            int alphaRes = M / Tiles;
            float tileSize = world.worldSize / Tiles;
            float half = world.worldSize * 0.5f;

            RemoveExisting();
            AssetDatabase.DeleteAsset(GenDir);
            foreach (string sub in new[] { "Layers", "Materials", "Meshes", "Prefabs", "Terrain" })
                EnsureFolder(GenDir + "/" + sub);

            Progress("Configuring textures", 0.03f);
            ConfigureTextures();

            Progress("Creating terrain layers + materials", 0.05f);
            TerrainLayer[] layers = MakeLayers();
            Material terrainMat = MakeTerrainMaterial();

            TreePrototype[] treeProtos = null;
            DetailPrototype[] detailProtos = null;
            if (BuildTrees || BuildDetails)
            {
                Progress("Generating tree / plant models", 0.07f);
                if (BuildTrees) treeProtos = MakeTreePrototypes();
                if (BuildDetails) detailProtos = MakeDetailPrototypes();
            }

            GameObject root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, "Build Alpine Giant");

            List<TreeInstance>[] treesPerTile = null;
            if (BuildTrees && treeBytes.Length >= 4)
            {
                Progress("Sorting trees into tiles", 0.09f);
                treesPerTile = SplitTrees(treeBytes, world.worldSize, tileSize);
            }

            Terrain[,] grid = new Terrain[Tiles, Tiles];
            float[,] hts = new float[tileRes, tileRes];
            float[,,] alpha = new float[alphaRes, alphaRes, 8];
            int total = Tiles * Tiles;

            for (int tz = 0; tz < Tiles; tz++)
            {
                for (int tx = 0; tx < Tiles; tx++)
                {
                    int ti = tz * Tiles + tx;
                    float basep = 0.10f + 0.78f * ti / total;
                    Progress("Tile " + (ti + 1) + " / " + total + ": heights", basep);

                    TerrainData td = new TerrainData();
                    td.heightmapResolution = tileRes;
                    td.size = new Vector3(tileSize, world.heightRange, tileSize);
                    for (int z = 0; z < tileRes; z++)
                    {
                        int gz = tz * tileCells + z;
                        for (int x = 0; x < tileRes; x++)
                            hts[z, x] = hf.Raw(tx * tileCells + x, gz) / 65535f;
                    }
                    td.SetHeights(0, 0, hts);

                    Progress("Tile " + (ti + 1) + " / " + total + ": materials", basep + 0.20f / total);
                    td.alphamapResolution = alphaRes;
                    td.terrainLayers = layers;
                    Array.Clear(alpha, 0, alpha.Length);
                    for (int z = 0; z < alphaRes; z++)
                    {
                        int rowBase = (tz * alphaRes + z) * M + tx * alphaRes;
                        for (int x = 0; x < alphaRes; x++)
                        {
                            int p = rowBase + x;
                            int i1 = splat[p];
                            int i2 = splat[M * M + p];
                            if (i1 > 7) i1 = 7;
                            if (i2 > 7) i2 = 7;
                            float w1 = splat[2 * M * M + p] / 255f;
                            alpha[z, x, i1] = w1;
                            alpha[z, x, i2] += 1f - w1;
                        }
                    }
                    td.SetAlphamaps(0, 0, alpha);

                    if (BuildDetails && detailProtos != null)
                    {
                        Progress("Tile " + (ti + 1) + " / " + total + ": grass, bushes, rocks", basep + 0.40f / total);
                        BuildDetailLayers(td, alpha, alphaRes, detailProtos);
                    }
                    if (treesPerTile != null && treeProtos != null)
                    {
                        Progress("Tile " + (ti + 1) + " / " + total + ": trees", basep + 0.55f / total);
                        td.treePrototypes = treeProtos;
                        td.SetTreeInstances(treesPerTile[ti].ToArray(), true);
                    }

                    AssetDatabase.CreateAsset(td, GenDir + "/Terrain/Tile_" + tx + "_" + tz + ".asset");
                    GameObject go = Terrain.CreateTerrainGameObject(td);
                    go.name = "Terrain_" + tx + "_" + tz;
                    go.transform.SetParent(root.transform, false);
                    go.transform.position = new Vector3(-half + tx * tileSize, 0f, -half + tz * tileSize);
                    Terrain t = go.GetComponent<Terrain>();
                    ConfigureTerrain(t, terrainMat);
                    grid[tx, tz] = t;
                }
            }

            for (int tz = 0; tz < Tiles; tz++)
            {
                for (int tx = 0; tx < Tiles; tx++)
                {
                    Terrain left = tx > 0 ? grid[tx - 1, tz] : null;
                    Terrain right = tx < Tiles - 1 ? grid[tx + 1, tz] : null;
                    Terrain bottom = tz > 0 ? grid[tx, tz - 1] : null;
                    Terrain top = tz < Tiles - 1 ? grid[tx, tz + 1] : null;
                    grid[tx, tz].SetNeighbors(left, top, right, bottom);
                }
            }

            if (BuildWater)
            {
                Progress("Water: lakes, streams, waterfalls", 0.92f);
                BuildWaterObjects(root.transform, world, hf);
            }
            if (SetupAtmosphere)
            {
                Progress("Sun, fog, ambient light", 0.97f);
                SetupAtmosphereAndLight();
            }

            Progress("Saving assets", 0.99f);
            AssetDatabase.SaveAssets();
            EditorUtility.UnloadUnusedAssetsImmediate();
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            Selection.activeGameObject = root;
            Debug.Log("[AlpineGiant] Mountain built: 16 terrain tiles, " + (treesPerTile != null ? world.treeCount.ToString() : "0") +
                      " trees. Summit " + world.summit + " m. Press F with the object selected to look at it.");
        }

        // ------------------------------------------------------------------------------------------------
        static TextAsset LoadText(string file)
        {
            string path = DataDir + "/" + file;
            TextAsset t = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (t == null)
                throw new FileNotFoundException("Missing " + path + ". Copy the whole AlpineGiant folder into your project's Assets folder.");
            return t;
        }

        static void RemoveExisting()
        {
            GameObject old = GameObject.Find(RootName);
            while (old != null)
            {
                Undo.DestroyObjectImmediate(old);
                old = GameObject.Find(RootName);
            }
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        // ---------------------------------------------------------------- textures / layers / materials
        static void ConfigureTextures()
        {
            foreach (string n in LayerNames)
            {
                SetTex(TexDir + "/" + n + "_albedo.jpg", false);
                SetTex(TexDir + "/" + n + "_normal.png", true);
            }
        }

        static void SetTex(string path, bool normal)
        {
            TextureImporter imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp == null) return;
            bool changed = false;
            TextureImporterType want = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (imp.textureType != want) { imp.textureType = want; changed = true; }
            if (imp.wrapMode != TextureWrapMode.Repeat) { imp.wrapMode = TextureWrapMode.Repeat; changed = true; }
            if (imp.anisoLevel < 8) { imp.anisoLevel = 8; changed = true; }
            if (!imp.mipmapEnabled) { imp.mipmapEnabled = true; changed = true; }
            if (imp.maxTextureSize < 1024) { imp.maxTextureSize = 1024; changed = true; }
            if (changed) imp.SaveAndReimport();
        }

        static Texture2D LoadTex(string file)
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>(TexDir + "/" + file);
        }

        static TerrainLayer[] MakeLayers()
        {
            TerrainLayer[] res = new TerrainLayer[LayerNames.Length];
            for (int i = 0; i < res.Length; i++)
            {
                TerrainLayer tl = new TerrainLayer();
                tl.diffuseTexture = LoadTex(LayerNames[i] + "_albedo.jpg");
                tl.normalMapTexture = LoadTex(LayerNames[i] + "_normal.png");
                tl.tileSize = new Vector2(LayerTile[i], LayerTile[i]);
                tl.normalScale = 1f;
                tl.smoothness = LayerSmooth[i];
                tl.metallic = 0f;
                AssetDatabase.CreateAsset(tl, GenDir + "/Layers/" + LayerNames[i] + ".terrainlayer");
                res[i] = tl;
            }
            return res;
        }

        static Material MakeTerrainMaterial()
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (sh == null) return null;       // not URP: Unity's default terrain material is used
            Material m = new Material(sh);
            m.name = "AlpineGiantTerrain";
            AssetDatabase.CreateAsset(m, GenDir + "/AlpineGiantTerrain.mat");
            return m;
        }

        static void SetCol(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        static void MakeTransparent(Material m)
        {
            if (m.HasProperty("_Surface"))
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                if (m.HasProperty("_SrcBlendAlpha"))
                {
                    m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                    m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                }
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)RenderQueue.Transparent;
                m.SetShaderPassEnabled("ShadowCaster", false);
            }
            else
            {
                m.SetFloat("_Mode", 3f);
                m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_ALPHABLEND_ON");
                m.renderQueue = (int)RenderQueue.Transparent;
            }
        }

        static Material MakeLit(string name, Color c, float smooth, Texture tex, bool transparent, bool doubleSided)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            Material m = new Material(sh);
            m.name = name;
            SetCol(m, c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
            if (tex != null)
            {
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            }
            if (doubleSided && m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
            if (transparent) MakeTransparent(m);
            m.enableInstancing = true;
            AssetDatabase.CreateAsset(m, GenDir + "/Materials/" + name + ".mat");
            return m;
        }

        static void ConfigureTerrain(Terrain t, Material mat)
        {
            if (mat != null) t.materialTemplate = mat;
            t.heightmapPixelError = 4f;
            t.basemapDistance = 2000f;
            t.drawInstanced = true;
            t.detailObjectDistance = 150f;
            t.detailObjectDensity = 0.85f;
            t.treeDistance = 850f;
            t.treeBillboardDistance = 350f;
            t.treeCrossFadeLength = 40f;
            t.treeMaximumFullLODCount = 160;
            t.groupingID = 1;
            t.allowAutoConnect = true;
        }

        // ---------------------------------------------------------------- trees + details
        static List<TreeInstance>[] SplitTrees(byte[] b, float worldSize, float tileSize)
        {
            int count = BitConverter.ToInt32(b, 0);
            List<TreeInstance>[] lists = new List<TreeInstance>[Tiles * Tiles];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<TreeInstance>(count / (Tiles * Tiles) + 16);
            int off = 4;
            for (int i = 0; i < count; i++, off += 8)
            {
                int xq = BitConverter.ToUInt16(b, off);
                int zq = BitConverter.ToUInt16(b, off + 2);
                int sp = b[off + 4];
                float sc = 0.3f + b[off + 5] / 255f * 1.4f;
                float rot = b[off + 6] / 255f * 6.2831853f;
                float wx = xq / 65535f * worldSize;
                float wz = zq / 65535f * worldSize;
                int tx = Mathf.Min(Tiles - 1, (int)(wx / tileSize));
                int tz = Mathf.Min(Tiles - 1, (int)(wz / tileSize));
                TreeInstance ti = new TreeInstance();
                ti.position = new Vector3(Mathf.Clamp01((wx - tx * tileSize) / tileSize), 0f, Mathf.Clamp01((wz - tz * tileSize) / tileSize));
                ti.prototypeIndex = Mathf.Min(sp, 2);
                ti.widthScale = sc;
                ti.heightScale = sc * (0.9f + 0.2f * ((i * 7919L) % 100) / 100f);
                ti.rotation = rot;
                ti.color = Color.white;
                ti.lightmapColor = Color.white;
                lists[tz * Tiles + tx].Add(ti);
            }
            return lists;
        }

        static uint Hash(int x, int z)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)z * 668265263u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return h ^ (h >> 16);
            }
        }

        static void BuildDetailLayers(TerrainData td, float[,,] a, int res, DetailPrototype[] protos)
        {
            td.SetDetailResolution(res, 16);
            td.detailPrototypes = protos;
            int[,] grass = new int[res, res];
            int[,] bush = new int[res, res];
            int[,] rock = new int[res, res];
            for (int z = 0; z < res; z++)
            {
                for (int x = 0; x < res; x++)
                {
                    float wGravel = a[z, x, 3];
                    float wGrass = a[z, x, 4];
                    float wForest = a[z, x, 5];
                    float wSnow = a[z, x, 6];
                    float wMoss = a[z, x, 7];
                    uint h = Hash(x, z);
                    float r1 = (h & 1023u) / 1023f;
                    float r2 = ((h >> 10) & 1023u) / 1023f;
                    float r3 = ((h >> 20) & 1023u) / 1023f;
                    float g = (wGrass + wForest * 0.55f + wMoss * 0.5f) * (1f - wSnow);
                    grass[z, x] = g > 0.25f ? Mathf.Min(8, (int)(g * 6f * (0.4f + r1))) : 0;
                    bush[z, x] = ((wForest > 0.5f && r2 > 0.955f) || (wGrass > 0.5f && r2 > 0.985f)) ? 1 : 0;
                    rock[z, x] = (wGravel > 0.45f && r3 > 0.86f) ? (r3 > 0.97f ? 2 : 1) : 0;
                }
            }
            td.SetDetailLayer(0, 0, 0, grass);
            td.SetDetailLayer(0, 0, 1, bush);
            td.SetDetailLayer(0, 0, 2, rock);
        }

        sealed class MeshBuf
        {
            public readonly List<Vector3> V = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Vector2> UV = new List<Vector2>();
            public readonly List<int>[] T;

            public MeshBuf(int subs)
            {
                T = new List<int>[subs];
                for (int i = 0; i < subs; i++) T[i] = new List<int>();
            }

            public int Add(Vector3 p, Vector3 n, Vector2 uv)
            {
                V.Add(p); N.Add(n); UV.Add(uv);
                return V.Count - 1;
            }

            public Mesh ToMesh(string name)
            {
                Mesh m = new Mesh();
                m.name = name;
                m.indexFormat = V.Count > 60000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                m.SetVertices(V);
                m.SetNormals(N);
                m.SetUVs(0, UV);
                m.subMeshCount = T.Length;
                for (int i = 0; i < T.Length; i++) m.SetTriangles(T[i], i);
                m.RecalculateBounds();
                return m;
            }
        }

        static void Frustum(MeshBuf b, int sub, Vector3 baseC, float r0, float r1, float h, int sides, float rot, bool bottomCap)
        {
            float slope = (r0 - r1) / Mathf.Max(h, 0.001f);
            int first = b.V.Count;
            for (int i = 0; i <= sides; i++)
            {
                float a = rot + i * 2f * Mathf.PI / sides;
                float cx = Mathf.Cos(a);
                float sz = Mathf.Sin(a);
                Vector3 n = new Vector3(cx, slope, sz).normalized;
                b.Add(baseC + new Vector3(cx * r0, 0f, sz * r0), n, new Vector2((float)i / sides, 0f));
                b.Add(baseC + new Vector3(cx * r1, h, sz * r1), n, new Vector2((float)i / sides, 1f));
            }
            for (int i = 0; i < sides; i++)
            {
                int a0 = first + i * 2;
                int a1 = a0 + 1;
                int b0 = a0 + 2;
                int b1 = a0 + 3;
                b.T[sub].Add(a0); b.T[sub].Add(a1); b.T[sub].Add(b0);
                b.T[sub].Add(b0); b.T[sub].Add(a1); b.T[sub].Add(b1);
            }
            if (bottomCap)
            {
                int c = b.Add(baseC, Vector3.down, new Vector2(0.5f, 0.5f));
                int ring = b.V.Count;
                for (int i = 0; i <= sides; i++)
                {
                    float a = rot + i * 2f * Mathf.PI / sides;
                    b.Add(baseC + new Vector3(Mathf.Cos(a) * r0, 0f, Mathf.Sin(a) * r0), Vector3.down, new Vector2(0.5f + 0.5f * Mathf.Cos(a), 0.5f + 0.5f * Mathf.Sin(a)));
                }
                for (int i = 0; i < sides; i++)
                {
                    b.T[sub].Add(c); b.T[sub].Add(ring + i); b.T[sub].Add(ring + i + 1);
                }
            }
        }

        static Mesh BuildPine(string name, int tiers, float totalH, float rMax, float trunkH, int seed)
        {
            MeshBuf b = new MeshBuf(2);
            System.Random rng = new System.Random(seed);
            Frustum(b, 0, Vector3.zero, 0.34f, 0.16f, trunkH + totalH * 0.38f, 6, 0f, false);
            float y0 = trunkH * 0.8f;
            float tierH = totalH * 0.34f;
            float step = (totalH - tierH - y0) / Mathf.Max(tiers - 1, 1);
            for (int i = 0; i < tiers; i++)
            {
                float r = rMax * (1f - 0.80f * i / tiers) * (0.92f + 0.16f * (float)rng.NextDouble());
                Frustum(b, 1, new Vector3(0f, y0 + i * step, 0f), r, 0.04f, tierH, 8, (float)rng.NextDouble() * 6.28f, true);
            }
            return b.ToMesh(name);
        }

        static void Sphere(MeshBuf b, int sub, int rings, int segs, Vector3 scale, float jitter, System.Random rng)
        {
            int first = b.V.Count;
            float[,] dis = new float[rings + 1, segs];
            for (int j = 0; j <= rings; j++)
                for (int i = 0; i < segs; i++)
                    dis[j, i] = (j == 0 || j == rings) ? 1f : 1f + jitter * ((float)rng.NextDouble() * 2f - 1f);
            for (int j = 0; j <= rings; j++)
            {
                float th = Mathf.PI * j / rings;
                for (int i = 0; i <= segs; i++)
                {
                    float ph = 2f * Mathf.PI * i / segs;
                    Vector3 d = new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    float k = dis[j, i % segs];
                    Vector3 p = new Vector3(d.x * scale.x, d.y * scale.y, d.z * scale.z) * k;
                    b.Add(p, d, new Vector2((float)i / segs, (float)j / rings));
                }
            }
            for (int j = 0; j < rings; j++)
            {
                for (int i = 0; i < segs; i++)
                {
                    int a = first + j * (segs + 1) + i;
                    int bb = a + 1;
                    int c = a + (segs + 1);
                    int d2 = c + 1;
                    b.T[sub].Add(a); b.T[sub].Add(bb); b.T[sub].Add(c);
                    b.T[sub].Add(bb); b.T[sub].Add(d2); b.T[sub].Add(c);
                }
            }
        }

        static Mesh BuildGrassTuft(string name)
        {
            MeshBuf b = new MeshBuf(1);
            System.Random rng = new System.Random(5);
            for (int k = 0; k < 7; k++)
            {
                float ang = (float)rng.NextDouble() * 6.2831853f;
                float rad = 0.03f + 0.09f * (float)rng.NextDouble();
                Vector3 bas = new Vector3(Mathf.Cos(ang) * rad, 0f, Mathf.Sin(ang) * rad);
                Vector3 dir = new Vector3(Mathf.Cos(ang + 1.2f), 0f, Mathf.Sin(ang + 1.2f));   // blade width direction
                Vector3 lean = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (0.05f + 0.1f * (float)rng.NextDouble());
                float h = 0.30f + 0.22f * (float)rng.NextDouble();
                Vector3 n = Vector3.Cross(dir, Vector3.up).normalized;
                int v0 = b.Add(bas - dir * 0.035f, n, new Vector2(0f, 0f));
                int v1 = b.Add(bas + dir * 0.035f, n, new Vector2(1f, 0f));
                int v2 = b.Add(bas + lean + Vector3.up * h, n, new Vector2(0.5f, 1f));
                b.T[0].Add(v0); b.T[0].Add(v2); b.T[0].Add(v1);
            }
            return b.ToMesh(name);
        }

        static GameObject MakePrefab(string name, Mesh mesh, Material[] mats)
        {
            AssetDatabase.CreateAsset(mesh, GenDir + "/Meshes/" + name + ".asset");
            GameObject go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats;
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, GenDir + "/Prefabs/" + name + ".prefab");
            UnityEngine.Object.DestroyImmediate(go);
            return prefab;
        }

        static TreePrototype[] MakeTreePrototypes()
        {
            Material bark = MakeLit("PineBark", new Color(0.28f, 0.19f, 0.12f), 0.05f, null, false, false);
            Material n0 = MakeLit("PineNeedles0", new Color(0.08f, 0.23f, 0.09f), 0.08f, null, false, false);
            Material n1 = MakeLit("PineNeedles1", new Color(0.11f, 0.27f, 0.10f), 0.08f, null, false, false);
            Material n2 = MakeLit("PineNeedles2", new Color(0.15f, 0.30f, 0.11f), 0.08f, null, false, false);
            GameObject p0 = MakePrefab("Pine_Tall", BuildPine("Pine_Tall", 6, 17f, 2.7f, 3.0f, 11), new[] { bark, n0 });
            GameObject p1 = MakePrefab("Pine_Medium", BuildPine("Pine_Medium", 5, 12.5f, 2.9f, 2.4f, 12), new[] { bark, n1 });
            GameObject p2 = MakePrefab("Pine_Alpine", BuildPine("Pine_Alpine", 4, 7f, 2.6f, 1.2f, 13), new[] { bark, n2 });
            TreePrototype a = new TreePrototype(); a.prefab = p0;
            TreePrototype b = new TreePrototype(); b.prefab = p1;
            TreePrototype c = new TreePrototype(); c.prefab = p2;
            return new[] { a, b, c };
        }

        static DetailPrototype[] MakeDetailPrototypes()
        {
            Material grassMat = MakeLit("GrassTuft", new Color(0.30f, 0.45f, 0.15f), 0.05f, null, false, true);
            Material bushMat = MakeLit("Bush", new Color(0.12f, 0.26f, 0.10f), 0.05f, null, false, false);
            Material rockMat = MakeLit("SmallRock", new Color(0.46f, 0.45f, 0.43f), 0.15f, null, false, false);

            GameObject grass = MakePrefab("Detail_Grass", BuildGrassTuft("Detail_Grass"), new[] { grassMat });

            MeshBuf bb = new MeshBuf(1);
            Sphere(bb, 0, 5, 8, new Vector3(0.9f, 0.6f, 0.9f), 0.18f, new System.Random(21));
            GameObject bush = MakePrefab("Detail_Bush", bb.ToMesh("Detail_Bush"), new[] { bushMat });

            MeshBuf rb = new MeshBuf(1);
            Sphere(rb, 0, 4, 6, new Vector3(0.35f, 0.20f, 0.30f), 0.30f, new System.Random(33));
            GameObject rock = MakePrefab("Detail_Rock", rb.ToMesh("Detail_Rock"), new[] { rockMat });

            DetailPrototype g = new DetailPrototype();
            g.prototype = grass; g.usePrototypeMesh = true; g.useInstancing = true;
            g.minWidth = 0.8f; g.maxWidth = 1.5f; g.minHeight = 0.7f; g.maxHeight = 1.3f; g.noiseSpread = 0.4f;
            DetailPrototype s = new DetailPrototype();
            s.prototype = bush; s.usePrototypeMesh = true; s.useInstancing = true;
            s.minWidth = 0.7f; s.maxWidth = 1.6f; s.minHeight = 0.7f; s.maxHeight = 1.5f; s.noiseSpread = 0.3f;
            DetailPrototype r = new DetailPrototype();
            r.prototype = rock; r.usePrototypeMesh = true; r.useInstancing = true;
            r.minWidth = 0.6f; r.maxWidth = 1.8f; r.minHeight = 0.6f; r.maxHeight = 1.6f; r.noiseSpread = 0.5f;
            return new[] { g, s, r };
        }

        // ---------------------------------------------------------------- water
        static void BuildWaterObjects(Transform root, WorldData world, HeightField hf)
        {
            Material water = MakeLit("Water", new Color(0.10f, 0.30f, 0.40f, 0.74f), 0.95f, null, true, true);
            Material fall = MakeLit("Waterfall", new Color(0.93f, 0.97f, 1.0f, 0.80f), 0.8f, LoadTex("water_streaks.png"), true, true);
            Material mist = MakeLit("WaterfallMist", new Color(1f, 1f, 1f, 0.30f), 0.0f, LoadTex("soft_dot.png"), true, true);

            GameObject wr = new GameObject("Water");
            wr.transform.SetParent(root, false);

            if (world.lakes != null)
                foreach (LakeInfo l in world.lakes)
                    AddLake(wr.transform, hf, l.name, l.x, l.z, l.y, l.radius * 1.7f, water);
            if (world.pools != null)
                foreach (PoolInfo p in world.pools)
                    AddLake(wr.transform, hf, "Pool", p.x, p.z, p.y, p.radius * 3.0f, water);
            if (world.streams != null)
                foreach (StreamInfo s in world.streams)
                    AddRibbon(wr.transform, s.name, s.pts, water, 0f, 1.0f, 0f, false);
            if (world.waterfalls != null)
            {
                foreach (WaterfallInfo w in world.waterfalls)
                {
                    GameObject g = AddRibbon(wr.transform, "Waterfall " + w.name, w.pts, fall, 0f, 1.0f, 0.9f, true);
                    if (g != null) g.AddComponent<WaterfallScroll>();
                    int n = w.pts.Length / 4;
                    if (n > 1) AddMist(wr.transform, new Vector3(w.pts[(n - 1) * 4], w.pts[(n - 1) * 4 + 1], w.pts[(n - 1) * 4 + 2]), mist);
                }
            }
        }

        static void AddLake(Transform parent, HeightField hf, string name, float cx, float cz, float level, float maxR, Material m)
        {
            const int Seg = 72;
            float[] radii = new float[Seg];
            for (int i = 0; i < Seg; i++)
            {
                float a = i * 2f * Mathf.PI / Seg;
                float dx = Mathf.Cos(a);
                float dz = Mathf.Sin(a);
                float reach = 0f;
                for (float s = 1f; s <= maxR; s += 1.5f)
                {
                    if (hf.Sample(cx + dx * s, cz + dz * s) > level - 0.05f) break;
                    reach = s;
                }
                radii[i] = reach + 1.8f;
            }
            float[] sm = new float[Seg];
            for (int i = 0; i < Seg; i++)
                sm[i] = (radii[(i + Seg - 1) % Seg] + radii[i] * 2f + radii[(i + 1) % Seg]) * 0.25f;

            List<Vector3> v = new List<Vector3>();
            List<Vector3> nrm = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<int> tri = new List<int>();
            v.Add(new Vector3(cx, level, cz)); nrm.Add(Vector3.up); uv.Add(new Vector2(cx * 0.02f, cz * 0.02f));
            for (int i = 0; i < Seg; i++)
            {
                float a = i * 2f * Mathf.PI / Seg;
                float x = cx + Mathf.Cos(a) * sm[i];
                float z = cz + Mathf.Sin(a) * sm[i];
                v.Add(new Vector3(x, level, z)); nrm.Add(Vector3.up); uv.Add(new Vector2(x * 0.02f, z * 0.02f));
            }
            for (int i = 0; i < Seg; i++)
            {
                int a = 1 + i;
                int b = 1 + (i + 1) % Seg;
                tri.Add(0); tri.Add(b); tri.Add(a);
            }
            Mesh mesh = new Mesh();
            mesh.name = name;
            mesh.SetVertices(v); mesh.SetNormals(nrm); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, GenDir + "/Meshes/" + Sanitize(name) + "_" + (int)cx + "_" + (int)cz + ".asset");
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "obj";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }

        static GameObject AddRibbon(Transform parent, string name, float[] pts, Material m, float yLift, float widthMul, float outward, bool vertical)
        {
            int n = pts.Length / 4;
            if (n < 2) return null;
            List<Vector3> v = new List<Vector3>(n * 2);
            List<Vector3> nrm = new List<Vector3>(n * 2);
            List<Vector2> uv = new List<Vector2>(n * 2);
            List<int> tri = new List<int>((n - 1) * 6);
            float dist = 0f;
            for (int i = 0; i < n; i++)
            {
                int a = Mathf.Max(i - 1, 0);
                int b = Mathf.Min(i + 1, n - 1);
                Vector3 t = new Vector3(pts[b * 4] - pts[a * 4], 0f, pts[b * 4 + 2] - pts[a * 4 + 2]);
                if (t.sqrMagnitude < 1e-6f) t = Vector3.forward;
                t.Normalize();
                Vector3 p = new Vector3(pts[i * 4], pts[i * 4 + 1] + yLift, pts[i * 4 + 2]) + t * outward;
                Vector3 side = new Vector3(-t.z, 0f, t.x) * (pts[i * 4 + 3] * 0.5f * widthMul);
                if (i > 0)
                {
                    Vector3 d = new Vector3(pts[i * 4] - pts[(i - 1) * 4], pts[i * 4 + 1] - pts[(i - 1) * 4 + 1], pts[i * 4 + 2] - pts[(i - 1) * 4 + 2]);
                    dist += d.magnitude;
                }
                Vector3 nn = vertical ? new Vector3(t.x, 0.2f, t.z).normalized : Vector3.up;
                v.Add(p - side); v.Add(p + side);
                nrm.Add(nn); nrm.Add(nn);
                uv.Add(new Vector2(0f, dist * 0.12f)); uv.Add(new Vector2(1f, dist * 0.12f));
            }
            for (int i = 0; i < n - 1; i++)
            {
                int a = i * 2;
                tri.Add(a); tri.Add(a + 1); tri.Add(a + 2);
                tri.Add(a + 1); tri.Add(a + 3); tri.Add(a + 2);
            }
            Mesh mesh = new Mesh();
            mesh.name = name;
            mesh.indexFormat = v.Count > 60000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(v); mesh.SetNormals(nrm); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, GenDir + "/Meshes/" + Sanitize(name) + "_" + (int)pts[0] + "_" + (int)pts[2] + ".asset");
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        static void AddMist(Transform parent, Vector3 basePos, Material m)
        {
            List<Vector3> v = new List<Vector3>();
            List<Vector3> nrm = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<int> tri = new List<int>();
            Quad(v, nrm, uv, tri, basePos + new Vector3(0f, 4f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), 15f, 8f);
            Quad(v, nrm, uv, tri, basePos + new Vector3(0f, 4f, 0f), new Vector3(0f, 0f, 1f), new Vector3(0f, 1f, 0f), 15f, 8f);
            Quad(v, nrm, uv, tri, basePos + new Vector3(0f, 0.6f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f), 20f, 20f);
            Mesh mesh = new Mesh();
            mesh.name = "WaterfallMist";
            mesh.SetVertices(v); mesh.SetNormals(nrm); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, GenDir + "/Meshes/Mist_" + (int)basePos.x + "_" + (int)basePos.z + ".asset");
            GameObject go = new GameObject("Waterfall mist");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        static void Quad(List<Vector3> v, List<Vector3> n, List<Vector2> uv, List<int> t, Vector3 c, Vector3 axisU, Vector3 axisV, float w, float h)
        {
            int f = v.Count;
            Vector3 nn = Vector3.Cross(axisU, axisV).normalized;
            v.Add(c - axisU * (w * 0.5f) - axisV * (h * 0.5f)); uv.Add(new Vector2(0f, 0f));
            v.Add(c + axisU * (w * 0.5f) - axisV * (h * 0.5f)); uv.Add(new Vector2(1f, 0f));
            v.Add(c - axisU * (w * 0.5f) + axisV * (h * 0.5f)); uv.Add(new Vector2(0f, 1f));
            v.Add(c + axisU * (w * 0.5f) + axisV * (h * 0.5f)); uv.Add(new Vector2(1f, 1f));
            for (int i = 0; i < 4; i++) n.Add(nn);
            t.Add(f); t.Add(f + 2); t.Add(f + 1);
            t.Add(f + 1); t.Add(f + 2); t.Add(f + 3);
        }

        // ---------------------------------------------------------------- light + fog
        static void SetupAtmosphereAndLight()
        {
            Light sun = null;
            Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            foreach (Light l in lights)
            {
                if (l.type == LightType.Directional) { sun = l; break; }
            }
            if (sun == null)
            {
                GameObject go = new GameObject("Sun");
                sun = go.AddComponent<Light>();
                sun.type = LightType.Directional;
                Undo.RegisterCreatedObjectUndo(go, "Sun");
            }
            sun.transform.rotation = Quaternion.Euler(38f, -52f, 0f);
            sun.color = new Color(1f, 0.96f, 0.88f);
            sun.intensity = 1.2f;
            sun.shadows = LightShadows.Soft;
            RenderSettings.sun = sun;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.00038f;
            RenderSettings.fogColor = new Color(0.66f, 0.74f, 0.85f);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.50f, 0.62f, 0.80f);
            RenderSettings.ambientEquatorColor = new Color(0.42f, 0.46f, 0.50f);
            RenderSettings.ambientGroundColor = new Color(0.22f, 0.22f, 0.20f);
            Camera cam = Camera.main;
            if (cam != null && cam.farClipPlane < 20000f) cam.farClipPlane = 20000f;
        }
    }
}
