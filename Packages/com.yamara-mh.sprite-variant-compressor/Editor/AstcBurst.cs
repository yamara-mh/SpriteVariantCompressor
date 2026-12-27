using System.Collections.Generic;
using System.Linq;
using AOT;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ASTC のブロックの探索 (AstcIndexEncoder の中身) の Burst 版。1 ブロックずつの計算で、ブロックごとに並列に動かす。
    /// 重みの点を動かすときの補間の途中の値 (acc) と、画素ごとの誤差を覚えておき、変わる分だけを計算し直す。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class AstcBurst
    {
        /// <summary>ブロックの形 (AstcIndexEncoder.Config)。表は Pool の配列の中の始まりの番号で持つ。</summary>
        internal struct Cfg
        {
            public int gw, gh, planes, parts, n, wL, cL;
            public int wVal, wNear, cVal, cNear, gi, gf, useOff, uses, useG;
        }

        /// <summary>ブロックの大きさごとの、形の一覧と領域 2 つの分け方。</summary>
        internal sealed class Pool
        {
            public Cfg[] cfg;
            public int[] ints, seeds;
            public ulong[] pa, pb;
        }

        internal static Pool MakePool(AstcIndexEncoder.Config[] configs, (int seed, ulong a, ulong b)[] parts)
        {
            var l = new List<int>();
            var known = new Dictionary<int[], int>();
            int Add(int[] a)
            {
                if (known.TryGetValue(a, out int o)) return o;
                known[a] = o = l.Count;
                l.AddRange(a);
                return o;
            }

            var cfg = new Cfg[configs.Length];
            for (int i = 0; i < cfg.Length; i++)
            {
                var c = configs[i];
                var off = new int[c.n + 1];
                for (int g = 0; g < c.n; g++) off[g + 1] = off[g] + c.uses[g].Length;
                cfg[i] = new Cfg
                {
                    gw = c.gw, gh = c.gh, planes = c.planes, parts = c.parts, n = c.n, wL = c.w.value.Length, cL = c.c.value.Length,
                    wVal = Add(c.w.value), wNear = Add(c.w.nearest), cVal = Add(c.c.value), cNear = Add(c.c.nearest), gi = Add(c.gi), gf = Add(c.gf),
                    useOff = Add(off), uses = Add(c.uses.SelectMany(x => x).ToArray()),
                    useG = Add(c.useF.SelectMany(x => x.Select(v => (int)math.round(math.sqrt(v)))).ToArray()),
                };
            }

            return new Pool
            {
                cfg = cfg, ints = l.ToArray(), seeds = parts.Select(p => p.seed).ToArray(), pa = parts.Select(p => p.a).ToArray(), pb = parts.Select(p => p.b).ToArray(),
            };
        }

        /// <summary>見つけた一番良い形。cfg &lt; 0 = 元のまま。</summary>
        internal struct Best
        {
            public int cfg, seed;
            public float cost, baseCost;
            public ulong pa, pb;
            public fixed byte ep[12];
            public fixed byte wt[128];
        }

        // ================================================================== パレットで色にしたあとの誤差の表
        /// <summary>画素が各マスを指したときの、色にしたあとの誤差 (2 乗和)。</summary>
        internal struct Cells
        {
            public float* nodes; // [色違い * 4 + チャンネル][マス]
            public float* X, gw;
            public int* piece;
            public int GG, K;
        }

        static void Table(ref Cells c, int p, float* tab)
        {
            int GG = c.GG;
            UnsafeUtility.MemClear(tab, GG * 4L);
            if (c.piece != null && c.piece[p] < 0) return;
            for (int k = 0; k < c.K; k++)
            {
                float g = c.gw == null ? 1 : c.gw[p * c.K + k];
                float4 x = ((float4*)c.X)[p * c.K + k];
                float* n0 = c.nodes + k * 4 * GG, n1 = n0 + GG, n2 = n1 + GG, n3 = n2 + GG;
                for (int i = 0; i < GG; i++)
                {
                    float d0 = n0[i] - x.x, d1 = n1[i] - x.y, d2 = n2[i] - x.z, d3 = n3[i] - x.w;
                    tab[i] += (d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3) * g;
                }
            }
        }

        // ================================================================== インデックス
        internal struct IndexCtx
        {
            public Cells cells;
            public Cfg* cfg;
            public int* I, seeds;
            public ulong* pa, pb;
            public byte* cell16, cellOf; // 16 ビットの値 → マス、8 ビットの値 → マス
            public Color32* dec;
            public Best* best;
            public int nCfg, nPart, w, h, bs, G;
            public float effort;
            public BurstOps.Scratch scratch; // 1 つの大きさは IndexScratch
        }

        internal static long IndexScratch(int bs, int G) => (bs * bs * (long)(G * G) + bs * bs * 12 + 1024) * 4;

        struct S
        {
            public int T, G, GG, bs;
            public float* tab, tu, tv, iw, cost, cost2, fit1, fit2;
            public byte* live, cell16;
            public int* part, ep, wt, acc, lineU, lineV, save, short2, I;
            public int nShort;
            public Best* best;
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> IndexF = BurstOps.Compile(IndexBlock);

        static void Line(ref S k, Cfg* c, int p, bool u, bool v)
        {
            int* q = k.I + c->cVal, e = k.ep + p * 4;
            if (u)
            {
                int a = q[e[0]] * 257, d = q[e[1]] * 257 - a, s = a * 64 + 32;
                for (int w = 0; w <= 64; w++, s += d) k.lineU[p * 65 + w] = k.cell16[s >> 6];
            }

            if (v)
            {
                int a = q[e[2]] * 257, d = q[e[3]] * 257 - a, s = a * 64 + 32;
                for (int w = 0; w <= 64; w++, s += d) k.lineV[p * 65 + w] = k.cell16[s >> 6] * k.G;
            }
        }

        /// <summary>重みから補間の途中の値を作る (acc[面 * T + 画素]。(acc + 8) >> 4 が 0〜64 の位置)。</summary>
        static void Infill(ref S k, Cfg* c)
        {
            int* v = k.I + c->wVal, gi = k.I + c->gi, gf = k.I + c->gf;
            for (int pl = 0; pl < c->planes; pl++)
            {
                int* wt = k.wt + pl * c->n, acc = k.acc + pl * k.T;
                for (int t = 0; t < k.T; t++)
                {
                    int o = t * 4;
                    acc[t] = v[wt[gi[o]]] * gf[o] + v[wt[gi[o + 1]]] * gf[o + 1] + v[wt[gi[o + 2]]] * gf[o + 2] + v[wt[gi[o + 3]]] * gf[o + 3] + 8;
                }
            }
        }

        static float Tex(ref S k, int t, int au, int av)
        {
            int p = k.part[t] * 65;
            return k.live[t] == 0 ? 0 : k.tab[t * k.GG + k.lineV[p + (av >> 4)] + k.lineU[p + (au >> 4)]];
        }

        static float All(ref S k, Cfg* c)
        {
            float s = 0;
            int* au = k.acc, av = c->planes == 2 ? k.acc + k.T : k.acc;
            for (int t = 0; t < k.T; t++) s += k.cost[t] = Tex(ref k, t, au[t], av[t]);
            return s;
        }

        static void Fit(ref S k, int parts)
        {
            for (int p = 0; p < parts; p++)
            {
                float2 s = 0, lo2 = 255, hi2 = 0, a0 = 0, a1 = 0;
                float n = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.live[t] == 0 || k.part[t] != p) continue;
                    var v = new float2(k.tu[t], k.tv[t]);
                    s += v;
                    n++;
                    lo2 = math.min(lo2, v);
                    hi2 = math.max(hi2, v);
                }

                if (n == 0) lo2 = hi2 = 0;
                int o = p * 4;
                k.fit2[o] = lo2.x; k.fit2[o + 1] = hi2.x; k.fit2[o + 2] = lo2.y; k.fit2[o + 3] = hi2.y;
                if (n > 0)
                {
                    s /= n;
                    float uu = 0, uv = 0, vv = 0;
                    for (int t = 0; t < k.T; t++)
                    {
                        if (k.live[t] == 0 || k.part[t] != p) continue;
                        float a = k.tu[t] - s.x, b = k.tv[t] - s.y;
                        uu += a * a; uv += a * b; vv += b * b;
                    }

                    float ang = 0.5f * math.atan2(2 * uv, uu - vv), lo = 0, hi = 0;
                    var dir = new float2(math.cos(ang), math.sin(ang));
                    for (int t = 0; t < k.T; t++)
                    {
                        if (k.live[t] == 0 || k.part[t] != p) continue;
                        float d = math.dot(new float2(k.tu[t], k.tv[t]) - s, dir);
                        lo = math.min(lo, d);
                        hi = math.max(hi, d);
                    }

                    a0 = s + dir * lo;
                    a1 = s + dir * hi;
                }

                k.fit1[o] = a0.x; k.fit1[o + 1] = a1.x; k.fit1[o + 2] = a0.y; k.fit1[o + 3] = a1.y;
            }
        }

        static void Init(ref S k, Cfg* c)
        {
            float* fit = c->planes == 1 ? k.fit1 : k.fit2;
            int* cn = k.I + c->cNear, cv = k.I + c->cVal, wn = k.I + c->wNear, off = k.I + c->useOff, uses = k.I + c->uses, ug = k.I + c->useG;
            for (int p = 0; p < c->parts; p++)
            {
                for (int i = 0; i < 4; i++) k.ep[p * 4 + i] = cn[math.clamp((int)(fit[p * 4 + i] + 0.5f), 0, 255)];
                Line(ref k, c, p, true, true);
            }

            for (int pl = 0; pl < c->planes; pl++)
            {
                for (int t = 0; t < k.T; t++)
                {
                    int p = k.part[t] * 4;
                    float u0 = cv[k.ep[p]], du = cv[k.ep[p + 1]] - u0, v0 = cv[k.ep[p + 2]], dv = cv[k.ep[p + 3]] - v0;
                    if (c->planes == 2)
                    {
                        if (pl == 0) dv = 0;
                        else du = 0;
                    }

                    float l = du * du + dv * dv;
                    k.iw[t] = k.live[t] == 0 || l < 1e-3f ? -1 : math.clamp(((k.tu[t] - u0) * du + (k.tv[t] - v0) * dv) / l * 64, 0, 64);
                }

                for (int g = 0; g < c->n; g++)
                {
                    float s = 0, sw = 0;
                    for (int i = off[g]; i < off[g + 1]; i++)
                    {
                        float v = k.iw[uses[i]], f = ug[i] * ug[i];
                        if (v < 0) continue;
                        s += v * f;
                        sw += f;
                    }

                    k.wt[pl * c->n + g] = wn[sw > 0 ? (int)(s / sw + 0.5f) : 0];
                }
            }

            Infill(ref k, c);
        }

        /// <summary>重みと端の色を 1 つずつ動かして、色の誤差が減る方へ進む。</summary>
        static float Descend(ref S k, Cfg* c, int rounds, float giveUp)
        {
            float cost = All(ref k, c);
            bool full = c->gw == k.bs && c->gh == k.bs;
            int L = c->wL, Q = c->cL, T = k.T;
            int* wv = k.I + c->wVal, off = k.I + c->useOff, uses = k.I + c->uses, ug = k.I + c->useG;
            int* au = k.acc, av = c->planes == 2 ? k.acc + T : k.acc;
            for (int r = 0; r < rounds; r++)
            {
                float start = cost;
                for (int i = 0; i < c->planes * c->n; i++)
                {
                    int g = i % c->n, a = off[g], z = off[g + 1];
                    // この点の面。1 面なら両方の軸が動く
                    int mu = c->planes == 1 || i < c->n ? 1 : 0, mv = c->planes == 1 || i >= c->n ? 1 : 0;
                    float cur = 0;
                    for (int j = a; j < z; j++) cur += k.cost[uses[j]];
                    if (cur <= 0) continue;
                    int w0 = k.wt[i], bw = w0, x0 = wv[w0];
                    float be = cur;
                    int from = full ? 0 : math.max(0, w0 - 2), to = full ? L - 1 : math.min(L - 1, w0 + 2);
                    for (int w = from; w <= to; w++)
                    {
                        if (w == w0) continue;
                        int dx = wv[w] - x0;
                        float e = 0;
                        for (int j = a; j < z && e < be; j++)
                        {
                            int t = uses[j], d = dx * ug[j];
                            e += Tex(ref k, t, au[t] + d * mu, av[t] + d * mv);
                        }

                        if (e < be)
                        {
                            be = e;
                            bw = w;
                        }
                    }

                    if (bw == w0) continue;
                    k.wt[i] = bw;
                    int* acc = i < c->n ? au : av;
                    for (int j = a; j < z; j++)
                    {
                        int t = uses[j];
                        acc[t] += (wv[bw] - x0) * ug[j];
                        k.cost[t] = Tex(ref k, t, au[t], av[t]);
                    }
                }

                cost = All(ref k, c);
                for (int p = 0; p < c->parts; p++)
                {
                    // 動かし方: 端 1 つ・チャンネルの両端を同じ向きに
                    for (int m = 0; m < 6; m++)
                    {
                        int a = m < 4 ? m : (m - 4) * 2, b = m < 4 ? -1 : a + 1;
                        bool u = a < 2;
                        int* line = (u ? k.lineU : k.lineV) + p * 65;
                        for (int s = math.max(1, Q / 24); s >= 1; s /= 2)
                        {
                            for (int sg = -1; sg <= 1; sg += 2)
                            {
                                int oa = k.ep[p * 4 + a], ob = b >= 0 ? k.ep[p * 4 + b] : 0;
                                int na = math.clamp(oa + sg * s, 0, Q - 1), nb = b >= 0 ? math.clamp(ob + sg * s, 0, Q - 1) : 0;
                                if (na == oa && nb == ob) continue;
                                UnsafeUtility.MemCpy(k.save, line, 65 * 4);
                                k.ep[p * 4 + a] = na;
                                if (b >= 0) k.ep[p * 4 + b] = nb;
                                Line(ref k, c, p, u, !u);
                                float e = 0;
                                for (int t = 0; t < T && e < cost; t++) e += k.cost2[t] = k.part[t] == p ? Tex(ref k, t, au[t], av[t]) : k.cost[t];
                                if (e < cost)
                                {
                                    cost = e;
                                    var tmp = k.cost;
                                    k.cost = k.cost2;
                                    k.cost2 = tmp;
                                }
                                else
                                {
                                    k.ep[p * 4 + a] = oa;
                                    if (b >= 0) k.ep[p * 4 + b] = ob;
                                    UnsafeUtility.MemCpy(line, k.save, 65 * 4);
                                }
                            }
                        }
                    }
                }

                if (cost <= 0 || cost > start * 0.995f || r > 0 && cost > giveUp) break;
            }

            return cost;
        }

        /// <summary>e の小さい順に、先頭の keep 個までを覚える (同じ値なら先に来たもの)。</summary>
        static void Push(float* e, int* id, ref int n, int keep, float v, int i)
        {
            if (n == keep && v >= e[n - 1]) return;
            int j = n < keep ? n++ : n - 1;
            for (; j > 0 && e[j - 1] > v; j--)
            {
                e[j] = e[j - 1];
                id[j] = id[j - 1];
            }

            e[j] = v;
            id[j] = i;
        }

        static void GetPart(ref S k, ulong* a, ulong* b)
        {
            *a = *b = 0;
            for (int t = 0; t < k.T; t++)
                if (k.part[t] != 0)
                {
                    if (t < 64) *a |= 1UL << t;
                    else *b |= 1UL << (t - 64);
                }
        }

        static void SetPart(int* part, int T, ulong a, ulong b)
        {
            for (int t = 0; t < T; t++) part[t] = (int)((t < 64 ? a >> t : b >> (t - 64)) & 1);
        }

        const int Shorts = 40;

        static void Search(ref S k, ref IndexCtx x, int np, int seed, int keep, int rounds, bool first)
        {
            int cap = first && np == 2 ? math.max(Shorts, keep) : keep, n = 0;
            float* e = stackalloc float[Shorts + 24];
            int* id = stackalloc int[Shorts + 24];
            cap = math.min(cap, Shorts + 24);
            Fit(ref k, np);
            int tries = first ? x.nCfg : k.nShort;
            for (int j = 0; j < tries; j++)
            {
                int i = first ? j : k.short2[j];
                if (x.cfg[i].parts != np) continue;
                Init(ref k, x.cfg + i);
                Push(e, id, ref n, cap, All(ref k, x.cfg + i), i);
            }

            if (first && np == 2)
            {
                k.nShort = math.min(n, Shorts);
                for (int i = 0; i < k.nShort; i++) k.short2[i] = id[i];
            }

            for (int i = 0; i < math.min(keep, n); i++)
            {
                var c = x.cfg + id[i];
                Init(ref k, c);
                float v = Descend(ref k, c, rounds, k.best->cost * 2.5f);
                if (v >= k.best->cost) continue;
                k.best->cost = v;
                k.best->cfg = id[i];
                k.best->seed = seed;
                for (int j = 0; j < 4 * np; j++) k.best->ep[j] = (byte)k.ep[j];
                for (int j = 0; j < c->n * c->planes; j++) k.best->wt[j] = (byte)k.wt[j];
                GetPart(ref k, &k.best->pa, &k.best->pb);
            }
        }

        static float Dist(ref S k, int a, int b) => (k.tu[a] - k.tu[b]) * (k.tu[a] - k.tu[b]) + (k.tv[a] - k.tv[b]) * (k.tv[a] - k.tv[b]);

        static void Mark(ref ulong a, ref ulong b, int t)
        {
            if (t < 64) a |= 1UL << t;
            else b |= 1UL << (t - 64);
        }

        /// <summary>狙う座標を 2 つの集まりに分ける (m = 2 つ目の画素、l = 見る画素)。</summary>
        static void Cluster(ref S k, ref ulong ma, ref ulong mb, ref ulong la, ref ulong lb)
        {
            int far = -1, far2 = -1, first = -1;
            for (int t = 0; t < k.T && first < 0; t++) if (k.live[t] != 0) first = t;
            if (first < 0) return;
            float m = -1;
            for (int t = 0; t < k.T; t++)
            {
                if (k.live[t] == 0) continue;
                float d = Dist(ref k, first, t);
                if (d > m) { m = d; far = t; }
            }

            m = -1;
            for (int t = 0; t < k.T; t++)
            {
                if (k.live[t] == 0) continue;
                float d = Dist(ref k, far, t);
                if (d > m) { m = d; far2 = t; }
            }

            float2 a = new float2(k.tu[far], k.tv[far]), b = new float2(k.tu[far2], k.tv[far2]);
            for (int it = 0; it < 4; it++)
            {
                ma = mb = 0;
                float3 s0 = 0, s1 = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.live[t] == 0) continue;
                    Mark(ref la, ref lb, t);
                    var v = new float2(k.tu[t], k.tv[t]);
                    if (math.lengthsq(v - b) < math.lengthsq(v - a))
                    {
                        Mark(ref ma, ref mb, t);
                        s1 += new float3(v, 1);
                    }
                    else s0 += new float3(v, 1);
                }

                if (s0.z > 0) a = s0.xy / s0.z;
                if (s1.z > 0) b = s1.xy / s1.z;
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void IndexBlock(void* ctx, int b)
        {
            ref var x = ref *(IndexCtx*)ctx;
            int bs = x.bs, T = bs * bs, G = x.G, GG = G * G, bx = (x.w + bs - 1) / bs, x0 = b % bx * bs, y0 = b / bx * bs;
            var mem = (float*)x.scratch.Take(out int slot);
            var m = mem + T * GG;
            var k = new S { T = T, G = G, GG = GG, bs = bs, tab = mem, cell16 = x.cell16, I = x.I, best = x.best + b };
            k.tu = m; m += T;
            k.tv = m; m += T;
            k.iw = m; m += T;
            k.cost = m; m += T;
            k.cost2 = m; m += T;
            k.part = (int*)m; m += T;
            k.acc = (int*)m; m += 2 * T;
            k.live = (byte*)m; m += T;
            k.wt = (int*)m; m += 128;
            k.lineU = (int*)m; m += 130;
            k.lineV = (int*)m; m += 130;
            k.save = (int*)m; m += 65;
            k.short2 = (int*)m; m += Shorts;
            k.fit1 = m; m += 8;
            k.fit2 = m; m += 8;
            k.ep = (int*)m;
            float baseCost = 0, floor = 0;
            for (int t = 0; t < T; t++)
            {
                int px = x0 + t % bs, py = y0 + t / bs;
                k.part[t] = 0;
                k.tu[t] = k.tv[t] = 0;
                k.live[t] = (byte)(px < x.w && py < x.h ? 1 : 0);
                if (k.live[t] == 0) continue;
                int p = py * x.w + px;
                float* tab = k.tab + t * GG;
                Table(ref x.cells, p, tab);
                int bi = x.cellOf[x.dec[p].a] * G + x.cellOf[x.dec[p].r];
                float e0 = tab[bi], be = e0, mx = 0;
                for (int i = 0; i < GG; i++) mx = math.max(mx, tab[i]);
                for (int i = 0; i < GG; i++) be = math.min(be, tab[i]);
                if (be < e0)
                    for (int i = 0; i < GG; i++)
                        if (tab[i] == be) { bi = i; break; }
                if (mx <= 0)
                {
                    k.live[t] = 0;
                    continue;
                }

                baseCost += e0;
                floor += be;
                k.tu[t] = bi % G * 255f / (G - 1);
                k.tv[t] = bi / G * 255f / (G - 1);
            }

            k.best->cost = baseCost - (baseCost - floor) * 0.02f;
            k.best->baseCost = baseCost;
            k.best->cfg = -1;
            if (baseCost - floor > 1e-5f * T)
            {
                int keep1 = math.max(2, (int)(10 * x.effort)), keep2 = math.max(1, (int)(4 * x.effort)), np2 = math.clamp((int)(6 * x.effort), 1, 24);
                Search(ref k, ref x, 1, 0, keep1, 8, true);
                // 領域 2 つ: 狙う座標を 2 つの集まりに分け、それに近い分け方を試す
                if (k.best->cost - floor > 1e-5f * T && T <= 128)
                {
                    ulong ma = 0, mb = 0, la = 0, lb = 0;
                    Cluster(ref k, ref ma, ref mb, ref la, ref lb);
                    int n = math.countbits(la) + math.countbits(lb), nc = 0;
                    float* ce = stackalloc float[24];
                    int* ci = stackalloc int[24];
                    for (int i = 0; i < x.nPart; i++)
                    {
                        int d = math.countbits((x.pa[i] ^ ma) & la) + math.countbits((x.pb[i] ^ mb) & lb);
                        Push(ce, ci, ref nc, np2, math.min(d, n - d), i);
                    }

                    for (int i = 0; i < nc; i++)
                    {
                        SetPart(k.part, T, x.pa[ci[i]], x.pb[ci[i]]);
                        Search(ref k, ref x, 2, x.seeds[ci[i]], keep2, 6, i == 0);
                    }
                }
            }

            x.scratch.Give(slot);
        }

        // ================================================================== インデックスの RDO (前のブロックのくり返し)
        internal struct IndexRdoCtx
        {
            public Cells cells;
            public short* cell;    // [ブロック * T + 画素] = 指しているマス
            public byte* ok;       // 端にはみ出さないブロック
            public int* id, last;  // 内容の番号、内容 → 一番新しいブロック
            public float* tabs, inc;
            public int* pick;
            public int w, bs, from, count, window;
            public float* cap;     // [ブロック] = 増えてよい誤差 (2 乗和)
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> IndexRdoF = BurstOps.Compile(IndexRdo), IndexRdoSerialF = BurstOps.Compile(IndexRdoSerial);

        static float Sum(float* tab, short* cells, int T, int GG, float stop)
        {
            float s = 0;
            for (int t = 0; t < T && s < stop; t++, tab += GG) s += tab[cells[t]];
            return s;
        }

        /// <summary>束の i 番目のブロック: 誤差の表を作り、束より前のブロックから、差し替えて良いものを探す。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void IndexRdo(void* ctx, int i)
        {
            ref var c = ref *(IndexRdoCtx*)ctx;
            int bs = c.bs, T = bs * bs, GG = c.cells.GG, b = c.from + i, bx = (c.w + bs - 1) / bs, x0 = b % bx * bs, y0 = b / bx * bs;
            c.pick[i] = -1;
            c.inc[i] = 0;
            if (c.ok[b] == 0) return;
            float* tab = c.tabs + (long)i * T * GG;
            for (int t = 0; t < T; t++) Table(ref c.cells, (y0 + t / bs) * c.w + x0 + t % bs, tab + t * GG);
            float e0 = Sum(tab, c.cell + b * T, T, GG, float.MaxValue), best = e0 + c.cap[b];
            Scan(ref c, tab, b, c.from - 1, math.max(0, b - c.window), T, GG, ref best, ref c.pick[i]);
            c.inc[i] = best - e0;
        }

        static void Scan(ref IndexRdoCtx c, float* tab, int b, int from, int to, int T, int GG, ref float best, ref int pick)
        {
            for (int j = from; j >= to; j--)
            {
                if (c.ok[j] == 0 || c.last[c.id[j]] != j) continue; // 同じ内容は、一番新しいものだけ
                float e = Sum(tab, c.cell + j * T, T, GG, best);
                if (e < best)
                {
                    best = e;
                    pick = j;
                }
            }
        }

        /// <summary>束の中を順に: 同じ束の前のブロックも調べて、差し替えるものを決める (pick。差し替えないなら −1)。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void IndexRdoSerial(void* ctx, int _)
        {
            ref var c = ref *(IndexRdoCtx*)ctx;
            int T = c.bs * c.bs, GG = c.cells.GG;
            for (int i = 0; i < c.count; i++)
            {
                int b = c.from + i;
                if (c.ok[b] == 0) continue;
                int l = c.last[c.id[b]];
                if (l >= 0 && l >= b - c.window) c.pick[i] = -1;
                else
                {
                    float* tab = c.tabs + (long)i * T * GG;
                    float e0 = Sum(tab, c.cell + b * T, T, GG, float.MaxValue), best = c.pick[i] >= 0 ? e0 + c.inc[i] : e0 + c.cap[b];
                    Scan(ref c, tab, b, b - 1, c.from, T, GG, ref best, ref c.pick[i]);
                    c.inc[i] = best - e0;
                    if (c.pick[i] >= 0)
                    {
                        UnsafeUtility.MemCpy(c.cell + b * T, c.cell + c.pick[i] * T, T * 2);
                        c.id[b] = c.id[c.pick[i]];
                    }
                }

                c.last[c.id[b]] = b;
            }
        }

        // ================================================================== 色 (RGB)
        internal struct ColorCtx
        {
            public Cfg* cfg;
            public int* I, seeds;
            public ulong* pa, pb;
            public byte* need;
            public Color32* target;
            public float* imp;
            public Best* best;
            public int nCfg, nPart, w, h, bs;
        }

        struct C
        {
            public int T;
            public float3* p;
            public float* m, ideal, w, cost;
            public int* part, acc, wt, ep, I;
            public float3* init; // [領域 * 2 + 端]
            public Best* best;
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> ColorF = BurstOps.Compile(ColorBlock);
        static float3 ChannelWeight => new float3(1f, 1.8f, 0.6f);

        /// <summary>領域ごとの主成分の向きの端 (暗い側が 0) と、画素の理想の位置。戻り値 = 線からはみ出す誤差。</summary>
        static float ColorFit(ref C k, int parts)
        {
            float rest = 0;
            for (int r = 0; r < parts; r++)
            {
                float4 s = 0;
                for (int t = 0; t < k.T; t++)
                    if (k.part[t] == r) s += new float4(k.p[t], 1) * k.m[t];
                if (s.w <= 0)
                {
                    k.init[r * 2] = k.init[r * 2 + 1] = 0;
                    continue;
                }

                float3 mean = s.xyz / s.w, dia = 0, off = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r) continue;
                    float3 q = k.p[t] - mean;
                    dia += k.m[t] * q * q;
                    off += k.m[t] * q.xxy * q.yzz;
                }

                float3 v = 1;
                for (int it = 0; it < 6; it++)
                {
                    var n = new float3(math.dot(new float3(dia.x, off.x, off.y), v), math.dot(new float3(off.x, dia.y, off.z), v), math.dot(new float3(off.y, off.z, dia.z), v));
                    float l = math.length(n);
                    if (l < 1e-6f) break;
                    v = n / l;
                }

                v = math.normalize(v);
                if (math.csum(v) < 0) v = -v;
                float lo = 0, hi = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r || k.m[t] <= 0) continue;
                    float3 q = k.p[t] - mean;
                    float u = math.dot(q, v);
                    k.ideal[t] = u;
                    lo = math.min(lo, u);
                    hi = math.max(hi, u);
                    rest += k.m[t] * math.max(0, math.dot(q, q) - u * u);
                }

                float len = math.max(hi - lo, 1e-3f);
                for (int t = 0; t < k.T; t++)
                    if (k.part[t] == r) k.ideal[t] = k.m[t] > 0 ? (k.ideal[t] - lo) / len : 0;
                k.init[r * 2] = mean + v * lo;
                k.init[r * 2 + 1] = mean + v * hi;
            }

            return rest;
        }

        static void ColorWeights(ref C k, Cfg* c)
        {
            int* wn = k.I + c->wNear, off = k.I + c->useOff, uses = k.I + c->uses, ug = k.I + c->useG, v = k.I + c->wVal, gi = k.I + c->gi, gf = k.I + c->gf;
            for (int g = 0; g < c->n; g++)
            {
                float s = 0, n = 0;
                for (int i = off[g]; i < off[g + 1]; i++)
                {
                    float m = ug[i] * ug[i] * k.m[uses[i]];
                    s += m * k.ideal[uses[i]];
                    n += m;
                }

                k.wt[g] = wn[n > 0 ? math.clamp((int)(s / n * 64 + 0.5f), 0, 64) : 0];
            }

            for (int t = 0; t < k.T; t++)
            {
                int o = t * 4;
                k.acc[t] = v[k.wt[gi[o]]] * gf[o] + v[k.wt[gi[o + 1]]] * gf[o + 1] + v[k.wt[gi[o + 2]]] * gf[o + 2] + v[k.wt[gi[o + 3]]] * gf[o + 3] + 8;
                k.w[t] = (k.acc[t] >> 4) / 64f;
            }
        }

        /// <summary>今の重みに合う端の色を最小二乗で決めて量子化する。明暗の順が逆になったら false (書式では、逆は別の意味になる)。</summary>
        static bool ColorEnds(ref C k, Cfg* c)
        {
            int* cn = k.I + c->cNear, cv = k.I + c->cVal;
            float3* z = stackalloc float3[2];
            for (int r = 0; r < c->parts; r++)
            {
                float aa = 0, ab = 0, bb = 0;
                float3 x = 0, y = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.part[t] != r) continue;
                    float w = k.w[t], u = 1 - w, mu = k.m[t] * u, mw = k.m[t] * w;
                    aa += mu * u;
                    ab += mu * w;
                    bb += mw * w;
                    x += mu * k.p[t];
                    y += mw * k.p[t];
                }

                float det = aa * bb - ab * ab;
                if (det > 1e-3f * (aa + bb) * (aa + bb) + 1e-9f)
                {
                    z[0] = (x * bb - y * ab) / det;
                    z[1] = (y * aa - x * ab) / det;
                }
                else
                {
                    z[0] = k.init[r * 2];
                    z[1] = k.init[r * 2 + 1];
                }

                int s0 = 0, s1 = 0;
                for (int i = 0; i < 3; i++)
                {
                    int q0 = k.ep[r * 6 + i] = cn[math.clamp((int)(z[0][i] + 0.5f), 0, 255)], q1 = k.ep[r * 6 + 3 + i] = cn[math.clamp((int)(z[1][i] + 0.5f), 0, 255)];
                    s0 += cv[q0];
                    s1 += cv[q1];
                }

                if (s1 < s0) return false;
            }

            return true;
        }

        static void Ends(ref C k, Cfg* c, float3* a, float3* l)
        {
            int* cv = k.I + c->cVal;
            for (int r = 0; r < c->parts; r++)
            {
                int* e = k.ep + r * 6;
                a[r] = new float3(cv[e[0]], cv[e[1]], cv[e[2]]);
                l[r] = new float3(cv[e[3]], cv[e[4]], cv[e[5]]) - a[r];
            }
        }

        static float ColorCost(ref C k, Cfg* c, float stop)
        {
            float3* a = stackalloc float3[2], l = stackalloc float3[2];
            Ends(ref k, c, a, l);
            float s = 0;
            for (int t = 0; t < k.T && s < stop; t++)
            {
                int r = k.part[t];
                float3 d = a[r] + l[r] * k.w[t] - k.p[t];
                s += k.cost[t] = math.dot(d * d, ChannelWeight) * k.m[t];
            }

            return s;
        }

        static void ColorKeep(ref C k, Cfg* c, int cfg, int seed, float cost)
        {
            if (cost >= k.best->cost) return;
            k.best->cost = cost;
            k.best->cfg = cfg;
            k.best->seed = seed;
            for (int i = 0; i < c->n; i++) k.best->wt[i] = (byte)k.wt[i];
            for (int i = 0; i < 6 * c->parts; i++) k.best->ep[i] = (byte)k.ep[i];
            ulong a = 0, b = 0;
            for (int t = 0; t < k.T; t++) if (k.part[t] != 0) Mark(ref a, ref b, t);
            k.best->pa = a;
            k.best->pb = b;
        }

        /// <summary>重みの点を 1 つずつ動かして、誤差が減る方へ進む。k.cost は今の画素ごとの誤差。</summary>
        static void ColorDescend(ref C k, Cfg* c, int rounds)
        {
            float3* a = stackalloc float3[2], l = stackalloc float3[2];
            Ends(ref k, c, a, l);
            int* v = k.I + c->wVal, off = k.I + c->useOff, uses = k.I + c->uses, ug = k.I + c->useG;
            for (int round = 0; round < rounds; round++)
            {
                bool any = false;
                for (int g = 0; g < c->n; g++)
                {
                    int w0 = k.wt[g], bw = w0, i0 = off[g], i1 = off[g + 1];
                    float cur = 0;
                    for (int i = i0; i < i1; i++) cur += k.cost[uses[i]];
                    float bd = cur - 1e-3f;
                    if (bd <= 0) continue;
                    for (int dir = -1; dir <= 1; dir += 2)
                        for (int w1 = w0 + dir; w1 >= 0 && w1 < c->wL && math.abs(w1 - w0) <= 2; w1 += dir)
                        {
                            int dv = v[w1] - v[w0];
                            float s = 0;
                            for (int i = i0; i < i1 && s < bd; i++)
                            {
                                int t = uses[i], r = k.part[t];
                                float3 d = a[r] + l[r] * (((k.acc[t] + dv * ug[i]) >> 4) / 64f) - k.p[t];
                                s += math.dot(d * d, ChannelWeight) * k.m[t];
                            }

                            if (s < bd)
                            {
                                bd = s;
                                bw = w1;
                            }
                        }

                    if (bw == w0) continue;
                    k.wt[g] = bw;
                    any = true;
                    for (int i = i0; i < i1; i++)
                    {
                        int t = uses[i], r = k.part[t];
                        k.acc[t] += (v[bw] - v[w0]) * ug[i];
                        k.w[t] = (k.acc[t] >> 4) / 64f;
                        float3 d = a[r] + l[r] * k.w[t] - k.p[t];
                        k.cost[t] = math.dot(d * d, ChannelWeight) * k.m[t];
                    }
                }

                if (!any) break;
            }
        }

        static void ColorSearch(ref C k, ref ColorCtx x, int parts, int seed, int keep)
        {
            ColorFit(ref k, parts);
            float* e = stackalloc float[4];
            int* id = stackalloc int[4];
            int n = 0;
            for (int i = 0; i < x.nCfg; i++)
            {
                var c = x.cfg + i;
                if (c->parts != parts) continue;
                ColorWeights(ref k, c);
                if (!ColorEnds(ref k, c)) continue;
                float stop = n < keep ? float.MaxValue : e[n - 1], v = ColorCost(ref k, c, stop);
                if (v < stop) Push(e, id, ref n, keep, v, i);
            }

            for (int i = 0; i < n && e[i] <= k.best->cost * 2.5f; i++)
            {
                var c = x.cfg + id[i];
                ColorWeights(ref k, c);
                if (!ColorEnds(ref k, c)) continue;
                ColorKeep(ref k, c, id[i], seed, ColorCost(ref k, c, float.MaxValue));
                for (int r = 0; r < 3; r++)
                {
                    ColorDescend(ref k, c, 3);
                    float a = ColorCost(ref k, c, float.MaxValue);
                    ColorKeep(ref k, c, id[i], seed, a);
                    if (!ColorEnds(ref k, c)) break;
                    float b = ColorCost(ref k, c, float.MaxValue);
                    ColorKeep(ref k, c, id[i], seed, b);
                    if (b > a * 0.995f) break;
                }
            }
        }

        static float ColorDist(float3 a, float3 b)
        {
            float3 d = a - b;
            return d.x * d.x + 2 * d.y * d.y + d.z * d.z;
        }

        /// <summary>色を 2 つの集まりに分ける。start = 0: 平均から一番遠い色から、1: 明るさの両端から始める。</summary>
        static void ColorCluster(ref C k, int start, ref ulong ma, ref ulong mb, ref ulong la, ref ulong lb)
        {
            int i0 = 0, i1 = 0;
            var lum = new float3(1, 2, 1);
            for (int t = 0; t < k.T; t++)
            {
                if (k.m[t] <= 0) continue;
                if (start == 1)
                {
                    if (k.m[i0] <= 0 || math.dot(k.p[t], lum) < math.dot(k.p[i0], lum)) i0 = t;
                    if (k.m[i1] <= 0 || math.dot(k.p[t], lum) > math.dot(k.p[i1], lum)) i1 = t;
                }
                else if (ColorDist(k.p[t], k.p[0]) > ColorDist(k.p[i0], k.p[0])) i0 = t;
            }

            if (start == 0)
                for (int t = 0; t < k.T; t++)
                    if (k.m[t] > 0 && ColorDist(k.p[t], k.p[i0]) > ColorDist(k.p[i1], k.p[i0])) i1 = t;
            float3 a = k.p[i0], b = k.p[i1];
            for (int it = 0; it < 6; it++)
            {
                float4 s0 = 0, s1 = 0;
                ma = mb = la = lb = 0;
                for (int t = 0; t < k.T; t++)
                {
                    if (k.m[t] <= 0) continue;
                    Mark(ref la, ref lb, t);
                    var v = new float4(k.p[t], 1) * k.m[t];
                    if (ColorDist(k.p[t], b) < ColorDist(k.p[t], a))
                    {
                        Mark(ref ma, ref mb, t);
                        s1 += v;
                    }
                    else s0 += v;
                }

                if (s0.w > 0) a = s0.xyz / s0.w;
                if (s1.w > 0) b = s1.xyz / s1.w;
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void ColorBlock(void* ctx, int b)
        {
            ref var x = ref *(ColorCtx*)ctx;
            var best = x.best + b;
            best->cfg = -1;
            best->cost = float.MaxValue;
            if (x.need[b] == 0) return;
            int bs = x.bs, T = bs * bs, bx = (x.w + bs - 1) / bs, x0 = b % bx * bs, y0 = b / bx * bs;
            // T は 128 まで
            float3* p = stackalloc float3[128], init = stackalloc float3[4];
            float* f = stackalloc float[128 * 4];
            int* q = stackalloc int[128 * 2 + 64 + 12];
            var k = new C { T = T, p = p, init = init, m = f, ideal = f + 128, w = f + 256, cost = f + 384, part = q, acc = q + 128, wt = q + 256, ep = q + 320, I = x.I, best = best };
            for (int t = 0; t < T; t++)
            {
                int px = x0 + t % bs, py = y0 + t / bs, o = py * x.w + px;
                k.m[t] = 0;
                k.p[t] = 0;
                k.part[t] = 0;
                k.ideal[t] = 0;
                if (px >= x.w || py >= x.h) continue;
                var c = x.target[o];
                if (c.a < 255) return;
                k.m[t] = x.imp != null ? x.imp[o] : 1;
                k.p[t] = new float3(c.r, c.g, c.b);
            }

            ColorSearch(ref k, ref x, 1, 0, 3);

            // 領域 2 つ: 色を 2 つの集まりに分け、それに近い分け方のうち、線からはみ出す誤差の小さいものを試す
            int* cand = stackalloc int[24], li = stackalloc int[12];
            float* le = stackalloc float[12];
            int nc = 0;
            for (int start = 0; start < 2; start++)
            {
                ulong ma = 0, mb = 0, la = 0, lb = 0;
                ColorCluster(ref k, start, ref ma, ref mb, ref la, ref lb);
                int n = math.countbits(la) + math.countbits(lb), nl = 0;
                for (int i = 0; i < x.nPart; i++)
                {
                    int d = math.countbits((x.pa[i] ^ ma) & la) + math.countbits((x.pb[i] ^ mb) & lb);
                    Push(le, li, ref nl, 12, math.min(d, n - d), i);
                }

                for (int i = 0; i < nl; i++)
                {
                    bool has = false;
                    for (int j = 0; j < nc && !has; j++) has = cand[j] == li[i];
                    if (!has) cand[nc++] = li[i];
                }
            }

            int no = 0;
            for (int i = 0; i < nc; i++)
            {
                SetPart(k.part, T, x.pa[cand[i]], x.pb[cand[i]]);
                Push(le, li, ref no, 4, ColorFit(ref k, 2), cand[i]);
            }

            for (int i = 0; i < no; i++)
            {
                SetPart(k.part, T, x.pa[li[i]], x.pb[li[i]]);
                ColorSearch(ref k, ref x, 2, x.seeds[li[i]], 2);
            }
        }

        // ================================================================== 色の RDO (前のブロックのくり返し)
        internal struct ColorRdoCtx
        {
            public float4* block, target;  // [ブロック * T + 画素] (L*, a*, b*) × 不透明度、不透明度 × 100
            public float* imp;             // 同じ並び (null 可)
            public byte* ok, hold;         // hold = 置き換えないブロック (null 可。写す元にはなる)
            public int* id, last, pick;
            public int nb, T, window;
            public float maxDeltaE, flatMean, flatSpread;
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> ColorRdoF = BurstOps.Compile(ColorRdo);

        static float4 Mean(float4* p, int T)
        {
            float4 s = 0;
            for (int t = 0; t < T; t++) s += p[t];
            return s / T;
        }

        /// <summary>重み付きの誤差の 2 乗和。stop を超えたら途中でやめる。</summary>
        static float Err(float4* a, float4* t, float* imp, int T, float stop)
        {
            float e = 0;
            for (int i = 0; i < T && e <= stop; i += 8)
                for (int j = i; j < math.min(T, i + 8); j++)
                {
                    float4 d = a[j] - t[j];
                    e += math.dot(d, d) * (imp != null ? imp[j] : 1f);
                }

            return e;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void ColorRdo(void* ctx, int _)
        {
            ref var c = ref *(ColorRdoCtx*)ctx;
            int T = c.T, nb = c.nb;
            var mem = (float4*)UnsafeUtility.Malloc(nb * 16L * 2 + nb * 8L, 64, Allocator.Persistent);
            float4* tm = mem, dm = mem + nb;
            var flat = (float*)(mem + 2 * nb);
            var recent = (int*)(flat + nb); // 窓の中の別の内容のブロック (古い順)
            int nr = 0;
            for (int b = 0; b < nb; b++)
            {
                if (c.ok[b] == 0) continue;
                dm[b] = Mean(c.block + b * T, T);
                tm[b] = Mean(c.target + b * T, T);
                float4 v = 0;
                for (int t = 0; t < T; t++)
                {
                    float4 d = c.target[b * T + t] - tm[b];
                    v += d * d;
                }

                flat[b] = c.flatMean * math.saturate(2 - math.sqrt(math.csum(v) / T) / c.flatSpread);
            }

            for (int b = 0; b < nb; b++)
            {
                c.pick[b] = -1;
                if (c.ok[b] == 0) continue;
                int l = c.last[c.id[b]];
                if ((l < 0 || l < b - c.window) && (c.hold == null || c.hold[b] == 0))
                {
                    float4* t = c.target + b * T;
                    float* imp = c.imp != null ? c.imp + b * T : null;
                    // 増えてよい誤差は 2 乗で足す (元の誤差と、置き換えで増える誤差は別々に起きるため)
                    float e0 = math.sqrt(Err(c.block + b * T, t, imp, T, float.MaxValue) / T) + flat[b] * math.length(tm[b] - dm[b]);
                    float bestE = math.sqrt(e0 * e0 + c.maxDeltaE * c.maxDeltaE);
                    int best = -1;
                    for (int ri = nr - 1; ri >= 0; ri--)
                    {
                        int j = recent[ri];
                        if (j < b - c.window) break;
                        if (c.last[c.id[j]] != j) continue;
                        // 誤差 (RMS) は平均の差より小さくならないので、候補を素早く外せる
                        float gap = math.length(tm[b] - dm[j]);
                        if (gap * (1 + flat[b]) > bestE) continue;
                        float lim = bestE - flat[b] * gap, e = math.sqrt(Err(c.block + j * T, t, imp, T, lim * lim * T * 1.0001f) / T) + flat[b] * gap;
                        if (e <= bestE)
                        {
                            bestE = e;
                            best = j;
                        }
                    }

                    if (best >= 0)
                    {
                        UnsafeUtility.MemCpy(c.block + b * T, c.block + best * T, T * 16L);
                        dm[b] = dm[best];
                        c.id[b] = c.id[best];
                        c.pick[b] = best;
                    }
                }

                c.last[c.id[b]] = b;
                recent[nr++] = b;
                // 使わなくなったもの (置き換わった・窓から外れた) がたまったら詰める
                if (nr > 2 * c.window || nr >= nb)
                {
                    int m = 0;
                    for (int i = 0; i < nr; i++)
                        if (recent[i] >= b - c.window && c.last[c.id[recent[i]]] == recent[i]) recent[m++] = recent[i];
                    nr = m;
                }
            }

            UnsafeUtility.Free(mem, Allocator.Persistent);
        }
    }
}
