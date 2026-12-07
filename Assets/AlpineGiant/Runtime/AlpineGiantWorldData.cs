using System;
using UnityEngine;

namespace AlpineGiant
{
    [Serializable] public class PeakInfo { public string name; public float x; public float y; public float z; }
    [Serializable] public class LakeInfo { public string name; public float x; public float y; public float z; public float radius; }
    [Serializable] public class PoolInfo { public float x; public float y; public float z; public float radius; }
    /// <summary>pts = x, waterSurfaceY, z, width (4 floats per point)</summary>
    [Serializable] public class StreamInfo { public string name; public float[] pts; }
    [Serializable] public class WaterfallInfo { public string name; public float drop; public float[] pts; }
    /// <summary>nodes = x, y, z, radius (4 floats per node); edges = pairs of node indices</summary>
    [Serializable] public class CaveInfo { public string kind; public float[] nodes; public int[] edges; }
    [Serializable] public class OreZoneInfo { public string ore; public float x; public float y; public float z; public float rx; public float ry; public float rz; public float richness; }

    /// <summary>Everything in AlpineGiant_World.json (written by Tools/generate_mountain.py).</summary>
    [Serializable]
    public class WorldData
    {
        public float worldSize;
        public float heightRange;
        public int heightRes;
        public int splatRes;
        public float baseElevation;
        public float bottomElevation;
        public float summit;
        public int treeCount;
        public string[] layers;
        public PeakInfo[] peaks;
        public LakeInfo[] lakes;
        public PoolInfo[] pools;
        public StreamInfo[] streams;
        public WaterfallInfo[] waterfalls;
        public CaveInfo[] caves;
        public OreZoneInfo[] oreZones;
    }

    /// <summary>16-bit heightmap (little endian, row 0 = southern edge, column 0 = western edge).</summary>
    public sealed class HeightField
    {
        public readonly int N;
        public readonly float WorldSize;
        public readonly float HeightRange;
        readonly ushort[] data;
        readonly float half;
        readonly float inv;
        readonly float scale;

        public HeightField(byte[] bytes, float worldSize, float heightRange)
        {
            N = (int)Math.Round(Math.Sqrt(bytes.Length / 2.0));
            if (N * N * 2 != bytes.Length)
                throw new ArgumentException("Heightmap is not a square of 16-bit samples.");
            data = new ushort[N * N];
            Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
            WorldSize = worldSize;
            HeightRange = heightRange;
            half = worldSize * 0.5f;
            inv = (N - 1) / worldSize;
            scale = heightRange / 65535f;
        }

        public ushort Raw(int ix, int iz) { return data[iz * N + ix]; }

        /// <summary>Bilinear height in metres at world (x, z).</summary>
        public float Sample(float x, float z)
        {
            float fx = (x + half) * inv;
            float fz = (z + half) * inv;
            if (fx < 0f) fx = 0f; else if (fx > N - 1.001f) fx = N - 1.001f;
            if (fz < 0f) fz = 0f; else if (fz > N - 1.001f) fz = N - 1.001f;
            int ix = (int)fx;
            int iz = (int)fz;
            float tx = fx - ix;
            float tz = fz - iz;
            int i0 = iz * N + ix;
            float h00 = data[i0];
            float h10 = data[i0 + 1];
            float h01 = data[i0 + N];
            float h11 = data[i0 + N + 1];
            return ((h00 + (h10 - h00) * tx) * (1f - tz) + (h01 + (h11 - h01) * tx) * tz) * scale;
        }

        /// <summary>Height plus surface gradient (dh/dx, dh/dz).</summary>
        public float SampleWithGradient(float x, float z, out float gx, out float gz)
        {
            float fx = (x + half) * inv;
            float fz = (z + half) * inv;
            if (fx < 0f) fx = 0f; else if (fx > N - 1.001f) fx = N - 1.001f;
            if (fz < 0f) fz = 0f; else if (fz > N - 1.001f) fz = N - 1.001f;
            int ix = (int)fx;
            int iz = (int)fz;
            float tx = fx - ix;
            float tz = fz - iz;
            int i0 = iz * N + ix;
            float h00 = data[i0] * scale;
            float h10 = data[i0 + 1] * scale;
            float h01 = data[i0 + N] * scale;
            float h11 = data[i0 + N + 1] * scale;
            float cell = WorldSize / (N - 1);
            gx = ((h10 - h00) * (1f - tz) + (h11 - h01) * tz) / cell;
            gz = ((h01 - h00) * (1f - tx) + (h11 - h10) * tx) / cell;
            return (h00 + (h10 - h00) * tx) * (1f - tz) + (h01 + (h11 - h01) * tx) * tz;
        }
    }
}
