using System;
using System.Collections.Generic;
using UnityEngine;

namespace AlpineGiant
{
    /// <summary>Material ids returned by AlpineGiantField.MaterialAt (index into VoxelMountain.materials).</summary>
    public static class Rock
    {
        public const byte Granite = 0;
        public const byte Weathered = 1;
        public const byte Layered = 2;
        public const byte Soil = 3;
        public const byte Snow = 4;
        public const byte Iron = 5;
        public const byte Copper = 6;
        public const byte Coal = 7;
        public const byte Gold = 8;
        public const byte Crystal = 9;
        public const int Count = 10;

        public static byte OreId(string ore)
        {
            switch (ore)
            {
                case "iron": return Iron;
                case "copper": return Copper;
                case "coal": return Coal;
                case "gold": return Gold;
                case "crystal": return Crystal;
                default: return 255;
            }
        }
    }

    /// <summary>Classic improved Perlin noise. Immutable after construction => safe to call from many threads.</summary>
    public sealed class Noise3
    {
        readonly byte[] p = new byte[512];

        public Noise3(int seed)
        {
            byte[] perm = new byte[256];
            for (int i = 0; i < 256; i++) perm[i] = (byte)i;
            System.Random rng = new System.Random(seed);
            for (int i = 255; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                byte t = perm[i]; perm[i] = perm[j]; perm[j] = t;
            }
            for (int i = 0; i < 512; i++) p[i] = perm[i & 255];
        }

        static float Fade(float t) { return t * t * t * (t * (t * 6f - 15f) + 10f); }
        static float Lerp(float a, float b, float t) { return a + t * (b - a); }

        static float Grad(int hash, float x, float y, float z)
        {
            int h = hash & 15;
            float u = h < 8 ? x : y;
            float v = h < 4 ? y : (h == 12 || h == 14 ? x : z);
            return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
        }

        /// <summary>Value in roughly [-1, 1].</summary>
        public float Perlin(float x, float y, float z)
        {
            float fx = (float)Math.Floor(x);
            float fy = (float)Math.Floor(y);
            float fz = (float)Math.Floor(z);
            int X = (int)fx & 255;
            int Y = (int)fy & 255;
            int Z = (int)fz & 255;
            x -= fx; y -= fy; z -= fz;
            float u = Fade(x), v = Fade(y), w = Fade(z);
            int A = p[X] + Y, AA = p[A] + Z, AB = p[A + 1] + Z;
            int B = p[X + 1] + Y, BA = p[B] + Z, BB = p[B + 1] + Z;
            return Lerp(
                Lerp(Lerp(Grad(p[AA], x, y, z), Grad(p[BA], x - 1f, y, z), u),
                     Lerp(Grad(p[AB], x, y - 1f, z), Grad(p[BB], x - 1f, y - 1f, z), u), v),
                Lerp(Lerp(Grad(p[AA + 1], x, y, z - 1f), Grad(p[BA + 1], x - 1f, y, z - 1f), u),
                     Lerp(Grad(p[AB + 1], x, y - 1f, z - 1f), Grad(p[BB + 1], x - 1f, y - 1f, z - 1f), u), v), w);
        }
    }

    /// <summary>All caves, halls and tunnels as capsules in a spatial hash, evaluated as a signed distance (negative = hollow).</summary>
    public sealed class CaveSet
    {
        struct Seg { public float ax, ay, az, bx, by, bz, ra, rb; }

        readonly Seg[] segs;
        readonly Dictionary<long, int[]> grid = new Dictionary<long, int[]>();
        const float CellSize = 96f;
        const float Margin = 26f;     // room for the wall noise + smooth blending

        public int SegmentCount { get { return segs.Length; } }

        public CaveSet(CaveInfo[] caves)
        {
            List<Seg> list = new List<Seg>();
            if (caves != null)
            {
                foreach (CaveInfo c in caves)
                {
                    if (c.nodes == null || c.edges == null) continue;
                    for (int e = 0; e + 1 < c.edges.Length; e += 2)
                    {
                        int a = c.edges[e] * 4;
                        int b = c.edges[e + 1] * 4;
                        Seg s = new Seg();
                        s.ax = c.nodes[a]; s.ay = c.nodes[a + 1]; s.az = c.nodes[a + 2]; s.ra = c.nodes[a + 3];
                        s.bx = c.nodes[b]; s.by = c.nodes[b + 1]; s.bz = c.nodes[b + 2]; s.rb = c.nodes[b + 3];
                        list.Add(s);
                    }
                }
            }
            segs = list.ToArray();
            Dictionary<long, List<int>> tmp = new Dictionary<long, List<int>>();
            for (int i = 0; i < segs.Length; i++)
            {
                Seg s = segs[i];
                float r = Mathf.Max(s.ra, s.rb) + Margin;
                int x0 = Cell(Mathf.Min(s.ax, s.bx) - r), x1 = Cell(Mathf.Max(s.ax, s.bx) + r);
                int y0 = Cell(Mathf.Min(s.ay, s.by) - r), y1 = Cell(Mathf.Max(s.ay, s.by) + r);
                int z0 = Cell(Mathf.Min(s.az, s.bz) - r), z1 = Cell(Mathf.Max(s.az, s.bz) + r);
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        for (int z = z0; z <= z1; z++)
                        {
                            long key = Key(x, y, z);
                            List<int> l;
                            if (!tmp.TryGetValue(key, out l)) { l = new List<int>(); tmp[key] = l; }
                            l.Add(i);
                        }
            }
            foreach (KeyValuePair<long, List<int>> kv in tmp) grid[kv.Key] = kv.Value.ToArray();
        }

        static int Cell(float v) { return Mathf.FloorToInt(v / CellSize); }
        static long Key(int x, int y, int z) { return ((long)(x + 2048) << 42) | ((long)(y + 2048) << 21) | (long)(z + 2048); }

        /// <summary>true if the 96 m grid cell containing the point has any cave geometry nearby</summary>
        public bool Near(float x, float y, float z) { return grid.ContainsKey(Key(Cell(x), Cell(y), Cell(z))); }

        /// <summary>true if any cave geometry may touch the box</summary>
        public bool MayTouch(Vector3 min, Vector3 max)
        {
            int x0 = Cell(min.x), x1 = Cell(max.x), y0 = Cell(min.y), y1 = Cell(max.y), z0 = Cell(min.z), z1 = Cell(max.z);
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = z0; z <= z1; z++)
                        if (grid.ContainsKey(Key(x, y, z))) return true;
            return false;
        }

        static float SmoothMin(float a, float b, float k)
        {
            if (a >= 1e5f) return b;
            float h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(b, a, h) - k * h * (1f - h);
        }

        /// <summary>Signed distance to the nearest cave wall (negative inside a cave). 1e6 when no cave is near.</summary>
        public float Sdf(float x, float y, float z, Noise3 noise)
        {
            int[] list;
            if (!grid.TryGetValue(Key(Cell(x), Cell(y), Cell(z)), out list)) return 1e6f;
            float best = 1e6f;
            for (int k = 0; k < list.Length; k++)
            {
                Seg s = segs[list[k]];
                float abx = s.bx - s.ax, aby = s.by - s.ay, abz = s.bz - s.az;
                float apx = x - s.ax, apy = y - s.ay, apz = z - s.az;
                float l2 = abx * abx + aby * aby + abz * abz;
                float t = l2 > 1e-6f ? (apx * abx + apy * aby + apz * abz) / l2 : 0f;
                if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                float dx = apx - abx * t, dy = apy - aby * t, dz = apz - abz * t;
                float d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz) - (s.ra + (s.rb - s.ra) * t);
                best = SmoothMin(best, d, 5f);
            }
            float wall = 3.2f * noise.Perlin(x * 0.07f, y * 0.07f, z * 0.07f) + 1.1f * noise.Perlin(x * 0.21f, y * 0.21f, z * 0.21f);
            return best + wall;
        }
    }

    /// <summary>
    /// The whole mountain as one signed density function: positive = solid rock, negative = air / cave.
    /// surface = the 16-bit heightmap + 3D rock noise, minus the cave network, floor at bottomElevation.
    /// Pure functions of position => deterministic, thread safe, any chunk can be rebuilt at any time.
    /// </summary>
    public sealed class AlpineGiantField
    {
        public readonly HeightField Height;
        public readonly CaveSet Caves;
        public readonly Noise3 Noise;
        public readonly float BottomY;
        public const float DetailAmp = 3.2f;
        readonly OreZoneInfo[] ores;

        public AlpineGiantField(HeightField hf, WorldData world, int seed)
        {
            Height = hf;
            Noise = new Noise3(seed);
            Caves = new CaveSet(world.caves);
            ores = world.oreZones != null ? world.oreZones : new OreZoneInfo[0];
            BottomY = world.bottomElevation;
        }

        float Detail(float x, float y, float z)
        {
            return DetailAmp * (Noise.Perlin(x * 0.022f, y * 0.022f, z * 0.022f)
                              + 0.5f * Noise.Perlin(x * 0.053f + 17f, y * 0.053f, z * 0.053f)
                              + 0.25f * Noise.Perlin(x * 0.125f, y * 0.125f + 5f, z * 0.125f)) / 1.75f;
        }

        public float SurfaceHeight(float x, float z) { return Height.Sample(x, z); }

        /// <summary>Density at one point (slow path; chunks use FillChunk).</summary>
        public float Density(float x, float y, float z)
        {
            float gx, gz;
            float h = Height.SampleWithGradient(x, z, out gx, out gz);
            float k = 1f / Mathf.Sqrt(1f + gx * gx + gz * gz);
            float d = (h + Detail(x, y, z) - y) * k;
            float fl = y - BottomY;
            if (fl < d) d = fl;
            float c = Caves.Sdf(x, y, z, Noise);
            return c < d ? c : d;
        }

        /// <summary>
        /// Fill sx*sy*sz samples, index = x + sx*(y + sy*z), sample (0,0,0) sits at 'origin', spacing 'voxel'.
        /// Same values as Density(), but the heightmap lookup is shared by every sample in a column.
        /// </summary>
        public void FillChunk(float[] dst, int sx, int sy, int sz, Vector3 origin, float voxel)
        {
            float band = DetailAmp + 2f * voxel;
            for (int k = 0; k < sz; k++)
            {
                float z = origin.z + k * voxel;
                for (int i = 0; i < sx; i++)
                {
                    float x = origin.x + i * voxel;
                    float gx, gz;
                    float h = Height.SampleWithGradient(x, z, out gx, out gz);
                    float kk = 1f / Mathf.Sqrt(1f + gx * gx + gz * gz);
                    for (int j = 0; j < sy; j++)
                    {
                        float y = origin.y + j * voxel;
                        float d;
                        if (y > h + band || y < h - band) d = (h - y) * kk;
                        else d = (h + Detail(x, y, z) - y) * kk;
                        float fl = y - BottomY;
                        if (fl < d) d = fl;
                        float c = Caves.Sdf(x, y, z, Noise);
                        if (c < d) d = c;
                        dst[i + sx * (j + sy * k)] = d;
                    }
                }
            }
        }

        /// <summary>Rock type at a point inside (or just under the skin of) the mountain.</summary>
        public byte MaterialAt(float x, float y, float z)
        {
            float gx, gz;
            float h = Height.SampleWithGradient(x, z, out gx, out gz);
            float depth = h - y;
            if (depth > 7f)
            {
                byte ore = OreAt(x, y, z);
                if (ore != 255) return ore;
            }
            float slope = Mathf.Sqrt(gx * gx + gz * gz);
            if (depth < 2.2f && slope < 0.65f)
            {
                if (h > 2150f + 90f * Noise.Perlin(x * 0.004f, 3.3f, z * 0.004f)) return Rock.Snow;
                if (h < 1750f) return Rock.Soil;
            }
            float zone = Noise.Perlin(x * 0.0016f, y * 0.0016f + 7f, z * 0.0016f);
            if (zone > 0.12f) return Rock.Layered;
            if (depth < 14f && (zone < -0.15f || h < 1100f)) return Rock.Weathered;
            return Rock.Granite;
        }

        byte OreAt(float x, float y, float z)
        {
            for (int i = 0; i < ores.Length; i++)
            {
                OreZoneInfo o = ores[i];
                float dx = (x - o.x) / o.rx, dy = (y - o.y) / o.ry, dz = (z - o.z) / o.rz;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= 1f) continue;
                float vein = 0.5f + 0.5f * (Noise.Perlin(x * 0.05f, y * 0.05f, z * 0.05f) + 0.5f * Noise.Perlin(x * 0.11f, y * 0.11f, z * 0.11f)) / 1.5f;
                float thr = 0.80f - 0.45f * o.richness * (1f - d2);
                if (vein > thr) return Rock.OreId(o.ore);
            }
            return 255;
        }
    }
}
