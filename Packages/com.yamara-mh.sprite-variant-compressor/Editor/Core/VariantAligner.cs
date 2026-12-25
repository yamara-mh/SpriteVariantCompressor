using System;
using System.Threading.Tasks;
using AOT;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色違いの位置ズレを調べて合わせる。色違いは色が違うので、形 (アルファ) と輪郭 (となりの画素との色の差) で比べる。
    /// 1 枚目に合わせて、2 枚目以降をどれだけ動かせば一番よく重なるかを、縮小した画像で広く探してから元の大きさで詰める。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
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

            var feats = new int[K][];
            for (int k = 0; k < K; k++) feats[k] = Features(src[k], w, h);

            // 縮小 (一辺 128 くらい) して広く探す
            int f = Math.Max(1, Math.Min(w, h) / 128);
            int sw = Math.Max(1, w / f), sh = Math.Max(1, h / f);
            var small = new int[K][];
            for (int k = 0; k < K; k++) small[k] = Downsample(feats[k], w, h, f, sw, sh);
            int range = Math.Max(2, (int)Math.Ceiling(Math.Min(w, h) / 8.0 / f)); // 一辺の 1/8 まで

            for (int k = 1; k < K; k++)
            {
                var (cx, cy, _) = Search(small[0], small[k], sw, sh, 0, 0, range);
                var (bx, by, best) = Search(feats[0], feats[k], w, h, cx * f, cy * f, f + 1);
                long zero = Search(feats[0], feats[k], w, h, 0, 0, 0).score;
                if ((bx != 0 || by != 0) && best < zero * 0.9)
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

        /// <summary>画素ごとの特徴: アルファ (0〜255) の 2 倍 + 輪郭 (0 / 255)。差の合計を誤差なく速く足せるように整数で持つ。</summary>
        static int[] Features(Color32[] px, int w, int h)
        {
            var r = new int[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    var c = px[i];
                    bool edge = false;
                    if (x + 1 < w) edge |= Diff(c, px[i + 1]);
                    if (y + 1 < h) edge |= Diff(c, px[i + w]);
                    r[i] = c.a * 2 + (edge ? 255 : 0);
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

        /// <summary>s × s 画素ごとの合計。</summary>
        static int[] Downsample(int[] f, int w, int h, int s, int sw, int sh)
        {
            if (s == 1) return f;
            var r = new int[sw * sh];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                {
                    int sum = 0;
                    for (int j = 0; j < s; j++)
                        for (int i = 0; i < s; i++)
                            sum += f[(y * s + j) * w + x * s + i];
                    r[y * sw + x] = sum;
                }

            return r;
        }

        /// <summary>(cx, cy) の周り ±range で、b を動かして a と一番よく重なる量。</summary>
        static unsafe (int x, int y, long score) Search(int[] a, int[] b, int w, int h, int cx, int cy, int range)
        {
            int n = 2 * range + 1;
            var scores = new long[n * n];
            fixed (int* pa = a, pb = b)
            fixed (long* ps = scores)
            {
                var c = new ScoreCtx { a = pa, b = pb, scores = ps, w = w, h = h, cx = cx, cy = cy, range = range };
                BurstOps.Run(ScoreF, ref c, n * n);
            }

            int best = 0;
            // 同じなら動かす量が小さい方
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] < scores[best] || (scores[i] == scores[best] && Dist(i, n, range, cx, cy) < Dist(best, n, range, cx, cy))) best = i;
            return (cx + best % n - range, cy + best / n - range, scores[best]);
        }

        static int Dist(int i, int n, int range, int cx, int cy) => Math.Abs(cx + i % n - range) + Math.Abs(cy + i / n - range);

        unsafe struct ScoreCtx
        {
            public int* a, b;
            public long* scores;
            public int w, h, cx, cy, range;
        }

        static readonly FunctionPointer<BurstOps.Kernel> ScoreF = CompileScore();
        static unsafe FunctionPointer<BurstOps.Kernel> CompileScore() => BurstOps.Compile(Score);

        /// <summary>b を (dx, dy) 動かしたときの a との差の合計 (画像の外は透明。動かして外に出た b の画素も数える: 外へ逃がして差を小さくするのを防ぐ)。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static unsafe void Score(void* ctx, int i)
        {
            ref var c = ref *(ScoreCtx*)ctx;
            int n = 2 * c.range + 1, w = c.w, h = c.h, dx = c.cx + i % n - c.range, dy = c.cy + i / n - c.range;
            int x0 = math.clamp(dx, 0, w), x1 = math.clamp(w + dx, x0, w); // 重なる範囲 (a の座標)
            long sum = 0;
            for (int y = 0; y < h; y++)
            {
                int* a = c.a + y * w;
                int by = y - dy;
                long row = 0;
                if (by < 0 || by >= h)
                    for (int x = 0; x < w; x++) row += a[x];
                else
                {
                    int* b = c.b + by * w - dx;
                    for (int x = 0; x < x0; x++) row += a[x];
                    for (int x = x0; x < x1; x++) row += math.abs(a[x] - b[x]);
                    for (int x = x1; x < w; x++) row += a[x];
                }

                sum += row;
            }

            for (int y = 0; y < h; y++)
            {
                int* b = c.b + y * w;
                bool rowIn = y + dy >= 0 && y + dy < h;
                int bx0 = rowIn ? math.clamp(-dx, 0, w) : w, bx1 = rowIn ? math.clamp(w - dx, bx0, w) : w;
                for (int x = 0; x < bx0; x++) sum += b[x];
                for (int x = bx1; x < w; x++) sum += b[x];
            }

            c.scores[i] = sum;
        }
    }
}
