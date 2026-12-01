using System;
using System.Collections.Generic;
using UnityEngine;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>
    /// ピンチマップ: インデックスのテクセルごとに、描くときの UV をテクセルの中でずらす量を 1 チャンネル (B) に持つ。
    /// ずらす先はテクセルの中心から四角い螺旋状に並べた steps 個の点 (0 = 中心 = ずらさない。番号が近いほど位置も近い)。
    /// 描くときは、描く画素が入るテクセルの値でサンプル位置をずらしてから、ふつうの 4 テクセルのバイリニアにする。
    /// テクセルの境目でずれ方が変わるので、縮小したインデックスでも境目にくっきりした段差 (輪郭) を作れる
    /// (Tarini &amp; Cignoni 2005 "Pinchmaps" の考え方を、ずらす量だけで表したもの)。シェーダーの SVC_PinchOffset と同じ計算。
    /// </summary>
    public static class PinchMap
    {
        /// <summary>螺旋の番号 q (0 = 中心) の格子上の位置 (Ulam の螺旋。最初の一歩は右)。</summary>
        public static Vector2Int Spiral(int q)
        {
            if (q <= 0) return Vector2Int.zero;
            int n = q + 1;
            int k = (int)Math.Ceiling((Math.Sqrt(n) - 1) / 2);
            int t = 2 * k + 1;
            int m = t * t;
            t--;
            if (n >= m - t) return new Vector2Int(k - (m - n), -k);
            m -= t;
            if (n >= m - t) return new Vector2Int(-k, -k + (m - n));
            m -= t;
            if (n >= m - t) return new Vector2Int(-k + (m - n), k);
            return new Vector2Int(k, k - (m - n - t));
        }

        /// <summary>steps 個の点を並べたときの、一番外側の輪の番号 (外側の輪の点がテクセルの端 ±0.5 になる)。</summary>
        public static int Rings(int steps) => Math.Max(1, (int)Math.Ceiling((Math.Sqrt(Math.Max(2, steps)) - 1) / 2));

        /// <summary>番号 q のずれ (テクセル単位、−0.5〜0.5)。</summary>
        public static Vector2 Offset(int q, int steps)
        {
            var s = Spiral(q);
            float spacing = 0.5f / Rings(steps);
            return new Vector2(s.x * spacing, s.y * spacing);
        }

        /// <summary>
        /// 番号 q を B に入れる。B は R (パレットの X) との差で表す (差 0 = ずらさない = 今までと同じ R = G = B なので、ずらさない所の
        /// 圧縮は変わらない)。差は ±交互 (q = 1 → +1 段、2 → −1 段、3 → +2 段 …)、1 段 = 256 / steps、256 で一周する。
        /// </summary>
        public static byte Encode(int q, byte r, int steps)
        {
            int d = (q & 1) != 0 ? (q + 1) / 2 : -(q / 2);
            int delta = Mathf.RoundToInt(d * 256f / Math.Max(2, steps));
            return (byte)(((r + delta) % 256 + 256) % 256);
        }

        public static int Decode(byte b, byte r, int steps)
        {
            int delta = ((b - r) % 256 + 256) % 256;
            if (delta >= 128) delta -= 256;
            int d = Mathf.RoundToInt(delta * Math.Max(2, steps) / 256f);
            int q = d > 0 ? 2 * d - 1 : -2 * d;
            return Math.Min(q, steps - 1);
        }

        /// <summary>
        /// テクセルごとのずれの番号を決める: そのテクセルに入る元画像の画素 (全色違い) を、ずらしてから描いたときに元に一番近くなる番号。
        /// quality (0〜1) が低いほど、ずらすこと自体に罰を付ける (中心 = 0 に寄せ、ほかのチャンネルの圧縮を乱しにくくする)。
        /// texCol[k] = 色違い k のテクセルの色 (乗算済み RGBA、width × height × 4)。pos[k] = 元画像の画素ごとのインデックスの座標
        /// (テクセル単位、x &lt; 0 = 描かれない)。orig[k] = 元画像。
        /// </summary>
        public static int[] Solve(float[][] texCol, int width, int height, float[][] pos, Color32[][] orig, int steps, float quality)
        {
            int T = width * height;
            var offs = new Vector2[steps];
            var pen = new float[steps];
            for (int q = 0; q < steps; q++)
            {
                offs[q] = Offset(q, steps);
                pen[q] = offs[q].sqrMagnitude;
            }

            // 罰: 品質 1 で 0、0 で「ずらし切ると 1 画素あたり RGBA の RMS 15 % に当たる」くらい
            float lambda = (1 - Mathf.Clamp01(quality)) * (1 - Mathf.Clamp01(quality)) * 0.15f * 0.15f * 4 / 0.25f;

            // テクセルごとの画素 (色違い k, 画素 i)
            var counts = new int[T + 1];
            int K = pos.Length;
            for (int k = 0; k < K; k++)
            {
                var ps = pos[k];
                int n = ps.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    float px = ps[i * 2];
                    if (px < 0) continue;
                    int tx = (int)Math.Floor(px), ty = (int)Math.Floor(ps[i * 2 + 1]);
                    if (tx < 0 || ty < 0 || tx >= width || ty >= height) continue;
                    counts[ty * width + tx + 1]++;
                }
            }

            for (int t = 0; t < T; t++) counts[t + 1] += counts[t];
            var fill = (int[])counts.Clone();
            var items = new long[counts[T]];
            for (int k = 0; k < K; k++)
            {
                var ps = pos[k];
                int n = ps.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    float px = ps[i * 2];
                    if (px < 0) continue;
                    int tx = (int)Math.Floor(px), ty = (int)Math.Floor(ps[i * 2 + 1]);
                    if (tx < 0 || ty < 0 || tx >= width || ty >= height) continue;
                    items[fill[ty * width + tx]++] = ((long)k << 40) | (uint)i;
                }
            }

            var res = new int[T];
            System.Threading.Tasks.Parallel.For(0, T, t =>
            {
                int a = counts[t], b = counts[t + 1];
                if (a == b) return;
                float best = float.MaxValue;
                int bq = 0;
                for (int q = 0; q < steps; q++)
                {
                    float e = lambda * pen[q] * (b - a);
                    if (e >= best) continue;
                    for (int j = a; j < b && e < best; j++)
                    {
                        int k = (int)(items[j] >> 40), i = (int)(items[j] & 0xFFFFFFFF);
                        Sample(texCol[k], width, height, pos[k][i * 2] + offs[q].x, pos[k][i * 2 + 1] + offs[q].y, out float r, out float g, out float bl, out float al);
                        var o = orig[k][i];
                        float oa = o.a / 255f;
                        float dr = r - o.r / 255f * oa, dg = g - o.g / 255f * oa, db = bl - o.b / 255f * oa, da = al - oa;
                        e += dr * dr + dg * dg + db * db + da * da;
                    }

                    if (e < best)
                    {
                        best = e;
                        bq = q;
                    }
                }

                res[t] = bq;
            });
            return res;
        }

        /// <summary>ずれ (テクセルごとの番号 q。null = ずらさない) で描いたときの、元画像との 2 乗誤差の合計 (乗算済み RGBA)。</summary>
        public static double TotalError(float[][] texCol, int width, int height, float[][] pos, Color32[][] orig, int steps, Func<int, int> qOf)
        {
            double s = 0;
            foreach (double v in TexelErrors(texCol, width, height, pos, orig, steps, qOf)) s += v;
            return s;
        }

        /// <summary>TotalError を、描く画素が入るテクセルごとに分けたもの。</summary>
        public static double[] TexelErrors(float[][] texCol, int width, int height, float[][] pos, Color32[][] orig, int steps, Func<int, int> qOf)
        {
            var per = new double[pos.Length][];
            System.Threading.Tasks.Parallel.For(0, pos.Length, k =>
            {
                var acc = per[k] = new double[width * height];
                var ps = pos[k];
                for (int i = 0; i < ps.Length / 2; i++)
                {
                    float px = ps[i * 2], py = ps[i * 2 + 1];
                    if (px < 0) continue;
                    int tx = Math.Min(Math.Max((int)Math.Floor(px), 0), width - 1), ty = Math.Min(Math.Max((int)Math.Floor(py), 0), height - 1);
                    if (qOf != null)
                    {
                        var o = Offset(qOf(ty * width + tx), steps);
                        px += o.x;
                        py += o.y;
                    }

                    Sample(texCol[k], width, height, px, py, out float r, out float g, out float b, out float a);
                    var c = orig[k][i];
                    float oa = c.a / 255f;
                    float dr = r - c.r / 255f * oa, dg = g - c.g / 255f * oa, db = b - c.b / 255f * oa, da = a - oa;
                    acc[ty * width + tx] += dr * dr + dg * dg + db * db + da * da;
                }
            });
            var res = new double[width * height];
            foreach (var a in per)
                for (int t = 0; t < res.Length; t++)
                    res[t] += a[t];
            return res;
        }

        /// <summary>シェーダーと同じ 4 テクセルのバイリニア (位置 px, py はテクセル単位、テクセルの中心が +0.5)。</summary>
        public static void Sample(float[] col, int width, int height, float px, float py, out float r, out float g, out float b, out float a)
        {
            float u = px - 0.5f, v = py - 0.5f;
            int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
            float fx = u - x0, fy = v - y0;
            int X0 = Math.Min(Math.Max(x0, 0), width - 1), X1 = Math.Min(Math.Max(x0 + 1, 0), width - 1);
            int Y0 = Math.Min(Math.Max(y0, 0), height - 1), Y1 = Math.Min(Math.Max(y0 + 1, 0), height - 1);
            int i00 = (Y0 * width + X0) * 4, i10 = (Y0 * width + X1) * 4, i01 = (Y1 * width + X0) * 4, i11 = (Y1 * width + X1) * 4;
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            r = col[i00] * w00 + col[i10] * w10 + col[i01] * w01 + col[i11] * w11;
            g = col[i00 + 1] * w00 + col[i10 + 1] * w10 + col[i01 + 1] * w01 + col[i11 + 1] * w11;
            b = col[i00 + 2] * w00 + col[i10 + 2] * w10 + col[i01 + 2] * w01 + col[i11 + 2] * w11;
            a = col[i00 + 3] * w00 + col[i10 + 3] * w10 + col[i01 + 3] * w01 + col[i11 + 3] * w11;
            a = Mathf.Clamp01(a);
            r = Mathf.Clamp(r, 0, a);
            g = Mathf.Clamp(g, 0, a);
            b = Mathf.Clamp(b, 0, a);
            if (a < 0.75f / 255f) r = g = b = a = 0;
        }
    }
}
