using System;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>差分タイルの情報 (CPU 再構成用)。</summary>
    public sealed class OverlayInfo
    {
        public int tileSize;
        public int tilesX;
        public int tilesY;
        public int cols;
        public int[] slot;      // (k * tilesY + ty) * tilesX + tx → 0 = なし, n = アトラス内 n-1 番目
        public Color32[] atlas; // 展開済みアトラス (ストレートアルファ)

        public bool TryGet(int variant, int x, int y, out Color32 c)
        {
            c = default;
            if (slot == null || atlas == null || cols <= 0) return false;
            int tx = x / tileSize, ty = y / tileSize;
            int s = slot[(variant * tilesY + ty) * tilesX + tx];
            if (s <= 0) return false;
            s--;
            int aw = cols * tileSize;
            int ax = (s % cols) * tileSize + x - tx * tileSize;
            int ay = (s / cols) * tileSize + y - ty * tileSize;
            c = atlas[ay * aw + ax];
            return true;
        }
    }

    /// <summary>
    /// 画質評価。乗算済みアルファで黒・灰・白の背景に合成した結果の PSNR (3 背景の平均) を、
    /// 元画像か再構成画像のどちらかが不透明な画素の範囲で計算する。
    /// </summary>
    public static class Quality
    {
        static readonly float[] Backgrounds = { 0f, 0.5f, 1f };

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
        public static float PsnrStraight(Color32[] original, Color32[] decoded, Grid grid, out float[] cells)
        {
            var acc = new double[3];
            var d3 = new double[3];
            var cs = new Cells(grid);
            long count = 0;
            for (int i = 0; i < original.Length; i++)
            {
                var o = original[i];
                var d = decoded[i];
                if (o.a == 0 && d.a == 0) continue;
                Accumulate(acc, o, d.r / 255f * (d.a / 255f), d.g / 255f * (d.a / 255f), d.b / 255f * (d.a / 255f), d.a / 255f, d3);
                count++;
                cs.Add(i % grid.Width, i / grid.Width, d3);
            }

            cells = cs.Result();
            return ToPsnr(acc, count);
        }

        /// <summary>再構成に使うもの: 元画像の画素の中心 → インデックス画像の連続座標 (x, y の組。x &lt; 0 = 描かれない)、インデックス・パレット・差分タイル。</summary>
        public sealed class ReconSource
        {
            public readonly float[] pos;
            public readonly int width, height, G;
            public readonly Color32[] index, palette;
            public readonly OverlayInfo overlay;
            /// <summary>色違いごとのブロックがあるとき、色違い (段) ごとの座標 (null = pos を共通に使う)。</summary>
            public float[][] posByVariant;

            public ReconSource(float[] pos, int width, int height, Color32[] index, Color32[] palette, int G, OverlayInfo overlay)
            {
                this.pos = pos;
                this.width = width;
                this.height = height;
                this.index = index;
                this.palette = palette;
                this.G = G;
                this.overlay = overlay;
            }
        }

        /// <summary>
        /// インデックス (展開後) + パレットから、シェーダーと同じ計算 (4 テクセルのバイリニア) で色を再構成して PSNR を求める。
        /// palette = null ならパレットを使わない (インデックスが色そのもの)。cells は区画ごとの PSNR。
        /// </summary>
        public static float PsnrReconstruction(Color32[] original, int W, int H, ReconSource src, int variant, Grid grid, out float[] cells)
        {
            var acc = new double[3];
            var d3 = new double[3];
            var cs = new Cells(grid);
            long count = 0;
            for (int i = 0; i < W * H; i++)
            {
                SampleAt(src, i, variant, out float r, out float g, out float b, out float a);
                var o = original[i];
                if (o.a == 0 && a <= 0) continue;
                Accumulate(acc, o, r, g, b, a, d3);
                count++;
                cs.Add(i % W, i / W, d3);
            }

            cells = cs.Result();
            return ToPsnr(acc, count);
        }

        /// <summary>
        /// 線対称で記録したセットの色違い k の PSNR。そのまま側 (段 2k) の上に、対称線で折り返した反転側 (段 2k+1) を
        /// 重ねた結果 (乗算済みアルファの合成) を元画像と比べる。axis: 1 = 縦の対称線、2 = 横。画素 i の相手は sum − i。
        /// 反転側は clipMin〜clipMax (元画像の座標) の画素だけを描く。対称線が画素の中央を通る (sum が偶数) ときの
        /// 真ん中の画素は、両側で半分ずつ描かれる (同じ色) ので、そのまま側だけで数える。
        /// </summary>
        public static float PsnrReconstructionMirror(Color32[] original, int W, int H, ReconSource src, int variant, int axis, int sum,
            int clipMin, int clipMax, Grid grid, out float[] cells)
        {
            var acc = new double[3];
            var d3 = new double[3];
            var cs = new Cells(grid);
            long count = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    SampleAt(src, y * W + x, variant * 2, out float r, out float g, out float b, out float a);
                    int mx = axis == 1 ? sum - x : x, my = axis == 2 ? sum - y : y;
                    int mc = axis == 1 ? mx : my;
                    if (mx >= 0 && mx < W && my >= 0 && my < H && mc >= clipMin && mc <= clipMax && mc * 2 != sum)
                    {
                        SampleAt(src, my * W + mx, variant * 2 + 1, out float r2, out float g2, out float b2, out float a2);
                        float t = 1 - a;
                        r += r2 * t;
                        g += g2 * t;
                        b += b2 * t;
                        a += a2 * t;
                    }

                    var o = original[y * W + x];
                    if (o.a == 0 && a <= 0) continue;
                    Accumulate(acc, o, r, g, b, a, d3);
                    count++;
                    cs.Add(x, y, d3);
                }

            cells = cs.Result();
            return ToPsnr(acc, count);
        }

        /// <summary>元画像の画素 i を段 variant で描いたときの色 (乗算済み)。シェーダーの SVC_Sample と同じバイリニア。</summary>
        static void SampleAt(ReconSource s, int i, int variant, out float r, out float g, out float b, out float a)
        {
            r = g = b = a = 0;
            var pos = s.posByVariant != null && variant < s.posByVariant.Length ? s.posByVariant[variant] : s.pos;
            float px = pos[i * 2], py = pos[i * 2 + 1];
            if (px < 0) return;
            float u = px - 0.5f, v = py - 0.5f;
            int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
            float fx = u - x0, fy = v - y0;
            if (fx < 1e-4f && fy < 1e-4f)
            {
                Texel(s, x0, y0, variant, out r, out g, out b, out a);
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
            a = Mathf.Clamp01(a);
            r = Mathf.Clamp(r, 0, a);
            g = Mathf.Clamp(g, 0, a);
            b = Mathf.Clamp(b, 0, a);
            if (a < 0.75f / 255f) r = g = b = a = 0;
        }

        /// <summary>インデックス画像のテクセル (x, y) (画像の外は端に寄せる) を段 variant で描いたときの色 (乗算済み)。</summary>
        static void Texel(ReconSource s, int x, int y, int variant, out float r, out float g, out float b, out float a)
        {
            x = Math.Min(Math.Max(x, 0), s.width - 1);
            y = Math.Min(Math.Max(y, 0), s.height - 1);
            r = g = b = a = 0;
            if (s.overlay != null && s.overlay.TryGet(variant, x, y, out var oc))
            {
                a = oc.a / 255f;
                r = oc.r / 255f * a;
                g = oc.g / 255f * a;
                b = oc.b / 255f * a;
                if (a < 0.75f / 255f) r = g = b = a = 0;
            }
            else
            {
                Recon(s.index[y * s.width + x], s.palette, s.G, variant, out r, out g, out b, out a);
            }
        }

        /// <summary>
        /// インデックスの 1 画素から色 (乗算済み) を作る。palette = null ならインデックスが色そのもの
        /// (「色違いを作る予定がない」とき)。
        /// </summary>
        public static void Recon(Color32 idx, Color32[] palette, int G, int variant, out float r, out float g, out float b, out float a)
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

            Lookup(palette, G, variant, idx.r / 255f * (G - 1), idx.a / 255f * (G - 1), out r, out g, out b, out a);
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
