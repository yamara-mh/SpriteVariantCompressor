using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>EASU の計算 (Easu.Sample と同じ式) の Burst 版。色は乗算済み RGBA。</summary>
    internal static unsafe class EasuBurst
    {
        /// <summary>画像 d (nw × nh) の、テクセル (x0, y0) から (tx, ty) の位置の色。端は伸ばす。</summary>
        internal static float4 At(float4* d, int nw, int nh, int x0, int y0, float tx, float ty)
        {
            var c = stackalloc float4[12];
            if (x0 >= 1 && y0 >= 1 && x0 + 2 < nw && y0 + 2 < nh)
            {
                float4* p = d + y0 * nw + x0;
                c[0] = p[-nw]; c[1] = p[1 - nw];
                c[2] = p[-1]; c[3] = p[0]; c[4] = p[1]; c[5] = p[2];
                p += nw;
                c[6] = p[-1]; c[7] = p[0]; c[8] = p[1]; c[9] = p[2];
                c[10] = p[nw]; c[11] = p[nw + 1];
            }
            else
            {
                int xm = nw - 1, ym = nh - 1;
                int xa = math.clamp(x0 - 1, 0, xm), xb = math.clamp(x0, 0, xm), xc = math.clamp(x0 + 1, 0, xm), xd = math.clamp(x0 + 2, 0, xm);
                float4* ya = d + math.clamp(y0 - 1, 0, ym) * nw, yb = d + math.clamp(y0, 0, ym) * nw, yc = d + math.clamp(y0 + 1, 0, ym) * nw, yd = d + math.clamp(y0 + 2, 0, ym) * nw;
                c[0] = ya[xb]; c[1] = ya[xc];
                c[2] = yb[xa]; c[3] = yb[xb]; c[4] = yb[xc]; c[5] = yb[xd];
                c[6] = yc[xa]; c[7] = yc[xb]; c[8] = yc[xc]; c[9] = yc[xd];
                c[10] = yd[xb]; c[11] = yd[xc];
            }

            return Sample(c, tx, ty);
        }

        /// <summary>c = 12 テクセル (Easu.TapX・TapY の順)。</summary>
        internal static float4 Sample(float4* c, float tx, float ty)
        {
            var l = stackalloc float[12];
            for (int t = 0; t < 12; t++) l[t] = math.dot(c[t].xyz, new float3(0.5f, 1f, 0.5f));
            float2 dir = 0;
            float len = 0;
            Set(l[0], l[2], l[3], l[4], l[7], (1 - tx) * (1 - ty), ref dir, ref len);
            Set(l[1], l[3], l[4], l[5], l[8], tx * (1 - ty), ref dir, ref len);
            Set(l[3], l[6], l[7], l[8], l[10], (1 - tx) * ty, ref dir, ref len);
            Set(l[4], l[7], l[8], l[9], l[11], tx * ty, ref dir, ref len);
            float dr = math.dot(dir, dir);
            dir = dr < 1f / 32768f ? new float2(1, 0) : dir * (1f / math.sqrt(dr));
            len *= 0.5f;
            len *= len;
            float stretch = math.dot(dir, dir) / math.max(math.abs(dir.x), math.abs(dir.y));
            float l2x = 1 + (stretch - 1) * len, l2y = 1 - 0.5f * len;
            float lob = 0.5f + ((1f / 4f - 0.04f) - 0.5f) * len, clp = 1f / lob;
            // 12 テクセルの重みを 4 つずつまとめて求める
            float4 w0 = Weights(new float4(0, 1, -1, 0) - tx, new float4(-1, -1, 0, 0) - ty, dir, l2x, l2y, lob, clp);
            float4 w1 = Weights(new float4(1, 2, -1, 0) - tx, new float4(0, 0, 1, 1) - ty, dir, l2x, l2y, lob, clp);
            float4 w2 = Weights(new float4(1, 2, 0, 1) - tx, new float4(1, 1, 2, 2) - ty, dir, l2x, l2y, lob, clp);
            float4 sum = c[0] * w0.x + c[1] * w0.y + c[2] * w0.z + c[3] * w0.w + c[4] * w1.x + c[5] * w1.y + c[6] * w1.z + c[7] * w1.w
                         + c[8] * w2.x + c[9] * w2.y + c[10] * w2.z + c[11] * w2.w;
            sum /= math.csum(w0) + math.csum(w1) + math.csum(w2);
            return math.clamp(sum, math.min(math.min(c[3], c[4]), math.min(c[7], c[8])), math.max(math.max(c[3], c[4]), math.max(c[7], c[8])));
        }

        static float4 Weights(float4 ox, float4 oy, float2 dir, float l2x, float l2y, float lob, float clp)
        {
            float4 vx = (ox * dir.x + oy * dir.y) * l2x, vy = (-ox * dir.y + oy * dir.x) * l2y;
            float4 d2 = math.min(vx * vx + vy * vy, clp);
            float4 b = 2f / 5f * d2 - 1, a = lob * d2 - 1;
            return (25f / 16f * (b * b) - (25f / 16f - 1f)) * (a * a);
        }

        static void Set(float lA, float lB, float lC, float lD, float lE, float w, ref float2 dir, ref float len)
        {
            float dx = lD - lB, dy = lE - lA;
            float lx = math.saturate(math.abs(dx) / math.max(math.max(math.abs(lD - lC), math.abs(lC - lB)), 1e-8f));
            float ly = math.saturate(math.abs(dy) / math.max(math.max(math.abs(lE - lC), math.abs(lC - lA)), 1e-8f));
            dir += new float2(dx, dy) * w;
            len += (lx * lx + ly * ly) * w;
        }

        [BurstCompile(CompileSynchronously = true)]
        internal struct StretchJob : IJobParallelFor
        {
            [NativeDisableUnsafePtrRestriction] public float4* d, res;
            public int nw, nh, W, H;
            /// <summary>res の先頭の行 (一部の行だけ作るとき)。</summary>
            public int first;

            public void Execute(int row)
            {
                int y = first + row;
                double sy = (y + 0.5) * nh / H - 0.5;
                int y0 = (int)math.floor(sy);
                for (int x = 0; x < W; x++)
                {
                    double sx = (x + 0.5) * nw / W - 0.5;
                    int x0 = (int)math.floor(sx);
                    res[row * W + x] = At(d, nw, nh, x0, y0, (float)(sx - x0), (float)(sy - y0));
                }
            }
        }

        /// <summary>画像 d を W × H に引き伸ばした絵の、first 行目から rows 行だけを res に入れる。</summary>
        internal static void StretchRows(float[] d, int nw, int nh, int W, int H, int first, int rows, float[] res)
        {
            fixed (float* a = d, b = res)
                new StretchJob { d = (float4*)a, res = (float4*)b, nw = nw, nh = nh, W = W, H = H, first = first }.Schedule(rows, 4).Complete();
        }

        /// <summary>画像 (乗算済み RGBA、nw × nh) を W × H に引き伸ばす。</summary>
        internal static float[] Stretch(float[] d, int nw, int nh, int W, int H)
        {
            var res = new float[W * H * 4];
            fixed (float* a = d, b = res)
                new StretchJob { d = (float4*)a, res = (float4*)b, nw = nw, nh = nh, W = W, H = H }.Schedule(H, 4).Complete();
            return res;
        }
    }
}
