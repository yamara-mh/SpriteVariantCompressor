using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    public static partial class SpriteVariantBuilder
    {
        /// <summary>なめらかな所で、となりの圧縮のブロックとの間に許す段差 (元画像の変化を除いた、境目の両側の平均の差、ΔE)。</summary>
        internal static float SeamStepLimit = 1f;
        /// <summary>置き換える前にもあった段差から、増えてよい分 (ΔE)。</summary>
        const float SeamStepGrow = 0.5f;
        /// <summary>なめらかな所とみなす、境目の両側の元の色の差 (ΔE)。</summary>
        const float SeamSmooth = 4f;

        /// <summary>境目 1 つ (圧縮のブロック a と b が、絵の上で接する所) の、両側の誤差の和 (L*, a*, b*)。0 = 置き換える前、1 = 後。</summary>
        sealed class BlockSeam
        {
            public int a, b, n;
            public readonly float[] a0 = new float[3], a1 = new float[3], b0 = new float[3], b1 = new float[3];
        }

        /// <summary>
        /// 単色化・RDO で置き換えたブロックのうち、なめらかな所に段差を作ったものを、置き換える前にもどす。
        /// どちらもブロックの中の誤差だけで決めるので、ゆるやかなグラデーションでは、となりどうしが逆の向きにずれて、
        /// 境目だけに見える段差ができる。段差は、絵の上で接する所 (アトラスの上のとなりではない) で、元画像の変化を除いて測る。
        /// raw・dec を書き換える。X = 元の色 (乗算済み。画素 × 色違い)。戻り値 = もどしたブロックの数。
        /// </summary>
        static int RestoreSeams(byte[] raw, Color32[] dec, byte[] raw0, Color32[] dec0, float[] X, int w, int h, int bs, Color32[] palette, int G, int K, bool snap, DiceLayout dice)
        {
            int bx = (w + bs - 1) / bs, nb = bx * ((h + bs - 1) / bs);
            if (SeamStepLimit <= 0 || raw.Length != nb * 16 || raw0.Length != raw.Length) return 0;
            var changed = new bool[nb];
            bool any = false;
            for (int b = 0; b < nb; b++)
                any |= changed[b] = BitConverter.ToInt64(raw, b * 16) != BitConverter.ToInt64(raw0, b * 16) || BitConverter.ToInt64(raw, b * 16 + 8) != BitConverter.ToInt64(raw0, b * 16 + 8);
            if (!any) return 0;

            float[] LabOf(Color32[] d)
            {
                var f = BurstOps.Rent(w * h * K * 4);
                Parallel.For(0, h, y =>
                {
                    for (int p = y * w; p < (y + 1) * w; p++)
                        for (int k = 0; k < K; k++)
                        {
                            int o = (p * K + k) * 4;
                            Quality.Recon(d[p], palette, G, k, out f[o], out f[o + 1], out f[o + 2], out f[o + 3], snap);
                        }
                });
                var lab = BurstOps.LabPremul(f, DiceLayout.LinLut, true);
                BurstOps.Return(f);
                return lab;
            }

            float[] lx = BurstOps.LabPremul(X, DiceLayout.LinLut, true), l0 = LabOf(dec0), l1 = LabOf(dec);
            // 絵の大きさと、絵の画素 → インデックスの画素
            int ww = dice?.workWidth ?? w, wh = dice?.workHeight ?? h;
            var perVariant = new List<BlockSeam>[K];
            Parallel.For(0, K, k =>
            {
                int At(int x, int y) => x < 0 || y < 0 || x >= ww || y >= wh ? -1 : dice == null ? y * w + x : dice.WorkToAtlas(x, y, k);
                int BlockOf(int t) => t / w / bs * bx + t % w / bs;
                var seams = new Dictionary<long, BlockSeam>();
                void Pair(int x, int y, int dx, int dy)
                {
                    int p = At(x, y), q = At(x + dx, y + dy);
                    if (p < 0 || q < 0) return;
                    int a = BlockOf(p), b = BlockOf(q);
                    if (a == b || !changed[a] && !changed[b]) return;
                    int op = (p * K + k) * 4, oq = (q * K + k) * 4;
                    if (lx[op + 3] < 90 || lx[oq + 3] < 90) return;
                    float d = 0;
                    for (int c = 0; c < 3; c++) d += (lx[op + c] - lx[oq + c]) * (lx[op + c] - lx[oq + c]);
                    if (d > SeamSmooth * SeamSmooth) return;
                    long key = (long)a * nb * 2 + b * 2L + dx;
                    if (!seams.TryGetValue(key, out var s)) seams[key] = s = new BlockSeam { a = a, b = b };
                    s.n++;
                    // 境目から 2 画素の平均 (1 画素ごとのノイズを段差に数えない)
                    int p2 = At(x - dx, y - dy), q2 = At(x + 2 * dx, y + 2 * dy);
                    int op2 = p2 >= 0 && BlockOf(p2) == a ? (p2 * K + k) * 4 : op, oq2 = q2 >= 0 && BlockOf(q2) == b ? (q2 * K + k) * 4 : oq;
                    for (int c = 0; c < 3; c++)
                    {
                        s.a0[c] += (l0[op + c] - lx[op + c] + l0[op2 + c] - lx[op2 + c]) * 0.5f;
                        s.a1[c] += (l1[op + c] - lx[op + c] + l1[op2 + c] - lx[op2 + c]) * 0.5f;
                        s.b0[c] += (l0[oq + c] - lx[oq + c] + l0[oq2 + c] - lx[oq2 + c]) * 0.5f;
                        s.b1[c] += (l1[oq + c] - lx[oq + c] + l1[oq2 + c] - lx[oq2 + c]) * 0.5f;
                    }
                }

                for (int y = 0; y < wh; y++)
                    for (int x = 0; x < ww; x++)
                    {
                        Pair(x, y, 1, 0);
                        Pair(x, y, 0, 1);
                    }

                perVariant[k] = new List<BlockSeam>(seams.Values);
            });
            BurstOps.Return(lx);
            BurstOps.Return(l0);
            BurstOps.Return(l1);

            static float Dist(float[] p, float[] q, int n)
            {
                float d = 0;
                for (int c = 0; c < 3; c++) d += (p[c] - q[c]) * (p[c] - q[c]);
                return (float)Math.Sqrt(d) / n;
            }

            // もどすと、その先のとなりとの間に段差ができることがあるので、無くなるまでくり返す (もどすだけなので必ず終わる)
            int restored = 0;
            var back = new HashSet<int>();
            do
            {
                back.Clear();
                foreach (var list in perVariant)
                    foreach (var s in list)
                    {
                        if (s.n < 3 || !changed[s.a] && !changed[s.b]) continue;
                        float step = Dist(changed[s.a] ? s.a1 : s.a0, changed[s.b] ? s.b1 : s.b0, s.n);
                        if (step <= SeamStepLimit || step <= Dist(s.a0, s.b0, s.n) + SeamStepGrow) continue;
                        // 両方とも置き換えたものなら、境目の色を大きく変えた方
                        back.Add(changed[s.a] && (!changed[s.b] || Dist(s.a0, s.a1, s.n) >= Dist(s.b0, s.b1, s.n)) ? s.a : s.b);
                    }

                foreach (int b in back)
                {
                    changed[b] = false;
                    restored++;
                    Buffer.BlockCopy(raw0, b * 16, raw, b * 16, 16);
                    int x0 = b % bx * bs, y0 = b / bx * bs, bw = Math.Min(bs, w - x0);
                    for (int y = y0; y < Math.Min(h, y0 + bs); y++) Array.Copy(dec0, y * w + x0, dec, y * w + x0, bw);
                }
            } while (back.Count > 0);

            return restored;
        }
    }
}
