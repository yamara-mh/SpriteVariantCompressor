using System;
using System.Linq;
using System.Text;
using Unity.Mathematics;
using UnityEngine;
using DL = SpriteVariantCompressor.Editor.SpriteVariantBuilder.DiceLayout;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// FSR 1 (EASU) とバイリニアの使い分け: 圧縮まで終わったインデックスを区間ごとに両方で描いてみて、元画像に近い方を選ぶ。
    /// 選んだ印は頂点の UV の符号に入れる (DicedSprite)。倍率をわずかにずらして選ばせると、カメラや UI で大きく表示したときに
    /// 全部が FSR 1 側に寄ってしまうので、表示の大きさによらない印にしている。インデックス・頂点の量は増えない。
    /// </summary>
    internal static class FilterChoice
    {
        /// <summary>バイリニアの誤差が FSR 1 のこの倍までなら、読み込みが 3 分の 1 で済むバイリニアにする。</summary>
        internal static double PreferBilinear = 1.02;

        /// <summary>誤差に足す、となりの画素との差のずれ (ざらつき・ぎざぎざ・ぼけた線) の重み。</summary>
        internal static float GradientWeight = 0.5f;

        /// <summary>区間ごとの印 (dice.bilinear) を決める。使い分けない設定なら null にする。</summary>
        internal static void Choose(DL dice, RectInt ir, Quality.ReconSource src, Color32[][] hi, int W, int H, int workW, int workH,
            int[] alignX, int[] alignY, SVCEasuUse use, StringBuilder log, Upscaler[] up = null)
        {
            dice.bilinear = null;
            if (use != SVCEasuUse.Auto && use != SVCEasuUse.NotMagnified) return;
            int R = dice.Count;
            const int S = DL.Stride;
            var rects = dice.rects;
            var res = new int[R];
            bool Magnified(int r) => DL.TexW(rects[r * S + 6], rects[r * S + 2]) > rects[r * S + 2] || DL.TexH(rects[r * S + 6], rects[r * S + 3]) > rects[r * S + 3];
            double[] ef = new double[R], eb = new double[R];
            // 元の解像度の画素 → 作業用の画像の画素
            float dx = workW / (float)W, dy = workH / (float)H;
            if (use == SVCEasuUse.Auto)
                for (int k = 0; k < hi.Length; k++)
                {
                    var tex = BurstOps.Texels(src, k);
                    var pm = Downscaler.Premul(hi[k]);
                    float ox = ir.x - (alignX?[k] ?? 0), oy = ir.y - (alignY?[k] ?? 0);
                    var jobs = new System.Collections.Generic.List<BurstOps.FilterJob>();
                    for (int r = 0; r < R; r++)
                    {
                        if (!DL.InMask(dice.MaskOf(r), k)) continue;
                        int o = r * S;
                        // 等倍で FSR 1 になる所は、等倍の描画を元画像と直接比べる。拡大して表示したときの分 (2 倍。元画像は waifu2x の拡大 up か、なければバイキュービックで拡大) も足す
                        Vector2 p0 = DL.AtlasPoint(rects, r, rects[o], rects[o + 1]);
                        Vector2 px = DL.AtlasPoint(rects, r, rects[o] + 1, rects[o + 1]) - p0, py = DL.AtlasPoint(rects, r, rects[o], rects[o + 1] + 1) - p0;
                        double texels = Math.Max((Math.Abs(px.x) + Math.Abs(px.y)) * dx, (Math.Abs(py.x) + Math.Abs(py.y)) * dy);
                        for (int z = texels <= 0.991 ? 1 : 2; z <= 2; z++)
                        {
                            // z 倍で描いた画素 (x, y) の中心 → 作業用の画像の (x + 0.5) / z × dx − ox
                            float ax = dx / z, ay = dy / z;
                            var j = new BurstOps.FilterJob
                            {
                                region = r, scale = z,
                                x0 = Math.Max(0, Mathf.CeilToInt((rects[o] + ox) / ax - 0.5f)), x1 = Math.Min(W * z, Mathf.CeilToInt((rects[o] + rects[o + 2] + ox) / ax - 0.5f)),
                                y0 = Math.Max(0, Mathf.CeilToInt((rects[o + 1] + oy) / ay - 0.5f)), y1 = Math.Min(H * z, Mathf.CeilToInt((rects[o + 1] + rects[o + 3] + oy) / ay - 0.5f)),
                                sx = px * ax, sy = py * ay,
                                p0 = p0 + px * (0.5f * ax - ox - rects[o]) + py * (0.5f * ay - oy - rects[o + 1]),
                            };
                            if (j.x1 > j.x0 && j.y1 > j.y0) jobs.Add(j);
                        }
                    }

                    var arr = jobs.ToArray();
                    BurstOps.CompareFilters(tex, src.width, src.height, pm, W, H, arr, GradientWeight, up?[k].pixels);
                    BurstOps.Return(tex);
                    foreach (var j in arr)
                    {
                        ef[j.region] += j.easu / (j.scale * j.scale);
                        eb[j.region] += j.bilinear / (j.scale * j.scale);
                    }
                }

            var n = new int[6];
            for (int r = 0; r < R; r++)
            {
                bool mag = Magnified(r);
                bool bil = use == SVCEasuUse.NotMagnified ? mag : eb[r] <= ef[r] * PreferBilinear;
                res[r] = bil ? 1 : 0;
                double area = DL.AreaRatio(rects, r);
                n[(mag ? 0 : area < 1 ? 4 : 2) + (bil ? 1 : 0)]++;
            }

            dice.bilinear = res;
            log?.AppendLine($"  filter choice: magnified FSR 1 {n[0]} / bilinear {n[1]}, normal {n[2]} / {n[3]}, shrunk {n[4]} / {n[5]} quads" +
                            (use == SVCEasuUse.Auto ? $", error {ef.Sum():F0} (all FSR 1) / {eb.Sum():F0} (all bilinear) -> {Enumerable.Range(0, R).Sum(r => res[r] != 0 ? eb[r] : ef[r]):F0}" : ""));
        }

        /// <summary>画素ごとの、バイリニアで描く印 (色違いごと。作業用の画像の大きさ W × H)。</summary>
        internal static bool[][] Pixels(DL dice, int W, int H, RectInt ir, int variants)
        {
            var res = new bool[variants][];
            for (int k = 0; k < variants; k++)
            {
                var m = res[k] = new bool[W * H];
                int v = k;
                System.Threading.Tasks.Parallel.For(Math.Max(0, ir.yMin), Math.Min(H, ir.yMax), y =>
                {
                    for (int x = Math.Max(0, ir.xMin); x < Math.Min(W, ir.xMax); x++)
                    {
                        int r = dice.RectOf(x - ir.x, y - ir.y, v);
                        if (r >= 0 && r < dice.bilinear.Length) m[y * W + x] = dice.bilinear[r] != 0;
                    }
                });
            }

            return res;
        }
    }
}
