using System;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 画質評価。乗算済みアルファで黒・灰・白の背景に合成した結果の PSNR (3 背景の平均) を、
    /// 元画像か再構成画像のどちらかが不透明な画素の範囲で計算する。
    /// </summary>
    public static partial class Quality
    {
        static readonly float[] Backgrounds = { 0f, 0.5f, 1f };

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
        }

        /// <summary>区画の PSNR の上限 (ベタ塗りなど、ほぼ誤差の無い区画どうしの差が極端にならないように)。</summary>
        const float MaxCellPsnr = 60f;

        /// <summary>区画ごとの誤差の集計。</summary>
        sealed class Cells
        {
            readonly double[] _acc = new double[Grid.N * Grid.N * 3];
            readonly long[] _count = new long[Grid.N * Grid.N];
            readonly Grid _grid;

            public Cells(Grid grid) => _grid = grid;

            public void Add(int x, int y, double[] d)
            {
                int c = _grid.Cell(x, y);
                if (c < 0) return;
                for (int i = 0; i < 3; i++) _acc[c * 3 + i] += d[i];
                _count[c]++;
            }

            /// <summary>区画ごとの PSNR (画素が少なすぎる区画は NaN)。</summary>
            public float[] Result()
            {
                var r = new float[_count.Length];
                long min = Math.Max(16, _grid.Area / 20);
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
            long spot = 0;
            var acc = new double[3];
            var d3 = new double[3];
            var cs = new Cells(grid);
            long count = 0;
            bands = 0;
            for (int i = 0; i < original.Length; i++)
            {
                var o = original[i];
                var d = decoded[i];
                if (o.a == 0 && d.a == 0) continue;
                Accumulate(acc, o, d.r / 255f * (d.a / 255f), d.g / 255f * (d.a / 255f), d.b / 255f * (d.a / 255f), d.a / 255f, d3);
                count++;
                if (Math.Max(d3[0], Math.Max(d3[1], d3[2])) > 0.25 * 0.25) spot++;
                cs.Add(i % grid.Width, i / grid.Width, d3);
            }

            cells = cs.Result();
            spots = count > 0 ? spot / (float)count : 0;
            if (count > 0)
            {
                int W = grid.Width, H = original.Length / Math.Max(1, W);
                var oP = new float[W * H * 4];
                var dP = new float[W * H * 4];
                for (int i = 0; i < W * H; i++)
                {
                    Premul(original[i], oP, i);
                    Premul(decoded[i], dP, i);
                }

                bands = BandRatio(oP, dP, W, H);
                if (UsedMetric != SVCMetric.Psnr) return OtherMetric(oP, dP, W, H, grid, out cells);
            }

            return ToPsnr(acc, count);
        }

        static void Premul(Color32 c, float[] f, int i)
        {
            float a = c.a / 255f;
            f[i * 4] = c.r / 255f * a;
            f[i * 4 + 1] = c.g / 255f * a;
            f[i * 4 + 2] = c.b / 255f * a;
            f[i * 4 + 3] = a;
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
            /// <summary>pos の横の画素数 (となりの画素の位置から、拡大して描く所かを決めるのに使う。PsnrReconstruction・ReconImage が入れる)。</summary>
            internal int posWidth;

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
            long spot = 0;
            var acc = new double[3];
            var d3 = new double[3];
            var cs = new Cells(grid);
            long count = 0;
            bool other = UsedMetric != SVCMetric.Psnr;
            var oP = new float[W * H * 4];
            var dP = new float[W * H * 4];
            src.posWidth = W;
            for (int i = 0; i < W * H; i++)
            {
                SampleAt(src, i, variant, out float r, out float g, out float b, out float a);
                var o = original[i];
                Premul(o, oP, i);
                dP[i * 4] = r; dP[i * 4 + 1] = g; dP[i * 4 + 2] = b; dP[i * 4 + 3] = a;

                if (o.a == 0 && a <= 0) continue;
                Accumulate(acc, o, r, g, b, a, d3);
                count++;
                if (Math.Max(d3[0], Math.Max(d3[1], d3[2])) > 0.25 * 0.25) spot++;
                cs.Add(i % W, i / W, d3);
            }

            spots = count > 0 ? spot / (float)count : 0;
            cells = cs.Result();
            bands = count > 0 ? BandRatio(oP, dP, W, H) : 0;
            if (other && count > 0) return OtherMetric(oP, dP, W, H, grid, out cells);
            return ToPsnr(acc, count);
        }

        /// <summary>
        /// 描画結果: 段 variant を等倍で描いた絵 (ストレートアルファ。W × H の範囲 (ox, oy, w, h) を切り出す)。
        /// シェーダーの SVC_Sample と同じ計算 (バイリニア・縮小記録の引き伸ばし・パレットの位置の丸めなど)。
        /// </summary>
        public static Color32[] ReconImage(int W, int H, ReconSource src, int variant, int ox, int oy, int w, int h)
        {
            var res = new Color32[w * h];
            src.posWidth = W;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = x + ox, sy = y + oy;
                    if (sx < 0 || sy < 0 || sx >= W || sy >= H) continue;
                    SampleAt(src, sy * W + sx, variant, out float r, out float g, out float b, out float a);
                    if (a <= 0) continue;
                    res[y * w + x] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a * 255), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(b / a * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255), 0, 255));
                }

            return res;
        }

        /// <summary>元画像の画素 i を段 variant で描いたときの色 (乗算済み)。シェーダーの SVC_Sample と同じバイリニア。</summary>
        static void SampleAt(ReconSource s, int i, int variant, out float r, out float g, out float b, out float a)
        {
            r = g = b = a = 0;
            var pos = s.posByVariant != null && variant < s.posByVariant.Length ? s.posByVariant[variant] : s.pos;
            float px = pos[i * 2], py = pos[i * 2 + 1];
            if (px < 0) return;
            if (s.point)
            {
                Texel(s, (int)Math.Floor(px), (int)Math.Floor(py), variant, out r, out g, out b, out a);
                return;
            }

            float u = px - 0.5f, v = py - 0.5f;
            int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
            float fx = u - x0, fy = v - y0;
            if (fx < 1e-4f && fy < 1e-4f)
            {
                Texel(s, x0, y0, variant, out r, out g, out b, out a);
                return;
            }

            if (s.easu && Magnified(s, pos, i))
            {
                var c = s_taps ??= new Vector4[12];
                for (int t = 0; t < 12; t++)
                {
                    Texel(s, x0 + Easu.TapX[t], y0 + Easu.TapY[t], variant, out float tr, out float tg, out float tb, out float ta);
                    c[t] = new Vector4(tr, tg, tb, ta);
                }

                Easu.Sample(c, fx, fy, out r, out g, out b, out a);
                ClampPremultiplied(ref r, ref g, ref b, ref a);
                return;
            }

            Texel(s, x0, y0, variant, out float r00, out float g00, out float b00, out float a00);
            Texel(s, x0 + 1, y0, variant, out float r10, out float g10, out float b10, out float a10);
            Texel(s, x0, y0 + 1, variant, out float r01, out float g01, out float b01, out float a01);
            Texel(s, x0 + 1, y0 + 1, variant, out float r11, out float g11, out float b11, out float a11);
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            r = r00 * w00 + r10 * w10 + r01 * w01 + r11 * w11;
            g = g00 * w00 + g10 * w10 + g01 * w01 + g11 * w11;
            b = b00 * w00 + b10 * w10 + b01 * w01 + b11 * w11;
            a = a00 * w00 + a10 * w10 + a01 * w01 + a11 * w11;
            ClampPremultiplied(ref r, ref g, ref b, ref a);
        }

        [ThreadStatic] static Vector4[] s_taps;

        /// <summary>
        /// 画素 i のまわりで、テクセルが画素より大きいか (拡大して描く所。シェーダーの fwidth(p) &lt; 1)。
        /// となりの画素 (同じ区間の中: 位置の差が 2 テクセル未満) との位置の差から求める。
        /// </summary>
        static bool Magnified(ReconSource s, float[] pos, int i)
        {
            int W = s.posWidth;
            if (W <= 0) return false;
            int n = pos.Length / 2, x = i % W;
            float Step(int j, int axis)
            {
                if (j < 0 || j >= n || pos[j * 2] < 0) return float.NaN;
                float d = Math.Abs(pos[j * 2 + axis] - pos[i * 2 + axis]) + Math.Abs(pos[j * 2 + 1 - axis] - pos[i * 2 + 1 - axis]);
                return d < 2f ? d : float.NaN;
            }

            float sx = x + 1 < W ? Step(i + 1, 0) : float.NaN;
            if (float.IsNaN(sx) && x > 0) sx = Step(i - 1, 0);
            float sy = Step(i + W, 1);
            if (float.IsNaN(sy)) sy = Step(i - W, 1);
            if (float.IsNaN(sx) && float.IsNaN(sy)) return false;
            return Math.Max(float.IsNaN(sx) ? 0 : sx, float.IsNaN(sy) ? 0 : sy) <= s.easuMaxScale + 0.001f;
        }

        /// <summary>インデックス画像のテクセル (x, y) (画像の外は端に寄せる) を段 variant で描いたときの色 (乗算済み)。</summary>
        static void Texel(ReconSource s, int x, int y, int variant, out float r, out float g, out float b, out float a)
        {
            x = Math.Min(Math.Max(x, 0), s.width - 1);
            y = Math.Min(Math.Max(y, 0), s.height - 1);
            Recon(s.index[y * s.width + x], s.palette, s.G, variant, out r, out g, out b, out a, s.snap);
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

        static void Accumulate(double[] acc, Color32 o, float r, float g, float b, float a, double[] each)
        {
            float oa = o.a / 255f;
            float or = o.r / 255f * oa, og = o.g / 255f * oa, ob = o.b / 255f * oa;
            for (int i = 0; i < 3; i++)
            {
                float bg = Backgrounds[i];
                float dr = (or + bg * (1 - oa)) - (r + bg * (1 - a));
                float dg = (og + bg * (1 - oa)) - (g + bg * (1 - a));
                float db = (ob + bg * (1 - oa)) - (b + bg * (1 - a));
                each[i] = (dr * dr + dg * dg + db * db) / 3.0;
                acc[i] += each[i];
            }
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
