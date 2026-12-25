using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>SomEmbedding の重い計算の Burst 版 (1 グループ = RGBA の 4 次元のとき)。足す順番は元の C# と同じ。</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class SomBurst
    {
        /// <summary>1 回で計算する画素の数 (Project・Bmu)。</summary>
        internal const int Chunk = 256;

        internal struct TrainCtx
        {
            public float* x, w;    // 学習ベクトル [個数][K] の RGBA、重み [個数][K] (null = 全部 1)
            public int* bmu;
            public double* num, den, tmpNum, tmpDen; // [色違い][マス] (num は RGBA)
            public double* kernel; // ガウスの重み [2G − 1]
            public float* nodes;   // [マス][色違い] の RGBA
            public int count, G, K;
        }

        /// <summary>色違い k の、マスごとの重み付きの和 → 縦横のぼかし → マスの色。色違いごとに独立している。</summary>
        internal static readonly FunctionPointer<BurstOps.Kernel> UpdateF = BurstOps.Compile(Update);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Update(void* ctx, int k)
        {
            ref var c = ref *(TrainCtx*)ctx;
            int G = c.G, K = c.K, GG = G * G;
            double4* num = (double4*)c.num + k * GG, tn = (double4*)c.tmpNum + k * GG;
            double* den = c.den + k * GG, td = c.tmpDen + k * GG;
            for (int i = 0; i < GG; i++)
            {
                num[i] = 0;
                den[i] = 0;
            }

            var x = (float4*)c.x + k;
            for (int i = 0; i < c.count; i++)
            {
                double w = c.w == null ? 1.0 : c.w[i * K + k];
                if (w <= 0) continue;
                int b = c.bmu[i];
                den[b] += w;
                num[b] += w * (double4)x[i * K];
            }

            for (int y = 0; y < G; y++)
                for (int u = 0; u < G; u++)
                {
                    double4 n = 0;
                    double d = 0;
                    for (int u2 = 0; u2 < G; u2++)
                    {
                        double kv = c.kernel[u - u2 + G - 1];
                        if (kv < 1e-12) continue;
                        n += kv * num[y * G + u2];
                        d += kv * den[y * G + u2];
                    }

                    tn[y * G + u] = n;
                    td[y * G + u] = d;
                }

            var nodes = (float4*)c.nodes + k;
            for (int y = 0; y < G; y++)
                for (int u = 0; u < G; u++)
                {
                    double4 n = 0;
                    double d = 0;
                    for (int y2 = 0; y2 < G; y2++)
                    {
                        double kv = c.kernel[y - y2 + G - 1];
                        if (kv < 1e-12) continue;
                        n += kv * tn[y2 * G + u];
                        d += kv * td[y2 * G + u];
                    }

                    if (d < 1e-6) continue;
                    nodes[(y * G + u) * K] = (float4)(n * (1.0 / d));
                }
        }

        internal struct MapCtx
        {
            public float4* nodes, x; // [マス][色違い]、[画素][色違い]
            public float* w;         // [画素][色違い] (null = 全部 1)
            public float2* uv, next;
            public int* bmu, piece;
            public int count, G, K, width, height, known; // known = bmu が入っている
            public float beta;
        }

        static void Cell(int G, float2 p, out int o, out float4 w, out float2 f)
        {
            p = math.clamp(p, 0, G - 1);
            int2 c = math.min((int2)math.floor(p), G - 2);
            f = p - c;
            o = c.y * G + c.x;
            w = new float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
        }

        static float Error(in MapCtx c, float2 p, int i)
        {
            Cell(c.G, p, out int o, out var w, out _);
            int K = c.K;
            float4* n0 = c.nodes + o * K, n1 = n0 + K, n2 = n0 + c.G * K, n3 = n2 + K, x = c.x + i * K;
            float s = 0;
            for (int k = 0; k < K; k++)
            {
                float4 r = n0[k] * w.x + n1[k] * w.y + n2[k] * w.z + n3[k] * w.w - x[k];
                s += (c.w == null ? 1f : c.w[i * K + k]) * math.dot(r, r);
            }

            return s;
        }

        static float Normal(in MapCtx c, float2 p, int i, out float3 abc, out float2 g)
        {
            Cell(c.G, p, out int o, out var w, out var f);
            int K = c.K;
            float4* n0 = c.nodes + o * K, n1 = n0 + K, n2 = n0 + c.G * K, n3 = n2 + K, x = c.x + i * K;
            abc = 0;
            g = 0;
            float e = 0;
            for (int k = 0; k < K; k++)
            {
                float4 r = n0[k] * w.x + n1[k] * w.y + n2[k] * w.z + n3[k] * w.w - x[k];
                float4 ju = (1 - f.y) * (n1[k] - n0[k]) + f.y * (n3[k] - n2[k]);
                float4 jv = (1 - f.x) * (n2[k] - n0[k]) + f.x * (n3[k] - n1[k]);
                float wk = c.w == null ? 1f : c.w[i * K + k];
                abc += wk * new float3(math.dot(ju, ju), math.dot(ju, jv), math.dot(jv, jv));
                g += wk * new float2(math.dot(ju, r), math.dot(jv, r));
                e += wk * math.dot(r, r);
            }

            return e;
        }

        static int FindBmu(in MapCtx c, int i)
        {
            int best = 0, K = c.K, GG = c.G * c.G;
            float bestD = float.MaxValue;
            float4* x = c.x + i * K;
            for (int n = 0; n < GG; n++)
            {
                float4* o = c.nodes + n * K;
                float s = 0;
                for (int k = 0; k < K && s < bestD; k++)
                {
                    float4 d = o[k] - x[k];
                    s += (c.w == null ? 1f : c.w[i * K + k]) * math.dot(d, d);
                }

                if (s < bestD)
                {
                    bestD = s;
                    best = n;
                }
            }

            return best;
        }

        /// <summary>一番近いマス (GPU を使わないとき)。</summary>
        internal static readonly FunctionPointer<BurstOps.Kernel> BmuF = BurstOps.Compile(BmuChunk);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void BmuChunk(void* ctx, int chunk)
        {
            ref var c = ref *(MapCtx*)ctx;
            for (int i = chunk * Chunk, e = math.min(c.count, i + Chunk); i < e; i++) c.bmu[i] = FindBmu(c, i);
        }

        /// <summary>SomEmbedding.ProjectOne。</summary>
        internal static readonly FunctionPointer<BurstOps.Kernel> ProjectF = BurstOps.Compile(Project);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Project(void* ctx, int chunk)
        {
            ref var c = ref *(MapCtx*)ctx;
            int G = c.G;
            for (int i = chunk * Chunk, end = math.min(c.count, i + Chunk); i < end; i++)
            {
                int bmu = c.known != 0 ? c.bmu[i] : FindBmu(c, i);
                var at = new float2(bmu % G, bmu / G);
                var best = at;
                float bestE = float.MaxValue;
                for (int sy = -4; sy <= 4; sy++)
                    for (int sx = -4; sx <= 4; sx++)
                    {
                        var p = at + new float2(sx, sy) * 0.25f;
                        if (math.any(p < 0) || math.any(p > G - 1)) continue;
                        float e = Error(c, p, i);
                        if (e < bestE)
                        {
                            bestE = e;
                            best = p;
                        }
                    }

                for (int it = 0; it < 6; it++)
                {
                    float e = Normal(c, best, i, out var m, out var g);
                    m.xz += 1e-6f;
                    float det = m.x * m.z - m.y * m.y;
                    if (math.abs(det) < 1e-12f) break;
                    var d = new float2(-(m.z * g.x - m.y * g.y) / det, -(-m.y * g.x + m.x * g.y) / det);
                    var next = math.clamp(best + math.clamp(d, -0.5f, 0.5f), 0, G - 1);
                    if (!(Error(c, next, i) < e)) break;
                    best = next;
                }

                c.uv[i] = best;
            }
        }

        /// <summary>SomEmbedding.Smooth の 1 行。</summary>
        internal static readonly FunctionPointer<BurstOps.Kernel> SmoothF = BurstOps.Compile(SmoothRow);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void SmoothRow(void* ctx, int y)
        {
            ref var c = ref *(MapCtx*)ctx;
            int w = c.width;
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                var cur = c.uv[p];
                Normal(c, cur, p, out var m, out var g);
                int pl = y * w + math.max(x - 1, 0), pr = y * w + math.min(x + 1, w - 1);
                int pd = math.max(y - 1, 0) * w + x, pu = math.min(y + 1, c.height - 1) * w + x;
                if (c.piece != null)
                {
                    int me = c.piece[p];
                    if (me < 0 || c.piece[pl] != me) pl = p;
                    if (me < 0 || c.piece[pr] != me) pr = p;
                    if (me < 0 || c.piece[pd] != me) pd = p;
                    if (me < 0 || c.piece[pu] != me) pu = p;
                }

                g += c.beta * (4 * cur - c.uv[pl] - c.uv[pr] - c.uv[pd] - c.uv[pu]);
                m.xz += 4 * c.beta + 1e-9f;
                float det = m.x * m.z - m.y * m.y;
                float2 d = 0;
                if (math.abs(det) > 1e-15f) d = new float2(-(m.z * g.x - m.y * g.y) / det, -(-m.y * g.x + m.x * g.y) / det);
                c.next[p] = math.clamp(cur + math.clamp(d, -0.7f, 0.7f) * 0.8f, 0, c.G - 1);
            }
        }
    }
}
