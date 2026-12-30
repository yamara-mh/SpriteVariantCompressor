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
            if (method == SVCDownscale.Fit && fit) ShapeFit.Apply(res, MatchShown ? src.Select(f => ShownSameSize(f, W, H)).ToArray() : src, W, H, w2, h2, lanczos);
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
            var area = MatchShown ? ApplyShown(f, W, H, nw, nh, AreaWeights(W * ShownScale, nw), AreaWeights(H * ShownScale, nh)) : Separable(f, W, H, nw, nh, AreaWeights);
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
            if (!MatchShown || linearBlend) return FitTo(f, W, H, nw, nh, lanczos, MatchShown);
            // ガンマ色空間: 等倍では画素の値がそのまま画面に出るので、それに合わせたものと、拡大した絵に合わせたものの間をとる
            float[] a = FitTo(f, W, H, nw, nh, lanczos, false), b = FitTo(f, W, H, nw, nh, lanczos, true);
            for (int i = 0; i < a.Length; i++) a[i] += (b[i] - a[i]) * GammaShown;
            return a;
        }

        /// <summary>画面に出る元画像 (Shown) を、元の大きさに戻したもの (線・模様のつながりの仕上げの手本)。</summary>
        static float[] ShownSameSize(float[] f, int W, int H)
        {
            var a = ApplyShown(f, W, H, W, H, AreaWeights(W * ShownScale, W), AreaWeights(H * ShownScale, H));
            if (linearBlend) return a;
            for (int i = 0; i < a.Length; i++) a[i] = f[i] + (a[i] - f[i]) * GammaShape;
            return a;
        }

        /// <summary>線・模様のつながりの仕上げで、拡大した絵に合わせる割合 (ガンマ色空間)。大きくすると線は元に近づくが、細かい所がぼける。</summary>
        const float GammaShape = 0.5f;

        /// <summary>ガンマ色空間で、拡大した絵に合わせる割合。大きいほど拡大表示の線が元画像に近く、等倍の線は薄くなる。</summary>
        const float GammaShown = 0.65f;

        /// <summary>FitBilinear の本体。shown = 画面に出る元画像 (Shown) に合わせる。</summary>
        static float[] FitTo(float[] f, int W, int H, int nw, int nh, bool lanczos, bool shown)
        {
            int n = shown ? ShownScale : 1, TW = W * n, TH = H * n;
            var tx = Transposed(TW, nw, lanczos);
            var ty = Transposed(TH, nh, lanczos);
            var d0 = shown ? ApplyShown(f, W, H, nw, nh, AreaWeights(TW, nw), AreaWeights(TH, nh)) : Separable(f, W, H, nw, nh, AreaWeights);
            var gx = Gram(tx, TW);
            var gy = Gram(ty, TH);
            var b = shown ? ApplyShown(f, W, H, nw, nh, tx, ty) : Apply(f, W, nw, nh, tx, ty);
            float lam = FitKeep * (TW / (float)nw) * (TH / (float)nh);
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
            // 画面に出る元画像に合わせるときは、いつもする (EASU は暗い線を少し太く描くので、その分を先に引いておく)
            if (lanczos && shown) return BackProjectShown(f, W, H, nw, nh, d, d0, lo, hi);
            return lanczos && BackProjectIterations > 0 && Math.Max(nw / (float)W, nh / (float)H) <= BackProjectMaxScale
                ? BackProject(f, W, H, nw, nh, d, d0, lo, hi) : d;
        }

        /// <summary>
        /// GPU が標準の Sprite の画素を、リニアの光の量で混ぜるか (ビルドの間だけ。リニア色空間のプロジェクト)。ガンマ色空間では、画素の値 (sRGB) のまま混ぜる。
        /// 「復元に合わせて強調」の手本は、元画像の画素の値ではなく「元画像を標準の Sprite で画面に出した絵」なので、混ぜかたも合わせる。
        /// リニアでは、明るい地の細い暗い線が、画素の値のまま混ぜるより明るく細く見える。
        /// </summary>
        internal static bool linearBlend;

        /// <summary>手本を画面に出る元画像にする (測り比べるとき用に切れる)。ガンマ色空間でバイリニアなら、画素の値に合わせる今までのやり方で線は濃くならず、画質も少しよいので使わない。</summary>
        internal static bool ShownEnabled = true;
        internal static bool MatchShown => ShownEnabled && (linearBlend || easu);

        /// <summary>手本は、元画像をこの倍率で画面に出した絵 (元の画素の間の色も手本に入れる)。</summary>
        const int ShownScale = 2;

        /// <summary>
        /// 元画像 f を ShownScale 倍で画面に出した絵 (linearBlend ならリニアの光の量、でなければ画素の値のままバイリニア。sRGB・乗算済み) に、横・縦の重みを掛ける。
        /// 引き伸ばした絵は大きいので、1 行ずつ作って横に縮め、全体は持たない。
        /// </summary>
        static float[] ApplyShown(float[] f, int W, int H, int nw, int nh, (int[] idx, float[] wt)[] wx, (int[] idx, float[] wt)[] wy) =>
            ApplyShown(f, W, H, nw, nh, wx, wy, null, out _);

        /// <summary>sub (nw × nh) があれば、画面に出した絵から、sub を EASU で同じ大きさに引き伸ばした絵を引いてから重みを掛ける。err = その差の 2 乗の和。</summary>
        static float[] ApplyShown(float[] f, int W, int H, int nw, int nh, (int[] idx, float[] wt)[] wx, (int[] idx, float[] wt)[] wy, float[] sub, out double err)
        {
            int TW = W * ShownScale, TH = H * ShownScale;
            bool linear = linearBlend;
            var lin = linear ? new float[f.Length] : f;
            if (linear) System.Threading.Tasks.Parallel.For(0, H, y =>
            {
                for (int i = y * W * 4; i < (y + 1) * W * 4; i += 4)
                {
                    float a = lin[i + 3] = f[i + 3];
                    if (a <= 0) continue;
                    for (int c = 0; c < 3; c++) lin[i + c] = Mathf.GammaToLinearSpace(Mathf.Clamp01(f[i + c] / a)) * a;
                }
            });
            var tmp = new float[nw * TH * 4];
            const int Band = 128;
            var drawn = sub == null ? null : new float[TW * Math.Min(Band, TH) * 4];
            var errs = new double[TH];
            for (int from = 0; from < TH; from += Band)
            {
                int y1 = Math.Min(TH, from + Band), y00 = from;
                if (sub != null) EasuBurst.StretchRows(sub, nw, nh, TW, TH, from, y1 - from, drawn);
                System.Threading.Tasks.Parallel.For(from, y1, () => new float[TW * 4], (y, _, row) => Row(y, y00, row), _ => { });
            }

            float[] Row(int y, int y0b, float[] row)
            {
                float sy = (y + 0.5f) / ShownScale - 0.5f;
                int y0 = Mathf.FloorToInt(sy);
                float fy = sy - y0;
                int ra = Math.Max(y0, 0) * W, rb = Math.Min(y0 + 1, H - 1) * W;
                for (int x = 0; x < TW; x++)
                {
                    float sx = (x + 0.5f) / ShownScale - 0.5f;
                    int x0 = Mathf.FloorToInt(sx);
                    float fx = sx - x0;
                    int xa = Math.Max(x0, 0), xb = Math.Min(x0 + 1, W - 1);
                    int p = (ra + xa) * 4, q = (ra + xb) * 4, r = (rb + xa) * 4, s = (rb + xb) * 4;
                    float w0 = (1 - fx) * (1 - fy), w1 = fx * (1 - fy), w2 = (1 - fx) * fy, w3 = fx * fy;
                    float a = row[x * 4 + 3] = lin[p + 3] * w0 + lin[q + 3] * w1 + lin[r + 3] * w2 + lin[s + 3] * w3;
                    if (!linear)
                    {
                        for (int c = 0; c < 3; c++) row[x * 4 + c] = lin[p + c] * w0 + lin[q + c] * w1 + lin[r + c] * w2 + lin[s + c] * w3;
                        continue;
                    }

                    for (int c = 0; c < 3; c++)
                        row[x * 4 + c] = a <= 0 ? 0 : Mathf.LinearToGammaSpace(Mathf.Clamp01((lin[p + c] * w0 + lin[q + c] * w1 + lin[r + c] * w2 + lin[s + c] * w3) / a)) * a;
                }

                if (sub != null)
                {
                    double e = 0;
                    for (int i = 0, o = (y - y0b) * TW * 4; i < row.Length; i++)
                    {
                        row[i] -= drawn[o + i];
                        e += row[i] * row[i];
                    }

                    errs[y] = e;
                }

                for (int x = 0; x < nw; x++)
                {
                    int d = (y * nw + x) * 4;
                    var (idx, wt) = wx[x];
                    for (int k = 0; k < idx.Length; k++)
                        for (int c = 0; c < 4; c++) tmp[d + c] += row[idx[k] * 4 + c] * wt[k];
                }

                return row;
            }

            err = errs.Sum();
            var res = new float[nw * nh * 4];
            System.Threading.Tasks.Parallel.For(0, nh, y =>
            {
                var (idx, wt) = wy[y];
                for (int k = 0; k < idx.Length; k++)
                    for (int x = 0, s = idx[k] * nw * 4, d = y * nw * 4; x < nw * 4; x++) res[d + x] += tmp[s + x] * wt[k];
            });
            return res;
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

        /// <summary>BackProject と同じことを、画面に出る元画像 (ShownScale 倍) を手本にしてする。</summary>
        static float[] BackProjectShown(float[] f, int W, int H, int nw, int nh, float[] d, float[] d0, float[] lo, float[] hi)
        {
            var wx = AreaWeights(W * ShownScale, nw);
            var wy = AreaWeights(H * ShownScale, nh);
            float[] best = d, cur = d;
            double bestE = double.MaxValue;
            for (int it = 0; it <= BackProjectIterations; it++)
            {
                var dr = ApplyShown(f, W, H, nw, nh, wx, wy, cur, out double e);
                if (e >= bestE) break;
                (best, bestE) = (cur, e);
                if (it == BackProjectIterations) break;
                var (c0, next) = (cur, new float[cur.Length]);
                System.Threading.Tasks.Parallel.For(0, nh, row =>
                {
                    for (int i = row * nw * 4; i < (row + 1) * nw * 4; i += 4)
                    {
                        float a0 = d0[i + 3];
                        float a = next[i + 3] = a0 < 0.5f / 255f ? 0 : a0 >= 0.999f ? 1 : Mathf.Clamp01(c0[i + 3] + dr[i + 3]);
                        for (int c = 0; c < 3; c++)
                            next[i + c] = Mathf.Clamp(Mathf.Clamp(c0[i + c] + dr[i + c], lo[i + c] - FitOver, hi[i + c] + FitOver), 0, a);
                    }
                });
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

        /// <summary>等倍・縮小の記録も waifu2x に合わせる (HintWork)。</summary>
        public bool whole;
        /// <summary>画像の外は、端の画素が続くとみなす (テクスチャの Clamp と同じ。false なら透明)。</summary>
        public bool clampEdge;
        /// <summary>等倍の記録を 2 倍に拡大して描くと、FSR 1 (EASU) で描かれる。</summary>
        public bool easu2x;

        /// <summary>
        /// 拡大記録した区間 (whole ならアトラスに入れる区間すべて) を作るのに要る所を拡大しておく。戻り値 = 計算した区画の数。
        /// </summary>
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
                    // whole では、共有先も作業用の画像の色を直すので要る
                    if (!whole && ((t & SpriteVariantBuilder.DiceLayout.ReuseFlag) != 0 || nx < rw || ny < rh || nx == rw && ny == rh) || !SpriteVariantBuilder.DiceLayout.InMask(dice.MaskOf(r), k)) continue;
                    int edge = whole ? HintEdge + 2 : 1;
                    int x0 = (int)Math.Floor((dice.rects[o] + offX[k] - edge) * sx) - 2, x1 = (int)Math.Ceiling((dice.rects[o] + offX[k] + rw + edge) * sx) + 2;
                    int y0 = (int)Math.Floor((dice.rects[o + 1] + offY[k] - edge) * sy) - 2, y1 = (int)Math.Ceiling((dice.rects[o + 1] + offY[k] + rh + edge) * sy) + 2;
                    areas.Add(new RectInt(x0, y0, x1 - x0, y1 - y0));
                }

                n += up[k].Need(areas);
            }

            return n;
        }

        const int HintTile = 48, HintEdge = 4;
        internal static float HintNormal = 0.5f;

        /// <summary>
        /// 等倍・縮小で記録する所のための、waifu2x に合わせた作業用の画像 (色違いごと。変えなければ work と同じもの)。元画像は大きな絵を縮小したものなので、
        /// 等倍の所: 等倍で描いた色が元画像に、2 倍に拡大して描いた色が waifu2x の絵に、両方なるべく近くなる色にする (度合いは hint。テクセル 1 つずつを写しただけだと、拡大したときにぼける)。
        /// 縮小する所 (kind が 2): テクセルは引き伸ばした色が合うようにあとで決めるので、waifu2x の絵の、その画素の範囲の平均へ寄せる。
        /// 最適加工などで変わった分を残すように、元画像から作った色の差だけを work に足す。
        /// </summary>
        public Color32[][] HintWork(Color32[][] work, int w, int h, Func<int, int, int, int> kind)
        {
            var res = new Color32[work.Length][];
            int tw = (w + HintTile - 1) / HintTile, th = (h + HintTile - 1) / HintTile;
            for (int k = 0; k < work.Length; k++)
            {
                var src = work[k];
                var dst = res[k] = (Color32[])src.Clone();
                int kk = k;
                System.Threading.Tasks.Parallel.For(0, tw * th, i =>
                {
                    int x0 = i % tw * HintTile, y0 = i / tw * HintTile, x1 = Math.Min(w, x0 + HintTile), y1 = Math.Min(h, y0 + HintTile);
                    bool full = false, any = false;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            int t = src[y * w + x].a == 0 ? 0 : kind(x, y, kk);
                            any |= t != 0;
                            full |= t == 1;
                        }

                    if (!any) return;
                    // 区画の境目でつながるように、まわりも含めて解いて内側だけ使う
                    int ax = x0 - HintEdge, ay = y0 - HintEdge, nx = x1 - x0 + 2 * HintEdge, ny = y1 - y0 + 2 * HintEdge, TW = nx + 2;
                    var mean = Area(kk, ax, ay, nx, ny, nx, ny, false, null);
                    float[] fit = null, plain = mean;
                    if (full)
                    {
                        fit = Area(kk, ax, ay, nx, ny, nx, ny, false, up[kk], true, hint * HintNormal);
                        if (sx > 1.0001 || sy > 1.0001) plain = Area(kk, ax, ay, nx, ny, nx, ny, false, null, true);
                    }

                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            int p = y * w + x, t = src[p].a == 0 ? 0 : kind(x, y, kk), q = ((y - ay + 1) * TW + x - ax + 1) * 4;
                            if (t == 0) continue;
                            // 位置合わせでずらした色違いの、画像の外に出る画素 (waifu2x の絵が無い)。0 (黒) に寄せてしまわないように、変えない
                            if (t == 2 && !Inside(up[kk], (x + offX[kk]) * sx * 2, (y + offY[kk]) * sy * 2, sx * 2, sy * 2)) continue;
                            var c = src[p];
                            float a = c.a / 255f;
                            var d = t == 1 ? new Vector4(fit[q] - plain[q], fit[q + 1] - plain[q + 1], fit[q + 2] - plain[q + 2], fit[q + 3] - plain[q + 3])
                                : (UpMean(up[kk], (x + offX[kk]) * sx * 2, (y + offY[kk]) * sy * 2, sx * 2, sy * 2) - new Vector4(mean[q], mean[q + 1], mean[q + 2], mean[q + 3])) * (hint * HintNormal);
                            float na = c.a == 255 ? 1f : Mathf.Clamp(a + d.w, 1f / 255f, 254f / 255f);
                            var v = new Vector3(c.r / 255f * a + d.x, c.g / 255f * a + d.y, c.b / 255f * a + d.z);
                            // 最適加工などで元画像から変えた画素は、まわり 3 × 3 の色の範囲を超えない (均したノイズを戻さないように)
                            if (Math.Abs(c.r / 255f * a - mean[q]) + Math.Abs(c.g / 255f * a - mean[q + 1]) + Math.Abs(c.b / 255f * a - mean[q + 2]) > 6f / 255f)
                            {
                                Vector3 lo = Vector3.one, hi3 = Vector3.zero;
                                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                                    {
                                        var n = src[yy * w + xx];
                                        var m = new Vector3(n.r, n.g, n.b) * (n.a / (255f * 255f));
                                        lo = Vector3.Min(lo, m);
                                        hi3 = Vector3.Max(hi3, m);
                                    }

                                v = Vector3.Max(lo, Vector3.Min(hi3, v));
                            }

                            byte B(float f) => (byte)(Mathf.Clamp01(f / na) * 255f + 0.5f);
                            dst[p] = new Color32(B(v.x), B(v.y), B(v.z), (byte)(na * 255f + 0.5f));
                        }
                });
            }

            return res;
        }

        static bool Inside(Upscaler u, double x, double y, double w, double h) => x > -1e-6 && y > -1e-6 && x + w < u.Width + 1e-6 && y + h < u.Height + 1e-6;

        /// <summary>waifu2x の絵の、範囲 (左下 x, y、大きさ w × h。2 倍の絵の画素) の平均。</summary>
        static Vector4 UpMean(Upscaler u, double x, double y, double w, double h)
        {
            var s = Vector4.zero;
            float sum = 0;
            for (int py = Math.Max(0, (int)Math.Floor(y)); py < Math.Min(u.Height, Math.Ceiling(y + h)); py++)
                for (int px = Math.Max(0, (int)Math.Floor(x)); px < Math.Min(u.Width, Math.Ceiling(x + w)); px++)
                {
                    float g = (float)((Math.Min(y + h, py + 1) - Math.Max(y, py)) * (Math.Min(x + w, px + 1) - Math.Max(x, px)));
                    var c = u.pixels[py * u.Width + px];
                    s += new Vector4(c.r, c.g, c.b, c.a) * g;
                    sum += g;
                }

            return sum > 0 ? s / (sum * 255f) : s;
        }

        /// <summary>範囲 (x0, y0, rw, rh) をテクセル nx × ny (まわり 1 テクセルも) で。nearest なら真ん中の画素、そうでなければ覆う範囲の平均。</summary>
        public float[][] Texels(long mask, Func<long, int, bool> inMask, int x0, int y0, int rw, int rh, int nx, int ny, bool nearest)
        {
            var res = new float[hi.Length][];
            System.Threading.Tasks.Parallel.For(0, res.Length, k =>
            {
                if (inMask(mask, k)) res[k] = Area(k, x0, y0, rw, rh, nx, ny, nearest, nearest ? null : up?[k], !nearest, hint);
            });
            return res;
        }

        /// <summary>色違い k の 1 枚分の Texels。fit = 描いた結果が元の絵 (と up2) に合うように直す (false なら覆う範囲の平均のまま)。</summary>
        float[] Area(int k, int x0, int y0, int rw, int rh, int nx, int ny, bool nearest, Upscaler up2, bool fit = false, float strength = 0)
        {
            int TW = nx + 2, TH = ny + 2;
            var t = new float[TW * TH * 4];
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
                        if (clampEdge) (px, py) = (Mathf.Clamp(px, 0, hw - 1), Mathf.Clamp(py, 0, hh - 1));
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
                            int qx = clampEdge ? Mathf.Clamp(px, 0, hw - 1) : px, qy = clampEdge ? Mathf.Clamp(py, 0, hh - 1) : py;
                            if (qx < 0 || qy < 0 || qx >= hw || qy >= hh) continue; // 画像の外は透明
                            int s = (qy * hw + qx) * 4;
                            for (int c = 0; c < 4; c++) t[d + c] += (float)(f[s + c] * wgt);
                        }
                    }

                    if (sum > 0)
                        for (int c = 0; c < 4; c++) t[d + c] = (float)(t[d + c] / sum);
                }
            }

            if (fit) Fit(f, up2, t, TW, TH, (x0 + offX[k]) * sx, (y0 + offY[k]) * sy, nx / (rw * sx), ny / (rh * sy), strength);
            return t;
        }

        internal static bool ClampDetail = true;
        const int HintRounds = 10;

        /// <summary>
        /// テクセルを、バイリニアで描き戻したときに元の解像度の画素に一番近くなるように直す (差をテクセルに配って足し戻す)。
        /// 覆う範囲の平均だけだと、元の画素とテクセルの位置が合わない分だけぼける。不透明な所・透明な所の不透明度は変えない (FitBilinear と同じ)。
        /// (ox, oy) = 範囲の左下 (元の解像度の画素)、ux・uy = 元の 1 画素あたりのテクセル数。t は周り 1 テクセル込み。
        /// </summary>
        unsafe void Fit(float[] f, Upscaler up2, float[] t, int TW, int TH, double ox, double oy, double ux, double uy, float hint)
        {
            int n = TW * TH;
            double res = Math.Max(ux, uy);
            fixed (float* pf = f, pt = t, corr = new float[n * 4], lo = new float[n * 4], hi = new float[n * 4], sum = new float[n])
            fixed (Color32* pu = up2?.pixels)
            {
                var c = new DetailFitBurst.Ctx
                {
                    f = (Unity.Mathematics.float4*)pf, t = (Unity.Mathematics.float4*)pt, corr = (Unity.Mathematics.float4*)corr, lo = (Unity.Mathematics.float4*)lo, hi = (Unity.Mathematics.float4*)hi, wsum = sum,
                    up = pu, hw = hw, hh = hh, TW = TW, TH = TH, rounds = up2 != null ? HintRounds : 6, ox = ox, oy = oy, ux = ux, uy = uy, hint = hint, clamp = ClampDetail,
                    fsr = res <= easuScale + 0.001,
                    // 等倍以下の記録を 2 倍に拡大して描くと FSR 1 になる (拡大記録の所は区間ごとにバイリニアと使い分けるので、バイリニアで描くとみなす)
                    fsr2 = easu2x && res <= 1.001,
                };
                DetailFitBurst.FitF.Invoke(&c, 0);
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
