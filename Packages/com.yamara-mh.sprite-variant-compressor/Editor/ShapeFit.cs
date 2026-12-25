using System;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 縮小の仕上げ: 線・模様の「つながり方」を元の絵に合わせる。
    /// 画素ごとの色の差だけを小さくすると、1 画素の線は 2 画素に薄くまたがり、点線・織り目は消えるか、別の並びに化ける。
    /// そこで、1 画素ずつ色の候補 (近くの元の画素の色へ寄せる・まわりとの差を強める / 弱める) を入れて、描くときと同じ補間 (FSR 1 / バイリニア) で
    /// 引き伸ばし、まわりを含めた「見え方の差」が一番小さくなるものを選ぶことをくり返す。見え方の差は、
    /// <list type="bullet">
    /// <item>画素ごとの色の差と、まわり 3 × 3 の平均の色の差</item>
    /// <item>4 つの向き (横・縦・斜め 2 つ) それぞれの、となりとの差の大きさ (まわり 3 × 3 の平均): 線が薄くなる・途切れる・余計な所がつながると増える。
    /// 線の位置が半画素ずれただけなら増えないので、線を 1 画素にはっきり寄せられる</item>
    /// </list>
    /// 色違いは全部同じ候補を選ぶ (インデックスの対応を崩さない)。
    /// </summary>
    internal static unsafe class ShapeFit
    {
        internal static bool Enabled = true;
        /// <summary>Burst が無効だと何分もかかるので使わない (Jobs > Burst > Enable Compilation を切っているとき)。</summary>
        internal static bool Available => Enabled && BurstCompiler.IsEnabled;
        /// <summary>くり返す回数。</summary>
        internal static int Sweeps = 3;
        /// <summary>見え方の差の重み: 画素ごと・平均・向きごとの差の大きさ。</summary>
        internal static float WPixel = 0.6f, WMean = 1f, WEdge = 2f, WExtra = 6f;
        /// <summary>まわりの色の幅 (0〜1) がこれ以下の画素は変えない (平らな所)。</summary>
        internal static float MinRange = 0.06f;

        /// <summary>
        /// 縦・横のまっすぐな線とみなす、線に沿ったばらつき ÷ 線と交わる向きのばらつき の上限 (標準偏差の比。0 = 見分けない)。
        /// 縦・横の線は 2 列のテクセルに同じ割合でまたがるので、1 画素ずつ候補を選ぶと、わずかな色の違い (ディザなど) で寄せる側が入れ替わり、
        /// まっすぐな線にこぶができる。縮小しただけで十分つながっているので、色にわずかなむらのある線は変えない。
        /// </summary>
        internal static float Straight = 0.3f;

        const int Tile = 16;

        [BurstCompile(FloatPrecision.Low, FloatMode.Fast, CompileSynchronously = true)]
        struct Job : IJobParallelFor
        {
            [NativeDisableUnsafePtrRestriction] public float4* small, start; // 色違いごとに nw × nh
            [NativeDisableUnsafePtrRestriction] public float4* src, cur;     // 色違いごとに W × H (元・引き伸ばした今の絵)
            [NativeDisableUnsafePtrRestriction] public float4* sum; // まわり 3 × 3 でならした、平均の差と向きごとの差の大きさの差 (1 画素 = float4 × 4)
            [NativeDisableUnsafePtrRestriction] public byte* last, now; // 前の回・今の回に変えた画素
            [NativeDisableUnsafePtrRestriction] public int* tiles;
            /// <summary>K = 色違いの数、KD = そのうち候補を選ぶのに使う数 (先頭から)。</summary>
            public int nw, nh, W, H, K, KD;
            public bool easu, first;
            public float wPixel, wMean, wEdge, wExtra, minRange, straight;

            /// <summary>元の画素 (px, py) のまわり (沿って ±7・交わって ±2) が、横 (hor) か縦のまっすぐな線・縁か。</summary>
            bool IsStraight(int px, int py, bool hor)
            {
                int n = hor ? W : H, m = hor ? H : W, a = hor ? px : py, b = hor ? py : px;
                float along = 0, sum = 0, sq = 0;
                int rows = 0;
                for (int v = math.max(0, b - 2); v <= math.min(m - 1, b + 2); v++)
                {
                    float s = 0, q = 0;
                    int c = 0;
                    for (int u = math.max(0, a - 7); u <= math.min(n - 1, a + 7); u++)
                    {
                        float l = math.dot(src[hor ? v * W + u : u * W + v].xyz, new float3(0.3f, 0.6f, 0.1f));
                        s += l;
                        q += l * l;
                        c++;
                    }

                    s /= c;
                    along += q / c - s * s;
                    sum += s;
                    sq += s * s;
                    rows++;
                }

                sum /= rows;
                along /= rows;
                // 沿った向きに全く変わらない線は、どの画素も同じ候補を選ぶので、こぶにならない (1 画素の線をはっきりさせる方を採る)
                return along > 3e-5f && along <= straight * straight * (sq / rows - sum * sum);
            }

            static float3 Tone(float3 c)
            {
                // 明るさと、色み 2 つ (明るさの差の方が目立つので、色みは軽く)
                float y = math.dot(c, new float3(0.299f, 0.587f, 0.114f));
                return new float3(y, (c.x - y) * 0.6f, (c.z - y) * 0.5f);
            }

            float4 Draw(float4* s, int x, int y)
            {
                float sx = (x + 0.5f) * nw / W - 0.5f, sy = (y + 0.5f) * nh / H - 0.5f;
                int x0 = (int)math.floor(sx), y0 = (int)math.floor(sy);
                float fx = sx - x0, fy = sy - y0;
                if (easu) return EasuBurst.At(s, nw, nh, x0, y0, fx, fy);
                int xa = math.clamp(x0, 0, nw - 1), xb = math.clamp(x0 + 1, 0, nw - 1), ya = math.clamp(y0, 0, nh - 1) * nw, yb = math.clamp(y0 + 1, 0, nh - 1) * nw;
                return math.lerp(math.lerp(s[ya + xa], s[ya + xb], fx), math.lerp(s[yb + xa], s[yb + xb], fx), fy);
            }

            public void Execute(int ti)
            {
                int t = tiles[ti], tw = (nw + Tile - 1) / Tile;
                int tx0 = t % tw * Tile, ty0 = t / tw * Tile, tx1 = math.min(nw, tx0 + Tile), ty1 = math.min(nh, ty0 + Tile);
                int r = easu ? 2 : 1;
                int mw = (int)math.ceil(2f * r * W / nw) + 6, mh = (int)math.ceil(2f * r * H / nh) + 6;
                // 作業用: 候補を入れて描いた絵・差の変化 (まわり 1〜2 画素込み)
                var ng = stackalloc float4[mw * mh];
                var dt = stackalloc float4[mw * mh * 4];
                var tmp = stackalloc float4[mw * mh * 4];
                var old = stackalloc float4[K];
                var pick = stackalloc float4[K];
                for (int ty = ty0; ty < ty1; ty++)
                    for (int tx = tx0; tx < tx1; tx++)
                    {
                        int o = ty * nw + tx;
                        if (!first)
                        {
                            // 前の回・今の回に近くが変わっていなければ、選び直しても同じ
                            bool moved = false;
                            for (int y = math.max(0, ty - 3); y <= math.min(nh - 1, ty + 3) && !moved; y++)
                                for (int x = math.max(0, tx - 3); x <= math.min(nw - 1, tx + 3); x++) moved |= (last[y * nw + x] | now[y * nw + x]) != 0;
                            if (!moved) continue;
                        }

                        float cx = (tx + 0.5f) * W / nw, cy = (ty + 0.5f) * H / nh;
                        int px = math.min((int)cx, W - 1), py = math.min((int)cy, H - 1);
                        // 近くの元の画素のうち、一番暗い所・明るい所・真ん中
                        int dark = -1, light = -1;
                        float lo = 1e9f, hi = -1e9f, range = 0;
                        for (int y = math.max(0, py - 1); y <= math.min(H - 1, py + 1); y++)
                            for (int x = math.max(0, px - 1); x <= math.min(W - 1, px + 1); x++)
                            {
                                float l = 0;
                                for (int k = 0; k < KD; k++)
                                {
                                    float4 c = src[k * W * H + y * W + x];
                                    l += math.dot(c.xyz, new float3(0.3f, 0.6f, 0.1f));
                                    range = math.max(range, math.cmax(math.abs(c.xyz - src[k * W * H + py * W + px].xyz)));
                                }

                                if (l < lo) (lo, dark) = (l, y * W + x);
                                if (l > hi) (hi, light) = (l, y * W + x);
                            }

                        if (range < minRange) continue;
                        if (straight > 0 && (IsStraight(px, py, true) || IsStraight(px, py, false))) continue;
                        bool any = false;
                        for (int k = 0; k < K; k++)
                        {
                            old[k] = small[k * nw * nh + o];
                            any |= old[k].w > 0.5f;
                        }

                        if (!any) continue;
                        // 影響する画素の範囲
                        int x0 = math.max(0, (int)math.floor((tx - r + 0.5f) * W / nw - 0.5f)), x1 = math.min(W - 1, (int)math.ceil((tx + r + 0.5f) * W / nw - 0.5f));
                        int y0 = math.max(0, (int)math.floor((ty - r + 0.5f) * H / nh - 0.5f)), y1 = math.min(H - 1, (int)math.ceil((ty + r + 0.5f) * H / nh - 0.5f));
                        int gw = x1 - x0 + 1, gh = y1 - y0 + 1;
                        if (gw > mw - 4 || gh > mh - 4) continue;
                        float best = -1e-4f * KD;
                        int won = -1;
                        for (int cand = 0; cand < 9; cand++)
                        {
                            if (cand >= 2 && cand < 4 && light == dark) continue;
                            float e = 0;
                            for (int k = 0; k < KD; k++)
                            {
                                float4* s = small + k * nw * nh;
                                float4 a = old[k];
                                if (a.w <= 0.5f) continue;
                                s[o] = Value(cand, k, o, tx, ty, a, dark, light, py * W + px);
                                for (int y = y0; y <= y1; y++)
                                    for (int x = x0; x <= x1; x++) ng[(y - y0) * gw + x - x0] = Draw(s, x, y);
                                s[o] = a;
                                e += Delta(k, ng, dt, tmp, x0, y0, gw, gh, false);
                            }

                            if (e < best)
                            {
                                best = e;
                                won = cand;
                                for (int k = 0; k < K; k++) pick[k] = Value(cand, k, o, tx, ty, old[k], dark, light, py * W + px);
                            }
                        }

                        if (won < 0) continue;
                        now[o] = 1;
                        for (int k = 0; k < K; k++)
                        {
                            if (old[k].w <= 0.5f) continue;
                            float4* s = small + k * nw * nh;
                            s[o] = pick[k];
                            if (k >= KD) continue;
                            for (int y = y0; y <= y1; y++)
                                for (int x = x0; x <= x1; x++) ng[(y - y0) * gw + x - x0] = Draw(s, x, y);
                            Delta(k, ng, dt, tmp, x0, y0, gw, gh, true);
                        }
                    }
            }

            float4 Value(int cand, int k, int o, int tx, int ty, float4 a, int dark, int light, int mid)
            {
                float4* s = small + k * nw * nh;
                float4* f = src + k * W * H;
                float4 v = a;
                switch (cand)
                {
                    case 0: v = f[dark]; break;
                    case 1: v = math.lerp(a, f[dark], 0.4f); break;
                    case 2: v = f[light]; break;
                    case 3: v = math.lerp(a, f[light], 0.4f); break;
                    case 4: v = f[mid]; break;
                    case 5: v = start[k * nw * nh + o]; break;
                    default:
                        float4 m = 0.25f * (s[ty * nw + math.max(0, tx - 1)] + s[ty * nw + math.min(nw - 1, tx + 1)] + s[math.max(0, ty - 1) * nw + tx] + s[math.min(nh - 1, ty + 1) * nw + tx]);
                        v = a + (a - m) * (cand == 6 ? 0.3f : cand == 7 ? -0.3f : -0.8f);
                        break;
                }

                v.xyz = math.clamp(v.xyz, 0, a.w);
                v.w = a.w;
                return v;
            }

            /// <summary>範囲 (x0, y0, gw × gh) を ng に変えたときの、見え方の差の増減。commit = 今の絵・差に反映する。</summary>
            float Delta(int k, float4* ng, float4* dt, float4* tmp, int x0, int y0, int gw, int gh, bool commit)
            {
                int n = W * H;
                float4* f = src + k * n;
                float4* c = cur + k * n;
                // 1 画素 = 16 個 (float4 × 4): 平均の差 3・向きごとの差の大きさ 3 × 4・空き 1
                // 向きごとの差 (x, y) − (x + dx, y + dy) が変わるのは、左右 1 画素・下 1 画素まで。ならすとさらに 1 画素
                int bw = gw + 4, bh = gh + 3, bx = x0 - 2, by = y0 - 2;
                UnsafeUtility.MemClear(dt, (long)bw * bh * 64);
                float e = 0;
                for (int y = 0; y < gh; y++)
                    for (int x = 0; x < gw; x++)
                    {
                        int q = (y0 + y) * W + x0 + x;
                        float3 b = Tone(c[q].xyz - f[q].xyz), a = Tone(ng[y * gw + x].xyz - f[q].xyz);
                        e += wPixel * (math.lengthsq(a) - math.lengthsq(b));
                        *(float3*)(dt + ((y + 2) * bw + x + 2) * 4) = a - b;
                    }

                for (int y = -1; y < gh; y++)
                    for (int x = -1; x <= gw; x++)
                    {
                        int ax = x0 + x, ay = y0 + y;
                        if (ax < 0 || ay < 0 || ax >= W || ay >= H) continue;
                        bool ina = x >= 0 && x < gw && y >= 0;
                        float3 ca = c[ay * W + ax].xyz, na = ina ? ng[y * gw + x].xyz : ca;
                        float* o = (float*)(dt + ((y + 2) * bw + x + 2) * 4);
                        for (int d = 0; d < 4; d++)
                        {
                            int ex = x + (d == 1 ? 0 : d == 3 ? -1 : 1), ey = y + (d == 0 ? 0 : 1);
                            bool inb = ex >= 0 && ex < gw && ey >= 0 && ey < gh;
                            if (!ina && !inb) continue;
                            int bx2 = x0 + ex, by2 = y0 + ey;
                            if (bx2 < 0 || bx2 >= W || by2 >= H) continue;
                            float3 cb = c[by2 * W + bx2].xyz, nb = inb ? ng[ey * gw + ex].xyz : cb;
                            *(float3*)(o + 3 + d * 3) = math.abs(Tone(na - nb)) - math.abs(Tone(ca - cb));
                        }
                    }

                // まわり 3 × 3 (1 2 1) でならした差の変化: 横、縦の順
                for (int y = 1; y < bh; y++)
                    for (int x = 0; x < bw; x++)
                    {
                        float4* p = dt + (y * bw + x) * 4, t = tmp + (y * bw + x) * 4;
                        for (int i = 0; i < 4; i++)
                        {
                            float4 v = p[i] * 0.5f;
                            if (x > 0) v += p[i - 4] * 0.25f;
                            if (x + 1 < bw) v += p[i + 4] * 0.25f;
                            t[i] = v;
                        }
                    }

                float4 w0 = new float4(wMean, wMean, wMean, wEdge), w1 = wEdge, w2 = new float4(wEdge, 0.5f * wEdge, 0.5f * wEdge, 0.5f * wEdge), w3 = new float4(0.5f * wEdge, 0.5f * wEdge, 0.5f * wEdge, 0);
                // 元に無い変化 (正) は、足りない変化 (負) より目に付くので重く数える
                float4 u0 = new float4(wMean, wMean, wMean, wEdge * wExtra), u1 = w1 * wExtra, u2 = w2 * wExtra, u3 = w3 * wExtra;
                for (int y = 0; y < bh; y++)
                {
                    int ay = by + y;
                    if (ay < 0 || ay >= H) continue;
                    float4 row = 0;
                    for (int x = math.max(0, -bx); x < math.min(bw, W - bx); x++)
                    {
                        float4* t = tmp + (y * bw + x) * 4, g = sum + (k * (long)n + ay * W + bx + x) * 4;
                        float4 a0 = 0, a1 = 0, a2 = 0, a3 = 0;
                        if (y > 0) (a0, a1, a2, a3) = (t[0] * 0.5f, t[1] * 0.5f, t[2] * 0.5f, t[3] * 0.5f);
                        if (y > 1)
                        {
                            float4* q = t - bw * 4;
                            a0 += q[0] * 0.25f; a1 += q[1] * 0.25f; a2 += q[2] * 0.25f; a3 += q[3] * 0.25f;
                        }

                        if (y + 1 < bh)
                        {
                            float4* q = t + bw * 4;
                            a0 += q[0] * 0.25f; a1 += q[1] * 0.25f; a2 += q[2] * 0.25f; a3 += q[3] * 0.25f;
                        }

                        float4 b0 = g[0], b1 = g[1], b2 = g[2], b3 = g[3];
                        a0 += b0; a1 += b1; a2 += b2; a3 += b3;
                        if (commit)
                        {
                            g[0] = a0; g[1] = a1; g[2] = a2; g[3] = a3;
                            continue;
                        }

                        row += a0 * a0 * math.select(w0, u0, a0 > 0f) - b0 * b0 * math.select(w0, u0, b0 > 0f)
                               + a1 * a1 * math.select(w1, u1, a1 > 0f) - b1 * b1 * math.select(w1, u1, b1 > 0f)
                               + a2 * a2 * math.select(w2, u2, a2 > 0f) - b2 * b2 * math.select(w2, u2, b2 > 0f)
                               + a3 * a3 * math.select(w3, u3, a3 > 0f) - b3 * b3 * math.select(w3, u3, b3 > 0f);
                    }

                    e += math.csum(row);
                }

                if (commit)
                    for (int y = 0; y < gh; y++)
                        for (int x = 0; x < gw; x++) c[(y0 + y) * W + x0 + x] = ng[y * gw + x];
                return e;
            }
        }

        /// <summary>差の初期値 (今の絵を描いて、平均の差・向きごとの差の大きさの平均の差を求める)。</summary>
        [BurstCompile(FloatPrecision.Low, FloatMode.Fast, CompileSynchronously = true)]
        struct InitJob : IJobParallelFor
        {
            [NativeDisableUnsafePtrRestriction] public float4* src, cur;
            [NativeDisableUnsafePtrRestriction] public float4* sum;
            public int W, H;

            static float3 Tone(float3 c)
            {
                float y = math.dot(c, new float3(0.299f, 0.587f, 0.114f));
                return new float3(y, (c.x - y) * 0.6f, (c.z - y) * 0.5f);
            }

            public void Execute(int row)
            {
                int k = row / H, y = row % H, n = W * H;
                float4* f = src + k * n;
                float4* c = cur + k * n;
                var g = stackalloc float3[4];
                for (int x = 0; x < W; x++)
                {
                    float3 m = 0;
                    for (int d = 0; d < 4; d++) g[d] = 0;
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                        {
                            int ax = x + i, ay = y + j;
                            if (ax < 0 || ay < 0 || ax >= W || ay >= H) continue;
                            float w = (j == 0 ? 0.5f : 0.25f) * (i == 0 ? 0.5f : 0.25f);
                            int q = ay * W + ax;
                            m += Tone(c[q].xyz - f[q].xyz) * w;
                            for (int d = 0; d < 4; d++)
                            {
                                int bx = ax + (d == 1 ? 0 : d == 3 ? -1 : 1), by = ay + (d == 0 ? 0 : 1);
                                if (bx < 0 || bx >= W || by >= H) continue;
                                int p = by * W + bx;
                                g[d] += w * (math.abs(Tone(c[q].xyz - c[p].xyz)) - math.abs(Tone(f[q].xyz - f[p].xyz)));
                            }
                        }

                    float* o = (float*)(sum + (k * (long)n + y * W + x) * 4);
                    *(float3*)o = m;
                    for (int d = 0; d < 4; d++) *(float3*)(o + 3 + d * 3) = g[d];
                    o[15] = 0;
                }
            }
        }

        /// <summary>small (色違いごと、乗算済み RGBA、nw × nh) を、src (元の大きさ) に見え方が近くなるように直す。</summary>
        internal static void Apply(float[][] small, float[][] src, int W, int H, int nw, int nh, bool easu)
        {
            // 候補を選ぶのに使う色違いは 3 枚まで (大きな絵では減らす)。選んだ候補は全部の色違いに同じように使う
            int K = small.Length, n = W * H, m = nw * nh, KD = Math.Max(1, Math.Min(Math.Min(K, 3), 8000000 / Math.Max(1, n)));
            const Unity.Collections.Allocator Al = Unity.Collections.Allocator.Persistent;
            void* New(long bytes) => UnsafeUtility.Malloc(bytes, 64, Al);
            float4* s = (float4*)New((long)m * K * 16), st = (float4*)New((long)m * K * 16), f = (float4*)New((long)n * K * 16), c = (float4*)New((long)n * KD * 16);
            float4* sum = (float4*)New((long)n * KD * 64);
            byte* last = (byte*)New(m), now = (byte*)New(m);
            try
            {
                for (int k = 0; k < K; k++)
                {
                    fixed (float* p = small[k]) UnsafeUtility.MemCpy(s + (long)k * m, p, (long)m * 16);
                    fixed (float* p = src[k]) UnsafeUtility.MemCpy(f + (long)k * n, p, (long)n * 16);
                    if (k >= KD) continue;
                    var up = easu ? EasuBurst.Stretch(small[k], nw, nh, W, H) : Downscaler.Bilinear(small[k], nw, nh, W, H);
                    fixed (float* p = up) UnsafeUtility.MemCpy(c + (long)k * n, p, (long)n * 16);
                }

                UnsafeUtility.MemCpy(st, s, (long)m * K * 16);
                new InitJob { src = f, cur = c, sum = sum, W = W, H = H }.Schedule(H * KD, 8).Complete();
                int tw = (nw + Tile - 1) / Tile, th = (nh + Tile - 1) / Tile;
                var tiles = new int[tw * th];
                UnsafeUtility.MemClear(now, m);
                for (int it = 0; it < Sweeps; it++)
                {
                    byte* swap = last;
                    last = now;
                    now = swap;
                    UnsafeUtility.MemClear(now, m);
                    for (int phase = 0; phase < 4; phase++) // となりのタイルは同時に変えない
                    {
                        int cnt = 0;
                        for (int y = phase >> 1; y < th; y += 2)
                            for (int x = phase & 1; x < tw; x += 2) tiles[cnt++] = y * tw + x;
                        fixed (int* tp = tiles)
                            new Job
                            {
                                small = s, start = st, src = f, cur = c, sum = sum, tiles = tp, last = last, now = now, nw = nw, nh = nh, W = W, H = H, K = K, KD = KD,
                                easu = easu, first = it == 0, wPixel = WPixel, wMean = WMean, wEdge = WEdge, wExtra = WExtra, minRange = MinRange, straight = Straight,
                            }.Schedule(cnt, 1).Complete();
                    }
                }

                for (int k = 0; k < K; k++)
                    fixed (float* p = small[k]) UnsafeUtility.MemCpy(p, s + (long)k * m, (long)m * 16);
            }
            finally
            {
                foreach (var p in new[] { (IntPtr)s, (IntPtr)st, (IntPtr)f, (IntPtr)c, (IntPtr)sum, (IntPtr)last, (IntPtr)now }) UnsafeUtility.Free((void*)p, Al);
            }
        }
    }
}
