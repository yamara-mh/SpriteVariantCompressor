using System;
using System.Threading.Tasks;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>
    /// 「実際に圧縮・展開されたインデックス座標」を前提に、パレット (G×G×D) を最小二乗で解き直す。
    ///   min Σ_p w_p ‖ B_p · L − x_p ‖² + λ‖∇L‖² + ε‖L − L0‖²
    /// B_p はバイリニア補間の重み (4 ノード)。正規方程式はバンド幅 G+1 の帯行列なので帯 Cholesky で解く。
    /// </summary>
    public static class PaletteSolver
    {
        public static float[] Solve(float[] x, int count, int d, float[] uv, int g, float[] init, double lambda,
            float[] weights = null)
        {
            int n = g * g;
            int bw = g + 1;
            int stride = bw + 1;
            var band = new double[n * stride]; // band[i*stride + (j - i + bw)], j in [i-bw, i]
            var rhs = new double[n * d];

            void AddA(int i, int j, double val)
            {
                if (j > i)
                {
                    int t = i;
                    i = j;
                    j = t;
                }

                band[i * stride + (j - i + bw)] += val;
            }

            var idx = new int[4];
            var wt = new double[4];
            for (int p = 0; p < count; p++)
            {
                double wp = weights == null ? 1.0 : weights[p];
                if (wp <= 0) continue;
                float u = Clamp(uv[p * 2], 0, g - 1), v = Clamp(uv[p * 2 + 1], 0, g - 1);
                int x0 = Math.Min((int)Math.Floor(u), g - 2), y0 = Math.Min((int)Math.Floor(v), g - 2);
                double fx = u - x0, fy = v - y0;
                idx[0] = y0 * g + x0;
                idx[1] = idx[0] + 1;
                idx[2] = idx[0] + g;
                idx[3] = idx[2] + 1;
                wt[0] = (1 - fx) * (1 - fy);
                wt[1] = fx * (1 - fy);
                wt[2] = (1 - fx) * fy;
                wt[3] = fx * fy;
                int xo = p * d;
                for (int a = 0; a < 4; a++)
                {
                    double wa = wt[a] * wp;
                    if (wa == 0) continue;
                    int ro = idx[a] * d;
                    for (int k = 0; k < d; k++) rhs[ro + k] += wa * x[xo + k];
                    for (int b = 0; b <= a; b++)
                    {
                        double v2 = wa * wt[b];
                        if (a == b) AddA(idx[a], idx[a], v2);
                        else AddA(idx[a], idx[b], v2); // 対称: 下三角に 1 回だけ (a!=b のペアは 1 回ずつ現れる)
                    }
                }
            }

            // 平滑化 (グラフラプラシアン)
            for (int y = 0; y < g; y++)
                for (int xg = 0; xg < g; xg++)
                {
                    int i = y * g + xg;
                    if (xg + 1 < g) AddEdge(i, i + 1);
                    if (y + 1 < g) AddEdge(i, i + g);
                }

            void AddEdge(int i, int j)
            {
                AddA(i, i, lambda);
                AddA(j, j, lambda);
                AddA(i, j, -lambda);
            }

            const double eps = 1e-6;
            for (int i = 0; i < n; i++)
            {
                AddA(i, i, eps);
                for (int k = 0; k < d; k++) rhs[i * d + k] += eps * (init != null ? init[i * d + k] : 0);
            }

            CholeskyBand(band, n, bw);
            SolveBand(band, n, bw, rhs, d);

            var result = new float[n * d];
            for (int i = 0; i < result.Length; i++) result[i] = (float)rhs[i];
            return result;
        }

        static void CholeskyBand(double[] L, int n, int bw)
        {
            int stride = bw + 1;
            for (int i = 0; i < n; i++)
            {
                int jStart = Math.Max(0, i - bw);
                for (int j = jStart; j <= i; j++)
                {
                    double sum = L[i * stride + (j - i + bw)];
                    int kStart = Math.Max(jStart, j - bw);
                    for (int k = kStart; k < j; k++)
                        sum -= L[i * stride + (k - i + bw)] * L[j * stride + (k - j + bw)];
                    if (i == j)
                        L[i * stride + bw] = Math.Sqrt(Math.Max(sum, 1e-18));
                    else
                        L[i * stride + (j - i + bw)] = sum / L[j * stride + bw];
                }
            }
        }

        static void SolveBand(double[] L, int n, int bw, double[] b, int d)
        {
            int stride = bw + 1;
            Parallel.For(0, d, k =>
            {
                // forward: L y = b
                for (int i = 0; i < n; i++)
                {
                    double s = b[i * d + k];
                    for (int j = Math.Max(0, i - bw); j < i; j++) s -= L[i * stride + (j - i + bw)] * b[j * d + k];
                    b[i * d + k] = s / L[i * stride + bw];
                }

                // backward: Lᵀ x = y
                for (int i = n - 1; i >= 0; i--)
                {
                    double s = b[i * d + k];
                    int jEnd = Math.Min(n - 1, i + bw);
                    for (int j = i + 1; j <= jEnd; j++) s -= L[j * stride + (i - j + bw)] * b[j * d + k];
                    b[i * d + k] = s / L[i * stride + bw];
                }
            });
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
