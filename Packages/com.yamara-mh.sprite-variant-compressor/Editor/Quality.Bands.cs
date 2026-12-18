using System;

namespace SpriteVariantCompressor.Editor
{
    public static partial class Quality
    {
        /// <summary>境目の線とみなす段差 (元画像の変化を除いた、境目の両側 3 画素の平均の差、ΔE)。</summary>
        public const float BandStep = 3f;

        /// <summary>
        /// なめらかな所の境目の線: 元画像がなめらかな所 (まわり 9 × 9 で、均した色の 1 画素ごとの変化が ΔE 3 未満) のうち、描画結果だけに
        /// ΔE 3 を超える段差のある画素の割合。境目をはさむ 3 × 5 画素の平均どうしを比べるので、1 画素ごとのノイズでは増えない。
        /// 引数は乗算済み RGBA (0〜1)。なめらかな所がごく狭いときは、不透明な画素の 0.5 % を分母にする。
        /// </summary>
        public static float BandRatio(float[] o, float[] d, int W, int H)
        {
            const int R = 4;
            if (W < 12 || H < 12) return 0;
            int N = W * H;
            var lo = new float[N * 3];
            var bad = new bool[N];
            long opaque = 0;
            for (int p = 0; p < N; p++)
            {
                float a = o[p * 4 + 3];
                if (a < 0.998f) { bad[p] = true; continue; }
                opaque++;
                SpriteVariantBuilder.DiceLayout.ToLab(o[p * 4], o[p * 4 + 1], o[p * 4 + 2], out lo[p * 3], out lo[p * 3 + 1], out lo[p * 3 + 2]);
            }

            if (opaque == 0) return 0;
            // 3 × 3 の平均の隣どうしの差が大きい画素を除く
            var m = new float[N * 3];
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int p = y * W + x;
                    for (int c = 0; c < 3; c++)
                    {
                        float s = 0;
                        for (int dy = -W; dy <= W; dy += W) s += lo[(p + dy - 1) * 3 + c] + lo[(p + dy) * 3 + c] + lo[(p + dy + 1) * 3 + c];
                        m[p * 3 + c] = s / 9f;
                    }
                }

            float D2(int p, int q)
            {
                float a = m[p * 3] - m[q * 3], b = m[p * 3 + 1] - m[q * 3 + 1], c = m[p * 3 + 2] - m[q * 3 + 2];
                return a * a + b * b + c * c;
            }

            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int p = y * W + x;
                    if (bad[p]) continue;
                    if (x < 1 || y < 1 || x >= W - 2 || y >= H - 2 || D2(p, p + 1) >= 9f || D2(p, p + W) >= 9f) bad[p] = true;
                }

            // まわり 9 × 9 に除く画素が無い所だけ (累積和)
            var sum = new int[(W + 1) * (H + 1)];
            for (int y = 0; y < H; y++)
                for (int x = 0, row = 0; x < W; x++)
                {
                    if (bad[y * W + x]) row++;
                    sum[(y + 1) * (W + 1) + x + 1] = sum[y * (W + 1) + x + 1] + row;
                }

            var ld = new float[N * 3];
            for (int p = 0; p < N; p++)
            {
                float a = d[p * 4 + 3];
                if (o[p * 4 + 3] < 0.998f || a <= 0) continue;
                SpriteVariantBuilder.DiceLayout.ToLab(d[p * 4] / a, d[p * 4 + 1] / a, d[p * 4 + 2] / a, out ld[p * 3], out ld[p * 3 + 1], out ld[p * 3 + 2]);
            }

            long smooth = 0, band = 0;
            for (int y = R; y < H - R; y++)
                for (int x = R; x < W - R; x++)
                {
                    int x0 = x - R, x1 = x + R + 1, y0 = (y - R) * (W + 1), y1 = (y + R + 1) * (W + 1);
                    if (sum[y1 + x1] - sum[y1 + x0] - sum[y0 + x1] + sum[y0 + x0] > 0) continue;
                    smooth++;
                    int p = y * W + x;
                    for (int dir = 0; dir < 2; dir++)
                    {
                        int along = dir == 0 ? 1 : W, side = dir == 0 ? W : 1;
                        float e = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            float s = 0;
                            for (int j = -2; j <= 2; j++)
                                for (int i = -2; i <= 0; i++)
                                {
                                    int q0 = (p + j * side + i * along) * 3 + c, q1 = q0 + 9 * along;
                                    s += ld[q1] - lo[q1] - (ld[q0] - lo[q0]);
                                }

                            s /= 15f;
                            e += s * s;
                        }

                        if (e <= BandStep * BandStep) continue;
                        band++;
                        break;
                    }
                }

            return band == 0 ? 0 : band / (float)Math.Max(smooth, Math.Max(1, opaque / 200));
        }
    }
}
