using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 設定画面の「ヘルプ」: 困りごとごとに、それに効く項目と値を、効きやすい順に挙げる。画面 (SVCSettingsGUI.Guide) が 1 つずつ尋ねて設定する。
    /// 値は今の設定から 1 段ずつ動かす (もう一度選べば、さらに動かせる)。今の設定で使わない項目は、画面の側で除かれる。
    /// </summary>
    internal static class SVCHelp
    {
        internal sealed class Topic
        {
            readonly string _ja, _en;
            readonly Action<List> _fill;

            internal Topic(string ja, string en, Action<List> fill)
            {
                _ja = ja;
                _en = en;
                _fill = fill;
            }

            /// <summary>一覧での場所 (/ で小分けのメニューになる)。</summary>
            public string Path => SVCLoc.T(_ja, _en);

            public List<SVCRecommend.Item> Items(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f)
            {
                var l = new List(s, f);
                _fill(l);
                return l.items;
            }
        }

        /// <summary>項目を挙げる側。すでにその値以上 (以下) なら挙げない。</summary>
        internal sealed class List
        {
            public readonly List<SVCRecommend.Item> items = new List<SVCRecommend.Item>();
            public readonly SpriteVariantBuildSettings s;
            readonly SpriteVariantAutoTuner.Features _f;

            public List(SpriteVariantBuildSettings s, SpriteVariantAutoTuner.Features f)
            {
                this.s = s;
                _f = f;
            }

            /// <summary>色違いを作る、不透明な絵 (カラーシフトを勧められる)。</summary>
            public bool ShiftFits => !s.HasBase && _f != null && _f.variants >= 2 && _f.opaqueRatio > 0.99f;
            public bool Single => !s.HasBase && _f != null && _f.variants == 1;

            /// <summary>step だけ上げる (limit まで)。</summary>
            public void Up(string field, float step, float limit) => Move(field, true, v => v < limit - 1e-4f ? Mathf.Min(limit, v + step) : v);
            /// <summary>step だけ下げる (limit まで)。</summary>
            public void Down(string field, float step, float limit) => Move(field, false, v => v > limit + 1e-4f ? Mathf.Max(limit, v - step) : v);

            void Move(string field, bool up, Func<float, float> next)
            {
                object now = Get(field);
                float v = Convert.ToSingle(now), to = (float)Math.Round(next(v), 3);
                if (Mathf.Approximately(v, to)) return;
                Add(field, now is int ? Mathf.RoundToInt(to) : (object)to, up);
            }

            public void On(string field) => Set(field, true, true);
            public void Off(string field) => Set(field, false, false);

            /// <summary>決まった値にする。up は、理由の文の選び方 (オン・上げる / オフ・下げる)。</summary>
            public void Set(string field, object value, bool up)
            {
                if (!Equals(Get(field), value)) Add(field, value, up);
            }

            /// <summary>インデックスの圧縮のブロックを 1 段細かく・粗く (limit まで)。</summary>
            public void Index(bool finer, int limit)
            {
                int b = SVCFormats.Block(s.indexBlock);
                if ((finer ? b > limit : b < limit) && SVCRecommend.Step(s.indexBlock, finer ? -1 : 1) is SVCFormat f) Add(nameof(s.indexBlock), f, finer);
            }

            public void Palette(bool bigger)
            {
                var sizes = SVCSettingsGUI.GridSizeChoices(s.paletteFormat).ToList();
                int to = bigger ? sizes.FirstOrDefault(g => g >= s.gridSize * 1.25f) : sizes.LastOrDefault(g => g <= s.gridSize * 0.8f && g >= 16);
                if (to > 0) Add(nameof(s.gridSize), to, bigger);
            }

            /// <summary>カラーシフト区画の間隔。自動は、一番小さくなる間隔なので、狭くする方だけ挙げる。</summary>
            public void Spacing(bool finer)
            {
                float now = s.sharedMapCell, to = finer ? now <= 0 || now > 8f ? 8f : 5f : now > 0 && now < 14f ? 14f : 28f;
                if (finer ? now <= 0 || to < now : now > 0 && to > now) Add(MapCell, to, !finer);
            }

            public void FinerPaletteFormat()
            {
                int i = Array.IndexOf(SVCFormats.PaletteFormats, s.paletteFormat);
                if (i > 0) Add(nameof(s.paletteFormat), SVCFormats.PaletteFormats[i - 1], true);
            }

            object Get(string field) => typeof(SpriteVariantBuildSettings).GetField(field).GetValue(s);

            void Add(string field, object value, bool up)
            {
                var (ja, en) = Reasons[(field, up)];
                items.Add(new SVCRecommend.Item { field = field, value = value, reason = SVCLoc.T(ja, en) });
            }
        }

        const string AutoTuneTrials = nameof(SpriteVariantBuildSettings.autoTuneTrials), Fidelity = nameof(SpriteVariantBuildSettings.originalFidelity),
            IndexBlock = nameof(SpriteVariantBuildSettings.indexBlock), NoVariants = nameof(SpriteVariantBuildSettings.noVariants),
            Method = nameof(SpriteVariantBuildSettings.colorMethod), SharedTolerance = nameof(SpriteVariantBuildSettings.sharedTolerance), SharedMiddle = nameof(SpriteVariantBuildSettings.sharedMiddle),
            MapCell = nameof(SpriteVariantBuildSettings.sharedMapCell), MapFormat = nameof(SpriteVariantBuildSettings.sharedMapFormat), GridSize = nameof(SpriteVariantBuildSettings.gridSize),
            PaletteFormat = nameof(SpriteVariantBuildSettings.paletteFormat), Rdo = nameof(SpriteVariantBuildSettings.rdoDeltaE),
            SizeTarget = nameof(SpriteVariantBuildSettings.sizeTarget), Uniform = nameof(SpriteVariantBuildSettings.uniformBlockDeltaE),
            Downscale = nameof(SpriteVariantBuildSettings.downscale), DownscaleMethod = nameof(SpriteVariantBuildSettings.downscaleMethod),
            Antialias = nameof(SpriteVariantBuildSettings.sourceAntialias), Crop = nameof(SpriteVariantBuildSettings.cropToContent), Align = nameof(SpriteVariantBuildSettings.alignVariants),
            Optimize = nameof(SpriteVariantBuildSettings.optimizeEnabled), Smooth = nameof(SpriteVariantBuildSettings.optimizeSmoothDeltaE),
            Flat = nameof(SpriteVariantBuildSettings.optimizeFlatDeltaE), MirrorEven = nameof(SpriteVariantBuildSettings.optimizeMirrorDeltaE),
            Redraw = nameof(SpriteVariantBuildSettings.optimizeRedrawPixels), Stray = nameof(SpriteVariantBuildSettings.optimizeStrayDeltaE),
            Spot = nameof(SpriteVariantBuildSettings.optimizeSpotDeltaE), Seam = nameof(SpriteVariantBuildSettings.optimizeSeamDeltaE),
            Dice = nameof(SpriteVariantBuildSettings.diceBlockSize), Reuse = nameof(SpriteVariantBuildSettings.reuseBlocks),
            Share = nameof(SpriteVariantBuildSettings.shareDeltaE), Mirror = nameof(SpriteVariantBuildSettings.mirrorDeltaE),
            MirrorFlip = nameof(SpriteVariantBuildSettings.mirrorFlipExceptDiff), Noise = nameof(SpriteVariantBuildSettings.noiseTolerance),
            MirrorBlend = nameof(SpriteVariantBuildSettings.mirrorBlendWidth), ShiftShare = nameof(SpriteVariantBuildSettings.shiftShare),
            Shrink = nameof(SpriteVariantBuildSettings.shrinkSimpleAreas), ShrinkDeltaE = nameof(SpriteVariantBuildSettings.shrinkDeltaE),
            ShrinkInfo = nameof(SpriteVariantBuildSettings.shrinkMaxInfo),
            Magnify = nameof(SpriteVariantBuildSettings.magnifyComplexAreas), MagnifyLambda = nameof(SpriteVariantBuildSettings.magnifyLambda),
            Pattern = nameof(SpriteVariantBuildSettings.magnifyPattern), SeamBlend = nameof(SpriteVariantBuildSettings.seamBlend),
            SameSpot = nameof(SpriteVariantBuildSettings.sameSpotDeltaE), DiffThreshold = nameof(SpriteVariantBuildSettings.differenceThreshold),
            DiffMin = nameof(SpriteVariantBuildSettings.differenceMinPixels), DiffDilate = nameof(SpriteVariantBuildSettings.differenceDilate),
            Refine = nameof(SpriteVariantBuildSettings.paletteRefinePasses), Seeds = nameof(SpriteVariantBuildSettings.seedTries),
            Filter = nameof(SpriteVariantBuildSettings.filterMode), EasuUse = nameof(SpriteVariantBuildSettings.easuUse),
            Waifu2x = nameof(SpriteVariantBuildSettings.upscaleHint), Snap = nameof(SpriteVariantBuildSettings.snapPaletteCoords),
            NoPadding = nameof(SpriteVariantBuildSettings.noPadding), Mesh = nameof(SpriteVariantBuildSettings.meshType),
            VariantMaterials = nameof(SpriteVariantBuildSettings.variantMaterials), Baseline = nameof(SpriteVariantBuildSettings.measureBaseline),
            Encode = nameof(SpriteVariantBuildSettings.compressionQuality), GridSearch = nameof(SpriteVariantBuildSettings.gridSearch),
            Precision = nameof(SpriteVariantBuildSettings.precision), Lz4 = nameof(SpriteVariantBuildSettings.lz4AwareCost);

        /// <summary>困りごとの一覧 (メニューに出す順)。</summary>
        internal static readonly Topic[] Topics =
        {
            // ---------------------------------------------------------------- 容量
            new Topic("容量削減/イラスト調", "Smaller size/Illustrations", l =>
            {
                l.Down(Downscale, 0.25f, 0.5f);
                l.Up(Waifu2x, 25, 100);
                l.On(Optimize);
                l.Up(Smooth, 1f, 7f);
                l.On(Shrink);
                l.Up(ShrinkDeltaE, 1f, 5f);
                l.Up(Share, 1f, 8f);
                l.Index(false, 10);
            }),
            new Topic("容量削減/写真・背景画", "Smaller size/Photos and painted backgrounds", l =>
            {
                if (l.Single) l.On(NoVariants);
                if (l.ShiftFits) l.Set(Method, SVCColorMethod.Shift, true);
                l.Up(SharedTolerance, 3, 12);
                l.Up(SharedMiddle, 40, 180);
                l.Spacing(false);
                if (l.s.sharedMapFormat == SVCMapFormat.Uncompressed) l.Set(MapFormat, SVCMapFormat.Auto, false);
                if (l.s.sizeTarget == 0) l.Up(Rdo, 0.5f, 2f);
                l.Index(false, 10);
            }),
            new Topic("容量削減/ドット絵", "Smaller size/Pixel art", l =>
            {
                l.Set(Filter, SVCFilter.Point, false);
                l.On(NoPadding);
                l.On(Reuse);
                l.Palette(false);
            }),
            new Topic("容量削減/左右対称の絵", "Smaller size/Symmetric pictures", l =>
            {
                Pack(l);
                l.Up(Mirror, 5f, 25f);
                l.On(MirrorFlip);
                l.Up(MirrorEven, 1f, 5f);
                l.On(ShiftShare);
                l.Up(Noise, 0.25f, 1f);
            }),
            new Topic("容量削減/似た模様のくり返しが多い絵", "Smaller size/Repeating patterns", l =>
            {
                Pack(l);
                l.Up(GridSearch, 20, 60);
                l.Down(Fidelity, 25, 25);
                l.Up(Share, 1f, 8f);
                l.Up(Noise, 0.25f, 1f);
            }),
            new Topic("容量削減/余白や透明な箇所が多い絵", "Smaller size/Lots of transparent area", l =>
            {
                l.Set(Mesh, SVCMeshType.Tight, true);
                Pack(l);
                l.On(Crop);
            }),
            new Topic("容量削減/色違い専用のブロックが多い", "Smaller size/Too many per-variant blocks", l =>
            {
                l.On(Align);
                l.Up(SameSpot, 2f, 12f);
                l.Up(DiffThreshold, 0.1f, 0.6f);
                l.Up(DiffMin, 8, 40);
                l.Down(DiffDilate, 1, 0);
            }),
            new Topic("容量削減/ダウンロードの容量", "Smaller size/Download size", l =>
            {
                l.On(Lz4);
                if (l.s.sizeTarget == 0) l.Set(SizeTarget, 70, true);
                else l.Down(SizeTarget, 10, 30);
                l.Down(Fidelity, 25, 25);
                if (l.s.sizeTarget == 0) l.Up(Rdo, 0.5f, 2f);
                l.Up(Uniform, 0.5f, 2.5f);
            }),
            new Topic("容量削減/実行時のメモリ", "Smaller size/Memory at runtime", l =>
            {
                l.Down(Downscale, 0.25f, 0.5f);
                l.Index(false, 10);
                l.On(Shrink);
                l.Up(ShrinkDeltaE, 1f, 5f);
                l.Up(MagnifyLambda, 0.015f, 0.08f);
                l.Up(Share, 1f, 8f);
                l.Off(VariantMaterials);
            }),

            // ---------------------------------------------------------------- 画質
            new Topic("画質向上/ノイズ軽減", "Better quality/Reduce noise", l =>
            {
                l.Up(Refine, 1, 2);
                l.Up(Seeds, 1, 4);
                l.Down(Rdo, 0.5f, 0f);
                l.On(Magnify);
                l.Down(MagnifyLambda, 0.01f, 0.01f);
                l.Down(Noise, 0.25f, 0f);
                l.Down(Spot, 2f, 4f);
                l.FinerPaletteFormat();
                l.Index(true, 4);
            }),
            new Topic("画質向上/全体がぼやける", "Better quality/Everything looks blurry", l =>
            {
                l.Up(Downscale, 0.25f, 1f);
                l.Up(Waifu2x, 25, 100);
                l.Down(ShrinkDeltaE, 0.5f, 0.5f);
                l.On(Magnify);
                l.Down(MagnifyLambda, 0.01f, 0.01f);
                l.Down(Smooth, 2f, 0f);
                l.Index(true, 4);
            }),
            new Topic("画質向上/細かい模様・文字・線がつぶれる", "Better quality/Fine patterns, text or lines get lost", l =>
            {
                l.On(Magnify);
                l.Up(Pattern, 25, 100);
                l.Down(MagnifyLambda, 0.01f, 0.01f);
                l.Up(Downscale, 0.25f, 1f);
                l.Down(Redraw, 3, 0);
                l.Down(Smooth, 2f, 0f);
                l.Down(Share, 1f, 1f);
                l.Index(true, 4);
            }),
            new Topic("画質向上/グラデーションに縞や段が出る", "Better quality/Bands in gradients", l =>
            {
                l.Off(Snap);
                l.FinerPaletteFormat();
                l.Down(Uniform, 0.5f, 0f);
                l.Down(Flat, 0.5f, 0f);
                l.Down(ShrinkInfo, 1f, 1f);
                l.Down(ShrinkDeltaE, 0.5f, 0.5f);
                l.Palette(true);
                l.Index(true, 4);
            }),
            new Topic("画質向上/色が元の絵と違う・くすむ", "Better quality/Colors look off or dull", l =>
            {
                l.Palette(true);
                l.FinerPaletteFormat();
                l.Up(Refine, 1, 2);
                l.Up(Seeds, 1, 4);
                l.Up(Fidelity, 25, 100);
                l.Down(Share, 1f, 1f);
                l.Down(Smooth, 2f, 0f);
                l.Down(SharedTolerance, 2, 1);
            }),
            new Topic("画質向上/四角い継ぎ目が見える", "Better quality/Square seams are visible", l =>
            {
                l.Up(Fidelity, 25, 100);
                l.Down(Rdo, 0.5f, 0f);
                l.Up(SeamBlend, 0.5f, 1f);
                l.Up(MirrorBlend, 4, 12);
                l.Down(Seam, 2f, 2f);
                l.Down(Share, 1f, 1f);
                l.Down(Uniform, 0.5f, 0f);
                l.Down(ShrinkInfo, 1f, 1f);
                l.Down(ShrinkDeltaE, 0.5f, 0.5f);
            }),
            new Topic("画質向上/細い筋が出る", "Better quality/Thin lines appear", l =>
            {
                if (l.s.filterMode != SVCFilter.Point) l.Off(NoPadding);
                l.Up(SeamBlend, 0.5f, 1f);
                l.Up(MirrorBlend, 4, 12);
            }),
            new Topic("画質向上/左右で違う箇所が同じになる", "Better quality/Left and right become identical", l =>
            {
                l.Up(Fidelity, 25, 100);
                l.Off(MirrorFlip);
                l.Down(Mirror, 4f, 0f);
                l.Down(MirrorEven, 1f, 0f);
                l.Down(Share, 1f, 1f);
                l.Down(Noise, 0.25f, 0f);
            }),
            new Topic("画質向上/質感やディザが消える", "Better quality/Texture or dithering disappears", l =>
            {
                l.Down(Smooth, 2f, 0f);
                l.Down(Flat, 0.5f, 0f);
                l.Down(Redraw, 3, 0);
                l.Up(Pattern, 25, 100);
                l.Down(ShrinkDeltaE, 0.5f, 0.5f);
                l.Down(Noise, 0.25f, 0f);
            }),
            new Topic("画質向上/小さな点や飾りが消える", "Better quality/Small dots or details disappear", l =>
            {
                l.Up(Stray, 20, SpriteVariantBuildSettings.StrayOff);
                l.Up(Spot, 2f, SpriteVariantBuildSettings.SpotOff);
                l.Down(Redraw, 3, 0);
                l.Up(Fidelity, 25, 100);
                l.Down(Noise, 0.25f, 0f);
                l.Down(Share, 1f, 1f);
                l.Down(DiffMin, 4, 1);
            }),
            new Topic("画質向上/一部の色違いだけ崩れる", "Better quality/Only some variants break", l =>
            {
                l.On(Align);
                l.Down(SameSpot, 2f, 1f);
                l.Down(DiffThreshold, 0.1f, 0.1f);
                l.Down(DiffMin, 4, 1);
                l.Up(DiffDilate, 1, 4);
                l.Palette(true);
                l.Down(SharedTolerance, 2, 1);
            }),
            new Topic("画質向上/大きく表示するとぼやける・ギザギザになる", "Better quality/Blurry or jagged when enlarged", l =>
            {
                if (l.s.filterMode == SVCFilter.Bilinear)
                {
                    l.Set(Filter, SVCFilter.Easu, true);
                    l.Off(NoPadding);
                }

                if (l.s.easuUse == SVCEasuUse.NotMagnified) l.Set(EasuUse, SVCEasuUse.Auto, true);
                l.Up(Waifu2x, 25, 100);
                l.Up(Antialias, 50, 100);
                l.Up(Downscale, 0.25f, 1f);
                l.Down(ShrinkDeltaE, 0.5f, 0.5f);
            }),
            new Topic("画質向上/ドット絵をくっきり", "Better quality/Crisp pixel art", l =>
            {
                l.Set(Filter, SVCFilter.Point, false);
                l.On(NoPadding);
                l.Set(Downscale, 1f, true);
                l.Set(DownscaleMethod, SVCDownscale.Nearest, true);
                l.Off(Optimize);
            }),
            new Topic("画質向上/写真・背景画", "Better quality/Photos and painted backgrounds", l =>
            {
                if (l.ShiftFits) l.Set(Method, SVCColorMethod.Shift, true);
                l.Down(SharedTolerance, 2, 1);
                l.Down(SharedMiddle, 40, 0);
                l.Spacing(true);
                l.Down(Rdo, 0.5f, 0f);
                l.Index(true, 4);
            }),

            // ---------------------------------------------------------------- 時間・負荷
            new Topic("ビルド時間", "Build time", l =>
            {
                if (l.s.autoTune) l.Down(AutoTuneTrials, 2, 1);
                l.Off(Magnify);
                l.Down(Waifu2x, 100, 0);
                l.Down(GridSearch, 10, 0);
                if (l.s.diceBlockSize == 0) l.Set(Dice, 16, false);
                l.Down(Seeds, 2, 1);
                l.Down(Refine, 1, 1);
                l.Off(Baseline);
                l.Down(Precision, 50, 50);
                l.Down(Encode, 50, 50);
            }),
            new Topic("描画の負荷", "Rendering cost", l =>
            {
                l.Set(Mesh, SVCMeshType.Tight, true);
                if (l.s.filterMode == SVCFilter.Easu) l.Set(Filter, SVCFilter.Bilinear, false);
                l.On(Snap);
                if (l.s.diceBlockSize > 0) l.Up(Dice, 16, 32);
                l.On(VariantMaterials);
            }),
        };

        /// <summary>詰めて、似たブロックを共有する (ほかの共有の項目の前提)。</summary>
        static void Pack(List l)
        {
            if (l.s.diceBlockSize < 0) l.Set(Dice, 16, true);
            l.On(Reuse);
        }

        /// <summary>項目を動かす理由 (true = 上げる・オン、false = 下げる・オフ)。良い点・注意点の全体は、項目の説明が続けて出る。</summary>
        static readonly Dictionary<(string field, bool up), (string ja, string en)> Reasons = new Dictionary<(string, bool), (string, string)>
        {
            [(AutoTuneTrials, false)] = ("自動調整のビルドの回数が減ります。", "Auto-tune runs fewer builds."),
            [(Fidelity, true)] = ("元の絵に近いブロックだけを共有し、RDO も弱くなります。容量は増えます。", "Only blocks close to the original are shared, and RDO gets weaker. The size grows."),
            [(Fidelity, false)] = ("共有が増え、RDO も強くなります。細かな違いは失われます。", "More is shared and RDO gets stronger. Subtle differences are lost."),
            [(IndexBlock, true)] = ("絵全体の圧縮の崩れが減ります。効果は大きいですが、容量も大きく増えます。", "Less compression damage everywhere. Very effective, but the size grows a lot."),
            [(IndexBlock, false)] = ("容量が大きく減ります。境目のノイズやぼやけは増えます。", "Cuts the size a lot. More noise and blur at edges."),
            [(NoVariants, true)] = ("色違いを作る予定がなければ、パレットの分だけ小さく、色も元画像に近くなります。あとから色違いを足すなら、スキップしてください。", "If no color variants are planned, this drops the palette and brings colors closer to the original. Skip it if you will add variants later."),
            [(Method, true)] = ("色数の多い絵は、パレットよりも、基準の絵とカラーシフト区画で持つ方が向いています。色違いで模様や形が違う絵には向きません。", "Pictures with many colors suit a base picture plus a color shift grid better than a palette. Not for variants whose patterns or shapes differ."),
            [(SharedTolerance, true)] = ("専用のブロックが減ります。カラーシフト区画で表しきれない色の差は残ります。", "Fewer own blocks are needed. Color differences the grid can't express remain."),
            [(SharedTolerance, false)] = ("カラーシフト区画で表しきれない箇所が、より多く専用のブロックになります。容量は増えます。", "More places the grid can't express get their own blocks. The size grows."),
            [(SharedMiddle, true)] = ("許容誤差を少し超えただけの箇所を、色違いの中間の見た目で共有します。専用のブロックが減りますが、ほかの色違いの影や雲がうっすら混ざることがあります。", "Places just over the tolerance share a look halfway between the variants. Fewer own blocks, but faint traces of other variants may show."),
            [(SharedMiddle, false)] = ("ほかの色違いの影や雲がうっすら混ざるのを防ぎます。専用のブロックは増えます。", "Keeps faint traces of other variants from showing. More own blocks are needed."),
            [(MapCell, true)] = ("カラーシフト区画が小さくなります。", "Makes the color shift grid smaller."),
            [(MapCell, false)] = ("場所ごとの色の変化を、より細かく表せます。容量は少し増えます。", "Expresses color changes across the image in finer steps. The size grows a little."),
            [(MapFormat, false)] = ("画質があまり下がらない範囲で、カラーシフト区画を圧縮します。", "Compresses the color shift grid while quality drops only a little."),
            [(GridSize, true)] = ("使える色が増えます。色の多い絵や、色違いで色の付き方が大きく違う絵に効きます。", "More colors are available. Helps rich colors and variants colored very differently."),
            [(GridSize, false)] = ("色の少ない絵なら、マスを減らしても足ります。", "Fewer cells are enough for pictures with few colors."),
            [(PaletteFormat, true)] = ("パレットの色が正確になります。パレットの容量は増えますが、全体から見ればわずかです。", "Palette colors become more accurate. The palette grows, but it is a small part of the total."),
            [(Rdo, true)] = ("配布時の圧縮で縮みやすくなります。実行時のメモリは変わりません。", "Compresses better for distribution. Runtime memory stays the same."),
            [(Rdo, false)] = ("配布サイズを減らすための、わずかな崩れが減ります。", "Reduces the slight damage done to cut the distribution size."),
            [(SizeTarget, true)] = ("配布時の大きさが目標に近づくように、RDO を自動で強めます。", "Strengthens RDO automatically to approach the target distribution size."),
            [(SizeTarget, false)] = ("目標を小さくして、RDO をさらに強めます。", "A smaller target strengthens RDO further."),
            [(Uniform, true)] = ("単色として記録するブロックが増え、配布時の圧縮で縮みやすくなります。", "More blocks are stored as a single color and compress better."),
            [(Uniform, false)] = ("わずかな色の変化が、単色につぶれなくなります。", "Slight color changes are no longer flattened."),
            [(Downscale, true)] = ("縮小で失われる細部が減ります。容量は増えます。", "Less detail is lost to downscaling. The size grows."),
            [(Downscale, false)] = ("画素の数が減り、容量が大きく減ります。輪郭のはっきりしたイラストは、縮小しても比較的崩れにくいです。", "Fewer pixels, so the size drops a lot. Illustrations with clear outlines survive downscaling fairly well."),
            [(DownscaleMethod, true)] = ("色を混ぜずに縮小するので、ドットの色がにじみません。", "Downscales without blending, so pixel colors don't bleed."),
            [(Antialias, true)] = ("元画像の輪郭がギザギザなら、先にならします。もともとなめらかな絵なら、スキップしてください。", "Smooths the outlines first if the source is jagged. Skip this if its edges are already smooth."),
            [(Crop, true)] = ("まわりの透明な箇所を記録しません。", "The transparent margin is not stored."),
            [(Align, true)] = ("位置のずれた色違いを、1 枚目に合わせます。", "Lines misaligned variants up with the first one."),
            [(Optimize, true)] = ("ノイズや小さな揺れが均され、共有・縮小できる箇所が増えます。", "Noise and small wobble are evened out, so more is shared and shrunk."),
            [(Optimize, false)] = ("ビルドの前に絵を描き直さず、元の画素をそのまま使います。", "Uses the original pixels without redrawing them before building."),
            [(Smooth, true)] = ("ノイズやディザが均され、共有・縮小できる箇所が増えます。", "Noise and dithering are evened out, so more is shared and shrunk."),
            [(Smooth, false)] = ("似た色どうしが混ざりにくくなり、細かな質感が残ります。", "Similar colors are blended less, keeping fine texture."),
            [(Flat, false)] = ("わずかな色の揺れやディザが、1 色にそろえられなくなります。", "Slight color variation and dithering are no longer flattened."),
            [(MirrorEven, true)] = ("左右のわずかな色の差がそろい、共有しやすくなります。", "Evens out slight left/right color differences, so more can be shared."),
            [(MirrorEven, false)] = ("左右のわずかな色の差が、そのまま残ります。", "Keeps slight left/right color differences."),
            [(Redraw, false)] = ("共有・縮小のために画素を描き直すことが減ります。", "Fewer pixels are redrawn for the sake of sharing and shrinking."),
            [(Stray, true)] = ("1 画素だけの点が、ノイズとして消されにくくなります。", "Single-pixel dots are less likely to be removed as noise."),
            [(Spot, true)] = ("共有したブロックの点が、薄められにくくなります。", "Dots in shared blocks are less likely to be softened."),
            [(Spot, false)] = ("共有で現れる余計な点を、より小さなものまで薄めます。", "Softens smaller unwanted dots caused by sharing."),
            [(Seam, false)] = ("共有したブロックのつなぎ目を、より小さなずれまでなじませます。", "Blends smaller color shifts at the edges of shared blocks."),
            [(Dice, true)] = ("区画に分けて詰めます。大きい区画ほど、描く四角形が減ります。", "Packs the picture in blocks. Larger blocks mean fewer quads to draw."),
            [(Dice, false)] = ("いくつもの大きさを試さなくなります。", "Stops trying several block sizes."),
            [(Reuse, true)] = ("同じ絵のブロックを 1 つにまとめます。", "Identical blocks are stored once."),
            [(Share, true)] = ("共有できるブロックが増えます。", "More blocks are shared."),
            [(Share, false)] = ("似ているだけのブロックが共有されにくくなります。容量は増えます。", "Blocks that are merely similar are shared less. The size grows."),
            [(Mirror, true)] = ("左右の描き込みが少し違っても、共有するようになります。", "Sides are shared even if they are drawn slightly differently."),
            [(Mirror, false)] = ("左右で違う箇所が、反対側の絵に置き換わりにくくなります。", "Parts that differ are less likely to be replaced by the other side."),
            [(MirrorFlip, true)] = ("はっきり違う箇所のほかは、反対側の反転で描きます。", "Everything except clear differences is drawn as a flip of the other side."),
            [(MirrorFlip, false)] = ("反対側の反転に、まとめて置き換えるのをやめます。", "Stops replacing one side with a flip of the other."),
            [(Noise, true)] = ("1 画素のずれや点のノイズがあっても、共有できるようになります。", "Blocks can be shared despite one-pixel shifts and dot noise."),
            [(Noise, false)] = ("細い線や点の違いを、見逃さずに判定します。", "Differences in thin lines and dots are no longer overlooked."),
            [(MirrorBlend, true)] = ("共有した箇所とのつなぎ目を、より広い幅でなじませます。", "Blends the edges of shared areas over a wider band."),
            [(ShiftShare, true)] = ("対称線が 1 画素ずれた絵でも、左右を共有できます。", "Sides can be shared even if the axis is off by one pixel."),
            [(Shrink, true)] = ("単色やなめらかな箇所を、低い解像度で記録します。", "Stores flat and smooth areas at a lower resolution."),
            [(ShrinkDeltaE, true)] = ("縮小して記録する箇所が増えます。", "More places are stored shrunk."),
            [(ShrinkDeltaE, false)] = ("縮小して記録する箇所が減り、ぼやけや段差が減ります。", "Fewer places are stored shrunk, reducing blur and steps."),
            [(ShrinkInfo, false)] = ("グラデーションの箇所を縮小しなくなり、引き伸ばされた段や境目が減ります。容量は少し増えます。", "Gradients are no longer shrunk, so stretched steps and borders are reduced. The size grows a little."),
            [(Magnify, true)] = ("崩れやすい箇所を高い解像度で記録します。容量とビルドの時間は増えます。", "Stores fragile places at a higher resolution. The size and build time grow."),
            [(Magnify, false)] = ("何度も作り直さなくなり、時間が大きく減ります。細かい箇所の画質は下がります。", "Avoids repeated passes and saves a lot of time. Fine detail gets worse."),
            [(MagnifyLambda, true)] = ("拡大して記録する箇所が減ります。", "Fewer places are magnified."),
            [(MagnifyLambda, false)] = ("拡大して記録する箇所が増えます。容量は増えます。", "More places are magnified. The size grows."),
            [(Pattern, true)] = ("より薄い模様まで、拡大して記録します。", "Fainter patterns are magnified too."),
            [(SeamBlend, true)] = ("くっきりした箇所とぼやけた箇所の境目が、なだらかになります。", "Smooths the border between sharp and soft areas."),
            [(SameSpot, true)] = ("わずかな違いでは、専用のブロックを作らなくなります。", "Slight differences no longer create per-variant blocks."),
            [(SameSpot, false)] = ("ほかの色違いと少し違うだけの箇所にも、専用のブロックを使います。容量は増えます。", "Uses per-variant blocks even for slight differences. The size grows."),
            [(DiffThreshold, true)] = ("うすい違いを、専用のブロックにしなくなります。", "Faint differences no longer get their own blocks."),
            [(DiffThreshold, false)] = ("うすい違いも、その色違いだけの絵として残します。", "Keeps faint differences as part of that variant only."),
            [(DiffMin, true)] = ("小さな点のような違いを無視します。", "Ignores tiny clusters of difference."),
            [(DiffMin, false)] = ("小さな違いも見つけます。", "Detects small differences too."),
            [(DiffDilate, true)] = ("違う箇所のふちのにじみまで、専用のブロックに入ります。", "Includes the soft rim around the difference."),
            [(DiffDilate, false)] = ("違う箇所のまわりを広く取らず、専用のブロックを減らします。", "Takes a narrower margin, so fewer per-variant blocks are made."),
            [(Refine, true)] = ("色の境目のノイズが減ります。ビルドは約 2 秒延びます。", "Less noise at color edges. The build takes about 2 s longer."),
            [(Refine, false)] = ("1 回減らすごとに約 2 秒短くなります。2 回目以降の効果は小さめです。", "Each pass removed saves about 2 s. Passes after the first help little."),
            [(Seeds, true)] = ("運の悪い色の並び方を引きにくくなります。ビルドは約 1 秒延びます。", "Makes an unlucky color layout less likely. The build takes about 1 s longer."),
            [(Seeds, false)] = ("1 つ減らすごとに、約 1 秒短くなります。", "Each seed removed saves about 1 s."),
            [(Filter, true)] = ("拡大する箇所の輪郭を、くっきり描きます。描く負荷は増えます。", "Draws crisp edges where the picture is enlarged. Rendering costs more."),
            [(Filter, false)] = ("描き方を、この用途に合うものに変えます。", "Switches to the filtering that suits this purpose."),
            [(EasuUse, true)] = ("拡大して記録した箇所でも、合う方の描き方を選びます。", "Also picks the better filtering on magnified areas."),
            [(Waifu2x, true)] = ("大きく表示したときの輪郭や線が、くっきりします。容量はほとんど変わりません。", "Outlines and lines look crisper when enlarged. The size barely changes."),
            [(Waifu2x, false)] = ("waifu2x の計算を省きます。大きく表示したときの輪郭は、少し甘くなります。", "Skips the waifu2x computation. Edges get a little softer when enlarged."),
            [(Snap, true)] = ("4 画素が同じ値になる箇所が増え、描画が少し軽くなります。", "More pixels share the same value, so drawing gets slightly cheaper."),
            [(Snap, false)] = ("パレットのマスの間の色も使えるので、段が目立ちにくくなります。", "Colors between palette cells can be used, which hides the steps."),
            [(NoPadding, true)] = ("ポイント (補間なし) では、のりしろが要りません。", "Padding isn't needed with Point."),
            [(NoPadding, false)] = ("区画の境目で、となりの区画の色を拾わなくなります。", "Area borders no longer pick up the neighboring area's color."),
            [(Mesh, true)] = ("絵を詰めて記録し、透明な箇所をなるべく描きません。", "Packs the picture and avoids drawing transparent areas."),
            [(VariantMaterials, true)] = ("初めて表示するときに、マテリアルを複製しなくなります。", "Materials are no longer duplicated on first display."),
            [(VariantMaterials, false)] = ("使わない色違いのマテリアルを、読み込まなくなります。", "Materials of unused variants are no longer loaded."),
            [(Baseline, false)] = ("元画像をそのまま ASTC にした場合との比較を省きます。", "Skips the comparison with plain ASTC."),
            [(Encode, false)] = ("圧縮が速くなります。試している間だけ下げ、仕上げでは戻すのがおすすめです。", "Encodes faster. Lower it while trying things and restore it for the final build."),
            [(GridSearch, true)] = ("共有しやすい区画の位置を、より丁寧に探します。ビルドの時間は延びます。", "Searches harder for block positions that share well. The build takes longer."),
            [(GridSearch, false)] = ("区画の位置を探す時間が減ります。容量は少し増えやすくなります。", "Less time searching for block positions. The size tends to grow slightly."),
            [(Precision, false)] = ("判定のためだけの 1 回目を、速く作ります。", "The first pass, made only for judging, gets faster."),
            [(Lz4, true)] = ("配布時の圧縮まで見て、小さくなる方を選びます。", "Picks what ends up smaller after distribution compression."),
        };
    }
}
