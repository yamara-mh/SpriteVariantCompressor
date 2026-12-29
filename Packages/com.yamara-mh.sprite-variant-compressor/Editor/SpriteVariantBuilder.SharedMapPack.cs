using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // カラーシフトのカラーシフト区画の仕上げ: 絵柄の濃淡 (コントラスト) を保つ補正と、圧縮の形式の選択
    public static partial class SpriteVariantBuilder
    {
        const float ContrastStrength = 1.5f; // 弱くなった濃淡をどれだけ戻すか (1 で計算どおり。倍率は格子の点の間でならされて届かないので少し強める)
        const float ContrastLimit = 1.6f;    // 濃淡を強める倍率の上限
        const int ContrastRadius = 7;        // 濃淡を見る範囲 (2 回かける箱型の平均の半径。画素)
        const int MapHeightLimit = 4096;
        /// <summary>圧縮するとき、点の数を圧縮のブロックの倍数に増やす (測るときの比べ用)。</summary>
        internal static bool FillMapBlocks = true;
        // 自動で圧縮してよい画質の低下 (地図で描く所の FLIP の平均、dB): 全体の平均・1 枚の絵・目立つブロック (上位 1 %) の差
        const double MapAutoMeanDb = 1.0, MapAutoWorstDb = 1.3;
        const float MapAutoBlockRise = 0.01f;

        /// <summary>
        /// 絵柄の濃淡を保つように地図を直す。最小二乗は、基準の絵と細部が少しでも違うと (圧縮のノイズも)、誤差を減らすために倍率を小さく見積もるので、
        /// 色は合っていても濃淡が弱くなる (基準の絵に引っ張られて見える)。描いた絵の濃淡が元画像より弱く、絵柄が似ている所だけ、目標の濃淡を強めて解き直す。
        /// </summary>
        internal static Color32[] KeepContrast(Color32[] map, float[] A, float[] T, float[] weight, int W, int H, int nx, int ny, bool white, float smooth = MapSmooth)
        {
            int N = W * H;
            var P = Predict(map, nx, ny, A, W, H);
            const int F = 9; // 重み、P の r・g・b、P・T の明るさ、その 2 乗と積
            var v = new float[N * F];
            Parallel.For(0, H, y =>
            {
                for (int i = y * W; i < (y + 1) * W; i++)
                {
                    float w = weight[i];
                    if (w <= 0) continue;
                    int o = i * 3, q = i * F;
                    float p = Luma(P[o], P[o + 1], P[o + 2]), t = Luma(T[o], T[o + 1], T[o + 2]);
                    (v[q], v[q + 1], v[q + 2], v[q + 3]) = (w, w * P[o], w * P[o + 1], w * P[o + 2]);
                    (v[q + 4], v[q + 5], v[q + 6], v[q + 7], v[q + 8]) = (w * p, w * t, w * p * p, w * t * t, w * p * t);
                }
            });
            for (int i = 0; i < 2; i++) v = BoxBlur(v, W, H, F, ContrastRadius);
            var goal = (float[])T.Clone();
            Parallel.For(0, H, y =>
            {
                for (int i = y * W; i < (y + 1) * W; i++)
                {
                    int o = i * 3, q = i * F;
                    if (weight[i] <= 0 || v[q] <= 1e-6f) continue;
                    float n = 1f / v[q], mp = v[q + 4] * n, mt = v[q + 5] * n;
                    const float Noise = 1f / (255f * 255f);
                    float vp = Math.Max(0, v[q + 6] * n - mp * mp) + Noise, vt = Math.Max(0, v[q + 7] * n - mt * mt) + Noise;
                    float corr = (v[q + 8] * n - mp * mt) / Mathf.Sqrt(vp * vt), k = Mathf.Clamp01((corr - 0.3f) / 0.4f);
                    float rise = ContrastStrength * (Mathf.Clamp(Mathf.Sqrt(vt / vp), 1f, ContrastLimit) - 1f) * k * k * (3 - 2 * k);
                    if (rise <= 0) continue;
                    for (int c = 0; c < 3; c++) goal[o + c] += rise * (P[o + c] - v[q + 1 + c] * n);
                }
            });
            return FitMap(A, goal, weight, W, H, nx, ny, white, smooth);
        }

        static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

        /// <summary>半径 r の箱型の平均 (画素ごとに F 個の値。外側は 0 とみなす)。</summary>
        static float[] BoxBlur(float[] v, int W, int H, int F, int r)
        {
            float[] a = new float[v.Length], b = new float[v.Length];
            float inv = 1f / (2 * r + 1);
            void Line(float[] from, float[] to, int start, int step, int n)
            {
                for (int f = 0; f < F; f++)
                {
                    double s = 0;
                    for (int i = 0; i < Math.Min(r, n); i++) s += from[start + i * step + f];
                    for (int i = 0; i < n; i++)
                    {
                        if (i + r < n) s += from[start + (i + r) * step + f];
                        if (i - r - 1 >= 0) s -= from[start + (i - r - 1) * step + f];
                        to[start + i * step + f] = Math.Max(0f, (float)s) * inv;
                    }
                }
            }

            Parallel.For(0, H, y => Line(v, a, y * W * F, F, W));
            Parallel.For(0, W, x => Line(a, b, x * F, W * F, H));
            return b;
        }

        /// <summary>地図 1 枚を、圧縮のブロックの倍数まで端の値を複製して広げた大きさ (となりの絵の地図の値が混ざらないように)。</summary>
        internal static (int w, int h) MapStride(int nx, int ny, SVCMapFormat f)
        {
            int b = Math.Max(1, (int)f);
            return ((nx + b - 1) / b * b, (ny + b - 1) / b * b);
        }

        /// <summary>縦に n 枚並べた地図 (1 枚 nx × ny) を、1 枚ずつ sx × sy へ広げる。</summary>
        internal static Color32[] PadMap(Color32[] map, int nx, int ny, int n, int sx, int sy)
        {
            var o = new Color32[sx * sy * n];
            for (int k = 0; k < n; k++)
                for (int y = 0; y < sy; y++)
                    for (int x = 0; x < sx; x++) o[(k * sy + y) * sx + x] = map[(k * ny + Math.Min(y, ny - 1)) * nx + Math.Min(x, nx - 1)];
            return o;
        }

        /// <summary>地図を圧縮して展開した値 (並びは元のまま)。raw = 広げた配置で圧縮したデータ。</summary>
        internal static Color32[] CompressMap(Color32[] map, int nx, int ny, int n, SVCMapFormat f, int quality, out byte[] raw)
        {
            var (sx, sy) = MapStride(nx, ny, f);
            var dec = TextureUtil.CompressAndDecode(PadMap(map, nx, ny, n, sx, sy), sx, sy * n, SVCFormats.ToTextureFormat((SVCPaletteFormat)(int)f), quality, out string error, out raw);
            if (dec == null) throw new InvalidOperationException(f + ": " + error);
            var o = new Color32[map.Length];
            for (int k = 0; k < n; k++)
                for (int y = 0; y < ny; y++) Array.Copy(dec, (k * sy + y) * sx, o, (k * ny + y) * nx, nx);
            return o;
        }

        /// <summary>
        /// 地図の圧縮の形式を決めて data に入れる。自動なら、圧縮した地図で描いて FLIP を比べ、画質があまり下がらない (平均 1 dB まで) 中で一番粗い形式にする。
        /// solve = 縦に並べた地図 (rows 枚 × layers) を、となりの点との差の重みを決めて解く (圧縮する地図はなめらかにする)。A = 基準の絵、T = 段ごとの元画像、aA・aT = 不透明度 (null = 不透明)、skip = 専用のブロックの画素 (null = 無い)。
        /// </summary>
        static void PackMap(SvcSetData data, Func<float, int, int, Color32[]> solve, int nx, int ny, int layers, SpriteVariantBuildSettings settings,
            float[] A, float[][] T, float[] aA, float[][] aT, bool[][] skip, int W, int H, System.Text.StringBuilder log)
        {
            int rows = T.Length, n = rows * layers;
            const int B = 16;
            int gx = (W + B - 1) / B, gy = (H + B - 1) / B;
            var truth = T.Select((t, r) => ToRgba(t, aT[r])).ToArray();

            // 描いた絵の差: 段ごとの FLIP の平均と、目立つブロック (上位 1 %) の目立ち度
            (double[] mean, float block) Error(Color32[] m, int nx, int ny)
            {
                var mean = new double[rows];
                float block = 0;
                for (int r = 0; r < rows; r++)
                {
                    var one = new Color32[nx * ny * layers];
                    for (int l = 0; l < layers; l++) Array.Copy(m, (l * rows + r) * nx * ny, one, l * nx * ny, nx * ny);
                    var flip = Flip.Map(truth[r], ToRgba(Predict(one, nx, ny, A, W, H), aA), W, H);
                    double sum = 0, used = 0;
                    for (int i = 0; i < flip.Length; i++)
                    {
                        if (skip?[r] != null && skip[r][i] || aT[r] != null && aT[r][i] <= 0) flip[i] = 0;
                        else (sum, used) = (sum + flip[i], used + 1);
                    }

                    mean[r] = sum / Math.Max(1, used) + 1e-4;
                    var score = BlockScore(flip, W, H, B, gx, gy).OrderByDescending(v => v).ToArray();
                    block = Math.Max(block, score[score.Length / 100]);
                }

                return (mean, block);
            }

            // 圧縮した地図: なめらかさの違う地図をそれぞれ圧縮して、描いた絵の差が小さい方を使う
            // 間隔が自動なら、点の数を圧縮のブロックの倍数に増やす (端数は埋め草になるだけなので、同じ容量で点を増やせる)
            var smooth = new System.Collections.Generic.Dictionary<(int, int), Color32[][]>();
            (int nx, int ny) Nodes(SVCMapFormat f) => FillMapBlocks && settings.sharedMapCell <= 0 ? MapStride(nx, ny, f) : (nx, ny);
            (Color32[] map, byte[] raw, double[] mean, float block) Pack(SVCMapFormat f)
            {
                var (px, py) = Nodes(f);
                if (!smooth.TryGetValue((px, py), out var solved)) smooth[(px, py)] = solved = MapSmoothPacked.Select(v => solve(v, px, py)).ToArray();
                return solved.Select(m =>
                {
                    var dec = CompressMap(m, px, py, n, f, settings.compressionQuality, out var bytes);
                    var (mean, block) = Error(dec, px, py);
                    return (dec, bytes, mean, block);
                }).OrderBy(x => x.mean.Average()).First();
            }

            bool Fits(SVCMapFormat f) => MapStride(nx, ny, f).h * n <= MapHeightLimit;
            var pick = SVCMapFormat.Uncompressed;
            Color32[] use = null;
            byte[] raw = null;
            string note = null;
            if (settings.sharedMapFormat > SVCMapFormat.Uncompressed)
            {
                if (Fits(settings.sharedMapFormat)) (use, raw, _, _) = Pack(pick = settings.sharedMapFormat);
                else note = SVCLoc.T("カラーシフト区画の圧縮: 枚数が多く、選んだ形式では大きさの上限を超えるので、無圧縮にしました。", "Color shift grid compression: with this many images the chosen format exceeds the size limit, so the grid is uncompressed.");
            }
            else if (settings.sharedMapFormat == SVCMapFormat.Auto && nx * ny > 4) // 2 × 2 点 (共通の絵が基準) は、圧縮しても数百バイトしか減らない
            {
                Progress(SVCLoc.T("カラーシフト区画の圧縮を選んでいます", "Choosing the color shift grid compression"), 0.82f);
                use = solve(MapSmooth, nx, ny);
                var (mean0, block0) = Error(use, nx, ny);
                foreach (var f in MapFormats)
                {
                    if (!Fits(f)) break;
                    var (dec, bytes, mean, block) = Pack(f);
                    var drop = mean.Select((v, r) => 20 * Math.Log10(v / mean0[r])).ToArray();
                    log.AppendLine($"  map {f}: {drop.Average():F2} dB lower (worst image {drop.Max():F2}), top blocks {block0:F3} -> {block:F3}, {bytes.Length} B");
                    if (drop.Average() > MapAutoMeanDb || drop.Max() > MapAutoWorstDb || block > block0 + MapAutoBlockRise) break;
                    (pick, use, raw) = (f, dec, bytes);
                }
            }

            use ??= solve(MapSmooth, nx, ny);
            if (pick > SVCMapFormat.Uncompressed) (nx, ny) = Nodes(pick);
            (data.mapNodesX, data.mapNodesY, data.mapWidth, data.mapHeight) = (nx, ny, nx, ny * n);
            (data.mapWhite, data.mapTone) = (layers > 1, layers > 1);
            data.mapPng = TextureUtil.EncodePng(use, nx, ny * n);
            (data.mapFormat, data.mapAstc) = (pick, raw);
            data.report.paletteBytes = raw?.Length ?? use.Length * 4;
            if (note != null) data.report.notes += "\n" + note;
        }

        /// <summary>自動で試す地図の圧縮の形式 (粗くなる順)。</summary>
        static readonly SVCMapFormat[] MapFormats =
        {
            SVCMapFormat.ASTC_4x4, SVCMapFormat.ASTC_5x5, SVCMapFormat.ASTC_6x6, SVCMapFormat.ASTC_8x8, SVCMapFormat.ASTC_10x10, SVCMapFormat.ASTC_12x12,
        };

        /// <summary>地図の、配布時 (LZ4 圧縮後) の大きさ。</summary>
        static long MapDistBytes(SvcSetData data) =>
            TextureUtil.Lz4HcSize(data.mapAstc ?? data.MapPixels(out _, out _).SelectMany(c => new[] { c.r, c.g, c.b, c.a }).ToArray());
    }
}
