using System;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 画質評価。乗算済みアルファで黒・灰・白の背景に合成した結果の PSNR (3 背景の平均) を計算する。
    /// 誤差は、元画像か再構成画像のどちらかが不透明な画素の分を足し、元画像の不透明な画素の数で割る (SSIM・FLIP・区画・目立つ点も同じ)。
    /// 描いた画素の数で割ると、輪郭の外にごく薄いごみが出るほど平均が薄まり、画質が良く見えてしまう。
    /// </summary>
    public static partial class Quality
    {
        /// <summary>
        /// 今のビルドの画質の測り方 (ビルドの最初に決める。ビルドは 1 つずつ動く)。SSIM・FLIP でも値は dB、区画ごとの値も同じ測り方。
        /// </summary>
        public static SVCMetric Metric = SVCMetric.Psnr;
        public static SVCMetric UsedMetric => Metric == SVCMetric.Psnr || Metric == SVCMetric.Flip ? Metric : SVCMetric.Ssim;

        /// <summary>区画: 元画像の範囲 (ox, oy, w, h) を N × N に分けたもの。</summary>
        public readonly struct Grid
        {
            public const int N = 6;
            readonly int _ox, _oy, _w, _h;

            public Grid(int ox, int oy, int w, int h)
            {
                _ox = ox;
                _oy = oy;
                _w = Math.Max(1, w);
                _h = Math.Max(1, h);
            }

            /// <summary>画素 (x, y) の区画の番号 (範囲の外は -1)。</summary>
            public int Cell(int x, int y)
            {
                int cx = x - _ox, cy = y - _oy;
                if (cx < 0 || cy < 0 || cx >= _w || cy >= _h) return -1;
                return cy * N / _h * N + cx * N / _w;
            }

            /// <summary>区画の画素数。</summary>
            public int Area => _w * _h / (N * N);
            public int Width => _w;
            public int Left => _ox;
        }

        /// <summary>区画の PSNR の上限 (ベタ塗りなど、ほぼ誤差の無い区画どうしの差が極端にならないように)。</summary>
        const float MaxCellPsnr = 60f;

        /// <summary>
        /// 区画を測るのに要る、元画像の不透明な画素の数 (区画の 5 %)。これより少ない区画は測らない: わずかな画素で割ると値が大きくぶれる。
        /// そこに出たごみは、全体の値と目立つ点の割合に入る。元画像だけで決まるので、このセットと目安でいつも同じ区画を測る。
        /// </summary>
        static long MinCount(Grid grid) => Math.Max(16, grid.Area / 20);

        /// <summary>
        /// 誤差の合計を割る数: 元画像の不透明な画素の数 opaque。元画像が全部透明なのに何か描かれた (error &gt; 0) ときは 1
        /// (ごみだけの絵を「誤差なし」にしない)。0 = 比べる画素が無い。
        /// </summary>
        static long Divisor(long opaque, double error) => opaque > 0 ? opaque : error > 0 ? 1 : 0;

        /// <summary>区画ごとの誤差の集計。</summary>
        sealed class Cells
        {
            readonly double[] _acc = new double[Grid.N * Grid.N * 3];
            readonly long[] _count = new long[Grid.N * Grid.N];
            readonly Grid _grid;

            public Cells(Grid grid) => _grid = grid;

            /// <summary>1 行分 (区画の列ごとに 2 乗誤差 3・画素数) を足す。</summary>
            public void AddRow(int y, double[] row, int o)
            {
                int cy = _grid.Cell(_grid.Left, y);
                if (cy < 0) return;
                for (int x = 0; x < Grid.N; x++)
                {
                    for (int i = 0; i < 3; i++) _acc[(cy + x) * 3 + i] += row[o + x * 4 + i];
                    _count[cy + x] += (long)row[o + x * 4 + 3];
                }
            }

            /// <summary>区画ごとの PSNR (元画像の不透明な画素が少なすぎる区画は NaN)。</summary>
            public float[] Result()
            {
                var r = new float[_count.Length];
                long min = MinCount(_grid);
                for (int c = 0; c < r.Length; c++)
                    r[c] = _count[c] < min ? float.NaN : Math.Min(MaxCellPsnr, ToPsnr(new[] { _acc[c * 3], _acc[c * 3 + 1], _acc[c * 3 + 2] }, _count[c]));
                return r;
            }
        }

        /// <summary>NaN を除いた中央値 (無ければ NaN)。</summary>
        public static float Median(float[] v)
        {
            if (v == null) return float.NaN;
            var a = v.Where(x => !float.IsNaN(x) && !float.IsInfinity(x)).OrderBy(x => x).ToArray();
            if (a.Length == 0) return float.NaN;
            return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) * 0.5f;
        }

        /// <summary>NaN を除いた最小値 (無ければ NaN)。</summary>
        public static float Min(float[] v)
        {
            if (v == null) return float.NaN;
            var a = v.Where(x => !float.IsNaN(x) && !float.IsInfinity(x)).ToArray();
            return a.Length == 0 ? float.NaN : a.Min();
        }

        /// <summary>元画像を直接圧縮したもの (ストレートアルファ) の PSNR。cells は区画ごとの PSNR。</summary>
        public static float PsnrStraight(Color32[] original, Color32[] decoded, Grid grid, out float[] cells) =>
            PsnrStraight(original, decoded, grid, out cells, out _, out _);

        /// <summary>同上。spots = 色の差が大きい画素の割合 (PsnrReconstruction と同じ決め方)。</summary>
        public static float PsnrStraight(Color32[] original, Color32[] decoded, Grid grid, out float[] cells, out float spots, out float bands)
        {
            return Compare(original, decoded, null, Math.Max(1, grid.Width), grid, out cells, out spots, out bands);
        }

        /// <summary>同上。平均の画質だけ (境目の線の割合を測らない分、速い)。</summary>
        internal static float MeanStraight(Color32[] original, Color32[] decoded, Grid grid) =>
            Compare(original, decoded, null, Math.Max(1, grid.Width), grid, out _, out _, out _, false);

        /// <summary>元の絵と描画結果 (decoded = ストレートアルファ、または px = 乗算済み) を比べる。</summary>
        static float Compare(Color32[] original, Color32[] decoded, Unity.Mathematics.float4[] px, int W, Grid grid, out float[] cells, out float spots, out float bands, bool withBands = true)
        {
            int n = original.Length, H = n / W;
            float[] oP = BurstOps.Rent(n * 4), dP = BurstOps.Rent(n * 4);
            var rows = BurstOps.Diff(original, decoded, px, oP, dP, W, grid.Left, grid.Width, out int len);
            var acc = new double[3];
            var cs = new Cells(grid);
            long count = 0, spot = 0;
            for (int y = 0, o = 0; o < rows.Length; y++, o += len)
            {
                for (int i = 0; i < 3; i++) acc[i] += rows[o + i];
                count += (long)rows[o + 3];
                spot += (long)rows[o + 4];
                cs.AddRow(y, rows, o + 5);
            }

            count = Divisor(count, acc[0] + acc[1] + acc[2]);
            cells = cs.Result();
            spots = count > 0 ? Math.Min(1f, spot / (float)count) : 0;
            bands = withBands && count > 0 ? BandRatio(oP, dP, W, H) : 0;
            float res = count > 0 && UsedMetric != SVCMetric.Psnr ? OtherMetric(oP, dP, W, H, grid, out cells) : ToPsnr(acc, count);
            BurstOps.Return(oP, dP);
            if (px != null) BurstOps.Return(px);
            return res;
        }

        /// <summary>再構成に使うもの: 元画像の画素の中心 → インデックス画像の連続座標 (x, y の組。x &lt; 0 = 描かれない)、インデックス・パレット。</summary>
        public sealed class ReconSource
        {
            public readonly float[] pos;
            public readonly int width, height, G;
            public readonly Color32[] index, palette;
            /// <summary>色違いごとのブロックがあるとき、色違い (段) ごとの座標 (null = pos を共通に使う)。</summary>
            public float[][] posByVariant;
            /// <summary>パレットを読む位置を整数に丸める (シェーダーの SVC_FLAG_SNAP)。</summary>
            public bool snap;
            /// <summary>補間しない (フィルターモードがポイント): 一番近い 1 テクセルを読む (シェーダーの SVC_Texel(floor(p + 0.5)))。</summary>
            public bool point;
            /// <summary>拡大して描く所 (テクセルが画素より大きい所) は FSR 1 (EASU) で補間する (シェーダーの SVC_Easu)。</summary>
            public bool easu;
            /// <summary>FSR 1 で描く所: 1 画素あたりのテクセルがこれ以下 (設定の easuMaxScale)。</summary>
            public float easuMaxScale = 0.99f;
            /// <summary>画素ごとの、FSR 1 を使わずバイリニアで描く印 (null = 無し。色違いごと。1 つだけなら全部の色違いで共通)。</summary>
            public bool[][] bilinear;
            internal bool[] Bilinear(int variant) => bilinear == null || bilinear.Length == 0 ? null : bilinear[variant < bilinear.Length ? variant : 0];

            /// <summary>色違い variant の座標。</summary>
            internal float[] Pos(int variant) => posByVariant != null && variant < posByVariant.Length ? posByVariant[variant] : pos;

            public ReconSource(float[] pos, int width, int height, Color32[] index, Color32[] palette, int G)
            {
                this.pos = pos;
                this.width = width;
                this.height = height;
                this.index = index;
                this.palette = palette;
                this.G = G;
            }
        }

        /// <summary>
        /// インデックス (展開後) + パレットから、シェーダーと同じ計算 (4 テクセルのバイリニア) で色を再構成して PSNR を求める。
        /// palette = null ならパレットを使わない (インデックスが色そのもの)。cells は区画ごとの PSNR。
        /// spots = 色の差が大きい画素 (どれかの背景で RGB の RMS が 25 % 超) の割合 (小さくても目立つ点)。bands = なめらかな所の境目の線 (BandRatio)。
        /// </summary>
        public static float PsnrReconstruction(Color32[] original, int W, int H, ReconSource src, int variant, Grid grid, out float[] cells, out float spots, out float bands)
        {
            return Compare(original, null, BurstOps.Recon(src, src.Pos(variant), W, variant), W, grid, out cells, out spots, out bands);
        }

        /// <summary>
        /// 作り方の候補どうしを比べるための画質 (dB)。全体の値は PsnrReconstruction と同じ
        /// (元画像の不透明な画素の数で割る)。区画・目立つ点・境目の線は測らないので速い。
        /// </summary>
        internal static double Score(Color32[] original, int W, ReconSource src, int variant)
        {
            int n = original.Length;
            var px = BurstOps.Recon(src, src.Pos(variant), W, variant);
            float[] oP = BurstOps.Rent(n * 4), dP = BurstOps.Rent(n * 4);
            var rows = BurstOps.Diff(original, null, px, oP, dP, W, 0, W, out int len);
            long opaque = 0;
            foreach (var c in original) if (c.a > 0) opaque++;
            double res;
            if (UsedMetric == SVCMetric.Psnr)
            {
                var acc = new double[3];
                for (int o = 0; o < rows.Length; o += len)
                    for (int i = 0; i < 3; i++) acc[i] += rows[o + i];
                res = ToPsnr(acc, opaque);
            }
            else
            {
                bool flip = UsedMetric == SVCMetric.Flip;
                var map = flip ? Flip.Map(oP, dP, W, n / W) : SsimMap(oP, dP, W, n / W);
                double sum = 0;
                for (int i = 0; i < n; i++)
                    if (oP[i * 4 + 3] > 0 || dP[i * 4 + 3] > 0) sum += flip ? map[i] : 1 - map[i];
                sum /= Math.Max(1, opaque);
                res = flip ? FlipToDb(sum) : ToDb(1 - sum);
            }

            BurstOps.Return(oP, dP);
            BurstOps.Return(px);
            return res;
        }

        /// <summary>
        /// 描画結果: 段 variant を等倍で描いた絵 (ストレートアルファ。W × H の範囲 (ox, oy, w, h) を切り出す)。
        /// シェーダーの SVC_Sample と同じ計算 (バイリニア・縮小記録の引き伸ばし・パレットの位置の丸めなど)。
        /// </summary>
        public static Color32[] ReconImage(int W, int H, ReconSource src, int variant, int ox, int oy, int w, int h)
        {
            var res = new Color32[w * h];
            var px = BurstOps.Recon(src, src.Pos(variant), W, variant);
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int sx = x + ox, sy = y + oy;
                    if (sx < 0 || sy < 0 || sx >= W || sy >= H) continue;
                    var p = px[sy * W + sx];
                    float r = p.x, g = p.y, b = p.z, a = p.w;
                    if (a <= 0) continue;
                    res[y * w + x] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a * 255), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(b / a * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255), 0, 255));
                }
            });
            BurstOps.Return(px);
            return res;
        }

        /// <summary>
        /// インデックスの 1 画素から色 (乗算済み) を作る。palette = null ならインデックスが色そのもの
        /// (「単純描画 (パレット不使用)」のとき)。
        /// </summary>
        public static void Recon(Color32 idx, Color32[] palette, int G, int variant, out float r, out float g, out float b, out float a,
            bool snap = false)
        {
            if (palette == null)
            {
                a = idx.a / 255f;
                r = idx.r / 255f * a;
                g = idx.g / 255f * a;
                b = idx.b / 255f * a;
                if (a < 0.75f / 255f) r = g = b = a = 0;
                return;
            }

            Lookup(palette, G, variant, ToGrid(idx.r, G, snap), ToGrid(idx.a, G, snap), out r, out g, out b, out a);
        }

        /// <summary>インデックスの値 (0〜255) → パレットの座標 (0〜G-1)。snap なら整数 (マスの中心) に丸める (シェーダーの SVC_FLAG_SNAP)。</summary>
        public static float ToGrid(byte c, int G, bool snap)
        {
            float u = c * (G - 1) / 255f;
            return snap ? (float)Math.Floor(u + 0.5f) : u;
        }

        /// <summary>シェーダーの SVC_Lookup + クランプ処理と同じ計算 (結果は乗算済み)。</summary>
        public static void Lookup(Color32[] palette, int G, int variant, float u, float v, out float r, out float g,
            out float b, out float a)
        {
            u = Mathf.Clamp(u, 0, G - 1);
            v = Mathf.Clamp(v, 0, G - 1);
            int x0 = Math.Min((int)u, G - 2), y0 = Math.Min((int)v, G - 2);
            float fx = u - x0, fy = v - y0;
            int row = variant * G;
            var c00 = palette[(row + y0) * G + x0];
            var c10 = palette[(row + y0) * G + x0 + 1];
            var c01 = palette[(row + y0 + 1) * G + x0];
            var c11 = palette[(row + y0 + 1) * G + x0 + 1];
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            const float s = 1f / 255f;
            r = (c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11) * s;
            g = (c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11) * s;
            b = (c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11) * s;
            a = (c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11) * s;
            ClampPremultiplied(ref r, ref g, ref b, ref a);
        }

        /// <summary>シェーダーの SVC_Sample と同じクランプ (乗算済み: 色 ≤ 不透明度、ごく薄い不透明度は 0)。</summary>
        static void ClampPremultiplied(ref float r, ref float g, ref float b, ref float a)
        {
            a = Mathf.Clamp01(a);
            r = Mathf.Clamp(r, 0, a);
            g = Mathf.Clamp(g, 0, a);
            b = Mathf.Clamp(b, 0, a);
            if (a < 0.75f / 255f) r = g = b = a = 0;
        }

        static float ToPsnr(double[] acc, long count)
        {
            if (count == 0) return float.PositiveInfinity;
            double sum = 0;
            for (int i = 0; i < 3; i++)
            {
                double mse = Math.Max(acc[i] / count, 1e-12);
                sum += 10 * Math.Log10(1.0 / mse);
            }

            return (float)(sum / 3);
        }
    }
}
