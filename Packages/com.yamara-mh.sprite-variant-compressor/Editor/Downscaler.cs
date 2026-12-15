using System;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像の縮小 (基本設定の「縮小率」)。全部の色違いを同じやり方で縮小する (インデックスの対応を崩さない)。
    /// 乗算済みの色で計算し、透明な所の色が混ざらないようにする。どのやり方も「縮小して描くときに引き伸ばしても、元に近く見える」ものにそろえる。
    /// </summary>
    internal static class Downscaler
    {
        public static Color32[][] Apply(Color32[][] src, int W, int H, float scale, SVCDownscale method, out int nw, out int nh)
        {
            nw = Size(W, scale);
            nh = Size(H, scale);
            int w2 = nw, h2 = nh;
            return src.Select(img =>
            {
                var pm = Premul(img);
                float[] small = method switch
                {
                    SVCDownscale.Nearest => Nearest(pm, W, H, w2, h2),
                    SVCDownscale.Lanczos => Separable(pm, W, H, w2, h2, LanczosWeights),
                    SVCDownscale.Fit => FitBilinear(pm, W, H, w2, h2),
                    _ => Separable(pm, W, H, w2, h2, AreaWeights),
                };
                return Unpremul(small);
            }).ToArray();
        }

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
            var wx = weights(W, nw);
            var wy = weights(H, nh);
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

                for (int x = 0; x < nw * 4; x++) res[y * nw * 4 + x] = Mathf.Clamp01(res[y * nw * 4 + x]);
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
        /// 描き戻しに合わせる: エリア平均法から始め、バイリニアで元の大きさに引き伸ばしたときの差を縮小して足し戻す (3 回)。
        /// 描くときにバイリニアで引き伸ばされても、元の絵に一番近く見える縮小。
        /// </summary>
        static float[] FitBilinear(float[] f, int W, int H, int nw, int nh)
        {
            var d = Separable(f, W, H, nw, nh, AreaWeights);
            for (int it = 0; it < 3; it++)
            {
                var up = Bilinear(d, nw, nh, W, H);
                for (int i = 0; i < up.Length; i++) up[i] = f[i] - up[i];
                var corr = SeparableSigned(up, W, H, nw, nh);
                // 不透明な所の色だけ直す (輪郭・半透明の所はエリア平均法のまま。不透明度を直すと外側ににじみ、半透明の色が乱れる)
                for (int i = 0; i < d.Length; i += 4)
                {
                    if (d[i + 3] < 0.999f) continue;
                    for (int c = 0; c < 3; c++) d[i + c] = Mathf.Clamp01(d[i + c] + corr[i + c]);
                }
            }

            return d;
        }

        static float[] SeparableSigned(float[] f, int W, int H, int nw, int nh)
        {
            var wx = AreaWeights(W, nw);
            var wy = AreaWeights(H, nh);
            var tmp = new float[nw * H * 4];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < nw; x++)
                    for (int k = 0; k < wx[x].idx.Length; k++)
                        for (int c = 0; c < 4; c++) tmp[(y * nw + x) * 4 + c] += f[(y * W + wx[x].idx[k]) * 4 + c] * wx[x].wt[k];
            var res = new float[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int k = 0; k < wy[y].idx.Length; k++)
                    for (int x = 0; x < nw * 4; x++) res[y * nw * 4 + x] += tmp[wy[y].idx[k] * nw * 4 + x] * wy[y].wt[k];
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

        /// <summary>
        /// テクセルを、バイリニアで描き戻したときに元の解像度の画素に一番近くなるように直す (差をテクセルに配って足し戻す)。
        /// 覆う範囲の平均だけだと、元の画素とテクセルの位置が合わない分だけぼける。不透明な所の色だけ直す (FitBilinear と同じ理由)。
        /// (ox, oy) = 範囲の左下 (元の解像度の画素)、ux・uy = 元の 1 画素あたりのテクセル数。t は周り 1 テクセル込み。
        /// </summary>
        void Fit(float[] f, float[] t, int TW, int TH, double ox, double oy, double ux, double uy)
        {
            int px0 = Math.Max(0, (int)Math.Floor(ox - 1 / ux)), px1 = Math.Min(hw, (int)Math.Ceiling(ox + (TW - 1) / ux) + 1);
            int py0 = Math.Max(0, (int)Math.Floor(oy - 1 / uy)), py1 = Math.Min(hh, (int)Math.Ceiling(oy + (TH - 1) / uy) + 1);
            var corr = new float[TW * TH * 3];
            var wsum = new float[TW * TH];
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
                        for (int ch = 0; ch < 3; ch++)
                        {
                            float e = f[s + ch] - (t[q * 4 + ch] * a + t[(q + 1) * 4 + ch] * b + t[(q + TW) * 4 + ch] * c + t[(q + TW + 1) * 4 + ch] * d);
                            corr[q * 3 + ch] += e * a;
                            corr[(q + 1) * 3 + ch] += e * b;
                            corr[(q + TW) * 3 + ch] += e * c;
                            corr[(q + TW + 1) * 3 + ch] += e * d;
                        }
                    }
                }

                for (int q = 0; q < TW * TH; q++)
                {
                    if (wsum[q] < 1e-3f || t[q * 4 + 3] < 0.999f) continue;
                    for (int ch = 0; ch < 3; ch++) t[q * 4 + ch] = Mathf.Clamp01(t[q * 4 + ch] + corr[q * 3 + ch] / wsum[q]);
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
                var up = Downscaler.Bilinear(Downscaler.Premul(small[k]), wS, hS, hw, hh);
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
        public float[] Loss(int w, int h)
        {
            var loss = new float[w * h];
            if (errHi == null) return loss;
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double tot = 0;
                    for (int k = 0; k < hi.Length; k++)
                    {
                        var e = errHi[k];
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
