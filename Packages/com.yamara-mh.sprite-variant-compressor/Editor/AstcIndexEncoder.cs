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
        /// <summary>
        /// 画素が各マスを指したときの、色にしたあとの誤差 (2 乗和) を求めるもと: 色違いごとのパレットと元の色、画素の重み (アトラスの使わない場所は全部 0)。
        /// </summary>
        internal sealed class CellTable
        {
            public readonly float[] nodes, X, gw; // nodes = [色違い * 4 + チャンネル][マス]
            public readonly int[] piece;
            public readonly int G, K;

            public CellTable(Color32[] palette, int G, int K, float[] X, float[] gw, int[] piece)
            {
                int GG = G * G;
                (this.G, this.K, this.X, this.gw, this.piece) = (G, K, X, gw, piece);
                nodes = new float[GG * K * 4];
                for (int k = 0; k < K; k++)
                    for (int i = 0; i < GG; i++)
                    {
                        var c = palette[k * GG + i];
                        int o = k * 4 * GG + i;
                        nodes[o] = c.r / 255f;
                        nodes[o + GG] = c.g / 255f;
                        nodes[o + 2 * GG] = c.b / 255f;
                        nodes[o + 3 * GG] = c.a / 255f;
                    }
            }

            /// <summary>パレットの代わりに、SOM のマス ([マス][色違い * 4 + チャンネル]) を使う。</summary>
            public CellTable(float[] cells, int G, int K, float[] X, float[] gw, int[] piece)
            {
                int GG = G * G, D = K * 4;
                (this.G, this.K, this.X, this.gw, this.piece) = (G, K, X, gw, piece);
                nodes = new float[GG * D];
                for (int i = 0; i < GG; i++)
                    for (int d = 0; d < D; d++) nodes[d * GG + i] = Math.Max(0, Math.Min(1, cells[i * D + d]));
            }

            CellTable(CellTable t, float[] nodes, float[] X, int G)
            {
                (this.G, K, gw, piece) = (G, t.K, t.gw, t.piece);
                this.nodes = nodes;
                this.X = X;
            }

            /// <summary>パレットを読む位置を丸めないとき、マスの間を何等分して調べるか (1〜4。細かいほど画質が良いが、
            /// 調べる位置の数が時間とメモリに効くので、1 辺 FineMax まで。49 以上のパレットは分けず、一番近いマスの色とみなす)。</summary>
            public static int Steps(int G, bool snap) => snap ? 1 : Math.Max(1, Math.Min(MaxSteps, (FineMax - 1) / Math.Max(1, G - 1)));

            internal static int FineMax = 96, MaxSteps = 4;

            /// <summary>
            /// パレットを読む位置を丸めないとき用: マスの間を steps 等分した位置の色 (GPU のバイリニアと同じ混ぜ方) を、細かいマスとして持つ表。
            /// インデックスの値は一番近い細かいマスとして扱う。
            /// </summary>
            public CellTable Between(int steps)
            {
                if (steps <= 1) return this;
                int F = (G - 1) * steps + 1, GG = G * G;
                var n = new float[F * F * K * 4];
                Parallel.For(0, K * 4, d =>
                {
                    for (int y = 0; y < F; y++)
                        for (int x = 0; x < F; x++)
                        {
                            int x0 = Math.Min(x / steps, G - 2), y0 = Math.Min(y / steps, G - 2), o = d * GG + y0 * G + x0;
                            float fx = x / (float)steps - x0, fy = y / (float)steps - y0;
                            float a = nodes[o] + (nodes[o + 1] - nodes[o]) * fx, b = nodes[o + G] + (nodes[o + G + 1] - nodes[o + G]) * fx;
                            n[d * F * F + y * F + x] = a + (b - a) * fy;
                        }
                });
                return new CellTable(this, n, X, F);
            }

            /// <summary>誤差を ΔE の 2 乗で測る表 (値を (L*, a*, b*) × 不透明度、不透明度 × 100 にしたもの)。</summary>
            public CellTable InLab()
            {
                int GG = G * G;
                var lut = SpriteVariantBuilder.DiceLayout.LinLut;
                var n = new float[nodes.Length];
                var cell = new float[GG * 4];
                for (int k = 0; k < K; k++)
                {
                    for (int i = 0; i < GG; i++)
                        for (int c = 0; c < 4; c++) cell[i * 4 + c] = nodes[(k * 4 + c) * GG + i];
                    var lab = BurstOps.LabPremul(cell, lut, true);
                    for (int i = 0; i < GG; i++)
                        for (int c = 0; c < 4; c++) n[(k * 4 + c) * GG + i] = lab[i * 4 + c];
                    BurstOps.Return(lab);
                }

                return new CellTable(this, n, BurstOps.LabPremul(X, lut, true), G);
            }

            internal unsafe AstcBurst.Cells Ptr(float* n, float* x, float* g, int* p) => new AstcBurst.Cells { nodes = n, X = x, gw = g, piece = p, GG = G * G, K = K };
        }

        static readonly Dictionary<int, AstcBurst.Pool> s_pools = new Dictionary<int, AstcBurst.Pool>(), s_colorPools = new Dictionary<int, AstcBurst.Pool>();

        static AstcBurst.Pool PoolOf(Dictionary<int, AstcBurst.Pool> cache, int bs, Config[] configs)
        {
            lock (cache) return cache.TryGetValue(bs, out var p) ? p : cache[bs] = AstcBurst.MakePool(configs, Partitions(bs));
        }

        static byte[] CellOf(int G) => Enumerable.Range(0, 256).Select(i => (byte)Quality.ToGrid((byte)i, G, true)).ToArray();

        /// <summary>ブロックの画素ごとの補間の位置 (0〜64)。</summary>
        static unsafe int Weight(Config c, AstcBurst.Best* b, int plane, int t)
        {
            int s = 8;
            for (int i = t * 4; i < t * 4 + 4; i++) s += c.w.value[b->wt[plane * c.n + c.gi[i]]] * c.gf[i];
            return s >> 4;
        }

        static unsafe int PartOf(AstcBurst.Best* b, int t) => (int)((t < 64 ? b->pa >> t : b->pb >> (t - 64)) & 1);

        /// <summary>
        /// 圧縮済みのインデックスを、パレットで色にしたあとの誤差が小さくなるように作り直す。dec は展開した値 (書き換える)。
        /// </summary>
        /// <param name="effort">丁寧さ (1 = ふつう)。</param>
        public static unsafe byte[] Refine(byte[] raw, Color32[] dec, int w, int h, int bs, CellTable cells, float effort, out int replaced, out double before, out double after)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, nb = bx * by, T = bs * bs, G = cells.G;
            replaced = 0;
            before = after = 0;
            if (raw.Length != nb * 16) return raw;
            var outRaw = (byte[])raw.Clone();
            var configs = Configs(bs);
            var pool = PoolOf(s_pools, bs, configs);
            var cellOf = CellOf(G);
            var cell16 = new byte[65536];
            for (int i = 0; i < cell16.Length; i++) cell16[i] = cellOf[Unorm[i]];
            var best = new AstcBurst.Best[nb];
            fixed (float* pn = cells.nodes, px = cells.X, pg = cells.gw)
            fixed (int* pp = cells.piece, pi = pool.ints, ps = pool.seeds)
            fixed (AstcBurst.Cfg* pc = pool.cfg)
            fixed (ulong* pa = pool.pa, pb = pool.pb)
            fixed (byte* p16 = cell16, p8 = cellOf)
            fixed (Color32* pd = dec)
            fixed (AstcBurst.Best* pr = best)
            {
                var ctx = new AstcBurst.IndexCtx
                {
                    cells = cells.Ptr(pn, px, pg, pp), cfg = pc, I = pi, seeds = ps, pa = pa, pb = pb, cell16 = p16, cellOf = p8, dec = pd, best = pr,
                    nCfg = configs.Length, nPart = pool.seeds.Length, w = w, h = h, bs = bs, G = G, effort = effort,
                    scratch = BurstOps.Scratch.Make(AstcBurst.IndexScratch(bs, G), nb),
                };
                BurstOps.Run(AstcBurst.IndexF, ref ctx, nb);
                ctx.scratch.Free();
            }

            Parallel.For(0, nb, b =>
            {
                if (best[b].cfg < 0) return;
                fixed (AstcBurst.Best* r = &best[b])
                {
                    var c = configs[r->cfg];
                    Write(c, r, outRaw, b * 16);
                    // 展開した値
                    var cv = c.c.value;
                    int x0 = b % bx * bs, y0 = b / bx * bs;
                    for (int t = 0; t < T; t++)
                    {
                        int x = x0 + t % bs, y = y0 + t / bs;
                        if (x >= w || y >= h) continue;
                        int p = PartOf(r, t) * 4, wu = Weight(c, r, 0, t), wv = c.planes == 2 ? Weight(c, r, 1, t) : wu;
                        byte u = Unorm[(cv[r->ep[p]] * 257 * (64 - wu) + cv[r->ep[p + 1]] * 257 * wu + 32) >> 6];
                        byte v = Unorm[(cv[r->ep[p + 2]] * 257 * (64 - wv) + cv[r->ep[p + 3]] * 257 * wv + 32) >> 6];
                        dec[y * w + x] = new Color32(u, u, u, v);
                    }
                }
            });
            foreach (var r in best)
            {
                before += r.baseCost;
                after += r.cfg >= 0 ? r.cost : r.baseCost;
                if (r.cfg >= 0) replaced++;
            }

            return outRaw;
        }

        /// <summary>ブロックの内容ごとの番号 (同じバイト列なら同じ)。</summary>
        internal static int[] ContentIds(byte[] raw)
        {
            var known = new Dictionary<(ulong, ulong), int>();
            var id = new int[raw.Length / 16];
            for (int b = 0; b < id.Length; b++)
            {
                var key = (BitConverter.ToUInt64(raw, b * 16), BitConverter.ToUInt64(raw, b * 16 + 8));
                if (!known.TryGetValue(key, out id[b])) known[key] = id[b] = known.Count;
            }

            return id;
        }

        /// <summary>LZ4 の窓は 64 KB = 4096 ブロック。</summary>
        internal const int RdoWindow = 4000;

        /// <summary>
        /// LZ4 向け: ブロックを、前 (LZ4 の窓の中) にある別のブロックと同じバイト列にする。色にしたあとの誤差 (cells の 2 乗和。InLab なら ΔE の 2 乗) の増え方が画素あたり limit 以下のときだけ。
        /// dec は展開した値 (書き換える)。
        /// </summary>
        public static unsafe byte[] Rdo(byte[] raw, Color32[] dec, int w, int h, int bs, CellTable cells, float limit, out int replaced, out double increase)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, nb = bx * by, T = bs * bs, G = cells.G, GG = G * G;
            replaced = 0;
            increase = 0;
            if (raw.Length != nb * 16 || limit <= 0) return raw;
            var r = (byte[])raw.Clone();
            var grid = CellOf(G);
            int batch = Math.Max(16, Math.Min(512, (64 << 20) / (T * GG * 4))); // 誤差の表をまとめて並列に作る数 (約 64 MB まで)
            var cell = new short[nb * T]; // 展開結果のマス (端のはみ出すブロックは使わない)
            var ok = new byte[nb];
            for (int b = 0; b < nb; b++)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                if (x0 + bs > w || y0 + bs > h) continue;
                ok[b] = 1;
                for (int t = 0; t < T; t++)
                {
                    var d = dec[(y0 + t / bs) * w + x0 + t % bs];
                    cell[b * T + t] = (short)(grid[d.a] * G + grid[d.r]);
                }
            }

            int[] id = ContentIds(raw), last = Enumerable.Repeat(-1, nb).ToArray(), pick = new int[batch];
            var inc = new float[batch];
            var cap = BlockCaps(cells, w, bs, bx, ok, limit);
            var tabs = new float[batch * T * GG];
            fixed (float* pn = cells.nodes, px = cells.X, pg = cells.gw, pt = tabs, pinc = inc)
            fixed (int* pp = cells.piece, pid = id, pl = last, pk = pick)
            fixed (short* pc = cell)
            fixed (byte* po = ok)
            fixed (float* pcap = cap)
                for (int from = 0; from < nb; from += batch)
                {
                    var ctx = new AstcBurst.IndexRdoCtx
                    {
                        cells = cells.Ptr(pn, px, pg, pp), cell = pc, ok = po, id = pid, last = pl, tabs = pt, inc = pinc, pick = pk,
                        w = w, bs = bs, from = from, count = Math.Min(batch, nb - from), window = RdoWindow, cap = pcap,
                    };
                    BurstOps.Run(AstcBurst.IndexRdoF, ref ctx, ctx.count);
                    AstcBurst.IndexRdoSerialF.Invoke(&ctx, 0);
                    for (int i = 0; i < ctx.count; i++)
                    {
                        int b = from + i, s = pick[i];
                        if (ok[b] == 0 || s < 0) continue;
                        CopyBlock(r, dec, s, b, bx, bs, w);
                        increase += inc[i];
                        replaced++;
                    }
                }

            return r;
        }

        /// <summary>
        /// ブロックごとの、増えてよい誤差 (ΔE の 2 乗の和)。なめらかな所では、画素ごとの差が小さくても、ブロックごとの色のずれが四角く見えるので、
        /// ΔE で半分まで厳しくする (色の RDO が平均のずれを二重に数えるのと同じ)。見分けられない差 (RdoFloor) までは、どこでも許す。
        /// </summary>
        static float[] BlockCaps(CellTable cells, int w, int bs, int bx, byte[] ok, float limit)
        {
            int T = bs * bs, K = cells.K;
            var X = cells.X;
            float per = limit / K, floor = Math.Min(per, SpriteVariantBuilder.RdoFloor * SpriteVariantBuilder.RdoFloor);
            var cap = new float[ok.Length];
            System.Threading.Tasks.Parallel.For(0, ok.Length, b =>
            {
                if (ok[b] == 0) return;
                int x0 = b % bx * bs, y0 = b / bx * bs;
                for (int k = 0; k < K; k++)
                {
                    double var = 0;
                    for (int c = 0; c < 4; c++)
                    {
                        double s = 0, s2 = 0;
                        int n = 0;
                        for (int t = 0; t < T; t++)
                        {
                            int p = (y0 + t / bs) * w + x0 + t % bs;
                            if (cells.piece != null && cells.piece[p] < 0) continue;
                            float v = X[(p * K + k) * 4 + c];
                            s += v;
                            s2 += v * v;
                            n++;
                        }

                        if (n > 0) var += Math.Max(0, s2 / n - s / n * (s / n));
                    }

                    float flat = Math.Max(0, Math.Min(1, 2 - (float)Math.Sqrt(var) / SpriteVariantBuilder.RdoFlatSpread));
                    cap[b] += Math.Max(floor, per / ((1 + flat) * (1 + flat))) * T;
                }
            });
            return cap;
        }

        /// <summary>ブロック s のバイト列と展開した値を、ブロック b に写す (前から順に呼ぶ)。</summary>
        internal static void CopyBlock(byte[] raw, Color32[] dec, int s, int b, int bx, int bs, int w)
        {
            Buffer.BlockCopy(raw, s * 16, raw, b * 16, 16);
            for (int y = 0; y < bs; y++) Array.Copy(dec, (s / bx * bs + y) * w + s % bx * bs, dec, (b / bx * bs + y) * w + b % bx * bs, bs);
        }
    }
}
