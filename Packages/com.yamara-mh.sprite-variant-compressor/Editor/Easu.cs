using System;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 拡大の補間「FSR 1 (EASU)」の計算 (シェーダーの SVC_Easu と同じ)。AMD FidelityFX Super Resolution 1 の EASU
    /// (Edge Adaptive Spatial Upsampling。MIT License, Copyright (c) 2021 Advanced Micro Devices, Inc.) の考え方を、
    /// インデックス → パレットの色にしてから混ぜる形に書き直したもの。
    /// まわり 12 テクセルの明るさから境目の向きと強さを求め、境目に沿って伸ばした Lanczos 2 に近い重みで混ぜる。
    /// 結果は真ん中の 4 テクセルの最小〜最大に収める (リンギングが出ない。のりしろ 1 テクセルの外の色は、その範囲を超えて混ざらない)。
    /// </summary>
    internal static class Easu
    {
        // 12 テクセルの位置 (左上の真ん中のテクセル f からのずれ)。
        //     b c
        //   e f g h
        //   i j k l
        //     n o
        internal static readonly int[] TapX = { 0, 1, -1, 0, 1, 2, -1, 0, 1, 2, 0, 1 };
        internal static readonly int[] TapY = { -1, -1, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2 };
        const int B = 0, C = 1, E = 2, F = 3, G = 4, H = 5, I = 6, J = 7, K = 8, L = 9, N = 10, O = 11;

        /// <summary>
        /// c[t] = 12 テクセルの乗算済み RGBA (t は TapX/TapY の順)。tx, ty = f からの位置 (0〜1)。結果を r, g, b, a に。
        /// </summary>
        internal static void Sample(Vector4[] c, float tx, float ty, out float r, out float g, out float b, out float a)
        {
            Span<float> lum = stackalloc float[12];
            for (int t = 0; t < 12; t++) lum[t] = 0.5f * c[t].x + c[t].y + 0.5f * c[t].z;
            float dirX = 0, dirY = 0, len = 0;
            Set(lum, B, E, F, G, J, (1 - tx) * (1 - ty), ref dirX, ref dirY, ref len);
            Set(lum, C, F, G, H, K, tx * (1 - ty), ref dirX, ref dirY, ref len);
            Set(lum, F, I, J, K, N, (1 - tx) * ty, ref dirX, ref dirY, ref len);
            Set(lum, G, J, K, L, O, tx * ty, ref dirX, ref dirY, ref len);

            float dr = dirX * dirX + dirY * dirY;
            if (dr < 1f / 32768f)
            {
                dirX = 1;
                dirY = 0;
            }
            else
            {
                float rs = 1f / Mathf.Sqrt(dr);
                dirX *= rs;
                dirY *= rs;
            }

            len *= 0.5f;
            len *= len;
            float stretch = (dirX * dirX + dirY * dirY) / Math.Max(Math.Abs(dirX), Math.Abs(dirY));
            float l2x = 1 + (stretch - 1) * len, l2y = 1 - 0.5f * len;
            float lob = 0.5f + ((1f / 4f - 0.04f) - 0.5f) * len, clp = 1f / lob;

            float ar = 0, ag = 0, ab = 0, aa = 0, aw = 0;
            for (int t = 0; t < 12; t++)
            {
                float ox = TapX[t] - tx, oy = TapY[t] - ty;
                float vx = (ox * dirX + oy * dirY) * l2x, vy = (-ox * dirY + oy * dirX) * l2y;
                float d2 = Math.Min(vx * vx + vy * vy, clp);
                float wB = 2f / 5f * d2 - 1, wA = lob * d2 - 1;
                wB *= wB;
                wA *= wA;
                float w = (25f / 16f * wB - (25f / 16f - 1f)) * wA;
                ar += c[t].x * w;
                ag += c[t].y * w;
                ab += c[t].z * w;
                aa += c[t].w * w;
                aw += w;
            }

            aw = 1f / aw;
            var mn = Vector4.Min(Vector4.Min(c[F], c[G]), Vector4.Min(c[J], c[K]));
            var mx = Vector4.Max(Vector4.Max(c[F], c[G]), Vector4.Max(c[J], c[K]));
            r = Mathf.Clamp(ar * aw, mn.x, mx.x);
            g = Mathf.Clamp(ag * aw, mn.y, mx.y);
            b = Mathf.Clamp(ab * aw, mn.z, mx.z);
            a = Mathf.Clamp(aa * aw, mn.w, mx.w);
        }

        static void Set(Span<float> lum, int ia, int ib, int ic, int id, int ie, float w, ref float dirX, ref float dirY, ref float len)
        {
            float lA = lum[ia], lB = lum[ib], lC = lum[ic], lD = lum[id], lE = lum[ie];
            float dc = lD - lC, cb = lC - lB, dx = lD - lB;
            float lx = Mathf.Clamp01(Math.Abs(dx) / Math.Max(Math.Max(Math.Abs(dc), Math.Abs(cb)), 1e-8f));
            float ec = lE - lC, ca = lC - lA, dy = lE - lA;
            float ly = Mathf.Clamp01(Math.Abs(dy) / Math.Max(Math.Max(Math.Abs(ec), Math.Abs(ca)), 1e-8f));
            dirX += dx * w;
            dirY += dy * w;
            len += (lx * lx + ly * ly) * w;
        }

        /// <summary>画像 (乗算済み RGBA、nw × nh) を W × H に引き伸ばす (縮小率の目安・縮小で失われた分の計算に使う)。</summary>
        internal static float[] Stretch(float[] d, int nw, int nh, int W, int H)
        {
            var res = new float[W * H * 4];
            System.Threading.Tasks.Parallel.For(0, H, y =>
            {
                var c = new Vector4[12];
                double sy = (y + 0.5) * nh / H - 0.5;
                int y0 = (int)Math.Floor(sy);
                float fy = (float)(sy - y0);
                for (int x = 0; x < W; x++)
                {
                    double sx = (x + 0.5) * nw / W - 0.5;
                    int x0 = (int)Math.Floor(sx);
                    float fx = (float)(sx - x0);
                    for (int t = 0; t < 12; t++)
                    {
                        int px = Math.Min(Math.Max(x0 + TapX[t], 0), nw - 1), py = Math.Min(Math.Max(y0 + TapY[t], 0), nh - 1), o = (py * nw + px) * 4;
                        c[t] = new Vector4(d[o], d[o + 1], d[o + 2], d[o + 3]);
                    }

                    Sample(c, fx, fy, out float r, out float g, out float b, out float a);
                    int q = (y * W + x) * 4;
                    res[q] = r;
                    res[q + 1] = g;
                    res[q + 2] = b;
                    res[q + 3] = a;
                }
            });
            return res;
        }
    }
}
