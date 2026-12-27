using System;

namespace SpriteVariantCompressor.Editor
{
    public static partial class Quality
    {
        /// <summary>SSIM の値 (0〜1) → dB (−10 log10 (1 − 値)。上限 60)。</summary>
        public static float ToDb(double v) => (float)Math.Min(MaxCellPsnr, -10.0 * Math.Log10(Math.Max(1e-6, 1.0 - v)));

        /// <summary>FLIP の平均 (0〜1。見た目の差の大きさ) → dB (−20 log10 値。上限 60)。PSNR が RMS 誤差を dB にするのと同じ形。</summary>
        public static float FlipToDb(double v) => (float)Math.Min(MaxCellPsnr, -20.0 * Math.Log10(Math.Max(1e-6, v)));

        /// <summary>
        /// SSIM・FLIP (dB): 乗算済み RGBA の 2 枚 (W × H) を、黒と白の背景に合成した RGB で比べる。
        /// 元画像か比べる画像のどちらかが不透明な画素の差を足し、元画像の不透明な画素の数で割る。区画も同じ。
        /// </summary>
        static float OtherMetric(float[] o, float[] d, int W, int H, Grid grid, out float[] cells)
        {
            bool flip = UsedMetric == SVCMetric.Flip;
            var map = flip ? Flip.Map(o, d, W, H) : SsimMap(o, d, W, H);
            // 差 (0 = 同じ): FLIP はそのまま、SSIM は 1 − 値
            float Db(double v) => flip ? FlipToDb(v) : ToDb(1 - v);
            int nc = Grid.N * Grid.N;
            var sum = new double[nc];
            var cnt = new long[nc];
            double all = 0;
            long n = 0;
            for (int i = 0; i < W * H; i++)
            {
                bool own = o[i * 4 + 3] > 0;
                if (!own && d[i * 4 + 3] <= 0) continue;
                double e = flip ? map[i] : 1 - map[i];
                all += e;
                if (own) n++;
                int c = grid.Cell(i % W, i / W);
                if (c < 0) continue;
                sum[c] += e;
                if (own) cnt[c]++;
            }

            cells = new float[nc];
            long min = MinCount(grid);
            n = Divisor(n, all);
            for (int c = 0; c < nc; c++) cells[c] = cnt[c] < min ? float.NaN : Db(sum[c] / cnt[c]);
            if (n == 0) return float.PositiveInfinity;
            return Db(all / n);
        }

        /// <summary>画素ごとの SSIM (7 × 7 の窓、黒・白の背景 × RGB の 6 つの平均)。</summary>
        static float[] SsimMap(float[] o, float[] d, int W, int H)
        {
            const double C1 = 0.01 * 0.01, C2 = 0.03 * 0.03;
            const int R = 3;
            var res = new float[W * H];
            int W1 = W + 1;
            var sx = new double[W1 * (H + 1)];
            var sy = new double[W1 * (H + 1)];
            var sxx = new double[W1 * (H + 1)];
            var syy = new double[W1 * (H + 1)];
            var sxy = new double[W1 * (H + 1)];
            foreach (float bg in new[] { 0f, 1f })
                for (int ch = 0; ch < 3; ch++)
                {
                    for (int y = 0; y < H; y++)
                    {
                        double rx = 0, ry = 0, rxx = 0, ryy = 0, rxy = 0;
                        for (int x = 0; x < W; x++)
                        {
                            int i = y * W + x;
                            double a = o[i * 4 + ch] + bg * (1 - o[i * 4 + 3]);
                            double b = d[i * 4 + ch] + bg * (1 - d[i * 4 + 3]);
                            rx += a; ry += b; rxx += a * a; ryy += b * b; rxy += a * b;
                            int q = (y + 1) * W1 + x + 1, u = y * W1 + x + 1;
                            sx[q] = sx[u] + rx; sy[q] = sy[u] + ry; sxx[q] = sxx[u] + rxx; syy[q] = syy[u] + ryy; sxy[q] = sxy[u] + rxy;
                        }
                    }

                    System.Threading.Tasks.Parallel.For(0, H, y =>
                    {
                        int y0 = Math.Max(0, y - R), y1 = Math.Min(H, y + R + 1);
                        for (int x = 0; x < W; x++)
                        {
                            int x0 = Math.Max(0, x - R), x1 = Math.Min(W, x + R + 1);
                            double nn = (x1 - x0) * (y1 - y0);
                            double S(double[] s) => s[y1 * W1 + x1] - s[y0 * W1 + x1] - s[y1 * W1 + x0] + s[y0 * W1 + x0];
                            double mx = S(sx) / nn, my = S(sy) / nn;
                            double vx = Math.Max(0, S(sxx) / nn - mx * mx), vy = Math.Max(0, S(syy) / nn - my * my), cxy = S(sxy) / nn - mx * my;
                            double v = (2 * mx * my + C1) * (2 * cxy + C2) / ((mx * mx + my * my + C1) * (vx + vy + C2));
                            res[y * W + x] += (float)(v / 6);
                        }
                    });
                }

            return res;
        }
    }
}
