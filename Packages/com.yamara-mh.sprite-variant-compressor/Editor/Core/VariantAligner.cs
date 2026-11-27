using System;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色違いの位置ズレを調べて合わせる。色違いは色が違うので、形 (アルファ) と輪郭 (となりの画素との色の差) で比べる。
    /// 1 枚目に合わせて、2 枚目以降をどれだけ動かせば一番よく重なるかを、縮小した画像で広く探してから元の大きさで詰める。
    /// </summary>
    static class VariantAligner
    {
        /// <summary>輪郭とみなす、となりの画素との差 (0〜255 の各チャンネル)。</summary>
        const int EdgeThreshold = 24;

        /// <summary>
        /// 色違い k を (dx[k], dy[k]) 動かすと 1 枚目と一番よく重なる (k = 0 は 0)。
        /// 動かさないときより 1 割以上よく重なるときだけ動かす。
        /// </summary>
        public static void Detect(Color32[][] src, int w, int h, out int[] dx, out int[] dy)
        {
            int K = src.Length;
            dx = new int[K];
            dy = new int[K];
            if (K < 2 || w < 4 || h < 4) return;

            var feats = new float[K][];
            for (int k = 0; k < K; k++) feats[k] = Features(src[k], w, h);

            // 縮小 (一辺 128 くらい) して広く探す
            int f = Math.Max(1, Math.Min(w, h) / 128);
            int sw = Math.Max(1, w / f), sh = Math.Max(1, h / f);
            var small = new float[K][];
            for (int k = 0; k < K; k++) small[k] = Downsample(feats[k], w, h, f, sw, sh);
            int range = Math.Max(2, (int)Math.Ceiling(Math.Min(w, h) / 8.0 / f)); // 一辺の 1/8 まで

            for (int k = 1; k < K; k++)
            {
                var (cx, cy, _) = Search(small[0], small[k], sw, sh, 0, 0, range);
                var (bx, by, best) = Search(feats[0], feats[k], w, h, cx * f, cy * f, f + 1);
                float zero = Score(feats[0], feats[k], w, h, 0, 0);
                if ((bx != 0 || by != 0) && best < zero * 0.9f)
                {
                    dx[k] = bx;
                    dy[k] = by;
                }
            }
        }

        /// <summary>
        /// 位置を合わせた画像を作る。全部が入るように周りに透明な余白を足すので、大きさが変わることがある。
        /// ox[k], oy[k] は色違い k の元画像の左下が、新しい画像のどこに来るか。
        /// </summary>
        public static Color32[][] Apply(Color32[][] src, int w, int h, int[] dx, int[] dy, out int nw, out int nh, out int[] ox, out int[] oy)
        {
            int K = src.Length;
            int minX = 0, maxX = 0, minY = 0, maxY = 0;
            for (int k = 0; k < K; k++)
            {
                minX = Math.Min(minX, dx[k]); maxX = Math.Max(maxX, dx[k]);
                minY = Math.Min(minY, dy[k]); maxY = Math.Max(maxY, dy[k]);
            }

            nw = w + maxX - minX;
            nh = h + maxY - minY;
            ox = new int[K];
            oy = new int[K];
            var res = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                ox[k] = dx[k] - minX;
                oy[k] = dy[k] - minY;
                var o = res[k] = new Color32[nw * nh];
                var s = src[k];
                for (int y = 0; y < h; y++)
                    Array.Copy(s, y * w, o, (y + oy[k]) * nw + ox[k], w);
            }

            return res;
        }

        /// <summary>画素ごとの特徴: アルファ (0〜1) + 輪郭 (0 / 0.5)。</summary>
        static float[] Features(Color32[] px, int w, int h)
        {
            var r = new float[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    var c = px[i];
                    bool edge = false;
                    if (x + 1 < w) edge |= Diff(c, px[i + 1]);
                    if (y + 1 < h) edge |= Diff(c, px[i + w]);
                    r[i] = c.a / 255f + (edge ? 0.5f : 0f);
                }
            });
            return r;
        }

        static bool Diff(Color32 a, Color32 b)
        {
            // 透明な画素どうしの色は比べない
            if (a.a == 0 && b.a == 0) return false;
            return Math.Abs(a.r - b.r) > EdgeThreshold || Math.Abs(a.g - b.g) > EdgeThreshold ||
                   Math.Abs(a.b - b.b) > EdgeThreshold || Math.Abs(a.a - b.a) > EdgeThreshold;
        }

        static float[] Downsample(float[] f, int w, int h, int s, int sw, int sh)
        {
            if (s == 1) return f;
            var r = new float[sw * sh];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                {
                    float sum = 0;
                    for (int j = 0; j < s; j++)
                        for (int i = 0; i < s; i++)
                            sum += f[(y * s + j) * w + x * s + i];
                    r[y * sw + x] = sum / (s * s);
                }

            return r;
        }

        /// <summary>(cx, cy) の周り ±range で、b を動かして a と一番よく重なる量。</summary>
        static (int x, int y, float score) Search(float[] a, float[] b, int w, int h, int cx, int cy, int range)
        {
            int n = 2 * range + 1;
            var scores = new float[n * n];
            Parallel.For(0, n * n, i => scores[i] = Score(a, b, w, h, cx + i % n - range, cy + i / n - range));
            int best = 0;
            for (int i = 1; i < scores.Length; i++)
            {
                // 同じくらいなら動かす量が小さい方
                int bi = best, ci = i;
                float d = scores[i] - scores[best];
                if (d < -1e-6f || (Math.Abs(d) <= 1e-6f && Dist(ci, n, range, cx, cy) < Dist(bi, n, range, cx, cy))) best = i;
            }

            return (cx + best % n - range, cy + best / n - range, scores[best]);
        }

        static int Dist(int i, int n, int range, int cx, int cy) => Math.Abs(cx + i % n - range) + Math.Abs(cy + i / n - range);

        /// <summary>b を (dx, dy) 動かしたときの a との差の合計 (画像の外は透明)。</summary>
        static float Score(float[] a, float[] b, int w, int h, int dx, int dy)
        {
            double sum = 0;
            for (int y = 0; y < h; y++)
            {
                int by = y - dy;
                bool rowIn = by >= 0 && by < h;
                for (int x = 0; x < w; x++)
                {
                    int bx = x - dx;
                    float vb = rowIn && bx >= 0 && bx < w ? b[by * w + bx] : 0f;
                    sum += Math.Abs(a[y * w + x] - vb);
                }
            }

            // 動かして外に出た b の画素も数える (外へ逃がして差を小さくするのを防ぐ)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx >= 0 && ny >= 0 && nx < w && ny < h) continue;
                    sum += b[y * w + x];
                }

            return (float)sum;
        }
    }
}
