using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 色 (RGB) の ASTC エンコーダ: 色違いなしのセット用。画素ごとの重みを付けて誤差を小さくできる (Unity の圧縮は全部の画素を同じに数えるので、
    // 大きなブロックでは、画素数の少ない輪郭線が捨てられる)。形はエンドポイント方式 8 (RGB)・領域 1 つか 2 つ・重みの面 1 つ。不透明なブロックだけ。
    static partial class AstcIndexEncoder
    {
        sealed class ColorWork
        {
            public int T;
            public float[] p, m, ideal, w;   // 色 (0..255)、画素の重み、理想の補間の位置 (0..1)、展開した位置
            public int[] part, wt = new int[64], ep = new int[12], bestWt = new int[64], bestEp = new int[12], bestPart;
            public float[] init = new float[12], end = new float[12];
            public float best;
            public Config bestC;
            public int bestSeed;
        }

        /// <summary>色の差の重み (赤・緑・青)。</summary>
        static readonly float[] ChannelWeight = { 1f, 1.8f, 0.6f };

        static readonly Dictionary<int, Config[]> s_colorConfigs = new Dictionary<int, Config[]>();

        static Config[] ColorConfigs(int bs)
        {
            lock (s_colorConfigs)
            {
                if (s_colorConfigs.TryGetValue(bs, out var hit)) return hit;
                var list = new List<Config>();
                var seen = new HashSet<(int, int, int)>();
                for (int m = 0; m < 2048; m++)
                {
                    if (!DecodeMode(m, out int w, out int h, out int lv, out bool dual) || dual || w > bs || h > bs || w * h > 64 || !seen.Add((w, h, lv))) continue;
                    var wq = WQ[Array.IndexOf(WeightLevels, lv)];
                    int bits = IseBits(wq.range, w * h);
                    if (bits < 24 || bits > 96) continue;
                    for (int parts = 1; parts <= 2; parts++)
                    {
                        int left = 128 - bits - (parts == 1 ? 17 : 29);
                        Quant cq = null;
                        foreach (var q in CQ)
                            if (IseBits(q.range, 6 * parts) <= left) cq = q;
                        if (cq == null || cq.range.levels < 8) continue;
                        list.Add(MakeConfig(bs, m, w, h, 1, parts, wq, cq, bits));
                    }
                }

                return s_colorConfigs[bs] = list.ToArray();
            }
        }

        /// <summary>領域ごとの主成分の向きの端 (暗い側が 0) と、画素の理想の位置。戻り値 = 線からはみ出す誤差。</summary>
        static float ColorFit(ColorWork k, int parts)
        {
            float rest = 0;
            for (int r = 0; r < parts; r++)
            {
                float s = 0, m0 = 0, m1 = 0, m2 = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r) continue;
                    float m = k.m[t];
                    s += m; m0 += m * k.p[t * 3]; m1 += m * k.p[t * 3 + 1]; m2 += m * k.p[t * 3 + 2];
                }

                if (s <= 0) { for (int c = 0; c < 6; c++) k.init[r * 6 + c] = 0; continue; }
                m0 /= s; m1 /= s; m2 /= s;
                float a = 0, b = 0, c2 = 0, d = 0, e = 0, f = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r) continue;
                    float m = k.m[t], x = k.p[t * 3] - m0, y = k.p[t * 3 + 1] - m1, z = k.p[t * 3 + 2] - m2;
                    a += m * x * x; b += m * y * y; c2 += m * z * z; d += m * x * y; e += m * x * z; f += m * y * z;
                }

                float vx = 1, vy = 1, vz = 1;
                for (int it = 0; it < 6; it++)
                {
                    float nx = a * vx + d * vy + e * vz, ny = d * vx + b * vy + f * vz, nz = e * vx + f * vy + c2 * vz;
                    float l = Mathf.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (l < 1e-6f) break;
                    vx = nx / l; vy = ny / l; vz = nz / l;
                }

                float vl = Mathf.Sqrt(vx * vx + vy * vy + vz * vz);
                vx /= vl; vy /= vl; vz /= vl;
                if (vx + vy + vz < 0) { vx = -vx; vy = -vy; vz = -vz; }
                float lo = 0, hi = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r || k.m[t] <= 0) continue;
                    float x = k.p[t * 3] - m0, y = k.p[t * 3 + 1] - m1, z = k.p[t * 3 + 2] - m2, u = x * vx + y * vy + z * vz;
                    k.ideal[t] = u;
                    lo = Math.Min(lo, u);
                    hi = Math.Max(hi, u);
                    rest += k.m[t] * Math.Max(0, x * x + y * y + z * z - u * u);
                }

                float len = Math.Max(hi - lo, 1e-3f);
                for (int t = 0; t < k.T; t++) if (k.part[t] == r) k.ideal[t] = k.m[t] > 0 ? (k.ideal[t] - lo) / len : 0;
                k.init[r * 6] = m0 + vx * lo; k.init[r * 6 + 1] = m1 + vy * lo; k.init[r * 6 + 2] = m2 + vz * lo;
                k.init[r * 6 + 3] = m0 + vx * hi; k.init[r * 6 + 4] = m1 + vy * hi; k.init[r * 6 + 5] = m2 + vz * hi;
            }

            return rest;
        }

        static void ColorInfill(ColorWork k, Config c)
        {
            var v = c.w.value;
            for (int t = 0; t < k.T; t++)
            {
                int o = t * 4;
                k.w[t] = ((v[k.wt[c.gi[o]]] * c.gf[o] + v[k.wt[c.gi[o + 1]]] * c.gf[o + 1] + v[k.wt[c.gi[o + 2]]] * c.gf[o + 2] + v[k.wt[c.gi[o + 3]]] * c.gf[o + 3] + 8) >> 4) / 64f;
            }
        }

        /// <summary>今の重みに合う端の色を最小二乗で決めて量子化する。明暗の順が逆になったら false (書式では、逆は別の意味になる)。</summary>
        static bool ColorEnds(ColorWork k, Config c)
        {
            for (int r = 0; r < c.parts; r++)
            {
                float aa = 0, ab = 0, bb = 0, x0 = 0, x1 = 0, x2 = 0, y0 = 0, y1 = 0, y2 = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r) continue;
                    float m = k.m[t], w = k.w[t], u = 1 - w;
                    aa += m * u * u; ab += m * u * w; bb += m * w * w;
                    float mu = m * u, mw = m * w;
                    x0 += mu * k.p[t * 3]; x1 += mu * k.p[t * 3 + 1]; x2 += mu * k.p[t * 3 + 2];
                    y0 += mw * k.p[t * 3]; y1 += mw * k.p[t * 3 + 1]; y2 += mw * k.p[t * 3 + 2];
                }

                float det = aa * bb - ab * ab;
                int o = r * 6;
                if (det > 1e-3f * (aa + bb) * (aa + bb) + 1e-9f)
                {
                    k.end[o] = (x0 * bb - y0 * ab) / det; k.end[o + 1] = (x1 * bb - y1 * ab) / det; k.end[o + 2] = (x2 * bb - y2 * ab) / det;
                    k.end[o + 3] = (y0 * aa - x0 * ab) / det; k.end[o + 4] = (y1 * aa - x1 * ab) / det; k.end[o + 5] = (y2 * aa - x2 * ab) / det;
                }
                else for (int i = 0; i < 6; i++) k.end[o + i] = k.init[o + i];
                int s0 = 0, s1 = 0;
                for (int i = 0; i < 6; i++)
                {
                    int q = k.ep[o + i] = c.c.nearest[Mathf.Clamp((int)(k.end[o + i] + 0.5f), 0, 255)];
                    if (i < 3) s0 += c.c.value[q];
                    else s1 += c.c.value[q];
                }

                if (s1 < s0) return false;
            }

            return true;
        }

        static float ColorCost(ColorWork k, Config c, float stop)
        {
            var v = c.c.value;
            float s = 0;
            for (int t = 0; t < k.T && s < stop; t++)
            {
                int o = k.part[t] * 6;
                float w = k.w[t];
                for (int i = 0; i < 3; i++)
                {
                    float a = v[k.ep[o + i]], d = a + (v[k.ep[o + 3 + i]] - a) * w - k.p[t * 3 + i];
                    s += d * d * ChannelWeight[i] * k.m[t];
                }
            }

            return s;
        }

        static void ColorWeights(ColorWork k, Config c)
        {
            for (int g = 0; g < c.n; g++)
            {
                float s = 0, n = 0;
                var us = c.uses[g];
                var uf = c.useF[g];
                for (int i = 0; i < us.Length; i++)
                {
                    float m = uf[i] * k.m[us[i]];
                    s += m * k.ideal[us[i]];
                    n += m;
                }

                k.wt[g] = c.w.nearest[n > 0 ? Mathf.Clamp((int)(s / n * 64 + 0.5f), 0, 64) : 0];
            }
        }

        static void ColorKeep(ColorWork k, Config c, int seed, float cost)
        {
            if (cost >= k.best) return;
            k.best = cost;
            k.bestC = c;
            k.bestSeed = seed;
            Array.Copy(k.wt, k.bestWt, c.n);
            Array.Copy(k.ep, k.bestEp, 6 * c.parts);
            Array.Copy(k.part, k.bestPart, k.T);
        }

        /// <summary>重みの点を 1 つずつ動かして、誤差が減る方へ進む。</summary>
        static void ColorDescend(ColorWork k, Config c, int rounds)
        {
            var v = c.w.value;
            var cv = c.c.value;
            for (int round = 0; round < rounds; round++)
            {
                bool any = false;
                for (int g = 0; g < c.n; g++)
                {
                    int w0 = k.wt[g], bw = w0;
                    float bd = -1e-3f;
                    var us = c.uses[g];
                    for (int dir = -1; dir <= 1; dir += 2)
                        for (int w1 = w0 + dir; w1 >= 0 && w1 < v.Length && Math.Abs(w1 - w0) <= 2; w1 += dir)
                        {
                            k.wt[g] = w1;
                            float d = 0;
                            foreach (int t in us)
                            {
                                float m = k.m[t];
                                if (m <= 0) continue;
                                int o = t * 4;
                                float w = ((v[k.wt[c.gi[o]]] * c.gf[o] + v[k.wt[c.gi[o + 1]]] * c.gf[o + 1] + v[k.wt[c.gi[o + 2]]] * c.gf[o + 2] + v[k.wt[c.gi[o + 3]]] * c.gf[o + 3] + 8) >> 4) / 64f, ww = k.w[t];
                                int e = k.part[t] * 6;
                                for (int i = 0; i < 3; i++)
                                {
                                    float a = cv[k.ep[e + i]], l = cv[k.ep[e + 3 + i]] - a, x = a - k.p[t * 3 + i], n1 = x + l * w, n0 = x + l * ww;
                                    d += (n1 * n1 - n0 * n0) * ChannelWeight[i] * m;
                                }
                            }

                            if (d < bd) (bd, bw) = (d, w1);
                        }

                    k.wt[g] = bw;
                    if (bw == w0) continue;
                    any = true;
                    foreach (int t in us)
                    {
                        int o = t * 4;
                        k.w[t] = ((v[k.wt[c.gi[o]]] * c.gf[o] + v[k.wt[c.gi[o + 1]]] * c.gf[o + 1] + v[k.wt[c.gi[o + 2]]] * c.gf[o + 2] + v[k.wt[c.gi[o + 3]]] * c.gf[o + 3] + 8) >> 4) / 64f;
                    }
                }

                if (!any) break;
            }
        }

        static void ColorSearch(ColorWork k, Config[] configs, int parts, int seed, int keep)
        {
            ColorFit(k, parts);
            var top = new List<(float cost, Config c)>(keep + 1);
            foreach (var c in configs)
            {
                if (c.parts != parts) continue;
                ColorWeights(k, c);
                ColorInfill(k, c);
                if (!ColorEnds(k, c)) continue;
                float stop = top.Count < keep ? float.MaxValue : top[top.Count - 1].cost, e = ColorCost(k, c, stop);
                if (e >= stop) continue;
                int i = top.Count;
                while (i > 0 && top[i - 1].cost > e) i--;
                top.Insert(i, (e, c));
                if (top.Count > keep) top.RemoveAt(keep);
            }

            foreach (var (cost, c) in top)
            {
                if (cost > k.best * 2.5f) break;
                ColorWeights(k, c);
                ColorInfill(k, c);
                if (!ColorEnds(k, c)) continue;
                ColorKeep(k, c, seed, ColorCost(k, c, k.best));
                for (int r = 0; r < 3; r++)
                {
                    ColorDescend(k, c, 3);
                    float a = ColorCost(k, c, float.MaxValue);
                    ColorKeep(k, c, seed, a);
                    if (!ColorEnds(k, c)) break;
                    float b = ColorCost(k, c, float.MaxValue);
                    ColorKeep(k, c, seed, b);
                    if (b > a * 0.995f) break;
                }
            }
        }

        /// <summary>
        /// need のブロックを、画素の重み imp を付けて圧縮する。戻り値 = ブロックを差し替えた生データ (作れなかったブロックは元のまま)。dec は展開した色 (書き換える)。
        /// </summary>
        public static byte[] EncodeColor(byte[] raw, Color32[] dec, Color32[] target, float[] imp, bool[] need, int w, int h, int bs)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, T = bs * bs;
            var res = (byte[])raw.Clone();
            if (T > 128) return res;
            var configs = ColorConfigs(bs);
            var parts = Partitions(bs);
            Parallel.For(0, bx * by, () => new ColorWork
            {
                T = T, p = new float[T * 3], m = new float[T], ideal = new float[T], w = new float[T], part = new int[T], bestPart = new int[T],
            }, (b, state, k) =>
            {
                if (!need[b]) return k;
                int x0 = b % bx * bs, y0 = b / bx * bs;
                for (int t = 0; t < T; t++)
                {
                    int x = x0 + t % bs, y = y0 + t / bs, q = y * w + x;
                    k.m[t] = 0;
                    if (x >= w || y >= h) continue;
                    if (target[q].a < 255) return k;
                    k.m[t] = imp != null ? imp[q] : 1;
                    k.p[t * 3] = target[q].r; k.p[t * 3 + 1] = target[q].g; k.p[t * 3 + 2] = target[q].b;
                }

                k.best = float.MaxValue;
                k.bestC = null;
                Array.Clear(k.part, 0, T);
                ColorSearch(k, configs, 1, 0, 3);

                // 領域 2 つ: 色を 2 つの集まりに分け、それに近い分け方のうち、線からはみ出す誤差の小さいものを試す
                var cand = new List<(int d, int i)>();
                for (int start = 0; start < 2; start++)
                {
                    ColorCluster(k, start, out ulong ma, out ulong mb, out ulong la, out ulong lb);
                    int n = Pop(la) + Pop(lb);
                    var l = new List<(int d, int i)>(parts.Length);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        int d = Pop((parts[i].a ^ ma) & la) + Pop((parts[i].b ^ mb) & lb);
                        l.Add((Math.Min(d, n - d), i));
                    }

                    l.Sort();
                    for (int i = 0; i < Math.Min(12, l.Count); i++) if (!cand.Exists(z => z.i == l[i].i)) cand.Add(l[i]);
                }

                var order = new List<(float e, int i)>();
                foreach (var z in cand)
                {
                    SetPart(k, parts[z.i].a, parts[z.i].b);
                    order.Add((ColorFit(k, 2), z.i));
                }

                order.Sort();
                for (int i = 0; i < Math.Min(4, order.Count); i++)
                {
                    var pt = parts[order[i].i];
                    SetPart(k, pt.a, pt.b);
                    ColorSearch(k, configs, 2, pt.seed, 2);
                }

                if (k.bestC == null) return k;
                WriteColor(k, res, b * 16);
                Array.Copy(k.bestWt, k.wt, k.bestC.n);
                ColorInfill(k, k.bestC);
                var cv = k.bestC.c.value;
                for (int t = 0; t < T; t++)
                {
                    int x = x0 + t % bs, y = y0 + t / bs;
                    if (x >= w || y >= h) continue;
                    int o = k.bestPart[t] * 6, wu = (int)(k.w[t] * 64 + 0.5f);
                    byte C(int i) => Unorm[(cv[k.bestEp[o + i]] * 257 * (64 - wu) + cv[k.bestEp[o + 3 + i]] * 257 * wu + 32) >> 6];
                    dec[y * w + x] = new Color32(C(0), C(1), C(2), 255);
                }

                return k;
            }, k => { });
            return res;
        }

        static void SetPart(ColorWork k, ulong a, ulong b)
        {
            for (int t = 0; t < k.T; t++) k.part[t] = (int)((t < 64 ? a >> t : b >> (t - 64)) & 1);
        }

        /// <summary>色を 2 つの集まりに分ける。start = 0: 平均から一番遠い色から、1: 明るさの両端から始める。</summary>
        static void ColorCluster(ColorWork k, int start, out ulong ma, out ulong mb, out ulong la, out ulong lb)
        {
            ma = mb = la = lb = 0;
            float[] c = new float[6];
            int i0 = 0, i1 = 0;
            float D(int t, float r, float g, float b) { float x = k.p[t * 3] - r, y = k.p[t * 3 + 1] - g, z = k.p[t * 3 + 2] - b; return x * x + 2 * y * y + z * z; }
            float Lum(int t) => k.p[t * 3] + 2 * k.p[t * 3 + 1] + k.p[t * 3 + 2];
            for (int t = 0; t < k.T; t++)
            {
                if (k.m[t] <= 0) continue;
                if (start == 1)
                {
                    if (k.m[i0] <= 0 || Lum(t) < Lum(i0)) i0 = t;
                    if (k.m[i1] <= 0 || Lum(t) > Lum(i1)) i1 = t;
                }
                else if (D(t, k.p[0], k.p[1], k.p[2]) > D(i0, k.p[0], k.p[1], k.p[2])) i0 = t;
            }

            if (start == 0)
                for (int t = 0; t < k.T; t++)
                    if (k.m[t] > 0 && D(t, k.p[i0 * 3], k.p[i0 * 3 + 1], k.p[i0 * 3 + 2]) > D(i1, k.p[i0 * 3], k.p[i0 * 3 + 1], k.p[i0 * 3 + 2])) i1 = t;
            for (int i = 0; i < 3; i++) (c[i], c[3 + i]) = (k.p[i0 * 3 + i], k.p[i1 * 3 + i]);
            for (int it = 0; it < 6; it++)
            {
                float[] s = new float[8];
                ma = mb = la = lb = 0;
                for (int t = 0; t < k.T; t++)
                {
                    float m = k.m[t];
                    if (m <= 0) continue;
                    int j = D(t, c[3], c[4], c[5]) < D(t, c[0], c[1], c[2]) ? 1 : 0;
                    if (t < 64) { la |= 1UL << t; if (j == 1) ma |= 1UL << t; }
                    else { lb |= 1UL << (t - 64); if (j == 1) mb |= 1UL << (t - 64); }
                    for (int i = 0; i < 3; i++) s[j * 4 + i] += m * k.p[t * 3 + i];
                    s[j * 4 + 3] += m;
                }

                for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 3 && s[j * 4 + 3] > 0; i++) c[j * 3 + i] = s[j * 4 + i] / s[j * 4 + 3];
            }
        }

        static void WriteColor(ColorWork k, byte[] raw, int o)
        {
            var c = k.bestC;
            var z = new Bits();
            z.Put(0, c.mode, 11);
            z.Put(11, c.parts - 1, 2);
            int start = 17;
            if (c.parts == 1) z.Put(13, 8, 4);
            else
            {
                z.Put(13, k.bestSeed, 10);
                z.Put(23, 8 << 2, 6);
                start = 29;
            }

            // 並び: r0, r1, g0, g1, b0, b1
            var ev = new int[6 * c.parts];
            for (int r = 0; r < c.parts; r++)
                for (int i = 0; i < 3; i++)
                {
                    ev[r * 6 + i * 2] = c.c.code[k.bestEp[r * 6 + i]];
                    ev[r * 6 + i * 2 + 1] = c.c.code[k.bestEp[r * 6 + 3 + i]];
                }

            WriteIse(ref z, start, c.c.range, ev, ev.Length);
            var wv = new int[c.n];
            for (int g = 0; g < c.n; g++) wv[g] = c.w.code[k.bestWt[g]];
            var wb = new Bits();
            WriteIse(ref wb, 0, c.w.range, wv, wv.Length);
            for (int i = 0; i < c.wbits; i++) z.Put(127 - i, wb.Get(i), 1);
            for (int i = 0; i < 8; i++)
            {
                raw[o + i] = (byte)(z.lo >> (i * 8));
                raw[o + 8 + i] = (byte)(z.hi >> (i * 8));
            }
        }
    }
}
