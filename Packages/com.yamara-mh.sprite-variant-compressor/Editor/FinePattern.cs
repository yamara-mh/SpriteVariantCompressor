using System;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 繊細な模様 (1〜2 画素ごとに明暗が入れ替わる織り目・斜線・格子) を探す。縮小すると、画素の並びと模様の並びがずれて、つぶれる・別の模様に化ける。
    /// 両どなりのどちらより明るい (暗い) 画素を「筋」とし、まわりが筋で埋まっている所だけを模様とみなす。1 本の輪郭線・文字は、まわりに筋が少ないので数えない。
    /// </summary>
    internal static class FinePattern
    {
        /// <summary>まわりを見る幅 (画素、ガウスの標準偏差) と、筋の埋まり具合 (0〜1) の下限・そこから完全に模様とみなすまでの幅。</summary>
        const float Sigma = 3.5f, FillMin = 0.42f, FillWidth = 0.12f;

        /// <summary>検出の強さ (1〜100) から、模様とみなす明暗差 (0〜1) の下限。50 で 0.04、25 増えるごとに半分。</summary>
        internal static float Threshold(int strength) => 0.16f * Mathf.Pow(2f, -Mathf.Clamp(strength, 1, 100) / 25f);

        /// <summary>画素ごとの、模様の明暗差 (0〜1。模様でなければ 0)。f = 乗算済み RGBA。</summary>
        internal static float[] Map(float[] f, int W, int H)
        {
            int n = W * H;
            var y = new float[n];
            for (int q = 0; q < n; q++) y[q] = 0.299f * f[q * 4] + 0.587f * f[q * 4 + 1] + 0.114f * f[q * 4 + 2];
            float[] r = new float[n], r2 = new float[n];
            Parallel.For(0, H, j =>
            {
                for (int i = 0; i < W; i++)
                {
                    int q = j * W + i;
                    float m = 0, c = y[q];
                    for (int d = 0; d < 4; d++)
                    {
                        int dx = d == 1 ? 0 : 1, dy = d == 0 ? 0 : d == 3 ? -1 : 1;
                        if (i - dx < 0 || i + dx >= W || j - Math.Abs(dy) < 0 || j + Math.Abs(dy) >= H) continue;
                        float a = c - y[q - dx - dy * W], b = c - y[q + dx + dy * W];
                        if (a * b > 0) m = Math.Max(m, Math.Min(Math.Abs(a), Math.Abs(b)));
                    }

                    r[q] = m;
                    r2[q] = m * m;
                }
            });
            EdgeSmooth.Smooth(ref r, W, H, Sigma);
            EdgeSmooth.Smooth(ref r2, W, H, Sigma);
            for (int q = 0; q < n; q++)
            {
                // 2 乗の平均 / 平均 = 筋の濃さの (濃い所を重くした) 平均、平均の 2 乗 / 2 乗の平均 = 筋の埋まり具合
                float fill = r[q] * r[q] / Math.Max(r2[q], 1e-9f);
                r[q] = r2[q] / Math.Max(r[q], 1e-5f) * Mathf.Clamp01((fill - FillMin) / FillWidth);
            }

            return r;
        }

        /// <summary>ブロック (x0, y0)–(x1, y1) の値: 大きい方から 1 / part (模様は 3 分の 1) の画素の平均。</summary>
        internal static float Block(float[] map, int W, int x0, int y0, int x1, int y1, int part = 3)
        {
            var v = new float[(x1 - x0) * (y1 - y0)];
            int c = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++) v[c++] = map[y * W + x];
            Array.Sort(v);
            int m = Math.Max(1, c / part);
            float s = 0;
            for (int i = c - m; i < c; i++) s += v[i];
            return s / m;
        }
    }
}
