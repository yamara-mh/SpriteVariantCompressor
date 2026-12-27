using System.Collections.Generic;
using AOT;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 大きなグラデーションの一部かどうかを見分ける (画像の最適加工: 似た色をならす・平らな所を 1 色にそろえる)。
    /// 8 ビットの画像のゆるいグラデーションは、まわり 3 × 3 だけを見ると「平らな所に、ときどき 1 段の差がある」だけなので、
    /// 平らな所のノイズと区別できない。画素から、となりとの差の小さい画素だけをたどって広い範囲を集め (輪郭・線の向こうは混ぜない)、
    /// 色 (L*a*b*) に傾いた平面をあてはめて、色の変化の大半が一方向への変化で説明できればグラデーションとみなす
    /// (ノイズは向きがそろわないので、平面では説明できない)。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class GradientBurst
    {
        /// <summary>見分けるときに集める範囲 (上下左右の画素数) と、ならすときの範囲。</summary>
        const int FindRadius = 9, SmoothRadius = 4;
        /// <summary>となりの画素とつながっているとみなす色の差 (ΔE)。</summary>
        const float FlatLink = 1.5f;
        /// <summary>グラデーションとみなす、範囲の端から端までの色の変化 (ΔE)、平面で説明できる変化の割合、集まった画素の数の下限。</summary>
        const float MinRange = 0.4f, MinFit = 0.6f;
        const int MinFind = 40, MinSmooth = 12;
        /// <summary>グラデーションを見分けるか (false = 見分けず、どこも同じように加工する。比べるとき用)。</summary>
        internal static bool Enabled = true;

        struct Ctx
        {
            public float3* lab, rgb, res; // 画素 × 色違い
            public byte* link;            // 1 = 右、2 = 上の画素とつながる、4 = 全部の色違いで不透明
            public bool* found, done;
            public int w, h, K, radius;
            public float tolerance;
        }

        static readonly FunctionPointer<BurstOps.Kernel> LinkF = BurstOps.Compile(LinkRow), FindF = BurstOps.Compile(FindRow), SmoothF = BurstOps.Compile(SmoothRow);

        static void Fill(Color32[][] src, int n, float3[] lab, float3[] rgb, byte[] link)
        {
            int K = src.Length;
            for (int i = 0; i < n; i++) link[i] = 4;
            for (int k = 0; k < K; k++)
            {
                var l = BurstOps.Lab(src[k]);
                var px = src[k];
                for (int i = 0; i < n; i++)
                {
                    lab[i * K + k] = new float3(l[i * 3], l[i * 3 + 1], l[i * 3 + 2]);
                    if (rgb != null) rgb[i * K + k] = new float3(px[i].r, px[i].g, px[i].b);
                    if (px[i].a < 250) link[i] = 0;
                }
            }
        }

        /// <summary>大きなグラデーションの一部の画素。</summary>
        internal static bool[] Find(Color32[][] src, int w, int h, float link = FlatLink) => Run(src, w, h, link, 0, out _);

        /// <summary>
        /// 大きなグラデーションの一部の画素を、グラデーションの傾きを保ったままならした色 (0〜255、画素 × 色違い)。
        /// done = ならした画素。まわりに平面から tolerance (ΔE) を超えて外れる画素がある所 (線・模様) はならさない。
        /// </summary>
        internal static float3[] Smooth(Color32[][] src, int w, int h, float tolerance, out bool[] done)
        {
            Run(src, w, h, math.clamp(tolerance / 2, 1f, 2f), tolerance, out var r);
            done = r.done;
            return r.color;
        }

        static bool[] Run(Color32[][] src, int w, int h, float linkDE, float tolerance, out (float3[] color, bool[] done) smooth)
        {
            int K = src.Length, n = w * h;
            bool wantSmooth = tolerance > 0;
            var lab = new float3[n * K];
            var rgb = wantSmooth ? new float3[n * K] : null;
            var res = wantSmooth ? new float3[n * K] : null;
            var link = new byte[n];
            bool[] found = new bool[n], done = new bool[n];
            smooth = (res, done);
            if (!Enabled) return found;
            Fill(src, n, lab, rgb, link);
            fixed (float3* pl = lab, pr = rgb, ps = res)
            fixed (byte* pk = link)
            fixed (bool* pf = found, pd = done)
            {
                var c = new Ctx { lab = pl, rgb = pr, res = ps, link = pk, found = pf, done = pd, w = w, h = h, K = K, tolerance = linkDE };
                BurstOps.Run(LinkF, ref c, h);
                c.radius = FindRadius;
                BurstOps.Run(FindF, ref c, h);
                if (wantSmooth)
                {
                    c.radius = SmoothRadius;
                    c.tolerance = tolerance;
                    BurstOps.Run(SmoothF, ref c, h);
                }
            }

            return found;
        }

        /// <summary>自分の印だけを書く (となりの行の不透明の印は、書き換わらないので同時に読んでよい)。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void LinkRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            float t2 = c.tolerance * c.tolerance;
            for (int x = 0; x < c.w; x++)
            {
                int p = y * c.w + x;
                if ((c.link[p] & 4) == 0) continue;
                byte bits = 4;
                for (int dir = 0; dir < 2; dir++)
                {
                    if (dir == 0 ? x + 1 >= c.w : y + 1 >= c.h) continue;
                    int q = dir == 0 ? p + 1 : p + c.w;
                    if ((c.link[q] & 4) == 0) continue;
                    float d = 0;
                    for (int k = 0; k < c.K; k++) d = math.max(d, math.distancesq(c.lab[p * c.K + k], c.lab[q * c.K + k]));
                    if (d <= t2) bits |= (byte)(1 << dir);
                }

                c.link[p] = bits;
            }
        }

        /// <summary>画素 (x, y) からつながる、上下左右 radius までの画素を list に集める。戻り値 = 数。</summary>
        static int Gather(ref Ctx c, int x, int y, int2* list, byte* seen)
        {
            int r = c.radius, side = 2 * r + 1, m = 0;
            for (int i = 0; i < side * side; i++) seen[i] = 0;
            seen[r * side + r] = 1;
            list[m++] = 0;
            for (int i = 0; i < m; i++)
            {
                int2 o = list[i];
                int px = x + o.x, py = y + o.y, p = py * c.w + px;
                for (int dir = 0; dir < 4; dir++)
                {
                    int2 d = dir == 0 ? new int2(1, 0) : dir == 1 ? new int2(0, 1) : dir == 2 ? new int2(-1, 0) : new int2(0, -1), q = o + d;
                    if (math.abs(q.x) > r || math.abs(q.y) > r) continue;
                    int qx = px + d.x, qy = py + d.y;
                    if (qx < 0 || qy < 0 || qx >= c.w || qy >= c.h) continue;
                    int bit = 1 << (dir & 1);
                    if ((c.link[dir < 2 ? p : qy * c.w + qx] & bit) == 0) continue;
                    int s = (q.y + r) * side + q.x + r;
                    if (seen[s] != 0) continue;
                    seen[s] = 1;
                    list[m++] = q;
                }
            }

            return m;
        }

        /// <summary>集めた画素の位置の平均と、平面のあてはめに使う逆行列。</summary>
        static void Layout(int2* list, int m, out float2 mid, out float3 inv, out float3 cov)
        {
            mid = 0;
            for (int i = 0; i < m; i++) mid += list[i];
            mid /= m;
            cov = 0;
            for (int i = 0; i < m; i++)
            {
                float2 d = list[i] - mid;
                cov += new float3(d.x * d.x, d.x * d.y, d.y * d.y);
            }

            float ridge = 0.02f * m; // 1 列に並んだ画素だけのとき、横の傾きが暴れないように
            float a = cov.x + ridge, b = cov.y, e = cov.z + ridge, det = a * e - b * b;
            inv = new float3(e, -b, a) / det;
        }

        static void Plane(float3* v, int K, int k, int p, int w, int2* list, int m, float2 mid, float3 inv, out float3 mean, out float3 gx, out float3 gy)
        {
            mean = 0;
            for (int i = 0; i < m; i++) mean += v[(p + list[i].y * w + list[i].x) * K + k];
            mean /= m;
            float3 sx = 0, sy = 0;
            for (int i = 0; i < m; i++)
            {
                float2 d = list[i] - mid;
                float3 r = v[(p + list[i].y * w + list[i].x) * K + k] - mean;
                sx += r * d.x;
                sy += r * d.y;
            }

            gx = sx * inv.x + sy * inv.y;
            gy = sx * inv.y + sy * inv.z;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void FindRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            int side = 2 * c.radius + 1;
            var list = stackalloc int2[side * side];
            var seen = stackalloc byte[side * side];
            for (int x = 0; x < c.w; x++)
            {
                int p = y * c.w + x;
                if ((c.link[p] & 4) == 0) continue;
                int m = Gather(ref c, x, y, list, seen);
                if (m < MinFind) continue;
                Layout(list, m, out float2 mid, out float3 inv, out float3 cov);
                for (int k = 0; k < c.K && !c.found[p]; k++)
                {
                    Plane(c.lab, c.K, k, p, c.w, list, m, mid, inv, out float3 mean, out float3 gx, out float3 gy);
                    // 平面で説明できる変化 (2 乗和) と、全部の変化
                    float fit = math.dot(gx, gx) * cov.x + 2 * math.dot(gx, gy) * cov.y + math.dot(gy, gy) * cov.z, all = 0;
                    if (fit * 12 < MinRange * MinRange * m) continue; // 一様に変わるとき、端から端まで = 標準偏差 × √12
                    for (int i = 0; i < m; i++) all += math.distancesq(c.lab[(p + list[i].y * c.w + list[i].x) * c.K + k], mean);
                    c.found[p] = fit >= MinFit * all;
                }
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void SmoothRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            int side = 2 * c.radius + 1;
            var list = stackalloc int2[side * side];
            var seen = stackalloc byte[side * side];
            float t2 = c.tolerance * c.tolerance;
            for (int x = 0; x < c.w; x++)
            {
                int p = y * c.w + x;
                if (!c.found[p]) continue;
                int m = Gather(ref c, x, y, list, seen);
                if (m < MinSmooth) continue;
                Layout(list, m, out float2 mid, out float3 inv, out _);
                bool ok = true;
                for (int k = 0; k < c.K && ok; k++)
                {
                    Plane(c.lab, c.K, k, p, c.w, list, m, mid, inv, out float3 mean, out float3 gx, out float3 gy);
                    for (int i = 0; i < m && ok; i++)
                    {
                        float2 d = list[i] - mid;
                        ok = math.distancesq(c.lab[(p + list[i].y * c.w + list[i].x) * c.K + k], mean + gx * d.x + gy * d.y) <= t2;
                    }
                }

                if (!ok) continue;
                for (int k = 0; k < c.K; k++)
                {
                    Plane(c.rgb, c.K, k, p, c.w, list, m, mid, inv, out float3 mean, out float3 gx, out float3 gy);
                    c.res[p * c.K + k] = math.clamp(mean - gx * mid.x - gy * mid.y, 0, 255);
                }

                c.done[p] = true;
            }
        }
    }
}
