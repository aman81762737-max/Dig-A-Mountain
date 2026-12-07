using System;
using System.Collections.Generic;
using UnityEngine;

namespace AlpineGiant
{
    /// <summary>
    /// Naive Surface Nets over a density grid (positive = solid).
    /// The grid has sx*sy*sz samples, index = x + sx*(y + sy*z). A chunk of C cells passes C+2 samples per axis:
    /// sample 0 is the neighbour's last owned sample and sample C+1 is the next chunk's first, so every chunk
    /// emits exactly the quads whose edge starts on one of ITS samples (1..C) => neighbouring chunks meet without cracks.
    /// </summary>
    public static class SurfaceNets
    {
        static readonly int[] EdgeA = { 0, 2, 4, 6, 0, 1, 4, 5, 0, 1, 2, 3 };
        static readonly int[] EdgeB = { 1, 3, 5, 7, 2, 3, 6, 7, 4, 5, 6, 7 };

        static Vector3 SampleGrad(float[] d, int sx, int sy, int sz, int i, int j, int k)
        {
            int i0 = i > 0 ? i - 1 : 0, i1 = i < sx - 1 ? i + 1 : sx - 1;
            int j0 = j > 0 ? j - 1 : 0, j1 = j < sy - 1 ? j + 1 : sy - 1;
            int k0 = k > 0 ? k - 1 : 0, k1 = k < sz - 1 ? k + 1 : sz - 1;
            float gx = (d[i1 + sx * (j + sy * k)] - d[i0 + sx * (j + sy * k)]) / (i1 - i0);
            float gy = (d[i + sx * (j1 + sy * k)] - d[i + sx * (j0 + sy * k)]) / (j1 - j0);
            float gz = (d[i + sx * (j + sy * k1)] - d[i + sx * (j + sy * k0)]) / (k1 - k0);
            return new Vector3(gx, gy, gz);
        }

        public static void Build(float[] d, int sx, int sy, int sz, float voxel, Vector3 origin,
                                 List<Vector3> verts, List<Vector3> norms, List<int> tris)
        {
            int cx = sx - 1, cy = sy - 1, cz = sz - 1;
            int[] cell = new int[cx * cy * cz];
            for (int i = 0; i < cell.Length; i++) cell[i] = -1;
            float[] c = new float[8];
            int sY = sx, sZ = sx * sy;

            for (int z = 0; z < cz; z++)
            {
                for (int y = 0; y < cy; y++)
                {
                    for (int x = 0; x < cx; x++)
                    {
                        int b = x + sx * (y + sy * z);
                        c[0] = d[b]; c[1] = d[b + 1]; c[2] = d[b + sY]; c[3] = d[b + sY + 1];
                        c[4] = d[b + sZ]; c[5] = d[b + sZ + 1]; c[6] = d[b + sZ + sY]; c[7] = d[b + sZ + sY + 1];
                        int mask = 0;
                        for (int k = 0; k < 8; k++) if (c[k] > 0f) mask |= 1 << k;
                        if (mask == 0 || mask == 255) continue;

                        float px = 0f, py = 0f, pz = 0f;
                        int cnt = 0;
                        for (int e = 0; e < 12; e++)
                        {
                            int ia = EdgeA[e], ib = EdgeB[e];
                            float da = c[ia], db = c[ib];
                            if ((da > 0f) == (db > 0f)) continue;
                            float t = da / (da - db);
                            px += (ia & 1) + ((ib & 1) - (ia & 1)) * t;
                            py += ((ia >> 1) & 1) + (((ib >> 1) & 1) - ((ia >> 1) & 1)) * t;
                            pz += ((ia >> 2) & 1) + (((ib >> 2) & 1) - ((ia >> 2) & 1)) * t;
                            cnt++;
                        }
                        float inv = 1f / cnt;
                        px *= inv; py *= inv; pz *= inv;

                        Vector3 g = Vector3.zero;
                        for (int k = 0; k < 8; k++)
                        {
                            float wx = (k & 1) != 0 ? px : 1f - px;
                            float wy = ((k >> 1) & 1) != 0 ? py : 1f - py;
                            float wz = ((k >> 2) & 1) != 0 ? pz : 1f - pz;
                            g += SampleGrad(d, sx, sy, sz, x + (k & 1), y + ((k >> 1) & 1), z + ((k >> 2) & 1)) * (wx * wy * wz);
                        }
                        Vector3 n = -g;
                        float len = n.magnitude;
                        n = len > 1e-8f ? n / len : Vector3.up;

                        cell[x + cx * (y + cy * z)] = verts.Count;
                        verts.Add(new Vector3(origin.x + (x + px) * voxel, origin.y + (y + py) * voxel, origin.z + (z + pz) * voxel));
                        norms.Add(n);
                    }
                }
            }

            for (int z = 1; z < sz - 1; z++)
            {
                for (int y = 1; y < sy - 1; y++)
                {
                    for (int x = 1; x < sx - 1; x++)
                    {
                        int b = x + sx * (y + sy * z);
                        bool s0 = d[b] > 0f;

                        if (s0 != (d[b + 1] > 0f))
                        {
                            int A = cell[x + cx * ((y - 1) + cy * (z - 1))];
                            int B = cell[x + cx * (y + cy * (z - 1))];
                            int C = cell[x + cx * (y + cy * z)];
                            int D = cell[x + cx * ((y - 1) + cy * z)];
                            Quad(tris, A, B, C, D, s0);
                        }
                        if (s0 != (d[b + sY] > 0f))
                        {
                            int A = cell[(x - 1) + cx * (y + cy * (z - 1))];
                            int B = cell[(x - 1) + cx * (y + cy * z)];
                            int C = cell[x + cx * (y + cy * z)];
                            int D = cell[x + cx * (y + cy * (z - 1))];
                            Quad(tris, A, B, C, D, s0);
                        }
                        if (s0 != (d[b + sZ] > 0f))
                        {
                            int A = cell[x + cx * ((y - 1) + cy * z)];
                            int B = cell[x + cx * (y + cy * z)];
                            int C = cell[(x - 1) + cx * (y + cy * z)];
                            int D = cell[(x - 1) + cx * ((y - 1) + cy * z)];
                            Quad(tris, A, B, C, D, s0);
                        }
                    }
                }
            }
        }

        static void Quad(List<int> t, int A, int B, int C, int D, bool solidAtMin)
        {
            if (A < 0 || B < 0 || C < 0 || D < 0) return;
            if (solidAtMin)
            {
                t.Add(A); t.Add(B); t.Add(C);
                t.Add(A); t.Add(C); t.Add(D);
            }
            else
            {
                t.Add(A); t.Add(C); t.Add(B);
                t.Add(A); t.Add(D); t.Add(C);
            }
        }
    }
}
