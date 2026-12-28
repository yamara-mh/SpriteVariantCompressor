using System;
using System.Collections.Generic;
using UnityEngine;
using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 線対称 (左右対称・上下対称) の対称線を探す。
    /// 画像を縦横 48 ピクセル程度まで縮小し、そこで対称線の候補をすべて調べ、一番一致するものを選ぶ。
    /// 解像度を 2 倍にするたびに、前の答えの周り (±3) だけを調べ直して精度を上げる (元の解像度まで)。
    /// 線の位置は「対称な位置どうしの色の差の 2 乗和 / 両方の色の 2 乗和」が一番小さいところ (全色違いをまとめて比べる)。
    /// 一致度は元の解像度で「どれかの色違いが不透明な画素のうち、対称な位置の画素とすべての色違いで色がほぼ同じ (差 0.08 以下) 割合」。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public static class MirrorDetector
    {
        public enum Axis
        {
            None = 0,
            /// <summary>縦の対称線 (左右対称)。画素 x の相手は A − x (A が奇数 = 対称線は画素の境目、偶数 = 画素 A/2 の中央)。</summary>
            Vertical = 1,
            /// <summary>横の対称線 (上下対称)。画素 y の相手は A − y。</summary>
            Horizontal = 2,
        }

        public struct Result
        {
            public Axis axis;
            public int sum;     // 画素 i の相手 = sum − i (縦なら x、横なら y)
            public float score; // 一致度 (0〜1。1 = 完全に対称): 不透明な画素のうち、相手の画素と色がほぼ同じものの割合

            /// <summary>対称線の位置 (ピクセルの境目を整数とする座標)。</summary>
            public float Line => (sum + 1) * 0.5f;
        }

        public static Result Detect(IList<Color32[]> src, int W, int H)
        {
            var (v, h) = DetectBoth(src, W, H);
            return v.score >= h.score ? v : h;
        }

        /// <summary>縦 (v)・横 (h) の対称線を同時に探す。</summary>
        public static (Result v, Result h) DetectBoth(IList<Color32[]> src, int W, int H)
        {
            Result v = default, h = default;
            System.Threading.Tasks.Parallel.Invoke(() => v = DetectAxis(src, W, H, true), () => h = DetectAxis(src, W, H, false));
            return (v, h);
        }

        /// <summary>乗算済み RGBA を並べた画像 (画素ごとに、色違いの数 × 4)。</summary>
        static float[] Premul(IList<Color32[]> src, int W, int H)
        {
            int K = src.Count, D = 4 * K;
            var full = new float[W * H * D];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var s = src[k];
                for (int i = 0; i < W * H; i++)
                {
                    float a = s[i].a / 255f;
                    int o = i * D + k * 4;
                    full[o] = s[i].r / 255f * a;
                    full[o + 1] = s[i].g / 255f * a;
                    full[o + 2] = s[i].b / 255f * a;
                    full[o + 3] = a;
                }
            });
            return full;
        }

        /// <summary>対称線を sum と決めたときの一致度。</summary>
        internal static float Score(IList<Color32[]> src, int W, int H, int sum, bool vertical)
        {
            int D = 4 * src.Count;
            return MatchRatio(Premul(src, W, H), W, H, D, sum, vertical);
        }

        /// <summary>縦 (vertical = true) または横の対称線を探す。</summary>
        public static Result DetectAxis(IList<Color32[]> src, int W, int H, bool vertical)
        {
            int D = 4 * src.Count;
            var full = Premul(src, W, H);

            // 縮小した画像の列 (levels[0] = 元の解像度)
            var levels = new List<(float[] img, int w, int h)> { (full, W, H) };
            while (Math.Max(levels[levels.Count - 1].w, levels[levels.Count - 1].h) > 48)
            {
                var (img, w, h) = levels[levels.Count - 1];
                int w2 = (w + 1) / 2, h2 = (h + 1) / 2;
                var dst = new float[w2 * h2 * D];
                System.Threading.Tasks.Parallel.For(0, h2, y =>
                {
                    for (int x = 0; x < w2; x++)
                        for (int dy = 0; dy < 2; dy++)
                            for (int dx = 0; dx < 2; dx++)
                            {
                                int sx = Math.Min(w - 1, x * 2 + dx), sy = Math.Min(h - 1, y * 2 + dy);
                                for (int c = 0; c < D; c++) dst[(y * w2 + x) * D + c] += img[(sy * w + sx) * D + c] * 0.25f;
                            }
                });
                levels.Add((dst, w2, h2));
            }

            int top = levels.Count - 1;
            int n0 = vertical ? levels[top].w : levels[top].h;
            int best = -1;
            float bestErr = float.MaxValue;
            // 一番粗い段: 対称線が中央付近 (幅の 15%〜85%) にある候補をすべて調べる
            for (int A = (int)(n0 * 0.3f) - 1; A <= (int)(n0 * 1.7f) - 1; A++)
            {
                float e = Error(levels[top], D, A, vertical);
                if (e < bestErr)
                {
                    bestErr = e;
                    best = A;
                }
            }

            // 解像度を上げながら、前の答えの周りだけを調べ直す
            for (int l = top - 1; l >= 0; l--)
            {
                int center = best * 2 + 1;
                bestErr = float.MaxValue;
                for (int A = center - 3; A <= center + 3; A++)
                {
                    float e = Error(levels[l], D, A, vertical);
                    if (e < bestErr)
                    {
                        bestErr = e;
                        best = A;
                    }
                }
            }

            // 仕上げ: 元の解像度で、答えの周り ±2 を「両方とも画像の中にある組だけ」の差で比べ直す
            // (画像の外を透明として数えると、端まで絵がある画像で 1 画素ずれた線が選ばれることがある)
            {
                int center = best;
                double bestIn = InsideError(full, W, H, D, center, vertical); // 同じなら元の答えのまま
                var near = new[] { center - 1, center + 1, center - 2, center + 2 };
                var errs = new double[near.Length];
                System.Threading.Tasks.Parallel.For(0, near.Length, i => errs[i] = InsideError(full, W, H, D, near[i], vertical));
                for (int i = 0; i < near.Length; i++)
                {
                    int A = near[i];
                    double e = errs[i];
                    if (e < bestIn - 1e-12)
                    {
                        bestIn = e;
                        best = A;
                    }
                }
            }

            return new Result { axis = vertical ? Axis.Vertical : Axis.Horizontal, sum = best, score = MatchRatio(full, W, H, D, best, vertical) };
        }

        /// <summary>対称線 A で、相手も画像の中にある組だけの差の 2 乗和 / 組の数 (組が全体の 3 割未満なら大きな値)。</summary>
        static double InsideError(float[] img, int w, int h, int D, int A, bool vertical)
        {
            var (num, _, n) = Sum(img, w, h, D, A, vertical, true);
            return n < (long)w * h * 0.3 ? double.MaxValue : num / n;
        }

        unsafe struct RowCtx
        {
            public float4* img;
            public double* rows; // 行ごとに、差の 2 乗和・2 乗和・組の数
            public int w, h, K, A, vertical, insideOnly;
        }

        static readonly FunctionPointer<BurstOps.Kernel> RowF = CompileRow();
        static unsafe FunctionPointer<BurstOps.Kernel> CompileRow() => BurstOps.Compile(Row);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static unsafe void Row(void* ctx, int y)
        {
            ref var c = ref *(RowCtx*)ctx;
            double nn = 0, dd = 0;
            int n = 0;
            for (int x = 0; x < c.w; x++)
            {
                int mx = c.vertical != 0 ? c.A - x : x, my = c.vertical != 0 ? y : c.A - y;
                float4* a = c.img + (y * c.w + x) * c.K;
                bool inside = mx >= 0 && mx < c.w && my >= 0 && my < c.h;
                if (!inside && c.insideOnly != 0) continue;
                n++;
                float4* b = c.img + (my * c.w + mx) * c.K;
                float s = 0, t = 0;
                for (int k = 0; k < c.K; k++)
                {
                    float4 u = a[k], v = inside ? b[k] : 0, d = u - v;
                    s += math.dot(d, d);
                    t += math.dot(u, u) + math.dot(v, v);
                }

                nn += s;
                dd += t;
            }

            c.rows[y * 3] = nn;
            c.rows[y * 3 + 1] = dd;
            c.rows[y * 3 + 2] = n;
        }

        static unsafe (double num, double den, long n) Sum(float[] img, int w, int h, int D, int A, bool vertical, bool insideOnly)
        {
            var rows = new double[3 * h];
            fixed (float* pi = img)
            fixed (double* pr = rows)
            {
                var c = new RowCtx { img = (float4*)pi, rows = pr, w = w, h = h, K = D / 4, A = A, vertical = vertical ? 1 : 0, insideOnly = insideOnly ? 1 : 0 };
                BurstOps.Run(RowF, ref c, h);
            }

            double num = 0, den = 0, n = 0;
            for (int y = 0; y < h; y++)
            {
                num += rows[y * 3];
                den += rows[y * 3 + 1];
                n += rows[y * 3 + 2];
            }

            return (num, den, (long)n);
        }

        /// <summary>対称線 A のとき、不透明な画素のうち相手と色がほぼ同じ画素の割合。</summary>
        static float MatchRatio(float[] img, int w, int h, int D, int A, bool vertical)
        {
            const float tol = 0.08f;
            long opaque = 0, match = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * D;
                    bool any = false;
                    for (int c = 3; c < D && !any; c += 4) any = img[o + c] > 0;
                    if (!any) continue;
                    opaque++;
                    int mx = vertical ? A - x : x, my = vertical ? y : A - y;
                    if (mx < 0 || mx >= w || my < 0 || my >= h) continue;
                    int mo = (my * w + mx) * D;
                    bool same = true;
                    for (int c = 0; c < D && same; c++) same = Math.Abs(img[o + c] - img[mo + c]) <= tol;
                    if (same) match++;
                }

            return opaque > 0 ? match / (float)opaque : 0f;
        }

        /// <summary>対称線 A のときの不一致 (0 = 完全に対称、1 = まったく違う)。</summary>
        static float Error((float[] img, int w, int h) lv, int D, int A, bool vertical)
        {
            var (num, den, _) = Sum(lv.img, lv.w, lv.h, D, A, vertical, false);
            return den > 0 ? (float)(num / den) : 1f;
        }
    }
}
