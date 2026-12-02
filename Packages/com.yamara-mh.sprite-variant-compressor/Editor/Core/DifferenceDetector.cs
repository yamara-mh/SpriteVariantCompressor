using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>
    /// 色違いごとに異なる部分 (他の色違いの色からは予測できない画素) を検出する。
    ///
    /// 色違い k について、k 以外の色違いの色だけで小さな SOM を学習し、各画素を最も近いノードに割り当てる。
    /// 同じノードに集まった画素の「k の色」の中央値を予測値とし、実際の色との差が大きい画素を k だけの差分とみなす。
    /// (他の色違いでは無地なのに k だけマークがある、といった画素が該当する)
    /// </summary>
    public static class DifferenceDetector
    {
        /// <param name="x">画素ごとの特徴 (n * groups * 4)。グループ = バリアント。</param>
        /// <returns>色違いごとの差分マスク (w*h)</returns>
        public static bool[][] Detect(float[] x, int w, int h, int groups, IList<int> opaque, float threshold,
            int minSize, int dilate, int seed, bool useGpu = false) => Detect(x, w, h, groups, opaque, threshold, minSize, dilate, seed, out _, useGpu);

        /// <param name="residual">色違いごとの、予測した色との差 (画素ごと。どれかのチャンネルの差の最大、0〜1)。</param>
        public static bool[][] Detect(float[] x, int w, int h, int groups, IList<int> opaque, float threshold,
            int minSize, int dilate, int seed, out float[][] residual, bool useGpu = false, int grid = 16, int onlyFrom = -1)
        {
            int n = w * h;
            const int gs = 4;
            int d = groups * gs;
            var masks = new bool[groups][];
            residual = new float[groups][];
            for (int k = 0; k < groups; k++)
            {
                masks[k] = new bool[n];
                residual[k] = new float[n];
            }

            if (groups < 2 || opaque.Count < 16) return masks;

            int count = opaque.Count;
            int od = (groups - 1) * gs;
            var rng = new Random(seed);

            for (int k = 0; k < groups; k++)
            {
                if (onlyFrom >= 0 && k < onlyFrom) continue; // 予測しなくてよい段
                // k 以外のバリアントの特徴
                var other = new float[count * od];
                for (int i = 0; i < count; i++)
                {
                    int src = opaque[i] * d, dst = i * od;
                    for (int g = 0, o = 0; g < groups; g++)
                    {
                        if (g == k) continue;
                        Array.Copy(x, src + g * gs, other, dst + o, gs);
                        o += gs;
                    }
                }

                int s = Math.Min(count, 20000);
                var sample = new float[s * od];
                for (int i = 0; i < s; i++)
                {
                    int j = s == count ? i : rng.Next(count);
                    Array.Copy(other, j * od, sample, i * od, od);
                }

                int g16 = grid;
                var som = SomEmbedding.Train(sample, s, od, g16, 15, 0.6f, useGpu: useGpu);
                var bmu = new int[count];
                som.FindBmuAll(other, count, bmu, null, useGpu);

                // ノードごとに k の色の中央値
                int nodes = g16 * g16;
                var start = new int[nodes + 1];
                for (int i = 0; i < count; i++) start[bmu[i] + 1]++;
                for (int i = 0; i < nodes; i++) start[i + 1] += start[i];
                var order = new int[count];
                var fill = (int[])start.Clone();
                for (int i = 0; i < count; i++) order[fill[bmu[i]]++] = i;

                var median = new float[nodes * gs];
                Parallel.For(0, nodes, node =>
                {
                    int a = start[node], b = start[node + 1];
                    if (b <= a) return;
                    var vals = new float[b - a];
                    for (int c = 0; c < gs; c++)
                    {
                        for (int t = a; t < b; t++) vals[t - a] = x[opaque[order[t]] * d + k * gs + c];
                        Array.Sort(vals);
                        median[node * gs + c] = vals[vals.Length / 2];
                    }
                });

                var raw = new bool[n];
                for (int i = 0; i < count; i++)
                {
                    int p = opaque[i];
                    float r = 0;
                    for (int c = 0; c < gs; c++)
                        r = Math.Max(r, Math.Abs(x[p * d + k * gs + c] - median[bmu[i] * gs + c]));
                    raw[p] = r > threshold;
                    residual[k][p] = r;
                }

                masks[k] = Dilate(RemoveSmall(raw, w, h, minSize), w, h, dilate);
            }

            return masks;
        }

        static bool[] RemoveSmall(bool[] m, int w, int h, int minSize)
        {
            var result = new bool[m.Length];
            var visited = new bool[m.Length];
            var stack = new Stack<int>();
            var comp = new List<int>();
            for (int i = 0; i < m.Length; i++)
            {
                if (!m[i] || visited[i]) continue;
                comp.Clear();
                stack.Push(i);
                visited[i] = true;
                while (stack.Count > 0)
                {
                    int p = stack.Pop();
                    comp.Add(p);
                    int px = p % w, py = p / w;
                    if (px > 0) Visit(p - 1);
                    if (px < w - 1) Visit(p + 1);
                    if (py > 0) Visit(p - w);
                    if (py < h - 1) Visit(p + w);
                }

                if (comp.Count >= minSize)
                    foreach (int p in comp) result[p] = true;
            }

            return result;

            void Visit(int q)
            {
                if (!m[q] || visited[q]) return;
                visited[q] = true;
                stack.Push(q);
            }
        }

        static bool[] Dilate(bool[] m, int w, int h, int r)
        {
            if (r <= 0) return m;
            var result = new bool[m.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!m[y * w + x]) continue;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = y + dy;
                        if (yy < 0 || yy >= h) continue;
                        for (int dx = -r; dx <= r; dx++)
                        {
                            int xx = x + dx;
                            if (xx < 0 || xx >= w) continue;
                            result[yy * w + xx] = true;
                        }
                    }
                }

            return result;
        }
    }
}
