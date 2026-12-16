using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// インデックス専用の ASTC (LDR 2D) エンコーダ。ふつうの ASTC エンコーダは「画素の値 (= パレットの座標)」の誤差を小さくするが、
    /// ここでは「パレットで色にしたあとの誤差」を直接小さくする。離れた座標でも色が近ければよく、近い座標でも色が違えば避ける。
    /// 形は 2 チャンネル (輝度 + アルファ、エンドポイント方式 4)・領域 1 つか 2 つ・重みの面 1 つか 2 つ。
    /// ブロックごとに、元の (Unity の) 圧縮結果より良くなったときだけ置き換える。
    /// </summary>
    static partial class AstcIndexEncoder
    {
        // ---------------------------------------------------------------- 1 ブロックの探索
        sealed class Work
        {
            public int bs, T, G;
            public float[] tab;            // [画素 * G * G + マス] = 色の誤差
            public bool[] live;            // 誤差を見る画素
            public float[] tu, tv;         // 狙う座標 (0..255)
            public byte[] cellOf;
            public int[] part;
            public int[] ep = new int[8];  // 量子化した順位: [領域 * 4 + (u0, u1, v0, v1)]
            public int[] wt;               // [面 * n + 点] 順位
            public float[] texCost;
            public int[] lineU = new int[130], lineV = new int[130]; // 領域 * 65 + 重み → マスの座標
            public int[] best_ep = new int[8], best_wt, best_part;
            public Config bestC;
            public int bestSeed;
            public float bestCost;
            public float[] iw, fit1 = new float[8], fit2 = new float[8];
            public int[] short2 = Array.Empty<int>(); // 領域 2 つの、最初の分け方で良かった形
        }

        static void Line(Work k, Config c, int p)
        {
            var q = c.c.value;
            int u0 = q[k.ep[p * 4]] * 257, u1 = q[k.ep[p * 4 + 1]] * 257, v0 = q[k.ep[p * 4 + 2]] * 257, v1 = q[k.ep[p * 4 + 3]] * 257;
            for (int w = 0; w <= 64; w++)
            {
                k.lineU[p * 65 + w] = k.cellOf[Unorm[(u0 * (64 - w) + u1 * w + 32) >> 6]];
                k.lineV[p * 65 + w] = k.cellOf[Unorm[(v0 * (64 - w) + v1 * w + 32) >> 6]] * k.G;
            }
        }

        static int Infill(Work k, Config c, int plane, int t)
        {
            var v = c.w.value;
            int o = t * 4, b = plane * c.n;
            return (v[k.wt[b + c.gi[o]]] * c.gf[o] + v[k.wt[b + c.gi[o + 1]]] * c.gf[o + 1] + v[k.wt[b + c.gi[o + 2]]] * c.gf[o + 2] + v[k.wt[b + c.gi[o + 3]]] * c.gf[o + 3] + 8) >> 4;
        }

        static float Tex(Work k, Config c, int t)
        {
            if (!k.live[t]) return 0;
            int p = k.part[t] * 65, wu = Infill(k, c, 0, t), wv = c.planes == 2 ? Infill(k, c, 1, t) : wu;
            return k.tab[t * k.G * k.G + k.lineV[p + wv] + k.lineU[p + wu]];
        }

        static float All(Work k, Config c)
        {
            float s = 0;
            for (int t = 0; t < k.T; t++) s += k.texCost[t] = Tex(k, c, t);
            return s;
        }

        /// <summary>今の領域の分け方で、領域ごとの端の座標 (量子化する前) を決める: 面 1 つは主成分の向きの端、面 2 つはチャンネルごとの最小・最大。</summary>
        static void Fit(Work k, int parts)
        {
            for (int p = 0; p < parts; p++)
            {
                float su = 0, sv = 0, n = 0, uu = 0, uv = 0, vv = 0, u0 = 255, u1 = 0, v0 = 255, v1 = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (!k.live[t] || k.part[t] != p) continue;
                    su += k.tu[t]; sv += k.tv[t]; n++;
                    u0 = Math.Min(u0, k.tu[t]); u1 = Math.Max(u1, k.tu[t]);
                    v0 = Math.Min(v0, k.tv[t]); v1 = Math.Max(v1, k.tv[t]);
                }

                if (n == 0) u0 = u1 = v0 = v1 = 0;
                int o = p * 4;
                k.fit2[o] = u0; k.fit2[o + 1] = u1; k.fit2[o + 2] = v0; k.fit2[o + 3] = v1;
                if (n > 0)
                {
                    su /= n; sv /= n;
                    for (int t = 0; t < k.T; t++)
                    {
                        if (!k.live[t] || k.part[t] != p) continue;
                        float a = k.tu[t] - su, b = k.tv[t] - sv;
                        uu += a * a; uv += a * b; vv += b * b;
                    }

                    float ang = 0.5f * Mathf.Atan2(2 * uv, uu - vv), dx = Mathf.Cos(ang), dy = Mathf.Sin(ang), lo = 0, hi = 0;
                    for (int t = 0; t < k.T; t++)
                    {
                        if (!k.live[t] || k.part[t] != p) continue;
                        float d = (k.tu[t] - su) * dx + (k.tv[t] - sv) * dy;
                        lo = Math.Min(lo, d); hi = Math.Max(hi, d);
                    }

                    u0 = su + dx * lo; u1 = su + dx * hi; v0 = sv + dy * lo; v1 = sv + dy * hi;
                }

                k.fit1[o] = u0; k.fit1[o + 1] = u1; k.fit1[o + 2] = v0; k.fit1[o + 3] = v1;
            }
        }

        /// <summary>決めた端の座標 (Fit) から、端の色と重みの最初の値を決める。</summary>
        static void Init(Work k, Config c)
        {
            var fit = c.planes == 1 ? k.fit1 : k.fit2;
            for (int p = 0; p < c.parts; p++)
            {
                int Q(float v) => c.c.nearest[Math.Max(0, Math.Min(255, (int)(v + 0.5f)))];
                for (int i = 0; i < 4; i++) k.ep[p * 4 + i] = Q(fit[p * 4 + i]);
                Line(k, c, p);
            }

            for (int pl = 0; pl < c.planes; pl++)
            {
                for (int t = 0; t < k.T; t++)
                {
                    int p = k.part[t] * 4;
                    float u0 = c.c.value[k.ep[p]], du = c.c.value[k.ep[p + 1]] - u0, v0 = c.c.value[k.ep[p + 2]], dv = c.c.value[k.ep[p + 3]] - v0;
                    if (c.planes == 2) { if (pl == 0) dv = 0; else du = 0; }
                    float l = du * du + dv * dv;
                    k.iw[t] = !k.live[t] || l < 1e-3f ? -1 : Mathf.Clamp(((k.tu[t] - u0) * du + (k.tv[t] - v0) * dv) / l * 64, 0, 64);
                }

                for (int g = 0; g < c.n; g++)
                {
                    float s = 0, sw = 0;
                    var us = c.uses[g];
                    var uf = c.useF[g];
                    for (int i = 0; i < us.Length; i++)
                    {
                        float v = k.iw[us[i]];
                        if (v < 0) continue;
                        s += v * uf[i]; sw += uf[i];
                    }

                    k.wt[pl * c.n + g] = c.w.nearest[sw > 0 ? (int)(s / sw + 0.5f) : 0];
                }
            }
        }

        /// <summary>重みと端の色を 1 つずつ動かして、色の誤差が減る方へ進む。</summary>
        static float Descend(Work k, Config c, int rounds, float giveUp)
        {
            float cost = All(k, c);
            bool full = c.gw == k.bs && c.gh == k.bs;
            int L = c.w.value.Length, Q = c.c.value.Length;
            for (int r = 0; r < rounds; r++)
            {
                float start = cost;
                for (int i = 0; i < c.planes * c.n; i++)
                {
                    var us = c.uses[i % c.n];
                    float cur = 0;
                    foreach (int t in us) cur += k.texCost[t];
                    if (cur <= 0) continue;
                    int w0 = k.wt[i], bw = w0;
                    float be = cur;
                    int from = full ? 0 : Math.Max(0, w0 - 2), to = full ? L - 1 : Math.Min(L - 1, w0 + 2);
                    for (int w = from; w <= to; w++)
                    {
                        if (w == w0) continue;
                        k.wt[i] = w;
                        float e = 0;
                        foreach (int t in us)
                        {
                            e += Tex(k, c, t);
                            if (e >= be) break;
                        }

                        if (e < be) { be = e; bw = w; }
                    }

                    k.wt[i] = bw;
                    if (bw == w0) continue;
                    foreach (int t in us) k.texCost[t] = Tex(k, c, t);
                }

                cost = All(k, c);
                for (int p = 0; p < c.parts; p++)
                {
                    // 動かし方: 端 1 つ・チャンネルの両端を同じ向きに
                    for (int m = 0; m < 6; m++)
                    {
                        int a = m < 4 ? m : (m - 4) * 2, b = m < 4 ? -1 : a + 1;
                        for (int s = Math.Max(1, Q / 24); s >= 1; s /= 2)
                        {
                            for (int sg = -1; sg <= 1; sg += 2)
                            {
                                int oa = k.ep[p * 4 + a], ob = b >= 0 ? k.ep[p * 4 + b] : 0;
                                int na = Math.Max(0, Math.Min(Q - 1, oa + sg * s)), nb = b >= 0 ? Math.Max(0, Math.Min(Q - 1, ob + sg * s)) : 0;
                                if (na == oa && nb == ob) continue;
                                k.ep[p * 4 + a] = na;
                                if (b >= 0) k.ep[p * 4 + b] = nb;
                                Line(k, c, p);
                                float e = 0;
                                for (int t = 0; t < k.T && e < cost; t++) e += k.part[t] == p ? Tex(k, c, t) : k.texCost[t];
                                if (e < cost) cost = All(k, c);
                                else
                                {
                                    k.ep[p * 4 + a] = oa;
                                    if (b >= 0) k.ep[p * 4 + b] = ob;
                                    Line(k, c, p);
                                }
                            }
                        }
                    }
                }

                if (cost <= 0 || cost > start * 0.995f || (r > 0 && cost > giveUp)) break;
            }

            return cost;
        }

        /// <summary>
        /// 圧縮済みのインデックスを、パレットで色にしたあとの誤差が小さくなるように作り直す。dec は展開した値 (書き換える)。
        /// </summary>
        /// <param name="errors">errors(画素, 表, 始まり): その画素が各マスを指したときの色の誤差を表に書く (気にしない画素は全部 0)。</param>
        /// <param name="effort">丁寧さ (1 = ふつう)。</param>
        public static byte[] Refine(byte[] raw, Color32[] dec, int w, int h, int bs, int G, Action<int, float[], int> errors, float effort,
            out int replaced, out double before, out double after)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs;
            replaced = 0;
            before = after = 0;
            if (raw.Length != bx * by * 16) return raw;
            var outRaw = (byte[])raw.Clone();
            var configs = Configs(bs);
            var parts = Partitions(bs);
            var cellOf = new byte[256];
            for (int i = 0; i < 256; i++) cellOf[i] = (byte)Quality.ToGrid((byte)i, G, true);
            int GG = G * G, T = bs * bs, cnt = 0;
            double b0 = 0, b1 = 0;
            var gate = new object();
            Parallel.For(0, bx * by, () => new Work
            {
                bs = bs, T = T, G = G, tab = new float[T * GG], live = new bool[T], tu = new float[T], tv = new float[T], cellOf = cellOf, part = new int[T],
                wt = new int[128], best_wt = new int[128], best_part = new int[T], texCost = new float[T], iw = new float[T],
            }, (b, state, k) =>
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                float baseCost = 0, floor = 0;
                for (int t = 0; t < T; t++)
                {
                    int x = x0 + t % bs, y = y0 + t / bs;
                    k.live[t] = x < w && y < h;
                    if (!k.live[t]) continue;
                    int p = y * w + x;
                    errors(p, k.tab, t * GG);
                    int c0 = cellOf[dec[p].a] * G + cellOf[dec[p].r], bi = c0;
                    float e0 = k.tab[t * GG + c0], be = e0, mx = 0;
                    for (int i = 0; i < GG; i++)
                    {
                        float e = k.tab[t * GG + i];
                        if (e < be) { be = e; bi = i; }
                        if (e > mx) mx = e;
                    }

                    if (mx <= 0) { k.live[t] = false; continue; }
                    baseCost += e0;
                    floor += be;
                    k.tu[t] = bi % G * 255f / (G - 1);
                    k.tv[t] = bi / G * 255f / (G - 1);
                }

                k.bestCost = baseCost - (baseCost - floor) * 0.02f;
                k.bestC = null;
                if (baseCost - floor > 1e-5f * T)
                {
                    int keep1 = Math.Max(2, (int)(10 * effort)), keep2 = Math.Max(1, (int)(4 * effort)), np2 = Math.Max(1, (int)(6 * effort));
                    Array.Clear(k.part, 0, T);
                    Search(k, configs, 1, 0, keep1, 8, true);
                    // 領域 2 つ: 狙う座標を 2 つの集まりに分け、それに近い分け方を試す
                    if (k.bestCost - floor > 1e-5f * T && T <= 128)
                    {
                        Cluster(k, out ulong ma, out ulong mb, out ulong la, out ulong lb);
                        var cand = new List<(int d, int i)>();
                        int n = Pop(la) + Pop(lb);
                        for (int i = 0; i < parts.Length; i++)
                        {
                            int d = Pop((parts[i].a ^ ma) & la) + Pop((parts[i].b ^ mb) & lb);
                            cand.Add((Math.Min(d, n - d), i));
                        }

                        cand.Sort();
                        for (int i = 0; i < Math.Min(np2, cand.Count); i++)
                        {
                            var pt = parts[cand[i].i];
                            for (int t = 0; t < T; t++) k.part[t] = (int)((t < 64 ? pt.a >> t : pt.b >> (t - 64)) & 1);
                            Search(k, configs, 2, pt.seed, keep2, 6, i == 0);
                        }
                    }
                }

                double got = baseCost;
                if (k.bestC != null)
                {
                    got = k.bestCost;
                    Write(k, outRaw, b * 16);
                    // 展開した値
                    Array.Copy(k.best_wt, k.wt, k.bestC.n * k.bestC.planes);
                    var cv = k.bestC.c.value;
                    for (int t = 0; t < T; t++)
                    {
                        int x = x0 + t % bs, y = y0 + t / bs;
                        if (x >= w || y >= h) continue;
                        int p = k.best_part[t] * 4, wu = Infill(k, k.bestC, 0, t), wv = k.bestC.planes == 2 ? Infill(k, k.bestC, 1, t) : wu;
                        byte u = Unorm[(cv[k.best_ep[p]] * 257 * (64 - wu) + cv[k.best_ep[p + 1]] * 257 * wu + 32) >> 6];
                        byte v = Unorm[(cv[k.best_ep[p + 2]] * 257 * (64 - wv) + cv[k.best_ep[p + 3]] * 257 * wv + 32) >> 6];
                        dec[y * w + x] = new Color32(u, u, u, v);
                    }
                }

                lock (gate)
                {
                    if (k.bestC != null) cnt++;
                    b0 += baseCost;
                    b1 += got;
                }

                return k;
            }, k => { });
            replaced = cnt;
            before = b0;
            after = b1;
            return outRaw;
        }


        /// <summary>
        /// LZ4 向け: ブロックを、前 (LZ4 の窓の中) にある別のブロックと同じバイト列にする。色にしたあとの誤差 (2 乗和) の増え方が画素あたり limit 以下のときだけ。
        /// dec は展開した値 (書き換える)。
        /// </summary>
        public static byte[] Rdo(byte[] raw, Color32[] dec, int w, int h, int bs, int G, Action<int, float[], int> errors, float limit, out int replaced, out double increase)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, nb = bx * by, T = bs * bs, GG = G * G;
            replaced = 0;
            increase = 0;
            if (raw.Length != nb * 16 || limit <= 0) return raw;
            var r = (byte[])raw.Clone();
            var grid = new short[256];
            for (int i = 0; i < 256; i++) grid[i] = (short)Quality.ToGrid((byte)i, G, true);
            const int Window = 4000; // LZ4 の窓は 64 KB = 4096 ブロック
            int Batch = Math.Max(16, Math.Min(512, (64 << 20) / (T * GG * 4))); // 誤差の表をまとめて並列に作る数 (約 64 MB まで)
            (ulong, ulong) Key(int b) => (BitConverter.ToUInt64(r, b * 16), BitConverter.ToUInt64(r, b * 16 + 8));
            var cells = new short[nb][]; // 展開結果のマス (端のはみ出すブロックは null = 使わない)
            for (int b = 0; b < nb; b++)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                if (x0 + bs > w || y0 + bs > h) continue;
                var c = cells[b] = new short[T];
                for (int t = 0; t < T; t++)
                {
                    var d = dec[(y0 + t / bs) * w + x0 + t % bs];
                    c[t] = (short)(grid[d.a] * G + grid[d.r]);
                }
            }

            var last = new Dictionary<(ulong, ulong), int>();
            var tabs = new float[Batch][];
            for (int i = 0; i < Batch; i++) tabs[i] = new float[T * GG];
            var recent = new List<int>(); // 別の内容のブロック (古い順)
            float cap = limit * T;
            for (int from = 0; from < nb; from += Batch)
            {
                int n = Math.Min(Batch, nb - from), f0 = from;
                var pick = new int[n];
                var inc = new float[n];
                Parallel.For(0, n, i =>
                {
                    int b = f0 + i, x0 = b % bx * bs, y0 = b / bx * bs;
                    pick[i] = -1;
                    if (cells[b] == null) return;
                    var tab = tabs[i];
                    for (int t = 0; t < T; t++) errors((y0 + t / bs) * w + x0 + t % bs, tab, t * GG);
                    float e0 = Sum(tab, cells[b], T, GG, float.MaxValue), best = e0 + cap;
                    for (int j = recent.Count - 1; j >= 0 && recent[j] >= b - Window; j--)
                    {
                        float e = Sum(tab, cells[recent[j]], T, GG, best);
                        if (e < best) { best = e; pick[i] = recent[j]; }
                    }

                    inc[i] = best - e0;
                });

                // 同じ束の中の前のブロックは、順に調べる
                for (int i = 0; i < n; i++)
                {
                    int b = from + i;
                    if (cells[b] == null) continue;
                    var key = Key(b);
                    if (last.TryGetValue(key, out int l) && l >= b - Window) { last[key] = b; recent.Add(b); continue; }
                    float e0 = Sum(tabs[i], cells[b], T, GG, float.MaxValue), best = pick[i] >= 0 ? e0 + inc[i] : e0 + cap;
                    for (int j = recent.Count - 1; j >= 0 && recent[j] >= from; j--)
                    {
                        float e = Sum(tabs[i], cells[recent[j]], T, GG, best);
                        if (e < best) { best = e; pick[i] = recent[j]; }
                    }

                    if (pick[i] >= 0)
                    {
                        int s = pick[i], x0 = b % bx * bs, y0 = b / bx * bs, sx = s % bx * bs, sy = s / bx * bs;
                        Array.Copy(r, s * 16, r, b * 16, 16);
                        for (int t = 0; t < T; t++) dec[(y0 + t / bs) * w + x0 + t % bs] = dec[(sy + t / bs) * w + sx + t % bs];
                        cells[b] = cells[s];
                        increase += best - e0;
                        replaced++;
                        key = Key(b);
                    }

                    last[key] = b;
                    recent.Add(b);
                }
            }

            return r;
        }

        static float Sum(float[] tab, short[] cells, int T, int GG, float stop)
        {
            float s = 0;
            for (int t = 0, o = 0; t < T && s < stop; t++, o += GG) s += tab[o + cells[t]];
            return s;
        }

        /// <summary>
        /// 今の領域の分け方で形を軽く試し、良いものだけ丁寧に探す。領域 2 つの 2 番目からの分け方では、最初の分け方で良かった形だけを試す (速くするため)。
        /// </summary>
        static void Search(Work k, Config[] configs, int np, int seed, int keep, int rounds, bool first)
        {
            var top = new List<(float e, int i)>();
            Fit(k, np);
            int tries = first ? configs.Length : k.short2.Length;
            for (int j = 0; j < tries; j++)
            {
                int i = first ? j : k.short2[j];
                if (configs[i].parts != np) continue;
                Init(k, configs[i]);
                top.Add((All(k, configs[i]), i));
            }

            top.Sort();
            if (first && np == 2) k.short2 = top.Take(40).Select(x => x.i).ToArray();
            for (int i = 0; i < Math.Min(keep, top.Count); i++)
            {
                var c = configs[top[i].i];
                Init(k, c);
                float e = Descend(k, c, rounds, k.bestCost * 2.5f);
                if (e >= k.bestCost) continue;
                k.bestCost = e;
                k.bestC = c;
                k.bestSeed = seed;
                Array.Copy(k.ep, k.best_ep, 8);
                Array.Copy(k.wt, k.best_wt, c.n * c.planes);
                Array.Copy(k.part, k.best_part, k.T);
            }
        }

        /// <summary>狙う座標を 2 つの集まりに分ける (m = 2 つ目の画素、l = 見る画素)。</summary>
        static void Cluster(Work k, out ulong ma, out ulong mb, out ulong la, out ulong lb)
        {
            ma = mb = la = lb = 0;
            int far = -1, far2 = -1, first = Array.IndexOf(k.live, true);
            float D(int a, int b) => (k.tu[a] - k.tu[b]) * (k.tu[a] - k.tu[b]) + (k.tv[a] - k.tv[b]) * (k.tv[a] - k.tv[b]);
            if (first < 0) return;
            float m = -1;
            for (int t = 0; t < k.T; t++) if (k.live[t] && D(first, t) > m) { m = D(first, t); far = t; }
            m = -1;
            for (int t = 0; t < k.T; t++) if (k.live[t] && D(far, t) > m) { m = D(far, t); far2 = t; }
            float au = k.tu[far], av = k.tv[far], bu = k.tu[far2], bv = k.tv[far2];
            for (int it = 0; it < 4; it++)
            {
                ma = mb = 0;
                float su0 = 0, sv0 = 0, n0 = 0, su1 = 0, sv1 = 0, n1 = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (!k.live[t]) continue;
                    if (t < 64) la |= 1UL << t; else lb |= 1UL << (t - 64);
                    float d0 = (k.tu[t] - au) * (k.tu[t] - au) + (k.tv[t] - av) * (k.tv[t] - av), d1 = (k.tu[t] - bu) * (k.tu[t] - bu) + (k.tv[t] - bv) * (k.tv[t] - bv);
                    if (d1 < d0)
                    {
                        if (t < 64) ma |= 1UL << t; else mb |= 1UL << (t - 64);
                        su1 += k.tu[t]; sv1 += k.tv[t]; n1++;
                    }
                    else { su0 += k.tu[t]; sv0 += k.tv[t]; n0++; }
                }

                if (n0 > 0) { au = su0 / n0; av = sv0 / n0; }
                if (n1 > 0) { bu = su1 / n1; bv = sv1 / n1; }
            }
        }
    }
}
