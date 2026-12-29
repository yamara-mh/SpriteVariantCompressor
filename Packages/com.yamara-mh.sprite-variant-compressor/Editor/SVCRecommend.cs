using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 「画質を上げる」「容量を減らす」: 画像の特徴・今の設定・前のビルドの結果 (あれば) から、変えると良さそうな項目と値を挙げる。
    /// 画質を上げる方は容量を増やさないものを、容量を減らす方は画質に影響しないものを先に並べる。画面 (SVCSettingsGUI.Guide) が 1 つずつ尋ねて設定する。
    /// </summary>
    internal static class SVCRecommend
    {
        internal struct Item
        {
            public string field;  // SpriteVariantBuildSettings の項目名
            public object value;  // 勧める値
            public string reason; // 勧める理由
            public bool free;     // 画質を上げる: 容量が増えない / 容量を減らす: 画質に影響しない
        }

        static Item I(bool free, string field, object value, string ja, string en) => new Item { free = free, field = field, value = value, reason = SVCLoc.T(ja, en) };

        static float Round(float v, float step) => (float)Math.Round(Math.Round(v / step) * step, 3);

        /// <summary>インデックスの圧縮のブロックを 1 段細かく (step = −1)・粗く (+1) したもの。無ければ null。</summary>
        internal static SVCFormat? Step(SVCFormat f, int step)
        {
            var sizes = new[] { 4, 5, 6, 8, 10, 12 };
            int i = Array.IndexOf(sizes, SVCFormats.Block(f)) + step;
            return i >= 0 && i < sizes.Length ? SVCFormats.With(sizes[i], SVCFormats.IsHdr(f)) : (SVCFormat?)null;
        }

        public static List<Item> Quality(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f, SpriteVariantReport r, bool shift)
        {
            var list = new List<Item>();
            if (shift && s.HasBase)
            {
                // カラーシフトの追加の色違い: 作るのはカラーシフト区画だけなので、効くのはその間隔だけ
                if (s.MapCell > 8f) list.Add(I(false, nameof(s.sharedMapCell), 8f, "場所ごとの色の変化を、より細かく表せます。", "Expresses color changes across the image in finer steps."));
                return list;
            }

            float margin = Margin(r);
            bool point = s.filterMode == SVCFilter.Point;
            // 容量を増やさないもの (時間だけ)
            if (!shift && !s.alignVariants && (f?.variants ?? 2) >= 2) list.Add(I(true, nameof(s.alignVariants), true, "位置のずれた色違いが崩れなくなります。", "Misaligned variants stop breaking."));
            if (s.compressionQuality < 100) list.Add(I(true, nameof(s.compressionQuality), 100, "ビルドの時間だけ延びます。", "Only the build takes longer."));
            if (s.gridSearch < 30 && s.diceBlockSize >= 0) list.Add(I(true, nameof(s.gridSearch), 30, "ビルドの時間だけ延びます。", "Only the build takes longer."));
            if (!shift && !s.noVariants && s.paletteRefinePasses < 2) list.Add(I(true, nameof(s.paletteRefinePasses), 2, "ほとんどの画像で色が元に近づきます。ビルドの時間だけ延びます。", "Colors get closer to the original for most images; only the build takes longer."));
            if (point && !s.noPadding) list.Add(I(true, nameof(s.noPadding), true, "ポイント (補間なし) では、のりしろが要りません。", "Padding isn't needed with Point."));
            if (!point && s.noPadding) list.Add(I(true, nameof(s.noPadding), false, "補間して描くので、区間の境目に出る細い筋が消えます。", "With filtering, this removes thin lines at area borders."));
            // 容量が増えるもの
            if (s.autoTune && s.autoTuneMinDb < 3f) list.Add(I(false, nameof(s.autoTuneMinDb), Round(s.autoTuneMinDb + 0.5f, 0.1f), "自動調整が、より画質の高い設定を選ぶようになります。", "Auto-tune will choose higher-quality settings."));
            if (s.downscale < 1f) list.Add(I(false, nameof(s.downscale), s.downscale < 0.75f ? 0.75f : 1f, "縮小で失われる細部が減ります。", "Less detail is lost to downscaling."));
            // カラーシフト: 最適加工・パレットは効かない。専用のブロックを増やすのが一番効く。拡大記録は、圧縮で崩れた所 (小さな文字・細い線) だけに効く
            if (shift && !s.HasBase && s.sharedTolerance > 2) list.Add(I(false, nameof(s.sharedTolerance), Mathf.Max(2, s.sharedTolerance - 2), "カラーシフト区画で表しきれない箇所が、より多く専用のブロックになります。", "More places the grid can't express get their own blocks."));
            if (shift)
            {
                if (!s.magnifyComplexAreas) list.Add(I(false, nameof(s.magnifyComplexAreas), true, "小さな文字や、細い線がつぶれているときに効きます。崩れた箇所だけを高い解像度で記録するので、圧縮のブロックを細かくするより、ずっと小さく済みます。ビルドの時間は約 1.5 倍になります。", "Helps when small text such as clock digits or thin lines get lost. Only broken places are stored at a higher resolution, so it costs far less than a finer compression block. The build takes about 1.5x longer."));
            }
            else if (!s.magnifyComplexAreas) list.Add(I(false, nameof(s.magnifyComplexAreas), true, "細かい箇所を高い解像度で記録します。", "Stores fine detail at a higher resolution."));
            else if (s.magnifyLambda > 0.016f) list.Add(I(false, nameof(s.magnifyLambda), Mathf.Max(0.01f, Round(s.magnifyLambda * 0.6f, 0.001f)), "拡大して記録する箇所が増え、細かい箇所が残ります。", "More places are magnified, keeping fine detail."));
            // オリジナル維持度は RDO も決めるので、RDO より先に尋ねる
            if (s.originalFidelity < 100 && s.reuseBlocks) list.Add(I(false, nameof(s.originalFidelity), Mathf.Min(100, s.originalFidelity + 25), "共有の判定が厳しくなり、RDO も弱くなります。", "Sharing gets stricter and RDO weaker."));
            if (!shift && !s.noVariants && f != null && f.colorRichness > 0.5f && s.gridSize < 48) list.Add(I(false, nameof(s.gridSize), SVCFormats.FitPalette(48, s.paletteFormat), "色が豊かな画像なので、マスが足りていない可能性があります。", "The image is rich in color, so the palette may have too few cells."));
            if (!float.IsNaN(margin) && margin < 0 && Step(s.indexBlock, -1) is SVCFormat fine) list.Add(I(false, nameof(s.indexBlock), fine, $"前のビルドは、目安の画質より {-margin:0.0} dB 低くなっています。", $"The last build was {-margin:0.0} dB below the reference."));
            if (s.rdoDeltaE > 0) list.Add(I(false, nameof(s.rdoDeltaE), s.rdoDeltaE <= 0.1f ? 0f : Round(s.rdoDeltaE / 2, 0.05f), "配布サイズを減らすための、わずかな崩れが減ります。", "Reduces the slight damage done to cut the distribution size."));
            if (!shift && s.optimizeEnabled && s.optimizeSmoothDeltaE > 4.5f) list.Add(I(false, nameof(s.optimizeSmoothDeltaE), Mathf.Max(4f, Round(s.optimizeSmoothDeltaE - 1.5f, 0.1f)), "細かな質感が残ります。", "Keeps fine texture."));
            if (s.shareDeltaE > 3f && s.reuseBlocks) list.Add(I(false, nameof(s.shareDeltaE), Mathf.Max(3f, Round(s.shareDeltaE - 1f, 0.1f)), "似ているだけのブロックが共有されにくくなります。", "Blocks that are merely similar are shared less."));
            float shrink = SpriteVariantBuildSettings.DefaultShrinkDeltaE(s.filterMode);
            if (s.shrinkSimpleAreas && s.shrinkDeltaE > shrink) list.Add(I(false, nameof(s.shrinkDeltaE), shrink, "縮小して記録する箇所が減ります。", "Fewer places are stored shrunk."));
            return Sort(list);
        }

        public static List<Item> Size(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f, SpriteVariantReport r, bool shift)
        {
            var list = new List<Item>();
            if (shift && s.HasBase)
            {
                if (s.sharedMapFormat == SVCMapFormat.Uncompressed) list.Add(I(false, nameof(s.sharedMapFormat), SVCMapFormat.Auto, "画質があまり下がらない範囲で、カラーシフト区画を圧縮します。", "Compresses the grid while quality drops only a little."));
                if (s.MapCell < 28f) list.Add(I(false, nameof(s.sharedMapCell), s.MapCell < 14f ? 14f : 28f, "カラーシフト区画が小さくなります。", "Makes the grid smaller."));
                return list;
            }

            float margin = Margin(r);
            bool point = s.filterMode == SVCFilter.Point;
            // 画質に影響しないもの
            if (point && !s.noPadding) list.Add(I(true, nameof(s.noPadding), true, "ポイント (補間なし) では、のりしろが要りません。目安 5〜10 % 小さくなります。", "Padding isn't needed with Point. Roughly 5-10 % smaller."));
            if (!s.lz4AwareCost) list.Add(I(true, nameof(s.lz4AwareCost), true, "配布時の圧縮まで見て、小さくなる方を選びます。", "Picks what ends up smaller after distribution compression."));
            if (!shift && !s.cropToContent) list.Add(I(true, nameof(s.cropToContent), true, "まわりの透明な箇所を記録しません。", "The transparent margin is not stored."));
            if (s.diceBlockSize < 0) list.Add(I(true, nameof(s.diceBlockSize), 0, "透明な箇所を除いて詰めます。", "Packs the image without its transparent areas."));
            if (!s.reuseBlocks && s.diceBlockSize >= 0) list.Add(I(true, nameof(s.reuseBlocks), true, "同じ絵のブロックを 1 つにまとめます。", "Identical blocks are stored once."));
            if (s.gridSearch < 30 && s.diceBlockSize >= 0) list.Add(I(true, nameof(s.gridSearch), 30, "ビルドの時間だけ延びます。", "Only the build takes longer."));
            if (!s.noVariants && !s.HasBase && f != null && f.variants == 1) list.Add(I(true, nameof(s.noVariants), true, "色違いを作る予定がなければ、パレットの分だけ小さく、色も元画像に近くなります。あとから色違いを足すなら、スキップしてください。", "If no color variants are planned, this drops the palette and brings colors closer to the original. Skip it if you will add variants later."));
            // 画質が少し下がるもの (目安より余裕があるほど先に)
            if (s.autoTune && s.autoTuneMinDb > -3f) list.Add(I(false, nameof(s.autoTuneMinDb), Round(s.autoTuneMinDb - 0.5f, 0.1f), "自動調整が、より小さい設定を選ぶようになります。", "Auto-tune will choose smaller settings."));
            if (!float.IsNaN(margin) && margin >= 1.5f && Step(s.indexBlock, 1) is SVCFormat coarse) list.Add(I(false, nameof(s.indexBlock), coarse, $"前のビルドは、目安の画質より {margin:0.0} dB 高く、余裕があります。", $"The last build was {margin:0.0} dB above the reference, so there is room."));
            // オリジナル維持度は RDO も決めるので、RDO より先に尋ねる
            if (s.reuseBlocks && s.originalFidelity > 50) list.Add(I(false, nameof(s.originalFidelity), Mathf.Max(50, s.originalFidelity - 25), "共有が増え、RDO も強くなります。", "More is shared and RDO gets stronger."));
            if (s.rdoDeltaE < 2f && !(s.noVariants && s.sizeTarget > 0)) list.Add(I(false, nameof(s.rdoDeltaE), Mathf.Min(2f, Round(s.rdoDeltaE + 0.5f, 0.05f)), "配布時の圧縮で縮みやすくなります。", "Compresses better for distribution."));
            if (shift && !s.HasBase && s.sharedTolerance < 12) list.Add(I(false, nameof(s.sharedTolerance), Mathf.Min(12, s.sharedTolerance + 3), "専用のブロックが減ります。", "Fewer own blocks are needed."));
            if (!shift && s.magnifyComplexAreas && s.magnifyLambda < 0.05f) list.Add(I(false, nameof(s.magnifyLambda), Round(s.magnifyLambda * 1.6f, 0.001f), "拡大して記録する箇所が減ります。", "Fewer places are magnified."));
            if (!shift && !point && !s.noVariants)
            {
                if (!s.optimizeEnabled) list.Add(I(false, nameof(s.optimizeEnabled), true, "ノイズや小さな揺れが均され、共有・縮小できる箇所が増えます。", "Noise and small wobble are evened out, so more is shared and shrunk."));
                else if (s.optimizeSmoothDeltaE < 5.5f) list.Add(I(false, nameof(s.optimizeSmoothDeltaE), Round(s.optimizeSmoothDeltaE + 1f, 0.1f), "ノイズやディザが均され、共有・縮小できる箇所が増えます。", "Noise and dithering are evened out, so more is shared and shrunk."));
            }
            if (s.reuseBlocks && s.shareDeltaE < 4f) list.Add(I(false, nameof(s.shareDeltaE), Round(s.shareDeltaE + 1f, 0.1f), "共有できるブロックが増えます。", "More blocks are shared."));
            if (!shift && !s.noVariants && f != null && f.colorRichness < 0.3f && s.gridSize > SVCFormats.FitPalette(16, s.paletteFormat))
                list.Add(I(false, nameof(s.gridSize), SVCFormats.FitPalette(16, s.paletteFormat), "色の少ない画像なので、マスが余っている可能性があります。", "The image has few colors, so the palette may have spare cells."));
            if (s.downscale >= 1f && !s.noVariants && f != null && f.gradientRatio >= 0.3f)
                list.Add(I(false, nameof(s.downscale), 0.75f, "グラデーションの多い画像なので、縮小しても目立ちにくくなっています。", "The image is mostly gradients, which hide downscaling well."));
            return Sort(list);
        }

        static List<Item> Sort(List<Item> list) => list.OrderBy(x => x.free ? 0 : 1).ToList();

        /// <summary>前のビルドで、一番悪い色違いが目安より何 dB 良かったか (測っていなければ NaN)。</summary>
        static float Margin(SpriteVariantReport r)
        {
            if (r == null || !r.measured || !r.baselineMeasured || r.psnr.Length == 0 || r.baselinePsnr.Length != r.psnr.Length) return float.NaN;
            return Enumerable.Range(0, r.psnr.Length).Min(k => r.psnr[k] - r.baselinePsnr[k]);
        }
    }
}
