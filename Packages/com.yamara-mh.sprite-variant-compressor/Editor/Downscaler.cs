using System;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像の縮小 (「縮小率」)。全部の色違いを同じやり方で縮小する (インデックスの対応を崩さない)。
    /// 乗算済みの色で計算し、透明な所の色が混ざらないようにする。どのやり方も「縮小して描くときに引き伸ばしても、元に近く見える」ものにそろえる。
    /// </summary>
    internal static class Downscaler
    {
        /// <summary>
        /// 描くときの補間が FSR 1 (EASU) か (ビルドの間だけ。SpriteVariantBuilder が入れる)。オンなら「復元に合わせて強調」は
        /// EASU に近い Lanczos 2 で引き伸ばしたときに元に一番近くなるように縮小し、引き伸ばし (目安・縮小で失われた分) は EASU でする。
        /// </summary>
        internal static bool easu;

        public static Color32[][] Apply(Color32[][] src, int W, int H, float scale, SVCDownscale method, out int nw, out int nh) =>
            Apply(src.Select(Premul).ToArray(), null, W, H, scale, method, out nw, out nh);

        /// <summary>
        /// src = 色違いごとの乗算済み RGBA。smooth = 線に沿ってならした割合 (EdgeSmooth。null = していない): ならした所は「合わせて強調」をせず
        /// エリア平均にする (強調した縁を EASU がさらに強め、線のまわりに白い縁・濃い点が出るため)。
        /// </summary>
        internal static Color32[][] Apply(float[][] src, float[][] smooth, int W, int H, float scale, SVCDownscale method, out int nw, out int nh)
        {
            nw = Size(W, scale);
            nh = Size(H, scale);
            int w2 = nw, h2 = nh;
            bool lanczos = easu, fit = shape && ShapeFit.Available;
            var res = src.Select((pm, k) =>
            {
                float[] small = method switch
                {
                    SVCDownscale.Nearest => Nearest(pm, W, H, w2, h2),
                    SVCDownscale.Lanczos => Separable(pm, W, H, w2, h2, LanczosWeights),
                    SVCDownscale.Fit => FitBilinear(pm, W, H, w2, h2, lanczos),
                    _ => Separable(pm, W, H, w2, h2, AreaWeights),
                };
                if (smooth != null && method == SVCDownscale.Fit) MixArea(small, pm, smooth[k], W, H, w2, h2);
                if (method == SVCDownscale.Fit && !fit && KeepTexture > 0) RestoreTexture(small, pm, W, H, w2, h2);
                return small;
            }).ToArray();
            if (method == SVCDownscale.Fit && fit) ShapeFit.Apply(res, src, W, H, w2, h2, lanczos);
            return res.Select(Unpremul).ToArray();
        }

        /// <summary>縮小したあと、線・模様のつながりが元の絵に近くなるように仕上げるか (ビルドの間だけ。色違いなしのセットだけ。色違いがあるセットは、パレットの色数が足りず効果が出ない)。</summary>
        internal static bool shape;

        /// <summary>細かい模様の明暗差を取り戻す強さ (0〜1。0 = しない)。</summary>
        internal static float KeepTexture = 0.5f;

        /// <summary>
        /// 細かい模様 (織り目・編み目) の明暗差を取り戻す: 縮小して描き戻すと、画素より少し粗いだけの模様は薄くにじむ。まわりの色のばらつき (標準偏差) が
        /// 元の絵と同じになるように、平均からの差を強める (Perceptually Based Downscaling, Oeztireli・Gross 2015 の、平均と分散を保つ考え方)。
        /// 強めるのは面に広がる模様だけ (線・輪郭は白い縁が出るので変えない)。色は元の絵の近くの色の範囲 ± 0.02 に収める。
        /// </summary>
        static void RestoreTexture(float[] small, float[] f, int W, int H, int nw, int nh)
        {
            int n = W * H;
            const float S = 1.5f;
            // 模様らしさ: 細かい変化 (元 − ぼかし) があり、1 本の線の上に集まっていない
            var e = new float[n];
            var ch = new float[n];
            for (int c = 0; c < 3; c++)
            {
                for (int q = 0; q < n; q++) ch[q] = f[q * 4 + c];
                var b = ch;
                EdgeSmooth.Smooth(ref b, W, H, 1.2f);
                for (int q = 0; q < n; q++) e[q] += (ch[q] - b[q]) * (ch[q] - b[q]);
            }

            var narrow = EdgeSmooth.Narrowness(e, W, H, 1f, 3f);
            EdgeSmooth.Smooth(ref e, W, H, 2f);
            var want = EdgeSmooth.Spread(f, W, H, S);
            var (lo, hi) = LocalRange(f, W, H, nw, nh);
            var wx = AreaWeights(W, nw);
            var wy = AreaWeights(H, nh);
            float s2 = S * Mathf.Sqrt(nw / (float)W * nh / H);
            for (int it = 0; it < 2; it++)
            {
                var have = EdgeSmooth.Spread(Up(small, nw, nh, W, H), W, H, S);
                var g = new float[n * 4];
                for (int q = 0; q < n; q++)
                {
                    float t = f[q * 4 + 3] < 0.999f ? 0 : Mathf.Clamp01((2.4f - narrow[q]) / 0.6f) * Mathf.Clamp01((Mathf.Sqrt(e[q] / 3) - 0.012f) / 0.008f);
                    if (t > 0) g[q * 4] = Mathf.Clamp(Mathf.Sqrt(want[q]) / (Mathf.Sqrt(have[q]) + 1e-3f) - 1, 0, 1) * t * KeepTexture;
                }

                var gain = Apply(g, W, nw, nh, wx, wy);
                for (int c = 0; c < 3; c++)
                {
                    var v = new float[nw * nh];
                    for (int q = 0; q < v.Length; q++) v[q] = small[q * 4 + c];
                    EdgeSmooth.Smooth(ref v, nw, nh, s2);
                    for (int q = 0; q < v.Length; q++)
                    {
                        float k = gain[q * 4], o = small[q * 4 + c];
                        if (k <= 0.01f) continue;
                        small[q * 4 + c] = Mathf.Clamp(Mathf.Clamp(o + (o - v[q]) * k, Math.Min(o, lo[q * 4 + c] - 0.02f), Math.Max(o, hi[q * 4 + c] + 0.02f)), 0, small[q * 4 + 3]);
                    }
                }
            }
        }

        /// <summary>small の色を、weight の割合だけエリア平均に寄せる (weight は元の大きさ。覆う範囲とそのとなり 1 画素の最大を使う)。</summary>
        static void MixArea(float[] small, float[] f, float[] weight, int W, int H, int nw, int nh)
        {
            var area = Separable(f, W, H, nw, nh, AreaWeights);
            System.Threading.Tasks.Parallel.For(0, nh, y =>
            {
                int ya = Math.Max(0, (int)((long)y * H / nh) - 1), yb = Math.Min(H - 1, (int)((long)(y + 1) * H / nh) + 1);
                for (int x = 0; x < nw; x++)
                {
                    int xa = Math.Max(0, (int)((long)x * W / nw) - 1), xb = Math.Min(W - 1, (int)((long)(x + 1) * W / nw) + 1);
                    float m = 0;
                    for (int py = ya; py <= yb; py++)
                        for (int px = xa; px <= xb; px++)
                            m = Math.Max(m, weight[py * W + px]);
                    if (m <= 0) continue;
                    int q = (y * nw + x) * 4;
                    for (int c = 0; c < 3; c++) small[q + c] = Mathf.Min(small[q + c] + (area[q + c] - small[q + c]) * m, small[q + 3]);
                }
            });
        }

        /// <summary>縮小した画像を元の大きさへ引き伸ばす (描くときと同じバイリニア。乗算済みの色で)。</summary>
        internal static Color32[] Stretch(Color32[] img, int nw, int nh, int W, int H) => Unpremul(Up(Premul(img), nw, nh, W, H));

        /// <summary>描くときと同じ補間で引き伸ばす (乗算済みの色。バイリニアか FSR 1 (EASU))。</summary>
        internal static float[] Up(float[] d, int nw, int nh, int W, int H) => easu ? EasuBurst.Stretch(d, nw, nh, W, H) : Bilinear(d, nw, nh, W, H);

        /// <summary>縮小したあとの画素数。</summary>
        public static int Size(int n, float scale) => Math.Max(1, (int)Math.Round(n * scale));

        /// <summary>
        /// 実際の倍率 (縮小したあとの画素数 / 元の画素数)。画素数は整数に丸めるので、設定の縮小率とはわずかに違い、縦と横でも違う
        /// (512 × 429 の 0.95 倍は 486 × 408 = 0.9492 倍 × 0.9510 倍)。設定の値で位置を計算すると、端で 0.4 画素ほどずれる。
        /// </summary>
        public static float Ratio(int n, float scale) => scale >= 0.999f || scale <= 0f ? 1f : Size(n, scale) / (float)Math.Max(1, n);

        internal static float[] Premul(Color32[] img)
        {
            var f = new float[img.Length * 4];
            for (int i = 0; i < img.Length; i++)
            {
                float a = img[i].a / 255f;
                f[i * 4] = img[i].r / 255f * a;
                f[i * 4 + 1] = img[i].g / 255f * a;
                f[i * 4 + 2] = img[i].b / 255f * a;
                f[i * 4 + 3] = a;
            }

            return f;
        }

        static Color32[] Unpremul(float[] f)
        {
            var c = new Color32[f.Length / 4];
            for (int i = 0; i < c.Length; i++)
            {
                float a = Mathf.Clamp01(f[i * 4 + 3]);
                if (a < 0.5f / 255f) continue;
                c[i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(f[i * 4] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(f[i * 4 + 1] / a * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(f[i * 4 + 2] / a * 255f), 0, 255), (byte)Mathf.RoundToInt(a * 255f));
            }

            return c;
        }

        /// <summary>出力の画素 j が使う、入力の画素と重み (n 画素 → m 画素)。</summary>
        delegate (int[] idx, float[] wt)[] Weights(int n, int m);

        /// <summary>エリア平均法: 出力の画素が覆う範囲の入力を、重なる割合で平均する。</summary>
        static (int[] idx, float[] wt)[] AreaWeights(int n, int m)
        {
            var res = new (int[], float[])[m];
            double r = (double)n / m;
            for (int j = 0; j < m; j++)
            {
                double a = j * r, b = (j + 1) * r;
                int i0 = (int)Math.Floor(a), i1 = Math.Min(n - 1, (int)Math.Ceiling(b) - 1);
                var idx = Enumerable.Range(i0, i1 - i0 + 1).ToArray();
                var wt = idx.Select(i => (float)((Math.Min(b, i + 1) - Math.Max(a, i)) / r)).ToArray();
                res[j] = (idx, wt);
            }

            return res;
        }

        /// <summary>Lanczos (a = 3): くっきり。縮小率に合わせて広げる。</summary>
        static (int[] idx, float[] wt)[] LanczosWeights(int n, int m)
        {
            var res = new (int[], float[])[m];
            double r = (double)n / m;
            double support = 3 * Math.Max(1, r);
            for (int j = 0; j < m; j++)
            {
                double c = (j + 0.5) * r - 0.5;
                int i0 = (int)Math.Floor(c - support) + 1, i1 = (int)Math.Ceiling(c + support) - 1;
                var idx = new System.Collections.Generic.List<int>();
                var wt = new System.Collections.Generic.List<float>();
                double sum = 0;
                for (int i = i0; i <= i1; i++)
                {
                    double x = (i - c) / Math.Max(1, r);
                    double v = Sinc(x) * Sinc(x / 3);
                    if (Math.Abs(x) >= 3 || v == 0) continue;
                    idx.Add(Math.Min(Math.Max(i, 0), n - 1));
                    wt.Add((float)v);
                    sum += v;
                }

                for (int k = 0; k < wt.Count; k++) wt[k] = (float)(wt[k] / sum);
                res[j] = (idx.ToArray(), wt.ToArray());
            }

            return res;
        }

        static double Sinc(double x) => Math.Abs(x) < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

        static float[] Separable(float[] f, int W, int H, int nw, int nh, Weights weights)
        {
            var res = Apply(f, W, nw, nh, weights(W, nw), weights(H, nh));
            for (int i = 0; i < res.Length; i++) res[i] = Mathf.Clamp01(res[i]);
            return res;
        }

        /// <summary>横・縦の重みを順に掛ける (幅 W の入力 → nw × nh。値は切り詰めない)。</summary>
        static float[] Apply(float[] f, int W, int nw, int nh, (int[] idx, float[] wt)[] wx, (int[] idx, float[] wt)[] wy)
        {
            int H = f.Length / 4 / W;
            var tmp = new float[nw * H * 4];
            System.Threading.Tasks.Parallel.For(0, H, y =>
            {
                for (int x = 0; x < nw; x++)
                    for (int k = 0; k < wx[x].idx.Length; k++)
                    {
                        int s = (y * W + wx[x].idx[k]) * 4, d = (y * nw + x) * 4;
                        float v = wx[x].wt[k];
                        for (int c = 0; c < 4; c++) tmp[d + c] += f[s + c] * v;
                    }
            });
            var res = new float[nw * nh * 4];
            System.Threading.Tasks.Parallel.For(0, nh, y =>
            {
                for (int k = 0; k < wy[y].idx.Length; k++)
                {
                    int sy = wy[y].idx[k];
                    float v = wy[y].wt[k];
                    for (int x = 0; x < nw; x++)
                    {
                        int s = (sy * nw + x) * 4, d = (y * nw + x) * 4;
                        for (int c = 0; c < 4; c++) res[d + c] += tmp[s + c] * v;
                    }
                }
            });
            return res;
        }

        /// <summary>最近傍 (ドット絵・ポイント向け): 出力の画素の真ん中にある入力の画素をそのまま使う (色が混ざらない)。</summary>
        static float[] Nearest(float[] f, int W, int H, int nw, int nh)
        {
            var res = new float[nw * nh * 4];
            for (int y = 0; y < nh; y++)
            {
                int sy = Math.Min(H - 1, (int)((y + 0.5) * H / nh));
                for (int x = 0; x < nw; x++)
                {
                    int sx = Math.Min(W - 1, (int)((x + 0.5) * W / nw));
                    Array.Copy(f, (sy * W + sx) * 4, res, (y * nw + x) * 4, 4);
                }
            }

            return res;
        }

        /// <summary>
        /// エリア平均法からの離れにくさ。小さいほど縮小だけの復元は良いが、強調が強いほど圧縮・パレット・左右の共有の誤差が増えるので、
        /// 作り終わりの画質がよい 0.3 にしている。
        /// </summary>
        const float FitKeep = 0.3f;
        const int FitIterations = 12;
        /// <summary>元の絵の近く (3 × 3) の色の範囲から、はみ出してよい量 (0〜1)。</summary>
        const float FitOver = 0.05f;

        /// <summary>
        /// 復元に合わせて強調: バイリニアで元の大きさに引き伸ばしたときに元に一番近くなるテクセルを、最小二乗で求める
        /// (Interpolation-Dependent Image Downsampling, Zhang ほか 2011 の考え方)。引き伸ばすとぼける輪郭・細い線を、その分だけ先に強調した絵になる。
        /// |U d − 元|² + FitKeep |d − エリア平均|² を、色 ≤ 不透明度 ≤ 1、色は元の絵の近くの色の範囲 ± FitOver の中で小さくする (加速つき射影勾配法)。U は縦・横に分かれるので、
        /// UᵀU は縦・横それぞれ 3 画素分の重みで済む。不透明な所・透明な所の不透明度は変えない (外側に出さない・内側を透かさない)。
        /// </summary>
        static float[] FitBilinear(float[] f, int W, int H, int nw, int nh, bool lanczos = false)
        {
            var d0 = Separable(f, W, H, nw, nh, AreaWeights);
            var tx = Transposed(W, nw, lanczos);
            var ty = Transposed(H, nh, lanczos);
            var gx = Gram(tx, W);
            var gy = Gram(ty, H);
            var b = Apply(f, W, nw, nh, tx, ty);
            float lam = FitKeep * (W / (float)nw) * (H / (float)nh);
            float step = 1f / (gx.Max(g => g.wt.Sum(Math.Abs)) * gy.Max(g => g.wt.Sum(Math.Abs)) + lam);
            var (lo, hi) = LocalRange(f, W, H, nw, nh);
            var d = (float[])d0.Clone();
            var y = (float[])d0.Clone();
            float t = 1;
            for (int it = 0; it < FitIterations; it++)
            {
                var g = Apply(y, nw, nw, nh, gx, gy);
                float t2 = (1 + Mathf.Sqrt(1 + 4 * t * t)) * 0.5f, m = (t - 1) / t2;
                System.Threading.Tasks.Parallel.For(0, nh, row =>
                {
                    for (int i = row * nw * 4; i < (row + 1) * nw * 4; i += 4)
                    {
                        float a0 = d0[i + 3];
                        float a = a0 < 0.5f / 255f ? 0 : a0 >= 0.999f ? 1 : Mathf.Clamp01(y[i + 3] - step * (g[i + 3] - b[i + 3] + lam * (y[i + 3] - a0)));
                        for (int c = 0; c < 4; c++)
                        {
                            float v = c == 3 ? a : Mathf.Clamp(Mathf.Clamp(y[i + c] - step * (g[i + c] - b[i + c] + lam * (y[i + c] - d0[i + c])), lo[i + c] - FitOver, hi[i + c] + FitOver), 0, a);
                            y[i + c] = v + m * (v - d[i + c]);
                            d[i + c] = v;
                        }
                    }
                });
                t = t2;
            }

            // 強く縮小したとき (0.6 倍以下) だけ: 弱い縮小では線形の近似で足りていて、強調が増えて容量が増える分の方が大きかった
            return lanczos && BackProjectIterations > 0 && Math.Max(nw / (float)W, nh / (float)H) <= BackProjectMaxScale
                ? BackProject(f, W, H, nw, nh, d, d0, lo, hi) : d;
        }

        /// <summary>FSR 1 (EASU) 向けの縮小の仕上げで、誤差を縮小して足し戻す回数の上限 (誤差が減らなくなったら止める)。</summary>
        internal static int BackProjectIterations = 4;
        const float BackProjectMaxScale = 0.6f;

        /// <summary>
        /// FSR 1 (EASU) で描くときの縮小の仕上げ: 反復逆投影 (Iterative Back-Projection, Irani・Peleg 1991)。
        /// 上の最小二乗は EASU を Lanczos 2 の線形な引き伸ばしで近似しているので、実際の EASU (境目の向きで重みが変わる。非線形) で
        /// 引き伸ばした誤差 (元 − EASU(d)) をエリア平均で縮小して d に足し戻すことをくり返し、EASU で描いた結果を元に近づける。
        /// 色の範囲・不透明度の決まりは最小二乗と同じ。引き伸ばした誤差が減らなくなったら止め、一番良かったものを返す。
        /// </summary>
        static float[] BackProject(float[] f, int W, int H, int nw, int nh, float[] d, float[] d0, float[] lo, float[] hi)
        {
            double Err(float[] up)
            {
                double e = 0;
                for (int i = 0; i < up.Length; i++)
                {
                    double v = up[i] - f[i];
                    e += v * v;
                }

                return e;
            }

            var wx = AreaWeights(W, nw);
            var wy = AreaWeights(H, nh);
            var best = d;
            var up = EasuBurst.Stretch(d, nw, nh, W, H);
            double bestE = Err(up);
            var cur = d;
            for (int it = 0; it < BackProjectIterations; it++)
            {
                var res = new float[f.Length];
                for (int i = 0; i < res.Length; i++) res[i] = f[i] - up[i];
                var dr = Apply(res, W, nw, nh, wx, wy);
                var next = new float[cur.Length];
                var c0 = cur;
                System.Threading.Tasks.Parallel.For(0, nh, row =>
                {
                    for (int i = row * nw * 4; i < (row + 1) * nw * 4; i += 4)
                    {
                        float a0 = d0[i + 3];
                        float a = a0 < 0.5f / 255f ? 0 : a0 >= 0.999f ? 1 : Mathf.Clamp01(c0[i + 3] + dr[i + 3]);
                        next[i + 3] = a;
                        for (int c = 0; c < 3; c++)
                            next[i + c] = Mathf.Clamp(Mathf.Clamp(c0[i + c] + dr[i + c], lo[i + c] - FitOver, hi[i + c] + FitOver), 0, a);
                    }
                });
                up = EasuBurst.Stretch(next, nw, nh, W, H);
                double e = Err(up);
                if (e >= bestE) break;
                best = next;
                bestE = e;
                cur = next;
            }

            return best;
        }

        /// <summary>テクセルごとの、元の絵の近く (真ん中の画素のまわり 3 × 3) の値の範囲。</summary>
        static (float[] lo, float[] hi) LocalRange(float[] f, int W, int H, int nw, int nh)
        {
            var lo = new float[nw * nh * 4];
            var hi = new float[nw * nh * 4];
            System.Threading.Tasks.Parallel.For(0, nh, y =>
            {
                int cy = Math.Min(H - 1, (int)((y + 0.5) * H / nh));
                for (int x = 0; x < nw; x++)
                {
                    int cx = Math.Min(W - 1, (int)((x + 0.5) * W / nw)), o = (y * nw + x) * 4;
                    for (int c = 0; c < 4; c++) (lo[o + c], hi[o + c]) = (1, 0);
                    for (int py = Math.Max(0, cy - 1); py <= Math.Min(H - 1, cy + 1); py++)
                        for (int px = Math.Max(0, cx - 1); px <= Math.Min(W - 1, cx + 1); px++)
                            for (int c = 0; c < 4; c++)
                            {
                                float v = f[(py * W + px) * 4 + c];
                                if (v < lo[o + c]) lo[o + c] = v;
                                if (v > hi[o + c]) hi[o + c] = v;
                            }
                }
            });
            return (lo, hi);
        }

        /// <summary>バイリニアの引き伸ばし (m テクセル → n 画素) の転置: テクセルごとの、それを使う画素と重み。</summary>
        static (int[] idx, float[] wt)[] Transposed(int n, int m, bool lanczos = false)
        {
            var map = Enumerable.Range(0, m).Select(_ => new System.Collections.Generic.SortedDictionary<int, float>()).ToArray();
            for (int x = 0; x < n; x++)
            {
                double s = (x + 0.5) * m / n - 0.5;
                int i = (int)Math.Floor(s);
                float f = (float)(s - i);
                void Add(int j, float w)
                {
                    var q = map[Math.Min(Math.Max(j, 0), m - 1)];
                    q.TryGetValue(x, out float o);
                    q[x] = o + w;
                }

                if (!lanczos)
                {
                    Add(i, 1 - f);
                    Add(i + 1, f);
                    continue;
                }

                // Lanczos 2 (となり 2 テクセルずつ。重みの和を 1 に)
                float sum = 0;
                var w = new float[4];
                for (int t = 0; t < 4; t++)
                {
                    double d = f - (t - 1);
                    w[t] = Math.Abs(d) < 1e-6 ? 1f : (float)(2 * Math.Sin(Math.PI * d) * Math.Sin(Math.PI * d / 2) / (Math.PI * Math.PI * d * d));
                    sum += w[t];
                }

                for (int t = 0; t < 4; t++) Add(i - 1 + t, w[t] / sum);
            }

            return map.Select(q => (q.Keys.ToArray(), q.Values.ToArray())).ToArray();
        }

        /// <summary>UᵀU (テクセルどうしの重なり。となりのテクセルまで)。</summary>
        static (int[] idx, float[] wt)[] Gram((int[] idx, float[] wt)[] t, int n)
        {
            int m = t.Length;
            var res = new (int[], float[])[m];
            var row = new float[n];
            for (int i = 0; i < m; i++)
            {
                for (int k = 0; k < t[i].idx.Length; k++) row[t[i].idx[k]] = t[i].wt[k];
                var idx = new System.Collections.Generic.List<int>();
                var wt = new System.Collections.Generic.List<float>();
                for (int j = Math.Max(0, i - 4); j <= Math.Min(m - 1, i + 4); j++)
                {
                    float s = 0;
                    for (int k = 0; k < t[j].idx.Length; k++) s += row[t[j].idx[k]] * t[j].wt[k];
                    if (s == 0) continue;
                    idx.Add(j);
                    wt.Add(s);
                }

                foreach (int x in t[i].idx) row[x] = 0;
                res[i] = (idx.ToArray(), wt.ToArray());
            }

            return res;
        }

        /// <summary>バイリニアで引き伸ばす (描くときと同じ: 画素の中心を合わせる。端は伸ばす)。</summary>
        internal static float[] Bilinear(float[] d, int nw, int nh, int W, int H)
        {
            var res = new float[W * H * 4];
            System.Threading.Tasks.Parallel.For(0, H, y =>
            {
                double sy = (y + 0.5) * nh / H - 0.5;
                int y0 = (int)Math.Floor(sy);
                float fy = (float)(sy - y0);
                int ya = Math.Min(Math.Max(y0, 0), nh - 1), yb = Math.Min(Math.Max(y0 + 1, 0), nh - 1);
                for (int x = 0; x < W; x++)
                {
                    double sx = (x + 0.5) * nw / W - 0.5;
                    int x0 = (int)Math.Floor(sx);
                    float fx = (float)(sx - x0);
                    int xa = Math.Min(Math.Max(x0, 0), nw - 1), xb = Math.Min(Math.Max(x0 + 1, 0), nw - 1);
                    for (int c = 0; c < 4; c++)
                        res[(y * W + x) * 4 + c] = (d[(ya * nw + xa) * 4 + c] * (1 - fx) + d[(ya * nw + xb) * 4 + c] * fx) * (1 - fy) +
                                                   (d[(yb * nw + xa) * 4 + c] * (1 - fx) + d[(yb * nw + xb) * 4 + c] * fx) * fy;
                }
            });
            return res;
        }
    }

    /// <summary>
    /// 縮小したときの元の解像度の画像: 拡大記録のブロックは、縮小した画像を引き伸ばす代わりにここからテクセルを作り、細かさを取り戻す。
    /// 作業用の画像の座標 (x, y) は、色違い k の縮小した元画像では (x + offX[k], y + offY[k])、元の解像度ではその sx・sy 倍。
    /// </summary>
    internal sealed class DetailSource
    {
        public float[][] hi; // 色違いごと、乗算済み RGBA
        /// <summary>拡大記録のテクセルを作る絵 (色違いごと、乗算済み RGBA。ならす前の元画像か、hi と同じもの)。</summary>
        public float[][] raw;
        /// <summary>元の解像度の 1 画素あたりのテクセルがこれ以下なら、FSR 1 (EASU) で描かれるとみなしてテクセルを合わせる (0 = いつもバイリニア)。</summary>
        public float easuScale;
        public int hw, hh;
        public double sx, sy; // 元の解像度の画素 / 縮小した画素
        public int[] offX, offY;
        /// <summary>raw を waifu2x で 2 倍に拡大した絵 (色違いごと。null = 使わない) と、それに合わせる度合い (0〜1)。</summary>
        public Upscaler[] up;
        public float hint;

        /// <summary>拡大記録した区間を作るのに要る所を拡大しておく。戻り値 = 計算した区画の数。</summary>
        public int PrepareHint(SpriteVariantBuilder.DiceLayout dice)
        {
            int n = 0;
            for (int k = 0; up != null && k < up.Length; k++)
            {
                var areas = new System.Collections.Generic.List<RectInt>();
                for (int r = 0; r < dice.Count; r++)
                {
                    int o = r * SpriteVariantBuilder.DiceLayout.Stride, t = dice.rects[o + 6], rw = dice.rects[o + 2], rh = dice.rects[o + 3];
                    int nx = SpriteVariantBuilder.DiceLayout.TexW(t, rw), ny = SpriteVariantBuilder.DiceLayout.TexH(t, rh);
                    if ((t & SpriteVariantBuilder.DiceLayout.ReuseFlag) != 0 || nx < rw || ny < rh || nx == rw && ny == rh || !SpriteVariantBuilder.DiceLayout.InMask(dice.MaskOf(r), k)) continue;
                    int x0 = (int)Math.Floor((dice.rects[o] + offX[k] - 1) * sx) - 2, x1 = (int)Math.Ceiling((dice.rects[o] + offX[k] + rw + 1) * sx) + 2;
                    int y0 = (int)Math.Floor((dice.rects[o + 1] + offY[k] - 1) * sy) - 2, y1 = (int)Math.Ceiling((dice.rects[o + 1] + offY[k] + rh + 1) * sy) + 2;
                    areas.Add(new RectInt(x0, y0, x1 - x0, y1 - y0));
                }

                n += up[k].Need(areas);
            }

            return n;
        }

        /// <summary>範囲 (x0, y0, rw, rh) をテクセル nx × ny (まわり 1 テクセルも) で。nearest なら真ん中の画素、そうでなければ覆う範囲の平均。</summary>
        public float[][] Texels(int mask, Func<int, int, bool> inMask, int x0, int y0, int rw, int rh, int nx, int ny, bool nearest)
        {
            int K = hi.Length, TW = nx + 2, TH = ny + 2;
            var res = new float[K][];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                if (!inMask(mask, k)) return;
                var t = res[k] = new float[TW * TH * 4];
                var f = (raw ?? hi)[k];
                for (int j = -1; j <= ny; j++)
                {
                    double ya = (y0 + (double)j * rh / ny + offY[k]) * sy, yb = (y0 + (double)(j + 1) * rh / ny + offY[k]) * sy;
                    for (int i = -1; i <= nx; i++)
                    {
                        double xa = (x0 + (double)i * rw / nx + offX[k]) * sx, xb = (x0 + (double)(i + 1) * rw / nx + offX[k]) * sx;
                        int d = ((j + 1) * TW + i + 1) * 4;
                        if (nearest)
                        {
                            int px = (int)Math.Floor((xa + xb) * 0.5), py = (int)Math.Floor((ya + yb) * 0.5);
                            if (px < 0 || py < 0 || px >= hw || py >= hh) continue;
                            Array.Copy(f, (py * hw + px) * 4, t, d, 4);
                            continue;
                        }

                        double sum = 0;
                        for (int py = (int)Math.Floor(ya); py < Math.Ceiling(yb); py++)
                        {
                            double wy = Math.Min(yb, py + 1) - Math.Max(ya, py);
                            if (wy <= 0) continue;
                            for (int px = (int)Math.Floor(xa); px < Math.Ceiling(xb); px++)
                            {
                                double wx = Math.Min(xb, px + 1) - Math.Max(xa, px);
                                if (wx <= 0) continue;
                                double wgt = wx * wy;
                                sum += wgt;
                                if (px < 0 || py < 0 || px >= hw || py >= hh) continue; // 画像の外は透明
                                int s = (py * hw + px) * 4;
                                for (int c = 0; c < 4; c++) t[d + c] += (float)(f[s + c] * wgt);
                            }
                        }

                        if (sum > 0)
                            for (int c = 0; c < 4; c++) t[d + c] = (float)(t[d + c] / sum);
                    }
                }

                if (!nearest) Fit(f, up?[k], t, TW, TH, (x0 + offX[k]) * sx, (y0 + offY[k]) * sy, nx / (rw * sx), ny / (rh * sy));
            });

            return res;
        }

        internal static bool ClampDetail = true;
        const int HintRounds = 10;

        /// <summary>
        /// テクセルを、バイリニアで描き戻したときに元の解像度の画素に一番近くなるように直す (差をテクセルに配って足し戻す)。
        /// 覆う範囲の平均だけだと、元の画素とテクセルの位置が合わない分だけぼける。不透明な所・透明な所の不透明度は変えない (FitBilinear と同じ)。
        /// (ox, oy) = 範囲の左下 (元の解像度の画素)、ux・uy = 元の 1 画素あたりのテクセル数。t は周り 1 テクセル込み。
        /// </summary>
        void Fit(float[] f, Upscaler up2, float[] t, int TW, int TH, double ox, double oy, double ux, double uy)
        {
            int px0 = Math.Max(0, (int)Math.Floor(ox - 1 / ux)), px1 = Math.Min(hw, (int)Math.Ceiling(ox + (TW - 1) / ux) + 1);
            int py0 = Math.Max(0, (int)Math.Floor(oy - 1 / uy)), py1 = Math.Min(hh, (int)Math.Ceiling(oy + (TH - 1) / uy) + 1);
            var corr = new float[TW * TH * 4];
            var wsum = new float[TW * TH];
            // 元の絵の近く (テクセルが覆う範囲とそのとなり 1 画素) の色の範囲。これを超えて強めない (暗い線が真っ黒に、白い縁が真っ白になり、
            // 拡大して見ると線が元より濃くなる)
            var lo = new float[TW * TH * 3];
            var hi = new float[TW * TH * 3];
            for (int j = 0; j < TH; j++)
                for (int i = 0; i < TW; i++)
                {
                    int ax = Math.Max(0, (int)Math.Floor(ox + (i - 1) / ux)), bx = Math.Min(hw - 1, (int)Math.Ceiling(ox + i / ux) - 1);
                    int ay = Math.Max(0, (int)Math.Floor(oy + (j - 1) / uy)), by = Math.Min(hh - 1, (int)Math.Ceiling(oy + j / uy) - 1);
                    int o = (j * TW + i) * 3;
                    for (int c = 0; c < 3; c++) (lo[o + c], hi[o + c]) = (1, 0);
                    for (int y = ay; y <= by; y++)
                        for (int x = ax; x <= bx; x++)
                            for (int c = 0; c < 3; c++)
                            {
                                float v = f[(y * hw + x) * 4 + c];
                                lo[o + c] = Math.Min(lo[o + c], v);
                                hi[o + c] = Math.Max(hi[o + c], v);
                            }
                }

            // 2 倍に拡大した絵にも合わせる: 元の画素 1 つの重み = 1 − hint、拡大した絵の画素 1 つの重み = hint ÷ 4
            float w1 = up2 != null ? 1 - hint : 1, w2 = up2 != null ? hint / 4 : 0;
            if (up2 != null)
                for (int j = 0; j < TH; j++)
                    for (int i = 0; i < TW; i++)
                    {
                        int x = Mathf.Clamp((int)((ox + (i - 0.5) / ux) * 2), 1, 2 * hw - 2), y = Mathf.Clamp((int)((oy + (j - 0.5) / uy) * 2), 1, 2 * hh - 2), o = (j * TW + i) * 3;
                        for (int v = y - 1; v <= y + 1; v++)
                            for (int u = x - 1; u <= x + 1; u++)
                            {
                                var p = up2.pixels[v * 2 * hw + u];
                                lo[o] = Math.Min(lo[o], p.r / 255f);
                                hi[o] = Math.Max(hi[o], p.r / 255f);
                                lo[o + 1] = Math.Min(lo[o + 1], p.g / 255f);
                                hi[o + 1] = Math.Max(hi[o + 1], p.g / 255f);
                                lo[o + 2] = Math.Min(lo[o + 2], p.b / 255f);
                                hi[o + 2] = Math.Max(hi[o + 2], p.b / 255f);
                            }
                    }

            bool fsr = Math.Max(ux, uy) <= easuScale + 0.001;
            var tap = new Vector4[12];
            for (int it = 0; it < (up2 != null ? HintRounds : 6); it++)
            {
                Array.Clear(corr, 0, corr.Length);
                Array.Clear(wsum, 0, wsum.Length);
                for (int py = py0; py < py1; py++)
                {
                    double v = (py + 0.5 - oy) * uy + 0.5; // 周りの 1 テクセルの分 (+1) と中心 (−0.5)
                    int j = (int)Math.Floor(v);
                    if (j < 0 || j + 1 >= TH) continue;
                    float fv = (float)(v - j);
                    for (int px = px0; px < px1; px++)
                    {
                        double u = (px + 0.5 - ox) * ux + 0.5;
                        int i = (int)Math.Floor(u);
                        if (i < 0 || i + 1 >= TW) continue;
                        float fu = (float)(u - i);
                        int q = j * TW + i, s = (py * hw + px) * 4;
                        float a = (1 - fu) * (1 - fv) * w1, b = fu * (1 - fv) * w1, c = (1 - fu) * fv * w1, d = fu * fv * w1;
                        wsum[q] += a;
                        wsum[q + 1] += b;
                        wsum[q + TW] += c;
                        wsum[q + TW + 1] += d;
                        if (fsr)
                        {
                            for (int n = 0; n < 12; n++)
                            {
                                int o = (Mathf.Clamp(j + Easu.TapY[n], 0, TH - 1) * TW + Mathf.Clamp(i + Easu.TapX[n], 0, TW - 1)) * 4;
                                tap[n] = new Vector4(t[o], t[o + 1], t[o + 2], t[o + 3]);
                            }

                            Easu.Sample(tap, fu, fv, out float er, out float eg, out float eb, out float ea);
                            var got = new Vector4(er, eg, eb, ea);
                            for (int ch = 0; ch < 4; ch++)
                            {
                                float e = f[s + ch] - got[ch];
                                corr[q * 4 + ch] += e * a;
                                corr[(q + 1) * 4 + ch] += e * b;
                                corr[(q + TW) * 4 + ch] += e * c;
                                corr[(q + TW + 1) * 4 + ch] += e * d;
                            }

                            continue;
                        }

                        for (int ch = 0; ch < 4; ch++)
                        {
                            float e = f[s + ch] - (t[q * 4 + ch] * a + t[(q + 1) * 4 + ch] * b + t[(q + TW) * 4 + ch] * c + t[(q + TW + 1) * 4 + ch] * d) / w1;
                            corr[q * 4 + ch] += e * a;
                            corr[(q + 1) * 4 + ch] += e * b;
                            corr[(q + TW) * 4 + ch] += e * c;
                            corr[(q + TW + 1) * 4 + ch] += e * d;
                        }
                    }
                }

                if (up2 != null)
                    for (int py = 2 * py0; py < 2 * py1; py++)
                    {
                        double v = ((py + 0.5) / 2 - oy) * uy + 0.5;
                        int j = (int)Math.Floor(v);
                        if (j < 0 || j + 1 >= TH) continue;
                        float fv = (float)(v - j);
                        for (int px = 2 * px0; px < 2 * px1; px++)
                        {
                            double u = ((px + 0.5) / 2 - ox) * ux + 0.5;
                            int i = (int)Math.Floor(u);
                            if (i < 0 || i + 1 >= TW) continue;
                            float fu = (float)(u - i);
                            int q = j * TW + i, q0 = q * 4, q1 = q0 + 4, q2 = q0 + TW * 4, q3 = q2 + 4;
                            float a = (1 - fu) * (1 - fv), b = fu * (1 - fv), c = (1 - fu) * fv, d = fu * fv;
                            wsum[q] += a * w2;
                            wsum[q + 1] += b * w2;
                            wsum[q + TW] += c * w2;
                            wsum[q + TW + 1] += d * w2;
                            var p = up2.pixels[py * 2 * hw + px];
                            for (int ch = 0; ch < 4; ch++)
                            {
                                float e = ((ch == 0 ? p.r : ch == 1 ? p.g : ch == 2 ? p.b : p.a) / 255f - (t[q0 + ch] * a + t[q1 + ch] * b + t[q2 + ch] * c + t[q3 + ch] * d)) * w2;
                                corr[q0 + ch] += e * a;
                                corr[q1 + ch] += e * b;
                                corr[q2 + ch] += e * c;
                                corr[q3 + ch] += e * d;
                            }
                        }
                    }

                for (int q = 0; q < TW * TH; q++)
                {
                    float a0 = t[q * 4 + 3];
                    if (wsum[q] < 1e-3f || a0 < 0.5f / 255f) continue;
                    if (a0 < 0.999f) t[q * 4 + 3] = Mathf.Clamp(a0 + corr[q * 4 + 3] / wsum[q], 1f / 255f, 0.998f);
                    for (int ch = 0; ch < 3; ch++) 
                    {
                        float v = t[q * 4 + ch] + corr[q * 4 + ch] / wsum[q];
                        if (ClampDetail && lo[q * 3 + ch] <= hi[q * 3 + ch]) v = Mathf.Clamp(v, lo[q * 3 + ch] - 0.02f, hi[q * 3 + ch] + 0.02f);
                        t[q * 4 + ch] = Mathf.Clamp(v, 0, t[q * 4 + 3]);
                    }
                }
            }
        }

        /// <summary>色違いごと、元の解像度の画素ごとの、縮小して描き戻した絵と元の差 (乗算済み RGBA の 2 乗の和)。</summary>
        public float[][] errHi;

        /// <summary>縮小した画像 (色違いごと、wS × hS) から errHi を作る: バイリニアで元の大きさに引き伸ばし、元と比べる。戻り値 = 色違いごとの PSNR (dB)。</summary>
        public float[] MeasureLoss(Color32[][] small, int wS, int hS)
        {
            errHi = new float[hi.Length][];
            var psnr = new float[hi.Length];
            for (int k = 0; k < hi.Length; k++)
            {
                var up = Downscaler.Up(Downscaler.Premul(small[k]), wS, hS, hw, hh);
                var f = hi[k];
                var e = errHi[k] = new float[hw * hh];
                double se = 0;
                long n = 0;
                for (int i = 0; i < hw * hh; i++)
                {
                    if (f[i * 4 + 3] <= 0 && up[i * 4 + 3] <= 0) continue;
                    double s = 0;
                    for (int c = 0; c < 4; c++)
                    {
                        double d = f[i * 4 + c] - up[i * 4 + c];
                        s += d * d;
                    }

                    e[i] = (float)s;
                    se += s;
                    n += 4;
                }

                psnr[k] = n > 0 && se > 0 ? (float)(10 * Math.Log10(n / se)) : 99f;
            }

            return psnr;
        }

        /// <summary>作業用の画像の画素ごとの、縮小で失われた分 (覆う範囲の errHi の平均。色違いの合計)。拡大記録を元の解像度から作れば取り戻せる。</summary>
        public float[] Loss(int w, int h) => ToWork(errHi, w, h);

        /// <summary>色違いごと、元の解像度の画素ごとの、線に沿ってならして変わった量 (EdgeSmooth。null = ならしていない)。</summary>
        public float[][] smoothed;

        /// <summary>元の解像度の画素ごとの値を、作業用の画像の画素ごとに (覆う範囲の平均。色違いの合計)。</summary>
        public float[] ToWork(float[][] v, int w, int h)
        {
            var loss = new float[w * h];
            if (v == null) return loss;
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double tot = 0;
                    for (int k = 0; k < hi.Length; k++)
                    {
                        var e = v[k];
                        double xa = (x + offX[k]) * sx, xb = (x + 1 + offX[k]) * sx, ya = (y + offY[k]) * sy, yb = (y + 1 + offY[k]) * sy;
                        double s = 0, wsum = 0;
                        for (int py = Math.Max(0, (int)Math.Floor(ya)); py < Math.Min(hh, (int)Math.Ceiling(yb)); py++)
                        {
                            double wy = Math.Min(yb, py + 1) - Math.Max(ya, py);
                            for (int px = Math.Max(0, (int)Math.Floor(xa)); px < Math.Min(hw, (int)Math.Ceiling(xb)); px++)
                            {
                                double wgt = wy * (Math.Min(xb, px + 1) - Math.Max(xa, px));
                                if (wgt <= 0) continue;
                                s += e[py * hw + px] * wgt;
                                wsum += wgt;
                            }
                        }

                        if (wsum > 0) tot += s / wsum;
                    }

                    loss[y * w + x] = (float)tot;
                }
            });
            return loss;
        }
    }
}
