using System;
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

        /// <summary>元画像を直接圧縮したもの (ストレートアルファ) の PSNR。</summary>
        public static float PsnrStraight(Color32[] original, Color32[] decoded)
        {
            var acc = new double[3];
            long count = 0;
            for (int i = 0; i < original.Length; i++)
            {
                var o = original[i];
                var d = decoded[i];
                if (o.a == 0 && d.a == 0) continue;
                Accumulate(acc, o, d.r / 255f * (d.a / 255f), d.g / 255f * (d.a / 255f), d.b / 255f * (d.a / 255f), d.a / 255f);
                count++;
            }

            return ToPsnr(acc, count);
        }

        /// <summary>
        /// インデックス (展開後) + パレットから、シェーダーと同じ計算でテクセル中心の色を再構成して PSNR を求める。
        /// o2w: 元画像の画素 → インデックス画像の画素 (-1 = 描かれない)。canvasW はインデックス画像の幅。
        /// palette = null ならパレットを使わない (インデックスが色そのもの)。
        /// </summary>
        public static float PsnrReconstruction(Color32[] original, int W, int H, int[] o2w, int canvasW, Color32[] index,
            Color32[] palette, int G, int variant, OverlayInfo overlay = null)
        {
            var acc = new double[3];
            long count = 0;
            for (int i = 0; i < W * H; i++)
            {
                Sample(o2w[i], canvasW, index, palette, G, variant, overlay, out float r, out float g, out float b, out float a);
                var o = original[i];
                if (o.a == 0 && a <= 0) continue;
                Accumulate(acc, o, r, g, b, a);
                count++;
            }

            return ToPsnr(acc, count);
        }

        /// <summary>
        /// 線対称で記録したセットの色違い k の PSNR。そのまま側 (段 2k) の上に、対称線で折り返した反転側 (段 2k+1) を
        /// 重ねた結果 (乗算済みアルファの合成) を元画像と比べる。axis: 1 = 縦の対称線、2 = 横。画素 i の相手は sum − i。
        /// 反転側は clipMin〜clipMax (元画像の座標) の画素だけを描く。
        /// </summary>
        public static float PsnrReconstructionMirror(Color32[] original, int W, int H, int[] o2w, int canvasW, Color32[] index,
            Color32[] palette, int G, int variant, OverlayInfo overlay, int axis, int sum, int clipMin, int clipMax)
        {
            var acc = new double[3];
            long count = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    Sample(o2w[y * W + x], canvasW, index, palette, G, variant * 2, overlay, out float r, out float g, out float b, out float a);
                    int mx = axis == 1 ? sum - x : x, my = axis == 2 ? sum - y : y;
                    int mc = axis == 1 ? mx : my;
                    if (mx >= 0 && mx < W && my >= 0 && my < H && mc >= clipMin && mc <= clipMax)
                    {
                        Sample(o2w[my * W + mx], canvasW, index, palette, G, variant * 2 + 1, overlay, out float r2, out float g2, out float b2, out float a2);
                        float t = 1 - a;
                        r += r2 * t;
                        g += g2 * t;
                        b += b2 * t;
                        a += a2 * t;
                    }

                    var o = original[y * W + x];
                    if (o.a == 0 && a <= 0) continue;
                    Accumulate(acc, o, r, g, b, a);
                    count++;
                }

            return ToPsnr(acc, count);
        }

        /// <summary>インデックス画像の画素 w (-1 = なし) で、段 variant を描いたときの色 (乗算済み)。</summary>
        static void Sample(int w, int canvasW, Color32[] index, Color32[] palette, int G, int variant, OverlayInfo overlay,
            out float r, out float g, out float b, out float a)
        {
            r = g = b = a = 0;
            if (w < 0) return;
            int lx = w % canvasW, ly = w / canvasW;
            if (overlay != null && overlay.TryGet(variant, lx, ly, out var oc))
            {
                a = oc.a / 255f;
                r = oc.r / 255f * a;
                g = oc.g / 255f * a;
                b = oc.b / 255f * a;
                if (a < 0.75f / 255f) r = g = b = a = 0;
            }
            else
            {
                Recon(index[w], palette, G, variant, out r, out g, out b, out a);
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

        static void Accumulate(double[] acc, Color32 o, float r, float g, float b, float a)
        {
            float oa = o.a / 255f;
            float or = o.r / 255f * oa, og = o.g / 255f * oa, ob = o.b / 255f * oa;
            for (int i = 0; i < 3; i++)
            {
                float bg = Backgrounds[i];
                float dr = (or + bg * (1 - oa)) - (r + bg * (1 - a));
                float dg = (og + bg * (1 - oa)) - (g + bg * (1 - a));
                float db = (ob + bg * (1 - oa)) - (b + bg * (1 - a));
                acc[i] += (dr * dr + dg * dg + db * db) / 3.0;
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
