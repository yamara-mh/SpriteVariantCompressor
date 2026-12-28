using System;
using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>並べ方 (ブロックの境目) の候補を調べるときの、重い計算の Burst 版。計算の中身は DiceLayout の説明どおり。</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class DiceBurst
    {
        /// <summary>縮小して引き伸ばす 1 軸分 (DiceLayout.FitAxis)。</summary>
        internal struct Axis
        {
            public int n, m;
            public int* j0, lo, hi;
            public float* f, wt; // wt = 画素ごとの重み (辺のキワほど大きい)
            public double* sub, cp, den;
        }

        internal struct FitCtx
        {
            public Axis ax, ay;
            public float* f, tex, lut;
            public double* work; // ((ch + 縦に受け持つ行の数) * NX + max(NX, NY)) * 4
            public int w, h, x0, y0;
            public double lambda;
            // 誤差 (dx が int.MinValue ならテクセルだけ求める)
            public int dx, dy, t;
            public float maxErr, maxLimit, opposite, alphaDE;
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> FitF = BurstOps.Compile(Fit), VisF = BurstOps.Compile(VisRow), PairF = BurstOps.Compile(Pair), RingF = BurstOps.Compile(Ring), NearF = BurstOps.Compile(Near), LabF = BurstOps.Compile(LabRow);

        static void Solve(in Axis a, double4* d)
        {
            int N = a.m + 2;
            d[0] /= a.den[0];
            for (int k = 1; k < N; k++) d[k] = (d[k] - a.sub[k] * d[k - 1]) / a.den[k];
            for (int k = N - 2; k >= 0; k--) d[k] -= a.cp[k] * d[k + 1];
        }

        /// <summary>DiceLayout.FitTexels と、続けて CrossFitMax の 1 色違い分。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Fit(void* ctx, int _)
        {
            ref var c = ref *(FitCtx*)ctx;
            int cw = c.ax.n, ch = c.ay.n, NX = c.ax.m + 2, NY = c.ay.m + 2;
            // 4 チャンネルをまとめて計算する。sums = 行ごとの、テクセルが受け持つ範囲の和
            int yFrom = c.ay.lo[0], yTo = c.ay.hi[NY - 1];
            double4* row = (double4*)c.work, sums = row + ch * NX, d = sums + (yTo - yFrom) * NX;
            var f4 = (float4*)c.f;
            for (int y = yFrom; y < yTo; y++)
            {
                float4* src = f4 + math.clamp(c.y0 + y, 0, c.h - 1) * c.w;
                double4* rs = sums + (y - yFrom) * NX;
                for (int k = 0; k < NX; k++)
                {
                    double4 sum = 0;
                    for (int x = c.ax.lo[k]; x < c.ax.hi[k]; x++) sum += src[math.clamp(c.x0 + x, 0, c.w - 1)];
                    rs[k] = sum;
                }
            }

            for (int y = 0; y < ch; y++)
            {
                float4* src = f4 + (c.y0 + y) * c.w + c.x0;
                double4* rs = sums + (y - yFrom) * NX;
                for (int k = 0; k < NX; k++) d[k] = c.lambda * rs[k] / (c.ax.hi[k] - c.ax.lo[k]);
                for (int x = 0; x < cw; x++)
                {
                    double4 v = src[x];
                    int k = c.ax.j0[x] + 1;
                    v *= c.ax.wt[x];
                    d[k] += (1 - c.ax.f[x]) * v;
                    d[k + 1] += c.ax.f[x] * v;
                }

                Solve(c.ax, d);
                for (int k = 0; k < NX; k++) row[y * NX + k] = d[k];
            }

            for (int k = 0; k < NX; k++)
            {
                for (int l = 0; l < NY; l++)
                {
                    double4 sum = 0;
                    for (int y = c.ay.lo[l]; y < c.ay.hi[l]; y++) sum += sums[(y - yFrom) * NX + k];
                    d[l] = c.lambda * sum / ((c.ay.hi[l] - c.ay.lo[l]) * (c.ax.hi[k] - c.ax.lo[k]));
                }

                for (int y = 0; y < ch; y++)
                {
                    double4 v = row[y * NX + k];
                    int l = c.ay.j0[y] + 1;
                    v *= c.ay.wt[y];
                    d[l] += (1 - c.ay.f[y]) * v;
                    d[l + 1] += c.ay.f[y] * v;
                }

                Solve(c.ay, d);
                for (int l = 0; l < NY; l++) ((float4*)c.tex)[l * NX + k] = (float4)d[l];
            }

            // 乗算済みとして正しい値に (0 ≤ RGB ≤ A ≤ 1)
            var tex = (float4*)c.tex;
            for (int q = 0; q < NX * NY; q++)
            {
                float a = math.saturate(tex[q].w);
                tex[q] = new float4(math.clamp(tex[q].xyz, 0, a), a);
            }

            if (c.dx == int.MinValue) return;
            for (int j = 0; j < ch; j++)
                for (int i = 0; i < cw; i++)
                {
                    SpriteVariantBuilder.DiceLayout.Xf(c.t, cw, ch, i, j, out int si, out int sj);
                    float fx = c.ax.f[si], fy = c.ay.f[sj];
                    float4* a = tex + (c.ay.j0[sj] + 1) * NX + c.ax.j0[si] + 1;
                    float4 r = (a[0] * (1 - fx) + a[1] * fx) * (1 - fy) + (a[NX] * (1 - fx) + a[NX + 1] * fx) * fy;
                    float4 o = f4[(c.dy + j) * c.w + c.dx + i];
                    if (o.w <= 0 && r.w < 0.75f / 255f) continue;
                    float dmax = math.cmax(math.abs(r - o));
                    // 差は ΔE (チャンネルの差 1/255 で ΔE は 2 未満なので、それで今の最大を超えない画素は計算しない)
                    if (dmax <= 0.1f && dmax * 255f * 4f <= c.maxErr) continue;
                    float de = DE(r, o, c.lut, c.alphaDE);
                    // 全く違う色になる画素が 1 つでもあれば採用しない
                    if (dmax > 0.1f && de > c.opposite)
                    {
                        c.maxErr = float.MaxValue;
                        return;
                    }

                    if (de > c.maxErr)
                    {
                        c.maxErr = de;
                        if (de > c.maxLimit) return;
                    }
                }
        }

        static float Lin(float c, float* lut)
        {
            if (c <= 0) return 0;
            if (c >= 1) return 1;
            float x = c * 4096f;
            int i = (int)x;
            return lut[i] + (lut[i + 1] - lut[i]) * (x - i);
        }

        static float3 Lab(float3 c, float* lut)
        {
            float r = Lin(c.x, lut), g = Lin(c.y, lut), b = Lin(c.z, lut);
            var t = new float3((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f, 0.2126f * r + 0.7152f * g + 0.0722f * b, (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f);
            t = math.select((24389f / 27f * t + 16f) / 116f, math.pow(math.max(t, 1e-9f), 1f / 3f), t > 216f / 24389f);
            return new float3(116 * t.y - 16, 500 * (t.x - t.y), 200 * (t.y - t.z));
        }

        /// <summary>DiceLayout.PremulDE。</summary>
        internal static float DE(float4 a, float4 b, float* lut, float alphaDE)
        {
            float da = (a.w - b.w) * alphaDE;
            if (a.w <= 1e-4f || b.w <= 1e-4f) return math.abs(da);
            float am = (a.w + b.w) * 0.5f;
            return math.sqrt(math.lengthsq(Lab(a.xyz / a.w, lut) - Lab(b.xyz / b.w, lut)) * am * am + da * da);
        }

        // ------------------------------------------------------------------ 反転して重ねた差の目立ち度
        internal struct VisCtx
        {
            public float4* lab;
            public float* con, vis, raw, far; // vis・raw・far = これまでの色違いとの最大 (far = 位置のずれでは説明できない分だけの目立ち度)
            public int w, h, A, ox, R, vertical;
            public float alphaDE, keep, maskDE, seamKeep, seamMaskDE;
        }

        internal static float LabDE(float4 a, float4 b, float alphaDE)
        {
            float da = (a.w - b.w) * alphaDE, am = (a.w + b.w) * 0.5f;
            float e = da * da;
            if (a.w > 1e-4f && b.w > 1e-4f) e += math.lengthsq(a.xyz - b.xyz) * am * am;
            return math.sqrt(e);
        }

        /// <summary>DiceLayout.Visibility (半径 R) と SeamVisibility (半径 1) を、反転した相手との間で 1 行分。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void VisRow(void* ctx, int y)
        {
            ref var c = ref *(VisCtx*)ctx;
            for (int x = 0; x < c.w; x++)
            {
                int q = y * c.w + x, sx = c.vertical != 0 ? x : c.A - x + c.ox, sy = c.vertical != 0 ? c.A - y : y;
                float4 l = c.lab[q];
                bool inside = sx >= 0 && sy >= 0 && sx < c.w && sy < c.h;
                float outDE = l.w * c.alphaDE;
                float d0 = inside ? LabDE(l, c.lab[sy * c.w + sx], c.alphaDE) : outDE;
                if (d0 <= 0) continue;
                float near = d0, wide = d0;
                float4 lo = inside ? c.lab[sy * c.w + sx] : float4.zero, hi = lo; // 相手のまわりの値の範囲。線・輪郭のずれで出る中間色はこの中に入る
                for (int oy = -c.R; oy <= c.R; oy++)
                    for (int ox = -c.R; ox <= c.R; ox++)
                    {
                        if (ox == 0 && oy == 0) continue;
                        int nx = sx + ox, ny = sy + oy;
                        float4 o = nx < 0 || ny < 0 || nx >= c.w || ny >= c.h ? float4.zero : c.lab[ny * c.w + nx];
                        float d = LabDE(l, o, c.alphaDE);
                        lo = math.min(lo, o);
                        hi = math.max(hi, o);
                        wide = math.min(wide, d);
                        if (math.abs(ox) <= 1 && math.abs(oy) <= 1) near = math.min(near, d);
                    }

                c.vis[q] = math.max(c.vis[q], (wide + c.keep * (d0 - wide)) / (1f + c.con[q] / c.maskDE));
                c.far[q] = math.max(c.far[q], LabDE(l, math.clamp(l, lo, hi), c.alphaDE) / (1f + c.con[q] / c.maskDE));
                c.raw[q] = math.max(c.raw[q], (near + c.seamKeep * (d0 - near)) / (1f + c.con[q] / c.seamMaskDE));
            }
        }

        // ------------------------------------------------------------------ ブロックどうしの差
        internal struct PairCtx
        {
            public float4* a, b; // 比べる絵と、3x3 でぼかしたもの (無ければ null)。Ring では a だけ
            public float* invW2;
            public int w, h, B, dx, dy, sx, sy, t;
            public float shift;
            public double bound, sum;
        }

        static float Diff2(float4* f, int p1, int p2)
        {
            float4 a = p1 >= 0 ? f[p1] : float4.zero, b = p2 >= 0 ? f[p2] : float4.zero;
            if (a.w <= 0 && b.w <= 0) return 0;
            return math.lengthsq(new float4((a.xyz - b.xyz) * ((a.w + b.w) * 0.5f), a.w - b.w));
        }

        /// <summary>周り 1px も含めた、重み付きの差の 2 乗和 (共有の判定の最初の条件。bound を超えたら打ち切る)。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Pair(void* ctx, int _)
        {
            ref var c = ref *(PairCtx*)ctx;
            int E = c.B + 2;
            double sum = 0;
            for (int j = -1; j <= c.B && sum <= c.bound; j++)
                for (int i = -1; i <= c.B; i++)
                {
                    SpriteVariantBuilder.DiceLayout.Xf(c.t, c.B, i, j, out int si, out int sj);
                    int p1 = At(c, c.dx + i, c.dy + j), p2 = At(c, c.sx + si, c.sy + sj);
                    float e = Diff2(c.a, p1, p2);
                    if (c.b != null) e += (Diff2(c.b, p1, p2) - e) * c.shift;
                    sum += e * c.invW2[(j + 1) * E + i + 1];
                }

            c.sum = sum;
        }

        // ------------------------------------------------------------------ 共有の元の粗い候補選び
        internal struct NearCtx
        {
            public float* mean, thumb, means, thumbs; // こちらのブロックの平均 (K × 4)・縮小した絵 (cells × K × 4) と、元の候補のもの (続けて並べる)
            public int* opq, part, map, hits; // 元の候補の不透明な画素の数・不透明度が 1 未満の画素の数、向きごとの升目の対応、通った候補の番号 × 8 + 向き
            public double* cellArea;
            public int count, K, cells, selfOpq, selfPart, area, useBias, n;
            public double tol2, bias;
        }

        /// <summary>ブロックの平均と縮小した絵の差で、共有できないものを除く (残りだけを全画素で比べる)。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Near(void* ctx, int _)
        {
            ref var c = ref *(NearCtx*)ctx;
            c.n = 0;
            for (int i = 0; i < c.count; i++)
            {
                var m = (float4*)c.means + i * c.K;
                int M = c.selfPart + c.part[i];
                double b = (c.tol2 * 4 * c.area * ((double)c.area / math.max(1, math.max(c.selfOpq, c.opq[i]))) + 1e-9) * c.K, lim = math.min(b * 7, b + 9.0 * M * c.K);
                double4 sum = 0;
                double top = 0;
                for (int k = 0; k < c.K; k++)
                {
                    double4 v = ((float4*)c.mean)[k] - m[k];
                    sum += v * v;
                    top = math.max(top, math.cmax(math.abs(v)));
                }

                if (math.csum(sum) * c.area > lim || (c.useBias != 0 && top * c.area > c.bias + M)) continue;
                var th = (float4*)c.thumbs + (long)i * c.cells * c.K;
                for (int t = 0; t < 8; t++)
                {
                    double lt = 0;
                    for (int q = 0; q < c.cells && lt <= lim; q++)
                    {
                        float4* a = (float4*)c.thumb + q * c.K, s = th + c.map[t * c.cells + q] * c.K;
                        double4 e = 0;
                        for (int k = 0; k < c.K; k++)
                        {
                            double4 v = a[k] - s[k];
                            e += v * v;
                        }

                        lt += math.csum(e) * c.cellArea[q];
                    }

                    if (lt <= lim) c.hits[c.n++] = i * 8 + t;
                }
            }
        }

        static int At(in PairCtx c, int x, int y) => x >= 0 && y >= 0 && x < c.w && y < c.h ? y * c.w + x : -1;

        /// <summary>周り 1px のつながり: こちらの周り 1px と、元の周り 1px (向き t) の差の 2 乗和を sum に足す。</summary>
        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Ring(void* ctx, int _)
        {
            ref var c = ref *(PairCtx*)ctx;
            for (int j = -1; j <= c.B; j++)
                for (int i = -1; i <= c.B; i += j < 0 || j == c.B ? 1 : c.B + 1)
                {
                    SpriteVariantBuilder.DiceLayout.Xf(c.t, c.B, i, j, out int si, out int sj);
                    int p1 = At(c, c.dx + i, c.dy + j), p2 = At(c, c.sx + si, c.sy + sj);
                    c.sum += math.lengthsq((p1 >= 0 ? c.a[p1] : float4.zero) - (p2 >= 0 ? c.a[p2] : float4.zero));
                }
        }

        // ------------------------------------------------------------------ 乗算しない RGBA → (L, a, b, 不透明度)
        struct LabCtx
        {
            public float4* src, dst;
            public float* lut;
            public int n;
        }

        const int Chunk = 4096;

        internal static float[] LabStraight(float[] f, float[] lut)
        {
            var d = BurstOps.Rent(f.Length);
            fixed (float* p = f, o = d, l = lut)
            {
                var c = new LabCtx { src = (float4*)p, dst = (float4*)o, lut = l, n = f.Length / 4 };
                BurstOps.Run(LabF, ref c, (c.n + Chunk - 1) / Chunk);
            }

            return d;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void LabRow(void* ctx, int i)
        {
            ref var c = ref *(LabCtx*)ctx;
            for (int q = i * Chunk, e = math.min(c.n, q + Chunk); q < e; q++) c.dst[q] = new float4(Lab(c.src[q].xyz, c.lut), c.src[q].w);
        }

        // ------------------------------------------------------------------ ブロック (周り 1px も) の平均と縮小した絵 (1 色違い分)、平均から遠い順
        internal struct BlockCtx
        {
            public float4* pm, mean, thumb; // thumb = 升目ごと (stride 個おき)
            public float* far;              // 画素ごとの、平均との差の 2 乗和 (足していく)
            public byte* flags;             // 画素ごと: 1 = 不透明度がある、2 = 不透明度が 1 未満 (どれかの色違いで)
            public int* cut;                // 位置 + 1 → 升目
            public int w, h, x0, y0, E, NT, stride;
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> DescF = BurstOps.Compile(Desc), FarF = BurstOps.Compile(Far);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Desc(void* ctx, int _)
        {
            ref var c = ref *(BlockCtx*)ctx;
            float4 sum = 0;
            for (int j = 0; j < c.E; j++)
                for (int i = 0; i < c.E; i++)
                {
                    int x = c.x0 - 1 + i, y = c.y0 - 1 + j;
                    float4 v = x < 0 || y < 0 || x >= c.w || y >= c.h ? 0 : c.pm[y * c.w + x];
                    sum += v;
                    c.thumb[(c.cut[j] * c.NT + c.cut[i]) * c.stride] += v;
                    c.flags[j * c.E + i] |= (byte)((v.w > 0 ? 1 : 0) | (v.w < 1 ? 2 : 0));
                }

            *c.mean = sum;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Far(void* ctx, int _)
        {
            ref var c = ref *(BlockCtx*)ctx;
            for (int j = 0; j < c.E; j++)
                for (int i = 0; i < c.E; i++)
                {
                    int x = c.x0 - 1 + i, y = c.y0 - 1 + j;
                    float4 d = (x < 0 || y < 0 || x >= c.w || y >= c.h ? 0 : c.pm[y * c.w + x]) - *c.mean;
                    float s = c.far[j * c.E + i];
                    s += d.x * d.x;
                    s += d.y * d.y;
                    s += d.z * d.z;
                    s += d.w * d.w;
                    c.far[j * c.E + i] = s;
                }
        }
    }
}
