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

        /// <summary>
        /// need のブロックを、画素の重み imp を付けて圧縮する。戻り値 = ブロックを差し替えた生データ (作れなかったブロックは元のまま)。dec は展開した色 (書き換える)。
        /// </summary>
        public static unsafe byte[] EncodeColor(byte[] raw, Color32[] dec, Color32[] target, float[] imp, bool[] need, int w, int h, int bs)
        {
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, T = bs * bs;
            var res = (byte[])raw.Clone();
            if (T > 128) return res;
            var configs = ColorConfigs(bs);
            var pool = PoolOf(s_colorPools, bs, configs);
            var best = new AstcBurst.Best[bx * by];
            var nd = need.Select(v => (byte)(v ? 1 : 0)).ToArray();
            fixed (float* pm = imp)
            fixed (int* pi = pool.ints, ps = pool.seeds)
            fixed (AstcBurst.Cfg* pc = pool.cfg)
            fixed (ulong* pa = pool.pa, pb = pool.pb)
            fixed (byte* pn = nd)
            fixed (Color32* pt = target)
            fixed (AstcBurst.Best* pr = best)
            {
                var ctx = new AstcBurst.ColorCtx
                {
                    cfg = pc, I = pi, seeds = ps, pa = pa, pb = pb, need = pn, target = pt, imp = pm, best = pr,
                    nCfg = configs.Length, nPart = pool.seeds.Length, w = w, h = h, bs = bs,
                };
                BurstOps.Run(AstcBurst.ColorF, ref ctx, bx * by);
            }

            Parallel.For(0, bx * by, b =>
            {
                if (best[b].cfg < 0) return;
                fixed (AstcBurst.Best* r = &best[b])
                {
                    var c = configs[r->cfg];
                    WriteColor(c, r, res, b * 16);
                    var cv = c.c.value;
                    int x0 = b % bx * bs, y0 = b / bx * bs;
                    for (int t = 0; t < T; t++)
                    {
                        int x = x0 + t % bs, y = y0 + t / bs;
                        if (x >= w || y >= h) continue;
                        int o = PartOf(r, t) * 6, wu = Weight(c, r, 0, t);
                        byte C(byte e0, byte e1) => Unorm[(cv[e0] * 257 * (64 - wu) + cv[e1] * 257 * wu + 32) >> 6];
                        dec[y * w + x] = new Color32(C(r->ep[o], r->ep[o + 3]), C(r->ep[o + 1], r->ep[o + 4]), C(r->ep[o + 2], r->ep[o + 5]), 255);
                    }
                }
            });
            return res;
        }

        static unsafe void WriteColor(Config c, AstcBurst.Best* k, byte[] raw, int o)
        {
            var z = new Bits();
            z.Put(0, c.mode, 11);
            z.Put(11, c.parts - 1, 2);
            int start = 17;
            if (c.parts == 1) z.Put(13, 8, 4);
            else
            {
                z.Put(13, k->seed, 10);
                z.Put(23, 8 << 2, 6);
                start = 29;
            }

            // 並び: r0, r1, g0, g1, b0, b1
            var ev = new int[6 * c.parts];
            for (int r = 0; r < c.parts; r++)
                for (int i = 0; i < 3; i++)
                {
                    ev[r * 6 + i * 2] = c.c.code[k->ep[r * 6 + i]];
                    ev[r * 6 + i * 2 + 1] = c.c.code[k->ep[r * 6 + 3 + i]];
                }

            WriteIse(ref z, start, c.c.range, ev, ev.Length);
            var wv = new int[c.n];
            for (int g = 0; g < c.n; g++) wv[g] = c.w.code[k->wt[g]];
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
