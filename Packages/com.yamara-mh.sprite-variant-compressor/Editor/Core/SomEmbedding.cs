using System;
using System.Threading.Tasks;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>
    /// G×G の自己組織化マップ (SOM) で、全バリアントを連結した D 次元の色ベクトルを
    /// 2 次元の連続座標 (u, v) に埋め込む。座標は [0, G-1] のグリッド単位。
    /// ノード配置は (y * G + x) * D の行優先。
    /// </summary>
    public sealed class SomEmbedding
    {
        public readonly int G;
        public readonly int D;
        public readonly float[] Nodes;

        /// <summary>
        /// 重み付けのグループ数 (= バリアント数)。各グループは D / Groups 次元。
        /// 画素ごと・グループごとの重み (count * Groups) を渡すと、そのバリアントの色を無視して学習・射影できる
        /// (色違い専用のブロックに入れる所を共通インデックスから除外するため)。
        /// </summary>
        public int Groups = 1;

        public SomEmbedding(int g, int d)
        {
            if (g < 2) throw new ArgumentOutOfRangeException(nameof(g));
            G = g;
            D = d;
            Nodes = new float[g * g * d];
        }

        // ------------------------------------------------------------------
        // Training (batch SOM)
        // ------------------------------------------------------------------

        /// <summary>
        /// 色の差の大きい画素ほど重く学習する強さ (指数。0 = しない)。面積だけで学習すると、広い所のほとんど見分けられない色の違いに
        /// マスが使われ、細い輪郭・小さな絵の色が近くの多い色に引っ張られて薄くなる。
        /// </summary>
        internal static float FocusPower = 2f;
        /// <summary>この色の差 (ΔE) までは見分けにくいので、重くしない。重くする上限は、この何倍の差までか。</summary>
        internal static float FocusDeltaE = 3f, FocusCap = 8f;
        /// <summary>重くし始める時期 (学習全体に対する割合。初めは大まかな並びを決めるだけなので、差に意味がない) と、前の回の差を残す割合。</summary>
        const float FocusStart = 0.3f, FocusKeep = 0.7f;

        /// <param name="train">学習ベクトル (count * D)</param>
        /// <param name="focus">先頭からこの数までの学習ベクトルを、色の差に合わせて重くする (乗算済み RGBA のときだけ。0 = しない)。</param>
        public static SomEmbedding Train(float[] train, int count, int d, int g, int iterations, float finalSigma,
            Action<float> progress = null, float[] weights = null, int groups = 1, bool useGpu = false, int focus = 0)
        {
            GpuBmu gpu = useGpu ? GpuBmu.TryCreate(train, count, d, weights, groups) : null;
            try
            {
                return TrainCore(train, count, d, g, iterations, finalSigma, progress, weights, groups, focus, ref gpu);
            }
            finally
            {
                gpu?.Dispose();
            }
        }

        static SomEmbedding TrainCore(float[] train, int count, int d, int g, int iterations, float finalSigma,
            Action<float> progress, float[] weights, int groups, int focus, ref GpuBmu gpu)
        {
            var som = new SomEmbedding(g, d) { Groups = Math.Max(1, groups) };
            som.InitPca(train, count);

            int nodes = g * g;
            int gc = som.Groups, gs = d / gc;
            float sigma0 = g * 0.5f;
            var bmu = new int[count];
            var num = new double[nodes * d];
            var den = new double[nodes * gc];
            var tmpNum = new double[nodes * d];
            var tmpDen = new double[nodes * gc];
            var kernel = new double[2 * g - 1];
            var focused = focus > 0 && FocusPower > 0 && gs == 4 ? new Focus(train, count, focus, weights, gc) : null;

            for (int it = 0; it < iterations; it++)
            {
                float t = iterations > 1 ? it / (float)(iterations - 1) : 1f;
                double sigma = sigma0 * Math.Pow(finalSigma / sigma0, t);

                if (gpu != null)
                {
                    try
                    {
                        gpu.FindBmu(som.Nodes, nodes, bmu);
                    }
                    catch (Exception e)
                    {
                        GpuBmu.Disable(e);
                        gpu.Dispose();
                        gpu = null;
                    }
                }

                if (gpu == null) som.FindBmuCpu(train, count, bmu, weights);

                // マスを探すときの重みは変えない (画素ごとに同じ倍率なので、どのマスが近いかは変わらない)
                var learn = focused != null && it >= FocusStart * iterations ? focused.Update(som.Nodes, nodes, bmu) : weights;
                if (gs == 4)
                {
                    double inv2s2 = 1.0 / (2 * sigma * sigma);
                    for (int i = -(g - 1); i <= g - 1; i++) kernel[i + g - 1] = Math.Exp(-i * i * inv2s2);
                    UpdateBurst(som, train, count, learn, bmu, num, den, tmpNum, tmpDen, kernel);
                    progress?.Invoke((it + 1) / (float)iterations);
                    continue;
                }

                Array.Clear(num, 0, num.Length);
                Array.Clear(den, 0, den.Length);
                for (int i = 0; i < count; i++)
                {
                    int b = bmu[i];
                    int bo = b * d, xo = i * d;
                    for (int grp = 0; grp < gc; grp++)
                    {
                        double w = weights == null ? 1.0 : weights[i * gc + grp];
                        if (w <= 0) continue;
                        den[b * gc + grp] += w;
                        int o = grp * gs;
                        for (int k = 0; k < gs; k++) num[bo + o + k] += w * train[xo + o + k];
                    }
                }

                GaussianSmooth(num, tmpNum, g, d, sigma);
                GaussianSmooth(den, tmpDen, g, gc, sigma);

                for (int n = 0; n < nodes; n++)
                {
                    for (int grp = 0; grp < gc; grp++)
                    {
                        double dn = den[n * gc + grp];
                        if (dn < 1e-6) continue;
                        double inv = 1.0 / dn;
                        int o = n * d + grp * gs;
                        for (int k = 0; k < gs; k++) som.Nodes[o + k] = (float)(num[o + k] * inv);
                    }
                }

                progress?.Invoke((it + 1) / (float)iterations);
            }

            return som;
        }

        /// <summary>今のマスの色との差 (ΔE) が大きい画素を重くした、学習の重みを作る。</summary>
        sealed class Focus
        {
            readonly int _n, _k;
            readonly float[] _base, _weights, _lab, _error;
            float[] _nodeLab;
            bool _started;

            public Focus(float[] train, int count, int n, float[] weights, int k)
            {
                (_n, _k, _base) = (Math.Min(n, count), k, weights);
                _weights = new float[count * k];
                for (int i = 0; i < _weights.Length; i++) _weights[i] = weights == null ? 1f : weights[i];
                _lab = new float[_n * k * 3];
                _error = new float[_n];
                Labs(train, _n * k, _lab);
            }

            static void Labs(float[] rgba, int n, float[] lab) => Parallel.For(0, (n + 1023) / 1024, c =>
            {
                for (int i = c * 1024; i < Math.Min(n, c * 1024 + 1024); i++) Lab(rgba, i * 4, lab, i * 3);
            });

            static float Linear(float v)
            {
                v = Clamp(v, 0, 1);
                return v <= 0.04045f ? v / 12.92f : (float)Math.Pow((v + 0.055f) / 1.055f, 2.4);
            }

            static float F(float t) => t > 0.008856f ? (float)Math.Pow(t, 1.0 / 3) : 7.787f * t + 16f / 116f;

            static void Lab(float[] c, int i, float[] o, int j)
            {
                float r = Linear(c[i]), g = Linear(c[i + 1]), b = Linear(c[i + 2]);
                float x = F((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.9505f), y = F(0.2126f * r + 0.7152f * g + 0.0722f * b), z = F((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.089f);
                (o[j], o[j + 1], o[j + 2]) = (116f * y - 16f, 500f * (x - y), 200f * (y - z));
            }

            public float[] Update(float[] nodes, int nodeCount, int[] bmu)
            {
                _nodeLab ??= new float[nodeCount * _k * 3];
                Labs(nodes, nodeCount * _k, _nodeLab);
                bool first = !_started;
                _started = true;
                Parallel.For(0, (_n + 1023) / 1024, c =>
                {
                    for (int i = c * 1024; i < Math.Min(_n, c * 1024 + 1024); i++)
                    {
                        float sum = 0, wsum = 0;
                        for (int k = 0; k < _k; k++)
                        {
                            float w = _base == null ? 1f : _base[i * _k + k];
                            if (w <= 0) continue;
                            int a = (i * _k + k) * 3, b = (bmu[i] * _k + k) * 3;
                            float dl = _lab[a] - _nodeLab[b], da = _lab[a + 1] - _nodeLab[b + 1], db = _lab[a + 2] - _nodeLab[b + 2];
                            sum += w * (float)Math.Sqrt(dl * dl + da * da + db * db);
                            wsum += w;
                        }

                        float e = wsum > 0 ? sum / wsum : 0;
                        _error[i] = first ? e : _error[i] * FocusKeep + e * (1 - FocusKeep);
                        float m = (float)Math.Pow(Clamp(_error[i] / FocusDeltaE, 1, FocusCap), FocusPower);
                        for (int k = 0; k < _k; k++) _weights[i * _k + k] = m * (_base == null ? 1f : _base[i * _k + k]);
                    }
                });
                return _weights;
            }
        }

        static unsafe void UpdateBurst(SomEmbedding som, float[] train, int count, float[] weights, int[] bmu, double[] num, double[] den, double[] tmpNum, double[] tmpDen, double[] kernel)
        {
            fixed (float* px = train, pw = weights, pn = som.Nodes)
            fixed (int* pb = bmu)
            fixed (double* n = num, dn = den, tn = tmpNum, td = tmpDen, pk = kernel)
            {
                var c = new SomBurst.TrainCtx { x = px, w = pw, bmu = pb, num = n, den = dn, tmpNum = tn, tmpDen = td, kernel = pk, nodes = pn, count = count, G = som.G, K = som.Groups };
                BurstOps.Run(SomBurst.UpdateF, ref c, som.Groups);
            }
        }

        unsafe void FindBmuCpu(float[] x, int count, int[] result, float[] weights)
        {
            if (D != Groups * 4)
            {
                Parallel.For(0, count, i => result[i] = FindBmu(x, i * D, weights, i));
                return;
            }

            fixed (float* pn = Nodes, px = x, pw = weights)
            fixed (int* pb = result)
            {
                var c = new SomBurst.MapCtx { nodes = (Unity.Mathematics.float4*)pn, x = (Unity.Mathematics.float4*)px, w = pw, bmu = pb, count = count, G = G, K = Groups };
                BurstOps.Run(SomBurst.BmuF, ref c, (count + SomBurst.Chunk - 1) / SomBurst.Chunk);
            }
        }

        void InitPca(float[] x, int count)
        {
            int d = D;
            var mu = new double[d];
            for (int i = 0; i < count; i++)
                for (int k = 0; k < d; k++) mu[k] += x[i * d + k];
            for (int k = 0; k < d; k++) mu[k] /= Math.Max(1, count);

            var cov = new double[d * d];
            for (int i = 0; i < count; i++)
            {
                int o = i * d;
                for (int a = 0; a < d; a++)
                {
                    double da = x[o + a] - mu[a];
                    if (da == 0) continue;
                    for (int b = a; b < d; b++) cov[a * d + b] += da * (x[o + b] - mu[b]);
                }
            }

            for (int a = 0; a < d; a++)
                for (int b = a; b < d; b++)
                {
                    cov[a * d + b] /= Math.Max(1, count);
                    cov[b * d + a] = cov[a * d + b];
                }

            var v1 = PowerIteration(cov, d, null, out double l1);
            var v2 = PowerIteration(cov, d, v1, out double l2);
            double s1 = Math.Sqrt(Math.Max(l1, 1e-12)), s2 = Math.Sqrt(Math.Max(l2, 1e-12));

            for (int y = 0; y < G; y++)
            {
                double gy = y / (double)(G - 1) * 2 - 1;
                for (int xg = 0; xg < G; xg++)
                {
                    double gx = xg / (double)(G - 1) * 2 - 1;
                    int o = (y * G + xg) * d;
                    for (int k = 0; k < d; k++)
                        Nodes[o + k] = (float)(mu[k] + gx * 2 * s1 * v1[k] + gy * 2 * s2 * v2[k]);
                }
            }
        }

        static double[] PowerIteration(double[] m, int d, double[] deflate, out double eigen)
        {
            var v = new double[d];
            for (int k = 0; k < d; k++) v[k] = 1.0 + 0.01 * k;
            var w = new double[d];
            eigen = 0;
            for (int iter = 0; iter < 100; iter++)
            {
                if (deflate != null)
                {
                    double p = 0;
                    for (int k = 0; k < d; k++) p += v[k] * deflate[k];
                    for (int k = 0; k < d; k++) v[k] -= p * deflate[k];
                }

                for (int a = 0; a < d; a++)
                {
                    double s = 0;
                    for (int b = 0; b < d; b++) s += m[a * d + b] * v[b];
                    w[a] = s;
                }

                if (deflate != null)
                {
                    double p = 0;
                    for (int k = 0; k < d; k++) p += w[k] * deflate[k];
                    for (int k = 0; k < d; k++) w[k] -= p * deflate[k];
                }

                double norm = 0;
                for (int k = 0; k < d; k++) norm += w[k] * w[k];
                norm = Math.Sqrt(norm);
                if (norm < 1e-15)
                {
                    // 退化 (分散ゼロ)。任意の直交ベクトルを返す
                    Array.Clear(v, 0, d);
                    v[deflate == null ? 0 : Math.Min(1, d - 1)] = 1;
                    eigen = 0;
                    return v;
                }

                eigen = norm;
                for (int k = 0; k < d; k++) v[k] = w[k] / norm;
            }

            return v;
        }

        /// <summary>グリッド上の分離可能ガウシアン (x→y)。data は (y*G+x)*c。</summary>
        static void GaussianSmooth(double[] data, double[] tmp, int g, int c, double sigma)
        {
            var kernel = new double[2 * g - 1];
            double inv2s2 = 1.0 / (2 * sigma * sigma);
            for (int i = -(g - 1); i <= g - 1; i++) kernel[i + g - 1] = Math.Exp(-i * i * inv2s2);

            // x 方向
            Parallel.For(0, g, y =>
            {
                for (int x = 0; x < g; x++)
                {
                    int o = (y * g + x) * c;
                    for (int k = 0; k < c; k++) tmp[o + k] = 0;
                    for (int x2 = 0; x2 < g; x2++)
                    {
                        double kv = kernel[x - x2 + g - 1];
                        if (kv < 1e-12) continue;
                        int o2 = (y * g + x2) * c;
                        for (int k = 0; k < c; k++) tmp[o + k] += kv * data[o2 + k];
                    }
                }
            });
            // y 方向
            Parallel.For(0, g, x =>
            {
                for (int y = 0; y < g; y++)
                {
                    int o = (y * g + x) * c;
                    for (int k = 0; k < c; k++) data[o + k] = 0;
                    for (int y2 = 0; y2 < g; y2++)
                    {
                        double kv = kernel[y - y2 + g - 1];
                        if (kv < 1e-12) continue;
                        int o2 = (y2 * g + x) * c;
                        for (int k = 0; k < c; k++) data[o + k] += kv * tmp[o2 + k];
                    }
                }
            });
        }

        /// <summary>全サンプルの BMU (GPU が使えれば GPU、だめなら CPU)。</summary>
        public void FindBmuAll(float[] x, int count, int[] result, float[] weights = null, bool useGpu = false)
        {
            if (useGpu)
            {
                var gpu = GpuBmu.TryCreate(x, count, D, weights, Groups);
                if (gpu != null)
                {
                    try
                    {
                        gpu.FindBmu(Nodes, G * G, result);
                        return;
                    }
                    catch (Exception e)
                    {
                        GpuBmu.Disable(e);
                    }
                    finally
                    {
                        gpu.Dispose();
                    }
                }
            }

            FindBmuCpu(x, count, result, weights);
        }

        public int FindBmu(float[] x, int xo, float[] weights = null, int wi = 0)
        {
            int best = 0;
            float bestD = float.MaxValue;
            int nodes = G * G, d = D, gc = Groups, gs = D / Groups;
            for (int n = 0; n < nodes; n++)
            {
                int o = n * d;
                float s = 0;
                for (int k = 0; k < d; k++)
                {
                    float diff = Nodes[o + k] - x[xo + k];
                    float w = weights == null ? 1f : weights[wi * gc + k / gs];
                    s += w * diff * diff;
                    if (s >= bestD) break;
                }

                if (s < bestD)
                {
                    bestD = s;
                    best = n;
                }
            }

            return best;
        }

        // ------------------------------------------------------------------
        // Evaluation helpers
        // ------------------------------------------------------------------

        void Cell(float u, float v, out int x0, out int y0, out float fx, out float fy)
        {
            u = Clamp(u, 0, G - 1);
            v = Clamp(v, 0, G - 1);
            x0 = Math.Min((int)Math.Floor(u), G - 2);
            y0 = Math.Min((int)Math.Floor(v), G - 2);
            fx = u - x0;
            fy = v - y0;
        }

        /// <summary>座標 (u,v) における二乗誤差。</summary>
        public float Error(float u, float v, float[] x, int xo, float[] weights = null, int wi = 0)
        {
            Cell(u, v, out int x0, out int y0, out float fx, out float fy);
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            int d = D, gs = D / Groups;
            int o00 = (y0 * G + x0) * d, o10 = o00 + d, o01 = o00 + G * d, o11 = o01 + d;
            float s = 0;
            for (int k = 0; k < d; k++)
            {
                float f = Nodes[o00 + k] * w00 + Nodes[o10 + k] * w10 + Nodes[o01 + k] * w01 + Nodes[o11 + k] * w11;
                float r = f - x[xo + k];
                float wk = weights == null ? 1f : weights[wi * Groups + k / gs];
                s += wk * r * r;
            }

            return s;
        }

        /// <summary>
        /// ガウス・ニュートン法の 1 ステップに必要な量 (JᵀJ, Jᵀr, 誤差) を解析的に計算する。
        /// </summary>
        public float Normal(float u, float v, float[] x, int xo, out float a, out float b, out float c, out float gu,
            out float gv, float[] weights = null, int wi = 0)
        {
            Cell(u, v, out int x0, out int y0, out float fx, out float fy);
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            int d = D, gs = D / Groups;
            int o00 = (y0 * G + x0) * d, o10 = o00 + d, o01 = o00 + G * d, o11 = o01 + d;
            a = b = c = gu = gv = 0;
            float e = 0;
            for (int k = 0; k < d; k++)
            {
                float p00 = Nodes[o00 + k], p10 = Nodes[o10 + k], p01 = Nodes[o01 + k], p11 = Nodes[o11 + k];
                float f = p00 * w00 + p10 * w10 + p01 * w01 + p11 * w11;
                float r = f - x[xo + k];
                float ju = (1 - fy) * (p10 - p00) + fy * (p11 - p01);
                float jv = (1 - fx) * (p01 - p00) + fx * (p11 - p10);
                float wk = weights == null ? 1f : weights[wi * Groups + k / gs];
                a += wk * ju * ju;
                b += wk * ju * jv;
                c += wk * jv * jv;
                gu += wk * ju * r;
                gv += wk * jv * r;
                e += wk * r * r;
            }

            return e;
        }

        // ------------------------------------------------------------------
        // Projection
        // ------------------------------------------------------------------

        /// <summary>
        /// 各ベクトルを連続座標へ射影する。uv は count*2 (u, v)。
        /// </summary>
        public void Project(float[] x, int count, float[] uv, Action<float> progress = null, float[] weights = null,
            bool useGpu = false)
        {
            int done = 0;
            int step = Math.Max(1, count / 100);
            int[] bmus = null;
            if (useGpu && GpuBmu.Available)
            {
                bmus = new int[count];
                FindBmuAll(x, count, bmus, weights, true);
            }

            if (D == Groups * 4)
            {
                ProjectBurst(x, count, uv, weights, bmus);
                return;
            }

            Parallel.For(0, count, i =>
            {
                ProjectOne(x, i * D, out float u, out float v, weights, i, bmus != null ? bmus[i] : -1);
                uv[i * 2] = u;
                uv[i * 2 + 1] = v;
                int n = System.Threading.Interlocked.Increment(ref done);
                if (progress != null && n % step == 0) progress(n / (float)count);
            });
        }

        unsafe void ProjectBurst(float[] x, int count, float[] uv, float[] weights, int[] bmus)
        {
            fixed (float* pn = Nodes, px = x, pw = weights, pu = uv)
            fixed (int* pb = bmus)
            {
                var c = new SomBurst.MapCtx
                {
                    nodes = (Unity.Mathematics.float4*)pn, x = (Unity.Mathematics.float4*)px, w = pw, uv = (Unity.Mathematics.float2*)pu, bmu = pb,
                    known = bmus != null ? 1 : 0, count = count, G = G, K = Groups,
                };
                BurstOps.Run(SomBurst.ProjectF, ref c, (count + SomBurst.Chunk - 1) / SomBurst.Chunk);
            }
        }

        public void ProjectOne(float[] x, int xo, out float bestU, out float bestV, float[] weights = null, int wi = 0,
            int knownBmu = -1)
        {
            int bmu = knownBmu >= 0 ? knownBmu : FindBmu(x, xo, weights, wi);
            int bx = bmu % G, by = bmu / G;
            bestU = bx;
            bestV = by;
            float bestE = float.MaxValue;
            // BMU 周辺を 1/4 セル刻みで探索
            for (int sy = -4; sy <= 4; sy++)
            {
                float v = by + sy * 0.25f;
                if (v < 0 || v > G - 1) continue;
                for (int sx = -4; sx <= 4; sx++)
                {
                    float u = bx + sx * 0.25f;
                    if (u < 0 || u > G - 1) continue;
                    float e = Error(u, v, x, xo, weights, wi);
                    if (e < bestE)
                    {
                        bestE = e;
                        bestU = u;
                        bestV = v;
                    }
                }
            }

            // ガウス・ニュートン法で微調整
            for (int it = 0; it < 6; it++)
            {
                float e = Normal(bestU, bestV, x, xo, out float a, out float b, out float c, out float gu, out float gv,
                    weights, wi);
                a += 1e-6f;
                c += 1e-6f;
                float det = a * c - b * b;
                if (Math.Abs(det) < 1e-12f) break;
                float du = -(c * gu - b * gv) / det;
                float dv = -(-b * gu + a * gv) / det;
                du = Clamp(du, -0.5f, 0.5f);
                dv = Clamp(dv, -0.5f, 0.5f);
                float nu = Clamp(bestU + du, 0, G - 1), nv = Clamp(bestV + dv, 0, G - 1);
                float ne = Error(nu, nv, x, xo, weights, wi);
                if (ne < e)
                {
                    bestU = nu;
                    bestV = nv;
                }
                else break;
            }
        }

        // ------------------------------------------------------------------
        // Spatial smoothing
        // ------------------------------------------------------------------

        /// <summary>
        /// 色の再現誤差 + beta * 近傍 4 画素との座標差 を最小化するよう座標を反復更新する (Jacobi)。
        /// 座標マップが滑らかになり、ASTC 圧縮での劣化が小さくなる。
        /// </summary>
        /// <param name="piece">null でなければ、値が同じ (かつ 0 以上の) 画素どうしだけを隣とみなす (ダイシングのアトラス用)。</param>
        public void Smooth(float[] x, int w, int h, float[] uv, float beta, int iterations, Action<float> progress = null,
            float[] weights = null, int[] piece = null)
        {
            if (beta <= 0 || iterations <= 0) return;
            var next = new float[uv.Length];
            if (D == Groups * 4)
            {
                SmoothBurst(x, w, h, uv, next, beta, iterations, progress, weights, piece);
                return;
            }

            for (int it = 0; it < iterations; it++)
            {
                var cur = uv;
                Parallel.For(0, h, y =>
                {
                    for (int xx = 0; xx < w; xx++)
                    {
                        int p = y * w + xx;
                        float u = cur[p * 2], v = cur[p * 2 + 1];
                        Normal(u, v, x, p * D, out float a, out float b, out float c, out float gu, out float gv, weights, p);

                        int pl = y * w + Math.Max(xx - 1, 0);
                        int pr = y * w + Math.Min(xx + 1, w - 1);
                        int pd = Math.Max(y - 1, 0) * w + xx;
                        int pu = Math.Min(y + 1, h - 1) * w + xx;
                        if (piece != null)
                        {
                            int me = piece[p];
                            if (me < 0 || piece[pl] != me) pl = p;
                            if (me < 0 || piece[pr] != me) pr = p;
                            if (me < 0 || piece[pd] != me) pd = p;
                            if (me < 0 || piece[pu] != me) pu = p;
                        }
                        float lu = 4 * u - cur[pl * 2] - cur[pr * 2] - cur[pd * 2] - cur[pu * 2];
                        float lv = 4 * v - cur[pl * 2 + 1] - cur[pr * 2 + 1] - cur[pd * 2 + 1] - cur[pu * 2 + 1];

                        gu += beta * lu;
                        gv += beta * lv;
                        a += 4 * beta + 1e-9f;
                        c += 4 * beta + 1e-9f;
                        float det = a * c - b * b;
                        float du = 0, dv = 0;
                        if (Math.Abs(det) > 1e-15f)
                        {
                            du = -(c * gu - b * gv) / det;
                            dv = -(-b * gu + a * gv) / det;
                        }

                        du = Clamp(du, -0.7f, 0.7f) * 0.8f;
                        dv = Clamp(dv, -0.7f, 0.7f) * 0.8f;
                        next[p * 2] = Clamp(u + du, 0, G - 1);
                        next[p * 2 + 1] = Clamp(v + dv, 0, G - 1);
                    }
                });
                Array.Copy(next, uv, uv.Length);
                progress?.Invoke((it + 1) / (float)iterations);
            }
        }

        unsafe void SmoothBurst(float[] x, int w, int h, float[] uv, float[] next, float beta, int iterations, Action<float> progress, float[] weights, int[] piece)
        {
            fixed (float* pn = Nodes, px = x, pw = weights, pu = uv, pt = next)
            fixed (int* pp = piece)
                for (int it = 0; it < iterations; it++)
                {
                    var c = new SomBurst.MapCtx
                    {
                        nodes = (Unity.Mathematics.float4*)pn, x = (Unity.Mathematics.float4*)px, w = pw, uv = (Unity.Mathematics.float2*)pu, next = (Unity.Mathematics.float2*)pt,
                        piece = pp, width = w, height = h, G = G, K = Groups, beta = beta,
                    };
                    BurstOps.Run(SomBurst.SmoothF, ref c, h);
                    Array.Copy(next, uv, uv.Length);
                    progress?.Invoke((it + 1) / (float)iterations);
                }
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
