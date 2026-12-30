using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 設定の一覧。項目は「どのタブの、どのまとまりの、いつも見せる / 詳しい設定」で並べる。
    // タブ = 変える頻度 (画像ごと・プロジェクト共通)、まとまり = ジャンル、まとまりの中は影響の大きい順。
    /// <summary>設定の画面 (.svcset のインスペクタ・プリセットのインスペクタ・まとめて作るウィンドウで共通)。</summary>
    sealed class SVCSettingsGUI
    {
        /// <summary>今の設定。「既定値に戻す」などで別のものに替わることがあるので、Draw のあとに受け取る。</summary>
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        /// <summary>元画像 (無ければ空)。</summary>
        public IList<Texture2D> sources = Array.Empty<Texture2D>();
        /// <summary>null 以外なら、設定のものの代わりに使うサブアセットの正規表現 (一括ビルドで、組ごとに決まるとき)。</summary>
        public string groupPattern;
        /// <summary>プリセットのアセットを編集している。</summary>
        public bool isPreset;
        /// <summary>色の凡例を Draw の最後に描かない (DrawLegend を呼び出し側が描く)。</summary>
        public bool legendOutside;
        /// <summary>「既定値に戻す」を Draw の最後に描かない (DrawResetButton を呼び出し側が描く。「詳しいヒント」の行の左)。</summary>
        public bool resetOutside;
        public Action repaint;
        /// <summary>値を変える直前に呼ぶ (Undo 用)。</summary>
        public Action record;
        public Func<SvcSetData> previousResult;
        /// <summary>プリセットを新しく作るときの最初のフォルダ。</summary>
        public Func<string> presetFolder;

        static float ViewWidth => SpriteVariantBuilderWindow.ViewWidth;
        void Repaint() => repaint?.Invoke();

        const int ImageTab = 0, ProjectTab = 1;

        /// <summary>ジャンル (見出し 1 つ)。</summary>
        sealed class Group
        {
            public string key;
            public int tab;
            public string ja, en;
            public bool closed;             // 最初は閉じておく
            public Func<string> summary;    // 見出しの右に出す今の値
            public Action detailHead, foot; // 詳しい設定の前・まとまりの最後に描くもの (検索中は描かない)
            public readonly List<Param> items = new List<Param>();
            public string Title => SVCLoc.T(ja, en);
        }

        /// <summary>設定の項目 1 つ。</summary>
        sealed class Param
        {
            public LocText label;
            public FieldInfo[] fields;
            public Kind? kind;
            public bool detail;             // 「詳しい設定」の中
            public bool auto;               // 自動調整が決める (オンの間は変えられない)
            public bool fixedByBase;        // 追加の色違いではベースと同じ
            public Func<bool> visible;      // 今の設定で意味があるか (無ければ隠す。検索では灰色で出す)
            public Action<GUIContent> draw;
            public Action after;            // 下に出すお知らせ
            public Action onReset;
            public Action<GenericMenu> menu; // 右クリックのメニューに足す項目
            // この描画での状態 (Layout のときに決める)
            public bool shown, changed, usable, own, preset; // own = この設定で固定、preset = プリセットで固定
            public Rect rect;
        }

        List<Group> _groups;
        SearchField _search;
        string _query = "", _activeQuery = "";
        bool _onlyChanged, _activeOnlyChanged, _onlyLocked, _activeOnlyLocked, _activeShowAuto, _tipSearch;
        int _changedCount, _lockedCount;
        SpriteVariantPreset _preset;
        /// <summary>比べる相手: プリセットの値 (無ければ既定値)。_ref は、補間のしかた・オリジナル維持度に連れて変わる既定値を合わせたもの。</summary>
        SpriteVariantBuildSettings _base, _ref;

        static bool ShowAuto
        {
            get => EditorPrefs.GetBool("SpriteVariantCompressor.ShowAuto", false);
            set => EditorPrefs.SetBool("SpriteVariantCompressor.ShowAuto", value);
        }

        static int ActiveTab
        {
            get => Mathf.Clamp(EditorPrefs.GetInt("SpriteVariantCompressor.SettingsTab", ImageTab), 0, 1);
            set => EditorPrefs.SetInt("SpriteVariantCompressor.SettingsTab", value);
        }

        static bool IsOpen(string key, bool def) => EditorPrefs.GetBool("SpriteVariantCompressor.Open." + key, def);
        static void SetOpen(string key, bool v) => EditorPrefs.SetBool("SpriteVariantCompressor.Open." + key, v);

        // 10 進で丸め直す: 0.02 が 0.020000001 になって、触っていないのに「変更あり」と出ないように
        static float Round(float v, float step) => (float)Math.Round(Math.Round(v / step) * step, 6);

        // ------------------------------------------------------------------ 項目の一覧
        List<Group> MakeGroups()
        {
            var list = new List<Group>();
            Group g = null;

            void G(string key, int tab, string ja, string en, bool closed = false, Func<string> summary = null, Action detailHead = null, Action foot = null) =>
                list.Add(g = new Group { key = key, tab = tab, ja = ja, en = en, closed = closed, summary = summary, detailHead = detailHead, foot = foot });

            Param P(LocText label, Kind? kind, string fields, Action<GUIContent> draw, bool detail = false, bool auto = false, bool byBase = false,
                Func<bool> visible = null, Action after = null, Action onReset = null)
            {
                var p = new Param
                {
                    label = label, kind = kind, draw = draw, detail = detail, auto = auto, fixedByBase = byBase, visible = visible, after = after, onReset = onReset,
                    fields = fields.Split(' ').Select(f => typeof(SpriteVariantBuildSettings).GetField(f) ?? throw new MissingFieldException(f)).ToArray(),
                };
                g.items.Add(p);
                return p;
            }

            bool Packed() => settings.diceBlockSize >= 0 && settings.meshType != SVCMeshType.FullRect;
            bool Sharing() => Packed() && settings.reuseBlocks;

            // ================================================================ 画像ごと
            G("auto", ImageTab, "おまかせ", "Let it decide",
                summary: () => settings.autoTune ? SVCLoc.T($"自動調整 {settings.autoTuneMinutes:0.##} 分・{settings.autoTuneTrials} 回", $"auto-tune {settings.autoTuneMinutes:0.##} min, {settings.autoTuneTrials} trials") : SVCLoc.T("自動調整 オフ", "auto-tune off"),
                foot: DrawSuggestButtons);
            P(SVCTexts.AutoTune, null, "autoTune", l => settings.autoTune = EditorGUILayout.Toggle(l, settings.autoTune));
            P(SVCTexts.AutoTuneMinutes, Kind.Quality, "autoTuneMinutes",
                l => settings.autoTuneMinutes = Mathf.Max(0.05f, Round(EditorGUILayout.FloatField(l, settings.autoTuneMinutes), 0.01f)), visible: () => settings.autoTune);
            P(SVCTexts.AutoTuneTrials, Kind.Quality, "autoTuneTrials",
                l => settings.autoTuneTrials = EditorGUILayout.IntSlider(l, settings.autoTuneTrials, 1, SpriteVariantAutoTuner.MaxTrials), visible: () => settings.autoTune);
            P(SVCTexts.AutoTuneMinDb, Kind.Tradeoff, "autoTuneMinDb", l => settings.autoTuneMinDb = Round(EditorGUILayout.Slider(l, settings.autoTuneMinDb, -10f, 10f), 0.1f),
                after: () => Ends(SVCLoc.T("← 容量優先", "← Smaller"), SVCLoc.T("画質優先 →", "Better quality →")));
            P(SVCTexts.AutoTuneGoalDb, Kind.Tradeoff, "autoTuneGoalDb", l => settings.autoTuneGoalDb = Round(EditorGUILayout.Slider(l, settings.autoTuneGoalDb, -10f, 10f), 0.1f),
                after: () => Ends(SVCLoc.T("← 容量優先", "← Smaller"), SVCLoc.T("画質優先 →", "Better quality →")));
            P(SVCTexts.AutoTuneTradeoff, Kind.Tradeoff, "autoTuneTradeoff", l => settings.autoTuneTradeoff = Round(EditorGUILayout.Slider(l, settings.autoTuneTradeoff, 0f, 4f), 0.05f),
                after: () => Ends(SVCLoc.T("← 容量優先 (0 = 使わない)", "← Smaller (0 = off)"), SVCLoc.T("画質優先 →", "Better quality →")));
            P(SVCTexts.ShareNatural, Kind.Tradeoff, "originalFidelity", l =>
                {
                    EditorGUI.BeginChangeCheck();
                    settings.originalFidelity = EditorGUILayout.IntSlider(l, settings.originalFidelity, 0, 100);
                    if (EditorGUI.EndChangeCheck()) settings.ApplyOriginalFidelity();
                }, visible: Sharing, onReset: () => settings.ApplyOriginalFidelity(),
                after: () => Ends(SVCLoc.T("← 多少違ってもきれいなら", "← Clean is enough"), SVCLoc.T("元の見た目を維持 →", "Keep the original look →")));

            G("compress", ImageTab, "圧縮とパレット", "Compression and palette", summary: () =>
                $"{SVCFormats.Label(settings.indexBlock)}" + (PlainActive ? "" : SharedActive ? SVCLoc.T("・カラーシフト", ", Color Shift") : SVCLoc.T($"・パレット {settings.gridSize}", $", palette {settings.gridSize}")));
            P(SVCTexts.IndexBlock, Kind.Tradeoff, "indexBlock", l => settings.indexBlock = FormatPopup(l, settings.indexBlock), auto: true, byBase: true);
            P(SVCTexts.NoVariants, null, "noVariants", l => settings.noVariants = EditorGUILayout.Toggle(l, settings.noVariants),
                after: DrawPlainNote);
            P(SVCTexts.ColorMethod, null, "colorMethod sharedBackground", l =>
                {
                    var old = settings.EffectiveMethod;
                    var now = (SVCColorMethod)EditorGUILayout.Popup(l, (int)old, new[]
                    {
                        new GUIContent(SVCLoc.T("自動判定", "Auto")),
                        new GUIContent(SVCLoc.T("カラーパレット（色数の少ないイラスト向き）", "Color Palette (illustrations with fewer colors)")),
                        new GUIContent(SVCLoc.T("カラーシフト（写真・背景画向き）", "Color Shift (photos and painted backgrounds)")),
                    });
                    if (now != old) SetColorMethod(now);
                },
                visible: () => (isPreset || Variants != 1) && !settings.HasBase, after: DrawMethodNote);
            P(SVCTexts.SharedTolerance, Kind.Tradeoff, "sharedTolerance", l => settings.sharedTolerance = EditorGUILayout.IntSlider(l, settings.sharedTolerance, 1, 40), auto: true,
                visible: () => ShiftPossible && !settings.HasBase);
            P(SVCTexts.SharedMiddle, Kind.Tradeoff, "sharedMiddle", l => settings.sharedMiddle = EditorGUILayout.IntSlider(l, settings.sharedMiddle, 0, 300),
                visible: () => ShiftPossible && !settings.HasBase);
            P(SVCTexts.SharedMapCell, Kind.Tradeoff, "sharedMapCell", DrawMapCell,
                detail: true, visible: () => ShiftPossible);
            P(SVCTexts.SharedMapFormat, Kind.Tradeoff, "sharedMapFormat", l => settings.sharedMapFormat = (SVCMapFormat)EditorGUILayout.IntPopup(l, (int)settings.sharedMapFormat, MapFormatLabels, MapFormatValues),
                visible: () => ShiftPossible);
            P(SVCTexts.GridSize, Kind.Tradeoff, "gridSize", l => settings.gridSize = GridSizePopup(l),
                auto: true, byBase: true, visible: () => !PlainActive && !SharedActive, after: () =>
                {
                    DrawGridSizeNote();
                    DrawIndexForPaletteNote();
                });
            P(SVCTexts.PaletteFormat, Kind.Tradeoff, "paletteFormat",
                l =>
                {
                    var now = (SVCPaletteFormat)EditorGUILayout.IntPopup(l, (int)settings.paletteFormat, PaletteFormatLabels, PaletteFormatValues);
                    if (now != settings.paletteFormat) SetPaletteFormat(now);
                },
                auto: true, visible: () => !PlainActive && !SharedActive, after: DrawSmallPaletteNote);
            P(SVCTexts.RdoLz4, Kind.Tradeoff, "rdoDeltaE", l => settings.rdoDeltaE = DeltaESlider(l, settings.rdoDeltaE, 10f, 0.05f), auto: true,
                visible: () => !(settings.HasBase && SharedActive));
            P(SVCTexts.SizeTarget, Kind.Tradeoff, "sizeTarget", l => settings.sizeTarget = EditorGUILayout.IntSlider(l, settings.sizeTarget, 0, 100), visible: () => PlainActive);
            P(SVCTexts.UniformBlockDeltaE, Kind.Tradeoff, "uniformBlockDeltaE", l => settings.uniformBlockDeltaE = DeltaESlider(l, settings.uniformBlockDeltaE, 5f),
                detail: true, byBase: true);

            G("source", ImageTab, "画像の前処理", "Image preprocessing", summary: () =>
                (settings.downscale < 1f ? SVCLoc.T($"{settings.downscale:0.##} 倍に縮小", $"×{settings.downscale:0.##}") : SVCLoc.T("縮小しない", "full size")) +
                (settings.sourceAntialias > 0 && settings.filterMode != SVCFilter.Point ? SVCLoc.T($"・ギザギザ {settings.sourceAntialias}", $", jaggies {settings.sourceAntialias}") : ""));
            P(SVCTexts.Downscale, Kind.Tradeoff, "downscale", l => settings.downscale = Round(EditorGUILayout.Slider(l, settings.downscale, 0.1f, 1f), 0.01f), byBase: true,
                after: DownscaleInfo);
            P(SVCTexts.DownscaleMethod, Kind.PerImage, "downscaleMethod", l => settings.downscaleMethod = (SVCDownscale)EditorGUILayout.IntPopup(l, (int)settings.downscaleMethod,
                new[]
                {
                    new GUIContent(SVCLoc.T("復元に合わせて強調 (既定)", "Emphasize for restoring (default)")), new GUIContent(SVCLoc.T("エリア平均法", "Area average")),
                    new GUIContent(SVCLoc.T("Lanczos (くっきり。線・文字)", "Lanczos (sharp; lines, text)")), new GUIContent(SVCLoc.T("最近傍 (色を混ぜない。ドット絵)", "Nearest (no blending; pixel art)")),
                },
                new[] { (int)SVCDownscale.Fit, (int)SVCDownscale.Area, (int)SVCDownscale.Lanczos, (int)SVCDownscale.Nearest }),
                auto: true, byBase: true, visible: () => settings.downscale < 1f);
            P(SVCTexts.SourceAntialias, Kind.PerImage, "sourceAntialias", l => settings.sourceAntialias = EditorGUILayout.IntSlider(l, settings.sourceAntialias, 0, 100), byBase: true,
                visible: () => settings.filterMode != SVCFilter.Point);
            P(SVCTexts.Crop, Kind.PerImage, "cropToContent", l => settings.cropToContent = EditorGUILayout.Toggle(l, settings.cropToContent), byBase: true, visible: () => !SharedActive);
            P(SVCTexts.UseSkinning, null, "useSkinning", l => settings.useSkinning = EditorGUILayout.Toggle(l, settings.useSkinning),
                visible: () => !settings.HasBase && string.IsNullOrEmpty(settings.subAssetPattern) && !SharedActive);
            P(SVCTexts.AlignVariants, Kind.Quality, "alignVariants", l => settings.alignVariants = EditorGUILayout.Toggle(l, settings.alignVariants), detail: true, byBase: true, visible: () => !SharedActive);

            G("optimize", ImageTab, "画像の最適加工", "Image optimization", summary: () =>
                !settings.Optimizes ? SVCLoc.T("しない", "off") : settings.optimizeSmoothDeltaE > 0 ? SVCLoc.T($"ならす ΔE {settings.optimizeSmoothDeltaE:0.#}", $"smooth ΔE {settings.optimizeSmoothDeltaE:0.#}") : SVCLoc.T("一部だけ", "partly"));
            P(SVCTexts.OptimizeEnabled, Kind.Tradeoff, "optimizeEnabled", l =>
            {
                bool on = EditorGUILayout.Toggle(l, settings.optimizeEnabled);
                if (on != settings.optimizeEnabled) SetOptimizeEnabled(on);
            }, byBase: true);
            bool Optimizing() => settings.optimizeEnabled;
            bool OptimizingShared() => settings.optimizeEnabled && Sharing();
            P(SVCTexts.OptimizeSmooth, Kind.Tradeoff, "optimizeSmoothDeltaE", l => settings.optimizeSmoothDeltaE = DeltaESlider(l, settings.optimizeSmoothDeltaE, 12f), auto: true, byBase: true, visible: Optimizing);
            P(SVCTexts.OptimizeFlat, Kind.Tradeoff, "optimizeFlatDeltaE", l => settings.optimizeFlatDeltaE = DeltaESlider(l, settings.optimizeFlatDeltaE, 3f, 0.05f), auto: true, byBase: true, visible: Optimizing);
            P(SVCTexts.OptimizeMirror, Kind.Tradeoff, "optimizeMirrorDeltaE", l => settings.optimizeMirrorDeltaE = DeltaESlider(l, settings.optimizeMirrorDeltaE, 6f), auto: true, byBase: true, visible: OptimizingShared);
            P(SVCTexts.OptimizeRedraw, Kind.Tradeoff, "optimizeRedrawPixels", l => settings.optimizeRedrawPixels = EditorGUILayout.IntSlider(l, settings.optimizeRedrawPixels, 0, 16), auto: true, byBase: true, visible: () => settings.optimizeEnabled && Packed());
            P(SVCTexts.OptimizeStray, Kind.Tradeoff, "optimizeStrayDeltaE", l => settings.optimizeStrayDeltaE = Mathf.Round(EditorGUILayout.Slider(l, settings.optimizeStrayDeltaE, 10f, SpriteVariantBuildSettings.StrayOff)), auto: true, byBase: true, visible: Optimizing,
                after: () => OffAtRight(SVCLoc.T("← 多く消す", "← Remove more")));
            P(SVCTexts.OptimizeSpot, Kind.Tradeoff, "optimizeSpotDeltaE", l => settings.optimizeSpotDeltaE = Round(EditorGUILayout.Slider(l, settings.optimizeSpotDeltaE, 1f, SpriteVariantBuildSettings.SpotOff), 0.1f), auto: true, byBase: true, visible: OptimizingShared,
                after: () => OffAtRight(SVCLoc.T("← 小さな差も薄める", "← Soften small ones too")));
            P(SVCTexts.OptimizeSeam, Kind.Tradeoff, "optimizeSeamDeltaE", l => settings.optimizeSeamDeltaE = Round(EditorGUILayout.Slider(l, settings.optimizeSeamDeltaE, 1f, SpriteVariantBuildSettings.SeamOff), 0.1f), auto: true, byBase: true, visible: OptimizingShared,
                after: () => OffAtRight(SVCLoc.T("← 小さなずれもなじませる", "← Blend small shifts too")));

            G("share", ImageTab, "詰め方と共有", "Packing and sharing", summary: () =>
                !Packed() ? SVCLoc.T("詰めない", "no packing")
                    : (settings.diceBlockSize == 0 ? SVCLoc.T("大きさ 自動", "auto size") : $"{settings.diceBlockSize} px") +
                      (settings.reuseBlocks ? SVCLoc.T($"・共有 ΔE {settings.shareDeltaE:0.#}", $", share ΔE {settings.shareDeltaE:0.#}") : SVCLoc.T("・共有しない", ", no sharing")));
            P(SVCTexts.DiceBlockSize, Kind.PerImage, "diceBlockSize", DrawDiceBlockSize, byBase: true, visible: () => settings.meshType != SVCMeshType.FullRect, after: () => DiceFitInfo(settings));
            P(SVCTexts.ReuseBlocks, Kind.PerImage, "reuseBlocks", l => settings.reuseBlocks = EditorGUILayout.Toggle(l, settings.reuseBlocks), byBase: true, visible: Packed);
            P(SVCTexts.ReuseTolerance, Kind.Tradeoff, "shareDeltaE", l => settings.shareDeltaE = DeltaESlider(l, settings.shareDeltaE, 30f), auto: true, byBase: true, visible: Sharing);
            P(SVCTexts.MirrorDiffTolerance, Kind.Tradeoff, "mirrorDeltaE", l => settings.mirrorDeltaE = DeltaESlider(l, settings.mirrorDeltaE, 50f), byBase: true, visible: Sharing);
            P(SVCTexts.MirrorFlipExceptDiff, Kind.Tradeoff, "mirrorFlipExceptDiff", l => settings.mirrorFlipExceptDiff = EditorGUILayout.Toggle(l, settings.mirrorFlipExceptDiff),
                detail: true, auto: true, byBase: true, visible: () => Sharing() && settings.mirrorDeltaE > 0);
            P(SVCTexts.NoiseTolerance, Kind.Tradeoff, "noiseTolerance", l => settings.noiseTolerance = PercentSlider(l, settings.noiseTolerance, 100f), detail: true, auto: true, byBase: true, visible: () => Sharing() || ShiftPossible);
            P(SVCTexts.ShareByLines, Kind.Tradeoff, "shareByLines", l => settings.shareByLines = EditorGUILayout.Toggle(l, settings.shareByLines), detail: true, auto: true, byBase: true, visible: Sharing);
            P(SVCTexts.ShareClumpTolerance, Kind.Tradeoff, "shareClumpTolerance", l => settings.shareClumpTolerance = Round(EditorGUILayout.Slider(l, settings.shareClumpTolerance, 0f, 1f), 0.01f),
                detail: true, auto: true, byBase: true, visible: () => Sharing() && settings.shareByLines);
            P(SVCTexts.ShareLooseness, Kind.Tradeoff, "shareLooseness", l => settings.shareLooseness = Round(EditorGUILayout.Slider(l, settings.shareLooseness, 0f, 1f), 0.01f),
                detail: true, auto: true, byBase: true, visible: Sharing);
            P(SVCTexts.MirrorBlendWidth, Kind.Quality, "mirrorBlendWidth", l => settings.mirrorBlendWidth = EditorGUILayout.IntSlider(l, settings.mirrorBlendWidth, 0, 16), detail: true, byBase: true, visible: Sharing);
            P(SVCTexts.ShiftShare, Kind.PerImage, "shiftShare", l => settings.shiftShare = EditorGUILayout.Toggle(l, settings.shiftShare), detail: true, byBase: true, visible: Sharing);

            G("detailLevel", ImageTab, "区画ごとの解像度", "Resolution by area", summary: () => !Packed() ? SVCLoc.T("詰めないので使わない", "not used without packing")
                : (settings.shrinkSimpleAreas ? SVCLoc.T($"縮小 ΔE {settings.shrinkDeltaE:0.#}", $"shrink ΔE {settings.shrinkDeltaE:0.#}") : SVCLoc.T("縮小なし", "no shrink")) +
                  (settings.magnifyComplexAreas ? SVCLoc.T($"・拡大 {settings.magnifyLambda:0.###}", $", magnify {settings.magnifyLambda:0.###}") : SVCLoc.T("・拡大なし", ", no magnify")));
            P(SVCTexts.ShrinkSimpleAreas, Kind.PerImage, "shrinkSimpleAreas", l => settings.shrinkSimpleAreas = EditorGUILayout.Toggle(l, settings.shrinkSimpleAreas), byBase: true, visible: Packed);
            P(SVCTexts.ShrinkMaxStep, Kind.Tradeoff, "shrinkDeltaE", l => settings.shrinkDeltaE = DeltaESlider(l, settings.shrinkDeltaE, 25f), auto: true, byBase: true,
                visible: () => Packed() && settings.shrinkSimpleAreas);
            P(SVCTexts.ShrinkMaxInfo, Kind.Tradeoff, "shrinkMaxInfo", l => settings.shrinkMaxInfo = Round(EditorGUILayout.Slider(l, settings.shrinkMaxInfo, 0f, SpriteVariantBuildSettings.ShrinkInfoOff), 0.1f), byBase: true,
                visible: () => Packed() && settings.shrinkSimpleAreas);
            P(SVCTexts.MagnifyComplexAreas, Kind.Quality, "magnifyComplexAreas", l => settings.magnifyComplexAreas = EditorGUILayout.Toggle(l, settings.magnifyComplexAreas), byBase: true, visible: Packed);
            bool Magnify() => Packed() && settings.magnifyComplexAreas;
            P(SVCTexts.MagnifyLambda, Kind.Tradeoff, "magnifyLambda", l => settings.magnifyLambda = Round(EditorGUILayout.Slider(l, settings.magnifyLambda, 0.01f, 0.2f), 0.001f), auto: true, byBase: true, visible: Magnify);
            P(SVCTexts.MagnifyPattern, Kind.Tradeoff, "magnifyPattern", l => settings.magnifyPattern = EditorGUILayout.IntSlider(l, settings.magnifyPattern, 0, 100), byBase: true, visible: Magnify);
            P(SVCTexts.MagnifyMode, Kind.Tradeoff, "magnifyMode", l => MagnifyModePopup(settings), detail: true, byBase: true, visible: Magnify,
                after: () => MagnifyModeInfo(Effective));
            P(SVCTexts.SeamBlend, Kind.Quality, "seamBlend", l => settings.seamBlend = PercentSlider(l, settings.seamBlend, 100f), detail: true, byBase: true,
                visible: () => Packed() && (settings.magnifyComplexAreas || settings.shrinkSimpleAreas));

            G("difference", ImageTab, "色違いごとに形が違う部分", "Parts that differ per variant", summary: () => $"ΔE {settings.sameSpotDeltaE:0.#}",
                detailHead: () => EditorGUILayout.LabelField(SVCTexts.DifferenceTuningHelp.Text, EditorStyles.wordWrappedMiniLabel));
            P(SVCTexts.SameSpotTolerance, Kind.Tradeoff, "sameSpotDeltaE", l => settings.sameSpotDeltaE = DeltaESlider(l, settings.sameSpotDeltaE, 30f), auto: true, byBase: true, visible: Packed);
            P(SVCTexts.DifferenceThreshold, Kind.Tradeoff, "differenceThreshold", l => settings.differenceThreshold = EditorGUILayout.Slider(l, settings.differenceThreshold, 0.02f, 0.9f), detail: true, auto: true);
            P(SVCTexts.DifferenceMinPixels, Kind.Tradeoff, "differenceMinPixels", l => settings.differenceMinPixels = EditorGUILayout.IntSlider(l, settings.differenceMinPixels, 1, 256), detail: true, auto: true);
            P(SVCTexts.DifferenceDilate, Kind.PerImage, "differenceDilate", l => settings.differenceDilate = EditorGUILayout.IntSlider(l, settings.differenceDilate, 0, 8), detail: true, auto: true);

            G("train", ImageTab, "パレットの学習 (ふだんは触らなくてよい)", "Palette training (normally leave as is)", closed: true);
            P(SVCTexts.PaletteRefinePasses, Kind.Quality, "paletteRefinePasses", l => settings.paletteRefinePasses = EditorGUILayout.IntSlider(l, settings.paletteRefinePasses, 0, 3), auto: true, byBase: true);
            P(SVCTexts.SomContrastWeight, Kind.PerImage, "somContrastWeight", l => settings.somContrastWeight = EditorGUILayout.Slider(l, settings.somContrastWeight, 0f, 64f), auto: true, byBase: true);
            P(SVCTexts.SomBlendSamples, Kind.Quality, "somBlendSamples", l => settings.somBlendSamples = EditorGUILayout.Slider(l, settings.somBlendSamples, 0f, 1f), auto: true, byBase: true);
            P(SVCTexts.SomSigma, Kind.Quality, "somFinalSigma", l => settings.somFinalSigma = EditorGUILayout.Slider(l, settings.somFinalSigma, 0.3f, 4f), auto: true, byBase: true);
            P(SVCTexts.SomIterations, Kind.Quality, "somIterations", l => settings.somIterations = EditorGUILayout.IntSlider(l, settings.somIterations, 10, 100), auto: true, byBase: true);
            P(SVCTexts.SomSamples, Kind.Quality, "somSamples", l => settings.somSamples = EditorGUILayout.IntField(l, settings.somSamples), auto: true, byBase: true);
            P(SVCTexts.Smoothness, Kind.PerImage, "smoothness", l => settings.smoothness = EditorGUILayout.FloatField(l, settings.smoothness), auto: true, byBase: true);
            P(SVCTexts.SmoothIterations, Kind.Quality, "smoothIterations", l => settings.smoothIterations = EditorGUILayout.IntSlider(l, settings.smoothIterations, 0, 100), auto: true, byBase: true);
            P(SVCTexts.PaletteSmoothness, Kind.PerImage, "paletteSmoothness", l => settings.paletteSmoothness = EditorGUILayout.FloatField(l, settings.paletteSmoothness), auto: true, byBase: true);
            P(SVCTexts.SeedTries, Kind.Quality, "seedTries", l => settings.seedTries = EditorGUILayout.IntSlider(l, settings.seedTries, 1, 8), byBase: true);
            P(SVCTexts.Seed, null, "seed", l => settings.seed = EditorGUILayout.IntField(l, settings.seed), auto: true, byBase: true);

            // ================================================================ プロジェクト共通
            G("draw", ProjectTab, "描き方", "Drawing", summary: () => settings.filterMode == SVCFilter.Point ? SVCLoc.T("ポイント", "Point") : settings.filterMode == SVCFilter.Easu ? "FSR 1" : SVCLoc.T("バイリニア", "Bilinear"));
            P(SVCTexts.FilterMode, null, "filterMode", l =>
            {
                settings.FixFilter();
                var old = settings.filterMode;
                settings.filterMode = (SVCFilter)EditorGUILayout.IntPopup(l, (int)settings.filterMode,
                    new[] { new GUIContent(SVCLoc.T("バイリニア (4 画素を混ぜる)", "Bilinear (blend 4 pixels)")), new GUIContent(SVCLoc.T("ポイント (補間なし)", "Point (no filter)")),
                        new GUIContent(SVCLoc.T("FSR 1 (拡大する箇所の境目をくっきり)", "FSR 1 (crisp edges where magnified)")) },
                    new[] { (int)SVCFilter.Bilinear, (int)SVCFilter.Point, (int)SVCFilter.Easu });
                if (settings.filterMode != old) OnFilterChanged(settings, old);
            }, after: () => PaddingInfo(settings));
            P(SVCTexts.EasuUse, null, "easuUse", l => settings.easuUse = (SVCEasuUse)EditorGUILayout.IntPopup(l, (int)settings.easuUse,
                new[] { new GUIContent(SVCLoc.T("バイリニアと使い分ける", "Choose per area (FSR 1 or bilinear)")), new GUIContent(SVCLoc.T("拡大記録には使わない", "Not on magnified areas")),
                    new GUIContent(SVCLoc.T("一定以下の倍率で使う", "Up to a scale")), new GUIContent(SVCLoc.T("常に使う", "Always")) },
                new[] { (int)SVCEasuUse.Auto, (int)SVCEasuUse.NotMagnified, (int)SVCEasuUse.UpToScale, (int)SVCEasuUse.Always }), visible: () => settings.filterMode == SVCFilter.Easu);
            P(SVCTexts.EasuMaxScale, null, "easuMaxScale", l => settings.easuMaxScale = EditorGUILayout.Slider(l, settings.easuMaxScale, 0.1f, 1f),
                visible: () => settings.filterMode == SVCFilter.Easu && settings.easuUse == SVCEasuUse.UpToScale);
            P(SVCTexts.LeaveFsrToScreen, null, "leaveFsrToScreen", l => settings.leaveFsrToScreen = EditorGUILayout.Toggle(l, settings.leaveFsrToScreen),
                visible: () => settings.filterMode == SVCFilter.Easu);
            P(SVCTexts.UpscaleHint, Kind.Quality, "upscaleHint", l => settings.upscaleHint = EditorGUILayout.IntSlider(l, settings.upscaleHint, 0, 100), byBase: true,
                visible: () => settings.filterMode != SVCFilter.Point).menu = ReferenceMenu;
            P(SVCTexts.SnapPaletteCoords, Kind.Tradeoff, "snapPaletteCoords", l => settings.snapPaletteCoords = EditorGUILayout.Toggle(l, settings.snapPaletteCoords), visible: () => !PlainActive);
            P(SVCTexts.NoPadding, Kind.Tradeoff, "noPadding", l => settings.noPadding = EditorGUILayout.Toggle(l, settings.noPadding), detail: true, auto: true, byBase: true);

            G("sprite", ProjectTab, "Sprite", "Sprite", summary: () => settings.pixelsPerUnit > 0 ? $"PPU {settings.pixelsPerUnit:0.##}" : SVCLoc.T("PPU は元画像と同じ", "PPU as source"));
            P(SVCTexts.PixelsPerUnit, null, "pixelsPerUnit", l =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool own = EditorGUILayout.Toggle(l, settings.pixelsPerUnit > 0);
                    if (!own) settings.pixelsPerUnit = 0;
                    else
                    {
                        if (settings.pixelsPerUnit <= 0) settings.pixelsPerUnit = 100;
                        settings.pixelsPerUnit = Mathf.Max(0.01f, EditorGUILayout.FloatField(settings.pixelsPerUnit));
                    }
                }
            }, byBase: true);
            P(SVCTexts.Pivot, null, "pivot customPivot", DrawPivot, byBase: true);
            P(SVCTexts.MeshType, null, "meshType", l => settings.meshType = (SVCMeshType)EditorGUILayout.IntPopup(l, (int)settings.meshType,
                new[] { new GUIContent("Tight"), new GUIContent("Full Rect") }, new[] { 0, 1 }), byBase: true);
            P(SVCTexts.GeneratePhysicsShape, null, "generatePhysicsShape", l => settings.generatePhysicsShape = EditorGUILayout.Toggle(l, settings.generatePhysicsShape), byBase: true);

            G("materials", ProjectTab, "いっしょに作るマテリアル", "Materials to create");
            P(SVCTexts.GenerateUiMaterial, null, "generateUiMaterial", l => settings.generateUiMaterial = EditorGUILayout.Toggle(l, settings.generateUiMaterial));
            P(SVCTexts.VariantMaterials, Kind.Tradeoff, "variantMaterials", l => settings.variantMaterials = EditorGUILayout.Toggle(l, settings.variantMaterials));

            G("report", ProjectTab, "画質の目安と測り方", "Quality reference and metric", summary: () => $"{SVCFormats.Label(settings.baselineBlock)}・{settings.qualityMetric.ToString().ToUpperInvariant()}");
            P(SVCTexts.BaselineBlock, null, "baselineBlock", l => settings.baselineBlock = FormatPopup(l, settings.baselineBlock), visible: () => settings.measureBaseline || settings.autoTune);
            P(SVCTexts.QualityMetric, null, "qualityMetric", l => settings.qualityMetric = (SVCMetric)EditorGUILayout.IntPopup(l, (int)settings.qualityMetric,
                new[] { new GUIContent("PSNR"), new GUIContent("SSIM"), new GUIContent(SVCLoc.T("FLIP (既定。見た目の差)", "FLIP (default; visible difference)")) }, new[] { 0, 1, 3 }));
            P(SVCTexts.MeasureQuality, null, "measureQuality", l => settings.measureQuality = EditorGUILayout.Toggle(l, settings.measureQuality || settings.autoTune), detail: true, auto: true);
            P(SVCTexts.MeasureBaseline, null, "measureBaseline", l => settings.measureBaseline = EditorGUILayout.Toggle(l, settings.measureBaseline || settings.autoTune), detail: true, auto: true);

            G("effort", ProjectTab, "ビルドの丁寧さ", "Build effort", summary: () => SVCLoc.T($"圧縮 {settings.compressionQuality}・境目探索 {settings.gridSearch}", $"encode {settings.compressionQuality}, grid search {settings.gridSearch}"));
            P(SVCTexts.Quality, Kind.Quality, "compressionQuality", l => settings.compressionQuality = EditorGUILayout.IntSlider(l, settings.compressionQuality, 0, 100), auto: true);
            P(SVCTexts.GridSearch, Kind.Quality, "gridSearch", l => settings.gridSearch = EditorGUILayout.IntSlider(l, settings.gridSearch, 0, 100), byBase: true, visible: Packed);
            P(SVCTexts.Precision, Kind.Tradeoff, "precision", l => settings.precision = EditorGUILayout.IntSlider(l, settings.precision, 0, 100), detail: true, auto: true);
            P(SVCTexts.Lz4AwareCost, Kind.PerImage, "lz4AwareCost", l => settings.lz4AwareCost = EditorGUILayout.Toggle(l, settings.lz4AwareCost), detail: true, byBase: true);
            return list;
        }

        // ------------------------------------------------------------------ 描画
        public void Draw()
        {
            _groups ??= MakeGroups();
            _search ??= new SearchField();
            if (Event.current.type == EventType.Layout || _ref == null) Refresh();
            float oldWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(ViewWidth * 0.42f, 130f, 280f);
            try
            {
                EditorGUILayout.Space();
                if (!isPreset) DrawPreset();
                DrawFinder();
                bool finding = Finding;
                if (!finding) DrawTabs();

                int hits = 0;
                foreach (var g in _groups)
                    if (finding || g.tab == ActiveTab) hits += DrawGroup(g, finding);
                if (finding && hits == 0)
                    EditorGUILayout.HelpBox(_activeQuery.Length > 0 ? SVCLoc.T("見つかりません。", "Nothing found.") : _activeOnlyLocked ? SVCLoc.T("固定した項目はありません。項目名を右クリックすると固定できます。", "No locked settings. Right-click a setting to lock it.")
                        : SVCLoc.T("変えた項目はありません。", "No settings were changed."), MessageType.None);
                if (!legendOutside) DrawLegend();
                if (!resetOutside)
                    using (new EditorGUILayout.HorizontalScope())
                        DrawResetButton();
            }
            finally
            {
                EditorGUIUtility.labelWidth = oldWidth;
            }
        }

        /// <summary>色の凡例 (legendOutside なら、呼び出し側が好きな所で描く)。</summary>
        public void DrawLegend()
        {
            _groups ??= MakeGroups();
            if (Event.current.type == EventType.Layout || _ref == null) Refresh();
            DrawKindLegend();
        }

        /// <summary>「既定値に戻す」のボタン (横並びの中に置く)。戻したら true。</summary>
        public bool DrawResetButton()
        {
            _groups ??= MakeGroups();
            if (Event.current.type == EventType.Layout || _ref == null) Refresh();
            var label = new GUIContent(_preset != null ? SVCLoc.T("プリセットの値に戻す", "Reset to the preset") : SVCTexts.ResetDefaults.Text, SVCTexts.ResetDefaults.Tooltip);
            if (!GUILayout.Button(label, GUILayout.ExpandWidth(false)) ||
                !EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("固定した項目を除くすべての設定を戻しますか？", "Reset every setting except the locked ones?"), SVCLoc.T("戻す", "Reset"), SVCLoc.T("やめる", "Cancel")))
                return false;
            record?.Invoke();
            SVCPresets.CopyAll(_base, settings, settings.lockedFields);
            GUI.FocusControl(null);
            GUI.changed = true;
            return true;
        }

        /// <summary>どの項目を出すか・既定値から変わっているかを決める (Layout のときだけ。描いている途中で項目の数が変わらないように)。</summary>
        void Refresh()
        {
            _activeQuery = (_query ?? "").Trim();
            _activeOnlyChanged = _onlyChanged;
            _activeOnlyLocked = _onlyLocked;
            _activeShowAuto = ShowAuto;
            _preset = isPreset ? null : SVCPresets.Load(settings.presetGuid);
            SVCPresets.ApplyLocked(settings, _preset); // プリセットで固定した値はいつも今のプリセットのもの
            _base = _preset != null ? _preset.settings.Clone() : new SpriteVariantBuildSettings();
            _base.magnifyMode = _base.MagnifyMode;
            _ref = _base.Clone();
            _ref.ApplyFilterDefaults(_ref.filterMode, settings.filterMode);
            if (settings.originalFidelity != _base.originalFidelity)
            {
                _ref.originalFidelity = settings.originalFidelity;
                _ref.ApplyOriginalFidelity();
            }

            _changedCount = _lockedCount = 0;
            var words = _activeQuery.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
            // まず項目名・見出しで探し、無ければ説明の文からも探す
            _tipSearch = words.Length > 0 && !_groups.Any(g => g.items.Any(p => Matches(g, p, words, false)));
            foreach (var g in _groups)
                foreach (var p in g.items)
                {
                    p.own = p.fields.All(f => settings.lockedFields.Contains(f.Name));
                    p.preset = _preset != null && p.fields.All(f => _preset.settings.lockedFields.Contains(f.Name));
                    if (p.own || p.preset) _lockedCount++;
                    // 固定した項目は自動調整が変えないので、オンの間も値を選べる
                    bool visible = p.visible == null || p.visible(), locked = p.auto && settings.autoTune && !p.own && !p.preset;
                    p.usable = visible && !locked && !p.preset && !(p.fixedByBase && settings.HasBase);
                    p.changed = p.usable && p.fields.Any(f => !Equals(Value(f, settings), Value(f, Reference(f))));
                    if (p.changed) _changedCount++;

                    p.shown = words.Length > 0 ? Matches(g, p, words, _tipSearch)
                        : Finding || visible && (!locked || _activeShowAuto);
                    if (_activeOnlyChanged) p.shown &= p.changed;
                    if (_activeOnlyLocked) p.shown &= p.own || p.preset;
                }
        }

        SpriteVariantBuildSettings Reference(FieldInfo f) => f.Name == nameof(settings.originalFidelity) || f.Name == nameof(settings.filterMode) ? _base : _ref;

        /// <summary>検索・絞り込みをしている (タブをまたいで並べる)。</summary>
        bool Finding => _activeQuery.Length > 0 || _activeOnlyChanged || _activeOnlyLocked;

        static object Value(FieldInfo f, SpriteVariantBuildSettings s) => f.Name == nameof(s.magnifyMode) ? s.MagnifyMode : f.GetValue(s) is float v ? (object)(float)Math.Round(v, 5) : f.GetValue(s);

        static bool Matches(Group g, Param p, string[] words, bool tips) => words.All(w =>
            p.label.Matches(w, tips) || Has(g.ja, w) || Has(g.en, w) || p.fields.Any(f => Has(f.Name, w)));

        static bool Has(string text, string word) => text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>プリセットの選択。</summary>
        void DrawPreset()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var now = (SpriteVariantPreset)EditorGUILayout.ObjectField(SVCTexts.Preset, _preset, typeof(SpriteVariantPreset), false);
                if (now != _preset) ChoosePreset(now);
                if (GUILayout.Button("▾", EditorStyles.miniButton, GUILayout.Width(22))) PresetMenu();
            }

            if (_preset == null && !string.IsNullOrEmpty(settings.presetGuid))
                EditorGUILayout.HelpBox(SVCLoc.T("プリセットが見つかりません。今入っている値をそのまま使います。", "The preset is missing. The current values are used as they are."), MessageType.Warning);
        }

        void PresetMenu()
        {
            var m = new GenericMenu();
            void Item(string ja, string en, bool on, Action a)
            {
                var c = new GUIContent(SVCLoc.T(ja, en));
                if (on) m.AddItem(c, false, () =>
                {
                    record?.Invoke();
                    a();
                    Repaint();
                });
                else m.AddDisabledItem(c);
            }

            // プロジェクトにあるプリセットから選ぶ
            var all = AssetDatabase.FindAssets("t:" + nameof(SpriteVariantPreset)).Select(AssetDatabase.GUIDToAssetPath).OrderBy(x => x, StringComparer.Ordinal).ToList();
            foreach (string path in all)
            {
                var p = AssetDatabase.LoadAssetAtPath<SpriteVariantPreset>(path);
                if (p != null) m.AddItem(new GUIContent(p.name), p == _preset, () => ChoosePreset(p));
            }

            if (all.Count > 0) m.AddSeparator("");
            Item("今の設定から新しいプリセットを作る…", "New preset from these settings...", true, () =>
            {
                var p = SVCPresets.CreateAsset(settings, presetFolder?.Invoke());
                if (p == null) return;
                // 固定はプリセットに移る
                settings.lockedFields.Clear();
                SVCPresets.Assign(settings, p, false);
                EditorGUIUtility.PingObject(p);
            });
            Item("プリセットを開く", "Open the preset", _preset != null, () => Selection.activeObject = _preset);
            Item("プリセットを使わない (値はそのまま)", "Stop using the preset (keep values)", !string.IsNullOrEmpty(settings.presetGuid), () => settings.presetGuid = "");
            m.ShowAsContext();
        }

        void ChoosePreset(SpriteVariantPreset p)
        {
            if (p == _preset) return;
            int a = p == null ? 0 : _changedCount == 0 ? 0 : EditorUtility.DisplayDialogComplex("Sprite Variant Compressor",
                SVCLoc.T($"「{p.name}」を使います。固定していない項目の値も、プリセットの値にしますか？", $"Using \"{p.name}\". Also set the unlocked settings to the preset's values?"),
                SVCLoc.T("すべてプリセットの値に", "Use all values"), SVCLoc.T("やめる", "Cancel"), SVCLoc.T("固定した項目だけ", "Locked ones only"));
            if (a == 1) return;
            record?.Invoke();
            SVCPresets.Assign(settings, p, a == 0);
            GUI.FocusControl(null);
            GUI.changed = true;
            Repaint();
        }

        /// <summary>自動調整の下限・上限を決める (value が null なら外す)。下限が上限を超えたら、もう一方を同じ値にする。</summary>
        void SetBound(FieldInfo f, bool upper, float? value)
        {
            record?.Invoke();
            settings.autoBounds.RemoveAll(x => x.field == f.Name && x.upper == upper);
            if (value.HasValue)
            {
                var other = settings.autoBounds.FirstOrDefault(x => x.field == f.Name && x.upper != upper);
                if (other != null && (upper ? other.value > value.Value : other.value < value.Value)) other.value = value.Value;
                settings.autoBounds.Add(new SVCAutoBound { field = f.Name, upper = upper, value = value.Value });
                settings.autoBounds.Sort((x, y) => x.field != y.field ? string.CompareOrdinal(x.field, y.field) : x.upper.CompareTo(y.upper)); // git の差分が並び順で変わらないように
            }

            GUI.FocusControl(null);
            Repaint();
        }

        void SetLock(IEnumerable<Param> items, bool on)
        {
            record?.Invoke();
            foreach (var f in items.SelectMany(p => p.fields).Select(f => f.Name))
            {
                settings.lockedFields.Remove(f);
                if (on) settings.lockedFields.Add(f);
            }

            settings.lockedFields.Sort(StringComparer.Ordinal); // git の差分が並び順で変わらないように
            GUI.FocusControl(null);
            Repaint();
        }

        void LockMenu()
        {
            var m = new GenericMenu();
            var all = _groups.SelectMany(g => g.items).ToList();
            m.AddItem(new GUIContent(SVCLoc.T("固定した項目だけを表示", "Show locked settings only")), _onlyLocked, () =>
            {
                _onlyLocked = !_onlyLocked;
                Repaint();
            });
            m.AddSeparator("");
            m.AddItem(new GUIContent(SVCLoc.T("すべての項目を固定する", "Lock every setting")), false, () => SetLock(all, true));
            m.AddItem(new GUIContent(SVCLoc.T("すべての固定を外す", "Unlock every setting")), false, () => SetLock(all, false));
            m.ShowAsContext();
        }

        /// <summary>検索と「変えた項目だけ」・固定。</summary>
        void DrawFinder()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var r = GUILayoutUtility.GetRect(60, 10000, 20, 20);
                _query = _search.OnGUI(r, _query);
                if (string.IsNullOrEmpty(_query) && !_search.HasFocus() && Event.current.type == EventType.Repaint)
                    GUI.Label(new Rect(r.x + 16, r.y, r.width - 16, r.height), SVCLoc.T("設定を検索 (例: 共有、線、ノイズ)", "Search settings"), EditorStyles.centeredGreyMiniLabel);
                _onlyChanged = GUILayout.Toggle(_onlyChanged, new GUIContent(SVCLoc.T($"変えた項目 ({_changedCount})", $"Changed ({_changedCount})"),
                    SVCLoc.T("プリセット (無ければ既定値) から変えた項目だけを、タブをまたいで出します。変えた項目は、左に青い線が付き、名前が太字になります。項目名を右クリックすると 1 つずつ既定値に戻せます。",
                        "Shows only settings that differ from the preset (or the defaults), across tabs. Changed settings have a blue bar and a bold name. Right-click a name to reset it.")),
                    EditorStyles.miniButton, GUILayout.Width(98), GUILayout.Height(18));
                if (GUILayout.Button(new GUIContent(SVCLoc.T($"固定 ({_lockedCount}) ▾", $"Locked ({_lockedCount}) ▾"),
                        SVCLoc.T("固定した項目は、自動調整・「画像の特徴から値を設定」・「既定値に戻す」で変わりません。項目名や見出しを右クリックして切り替えます。",
                            "Locked settings aren't changed by auto-tune, \"Set values from the image\" or resetting. Right-click a setting or a heading to toggle.")),
                        EditorStyles.miniButton, GUILayout.Width(78), GUILayout.Height(18))) LockMenu();
            }
        }

        void DrawTabs()
        {
            int sel = SVCTabs.Draw(ActiveTab, 44,
                new SVCTabs.Item(SVCLoc.T("画像ごとの設定", "Per image"), SVCLoc.T("絵に合わせて変える", "Change for each picture"), SVCLoc.T("画像によって合う値が違う設定。まとまりの中は、影響の大きい順に並んでいます。", "Settings whose best values depend on the image. Each group is ordered by impact."), SVCTabs.PerImage),
                new SVCTabs.Item(SVCLoc.T("プロジェクト共通の設定", "Project-wide"), SVCLoc.T("最初に決めて、そろえておく", "Decide once, keep the same"), SVCLoc.T("描き方・Sprite・画質の測り方など、一度決めたらプロジェクトで変えないことが多い設定。", "Settings usually decided once per project: drawing, Sprite, quality metric and so on."), SVCTabs.Project));
            if (sel != ActiveTab)
            {
                ActiveTab = sel;
                GUI.FocusControl(null);
                GUIUtility.ExitGUI();
            }

            GUILayout.Space(2);
        }

        /// <summary>まとまり 1 つを描く。出した項目の数を返す。</summary>
        int DrawGroup(Group g, bool finding)
        {
            if (SharedActive && (g.key == "difference" || g.key == "train")) return 0; // カラーシフトでは使わない組
            int shown = g.items.Count(p => p.shown);
            if (finding && shown == 0) return 0;
            GUILayout.Space(3);
            bool open = finding || IsOpen(g.key, !g.closed);
            bool now = DrawHeader(g, open, finding);
            if (!finding && now != open) SetOpen(g.key, now);
            if (!open) return shown;
            if (finding)
            {
                foreach (var p in g.items) if (p.shown) DrawParam(p);
                return shown;
            }

            foreach (var p in g.items) if (p.shown && !p.detail) DrawParam(p);
            var detail = g.items.Where(p => p.shown && p.detail).ToList();
            if (detail.Count > 0)
            {
                int ch = detail.Count(p => p.changed);
                bool dOpen = IsOpen(g.key + ".detail", false);
                bool dNow = EditorGUILayout.Foldout(dOpen, SVCLoc.T($"詳しい設定 ({detail.Count}{(ch > 0 ? $"・変更 {ch}" : "")})", $"More ({detail.Count}{(ch > 0 ? $", {ch} changed" : "")})"), true);
                if (dNow != dOpen) SetOpen(g.key + ".detail", dNow);
                if (dOpen)
                    using (new EditorGUI.IndentLevelScope())
                    {
                        g.detailHead?.Invoke();
                        foreach (var p in detail) DrawParam(p);
                    }
            }

            // 自動調整が決める項目は、ふだんは隠す
            int auto = settings.autoTune ? g.items.Count(p => p.auto && !p.own && !p.preset && (p.visible == null || p.visible())) : 0;
            if (auto > 0)
            {
                var r = EditorGUILayout.GetControlRect(false, 16);
                if (GUI.Button(r, new GUIContent(_activeShowAuto ? SVCLoc.T($"− 自動調整が決める {auto} 項目 (灰色) を隠す", $"− Hide the {auto} auto-tuned settings (gray)")
                        : SVCLoc.T($"＋ 自動調整が決める {auto} 項目を見る", $"+ Show the {auto} auto-tuned settings")), EditorStyles.centeredGreyMiniLabel)) ShowAuto = !_activeShowAuto;
                EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
            }

            g.foot?.Invoke();
            return shown;
        }

        static GUIStyle s_headStyle, s_summaryStyle;

        bool DrawHeader(Group g, bool open, bool finding)
        {
            s_headStyle ??= new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold };
            s_summaryStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip };
            var r = EditorGUILayout.GetControlRect(false, 20);
            EditorGUI.DrawRect(new Rect(r.x - 3, r.y, r.width + 6, r.height), EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.07f) : new Color(0, 0, 0, 0.08f));
            // どちらのタブの項目かが、スクロールしても分かるように、見出しの左にタブと同じ色を付ける
            EditorGUI.DrawRect(new Rect(r.x - 3, r.y, 3, r.height), g.tab == ProjectTab ? SVCTabs.Project : SVCTabs.PerImage);
            int ch = g.items.Count(p => p.changed);
            var title = new GUIContent(g.Title + (finding ? SVCLoc.T(g.tab == ProjectTab ? " — プロジェクト共通" : " — 画像ごと", g.tab == ProjectTab ? " — project-wide" : " — per image") : ""));
            float w = Mathf.Min(r.width, s_headStyle.CalcSize(title).x + 8);
            string sum = (g.summary?.Invoke() ?? "") + (ch > 0 ? SVCLoc.T($"  変更 {ch}", $"  {ch} changed") : "");
            if (!finding)
                using (new EditorGUI.DisabledScope(true))
                    GUI.Label(new Rect(r.x + w, r.y, Mathf.Max(0, r.width - w - 2), r.height), sum, s_summaryStyle);
            var e = Event.current;
            if (e.type == EventType.ContextClick && r.Contains(e.mousePosition))
            {
                var m = new GenericMenu();
                string t = SVCLoc.T("このまとまりを既定値に戻す", "Reset this group");
                if (ch > 0) m.AddItem(new GUIContent(t), false, () => { foreach (var p in g.items.Where(p => p.changed)) ResetParam(p); });
                else m.AddDisabledItem(new GUIContent(t));
                m.AddSeparator("");
                var free = g.items.Where(p => !p.preset).ToList();
                void Lock(string text, bool on)
                {
                    if (free.Any(p => p.own != on)) m.AddItem(new GUIContent(text), false, () => SetLock(free, on));
                    else m.AddDisabledItem(new GUIContent(text));
                }

                Lock(SVCLoc.T("このまとまりをすべて固定する", "Lock this group"), true);
                Lock(SVCLoc.T("このまとまりの固定をすべて外す", "Unlock this group"), false);
                m.ShowAsContext();
                e.Use();
            }

            if (finding)
            {
                GUI.Label(new Rect(r.x + 4, r.y + 1, r.width, r.height), title, EditorStyles.boldLabel);
                return true;
            }

            return EditorGUI.Foldout(r, open, title, true, s_headStyle);
        }

        void DrawParam(Param p)
        {
            var e = Event.current;
            if (e.type == EventType.ContextClick && p.rect.Contains(e.mousePosition))
            {
                ParamMenu(p);
                e.Use();
            }

            var r = EditorGUILayout.BeginVertical();
            if (e.type == EventType.Repaint)
            {
                p.rect = r;
                if (p.changed) EditorGUI.DrawRect(new Rect(0, r.y, 2, r.height), new Color(0.2f, 0.55f, 0.95f));
                // 固定した項目は、項目名の右端に錠 (プリセットで固定したものは薄く)
                if (p.own || p.preset)
                {
                    var old = GUI.color;
                    GUI.color = new Color(1, 1, 1, p.preset ? 0.55f : 1f);
                    GUI.Label(new Rect(r.x + EditorGUIUtility.labelWidth - 15, r.y + 1, 16, 16), LockIcon, GUIStyle.none);
                    GUI.color = old;
                }

                // 自動調整の下限・上限は、項目名の右寄りに小さく (例: 32〜64、≥ 6x6)
                if (p.auto && p.fields.Length == 1 && !p.own && !p.preset)
                {
                    var f = p.fields[0];
                    var lo = settings.autoBounds.FirstOrDefault(x => x.field == f.Name && !x.upper);
                    var hi = settings.autoBounds.FirstOrDefault(x => x.field == f.Name && x.upper);
                    if (lo != null || hi != null)
                    {
                        string t = lo != null && hi != null ? $"{SVCPresets.BoundLabel(f, lo.value)}〜{SVCPresets.BoundLabel(f, hi.value)}"
                            : lo != null ? $"≥ {SVCPresets.BoundLabel(f, lo.value)}" : $"≤ {SVCPresets.BoundLabel(f, hi.value)}";
                        var style = s_boundStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
                        GUI.Label(new Rect(r.x, r.y, EditorGUIUtility.labelWidth - 2, EditorGUIUtility.singleLineHeight),
                            new GUIContent(t, SVCLoc.T("自動調整の下限・上限 (項目名を右クリックで変える)", "Auto-tune range (right-click the name to change)")), style);
                    }
                }
            }

            using (new EditorGUI.DisabledScope(!p.usable))
            {
                var old = EditorStyles.label.fontStyle;
                if (p.changed) EditorStyles.label.fontStyle = FontStyle.Bold;
                try
                {
                    if (p.kind.HasValue)
                        using (Tint(p.kind.Value)) p.draw(p.label);
                    else p.draw(p.label);
                }
                finally
                {
                    EditorStyles.label.fontStyle = old;
                }

                p.after?.Invoke();
            }

            EditorGUILayout.EndVertical();
        }

        static GUIContent s_lockIcon;
        static GUIStyle s_boundStyle;
        static GUIContent LockIcon => s_lockIcon ??= new GUIContent(EditorGUIUtility.IconContent("AssemblyLock").image);

        void ParamMenu(Param p)
        {
            var m = new GenericMenu();
            m.AddItem(new GUIContent(SVCLoc.T("詳しく (図解のページを開く)", "Details (illustrated page, Japanese)")), false, () => Application.OpenURL(DocUrl(p)));
            m.AddSeparator("");
            string t = SVCLoc.T("既定値に戻す", "Reset to default");
            string def = string.Join(", ", p.fields.Select(f => Show(Value(f, Reference(f)))));
            if (p.changed) m.AddItem(new GUIContent($"{t} ({def})"), false, () => ResetParam(p));
            else m.AddDisabledItem(new GUIContent($"{t} ({def})"));
            m.AddSeparator("");
            if (p.preset) m.AddDisabledItem(new GUIContent(SVCLoc.T("プリセットで固定されています", "Locked by the preset")), true);
            else m.AddItem(new GUIContent(SVCLoc.T("固定する (自動調整などで変えない)", "Lock (auto-tune etc. won't change it)")), p.own, () => SetLock(new[] { p }, !p.own));
            if (p.auto && p.fields.Length == 1 && SVCPresets.Boundable(p.fields[0]))
            {
                var f = p.fields[0];
                float now = SVCPresets.BoundNumber(f.GetValue(settings));
                string nowText = SVCPresets.BoundLabel(f, now);
                foreach (bool upper in new[] { false, true })
                {
                    var own = settings.autoBounds.FirstOrDefault(x => x.field == f.Name && x.upper == upper);
                    string what = upper ? SVCLoc.T("上限", "maximum") : SVCLoc.T("下限", "minimum");
                    if (own != null)
                        m.AddItem(new GUIContent(SVCLoc.T($"自動調整の{what}を外す (今は {SVCPresets.BoundLabel(f, own.value)})", $"Clear the auto-tune {what} (now {SVCPresets.BoundLabel(f, own.value)})")), true, () => SetBound(f, upper, null));
                    else
                        m.AddItem(new GUIContent(SVCLoc.T($"自動調整の{what}に設定 ({nowText})", $"Set as the auto-tune {what} ({nowText})")), false, () => SetBound(f, upper, now));
                }
            }
            p.menu?.Invoke(m);
            if (Finding)
                m.AddItem(new GUIContent(SVCLoc.T("この項目のあるまとまりを開く", "Show in its group")), false, () =>
                {
                    var g = _groups.First(x => x.items.Contains(p));
                    _query = "";
                    _onlyChanged = _onlyLocked = false;
                    ActiveTab = g.tab;
                    SetOpen(g.key, true);
                    if (p.detail) SetOpen(g.key + ".detail", true);
                    GUI.FocusControl(null);
                    Repaint();
                });
            m.ShowAsContext();
        }

        const string DocRoot = "https://github.com/yamara-mh/SpriteVariantCompressor/blob/main/Docs/";

        /// <summary>GitHub にある図解つきの説明の、この項目の見出し。資料の分け方は Tools/docimages/settings_md.py の FILES と同じ。</summary>
        string DocUrl(Param p)
        {
            var g = _groups.First(x => x.items.Contains(p));
            string file = g.tab == ProjectTab ? "settings-project.md"
                : g.key == "share" ? "settings-sharing.md"
                : g.key == "detailLevel" || g.key == "difference" || g.key == "train" ? "settings-detail.md"
                : "settings-basic.md";
            // GitHub の見出しの ID: 小文字にして、文字・数字・_・-・空白のほかを除き、空白を - にする
            string id = System.Text.RegularExpressions.Regex.Replace(p.label.Ja.ToLowerInvariant(), @"[^\w\- ]", "").Replace(' ', '-');
            return DocRoot + file + "#" + Uri.EscapeDataString(id);
        }

        /// <summary>「waifu2x の参考度合い」の右クリック: 画質を比べるときに正しいものとして扱う絵を、その場で作って見せる。</summary>
        void ReferenceMenu(GenericMenu m)
        {
            m.AddSeparator("");
            var t = new GUIContent(SVCLoc.T("比較用の正しい画像を保存して開く (元画像と waifu2x の 2 倍)", "Save and show the ground-truth images (original and waifu2x 2x)"));
            var src = sources?.Where(x => x != null).ToList();
            if (src == null || src.Count == 0)
            {
                m.AddDisabledItem(t);
                return;
            }

            m.AddItem(t, false, () =>
            {
                try
                {
                    EditorUtility.DisplayProgressBar("Sprite Variant Compressor", SVCLoc.T("比較用の画像を作っています", "Making the reference images"), 0.5f);
                    EditorUtility.RevealInFinder(System.IO.Directory.GetFiles(SpriteVariantBuilder.SaveReferences(src, settings))[0]);
                }
                catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[SpriteVariantCompressor] {SVCLoc.T("比較用の画像を保存できませんでした", "Could not save the reference images")}: {e.Message}");
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
            });
        }

        static string Show(object v) => v is bool b ? (b ? SVCLoc.T("オン", "on") : SVCLoc.T("オフ", "off")) : v is float f ? f.ToString("0.#####") : v?.ToString().Replace('/', '∕');

        void ResetParam(Param p)
        {
            record?.Invoke();
            foreach (var f in p.fields) f.SetValue(settings, f.GetValue(Reference(f)));
            p.onReset?.Invoke();
            GUI.FocusControl(null);
            Repaint();
        }

        // ------------------------------------------------------------------ 項目ごとの描き方 (長いもの)
        static void Ends(string left, string right)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                GUILayout.Label(left, EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label(right, EditorStyles.miniLabel);
                GUILayout.Space(56);
            }
        }

        /// <summary>右端が「しない」のスライダーの両端の説明。</summary>
        static void OffAtRight(string left) => Ends(left, SVCLoc.T("しない →", "Off →"));

        /// <summary>この設定かプリセットで固定した項目か。</summary>
        bool Locked(string field) => settings.lockedFields.Contains(field) || _preset != null && _preset.settings.lockedFields.Contains(field);

        /// <summary>色違いの持ち方を変える。</summary>
        void SetColorMethod(SVCColorMethod method)
        {
            if (method == SVCColorMethod.Shift)
            {
                // カラーシフトでは、拡大記録・最適加工は容量や時間のわりに画質が上がらないので、選んだときに外す (あとから使ってもよい)
                if (!Locked("magnifyComplexAreas")) settings.magnifyComplexAreas = false;
                if (Locked("optimizeEnabled") || SpriteVariantBuildSettings.OptimizeFields.Any(Locked)) settings.TurnOffOptimize(Locked);
                else settings.optimizeEnabled = false;
            }

            settings.colorMethod = method;
            settings.sharedBackground = false;
        }

        /// <summary>最適加工の有効・無効。オンにしたとき 7 項目がどれも「しない」なら、既定の強さを入れる (オンにしても何も起きないことがないように)。</summary>
        void SetOptimizeEnabled(bool on)
        {
            settings.optimizeEnabled = on;
            if (!on || settings.Optimizes) return;
            var fresh = new SpriteVariantBuildSettings();
            SVCPresets.CopyFields(fresh, settings, SpriteVariantBuildSettings.OptimizeFields.Where(f => !Locked(f)));
        }

        /// <summary>数を一覧から選ぶ。一覧に無い値 (古い設定・自動調整・外部ツール) は、そのまま一覧に足して見せる。</summary>
        static float SizePopup(GUIContent label, float value, IEnumerable<float> choices, Func<float, string> text)
        {
            var list = choices.ToList();
            if (!list.Any(c => Mathf.Approximately(c, value))) list.Add(value);
            list.Sort();
            int i = EditorGUILayout.Popup(label, list.FindIndex(c => Mathf.Approximately(c, value)), list.Select(c => new GUIContent(text(c))).ToArray());
            return i >= 0 ? list[i] : value;
        }

        /// <summary>パレットの大きさの候補: 下の大きさを、圧縮のブロックで無駄が出ない (倍数の) 大きさへ切り上げたもの (もとの大きさより小さくはならない)。</summary>
        internal static IEnumerable<int> GridSizeChoices(SVCPaletteFormat format) =>
            new[] { 8, 12, 16, 20, 24, 28, 32, 36, 40, 48, 56, 64 }.Select(g => SVCFormats.FitPalette(g, format)).Distinct();

        /// <summary>パレットの圧縮を変えたときに切り上げた大きさ (size) と、もともと選んでいた大きさ (wish)。圧縮を何度変えても、切り上げが積み重ならないように覚えておく。</summary>
        [NonSerialized] (int wish, int size) _paletteWish;

        /// <summary>パレットの圧縮を変える。大きさも、選んでいた大きさ以上で、新しい圧縮のブロックに合う一番小さいものにする。</summary>
        internal void SetPaletteFormat(SVCPaletteFormat format)
        {
            settings.paletteFormat = format;
            if (settings.HasBase || Locked(nameof(settings.gridSize))) return;
            int wish = _paletteWish.size == settings.gridSize ? _paletteWish.wish : settings.gridSize;
            settings.gridSize = SVCFormats.FitPalette(wish, format);
            _paletteWish = (wish, settings.gridSize);
        }

        int GridSizePopup(GUIContent label)
        {
            var good = GridSizeChoices(settings.paletteFormat).ToList();
            int std = SVCFormats.FitPalette(32, settings.paletteFormat), b = Math.Max(1, (int)settings.paletteFormat);
            int size = Mathf.RoundToInt(SizePopup(label, settings.gridSize, good.Select(g => (float)g), v =>
            {
                int g = Mathf.RoundToInt(v);
                string note = g % b != 0 ? SVCLoc.T(" (圧縮のブロックに合わない)", " (doesn't fit the block)")
                    : g == good[0] ? SVCLoc.T(" (ごく少ない色)", " (very few colors)")
                    : g == std ? SVCLoc.T(" (標準)", " (standard)")
                    : g == good[good.Count - 1] ? SVCLoc.T(" (色がとても多い)", " (a great many colors)") : "";
                return $"{g} x {g}{note}".Replace("x", "×");
            }));
            if (size != settings.gridSize) _paletteWish = default;
            return size;
        }

        static readonly int[] MapFormatValues = new[] { (int)SVCMapFormat.Auto }.Concat(SVCFormats.PaletteFormats.Select(f => (int)f)).ToArray();
        static GUIContent[] MapFormatLabels => MapFormatValues.Select(v => new GUIContent(MapFormatLabel((SVCMapFormat)v))).ToArray();
        internal static string MapFormatLabel(SVCMapFormat f) => f == SVCMapFormat.Auto ? SVCLoc.T("自動 (画質があまり下がらない範囲で小さく)", "Auto (smaller while quality drops only a little)") : SVCFormats.Label((SVCPaletteFormat)(int)f);

        void DrawMapCell(GUIContent label) => settings.sharedMapCell = SizePopup(label, settings.sharedMapCell, new[] { 0f, 4f, 5f, 6f, 7f, 8f, 9f, 10f, 12f, 14f, 16f, 18f, 20f, 24f, 28f, 32f, 40f, 48f, 64f },
            v => v <= 0 ? SVCLoc.T("自動 (全体が一番小さくなる間隔)", "Auto (smallest result)")
                : $"{v:0.##} px" + (Mathf.Approximately(v, 4f) ? SVCLoc.T(" (とても細かい)", " (very fine)") : Mathf.Approximately(v, SpriteVariantBuildSettings.DefaultMapCell) ? SVCLoc.T(" (標準)", " (standard)")
                    : Mathf.Approximately(v, 64f) ? SVCLoc.T(" (とても粗い)", " (very coarse)") : ""));

        /// <summary>パレットの大きさがパレットの圧縮のブロックの倍数でなければ、知らせと、一番近い倍数にするボタン。</summary>
        void DrawGridSizeNote()
        {
            if (settings.autoTune || settings.HasBase || settings.paletteFormat == SVCPaletteFormat.Uncompressed) return;
            int b = (int)settings.paletteFormat, g = settings.gridSize;
            if (b <= 1 || g % b == 0) return;
            int stride = SVCFormats.PaletteStride(g, settings.paletteFormat);
            int near = SVCFormats.FitPalette(g, settings.paletteFormat);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(SVCLoc.T($"パレットの大きさ {g} は、パレットの圧縮 (ASTC {b}x{b}) のブロックの倍数ではありません。{stride} x {stride} 分の容量を使い、余った箇所は使われません。",
                    $"Palette size {g} is not a multiple of the palette compression block (ASTC {b}x{b}). It costs {stride} x {stride} and the extra cells are unused."), MessageType.Info);
                if (GUILayout.Button(SVCLoc.T($"{near} にする", $"Use {near}"), GUILayout.Width(80), GUILayout.Height(38)))
                {
                    record?.Invoke();
                    settings.gridSize = near;
                    GUI.FocusControl(null);
                    GUI.changed = true;
                }
            }
        }

        /// <summary>圧縮したパレットより、小さい無圧縮のパレットのほうがよい設定なら、知らせと、それにするボタン。</summary>
        void DrawSmallPaletteNote()
        {
            if (settings.autoTune || settings.HasBase || settings.paletteFormat == SVCPaletteFormat.Uncompressed || settings.filterMode == SVCFilter.Point) return;
            if (settings.gridSize < 24 || settings.gridSize > 36 || Locked(nameof(settings.gridSize)) || Locked(nameof(settings.paletteFormat)) || Locked(nameof(settings.snapPaletteCoords))) return;
            const int To = SpriteVariantAutoTuner.SmallGrid;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(SVCLoc.T(
                    $"パレットを小さくして無圧縮にすると、ほぼ同じ容量で、色のずれやグラデーションの段が減ることが多いです。大きさ {To}・無圧縮・「パレットの位置を丸める」オフがおすすめです。",
                    $"A smaller uncompressed palette usually costs about the same and gives fewer color shifts and steps in gradients. Size {To}, Uncompressed, with \"Snap palette lookups\" off is recommended."), MessageType.Info);
                if (GUILayout.Button(SVCLoc.T("変える", "Apply"), GUILayout.Width(80), GUILayout.Height(38)))
                {
                    record?.Invoke();
                    settings.paletteFormat = SVCPaletteFormat.Uncompressed;
                    settings.gridSize = To;
                    settings.snapPaletteCoords = false;
                    _paletteWish = default;
                    GUI.FocusControl(null);
                    GUI.changed = true;
                }
            }
        }

        /// <summary>パレットが大きいのにインデックスの圧縮が粗ければ、おすすめの圧縮の知らせと、それにするボタン。</summary>
        void DrawIndexForPaletteNote()
        {
            if (settings.autoTune || settings.HasBase) return;
            int g = settings.gridSize, now = SVCFormats.Block(settings.indexBlock), to = SVCFormats.IndexBlockForPalette(g);
            if (to == 0 || now <= to) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(SVCLoc.T(
                    $"パレットの大きさ {g} に対して、インデックスの圧縮 (ASTC {now}x{now}) が粗めです。圧縮の誤差でとなりのマスの色にずれるため、一部の色や境目が崩れやすく、パレットを大きくした効果もほとんど出ません。" +
                    $"インデックスの圧縮は ASTC {to}x{to}{(to > 4 ? " 以下" : "")}がおすすめです (インデックスは約 {now * now / (float)(to * to):0.#} 倍になります)。容量を増やしたくなければ、パレットを 32 以下にしても画質はあまり下がりません。",
                    $"The index compression (ASTC {now}x{now}) is coarse for palette size {g}. Compression errors shift pixels to neighboring cells, so some colors and edges may break and the larger palette brings little. " +
                    $"ASTC {to}x{to}{(to > 4 ? " or finer" : "")} is recommended for the index (about {now * now / (float)(to * to):0.#}x the index size). To keep the size down, a palette of 32 or less costs little quality."), MessageType.Info);
                if (GUILayout.Button(SVCLoc.T($"{to}x{to} にする", $"Use {to}x{to}"), GUILayout.Width(80), GUILayout.Height(38)))
                {
                    record?.Invoke();
                    settings.indexBlock = SVCFormats.With(to, (int)settings.indexBlock >= 100);
                    GUI.FocusControl(null);
                    GUI.changed = true;
                }
            }
        }

        /// <summary>画像の特徴・最低限と目標の画質・維持度から値を決める (ビルドしない) と、画質・容量を 1 項目ずつ尋ねて変えるボタン。</summary>
        void DrawSuggestButtons()
        {
            if (settings.autoTune)
            {
                string fmt = SVCFormats.Label(settings.baselineBlock);
                EditorGUILayout.LabelField(SVCLoc.T(
                    $"目標: すべての色違いが {fmt} {settings.autoTuneMinDb:+0.0;-0.0} dB 以上、1 つ以上の色違いが {fmt} {settings.autoTuneGoalDb:+0.0;-0.0} dB 以上。" + (settings.autoTuneTradeoff > 0
                        ? $"最低限を満たした中から、画質 1 % あたり容量 {settings.autoTuneTradeoff:0.##} % まで増えてよいとして選びます。"
                        : "満たす中で一番小さい設定を選びます。"),
                    $"Target: every variant at {fmt} {settings.autoTuneMinDb:+0.0;-0.0} dB or better, at least one at {fmt} {settings.autoTuneGoalDb:+0.0;-0.0} dB or better. " + (settings.autoTuneTradeoff > 0
                        ? $"Among trials meeting the minimum, up to {settings.autoTuneTradeoff:0.##} % more size per 1 % of quality is accepted."
                        : "The smallest settings that meet it are chosen.")), EditorStyles.wordWrappedMiniLabel);
            }

            if (isPreset || sources.Count == 0) return;
            using (new EditorGUI.DisabledScope(sources.Any(x => x == null)))
            {
                GUILayout.Space(4);
                if (SVCTabs.MainButton(SVCTexts.SuggestSettings, SVCLoc.T("まずはこれ。画像を調べて、合う設定を入れます", "Start here: checks the images and fills in fitting settings"), 46)) SuggestSettings();
                GUILayout.Space(4);
                int pick = SVCTabs.Buttons(38,
                    new SVCTabs.Item(SVCLoc.T("▲ 画質を上げる", "▲ Raise quality"), SVCTexts.RecommendQuality.Text, SVCTexts.RecommendQuality.Tooltip, SVCTabs.Quality),
                    new SVCTabs.Item(SVCLoc.T("▼ 容量を減らす", "▼ Cut size"), SVCTexts.RecommendSize.Text, SVCTexts.RecommendSize.Tooltip, SVCTabs.Size),
                    new SVCTabs.Item(SVCLoc.T("？ ヘルプ ▾", "? Help ▾"), SVCLoc.T("困りごとから選ぶ", "Pick a problem"), SVCTexts.Help.Tooltip, SVCTabs.Help));
                if (pick == 2)
                {
                    var r = GUILayoutUtility.GetLastRect();
                    r.xMin = r.xMax - r.width / 3; // 一覧はボタンの下に出す
                    HelpMenu(r);
                }
                else if (pick >= 0) Guide(pick == 0);
            }

            if (_recommend == null) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(_recommend, MessageType.Info);
                if (GUILayout.Button("×", GUILayout.Width(22))) _recommend = null;
            }
        }

        void DownscaleInfo()
        {
            var s = Effective;
            if (s.downscale >= 1f) return;
            EditorGUILayout.HelpBox(SVCLoc.T(
                $"{s.downscale:0.##} 倍に縮小して作り、表示の大きさが変わらないよう Pixels Per Unit も {s.downscale:0.##} 倍にします。拡大記録のブロックは元の解像度の画像から作るので、細かい箇所は拡大記録で取り戻せます (今の倍率 {s.MagnifyFactorFor(BlockSide(s)):0.##}。元の解像度は {1f / s.downscale:0.##} 倍)。画質は元画像の大きさで描いて元画像と比べるので、縮小しすぎると画質の判定が下がります。",
                $"Built at {s.downscale:0.##}x, with Pixels Per Unit scaled by {s.downscale:0.##} so the display size stays the same. Magnified blocks are made from the original-resolution image, so magnify recording restores fine detail (factor now {s.MagnifyFactorFor(BlockSide(s)):0.##}; the original resolution is {1f / s.downscale:0.##}x). Quality is measured by drawing at the original size against the original, so downscaling too far lowers it."), MessageType.None);
        }

        void DrawDiceBlockSize(GUIContent label)
        {
            var s = settings;
            const int Custom = -2; // 一覧にない大きさ
            bool custom = s.diceBlockSize > 0 && Array.IndexOf(SpriteVariantBuildSettings.DiceBlockChoices, s.diceBlockSize) < 0;
            var choices = new[] { 0, -1 }.Concat(SpriteVariantBuildSettings.DiceBlockChoices).Concat(new[] { Custom }).ToArray();
            var labels = choices.Select(c => new GUIContent(c == 0 ? SVCLoc.T("自動 (一番小さくなるもの)", "Auto (smallest)") : c == Custom ? SVCLoc.T("自由に指定", "Custom") : c < 0 ? SVCLoc.T("詰めない", "Don't pack") : $"{c} px")).ToArray();
            int sel = EditorGUILayout.IntPopup(label, custom ? Custom : s.diceBlockSize, labels, choices);
            if (sel != Custom)
            {
                s.diceBlockSize = sel;
                return;
            }

            if (!custom) s.diceBlockSize = 40;
            using (new EditorGUI.IndentLevelScope())
            {
                s.diceBlockSize = Mathf.Clamp(EditorGUILayout.DelayedIntField(SVCTexts.DiceBlockCustom, s.diceBlockSize), 8, 256);
                int fbk = SVCFormats.Block(s.indexBlock);
                int actual = SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize, fbk, Effective.Padding);
                EditorGUILayout.LabelField(" ", s.noPadding
                    ? SVCLoc.T($"実際は {actual} px (圧縮のブロック {fbk} px の倍数)", $"actually {actual} px (multiple of the {fbk} px compression block)")
                    : SVCLoc.T($"実際は {actual} px (圧縮のブロック {fbk} px の倍数 − のりしろ {Effective.Padding})", $"actually {actual} px (multiple of the {fbk} px compression block − {Effective.Padding} px margin)"), EditorStyles.miniLabel);
            }
        }

        void DrawPivot(GUIContent label)
        {
            var names = SVCLoc.IsJapanese
                ? new[] { "元画像と同じ", "中央", "左上", "上", "右上", "左", "右", "左下", "下", "右下", "指定" }
                : new[] { "Same as source", "Center", "Top Left", "Top", "Top Right", "Left", "Right", "Bottom Left", "Bottom", "Bottom Right", "Custom" };
            settings.pivot = (SVCPivot)EditorGUILayout.Popup(label, (int)settings.pivot, names.Select(n => new GUIContent(n)).ToArray());
            if (settings.pivot != SVCPivot.Custom) return;
            using (new EditorGUI.IndentLevelScope())
                settings.customPivot = EditorGUILayout.Vector2Field(GUIContent.none, settings.customPivot);
        }

        /// <summary>今の設定と画像で、カラーシフトで作るか (自動判定がまだなら、いいえ)。</summary>
        bool SharedActive => isPreset ? settings.AsksShift && !settings.HasBase : ShiftActive(settings, sources);
        bool ShiftPossible => SharedActive || isPreset && settings.EffectiveMethod == SVCColorMethod.Auto;

        internal bool ShiftActive(SpriteVariantBuildSettings s, IList<Texture2D> images)
        {
            if (s.HasBase) return ColorMethod.BaseIsShift(s.baseSetGuid); // 追加の色違いはベースと同じ持ち方
            if (images == null || images.Count < 2 || VariantCount(s, images) < 2 || s.EffectiveMethod == SVCColorMethod.Palette) return false;
            return s.AsksShift || Verdict(s, images)?.shift == true;
        }

        // 判定の結果は、1 回の描画の途中で変わらないように、Layout のときに覚える
        [NonSerialized] ColorMethod.Verdict _verdict;
        [NonSerialized] bool _verdictRead;
        ColorMethod.Verdict Verdict(SpriteVariantBuildSettings s, IList<Texture2D> images)
        {
            if (_verdictRead && Event.current != null && Event.current.type != EventType.Layout) return _verdict;
            _verdictRead = true;
            return _verdict = images.Any(t => t == null) ? null : ColorMethod.Peek(images.Select(AssetDatabase.GetAssetPath).ToArray(), s);
        }

        void DrawMethodNote()
        {
            if (settings.HasBase) return;
            string why = SVCLoc.T("拡大記録と最適加工は、この持ち方では容量や時間のわりに画質が上がりにくいので、固定しない限り無効になります。小さな文字や細い線がつぶれるときは、「複雑な箇所を拡大記録」をオンにして固定してください",
                "Magnify and image optimization gain little here for the size or time they add, so they are off unless locked. If small text or thin lines get lost, turn on and lock \"Magnify complex areas\"");
            if (settings.EffectiveMethod == SVCColorMethod.Shift)
            {
                // 自分で選んだときは、選んだときに外している (あとからオンにした分は使う)
                if (!settings.magnifyComplexAreas && !settings.Optimizes)
                    EditorGUILayout.LabelField(" ", SVCLoc.T("拡大記録と最適加工は、この持ち方では容量や時間のわりに画質が上がりにくいので、オフにしてあります。小さな文字や細い線がつぶれるときは、「複雑な箇所を拡大記録」をオンにしてください。",
                        "Magnify and image optimization are turned off: they gain little here for the size or time they add. If small text or thin lines get lost, turn on \"Magnify complex areas\"."), EditorStyles.wordWrappedMiniLabel);
                return;
            }

            if (settings.EffectiveMethod != SVCColorMethod.Auto) return;
            if (isPreset || sources.Count < 2) return;
            var v = Verdict(settings, sources);
            string text = v == null ? SVCLoc.T("判定しています…", "Checking the images…")
                : v.shift ? SVCLoc.T($"→ カラーシフトで作ります: {v.ja}。{why}。",
                    $"→ Color Shift: {v.en}. {why}.")
                : SVCLoc.T($"→ カラーパレットで作ります: {v.ja}。", $"→ Color Palette: {v.en}.");
            EditorGUILayout.LabelField(" ", text, EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>色違いの数 (画像の数。サブアセットの正規表現があれば、組の数。分けられなければ 0)。</summary>
        int Variants => VariantCount(settings, sources);
        int VariantCount(SpriteVariantBuildSettings s, IList<Texture2D> images) =>
            images.Any(t => t == null) ? images.Count : PlainDrawing.VariantCount(images.Select(t => t.name).ToList(), groupPattern ?? s.subAssetPattern);

        /// <summary>単純描画がオンで、実際に使えるか (プリセットでは、使えるものとして見せる)。</summary>
        bool PlainActive => settings.noVariants && (isPreset ? !settings.HasBase : PlainDrawing.Possible(settings, Variants));
        /// <summary>この画像で実際に使う設定 (単純描画が使えないなら、オフにしたもの)。</summary>
        SpriteVariantBuildSettings Effective => isPreset || sources.Count == 0 ? settings : PlainDrawing.Resolve(settings, Variants);

        void DrawPlainNote()
        {
            if (isPreset || sources.Count == 0) return;
            string problem = PlainDrawing.Problem(settings, Variants);
            if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Warning);
        }

        /// <summary>「画像の特徴から値を設定」の結果の知らせ (× で閉じる)。</summary>
        [NonSerialized] string _recommend;

        internal enum Answer { Yes = 0, Stop = 1, Skip = 2 } // EditorUtility.DisplayDialogComplex の戻り値と同じ
        /// <summary>尋ねる・知らせる窓 (テストで差し替える)。</summary>
        internal static Func<string, string, Answer> Ask = (title, text) =>
            (Answer)EditorUtility.DisplayDialogComplex(title, text, SVCLoc.T("はい", "Yes"), SVCLoc.T("やめる", "Stop"), SVCLoc.T("スキップ", "Skip"));
        internal static Action<string, string> Tell = (title, text) => EditorUtility.DisplayDialog(title, text, "OK");
        const int MaxQuestions = 8, MaxHelpQuestions = 12;

        void Guide(bool quality)
        {
            try
            {
                var f = SubAssets.WithEffective(sources, settings, x => SpriteVariantAutoTuner.Analyze(x, settings.retouch));
                Guide(quality, f, previousResult?.Invoke()?.report);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// 「画質を上げる」「容量を減らす」: 画像の特徴・今の設定・前の結果から、変えるとよさそうな項目を 1 つずつ尋ね、「はい」なら設定する。
        /// 答えるたびに選び直すので、前の答えで要らなくなった項目は尋ねない。「やめる」でも、それまでに「はい」にした分は残す。
        /// </summary>
        internal void Guide(bool quality, SpriteVariantAutoTuner.Features f, SpriteVariantReport r) =>
            Guide(quality ? SVCLoc.T("画質を上げる", "Raise quality") : SVCLoc.T("容量を減らす", "Cut size"), MaxQuestions,
                quality ? SVCLoc.T("容量は増えません", "No size increase") : SVCLoc.T("画質は下がりません", "No quality loss"),
                () => quality ? SVCRecommend.Quality(Effective, f, r, SharedActive) : SVCRecommend.Size(Effective, f, r, SharedActive));

        /// <summary>「ヘルプ」: 困りごとの一覧。選ぶと、それに効く項目を 1 つずつ尋ねる。</summary>
        void HelpMenu(Rect r)
        {
            var m = new GenericMenu();
            foreach (var topic in SVCHelp.Topics)
                m.AddItem(new GUIContent(topic.Path), false, () =>
                {
                    try
                    {
                        Guide(topic, SubAssets.WithEffective(sources, settings, x => SpriteVariantAutoTuner.Analyze(x, settings.retouch)));
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                });
            m.DropDown(r);
        }

        internal void Guide(SVCHelp.Topic topic, SpriteVariantAutoTuner.Features f) =>
            Guide(topic.Path.Replace("/", " / "), MaxHelpQuestions, "", () => topic.Items(Effective, f));

        /// <summary>suggest が挙げた項目を、1 つずつ尋ねて設定する。free は、損のない項目に添える一言。</summary>
        void Guide(string goal, int max, string free, Func<List<SVCRecommend.Item>> suggest)
        {
            _groups ??= MakeGroups();
            var asked = new HashSet<string>();
            int changed = 0;
            bool held = false; // 自動調整が決める・固定してあるので、尋ねなかった項目がある
            string title = SVCLoc.T("おすすめの設定項目", "Recommended settings");
            for (; asked.Count < max;)
            {
                Refresh();
                var all = _groups.SelectMany(g => g.items).ToList();
                var list = suggest().Where(x => !asked.Contains(x.field)).Select(x => (item: x, param: all.First(p => p.fields[0].Name == x.field)))
                    .Where(x => !Equals(x.param.fields[0].GetValue(settings), x.item.value)).ToList();
                held |= list.Any(x => (x.param.visible == null || x.param.visible()) && (x.param.own || x.param.preset || x.param.auto && settings.autoTune));
                var next = list.FirstOrDefault(x => x.param.usable && !x.param.own);
                if (next.param == null) break;
                asked.Add(next.item.field);
                var answer = Ask($"{title} ({asked.Count}) - {goal}", Question(next.item, next.param, free));
                if (answer == Answer.Stop)
                {
                    Finish();
                    return;
                }

                if (answer != Answer.Yes) continue;
                if (changed++ == 0) record?.Invoke();
                Accept(next.item, next.param.fields[0]);
            }

            Finish();
            Tell($"{title} - {goal}", (asked.Count == 0 ? SVCLoc.T("変えるとよさそうな項目は、特にありません。", "There is nothing in particular to change.")
                : changed == 0 ? SVCLoc.T("おすすめは以上です。設定は変えていません。", "That's all. No settings were changed.")
                : SVCLoc.T($"おすすめは以上です。{changed} 項目を変えました。「ビルド」を押すと反映されます。", $"That's all. {changed} settings were changed. Press Build to apply them.")) +
                (held ? SVCLoc.T("\n\n自動調整が決める項目と、固定してある項目は尋ねていません。", "\n\nSettings decided by auto-tune and locked settings were not asked about.") : ""));

            void Finish()
            {
                if (changed == 0) return;
                GUI.FocusControl(null);
                GUI.changed = true;
                Repaint();
            }
        }

        void Accept(SVCRecommend.Item item, FieldInfo field)
        {
            switch (item.field)
            {
                case nameof(settings.originalFidelity):
                    // 維持度に連れて変わる項目も合わせる。固定した項目は変えず、RDO は頼まれた向きと逆には動かさない
                    var old = settings.Clone();
                    settings.originalFidelity = (int)item.value;
                    settings.ApplyOriginalFidelity();
                    settings.rdoDeltaE = settings.originalFidelity > old.originalFidelity ? Mathf.Min(old.rdoDeltaE, settings.rdoDeltaE) : Mathf.Max(old.rdoDeltaE, settings.rdoDeltaE);
                    SVCPresets.CopyFields(old, settings, new[] { "shareByLines", "shareClumpTolerance", "shareLooseness", "mirrorFlipExceptDiff", "rdoDeltaE" }.Where(Locked));
                    break;
                case nameof(settings.optimizeEnabled):
                    SetOptimizeEnabled((bool)item.value);
                    break;
                case nameof(settings.colorMethod):
                    SetColorMethod((SVCColorMethod)item.value);
                    break;
                case nameof(settings.paletteFormat):
                    SetPaletteFormat((SVCPaletteFormat)item.value);
                    break;
                case nameof(settings.filterMode):
                    var from = settings.filterMode;
                    settings.filterMode = (SVCFilter)item.value;
                    if (!settings.HasBase) settings.ApplyFilterDefaults(from, settings.filterMode); // のりしろは、続けて尋ねる
                    break;
                default:
                    field.SetValue(settings, item.value);
                    break;
            }
        }

        /// <summary>「元画像との差が大きい所」のボタン 1 つ: ある項目を、ビルドしたときの値から 1 段動かす。</summary>
        internal struct Fix
        {
            public SVCRecommend.Item item;
            public FieldInfo field;
            public string name, from, to;
            public bool on;    // 編集中の設定が、もうその値になっている
            public bool locks; // 自動で変わる項目なので、変えるときに固定する
        }

        /// <summary>挙がった項目のうち、この画像・設定で使えるものだけを、ボタンにする。自分・プリセットで固定してある項目は出さない。</summary>
        internal List<Fix> Fixes(SpriteVariantBuildSettings built, IEnumerable<SVCRecommend.Item> items, int max)
        {
            _groups ??= MakeGroups();
            Refresh();
            var list = new List<Fix>();
            foreach (var item in items)
            {
                if (list.Count >= max) break;
                var p = _groups.SelectMany(g => g.items).First(x => x.fields[0].Name == item.field);
                var f = p.fields[0];
                if (p.preset || built.lockedFields.Contains(f.Name) || p.fixedByBase && settings.HasBase || p.visible != null && !p.visible()) continue;
                list.Add(new Fix
                {
                    item = item, field = f, name = p.label.Text, from = ShowValue(f.Name, f.GetValue(built)), to = ShowValue(f.Name, item.value), on = Equals(f.GetValue(settings), item.value),
                    locks = p.auto && settings.autoTune || f.Name == nameof(settings.magnifyComplexAreas) && MagnifyNeedsLock,
                });
            }

            return list;
        }

        /// <summary>自動判定でカラーシフトになるときは、固定しないと拡大記録がオフになる。</summary>
        bool MagnifyNeedsLock => settings.EffectiveMethod == SVCColorMethod.Auto && SharedActive;
        internal bool CanMagnify => !settings.HasBase && !(_preset != null && _preset.settings.lockedFields.Contains(nameof(settings.magnifyComplexAreas)) && !settings.magnifyComplexAreas);

        static readonly string[] MagnifyFields =
            { nameof(SpriteVariantBuildSettings.magnifyComplexAreas), nameof(SpriteVariantBuildSettings.magnifyLambda), nameof(SpriteVariantBuildSettings.magnifyPattern) };

        /// <summary>指定した所を拡大記録できるようにする。今までオフだったなら、ほかの所はほとんど拡大しない設定にする。</summary>
        internal void MagnifyPlaces()
        {
            if (settings.magnifyComplexAreas) return;
            (settings.magnifyComplexAreas, settings.magnifyLambda, settings.magnifyPattern) = (true, 0.2f, 0);
            foreach (var f in MagnifyFields)
                if (settings.autoTune || MagnifyNeedsLock && f == MagnifyFields[0]) Lock(f);
        }

        /// <summary>指定をやめた: ビルドしたときに拡大記録がオフだったなら、戻す。</summary>
        internal void UnmagnifyPlaces(SpriteVariantBuildSettings built)
        {
            if (built.magnifyComplexAreas || settings.retouch.Any(r => r.tool == "magnify")) return;
            SVCPresets.CopyFields(built, settings, MagnifyFields);
            settings.lockedFields.RemoveAll(f => MagnifyFields.Contains(f) && !built.lockedFields.Contains(f));
        }

        void Lock(string field)
        {
            if (!settings.lockedFields.Contains(field)) settings.lockedFields.Add(field);
        }

        /// <summary>ボタンを押した: まだなら値を変え、もう変えてあるなら、ビルドしたときの値に戻す。</summary>
        internal void Apply(Fix f, SpriteVariantBuildSettings built)
        {
            record?.Invoke();
            if (!f.on)
            {
                Accept(f.item, f.field);
                if (f.locks) Lock(f.field.Name);
                return;
            }

            // 連れて変わった項目も戻す
            var with = f.field.Name == nameof(settings.originalFidelity) ? new[] { "shareByLines", "shareClumpTolerance", "shareLooseness", "mirrorFlipExceptDiff", "rdoDeltaE" }
                : f.field.Name == nameof(settings.paletteFormat) ? new[] { nameof(settings.gridSize) } : Array.Empty<string>();
            SVCPresets.CopyFields(built, settings, with.Where(x => !Locked(x)).Append(f.field.Name));
            if (!built.lockedFields.Contains(f.field.Name)) settings.lockedFields.Remove(f.field.Name);
        }

        /// <summary>尋ねる文: 何をいくつにするか・今の値・理由・項目の説明。</summary>
        string Question(SVCRecommend.Item item, Param p, string freeNote)
        {
            string name = p.label.Text;
            object now = p.fields[0].GetValue(settings);
            string ask = item.value is bool on
                ? on ? SVCLoc.T($"「{name}」をオンにしますか？", $"Turn on \"{name}\"?") : SVCLoc.T($"「{name}」をオフにしますか？", $"Turn off \"{name}\"?")
                : SVCLoc.T($"「{name}」を {ShowValue(item.field, item.value)} に設定しますか？ (今は {ShowValue(item.field, now)})",
                    $"Set \"{name}\" to {ShowValue(item.field, item.value)}? (now {ShowValue(item.field, now)})");
            string free = item.free && freeNote.Length > 0 ? $"\n({freeNote})" : "";
            return $"{ask}\n\n{item.reason}{free}\n\n{p.label.Brief}";
        }

        static string ShowValue(string field, object v) => v switch
        {
            bool on => on ? SVCLoc.T("オン", "On") : SVCLoc.T("オフ", "Off"),
            SVCFormat f => SVCFormats.Label(f),
            SVCPaletteFormat f => SVCFormats.Label(f),
            SVCMapFormat f => MapFormatLabel(f),
            SVCFilter f => f == SVCFilter.Point ? SVCLoc.T("ポイント", "Point") : f == SVCFilter.Easu ? "FSR 1" : SVCLoc.T("バイリニア", "Bilinear"),
            SVCEasuUse.Auto => SVCLoc.T("バイリニアと使い分ける", "Choose per area"),
            SVCEasuUse.NotMagnified => SVCLoc.T("拡大記録には使わない", "Not on magnified areas"),
            SVCEasuUse.UpToScale => SVCLoc.T("一定以下の倍率で使う", "Up to a scale"),
            SVCEasuUse.Always => SVCLoc.T("常に使う", "Always"),
            SVCColorMethod f => f == SVCColorMethod.Shift ? SVCLoc.T("カラーシフト", "Color Shift") : f == SVCColorMethod.Palette ? SVCLoc.T("カラーパレット", "Color Palette") : SVCLoc.T("自動判定", "Auto"),
            SVCDownscale f => f == SVCDownscale.Nearest ? SVCLoc.T("最近傍", "Nearest") : f == SVCDownscale.Area ? SVCLoc.T("エリア平均法", "Area average")
                : f == SVCDownscale.Lanczos ? "Lanczos" : SVCLoc.T("復元に合わせて強調", "Emphasize for restoring"),
            float x when field == nameof(SpriteVariantBuildSettings.noiseTolerance) || field == nameof(SpriteVariantBuildSettings.seamBlend) => $"{x * 100f:0.#} %",
            int n when field == nameof(SpriteVariantBuildSettings.gridSize) => $"{n} × {n}",
            int n when field == nameof(SpriteVariantBuildSettings.diceBlockSize) => n == 0 ? SVCLoc.T("自動", "Auto") : n < 0 ? SVCLoc.T("詰めない", "Don't pack") : $"{n} px",
            int n when field == nameof(SpriteVariantBuildSettings.sharedMiddle) => n <= 0 ? SVCLoc.T("使わない", "Off") : $"{n} %",
            float x when field == nameof(SpriteVariantBuildSettings.sharedMapCell) => x <= 0 ? SVCLoc.T("自動", "Auto") : $"{x:0.#} px",
            float x when field == nameof(SpriteVariantBuildSettings.autoTuneMinDb) => $"{x:+0.0;-0.0;0} dB",
            float x when field.EndsWith("DeltaE", StringComparison.Ordinal) => $"ΔE {x:0.##}",
            float x => x.ToString("0.###"),
            _ => v.ToString(),
        };

        /// <summary>
        /// 「画像の特徴から値を設定」: 自動調整の考え方で値を決めて設定に入れる (ビルドはしない)。
        /// 同じ元画像で作った結果があれば、その結果 (目安との差) から値を調整する。
        /// </summary>
        void SuggestSettings()
        {
            try
            {
                string message = null;
                var s = SubAssets.WithEffective(sources, settings, x => SpriteVariantAutoTuner.Suggest(x, settings, out message));
                // 設定の入れ物は替えない: このあとすぐ描画を抜けるので、替えても呼び出し側に渡らない
                record?.Invoke();
                SVCPresets.CopyAll(s, settings, settings.lockedFields);
                GUI.FocusControl(null);
                GUI.changed = true;
                _recommend = message;
                Debug.Log("[SpriteVariantCompressor] " + message);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// 項目の種類 (項目名の色): 時間をかけて品質を上げる (青)、画質と容量の調整 (赤)、画像によって合う設定が違う (緑)。
        /// Light / Dark のどちらのテーマでも読めるよう、テーマごとに明るさを変える。
        /// </summary>
        enum Kind { Quality, Tradeoff, PerImage }

        static Color KindColor(Kind k) => EditorGUIUtility.isProSkin
            ? k == Kind.Quality ? new Color(0.55f, 0.76f, 1f) : k == Kind.Tradeoff ? new Color(1f, 0.6f, 0.55f) : new Color(0.56f, 0.86f, 0.56f)
            : k == Kind.Quality ? new Color(0.08f, 0.32f, 0.78f) : k == Kind.Tradeoff ? new Color(0.72f, 0.12f, 0.1f) : new Color(0.08f, 0.47f, 0.16f);

        /// <summary>この中で描く項目名 (EditorStyles.label) の色を変える。</summary>
        readonly struct LabelTint : IDisposable
        {
            readonly Color _normal, _hover, _focused, _active;

            public LabelTint(Color c)
            {
                var st = EditorStyles.label;
                _normal = st.normal.textColor;
                _hover = st.hover.textColor;
                _focused = st.focused.textColor;
                _active = st.active.textColor;
                st.normal.textColor = st.hover.textColor = st.focused.textColor = st.active.textColor = c;
            }

            public void Dispose()
            {
                var st = EditorStyles.label;
                st.normal.textColor = _normal;
                st.hover.textColor = _hover;
                st.focused.textColor = _focused;
                st.active.textColor = _active;
            }
        }

        static LabelTint Tint(Kind k) => new LabelTint(KindColor(k));

        /// <summary>色の凡例。</summary>
        static void DrawKindLegend()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (var (k, ja, en, tipJa, tipEn) in new[]
                         {
                             (Kind.Quality, "■ 時間をかけて品質を上げる", "■ Spend time for quality", "上げるほど作るのに時間がかかり、画質が上がります (容量はほぼ変わりません)", "Higher values take longer to build and improve quality (size barely changes)"),
                             (Kind.Tradeoff, "■ 画質と容量の調整", "■ Quality vs. size", "画質を上げると容量が増え、容量を減らすと画質が下がります", "Better quality costs size, and smaller size costs quality"),
                             (Kind.PerImage, "■ 画像によって合う設定が違う", "■ Depends on the image", "画像によって効いたり効かなかったりします。試して品質レポートで比べてください", "Helps for some images and not others; try it and compare the quality report"),
                         })
                {
                    var st = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = KindColor(k) } };
                    GUILayout.Label(new GUIContent(SVCLoc.T(ja, en), SVCLoc.T(tipJa, tipEn)), st);
                }

                GUILayout.FlexibleSpace();
            }
        }

        static readonly int[] BlockSizes = { 4, 5, 6, 8, 10, 12 };
        static readonly GUIContent[] BlockLabels = BlockSizes.Select(b => new GUIContent($"ASTC {b}x{b}")).ToArray();

        /// <summary>ASTC のブロックの大きさ + 右に HDR のチェック。</summary>
        static readonly int[] PaletteFormatValues = SVCFormats.PaletteFormats.Select(f => (int)f).ToArray();
        static GUIContent[] PaletteFormatLabels => SVCFormats.PaletteFormats.Select(f => new GUIContent(SVCFormats.Label(f))).ToArray();

        static SVCFormat FormatPopup(GUIContent label, SVCFormat value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                int b = EditorGUILayout.IntPopup(label, SVCFormats.Block(value), BlockLabels, BlockSizes);
                bool hdr = GUILayout.Toggle(SVCFormats.IsHdr(value), SVCTexts.Hdr, GUILayout.Width(48));
                return SVCFormats.With(b, hdr);
            }
        }

        /// <summary>0〜10 % のスライダー (値は 0〜0.1)。</summary>
        /// <summary>ΔE のスライダー (0.1 刻み)。</summary>
        /// <summary>拡大記録の倍率のテクセルが、のりしろ込みで圧縮のブロックの倍数に切り上げられて無駄が出るなら、ぴったりの倍率を教える。</summary>
        /// <summary>
        /// 補間のしかたを変えたとき: 既定値のままの項目 (縮小記録の許容色変化量・のりしろを用いない) を新しい既定値にする。
        /// そのあとも のりしろを用いない のままで補間するなら、のりしろを用いるか尋ねる。
        /// </summary>
        void OnFilterChanged(SpriteVariantBuildSettings s, SVCFilter from)
        {
            if (s.HasBase) return; // のりしろはベースと同じ
            s.ApplyFilterDefaults(from, s.filterMode);
            if (s.noPadding && s.filterMode != SVCFilter.Point &&
                EditorUtility.DisplayDialog(SVCLoc.T("のりしろを用いますか？", "Use padding?"),
                    SVCLoc.T("バイリニアで補間するときは、のりしろを用いた方がよいです。「のりしろを用いない」のままだと、区間の境目でとなりの区間の色を拾い、細い筋が出ることがあります。",
                        "With Bilinear filtering, padding is recommended. Without it, area borders may pick up the neighboring area's color and show thin lines."),
                    SVCLoc.T("のりしろを用いる", "Use padding"), SVCLoc.T("そのまま", "Keep as is")))
                s.noPadding = false;
        }

        /// <summary>のりしろの設定が補間のしかたと合っていないときのお知らせ (補間のしかた・のりしろを用いない の両方の下に出す)。</summary>
        static void PaddingInfo(SpriteVariantBuildSettings s)
        {
            if (s.HasBase || !s.PaddingMismatch) return;
            bool point = s.filterMode == SVCFilter.Point;
            EditorGUILayout.HelpBox(point
                ? SVCLoc.T("ポイント (補間なし) では、のりしろは要りません。「のりしろを用いない」をオンにすると、見た目は同じまま小さくなります (目安 5〜10 %)。",
                    "With Point (no filter), padding isn't needed. Turning on \"No padding\" makes it smaller with the same look (roughly 5-10 %).")
                : SVCLoc.T("バイリニアで補間するのに、のりしろを用いていません。区間の境目でとなりの区間の色を拾い、細い筋が出ることがあります。",
                    "Bilinear without padding: area borders may pick up the neighboring area's color and show thin lines."), MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button(point ? SVCLoc.T("のりしろを用いない にする", "Turn on No padding") : SVCLoc.T("のりしろを用いる にする", "Use padding")))
                    s.noPadding = point;
            }
        }

        /// <summary>
        /// のりしろを用いないとき、ダイシングの大きさは圧縮のブロックの倍数に切り上げて使われる。倍数でなければ知らせ、
        /// 一番近い倍数にするボタンを出す (切り上げより近い倍数が小さい側のこともある)。
        /// </summary>
        static void DiceFitInfo(SpriteVariantBuildSettings s)
        {
            if (!s.noPadding || s.diceBlockSize <= 0) return;
            int fb = Math.Max(1, SVCFormats.Block(s.indexBlock));
            if (s.diceBlockSize % fb == 0) return;
            int near = Math.Max(fb, (int)Math.Round(s.diceBlockSize / (double)fb) * fb);
            int actual = SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize, fb, 0);
            EditorGUILayout.HelpBox(SVCLoc.T(
                $"のりしろを用いないときは、帯の高さが圧縮のブロック ({fb} px) の倍数そのものになるので、{s.diceBlockSize} px は {actual} px に切り上げて使われます。倍数で指定すると、思った大きさになります。",
                $"Without padding, the band height is a multiple of the compression block ({fb} px), so {s.diceBlockSize} px is rounded up to {actual} px. Specify a multiple to get the size you expect."), MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button(SVCLoc.T($"一番近い倍数 {near} px にする", $"Use the nearest multiple, {near} px")))
                    s.diceBlockSize = near;
            }
        }

        /// <summary>ダイシングのブロックの実際の一辺 (自動なら 16 のときの値)。</summary>
        static int BlockSide(SpriteVariantBuildSettings s) =>
            SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize > 0 ? s.diceBlockSize : 16, Math.Max(1, SVCFormats.Block(s.indexBlock)), s.Padding);

        static void MagnifyModePopup(SpriteVariantBuildSettings s)
        {
            var now = s.MagnifyMode;
            var next = (SVCMagnifyMode)EditorGUILayout.IntPopup(SVCTexts.MagnifyMode, (int)now,
                new[]
                {
                    new GUIContent(SVCLoc.T("ブロック基準 (既定。品質優先)", "Fit the block (default; quality first)")),
                    new GUIContent(SVCLoc.T("容量優先", "Size first")),
                }, new[] { (int)SVCMagnifyMode.Block, (int)SVCMagnifyMode.Size });
            if (next != now) s.magnifyMode = next;
        }

        /// <summary>自動で決まる倍率を出す (ダイシングの大きさが自動なら、決まった大きさに合わせて変わる)。</summary>
        static void MagnifyModeInfo(SpriteVariantBuildSettings s)
        {
            int B = BlockSide(s);
            float f = s.MagnifyFactorFor(B);
            string size = s.diceBlockSize > 0 ? "" : SVCLoc.T(" (ダイシングが自動なので、決まった大きさに合わせて変わります)", " (dicing is Auto, so it follows the size that is picked)");
            EditorGUILayout.LabelField(" ", SVCLoc.T($"× {f:0.###}: ブロック {B} px → {Mathf.RoundToInt(B * f)} テクセル{size}", $"× {f:0.###}: block {B} px → {Mathf.RoundToInt(B * f)} texels{size}"), EditorStyles.miniLabel);
        }

        static float DeltaESlider(GUIContent label, float value, float max, float step = 0.1f) => Round(EditorGUILayout.Slider(label, value, 0f, max), step);

        static float PercentSlider(GUIContent label, float value, float max = 10f)
        {
            float pct = EditorGUILayout.Slider(label, value * 100f, 0f, max);
            return Mathf.Round(pct * 100f) / 10000f;
        }
    }
}
