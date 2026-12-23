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
            bool lanczos = easu;
            return src.Select((pm, k) =>
            {
                float[] small = method switch
                {
                    SVCDownscale.Nearest => Nearest(pm, W, H, w2, h2),
                    SVCDownscale.Lanczos => Separable(pm, W, H, w2, h2, LanczosWeights),
                    SVCDownscale.Fit => FitBilinear(pm, W, H, w2, h2, lanczos),
                    _ => Separable(pm, W, H, w2, h2, AreaWeights),
                };
                if (smooth != null && method == SVCDownscale.Fit) MixArea(small, pm, smooth[k], W, H, w2, h2);
                if (method == SVCDownscale.Fit && KeepTexture > 0) RestoreTexture(small, pm, W, H, w2, h2);
                if (method == SVCDownscale.Fit && lines && KeepLines > 0) RestoreLines(small, pm, W, H, w2, h2);
                return Unpremul(small);
            }).ToArray();
        }

        /// <summary>細い線の濃さを取り戻すか (ビルドの間だけ。色違いなしのセットだけ)。</summary>
        internal static bool lines;
        /// <summary>まわりが単純な所の細い線の濃さを、元の絵のこの倍まで取り戻す (0 = しない)。</summary>
        internal static float KeepLines = 1.2f;

        /// <summary>
        /// 1 画素の輪郭線は、縮小した 2 画素にまたがるとどちらにも薄く混ざって、消えたように見える。描くときと同じ補間で引き伸ばして、線と両どなりの色の差が
        /// 元の絵より小さくなった分だけ、線に一番近い 1 画素を線の色へ寄せる (濃いままの線は変えないので、濃くなりすぎない)。
        /// </summary>
        static void RestoreLines(float[] small, float[] f, int W, int H, int nw, int nh)
        {
            var imp = SpriteVariantBuilder.LineImportance(f, W, H, out var line, out var sides);
            float boost = SpriteVariantBuilder.LineBoost;
            if (boost <= 0) return;
            var (lo, hi) = LocalRange(f, W, H, nw, nh);
            for (int it = 0; it < 4; it++)
            {
                var up = Up(small, nw, nh, W, H);
                // 足りない濃さの割合。線に沿ってならす (画素の並びの都合で濃淡の点線にならないように)
                float[] lack = new float[W * H], ts = new float[W * H];
                System.Threading.Tasks.Parallel.For(0, W * H, q =>
                {
                    float t = (imp[q] - 1) / boost;
                    if (t <= 0.05f) return;
                    float have = 0, want = 0;
                    int a = sides[q];
                    for (int c = 0; c < 3; c++)
                    {
                        float l = line[q * 4 + c] / t; // line は目立ち度を掛けた差なので、割って元の差に戻す
                        have += (up[q * 4 + c] - up[a * 4 + c]) * l;
                        want += l * l;
                    }

                    ts[q] = t;
                    lack[q] = t * Mathf.Clamp(KeepLines - have / Math.Max(want, 1e-6f), -0.5f, 1);
                });
                var tb = (float[])ts.Clone();
                EdgeSmooth.Smooth(ref lack, W, H, 1.5f);
                EdgeSmooth.Smooth(ref tb, W, H, 1.5f);
                var add = new float[nw * nh * 4]; // RGB の足す量 × 重み、重み
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int q = y * W + x;
                        float t = ts[q], lk = t > 0 ? lack[q] / (tb[q] + 1e-4f) : 0;
                        if (lk <= 0) continue;
                        float px = (x + 0.5f) * nw / W, py = (y + 0.5f) * nh / H;
                        int tx = Math.Min((int)px, nw - 1), ty = Math.Min((int)py, nh - 1), o = (ty * nw + tx) * 4;
                        // 画素の真ん中に近いほど重い
                        float wt = t * (1.05f - Math.Max(Math.Abs(px - tx - 0.5f), Math.Abs(py - ty - 0.5f)) * 2);
                        for (int c = 0; c < 3; c++) add[o + c] += wt * lk * line[q * 4 + c] / t;
                        add[o + 3] += wt;
                    }

                for (int o = 0; o < small.Length; o += 4)
                {
                    if (add[o + 3] <= 0.05f) continue;
                    float s = Math.Min(1, add[o + 3] * 2) / add[o + 3] * 0.7f;
                    for (int c = 0; c < 3; c++) small[o + c] = Mathf.Clamp(Mathf.Clamp(small[o + c] + add[o + c] * s, Math.Min(small[o + c], lo[o + c]), Math.Max(small[o + c], hi[o + c])), 0, small[o + 3]);
                }
            }
        }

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
        internal static float[] Up(float[] d, int nw, int nh, int W, int H) => easu ? Easu.Stretch(d, nw, nh, W, H) : Bilinear(d, nw, nh, W, H);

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
            var up = Easu.Stretch(d, nw, nh, W, H);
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
                up = Easu.Stretch(next, nw, nh, W, H);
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
        public int hw, hh;
        public double sx, sy; // 元の解像度の画素 / 縮小した画素
        public int[] offX, offY;

        /// <summary>範囲 (x0, y0, rw, rh) をテクセル nx × ny (まわり 1 テクセルも) で。nearest なら真ん中の画素、そうでなければ覆う範囲の平均。</summary>
        public float[][] Texels(int mask, Func<int, int, bool> inMask, int x0, int y0, int rw, int rh, int nx, int ny, bool nearest)
        {
            int K = hi.Length, TW = nx + 2, TH = ny + 2;
            var res = new float[K][];
            for (int k = 0; k < K; k++)
            {
                if (!inMask(mask, k)) continue;
                var t = res[k] = new float[TW * TH * 4];
                var f = hi[k];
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

                if (!nearest) Fit(f, t, TW, TH, (x0 + offX[k]) * sx, (y0 + offY[k]) * sy, nx / (rw * sx), ny / (rh * sy));
            }

            return res;
        }

        internal static bool ClampDetail = true;

        /// <summary>
        /// テクセルを、バイリニアで描き戻したときに元の解像度の画素に一番近くなるように直す (差をテクセルに配って足し戻す)。
        /// 覆う範囲の平均だけだと、元の画素とテクセルの位置が合わない分だけぼける。不透明な所・透明な所の不透明度は変えない (FitBilinear と同じ)。
        /// (ox, oy) = 範囲の左下 (元の解像度の画素)、ux・uy = 元の 1 画素あたりのテクセル数。t は周り 1 テクセル込み。
        /// </summary>
        void Fit(float[] f, float[] t, int TW, int TH, double ox, double oy, double ux, double uy)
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

            for (int it = 0; it < 6; it++)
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
                        float a = (1 - fu) * (1 - fv), b = fu * (1 - fv), c = (1 - fu) * fv, d = fu * fv;
                        wsum[q] += a;
                        wsum[q + 1] += b;
                        wsum[q + TW] += c;
                        wsum[q + TW + 1] += d;
                        for (int ch = 0; ch < 4; ch++)
                        {
                            float e = f[s + ch] - (t[q * 4 + ch] * a + t[(q + 1) * 4 + ch] * b + t[(q + TW) * 4 + ch] * c + t[(q + TW + 1) * 4 + ch] * d);
                            corr[q * 4 + ch] += e * a;
                            corr[(q + 1) * 4 + ch] += e * b;
                            corr[(q + TW) * 4 + ch] += e * c;
                            corr[(q + TW + 1) * 4 + ch] += e * d;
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
