using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 自動調整の「おすすめの品質向上項目」「おすすめの容量削減項目」: 画像の特徴・今の設定・前のビルドの結果 (あれば) から、
    /// 変えると良さそうな項目を挙げる。品質向上は容量を増やさないものを、容量削減は品質に影響しないものを先に並べる。
    /// </summary>
    internal static class SVCRecommend
    {
        internal struct Item
        {
            public string text;
            public bool free; // 品質向上: 容量が増えない / 容量削減: 品質に影響しない
        }

        static Item I(bool free, string ja, string en) => new Item { free = free, text = SVCLoc.T(ja, en) };

        public static List<Item> Quality(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f, SpriteVariantReport r, bool shift)
        {
            var list = new List<Item>();
            float margin = Margin(r);
            bool point = s.filterMode == SVCFilter.Point;
            // 容量を増やさないもの (時間だけ)
            if (!shift && !s.alignVariants && (f?.variants ?? 2) >= 2) list.Add(I(true, "「元画像の下ごしらえ」の詳しい設定で「位置ズレを確認・補正」をオン (ずれた色違いが崩れなくなる)", "Turn on \"Check and fix misalignment\" (advanced): misaligned variants stop breaking"));
            if (s.compressionQuality < 100) list.Add(I(true, $"「ASTC 圧縮の丁寧さ」を 100 に (今 {s.compressionQuality}。時間だけ延びる)", $"Raise \"ASTC compression effort\" to 100 (now {s.compressionQuality}; only takes longer)"));
            if (s.gridSearch < 30 && s.diceBlockSize >= 0) list.Add(I(true, $"「ブロックの境目探索品質」を 30 ほどに (今 {s.gridSearch}。時間だけ延びる)", $"Raise \"Block grid search\" to about 30 (now {s.gridSearch}; only takes longer)"));
            if (!shift && !s.noVariants && s.paletteRefinePasses < 2) list.Add(I(true, "「パレットの学習」で「パレットとインデックスの見直し回数」を 2 回に (時間だけ延びる)", "Set palette refine passes to 2 (advanced; only takes longer)"));
            if (point && !s.noPadding) list.Add(I(true, "ポイントなら「のりしろを用いない」をオン (画質は同じで、小さくなる)", "With Point, turn on \"No padding\" (same quality, smaller)"));
            if (!point && s.noPadding) list.Add(I(true, "補間するなら「のりしろを用いない」をオフ (区間の境目の細い筋が消える)", "With filtering, turn off \"No padding\" (removes thin lines at area borders)"));
            // 容量が増えるもの
            if (s.downscale < 1f) list.Add(I(false, $"「縮小率」を上げる (今 {s.downscale:0.##})", $"Raise \"Downscale\" (now {s.downscale:0.##})"));
            // カラーシフト: 拡大記録・最適加工・パレットは効かない。専用のブロックを増やすのが一番効く
            if (shift && s.sharedTolerance > 2) list.Add(I(false, $"「カラーシフトの許容誤差」を下げる (今 {s.sharedTolerance} → {Mathf.Max(2, s.sharedTolerance - 2)})", $"Lower the color shift tolerance (now {s.sharedTolerance} -> {Mathf.Max(2, s.sharedTolerance - 2)})"));
            if (shift) { }
            else if (!s.magnifyComplexAreas) list.Add(I(false, "「複雑な箇所を拡大記録」をオン (細かい所を高い解像度で)", "Turn on magnify recording (fine detail at higher resolution)"));
            else if (s.magnifyComplexAreas && s.magnifyLambda > 0.016f) list.Add(I(false, $"「拡大記録の基準」を下げる (今 {s.magnifyLambda:0.###} → {Mathf.Max(0.01f, s.magnifyLambda * 0.6f):0.###})", $"Lower \"Magnify criterion\" (now {s.magnifyLambda:0.###} -> {Mathf.Max(0.01f, s.magnifyLambda * 0.6f):0.###})"));
            if (s.rdoDeltaE > 0) list.Add(I(false, $"「RDO (LZ4 向け)」を下げる (今 ΔE {s.rdoDeltaE:0.##})", $"Lower \"RDO (for LZ4)\" (now ΔE {s.rdoDeltaE:0.##})"));
            if (!shift && s.optimizeSmoothDeltaE > 4.5f) list.Add(I(false, $"「画像の最適加工」の「似た色をならす」を下げる (今 ΔE {s.optimizeSmoothDeltaE:0.#}。細かな質感が残る)", $"Lower \"Smooth similar colors\" (now ΔE {s.optimizeSmoothDeltaE:0.#}; keeps fine texture)"));
            if (s.shareDeltaE > 3f && s.reuseBlocks) list.Add(I(false, $"「共有の許容色変化量」を下げる (今 {s.shareDeltaE:0.#})", $"Lower the share tolerance (now {s.shareDeltaE:0.#})"));
            if (s.shrinkSimpleAreas && s.shrinkDeltaE > SpriteVariantBuildSettings.DefaultShrinkDeltaE(s.filterMode))
                list.Add(I(false, $"「縮小記録の許容色変化量」を下げる (今 {s.shrinkDeltaE:0.#})", $"Lower the shrink tolerance (now {s.shrinkDeltaE:0.#})"));
            if (s.originalFidelity < 100 && s.reuseBlocks) list.Add(I(false, $"「オリジナル維持度」を上げる (今 {s.originalFidelity}。共有の判定が厳しく、RDO も減る)", $"Raise \"Original fidelity\" (now {s.originalFidelity}; stricter sharing, less RDO)"));
            if (!shift && !s.noVariants && f != null && f.colorRichness > 0.5f && s.gridSize < 48) list.Add(I(false, $"「パレットの大きさ」を大きく (今 {s.gridSize}。色が豊かな画像)", $"Use a larger palette (now {s.gridSize}; color-rich image)"));
            if (!float.IsNaN(margin) && margin < 0) list.Add(I(false, $"インデックスの圧縮のブロックを細かく (目安より {-margin:0.0} dB 低い)", $"Use a finer index block ({-margin:0.0} dB below the reference)"));
            return Sort(list);
        }

        public static List<Item> Size(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f, SpriteVariantReport r, bool shift)
        {
            var list = new List<Item>();
            float margin = Margin(r);
            bool point = s.filterMode == SVCFilter.Point;
            // 品質に影響しないもの
            if (point && !s.noPadding) list.Add(I(true, "「のりしろを用いない」をオン (ポイントなら見た目は同じ。目安 5〜10 % 小さく)", "Turn on \"No padding\" (same look with Point; roughly 5-10 % smaller)"));
            if (!s.lz4AwareCost) list.Add(I(true, "プロジェクト共通の「ビルドの丁寧さ」の詳しい設定で「LZ4 で圧縮したあとの大きさで損得を判断」をオン", "Turn on \"Judge costs after LZ4\" (advanced)"));
            if (!shift && !s.cropToContent) list.Add(I(true, "「透明な外側を切り取る」をオン (まわりの透明な所を入れない)", "Turn on cropping (drops the transparent margin)"));
            if (s.diceBlockSize < 0) list.Add(I(true, "「インデックスを詰める (ダイシング)」を「自動」に (透明な所・同じ所を詰める)", "Set dicing to Auto (packs out transparent and repeated areas)"));
            if (!s.reuseBlocks && s.diceBlockSize >= 0) list.Add(I(true, "「類似ブロックを共有する」をオン (同じ絵のブロックを 1 つに)", "Turn on block sharing (identical blocks stored once)"));
            if (s.gridSearch < 30 && s.diceBlockSize >= 0) list.Add(I(true, $"「ブロックの境目探索品質」を上げる (今 {s.gridSearch}。時間だけ延びる)", $"Raise \"Block grid search\" (now {s.gridSearch}; only takes longer)"));
            if (!s.noVariants && !s.HasBase && f != null && f.variants == 1) list.Add(I(true, "色違いを作る予定がなければ「単純描画 (パレット不使用)」をオン (パレットの分だけ小さく、色も元画像に近い)", "If no color variants are planned, turn on \"Simple drawing\" (no palette to store, colors closer to the original)"));
            // 品質が少し下がるもの (目安より余裕があるほど先に)
            if (!float.IsNaN(margin) && margin >= 1.5f) list.Add(I(false, $"インデックスの圧縮のブロックを 1 段粗く (目安より {margin:0.0} dB 余裕がある)", $"Use a coarser index block ({margin:0.0} dB above the reference)"));
            if (s.noVariants && !s.autoTune && s.rdoDeltaE <= 1f && s.sizeTarget == 0) list.Add(I(false, "「設定を自動で決める」をオン (色違いなし。画質を目安とそろえたまま、配布サイズを減らす)", "Turn on \"Choose settings automatically\" (no variants; cuts the distribution size while keeping quality near the reference)"));
            if (s.rdoDeltaE < 2f && !(s.noVariants && s.sizeTarget > 0)) list.Add(I(false, $"「RDO (LZ4 向け)」を上げる (今 ΔE {s.rdoDeltaE:0.##} → {s.rdoDeltaE + 0.5f:0.##})", $"Raise \"RDO (for LZ4)\" (now ΔE {s.rdoDeltaE:0.##} -> {s.rdoDeltaE + 0.5f:0.##})"));
            if (shift && s.sharedTolerance < 12) list.Add(I(false, $"「カラーシフトの許容誤差」を上げる (今 {s.sharedTolerance} → {Mathf.Min(12, s.sharedTolerance + 3)}。専用のブロックが減る)", $"Raise the color shift tolerance (now {s.sharedTolerance} -> {Mathf.Min(12, s.sharedTolerance + 3)}; fewer own blocks)"));
            if (!shift && s.magnifyComplexAreas && s.magnifyLambda < 0.05f) list.Add(I(false, $"「拡大記録の基準」を上げる (今 {s.magnifyLambda:0.###} → {s.magnifyLambda * 1.6f:0.###})", $"Raise \"Magnify criterion\" (now {s.magnifyLambda:0.###} -> {s.magnifyLambda * 1.6f:0.###})"));
            if (!shift && !point && s.optimizeSmoothDeltaE < 5.5f) list.Add(I(false, $"「画像の最適加工」の「似た色をならす」を上げる (今 ΔE {s.optimizeSmoothDeltaE:0.#}。ノイズ・ディザが均されて共有・縮小が増える)", $"Raise \"Smooth similar colors\" (now ΔE {s.optimizeSmoothDeltaE:0.#}; smooths noise so more is shared and shrunk)"));
            if (s.reuseBlocks && s.originalFidelity > 50) list.Add(I(false, $"「オリジナル維持度」を下げる (今 {s.originalFidelity}。共有が増え、RDO も強くなる)", $"Lower \"Original fidelity\" (now {s.originalFidelity}; more sharing, stronger RDO)"));
            if (s.reuseBlocks && s.shareDeltaE < 4f) list.Add(I(false, $"「共有の許容色変化量」を上げる (今 {s.shareDeltaE:0.#})", $"Raise the share tolerance (now {s.shareDeltaE:0.#})"));
            if (!shift && !s.noVariants && f != null && f.colorRichness < 0.3f && s.gridSize > 16) list.Add(I(false, $"「パレットの大きさ」を小さく (今 {s.gridSize}。色の少ない画像)", $"Use a smaller palette (now {s.gridSize}; few colors)"));
            if (s.downscale >= 1f && !s.noVariants && f != null && f.gradientRatio >= 0.3f)
                list.Add(I(false, "「縮小率」を 0.75 ほどに (グラデーションの多い画像は縮小しても目立ちにくい)" + (shift ? "" : "。拡大記録で細かい所は元の解像度に戻せる"), "Set \"Downscale\" to about 0.75 (gradient-heavy images hide it)"));
            return Sort(list);
        }

        static List<Item> Sort(List<Item> list) => list.OrderBy(x => x.free ? 0 : 1).Take(6).ToList();

        /// <summary>前のビルドで、一番悪い色違いが目安より何 dB 良かったか (測っていなければ NaN)。</summary>
        static float Margin(SpriteVariantReport r)
        {
            if (r == null || !r.measured || !r.baselineMeasured || r.psnr.Length == 0 || r.baselinePsnr.Length != r.psnr.Length) return float.NaN;
            return Enumerable.Range(0, r.psnr.Length).Min(k => r.psnr[k] - r.baselinePsnr[k]);
        }
    }
}
