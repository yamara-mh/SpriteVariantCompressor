using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// パレットを ASTC で圧縮するときに、絵で使われ方の多いマス・グラデーションで隣り合うマスの色が保たれる入力を探す。
    /// ASTC のブロックに離れた色が混ざると、近い色どうしが別々の方向へずれ、なめらかなグラデーションに境目の線が出る。
    /// 使われないマスの色は何でもよいので、ブロックの色の幅が狭くなるように埋める。入力を少しずつ変えて圧縮し、ブロックごとに一番良いものを選ぶ
    /// (ASTC のブロックは独立して圧縮される)。そのまま圧縮したものより悪くはならない。
    /// </summary>
    static class PaletteEncoder
    {
        /// <summary>マスの使われ方: マスごとの重みと、なめらかな所で隣り合うマスの組の重み (色違いごと)。</summary>
        public sealed class Usage
        {
            public int G, K;
            public float[] weight;                             // [k * G * G + c]
            public Dictionary<int, List<(int other, float w)>> pairs = new Dictionary<int, List<(int, float)>>(); // k * G * G + c → 相手
        }

        /// <summary>なめらかとみなす、隣り合う画素の色の差 (0〜1、RGBA の一番大きい差)。</summary>
        const float SmoothDiff = 0.03f;

        /// <summary>隣り合うマスの色の差を保つ重み (マスの色そのものを 1 として) と、入力を変えて試す回数 (良くならなくなったら終わる)。</summary>
        const float PairWeight = 6f;
        const int Rounds = 16;

        /// <param name="X">画素ごとの色 (色違い順の乗算済み RGBA)。</param>
        /// <param name="care">色違いごとに描く画素か (null = 全部)。</param>
        /// <param name="neighbors">2 つの画素が絵の上でも隣か。</param>
        public static Usage Measure(Color32[] index, int w, int h, int G, int K, float[] X, float[] care, bool snap, int[] piece, Func<int, int, bool> neighbors)
        {
            int D = K * 4, GG = G * G;
            var count = new float[GG * K];
            var cell = new int[w * h];
            for (int p = 0; p < w * h; p++)
                cell[p] = (int)Quality.ToGrid(index[p].a, G, true) * G + (int)Quality.ToGrid(index[p].r, G, true);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if (piece != null && piece[p] < 0) continue;
                    for (int k = 0; k < K; k++)
                    {
                        if (care != null && care[p * K + k] <= 0) continue;
                        if (snap) count[k * GG + cell[p]] += 1;
                        else
                        {
                            float u = Mathf.Clamp(Quality.ToGrid(index[p].r, G, false), 0, G - 1), v = Mathf.Clamp(Quality.ToGrid(index[p].a, G, false), 0, G - 1);
                            int u0 = Math.Min((int)u, G - 2), v0 = Math.Min((int)v, G - 2);
                            float fu = u - u0, fv = v - v0;
                            int o = k * GG + v0 * G + u0;
                            count[o] += (1 - fu) * (1 - fv);
                            count[o + 1] += fu * (1 - fv);
                            count[o + G] += (1 - fu) * fv;
                            count[o + G + 1] += fu * fv;
                        }
                    }

                }

            // なめらかな所で隣り合うマスの組 (色違いごとに並列)
            var pcs = new Dictionary<long, float>[K];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var pc = pcs[k] = new Dictionary<long, float>();
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if (piece != null && piece[p] < 0) continue;
                    if (care != null && care[p * K + k] <= 0) continue;
                    int op = p * D + k * 4;
                    if (X[op + 3] < 0.98f) continue;
                    for (int dir = 0; dir < 2; dir++)
                    {
                        if (dir == 0 ? x + 1 >= w : y + 1 >= h) continue;
                        int q = dir == 0 ? p + 1 : p + w;
                        int a = Math.Min(cell[p], cell[q]), b = Math.Max(cell[p], cell[q]);
                        if (a == b || !neighbors(p, q)) continue;
                        int oq = q * D + k * 4;
                        if (X[oq + 3] < 0.98f) continue;
                        float m = 0;
                        for (int c = 0; c < 3; c++) m = Math.Max(m, Math.Abs(X[op + c] - X[oq + c]));
                        if (m > SmoothDiff) continue;
                        long key = ((long)(k * GG + a) << 32) | (uint)(k * GG + b);
                        pc.TryGetValue(key, out float n);
                        pc[key] = n + 1;
                    }
                }
            });

            var u2 = new Usage { G = G, K = K, weight = count };
            // 平方根: 広い所だけに合わせて、狭い所の色を捨てない
            for (int i = 0; i < count.Length; i++) count[i] = count[i] < 1e-3f ? 0 : Mathf.Sqrt(count[i]);
            void Add(int a, int b, float v)
            {
                if (!u2.pairs.TryGetValue(a, out var l)) u2.pairs[a] = l = new List<(int, float)>();
                l.Add((b, v));
            }

            foreach (var e in pcs.SelectMany(d => d))
            {
                if (e.Value < 3) continue;
                int a = (int)(e.Key >> 32), b = (int)(e.Key & 0xffffffff);
                float v = Mathf.Sqrt(e.Value) * PairWeight;
                Add(a, b, v);
                Add(b, a, v);
            }

            return u2;
        }

        /// <summary>SVCFormats.CompressPalette と同じ入出力。usage = null ならそのまま圧縮する。</summary>
        public static Color32[] Compress(Color32[] pal, int G, int K, SVCPaletteFormat f, int quality, Usage usage, out byte[] raw, out string error)
        {
            var first = SVCFormats.CompressPalette(pal, G, K, f, quality, out raw, out error);
            if (first == null || raw == null || usage == null || f == SVCPaletteFormat.Uncompressed) return first;
            int s = SVCFormats.PaletteStride(G, f), B = (int)f, nb = s / B, GG = G * G;
            if (raw.Length != nb * nb * K * 16) return first;

            var best = (Color32[])first.Clone();       // 展開した色 (G × G × K)
            var input = (Color32[])pal.Clone();        // ブロックごとに選んだ入力
            var bestRaw = (byte[])raw.Clone();
            var w = usage.weight;
            // ブロックごとのマス
            var cells = new List<int>[nb * nb * K];
            for (int k = 0; k < K; k++)
                for (int y = 0; y < G; y++)
                    for (int x = 0; x < G; x++)
                    {
                        int b = (k * nb + y / B) * nb + x / B;
                        (cells[b] ??= new List<int>()).Add((k * G + y) * G + x);
                    }

            double Cost(int b, Color32[] dec)
            {
                double e = 0;
                foreach (int c in cells[b])
                {
                    if (w[c] <= 0) continue;
                    int dr = dec[c].r - pal[c].r, dg = dec[c].g - pal[c].g, db = dec[c].b - pal[c].b, da = dec[c].a - pal[c].a;
                    e += w[c] * (dr * dr + dg * dg + db * db + da * da);
                    if (!usage.pairs.TryGetValue(c, out var list)) continue;
                    foreach (var (o, pw) in list)
                    {
                        // 相手が同じブロックなら同じ候補、別のブロックなら今の一番良いもの
                        bool same = o / GG == c / GG && o / G % G / B == c / G % G / B && o % G / B == c % G / B;
                        var od = same ? dec[o] : best[o];
                        int er = dr - (od.r - pal[o].r), eg = dg - (od.g - pal[o].g), eb = db - (od.b - pal[o].b);
                        e += (same ? 0.5 : 1) * pw * (er * er + eg * eg + eb * eb);
                    }
                }

                return e;
            }

            // 今の一番良いものの誤差。そのブロックか、組の相手のブロックが変わったときだけ測り直す
            var bestCost = Enumerable.Repeat(-1.0, cells.Length).ToArray();
            int BlockOf(int c) => (c / GG * nb + c / G % G / B) * nb + c % G / B;
            var linked = new HashSet<int>[cells.Length];
            for (int b = 0; b < cells.Length; b++)
            {
                linked[b] = new HashSet<int> { b };
                if (cells[b] == null) continue;
                foreach (int c in cells[b])
                    if (usage.pairs.TryGetValue(c, out var list))
                        foreach (var (o, _) in list) linked[b].Add(BlockOf(o));
            }

            int Try(Color32[] inp)
            {
                var dec = SVCFormats.CompressPalette(inp, G, K, f, quality, out byte[] r, out _);
                if (dec == null || r == null || r.Length != bestRaw.Length) return 0;
                int won = 0;
                for (int b = 0; b < cells.Length; b++)
                {
                    if (cells[b] == null) continue;
                    if (bestCost[b] < 0) bestCost[b] = Cost(b, best);
                    if (Cost(b, dec) >= bestCost[b] * 0.999) continue;
                    won++;
                    foreach (int l in linked[b]) bestCost[l] = -1;
                    foreach (int c in cells[b])
                    {
                        best[c] = dec[c];
                        input[c] = inp[c];
                    }

                    Buffer.BlockCopy(r, b * 16, bestRaw, b * 16, 16);
                }

                return won;
            }

            // 使われないマスを、ブロックの使われるマスの平均・一番近いマスの色で埋める
            var mean = (Color32[])pal.Clone();
            var near = (Color32[])pal.Clone();
            var maxW = new float[cells.Length];
            for (int b = 0; b < cells.Length; b++)
            {
                if (cells[b] == null) continue;
                var m = new Vector4();
                float sw = 0;
                foreach (int c in cells[b])
                {
                    m += new Vector4(pal[c].r, pal[c].g, pal[c].b, pal[c].a) * w[c];
                    sw += w[c];
                    maxW[b] = Math.Max(maxW[b], w[c]);
                }

                if (sw <= 0) continue;
                m /= sw;
                foreach (int c in cells[b])
                {
                    if (w[c] > 0) continue;
                    mean[c] = new Color32((byte)Mathf.RoundToInt(m.x), (byte)Mathf.RoundToInt(m.y), (byte)Mathf.RoundToInt(m.z), (byte)Mathf.RoundToInt(m.w));
                    int bd = int.MaxValue;
                    foreach (int o in cells[b])
                    {
                        if (w[o] <= 0) continue;
                        int dx = o % G - c % G, dy = o / G - c / G, d = dx * dx + dy * dy;
                        if (d >= bd) continue;
                        bd = d;
                        near[c] = pal[o];
                    }
                }
            }

            Try(mean);
            Try(near);
            var rng = new System.Random(1);
            byte By(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v), 0, 255);
            for (int round = 0; round < Rounds; round++)
            {
                int won = 0;
                for (int mode = 0; mode < 6; mode++)
                {
                    var inp = new Color32[pal.Length];
                    for (int b = 0; b < cells.Length; b++)
                    {
                        if (cells[b] == null) continue;
                        float ox = mode == 5 ? rng.Next(-3, 4) : 0, oy = mode == 5 ? rng.Next(-3, 4) : 0, oz = mode == 5 ? rng.Next(-3, 4) : 0;
                        foreach (int c in cells[b])
                        {
                            var t = pal[c];
                            var i = input[c];
                            var d = best[c];
                            // 使われ方の少ないマスは展開した色のまま (= 合わせるのをあきらめ、多いマスに幅を使う)
                            bool skip = w[c] <= 0 || (mode == 2 && w[c] < maxW[b] * 0.2f) || (mode == 3 && w[c] < maxW[b] * 0.45f);
                            if (skip) inp[c] = d;
                            else if (mode >= 2 && mode <= 3) inp[c] = t;
                            else
                            {
                                float a = mode == 0 ? 0.5f : mode == 1 ? 1f : mode == 4 ? 0.25f : 0f;
                                inp[c] = new Color32(By(i.r + a * (t.r - d.r) + ox), By(i.g + a * (t.g - d.g) + oy), By(i.b + a * (t.b - d.b) + oz), By(i.a + a * (t.a - d.a)));
                            }
                        }
                    }

                    won += Try(inp);
                }

                if (won == 0) break;
            }

            raw = bestRaw;
            return best;
        }
    }
}
