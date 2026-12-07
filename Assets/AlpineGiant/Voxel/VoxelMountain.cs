using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace AlpineGiant
{
    public struct ChunkKey : IEquatable<ChunkKey>
    {
        public readonly int x;
        public readonly int y;
        public readonly int z;
        public ChunkKey(int x, int y, int z) { this.x = x; this.y = y; this.z = z; }
        public bool Equals(ChunkKey o) { return x == o.x && y == o.y && z == o.z; }
        public override bool Equals(object obj) { return obj is ChunkKey && Equals((ChunkKey)obj); }
        public override int GetHashCode() { unchecked { return (x * 73856093) ^ (y * 19349663) ^ (z * 83492791); } }
        public override string ToString() { return x + "," + y + "," + z; }
    }

    /// <summary>
    /// Reference implementation of the volumetric mountain: a square region of voxel chunks around the player is
    /// meshed (Surface Nets) from AlpineGiantField on worker threads. Left mouse digs, right mouse fills.
    /// Inside that region the Terrain tiles get holes, so you can tunnel into the hillside and walk into the caves.
    /// </summary>
    [DisallowMultipleComponent]
    public class VoxelMountain : MonoBehaviour
    {
        [Header("Data (the menu assigns these)")]
        public TextAsset heightData;
        public TextAsset worldJson;
        public Material[] materials;

        [Header("Streaming")]
        public Transform follow;
        [Range(2, 8)] public int viewRadiusChunks = 4;
        public int chunkCells = 32;
        public float voxelSize = 1f;
        public int meshesPerFrame = 3;
        public int seed = 1337;

        [Header("Terrain hand-over")]
        public bool hideTerrainUnderChunks = true;
        public bool refreshTerrainCollider = true;

        [Header("Digging  (left mouse = dig, right mouse = fill)")]
        public float digRadius = 3.5f;
        public float digReach = 90f;
        public float digInterval = 0.12f;

        sealed class Edit { public Vector3 c; public float r; public bool add; }

        sealed class Built
        {
            public ChunkKey key;
            public int version;
            public Vector3[] verts;
            public Vector3[] norms;
            public Vector2[] uvs;
            public int[][] tris;
            public byte[] mats;
        }

        sealed class ChunkObj
        {
            public GameObject go;
            public MeshFilter filter;
            public MeshRenderer rend;
            public MeshCollider coll;
        }

        sealed class HoleState
        {
            public Terrain t;
            public int x0, z0, x1, z1;      // currently holed cells [x0,x1) x [z0,z1); empty when x1 <= x0
        }

        AlpineGiantField field;
        WorldData world;
        readonly Dictionary<ChunkKey, ChunkObj> chunks = new Dictionary<ChunkKey, ChunkObj>();
        readonly HashSet<ChunkKey> pending = new HashSet<ChunkKey>();
        readonly HashSet<ChunkKey> processed = new HashSet<ChunkKey>();
        readonly HashSet<ChunkKey> queued = new HashSet<ChunkKey>();
        readonly List<ChunkKey> queue = new List<ChunkKey>();
        readonly Dictionary<ChunkKey, int> versions = new Dictionary<ChunkKey, int>();
        readonly Dictionary<ChunkKey, List<Edit>> edits = new Dictionary<ChunkKey, List<Edit>>();
        readonly ConcurrentQueue<Built> results = new ConcurrentQueue<Built>();
        List<HoleState> holeStates;
        bool noHoleValue = true;
        int running;
        bool haveCenter;
        ChunkKey center;
        float lastY;
        float nextDig;
        bool queueDirty;

        public int ChunkCount { get { return chunks.Count; } }

        void Start()
        {
            if (heightData == null || worldJson == null)
            {
                Debug.LogError("[AlpineGiant] VoxelMountain needs the height data and the world json (use Alpine Giant > Create Underground Sandbox).");
                enabled = false;
                return;
            }
            world = JsonUtility.FromJson<WorldData>(worldJson.text);
            HeightField hf = new HeightField(heightData.bytes, world.worldSize, world.heightRange);
            field = new AlpineGiantField(hf, world, seed);
            EnsureMaterials();
            if (hideTerrainUnderChunks) InitTerrains();
            if (follow == null && Camera.main != null) follow = Camera.main.transform;
        }

        void OnDisable()
        {
            RestoreTerrain();
        }

        void OnDestroy()
        {
            RestoreTerrain();
            foreach (KeyValuePair<ChunkKey, ChunkObj> kv in chunks)
                if (kv.Value.go != null) Destroy(kv.Value.go);
            chunks.Clear();
        }

        // ---------------------------------------------------------------- materials
        void EnsureMaterials()
        {
            bool ok = materials != null && materials.Length >= Rock.Count;
            if (ok) for (int i = 0; i < Rock.Count; i++) if (materials[i] == null) ok = false;
            if (ok) return;
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            Color[] cols =
            {
                new Color(0.50f, 0.49f, 0.47f), new Color(0.50f, 0.44f, 0.38f), new Color(0.56f, 0.49f, 0.43f), new Color(0.20f, 0.16f, 0.10f),
                new Color(0.93f, 0.95f, 0.98f), new Color(0.55f, 0.30f, 0.18f), new Color(0.80f, 0.45f, 0.20f), new Color(0.08f, 0.08f, 0.08f),
                new Color(0.95f, 0.78f, 0.15f), new Color(0.25f, 0.90f, 0.78f)
            };
            materials = new Material[Rock.Count];
            for (int i = 0; i < Rock.Count; i++)
            {
                Material m = new Material(sh);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", cols[i]);
                if (m.HasProperty("_Color")) m.SetColor("_Color", cols[i]);
                materials[i] = m;
            }
        }

        // ---------------------------------------------------------------- update loop
        void Update()
        {
            if (field == null) return;
            Vector3 p = follow != null ? follow.position : transform.position;
            float cw = chunkCells * voxelSize;
            ChunkKey pc = new ChunkKey(Mathf.FloorToInt(p.x / cw), 0, Mathf.FloorToInt(p.z / cw));
            if (!haveCenter || Mathf.Abs(pc.x - center.x) > 1 || Mathf.Abs(pc.z - center.z) > 1 || Mathf.Abs(p.y - lastY) > cw * 2f)
                Refresh(p, pc);
            Pump();
            HandleDig();
        }

        void Refresh(Vector3 p, ChunkKey pc)
        {
            haveCenter = true;
            center = pc;
            lastY = p.y;
            float cw = chunkCells * voxelSize;
            int R = viewRadiusChunks;
            HashSet<ChunkKey> want = new HashSet<ChunkKey>();
            int yFloor = Mathf.FloorToInt(field.BottomY / cw);
            for (int dz = -R; dz <= R; dz++)
            {
                for (int dx = -R; dx <= R; dx++)
                {
                    int cx = pc.x + dx;
                    int cz = pc.z + dz;
                    float x0 = cx * cw;
                    float z0 = cz * cw;
                    float hmin = float.MaxValue, hmax = float.MinValue;
                    for (int i = 0; i <= 4; i++)
                    {
                        for (int j = 0; j <= 4; j++)
                        {
                            float h = field.SurfaceHeight(x0 + cw * i * 0.25f, z0 + cw * j * 0.25f);
                            if (h < hmin) hmin = h;
                            if (h > hmax) hmax = h;
                        }
                    }
                    float lo = hmin - 48f - AlpineGiantField.DetailAmp;
                    float hi = hmax + 12f + AlpineGiantField.DetailAmp;
                    if (Mathf.Abs(dx) <= 1 && Mathf.Abs(dz) <= 1 && p.y - 100f < lo) lo = p.y - 100f;
                    int yMin = Mathf.Max(Mathf.FloorToInt(lo / cw), yFloor);
                    int yMax = Mathf.FloorToInt(hi / cw);
                    for (int cy = yMin; cy <= yMax; cy++) want.Add(new ChunkKey(cx, cy, cz));
                }
            }

            List<ChunkKey> drop = new List<ChunkKey>();
            foreach (KeyValuePair<ChunkKey, ChunkObj> kv in chunks)
                if (!want.Contains(kv.Key)) drop.Add(kv.Key);
            for (int i = 0; i < drop.Count; i++) DestroyChunk(drop[i]);
            List<ChunkKey> forget = new List<ChunkKey>();
            foreach (ChunkKey k in processed) if (!want.Contains(k)) forget.Add(k);
            for (int i = 0; i < forget.Count; i++) processed.Remove(forget[i]);
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                if (!want.Contains(queue[i])) { queued.Remove(queue[i]); queue.RemoveAt(i); }
            }
            foreach (ChunkKey k in want)
            {
                if (processed.Contains(k) || pending.Contains(k) || queued.Contains(k)) continue;
                queued.Add(k);
                queue.Add(k);
            }
            queueDirty = true;
            if (hideTerrainUnderChunks) UpdateHoles(pc);
        }

        float DistToPlayer2(ChunkKey k)
        {
            float cw = chunkCells * voxelSize;
            float dx = (k.x + 0.5f) * cw - lastCenterX;
            float dy = (k.y + 0.5f) * cw - lastY;
            float dz = (k.z + 0.5f) * cw - lastCenterZ;
            return dx * dx + dy * dy + dz * dz;
        }

        float lastCenterX, lastCenterZ;

        void Pump()
        {
            if (follow != null) { lastCenterX = follow.position.x; lastCenterZ = follow.position.z; }
            int maxPar = Mathf.Max(1, SystemInfo.processorCount - 1);
            if (queueDirty && queue.Count > 1)
            {
                queue.Sort((a, b) => DistToPlayer2(b).CompareTo(DistToPlayer2(a)));      // nearest chunk ends up last
                queueDirty = false;
            }
            while (running < maxPar && queue.Count > 0)
            {
                ChunkKey k = queue[queue.Count - 1];
                queue.RemoveAt(queue.Count - 1);
                queued.Remove(k);
                int ver;
                versions.TryGetValue(k, out ver);
                List<Edit> snapshot = null;
                List<Edit> live;
                if (edits.TryGetValue(k, out live)) snapshot = new List<Edit>(live);
                pending.Add(k);
                Interlocked.Increment(ref running);
                ChunkKey kk = k;
                int vv = ver;
                List<Edit> ss = snapshot;
                Task.Run(() =>
                {
                    Built b = null;
                    try { b = Generate(kk, vv, ss); }
                    catch (Exception ex) { Debug.LogException(ex); }
                    if (b == null) { b = new Built(); b.key = kk; b.version = vv; }
                    results.Enqueue(b);
                    Interlocked.Decrement(ref running);
                });
            }
            int meshed = 0;
            Built r;
            while (meshed < meshesPerFrame && results.TryDequeue(out r))
            {
                if (Apply(r)) meshed++;
            }
        }

        // ---------------------------------------------------------------- chunk generation (worker thread)
        Built Generate(ChunkKey k, int version, List<Edit> ed)
        {
            Built res = new Built();
            res.key = k;
            res.version = version;
            float cw = chunkCells * voxelSize;
            int S = chunkCells + 2;
            Vector3 origin = new Vector3(k.x * cw - voxelSize, k.y * cw - voxelSize, k.z * cw - voxelSize);
            float span = (S - 1) * voxelSize;
            float y0 = origin.y, y1 = origin.y + span;

            float hmin = float.MaxValue, hmax = float.MinValue;
            for (int i = 0; i < S; i++)
            {
                for (int j = 0; j < S; j++)
                {
                    float h = field.SurfaceHeight(origin.x + i * voxelSize, origin.z + j * voxelSize);
                    if (h < hmin) hmin = h;
                    if (h > hmax) hmax = h;
                }
            }
            float pad = AlpineGiantField.DetailAmp + 2f * voxelSize + 1f;
            bool hasEdits = ed != null && ed.Count > 0;
            bool touchesFloor = y0 - voxelSize <= field.BottomY && field.BottomY <= y1 + voxelSize;
            Vector3 bmin = new Vector3(origin.x, y0, origin.z);
            Vector3 bmax = new Vector3(origin.x + span, y1, origin.z + span);
            bool caves = field.Caves.MayTouch(bmin, bmax);
            if (!hasEdits && !caves && !touchesFloor)
            {
                if (y0 > hmax + pad) return res;       // all air
                if (y1 < hmin - pad) return res;       // all rock
            }

            float[] d = new float[S * S * S];
            field.FillChunk(d, S, S, S, origin, voxelSize);
            if (hasEdits)
                for (int e = 0; e < ed.Count; e++) ApplyEdit(d, S, origin, ed[e]);

            List<Vector3> verts = new List<Vector3>();
            List<Vector3> norms = new List<Vector3>();
            List<int> tris = new List<int>();
            SurfaceNets.Build(d, S, S, S, voxelSize, origin, verts, norms, tris);
            if (verts.Count == 0 || tris.Count == 0) return res;

            byte[] vm = new byte[verts.Count];
            Vector2[] uv = new Vector2[verts.Count];
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 q = verts[i] - norms[i] * 0.7f;
                vm[i] = field.MaterialAt(q.x, q.y, q.z);
                Vector3 p = verts[i];
                Vector3 n = norms[i];
                float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
                const float inv = 1f / 11f;            // one texture repeat = 11 m
                if (ay >= ax && ay >= az) uv[i] = new Vector2(p.x * inv, p.z * inv);
                else if (ax >= az) uv[i] = new Vector2(p.z * inv, p.y * inv);
                else uv[i] = new Vector2(p.x * inv, p.y * inv);
            }
            List<int>[] by = new List<int>[Rock.Count];
            for (int t = 0; t + 2 < tris.Count; t += 3)
            {
                int m = vm[tris[t]];
                if (by[m] == null) by[m] = new List<int>();
                by[m].Add(tris[t]); by[m].Add(tris[t + 1]); by[m].Add(tris[t + 2]);
            }
            int used = 0;
            for (int m = 0; m < Rock.Count; m++) if (by[m] != null) used++;
            res.tris = new int[used][];
            res.mats = new byte[used];
            int u = 0;
            for (int m = 0; m < Rock.Count; m++)
            {
                if (by[m] == null) continue;
                res.tris[u] = by[m].ToArray();
                res.mats[u] = (byte)m;
                u++;
            }
            res.verts = verts.ToArray();
            res.norms = norms.ToArray();
            res.uvs = uv;
            return res;
        }

        void ApplyEdit(float[] d, int S, Vector3 origin, Edit e)
        {
            float r = e.r + voxelSize * 2f;
            int i0 = Mathf.Max(0, Mathf.FloorToInt((e.c.x - r - origin.x) / voxelSize));
            int i1 = Mathf.Min(S - 1, Mathf.CeilToInt((e.c.x + r - origin.x) / voxelSize));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((e.c.y - r - origin.y) / voxelSize));
            int j1 = Mathf.Min(S - 1, Mathf.CeilToInt((e.c.y + r - origin.y) / voxelSize));
            int k0 = Mathf.Max(0, Mathf.FloorToInt((e.c.z - r - origin.z) / voxelSize));
            int k1 = Mathf.Min(S - 1, Mathf.CeilToInt((e.c.z + r - origin.z) / voxelSize));
            for (int k = k0; k <= k1; k++)
            {
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        float px = origin.x + i * voxelSize - e.c.x;
                        float py = origin.y + j * voxelSize - e.c.y;
                        float pz = origin.z + k * voxelSize - e.c.z;
                        float s = Mathf.Sqrt(px * px + py * py + pz * pz) - e.r;       // sphere SDF, positive outside
                        int idx = i + S * (j + S * k);
                        if (e.add) { if (-s > d[idx]) d[idx] = -s; }
                        else { if (s < d[idx]) d[idx] = s; }
                    }
                }
            }
        }

        // ---------------------------------------------------------------- main-thread mesh creation
        /// <returns>true if a mesh was actually created (counts against the per-frame budget)</returns>
        bool Apply(Built b)
        {
            pending.Remove(b.key);
            int cur;
            versions.TryGetValue(b.key, out cur);
            if (b.version != cur)
            {
                if (!queued.Contains(b.key)) { queued.Add(b.key); queue.Add(b.key); queueDirty = true; }   // an edit arrived meanwhile
                return false;
            }
            processed.Add(b.key);
            if (b.verts == null || b.verts.Length == 0)
            {
                if (chunks.ContainsKey(b.key)) DestroyChunk(b.key);
                return false;
            }
            ChunkObj ch;
            if (!chunks.TryGetValue(b.key, out ch))
            {
                ch = new ChunkObj();
                ch.go = new GameObject("Chunk " + b.key);
                ch.go.transform.SetParent(transform, false);
                ch.filter = ch.go.AddComponent<MeshFilter>();
                ch.rend = ch.go.AddComponent<MeshRenderer>();
                ch.coll = ch.go.AddComponent<MeshCollider>();
                chunks[b.key] = ch;
            }
            Mesh old = ch.filter.sharedMesh;
            Mesh mesh = new Mesh();
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = b.verts;
            mesh.normals = b.norms;
            mesh.uv = b.uvs;
            mesh.subMeshCount = b.tris.Length;
            for (int i = 0; i < b.tris.Length; i++) mesh.SetTriangles(b.tris[i], i);
            mesh.RecalculateBounds();
            ch.filter.sharedMesh = mesh;
            ch.coll.sharedMesh = null;
            ch.coll.sharedMesh = mesh;
            Material[] mats = new Material[b.mats.Length];
            for (int i = 0; i < mats.Length; i++) mats[i] = materials[b.mats[i]];
            ch.rend.sharedMaterials = mats;
            if (old != null) Destroy(old);
            return true;
        }

        void DestroyChunk(ChunkKey k)
        {
            ChunkObj ch;
            if (!chunks.TryGetValue(k, out ch)) return;
            if (ch.filter != null && ch.filter.sharedMesh != null) Destroy(ch.filter.sharedMesh);
            if (ch.go != null) Destroy(ch.go);
            chunks.Remove(k);
        }

        // ---------------------------------------------------------------- digging
        /// <summary>Carve (add = false) or fill (add = true) a sphere of rock. Safe to call from your own game code.</summary>
        public void EditSphere(Vector3 c, float r, bool add)
        {
            Edit e = new Edit();
            e.c = c; e.r = r; e.add = add;
            float cw = chunkCells * voxelSize;
            float m = r + voxelSize * 2.5f;
            int x0 = Mathf.FloorToInt((c.x - m) / cw), x1 = Mathf.FloorToInt((c.x + m) / cw);
            int y0 = Mathf.FloorToInt((c.y - m) / cw), y1 = Mathf.FloorToInt((c.y + m) / cw);
            int z0 = Mathf.FloorToInt((c.z - m) / cw), z1 = Mathf.FloorToInt((c.z + m) / cw);
            for (int x = x0; x <= x1; x++)
            {
                for (int y = y0; y <= y1; y++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        ChunkKey key = new ChunkKey(x, y, z);
                        List<Edit> l;
                        if (!edits.TryGetValue(key, out l)) { l = new List<Edit>(); edits[key] = l; }
                        l.Add(e);
                        int v;
                        versions.TryGetValue(key, out v);
                        versions[key] = v + 1;
                        processed.Remove(key);
                        if (!pending.Contains(key) && !queued.Contains(key)) { queued.Add(key); queue.Add(key); }
                    }
                }
            }
            queueDirty = true;
        }

        void HandleDig()
        {
            bool dig = MouseHeld(0);
            bool fill = MouseHeld(1);
            if (!dig && !fill) return;
            if (Time.time < nextDig) return;
            Camera cam = follow != null ? follow.GetComponentInChildren<Camera>() : null;
            if (cam == null) cam = Camera.main;
            if (cam == null) return;
            RaycastHit hit;
            if (Physics.Raycast(cam.transform.position, cam.transform.forward, out hit, digReach))
            {
                nextDig = Time.time + digInterval;
                Vector3 c = dig ? hit.point + cam.transform.forward * (digRadius * 0.35f) : hit.point + hit.normal * (digRadius * 0.5f);
                EditSphere(c, digRadius, !dig);
            }
        }

        static bool MouseHeld(int button)
        {
#if ENABLE_INPUT_SYSTEM
            UnityEngine.InputSystem.Mouse m = UnityEngine.InputSystem.Mouse.current;
            if (m == null) return false;
            return button == 0 ? m.leftButton.isPressed : m.rightButton.isPressed;
#elif ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetMouseButton(button);
#else
            return false;
#endif
        }

        // ---------------------------------------------------------------- Terrain hand-over (holes under the voxel region)
        void InitTerrains()
        {
            Terrain[] all = FindObjectsByType<Terrain>(FindObjectsSortMode.None);
            holeStates = new List<HoleState>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].terrainData == null) continue;
                HoleState hs = new HoleState();
                hs.t = all[i];
                holeStates.Add(hs);
            }
            if (holeStates.Count > 0)
            {
                bool[,] probe = holeStates[0].t.terrainData.GetHoles(0, 0, 1, 1);
                noHoleValue = probe[0, 0];       // whatever "no hole" is stored as
            }
        }

        void UpdateHoles(ChunkKey pc)
        {
            if (holeStates == null) return;
            float cw = chunkCells * voxelSize;
            int R = viewRadiusChunks;
            float minX = (pc.x - R) * cw + 1.5f, maxX = (pc.x + R + 1) * cw - 1.5f;
            float minZ = (pc.z - R) * cw + 1.5f, maxZ = (pc.z + R + 1) * cw - 1.5f;
            for (int i = 0; i < holeStates.Count; i++)
            {
                HoleState hs = holeStates[i];
                if (hs.t == null) continue;
                TerrainData td = hs.t.terrainData;
                Vector3 o = hs.t.transform.position;
                int res = td.holesResolution;
                float cell = td.size.x / res;
                int nx0 = Mathf.Clamp(Mathf.CeilToInt((minX - o.x) / cell), 0, res);
                int nx1 = Mathf.Clamp(Mathf.FloorToInt((maxX - o.x) / cell), 0, res);
                int nz0 = Mathf.Clamp(Mathf.CeilToInt((minZ - o.z) / cell), 0, res);
                int nz1 = Mathf.Clamp(Mathf.FloorToInt((maxZ - o.z) / cell), 0, res);
                if (nx1 <= nx0 || nz1 <= nz0) { nx0 = nx1 = nz0 = nz1 = 0; }
                if (nx0 == hs.x0 && nx1 == hs.x1 && nz0 == hs.z0 && nz1 == hs.z1) continue;
                SetRect(td, hs.x0, hs.z0, hs.x1, hs.z1, noHoleValue);
                SetRect(td, nx0, nz0, nx1, nz1, !noHoleValue);
                hs.x0 = nx0; hs.x1 = nx1; hs.z0 = nz0; hs.z1 = nz1;
                RefreshCollider(hs.t);
            }
        }

        static void SetRect(TerrainData td, int x0, int z0, int x1, int z1, bool value)
        {
            int w = x1 - x0, h = z1 - z0;
            if (w <= 0 || h <= 0) return;
            bool[,] a = new bool[h, w];
            for (int z = 0; z < h; z++)
                for (int x = 0; x < w; x++)
                    a[z, x] = value;
            td.SetHoles(x0, z0, a);
        }

        void RefreshCollider(Terrain t)
        {
            if (!refreshTerrainCollider) return;
            TerrainCollider tc = t.GetComponent<TerrainCollider>();
            if (tc == null) return;
            TerrainData td = tc.terrainData;
            tc.terrainData = null;
            tc.terrainData = td;
        }

        void RestoreTerrain()
        {
            if (holeStates == null) return;
            for (int i = 0; i < holeStates.Count; i++)
            {
                HoleState hs = holeStates[i];
                if (hs.t == null || hs.t.terrainData == null) continue;
                SetRect(hs.t.terrainData, hs.x0, hs.z0, hs.x1, hs.z1, noHoleValue);
                hs.x0 = hs.x1 = hs.z0 = hs.z1 = 0;
                RefreshCollider(hs.t);
            }
        }

        void OnGUI()
        {
            if (field == null) return;
            GUI.Label(new Rect(12, 10, 900, 24),
                "Alpine Giant underground sandbox   |   LMB dig   RMB fill   WASD fly   Shift fast   Esc free cursor   |   chunks " +
                chunks.Count + "   queue " + (queue.Count + running));
        }
    }
}
