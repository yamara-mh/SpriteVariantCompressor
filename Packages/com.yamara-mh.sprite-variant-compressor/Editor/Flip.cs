using System;
using System.Threading.Tasks;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// FLIP (Andersson ほか 2020 "FLIP: A Difference Evaluator for Alternating Images"、LDR): 2 枚の絵を同じ場所で切り替えて見たときに気づく差 (0 = 同じ〜1)。
    /// 目の解像度で見えない細かさを落としてから色の差をとり、輪郭・点の違いがある所を強める。
    /// 画素の位置のわずかな違い・ごく弱いぼけのような「数字では大きいが見えない差」を PSNR・SSIM ほど重く見ない。
    /// </summary>
    internal static class Flip
    {
        /// <summary>視野 1 度あたりの画素数 (元画像の 1 画素を画面の 1 画素で、4K・幅 0.7 m の画面を 0.7 m から見たとき)。論文の既定。</summary>
        const double Ppd = 67.0;

        const double Qc = 0.7, Pc = 0.4, Pt = 0.95;

        // 線形 sRGB → XYZ (D65)
        static readonly double[] M =
        {
            10135552.0 / 24577794, 8788810.0 / 24577794, 4435075.0 / 24577794,
            2613072.0 / 12288897, 8788810.0 / 12288897, 887015.0 / 12288897,
            1425312.0 / 73733382, 8788810.0 / 73733382, 70074185.0 / 73733382,
        };

        static readonly double[] Mi = Invert(M);
        static readonly double[] White = { M[0] + M[1] + M[2], M[3] + M[4] + M[5], M[6] + M[7] + M[8] };
        static readonly double CMax = Math.Pow(HyAB(HuntLab(0, 1, 0), HuntLab(0, 0, 1)), Qc);

        /// <summary>画素ごとの FLIP (乗算済み RGBA の 2 枚を黒・白の背景に合成したものの平均)。</summary>
        public static float[] Map(float[] o, float[] d, int W, int H)
        {
            var res = new float[W * H];
            foreach (float bg in new[] { 0f, 1f })
            {
                var a = new Prepared(o, bg, W, H);
                var b = new Prepared(d, bg, W, H);
                Parallel.For(0, H, y =>
                {
                    for (int i = y * W; i < (y + 1) * W; i++)
                    {
                        double de = Math.Pow(Math.Abs(a.lab[0][i] - b.lab[0][i]) +
                                             Math.Sqrt(Sq(a.lab[1][i] - b.lab[1][i]) + Sq(a.lab[2][i] - b.lab[2][i])), Qc);
                        double pc = Pc * CMax;
                        double dc = de < pc ? Pt / pc * de : Math.Min(1, Pt + (de - pc) / (CMax - pc) * (1 - Pt));
                        double df = Math.Max(Math.Abs(a.edge[i] - b.edge[i]), Math.Abs(a.point[i] - b.point[i]));
                        df = Math.Sqrt(Math.Min(1, df / Math.Sqrt(2)));
                        res[i] += (float)(Math.Pow(dc, 1 - df) * 0.5);
                    }
                });
            }

            return res;
        }

        static double Sq(double v) => v * v;

        /// <summary>1 枚分の下ごしらえ: 目の解像度でぼかした色 (Hunt 補正した L*a*b*) と、輪郭・点の強さ。</summary>
        sealed class Prepared
        {
            public readonly float[][] lab = new float[3][];
            public readonly float[] edge, point;

            public Prepared(float[] px, float bg, int W, int H)
            {
                int n = W * H;
                float[] Y = new float[n], Cx = new float[n], Cz = new float[n];
                Parallel.For(0, H, y =>
                {
                    for (int i = y * W; i < (y + 1) * W; i++)
                    {
                        double t = bg * (1 - px[i * 4 + 3]);
                        double r = Lin(px[i * 4] + t), g = Lin(px[i * 4 + 1] + t), b = Lin(px[i * 4 + 2] + t);
                        double xx = (M[0] * r + M[1] * g + M[2] * b) / White[0], yy = (M[3] * r + M[4] * g + M[5] * b) / White[1], zz = (M[6] * r + M[7] * g + M[8] * b) / White[2];
                        Y[i] = (float)(116 * yy - 16);
                        Cx[i] = (float)(500 * (xx - yy));
                        Cz[i] = (float)(200 * (yy - zz));
                    }
                });

                // 輪郭 (1 次微分)・点 (2 次微分) の強さ
                double sd = 0.5 * 0.082 * Ppd;
                int rf = (int)Math.Ceiling(3 * sd);
                float[] g0 = new float[rf * 2 + 1], g1 = new float[rf * 2 + 1], g2 = new float[rf * 2 + 1];
                double s0 = 0, p1 = 0, p2 = 0, n2 = 0;
                for (int t = -rf; t <= rf; t++)
                {
                    double e = Math.Exp(-t * t / (2 * sd * sd)), v2 = (t * t / (sd * sd) - 1) * e;
                    s0 += e;
                    if (t < 0) p1 += -t * e;
                    if (v2 > 0) p2 += v2;
                    else n2 -= v2;
                }

                for (int t = -rf; t <= rf; t++)
                {
                    double e = Math.Exp(-t * t / (2 * sd * sd)), v2 = (t * t / (sd * sd) - 1) * e;
                    g0[t + rf] = (float)(e / s0);
                    g1[t + rf] = (float)(-t * e / p1);
                    g2[t + rf] = (float)(v2 > 0 ? v2 / p2 : v2 / n2);
                }

                var yn = new float[n];
                for (int i = 0; i < n; i++) yn[i] = (Y[i] + 16) / 116f;
                edge = Magnitude(yn, W, H, g0, g1);
                point = Magnitude(yn, W, H, g0, g2);

                // 目の解像度 (コントラスト感度) でぼかす。明るさ・赤緑・黄青で幅が違う
                var fy = Csf(Y, W, H, (1, 0.0047));
                var fx = Csf(Cx, W, H, (1, 0.0053));
                var fz = Csf(Cz, W, H, (34.1, 0.04), (13.5, 0.025));
                for (int c = 0; c < 3; c++) lab[c] = new float[n];
                Parallel.For(0, H, y =>
                {
                    for (int i = y * W; i < (y + 1) * W; i++)
                    {
                        double yy = (fy[i] + 16) / 116, xx = fx[i] / 500 + yy, zz = yy - fz[i] / 200;
                        xx *= White[0];
                        yy *= White[1];
                        zz *= White[2];
                        var v = HuntLab(Clamp01(Mi[0] * xx + Mi[1] * yy + Mi[2] * zz), Clamp01(Mi[3] * xx + Mi[4] * yy + Mi[5] * zz), Clamp01(Mi[6] * xx + Mi[7] * yy + Mi[8] * zz));
                        lab[0][i] = (float)v.l;
                        lab[1][i] = (float)v.a;
                        lab[2][i] = (float)v.b;
                    }
                });
            }
        }

        static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
        static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((Math.Min(1, c) + 0.055) / 1.055, 2.4);

        static double HyAB((double l, double a, double b) p, (double l, double a, double b) q) =>
            Math.Abs(p.l - q.l) + Math.Sqrt(Sq(p.a - q.a) + Sq(p.b - q.b));

        /// <summary>線形 sRGB → L*a*b*。暗いほど色味の差が見えにくい (Hunt 効果) ので、a・b に明るさを掛ける。</summary>
        static (double l, double a, double b) HuntLab(double r, double g, double b)
        {
            double F(double t) => t > 216.0 / 24389 ? Math.Pow(t, 1.0 / 3) : t * (841.0 / 108) + 4.0 / 29;
            double x = F((M[0] * r + M[1] * g + M[2] * b) / White[0]), y = F((M[3] * r + M[4] * g + M[5] * b) / White[1]), z = F((M[6] * r + M[7] * g + M[8] * b) / White[2]);
            double L = 116 * y - 16;
            return (L, 0.01 * L * 500 * (x - y), 0.01 * L * 200 * (y - z));
        }

        /// <summary>コントラスト感度のぼかし: ガウス (a √(π/b) exp(−π² x² / b)) の和。ガウスごとに横・縦に分けて掛ける。</summary>
        static float[] Csf(float[] v, int W, int H, params (double a, double b)[] gs)
        {
            int r = (int)Math.Ceiling(3 * Math.Sqrt(0.04 / (2 * Math.PI * Math.PI)) * Ppd);
            var res = new float[v.Length];
            double total = 0;
            var ks = new (float[] k, double w)[gs.Length];
            for (int gi = 0; gi < gs.Length; gi++)
            {
                var k = new float[r * 2 + 1];
                double s = 0;
                for (int t = -r; t <= r; t++) s += Math.Exp(-Math.PI * Math.PI * Sq(t / Ppd) / gs[gi].b);
                for (int t = -r; t <= r; t++) k[t + r] = (float)(Math.Exp(-Math.PI * Math.PI * Sq(t / Ppd) / gs[gi].b) / s);
                double w = gs[gi].a * Math.Sqrt(Math.PI / gs[gi].b) * s * s;
                ks[gi] = (k, w);
                total += w;
            }

            foreach (var (k, w) in ks)
            {
                var f = Conv(Conv(v, W, H, k, false), W, H, k, true);
                float wt = (float)(w / total);
                for (int i = 0; i < res.Length; i++) res[i] += f[i] * wt;
            }

            return res;
        }

        static float[] Magnitude(float[] v, int W, int H, float[] g0, float[] gd)
        {
            var x = Conv(Conv(v, W, H, gd, false), W, H, g0, true);
            var y = Conv(Conv(v, W, H, g0, false), W, H, gd, true);
            for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Sqrt(x[i] * x[i] + y[i] * y[i]);
            return x;
        }

        /// <summary>1 方向の畳み込み (端は伸ばす)。</summary>
        static float[] Conv(float[] v, int W, int H, float[] k, bool vertical)
        {
            int r = k.Length / 2;
            var res = new float[v.Length];
            Parallel.For(0, H, y =>
            {
                if (vertical)
                {
                    for (int t = -r; t <= r; t++)
                    {
                        int s = Math.Min(H - 1, Math.Max(0, y + t)) * W, d = y * W;
                        float w = k[t + r];
                        for (int x = 0; x < W; x++) res[d + x] += v[s + x] * w;
                    }

                    return;
                }

                for (int x = 0; x < W; x++)
                {
                    float s = 0;
                    for (int t = -r; t <= r; t++) s += v[y * W + Math.Min(W - 1, Math.Max(0, x + t))] * k[t + r];
                    res[y * W + x] = s;
                }
            });
            return res;
        }

        static double[] Invert(double[] m)
        {
            double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            return new[]
            {
                (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det,
                (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det,
                (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det,
            };
        }
    }
}
