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

        /// <summary>線に沿ったぼかしの幅 (画素)。階段の段の長さ (1 / 傾き) に合わせ、浅い角度ほど広くする。</summary>
        const float SigmaMin = 1.2f, SigmaMax = 2.2f, SigmaPerStep = 0.45f;
        const int Reach = 4;

        /// <summary>残してよいがたつき (Jaggedness)。これより大きい分だけならす (必要な分だけ。まっすぐに見える所までで止める)。</summary>
        internal static float KeepJag = 0.015f;

        /// <summary>目に付くがたつきの大きさ (色の差の RMS、0〜1)。明暗差の小さい線のがたつきは見えないので、ならさない。</summary>
        internal static float Visible = 0.012f;

        /// <summary>
        /// f = 乗算済み RGBA (W × H)。戻り値 = ならした絵。change = 画素ごとの、ならして変わった量 (RGB の差の 2 乗の和)、
        /// weight = ならした割合 (0〜1)。透明な所のまわりは変えない (輪郭が外へ広がらないように)。
        /// </summary>
        internal static float[] Apply(float[] f, int W, int H, out float[] change, out float[] weight)
        {
            int n = W * H;
            Tensor(f, 4, W, H, 1f, 2f, out var tx, out var ty, out var co, out var en);
            var opaque = Opaque(f, W, H);
            // ならす候補: 向きがそろっていて、変化のある所
            var cand = new bool[n];
            for (int q = 0; q < n; q++) cand[q] = co[q] > 0.5f && en[q] > 2e-5f;

            // res = 消える分 (元 − 線に沿ったぼかし)。3 次補間で読むので、斜めの線も線と交わる向きにはほとんどぼけない (縦・横の線とそろう)。
            // resL = 模様の見分け用 (バイリニア・幅 1.5)
            float[] res = new float[n * 3], resL = new float[n * 3];
            Parallel.For(0, H, y =>
            {
                Span<float> cx = stackalloc float[4], cy = stackalloc float[4], s = stackalloc float[3], l = stackalloc float[3];
                for (int x = 0; x < W; x++)
                {
                    int q = y * W + x;
                    if (!cand[q]) continue;
                    float step = 1f / Math.Max(Math.Min(Math.Abs(tx[q]), Math.Abs(ty[q])), 0.12f);
                    float sg = Mathf.Clamp(SigmaPerStep * step, SigmaMin, SigmaMax);
                    float ws = 0, wl = 0;
                    s.Clear();
                    l.Clear();
                    for (int i = -Reach * 2; i <= Reach * 2; i++)
                    {
                        float t = i * 0.5f, w = Mathf.Exp(-t * t / (2 * sg * sg)), w2 = Mathf.Exp(-t * t / (2 * 1.5f * 1.5f));
                        ws += w;
                        wl += w2;
                        float px = x + t * tx[q], py = y + t * ty[q];
                        int xa = Mathf.FloorToInt(px), ya = Mathf.FloorToInt(py);
                        float fx = px - xa, fy = py - ya;
                        CatmullRom(fx, cx);
                        CatmullRom(fy, cy);
                        for (int j = 0; j < 4; j++)
                        {
                            int row = Math.Min(Math.Max(ya + j - 1, 0), H - 1) * W;
                            float by = j == 1 ? 1 - fy : j == 2 ? fy : 0;
                            for (int k = 0; k < 4; k++)
                            {
                                int o = (row + Math.Min(Math.Max(xa + k - 1, 0), W - 1)) * 4;
                                float c = cx[k] * cy[j] * w, b = by * (k == 1 ? 1 - fx : k == 2 ? fx : 0) * w2;
                                s[0] += f[o] * c;
                                s[1] += f[o + 1] * c;
                                s[2] += f[o + 2] * c;
                                if (b == 0) continue;
                                l[0] += f[o] * b;
                                l[1] += f[o + 1] * b;
                                l[2] += f[o + 2] * b;
                            }
                        }
                    }

                    for (int c = 0; c < 3; c++)
                    {
                        res[q * 3 + c] = f[q * 4 + c] - s[c] / ws;
                        resL[q * 3 + c] = f[q * 4 + c] - l[c] / wl;
                    }
                }
            });

            // 消える分が、線と交わる向きの筋にそろっていれば模様 (織り目・ハッチング) とみなして残す。ただし 1 本の線の上に集まっているなら
            // (narrow)、線の角度によって点の並びが筋に見えているだけなので、階段・点線として扱う
            Tensor(resL, 3, W, H, 1f, 1.5f, out var rx, out var ry, out var rc, out _);
            float[] e = new float[n], cross = new float[n];
            for (int q = 0; q < n; q++)
            {
                e[q] = res[q * 3] * res[q * 3] + res[q * 3 + 1] * res[q * 3 + 1] + res[q * 3 + 2] * res[q * 3 + 2];
                float d = rx[q] * tx[q] + ry[q] * ty[q];
                cross[q] = Mathf.Clamp01((rc[q] * (1 - d * d) - 0.1f) / 0.15f);
            }

            Smooth(ref cross, W, H, 1f);
            var narrow = Narrowness(e, W, H);
            var lost = (float[])e.Clone();
            Smooth(ref lost, W, H, 2f);
            var spread = Spread(f, W, H, 2f);
            var outF = (float[])f.Clone();
            var ch = change = new float[n];
            var wo = weight = new float[n];
            Parallel.For(0, n, q =>
            {
                if (!opaque[q] || !cand[q]) return;
                float line = Mathf.Clamp01((narrow[q] - 1.25f) / 0.4f) * (1 - cross[q] * Mathf.Clamp01((2.55f - narrow[q]) / 0.35f));
                float jag = lost[q] / (spread[q] + 3e-4f);
                float w = Mathf.Clamp01((co[q] - 0.5f) / 0.3f) * Mathf.Clamp01((en[q] - 2e-5f) / 6e-5f) * line
                          * Mathf.Clamp01((jag - 0.02f) / 0.02f) * Mathf.Clamp01(Mathf.Sqrt(lost[q] / 3) / Visible - 0.5f);
                if (w <= 0 || jag <= KeepJag) return;
                w *= 1 - Mathf.Sqrt(KeepJag / jag);
                wo[q] = w;
                float s = 0;
                for (int c = 0; c < 3; c++)
                {
                    float d = -res[q * 3 + c] * w;
                    outF[q * 4 + c] = Mathf.Clamp(f[q * 4 + c] + d, 0, f[q * 4 + 3]);
                    s += d * d;
                }

                ch[q] = s;
            });
            return outF;
        }

        static void CatmullRom(float t, Span<float> w)
        {
            float t2 = t * t, t3 = t2 * t;
            w[0] = -0.5f * t3 + t2 - 0.5f * t;
            w[1] = 1.5f * t3 - 2.5f * t2 + 1;
            w[2] = -1.5f * t3 + 2 * t2 + 0.5f * t;
            w[3] = 0.5f * t3 - 0.5f * t2;
        }

        /// <summary>
        /// 値 e (2 乗の量) が 1 本の線の上に集まっている度合い: 狭い範囲の平均 / 広い範囲の平均の、まわり 5 × 5 での最大をならしたもの。
        /// 線の上だけなら 2 以上、面に広がる模様なら 1〜2。
        /// </summary>
        internal static float[] Narrowness(float[] e, int W, int H, float s1 = 1f, float s2 = 2.5f)
        {
            float[] a = Blur(e, W, H, Gauss(s1), Gauss(s1)), b = Blur(e, W, H, Gauss(s2), Gauss(s2));
            for (int q = 0; q < a.Length; q++) a[q] /= b[q] + 1e-6f;
            for (int pass = 0; pass < 2; pass++)
            {
                var src = a;
                var dst = new float[a.Length];
                bool hor = pass == 0;
                Parallel.For(0, H, y =>
                {
                    for (int x = 0; x < W; x++)
                    {
                        float m = 0;
                        for (int d = -2; d <= 2; d++)
                            m = Math.Max(m, src[hor ? y * W + Math.Min(Math.Max(x + d, 0), W - 1) : Math.Min(Math.Max(y + d, 0), H - 1) * W + x]);
                        dst[y * W + x] = m;
                    }
                });
                a = dst;
            }

            Smooth(ref a, W, H, 1.5f);
            return a;
        }

        /// <summary>まわり (幅 s のガウス) の RGB の分散の和。</summary>
        internal static float[] Spread(float[] f, int W, int H, float s)
        {
            int n = W * H;
            var g = Gauss(s);
            float[] v = new float[n], ch = new float[n], sq = new float[n];
            for (int c = 0; c < 3; c++)
            {
                for (int q = 0; q < n; q++) sq[q] = (ch[q] = f[q * 4 + c]) * ch[q];
                var m = Blur(ch, W, H, g, g);
                var m2 = Blur(sq, W, H, g, g);
                for (int q = 0; q < n; q++) v[q] += Math.Max(0, m2[q] - m[q] * m[q]);
            }

            return v;
        }

        internal static void Smooth(ref float[] v, int W, int H, float s) => v = Blur(v, W, H, Gauss(s), Gauss(s));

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
