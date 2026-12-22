using System;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// FSR 1 (EASU) で描く絵の下ごしらえ: 階段状の輪郭・点線になった斜めの線を、線に沿ってならす。
    /// EASU はアンチエイリアスのかかった絵を前提にしているので、1 画素の階段や点線をそのまま渡すと、段を境目とみなして強める (線が濃くなる)。
    /// 半端な倍率で縮小すると、点の並びと画素の並びがずれて濃淡のむらになり、まっすぐな線がうねる。
    /// 構造テンソルで線の向きを求め、向きに沿ったガウスぼかしと混ぜる (Coherence-Enhancing Filtering, Weickert 1999 / Kyprianidis・Kang 2011 の考え方)。
    /// 布の織り目など、線と交わる向きの細かい筋でできた模様は、差の向きから見分けて残す。
    /// </summary>
    internal static class EdgeSmooth
    {
        internal static bool Enabled = true;

        /// <summary>線に沿ったぼかしの幅 (画素)。</summary>
        internal static float AlongSigma = 1.5f;
        const int Reach = 4;

        /// <summary>階段・点線の度合い (Jaggedness) がこの範囲で 0 → 1 の割合でならす。</summary>
        internal static float JagLow = 0.05f, JagHigh = 0.1f;

        /// <summary>
        /// f = 乗算済み RGBA (W × H)。戻り値 = ならした絵。change = 画素ごとの、ならして変わった量 (RGB の差の 2 乗の和)、
        /// weight = ならした割合 (0〜1)。透明な所のまわりは変えない (輪郭が外へ広がらないように)。
        /// </summary>
        internal static float[] Apply(float[] f, int W, int H, out float[] change, out float[] weight)
        {
            int n = W * H;
            Tensor(f, 4, W, H, 1f, 2f, out var tx, out var ty, out var co, out var en);
            var opaque = Opaque(f, W, H);

            // 向きに沿ったぼかし
            const int Taps = Reach * 4 + 1;
            var wt = new float[Taps];
            float ws = 0;
            for (int i = 0; i < Taps; i++)
            {
                float t = (i - Reach * 2) * 0.5f;
                ws += wt[i] = Mathf.Exp(-t * t / (2 * AlongSigma * AlongSigma));
            }

            var g = new float[n * 3];
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    int q = y * W + x;
                    float r = 0, gg = 0, b = 0;
                    for (int i = 0; i < Taps; i++)
                    {
                        float t = (i - Reach * 2) * 0.5f, w = wt[i] / ws;
                        float px = Mathf.Clamp(x + t * tx[q], 0, W - 1), py = Mathf.Clamp(y + t * ty[q], 0, H - 1);
                        int xa = (int)px, ya = (int)py, xb = Math.Min(xa + 1, W - 1), yb = Math.Min(ya + 1, H - 1);
                        float fx = px - xa, fy = py - ya;
                        float w00 = w * (1 - fx) * (1 - fy), w10 = w * fx * (1 - fy), w01 = w * (1 - fx) * fy, w11 = w * fx * fy;
                        int a = (ya * W + xa) * 4, bb = (ya * W + xb) * 4, c = (yb * W + xa) * 4, d = (yb * W + xb) * 4;
                        r += f[a] * w00 + f[bb] * w10 + f[c] * w01 + f[d] * w11;
                        gg += f[a + 1] * w00 + f[bb + 1] * w10 + f[c + 1] * w01 + f[d + 1] * w11;
                        b += f[a + 2] * w00 + f[bb + 2] * w10 + f[c + 2] * w01 + f[d + 2] * w11;
                    }

                    g[q * 3] = r;
                    g[q * 3 + 1] = gg;
                    g[q * 3 + 2] = b;
                }
            });

            // 消える分 (元 − ぼかし) が、線と交わる向きの筋にそろっていれば模様 (織り目・ハッチング) とみなして残す。
            // 階段・点線の消える分は点の並びなので、向きがそろわないか、線の向きにそろう
            var res = new float[n * 3];
            for (int q = 0; q < n; q++)
                for (int c = 0; c < 3; c++)
                    res[q * 3 + c] = f[q * 4 + c] - g[q * 3 + c];
            Tensor(res, 3, W, H, 1f, 1.5f, out var rx, out var ry, out var rc, out _);
            var keep = new float[n];
            for (int q = 0; q < n; q++)
            {
                float d = rx[q] * tx[q] + ry[q] * ty[q];
                keep[q] = Mathf.Clamp01((rc[q] * (1 - d * d) - 0.1f) / 0.15f);
            }

            keep = Blur(keep, W, H, Gauss(1f), Gauss(1f));
            var jag = Jaggedness(f, res, W, H);
            var o = (float[])f.Clone();
            var ch = change = new float[n];
            var wo = weight = new float[n];
            Parallel.For(0, n, q =>
            {
                if (!opaque[q]) return;
                float w = Mathf.Clamp01((co[q] - 0.5f) / 0.3f) * Mathf.Clamp01((en[q] - 2e-5f) / 6e-5f) * (1 - keep[q]) * Mathf.Clamp01((jag[q] - JagLow) / (JagHigh - JagLow));
                if (w <= 0) return;
                wo[q] = w;
                float s = 0;
                for (int c = 0; c < 3; c++)
                {
                    float d = -res[q * 3 + c] * w;
                    o[q * 4 + c] = Mathf.Clamp(f[q * 4 + c] + d, 0, f[q * 4 + 3]);
                    s += d * d;
                }

                ch[q] = s;
            });
            return o;
        }

        /// <summary>
        /// 階段・点線の度合い: 線に沿ってぼかして消える分 / まわりの色のばらつき。きれいにアンチエイリアスのかかった線は、沿ってぼかしてもほとんど
        /// 変わらない (0.05 以下)。1 画素の階段は 0.07〜0.3、点線は 0.2 以上。コントラストで割るので、濃い線を取り違えない。
        /// </summary>
        static float[] Jaggedness(float[] f, float[] res, int W, int H)
        {
            int n = W * H;
            var g = Gauss(2f);
            float[] lost = new float[n], spread = new float[n], ch = new float[n], sq = new float[n];
            for (int q = 0; q < n; q++) lost[q] = res[q * 3] * res[q * 3] + res[q * 3 + 1] * res[q * 3 + 1] + res[q * 3 + 2] * res[q * 3 + 2];
            lost = Blur(lost, W, H, g, g);
            for (int c = 0; c < 3; c++)
            {
                for (int q = 0; q < n; q++) sq[q] = (ch[q] = f[q * 4 + c]) * ch[q];
                var m = Blur(ch, W, H, g, g);
                var m2 = Blur(sq, W, H, g, g);
                for (int q = 0; q < n; q++) spread[q] += m2[q] - m[q] * m[q];
            }

            for (int q = 0; q < n; q++) lost[q] /= Math.Max(spread[q], 0) + 3e-4f;
            return lost;
        }

        /// <summary>まわり Reach 画素がすべて不透明な画素。</summary>
        static bool[] Opaque(float[] f, int W, int H)
        {
            var a = new bool[W * H];
            var b = new bool[W * H];
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    bool ok = true;
                    for (int d = -Reach; d <= Reach && ok; d++) ok = f[(y * W + Math.Min(Math.Max(x + d, 0), W - 1)) * 4 + 3] >= 0.999f;
                    a[y * W + x] = ok;
                }
            });
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    bool ok = true;
                    for (int d = -Reach; d <= Reach && ok; d++) ok = a[Math.Min(Math.Max(y + d, 0), H - 1) * W + x];
                    b[y * W + x] = ok;
                }
            });
            return b;
        }

        /// <summary>構造テンソル: 線の向き (tx, ty)、向きのそろい具合 co (0〜1)、変化の強さ en。</summary>
        static void Tensor(float[] f, int stride, int W, int H, float s1, float s2, out float[] tx, out float[] ty, out float[] co, out float[] en)
        {
            int n = W * H;
            float[] a = new float[n], b = new float[n], c = new float[n], ch = new float[n];
            var g1 = Gauss(s1);
            var d1 = Derivative(s1);
            for (int k = 0; k < 3; k++)
            {
                for (int q = 0; q < n; q++) ch[q] = f[q * stride + k];
                var gx = Blur(ch, W, H, d1, g1);
                var gy = Blur(ch, W, H, g1, d1);
                for (int q = 0; q < n; q++)
                {
                    a[q] += gx[q] * gx[q];
                    b[q] += gx[q] * gy[q];
                    c[q] += gy[q] * gy[q];
                }
            }

            var g2 = Gauss(s2);
            a = Blur(a, W, H, g2, g2);
            b = Blur(b, W, H, g2, g2);
            c = Blur(c, W, H, g2, g2);
            float[] ox = new float[n], oy = new float[n], oc = new float[n], oe = new float[n];
            Parallel.For(0, n, q =>
            {
                float d = a[q] - c[q], e = a[q] + c[q];
                double th = 0.5 * Math.Atan2(2 * b[q], d);
                ox[q] = (float)-Math.Sin(th);
                oy[q] = (float)Math.Cos(th);
                oc[q] = Mathf.Sqrt(d * d + 4 * b[q] * b[q]) / (e + 1e-6f);
                oe[q] = e;
            });
            tx = ox;
            ty = oy;
            co = oc;
            en = oe;
        }

        static float[] Gauss(float s)
        {
            int r = Mathf.CeilToInt(4 * s);
            var k = new float[2 * r + 1];
            float sum = 0;
            for (int i = -r; i <= r; i++) sum += k[i + r] = Mathf.Exp(-i * i / (2 * s * s));
            for (int i = 0; i < k.Length; i++) k[i] /= sum;
            return k;
        }

        static float[] Derivative(float s)
        {
            var k = Gauss(s);
            int r = k.Length / 2;
            for (int i = -r; i <= r; i++) k[i + r] *= i / (s * s);
            return k;
        }

        static float[] Blur(float[] f, int W, int H, float[] kx, float[] ky)
        {
            var t = new float[W * H];
            var o = new float[W * H];
            int rx = kx.Length / 2, ry = ky.Length / 2;
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    float s = 0;
                    for (int d = -rx; d <= rx; d++) s += f[y * W + Math.Min(Math.Max(x + d, 0), W - 1)] * kx[d + rx];
                    t[y * W + x] = s;
                }
            });
            Parallel.For(0, H, y =>
            {
                for (int d = -ry; d <= ry; d++)
                {
                    int s = Math.Min(Math.Max(y + d, 0), H - 1) * W, q = y * W;
                    float k = ky[d + ry];
                    for (int x = 0; x < W; x++) o[q + x] += t[s + x] * k;
                }
            });
            return o;
        }
    }
}
