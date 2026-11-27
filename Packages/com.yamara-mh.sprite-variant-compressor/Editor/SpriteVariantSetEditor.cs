using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>.svcset を選んだときのインスペクタ (エディタ専用の情報: 元画像・品質レポート・操作ボタン)。</summary>
    [CustomEditor(typeof(SpriteVariantSetImporter))]
    public sealed class SpriteVariantSetImporterEditor : ScriptedImporterEditor
    {
        protected override bool needsApplyRevert => false;

        public override void OnInspectorGUI()
        {
            var importer = (SpriteVariantSetImporter)target;
            string path = importer.assetPath;
            SVCLoc.LanguagePopup();

            var data = SvcSetFile.ReadCached(path);
            if (data == null)
            {
                EditorGUILayout.HelpBox(SVCLoc.T(".svcset を読み込めませんでした。", "Could not read the .svcset file."), MessageType.Error);
                return;
            }

            var set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(path);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(set == null))
                    if (GUILayout.Button(SVCTexts.Preview)) SVCInspectorGUI.CreatePreview(set);
                if (set != null && set.uiMaterial != null && GUILayout.Button(SVCTexts.PreviewUi)) SVCInspectorGUI.CreateUiPreview(set);
            }

            if (GUILayout.Button(SVCTexts.Rebuild)) SpriteVariantBuilderWindow.OpenForRebuild(path);

            if (!data.IsAddOn) DrawEditImage(path, data);

            if (data.IsAddOn)
            {
                string basePath = AssetDatabase.GUIDToAssetPath(data.baseSetGuid);
                var baseSet = string.IsNullOrEmpty(basePath) ? null : AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(basePath);
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField(SVCTexts.BaseSet, baseSet, typeof(SpriteVariantSet), false);
                if (baseSet == null)
                    EditorGUILayout.HelpBox(SVCLoc.T("ベースのセットが見つかりません。", "The base set was not found."), MessageType.Error);
                else if (SvcSetFile.TryReadInputHash(basePath, out var bh) && bh.ToString() != data.baseInputHash)
                    EditorGUILayout.HelpBox(SVCLoc.T("ベースのセットがこのセットを作ったあとに作り直されました。インデックスが変わっている可能性があるので、このセットも作り直してください。",
                        "The base set was rebuilt after this set was built. Its index may have changed, so rebuild this set too."), MessageType.Warning);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(SVCTexts.EditorOnly, EditorStyles.boldLabel);
            SVCInspectorGUI.DrawSources(data.sourceGuids, data.sourcePaths, data.variantNames);
            EditorGUILayout.Space();
            SVCInspectorGUI.DrawReport(data);
        }

        /// <summary>Physics Shape・ピボットを編集用の画像で直す。</summary>
        static void DrawEditImage(string path, SvcSetData data)
        {
            EditorGUILayout.Space(2);
            string from = data.physicsShapeFrom == "edit" ? SVCLoc.T("編集用の画像から取り込み", "imported from the edit image")
                : data.physicsShapeFrom == "source" ? SVCLoc.T("先頭の元画像の Sprite", "first source sprite")
                : data.physicsShapeFrom == "alpha" ? SVCLoc.T("元画像の形から自動", "auto from source alpha") : "-";
            EditorGUILayout.LabelField(SVCTexts.EditImage, new GUIContent(from + (data.pivotEdited ? SVCLoc.T("、ピボットも編集済み", ", pivot edited") : "")));
            bool exists = SpriteVariantEditImage.Exists(path);
            using (new EditorGUILayout.HorizontalScope())
            {
                try
                {
                    if (!exists)
                    {
                        if (GUILayout.Button(SVCTexts.EditImageExport))
                        {
                            string p = SpriteVariantEditImage.Export(path);
                            var obj = AssetDatabase.LoadMainAssetAtPath(p);
                            Selection.activeObject = obj;
                            EditorGUIUtility.PingObject(obj);
                        }
                    }
                    else
                    {
                        if (GUILayout.Button(SVCTexts.EditImageSelect))
                        {
                            var obj = AssetDatabase.LoadMainAssetAtPath(SpriteVariantEditImage.PathFor(path));
                            Selection.activeObject = obj;
                            EditorGUIUtility.PingObject(obj);
                        }

                        if (GUILayout.Button(SVCTexts.EditImageImport)) SpriteVariantEditImage.Import(path);
                        if (GUILayout.Button(SVCTexts.EditImageDelete)) SpriteVariantEditImage.Delete(path);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            if (exists)
                EditorGUILayout.HelpBox(SVCLoc.T("編集用の画像があります。Sprite Editor で Physics Shape・ピボットを直したら「取り込む」を押し、終わったら削除してください (残したまま Play・ビルドするとエラーで知らせます)。",
                    "An edit image exists. After fixing the Physics Shape / pivot in the Sprite Editor, press Import, then delete it (Play / build will report an error while it remains)."), MessageType.Info);
        }
    }

    /// <summary>SpriteVariantSet (ゲームで使うデータ) のインスペクタ。各項目に詳しい説明 (ツールチップ) を付ける。</summary>
    [CustomEditor(typeof(SpriteVariantSet))]
    public sealed class SpriteVariantSetEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var set = (SpriteVariantSet)target;
            string path = AssetDatabase.GetAssetPath(set);
            bool imported = path.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase);

            serializedObject.Update();
            EditorGUILayout.LabelField(SVCTexts.SetGameData, EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(imported)) // .svcset から作られたものは読み取り専用 (作り直しはビルダーで)
            {
                Field("sprite", SVCTexts.SetSprite);
                Field("palette", SVCTexts.SetPalette);
                Field("gridSize", SVCTexts.SetGridSize);
                Field("variantNames", SVCTexts.SetVariantNames);
                Field("overlayAtlas", SVCTexts.SetOverlayAtlas);
                Field("overlayMap", SVCTexts.SetOverlayMap);
                Field("overlayTileSize", SVCTexts.SetOverlayTileSize);
                Field("overlayTilesX", SVCTexts.SetOverlayTilesX);
                Field("overlayTilesY", SVCTexts.SetOverlayTilesY);
                Field("overlayColumns", SVCTexts.SetOverlayColumns);
                Field("spriteMaterial", SVCTexts.SetSpriteMaterial);
                if (((SpriteVariantSet)target).HasVariantMaterials) Field("variantMaterials", SVCTexts.SetVariantMaterials);
                Field("uiMaterial", SVCTexts.SetUiMaterial);
            }

            serializedObject.ApplyModifiedProperties();
        }

        void Field(string name, LocText label)
        {
            var p = serializedObject.FindProperty(name);
            if (p != null) EditorGUILayout.PropertyField(p, label, true);
        }
    }

    /// <summary>インスペクタ・ビルダーで共通の表示。</summary>
    public static class SVCInspectorGUI
    {
        /// <summary>元画像の一覧。参照は持たず GUID から引く。クリックで Project ウィンドウに場所を示し、ダブルクリックで選択。</summary>
        public static void DrawSources(string[] guids, string[] paths, string[] variantNames)
        {
            EditorGUILayout.LabelField(SVCTexts.SourceImages);
            EditorGUI.indentLevel++;
            int n = guids?.Length ?? 0;
            for (int i = 0; i < n; i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) p = null;
                string shown = p ?? (paths != null && i < paths.Length ? paths[i] : guids[i]);
                string vn = variantNames != null && i < variantNames.Length ? variantNames[i] : i.ToString();

                var rect = EditorGUILayout.GetControlRect();
                rect = EditorGUI.PrefixLabel(rect, new GUIContent($"{i}: {vn}"));
                var content = new GUIContent(p != null ? Path.GetFileName(p) : Path.GetFileName(shown) + " " + SVCTexts.Missing.Text,
                    p != null ? AssetDatabase.GetCachedIcon(p) : null, shown);
                using (new EditorGUI.DisabledScope(p == null))
                {
                    if (GUI.Button(rect, content, EditorStyles.objectField) && p != null)
                    {
                        var obj = AssetDatabase.LoadMainAssetAtPath(p);
                        if (Event.current.clickCount >= 2) Selection.activeObject = obj;
                        else EditorGUIUtility.PingObject(obj);
                    }
                }
            }

            EditorGUI.indentLevel--;
        }

        public static void DrawReport(SvcSetData data)
        {
            var r = data.report;
            int K = data.VariantCount;
            EditorGUILayout.LabelField(SVCTexts.Report, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(SVCLoc.T("元画像", "Sources"), $"{r.sourceWidth} x {r.sourceHeight} × {K}");
            // インデックス: 大きさ・形式・容量と、内訳 (ダイシング・縮小・使い回し・色違いごとのブロック)
            EditorGUILayout.LabelField(SVCLoc.T("インデックス", "Index"), $"{data.indexWidth} x {data.indexHeight}  {r.indexFormat}  {r.indexBytes:N0} B");
            using (new EditorGUI.IndentLevelScope())
            {
                string Pct(float v) => $"{v * 100:0.#} %";
                if (data.IsDiced)
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("ダイシング", "Dicing"),
                            SVCLoc.T("作業用の画像 (切り取った範囲) を帯に分け、不透明な区間だけを詰めた四角形の数", "Number of quads after cutting the work image (cropped area) into bands and packing only the opaque spans")),
                        new GUIContent(SVCLoc.T($"{r.indexRect.width} x {r.indexRect.height} を帯 {data.diceBlock} px・四角形 {r.indexQuads}", $"{r.indexRect.width} x {r.indexRect.height} into {data.diceBlock} px bands, {r.indexQuads} quads")));
                else
                    EditorGUILayout.LabelField(SVCLoc.T("ダイシング", "Dicing"), SVCLoc.T($"詰めない (四角形 {r.indexQuads})", $"not packed ({r.indexQuads} quads)"));
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("縮小した箇所", "Shrunk area"),
                        SVCLoc.T("「単純な箇所を縮小記録」で縮小した区間の面積の割合 (共通の区間の面積に対して)", "Share of the area stored shrunk by \"Shrink simple areas\" (of the shared spans' area)")),
                    new GUIContent(Pct(r.shrunkAreaRatio)));
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("使い回した箇所", "Reused area"),
                        SVCLoc.T("「同じブロックを使い回す」で使い回したブロックの面積の割合 (共通の区間の面積に対して)", "Share of the area covered by reused blocks (of the shared spans' area)")),
                    new GUIContent(Pct(r.reusedAreaRatio)));
                if (r.variantBlocks > 0)
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("色違いごとのブロック", "Per-variant blocks"),
                            SVCLoc.T("「色違いごとのブロックを持つ」で足したブロックの数と、面積の割合 (共通の区間の面積に対して)", "Number of blocks added by \"Per-variant blocks\" and their area share (of the shared spans' area)")),
                        new GUIContent($"{r.variantBlocks}  ({Pct(r.variantBlockAreaRatio)})"));
            }

            if (data.plain)
                EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), SVCLoc.T("なし (色をそのまま記録)", "none (colors stored as is)"));
            else
                EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), $"{data.gridSize} x {data.gridSize * data.PaletteRows}  RGBA32  {r.paletteBytes:N0} B");
            EditorGUILayout.LabelField(SVCLoc.T("差分タイル", "Difference tiles"),
                r.overlayTiles > 0 ? $"{r.overlayTiles}  {r.overlayFormat}  {r.overlayBytes:N0} B" : "-");
            EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("画像以外", "Non-image data"),
                    SVCLoc.T("画像以外でゲームに入るものの推定 (Unity 6 でバイナリにシリアライズした大きさを測った値から)。内訳は下",
                        "Estimated size of non-image data included in the game (based on measured binary serialized sizes in Unity 6). Breakdown below")),
                new GUIContent($"{r.otherBytes:N0} B"));
            EditorGUI.indentLevel++;
            bool uiMat = data.settings != null && data.settings.generateUiMaterial;
            int matN = 1 + (uiMat ? 1 : 0) + SpriteVariantBuilder.VariantMaterialCount(data);
            void Sub(string ja, string en, string tipJa, string tipEn, long bytes)
            {
                if (bytes <= 0) return;
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T(ja, en), SVCLoc.T(tipJa, tipEn)), new GUIContent($"{bytes:N0} B"), EditorStyles.miniLabel);
            }

            Sub($"マテリアル × {matN}", $"Materials × {matN}",
                "SpriteRenderer 用 1 つ (全部の色違い・線対称の反転側で共通) と、uGUI 用。1 つ約 560 B。色違いは Renderer Shader User Value で選びます (SpriteRenderer で使えない Unity の版では、表示する色違いのマテリアルを実行時に作ります。保存はしないので配布する大きさは増えません)。「色違いごとのマテリアルを作っておく」なら、色違い (線対称では反転側も) の数だけ作っておきます",
                "One for SpriteRenderer (shared by every variant and the mirrored side), plus one for uGUI. About 560 B each. The variant is chosen with the Renderer Shader User Value (on Unity versions where SpriteRenderer lacks it, materials for the shown variants are created at runtime; they are not saved, so the distributed size does not grow). With \"Create a material per variant\", one is stored for each variant (and mirrored side)", r.materialBytes);
            Sub("SpriteVariantSet", "SpriteVariantSet", "セット本体 (ScriptableObject) と色違いの名前", "The set itself (ScriptableObject) and the variant names", r.setBytes);
            int q0 = DicedSprite.QuadCount(data, false), q1 = data.IsMirrored && DicedSprite.NeedsMirrorClip(data) ? DicedSprite.QuadCount(data, true) : 0;
            Sub(q1 > 0 ? $"Sprite × 2 ({q0} + {q1} ブロック)" : $"Sprite ({q0} ブロック)", q1 > 0 ? $"Sprites × 2 ({q0} + {q1} blocks)" : $"Sprite ({q0} blocks)",
                "描画用の Sprite のメッシュ (線対称なら反転側用も)。ブロック = インデックスを帯ごとに分けた区間 (と使い回すブロック) で、1 つにつき四角形 1 つ。固定分 約 850 B + ブロック 1 つ約 172 B",
                "Mesh of the drawing sprite (and the flipped-side sprite when mirrored). A block is one span of the index per band (or a reused block), drawn as one quad. About 850 B + 172 B per block", r.spriteBytes);
            Sub($"Physics Shape (点 {(data.physicsShapeCounts ?? Array.Empty<int>()).Sum()})", $"Physics Shape ({(data.physicsShapeCounts ?? Array.Empty<int>()).Sum()} points)",
                "Sprite の Physics Shape。点 1 つ 8 B", "The sprite's physics shape. 8 B per point", r.physicsShapeBytes);
            Sub("テクスチャの画素以外", "Texture headers", "テクスチャ (インデックス・パレット・差分タイルと対応表) 1 枚につき約 210 B (名前・設定など)",
                "About 210 B per texture (index, palette, tiles and map) for its name and settings", r.textureHeaderBytes);
            EditorGUI.indentLevel--;
            EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("合計 (圧縮前)", "Total (uncompressed)"),
                SVCLoc.T("モバイル向けの形式で、ビルドに入るものの合計 (圧縮前)。", "Everything included in the build in the mobile formats (before build compression).")),
                new GUIContent($"{r.TotalBytes:N0} B"), EditorStyles.boldLabel);
            if (r.baselineBytesTotal > 0)
            {
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T($"目安 ({r.baselineFormat} × {K})", $"Reference ({r.baselineFormat} × {K})"),
                        SVCLoc.T("元画像をそのまま圧縮した場合。画像 + Sprite などの推定", "Each original simply compressed: images + sprites etc. (estimated)")),
                    new GUIContent($"{r.BaselineTotal:N0} B"));
                EditorGUILayout.LabelField(SVCLoc.T("容量比", "Size ratio"), $"{r.SizeRatio * 100:F1} %", EditorStyles.boldLabel);
                DrawSizeComparison(r, K);
            }

            DrawCostEstimate(data);

            if (r.measured)
            {
                EditorGUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(SVCLoc.T("色違い", "Variant"), EditorStyles.miniBoldLabel, GUILayout.MinWidth(80));
                    GUILayout.Label(new GUIContent("PSNR", SVCLoc.T("全体の PSNR", "Overall PSNR")), EditorStyles.miniBoldLabel, GUILayout.Width(64));
                    GUILayout.Label(new GUIContent(SVCLoc.T("区画の中央値", "Cell median"),
                        SVCLoc.T("元画像を 6 × 6 の区画に分けて区画ごとに測った PSNR の中央値 (画素がほとんど無い区画は除く)",
                            "Median PSNR over a 6 × 6 grid of cells of the original (cells with hardly any pixels are skipped)")),
                        EditorStyles.miniBoldLabel, GUILayout.Width(80));
                    if (r.baselineMeasured)
                    {
                        GUILayout.Label(r.baselineFormat, EditorStyles.miniBoldLabel, GUILayout.Width(64));
                        GUILayout.Label(new GUIContent(SVCLoc.T("差", "Diff"), SVCLoc.T("全体の PSNR の差 (このセット − 目安)", "Difference of the overall PSNR (this set − reference)")),
                            EditorStyles.miniBoldLabel, GUILayout.Width(46));
                        GUILayout.Label(new GUIContent(SVCLoc.T("区画の差", "Cell diff"),
                            SVCLoc.T("区画ごとに PSNR の差 (このセット − 目安) をとった中央値", "Median of the per-cell PSNR difference (this set − reference)")),
                            EditorStyles.miniBoldLabel, GUILayout.Width(56));
                        GUILayout.Label(new GUIContent(SVCLoc.T("目安を下回る", "Below ref."),
                            SVCLoc.T("目安の画質を下回る区画のおおよその割合 (6 × 6 の区画のうち)。0 % なら、どの区画も目安以上です",
                                "Rough share of cells (out of a 6 × 6 grid) whose quality is below the reference. 0 % means every cell is at least as good")),
                            EditorStyles.miniBoldLabel, GUILayout.Width(76));
                    }
                }

                // 差がいちばん小さい色違いを太字に。プラスは青、マイナスは赤
                int worst = -1;
                float worstDiff = float.MaxValue;
                if (r.baselineMeasured)
                    for (int k = 0; k < K; k++)
                    {
                        float d = (k < r.psnr.Length ? r.psnr[k] : float.NaN) - (k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN);
                        if (!float.IsNaN(d) && d < worstDiff)
                        {
                            worstDiff = d;
                            worst = k;
                        }
                    }

                for (int k = 0; k < K; k++)
                {
                    float a = k < r.psnr.Length ? r.psnr[k] : float.NaN;
                    float b = r.baselineMeasured && k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        float At(float[] v) => v != null && k < v.Length ? v[k] : float.NaN;
                        string F(float v, string fmt) => float.IsNaN(v) ? "-" : v.ToString(fmt);
                        GUIStyle Signed(float d, bool bold)
                        {
                            var st = new GUIStyle(bold ? EditorStyles.boldLabel : EditorStyles.label);
                            if (!float.IsNaN(d))
                                st.normal.textColor = d >= 0
                                    ? (EditorGUIUtility.isProSkin ? new Color(0.45f, 0.7f, 1f) : new Color(0.1f, 0.3f, 0.85f))
                                    : (EditorGUIUtility.isProSkin ? new Color(1f, 0.45f, 0.45f) : new Color(0.8f, 0.1f, 0.1f));
                            return st;
                        }

                        GUILayout.Label(data.variantNames[k], GUILayout.MinWidth(80));
                        GUILayout.Label($"{a:F2} dB", GUILayout.Width(64));
                        GUILayout.Label(F(At(r.psnrCellMedian), "F1"), GUILayout.Width(80));
                        if (r.baselineMeasured)
                        {
                            GUILayout.Label($"{b:F2} dB", GUILayout.Width(64));
                            float d = a - b;
                            GUILayout.Label($"{d:+0.00;-0.00}", Signed(d, k == worst), GUILayout.Width(46));
                            float dm = At(r.diffCellMedian), below = At(r.cellsBelowBaseline);
                            GUILayout.Label(F(dm, "+0.0;-0.0"), Signed(dm, false), GUILayout.Width(56));
                            // ざっくり (5 % 刻み)
                            string bs = float.IsNaN(below) ? "-" : below <= 0 ? "0 %" : $"約 {Mathf.Max(5, Mathf.Round(below * 20) * 5):0} %";
                            if (!SVCLoc.IsJapanese) bs = bs.Replace("約 ", "~");
                            GUILayout.Label(bs, Signed(float.IsNaN(below) ? float.NaN : below > 0 ? -1 : 1, false), GUILayout.Width(76));
                        }
                    }
                }

                EditorGUILayout.HelpBox(SVCLoc.T(
                    "PSNR は「元画像とどれくらい同じか」を表す数字で、大きいほど元画像に近いです (30 dB 以上でほぼ見分けがつかない程度)。黒・灰・白の背景に重ねた結果の平均です。",
                    "PSNR tells how close the result is to the original; higher is closer (above ~30 dB is hard to tell apart). Averaged over black, gray and white backgrounds."),
                    MessageType.None);
            }
            else
            {
                EditorGUILayout.HelpBox(SVCTexts.NoReport.Text, MessageType.None);
            }

            if (!string.IsNullOrEmpty(r.alignment))
                EditorGUILayout.LabelField(SVCLoc.T("位置ズレ", "Alignment"), r.alignment, EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(r.mirror))
                EditorGUILayout.LabelField(SVCLoc.T("線対称", "Mirror"), r.mirror, EditorStyles.wordWrappedMiniLabel);

            if (r.autoTune != null && r.autoTune.Length > 0)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField(SVCLoc.T("自動調整で試した設定 (★ = 採用)", "Settings tried by auto-tune (★ = chosen)"), EditorStyles.miniBoldLabel);
                foreach (var line in r.autoTune) EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
            }

            if (!string.IsNullOrEmpty(r.notes)) EditorGUILayout.HelpBox(r.notes, MessageType.Warning);
            EditorGUILayout.LabelField(SVCLoc.T("ビルド", "Built"), $"{data.buildTime}  ({r.buildSeconds:F1}s, v{data.builderVersion})", EditorStyles.miniLabel);
        }

        /// <summary>
        /// Unity 標準 (Sprite-Unlit-Default のマテリアル + 元画像を目安の形式で圧縮した Sprite、Tight メッシュ) で
        /// SpriteRenderer を描く場合と比べた、メモリと描画の負荷の見積もり。
        /// </summary>
        /// <summary>配布時 (圧縮後の目安) と実行時のメモリを、目安と並べて出す。</summary>
        static void DrawSizeComparison(SpriteVariantReport r, int K)
        {
            if (r.DistributionTotal <= 0 || r.BaselineRuntimeTotal <= 0) return;
            EditorGUILayout.Space(2);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(" ", GUILayout.Width(EditorGUIUtility.labelWidth - 4));
                GUILayout.Label(SVCLoc.T("このセット", "This set"), EditorStyles.miniBoldLabel, GUILayout.Width(90));
                GUILayout.Label(SVCLoc.T("目安", "Reference"), EditorStyles.miniBoldLabel, GUILayout.Width(90));
                GUILayout.Label(SVCLoc.T("比", "Ratio"), EditorStyles.miniBoldLabel, GUILayout.Width(60));
            }

            void Line(string ja, string en, string tipJa, string tipEn, long ours, long baseline)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T(ja, en), SVCLoc.T(tipJa, tipEn)), GUILayout.Width(EditorGUIUtility.labelWidth - 4));
                    GUILayout.Label($"{ours / 1024.0:N1} KB", GUILayout.Width(90));
                    GUILayout.Label($"{baseline / 1024.0:N1} KB", GUILayout.Width(90));
                    GUILayout.Label($"{ours * 100.0 / Math.Max(1, baseline):F1} %", EditorStyles.boldLabel, GUILayout.Width(60));
                }
            }

            Line("配布時 (圧縮後の目安)", "Distribution (compressed, est.)",
                "アプリ・アセットバンドルに入れて圧縮したときの大きさの目安を、元画像全部と比べます。画像はゲームに入る生データを実際に Deflate で圧縮して測り、画像以外は約 3 割とみなします (Unity のビルドの LZ4 だと少し大きめになります)。ASTC などの圧縮形式はほとんど縮まず、パレット (非圧縮) はよく縮みます。",
                "Estimated size once packed and compressed in the app or an asset bundle. Images are measured by actually Deflate-compressing the data that goes into the game; non-image data is taken as about 30% (Unity's LZ4 build compression is a little larger). Compressed formats such as ASTC barely shrink; palettes (uncompressed) shrink well.",
                r.DistributionTotal, r.BaselineDistributionTotal);
            Line("実行時のメモリ (1 枚表示)", "Runtime memory (one shown)",
                "1 枚を表示するために読み込んだときのメモリを、元画像 1 枚 (平均) の Sprite と比べます。このセットは 1 色だけ使うときも全部の色違いのパレット・差分タイルを読み込みます。画像は GPU 上の大きさ (読み書き不可なので CPU 側にコピーは残りません)。マテリアル・Sprite などはエディタで測った値からの推定です。",
                "Memory loaded to show one image, compared with one source sprite (average). This set loads every variant's palettes and tiles even when only one is used. Images count their GPU size (they are not readable, so no CPU copy remains). Materials, sprites and the like are estimated from values measured in the editor.",
                r.RuntimeTotal, r.BaselineRuntimeTotal / K);
        }

        public static void DrawCostEstimate(SvcSetData data)
        {
            var r = data.report;
            int K = Math.Max(1, data.VariantCount);
            if (r.BaselineTotal <= 0) return;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("Unity 標準の Sprite と比べた負荷 (見積もり)", "Cost vs. a standard Unity sprite (estimate)"),
                SVCLoc.T("比べる相手: 元画像を目安の形式で圧縮した Sprite (Tight メッシュ) を、Unity 標準の Sprite 用マテリアル (Sprite-Unlit-Default) で SpriteRenderer に描く場合。",
                    "Compared with: each source compressed in the reference format as a Sprite (Tight mesh), drawn by a SpriteRenderer with Unity's standard sprite material (Sprite-Unlit-Default).")),
                EditorStyles.miniBoldLabel);

            void Row(string ja, string en, string tipJa, string tipEn, string value) =>
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T(ja, en), SVCLoc.T(tipJa, tipEn)), new GUIContent(value));

            // メモリ (テクスチャ + マテリアルなど)。セットは色違いを全部まとめて読み込む
            // 1 画素あたりのテクスチャ読み込み: 標準 = バイリニア 1 回。
            // こちら = インデックス 4 (Load) + パレット 4、差分タイルがあれば対応表 4 + タイルのある所だけタイル 4
            float tileFrac = 0f;
            if (r.overlayTiles > 0 && data.indexWidth > 0)
                tileFrac = Mathf.Clamp01(r.overlayTiles * (float)data.overlayTileSize * data.overlayTileSize
                                         / ((float)data.indexWidth * data.indexHeight * Math.Max(1, data.ViewCount)));
            int taps = data.settings != null && data.settings.filterMode == FilterMode.Point ? 1 : 4; // Point なら 1 テクセルだけ
            float reads = taps * (1 + (data.plain ? 0 : 1) + (r.overlayTiles > 0 ? 1 + tileFrac : 0));
            Row("1 画素の読み込み", "Reads per pixel",
                "1 画素を描くのに読むテクスチャの回数 (標準はバイリニア 1 回)。インデックス 4 回 + パレット 4 回、差分タイルがあれば対応表 4 回 + タイルのある所だけタイル 4 回 (フィルターモード Point ならそれぞれ 1 回)。計算 (補間・分岐) もそのぶん増えます。",
                "Texture reads to draw one pixel (standard: one bilinear sample). Index 4 + palette 4; with difference tiles, map 4 + tile 4 only where a tile exists. Arithmetic grows similarly.",
                $"×{reads:0.#}");

            // 描く画素数: 標準は元画像の Sprite を Unity の Tight メッシュで描いたときの画素数 (1 枚の平均)
            double stdPixels = r.baselineDrawPixels > 0 ? r.baselineDrawPixels : Math.Max(1, r.opaquePixels) * 1.15;
            double pix = r.drawPixels > 0 ? r.drawPixels : (double)r.indexRect.width * r.indexRect.height;
            Row("描く画素数", "Pixels drawn",
                "メッシュが覆う画素数の比。標準は元画像の Sprite を Unity が作った Tight メッシュで描いたときの画素数 (1 枚の平均。メッシュの三角形の面積から計算)。このセットはブロックの四角形で描くので、透明な部分も少し描きます。線対称では反転側も描きます。",
                "Ratio of pixels covered by the mesh. The standard is the source sprite drawn with the Tight mesh Unity made (average per image, from the triangle areas). This set draws one quad per block, so some transparent area is drawn too. With mirroring, the flipped side is drawn as well.",
                $"×{pix / stdPixels:0.00}  ({pix:N0} / {stdPixels:N0} px)");
            Row("GPU の描画負荷", "GPU drawing cost",
                "上の 2 つの積 (テクスチャの読み込みが負荷の中心とみなした目安)。画面に占める割合が小さければ、全体への影響は小さいです。",
                "Product of the two above (assuming texture reads dominate). If the sprite covers little of the screen, the overall impact is small.",
                $"×{reads * pix / stdPixels:0.0}");

            int renderers = data.IsMirrored ? 2 : 1;
            int verts = 4 * (DicedSprite.QuadCount(data, false) + (data.IsMirrored ? DicedSprite.QuadCount(data, data.IsMirrored && DicedSprite.NeedsMirrorClip(data)) : 0));
            Row("Renderer・頂点", "Renderers / vertices",
                "1 つ表示するのに使う SpriteRenderer の数と頂点数。線対称では反転側の SpriteRenderer (隠れた子) が増えます。シェーダーはどのセット・色違いでも同じなので、SRP Batcher で SetPass Call は増えにくいです。",
                "SpriteRenderers and vertices per displayed object. Mirroring adds a hidden child SpriteRenderer for the flipped side. The shader is the same for every set and variant, so the SRP Batcher keeps SetPass calls low.",
                SVCLoc.T($"×{renderers}  (頂点 {verts})", $"×{renderers}  ({verts} vertices)"));
        }

        /// <summary>uGUI のプレビュー: Canvas (Screen Space - Overlay) に、全部の色違いを Image で横に並べる。</summary>
        public static void CreateUiPreview(SpriteVariantSet set)
        {
            if (set == null || set.sprite == null) return;
            var root = new GameObject(set.name + " UI Preview", typeof(RectTransform), typeof(Canvas), typeof(UnityEngine.UI.CanvasScaler));
            Undo.RegisterCreatedObjectUndo(root, "Create Sprite Variant UI Preview");
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
            var scaler = root.GetComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            // 大きさは Sprite の元の大きさ (ピクセル)。全部が画面に収まるように縮める
            var size = set.sprite.rect.size / Mathf.Max(1e-3f, set.sprite.pixelsPerUnit) * 100f;
            float step = size.x * (set.MirrorFlipX ? 2f : 1f) * 1.05f;
            float fit = Mathf.Min(1f, 1800f / Mathf.Max(1f, step * set.VariantCount), 900f / Mathf.Max(1f, size.y * (set.MirrorFlipY ? 2f : 1f)));
            for (int k = 0; k < set.VariantCount; k++)
            {
                var go = new GameObject(set.variantNames[k], typeof(RectTransform), typeof(UnityEngine.UI.Image));
                go.transform.SetParent(root.transform, false);
                var rt = (RectTransform)go.transform;
                rt.sizeDelta = size * fit;
                rt.pivot = set.sprite.pivot / set.sprite.rect.size;
                rt.anchoredPosition = new Vector2((k - (set.VariantCount - 1) * 0.5f) * step * fit, 0);
                var sv = go.AddComponent<SpriteVariantImage>();
                sv.VariantSet = set;
                sv.Variant = k;
            }

            Selection.activeGameObject = root;
        }

        public static void CreatePreview(SpriteVariantSet set)
        {
            if (set == null || set.sprite == null) return;
            var root = new GameObject(set.name + " Preview");
            Undo.RegisterCreatedObjectUndo(root, "Create Sprite Variant Preview");
            // 線対称のセットは反転側も合わせて約 2 倍の幅になるので、間隔も 2 倍にする
            float width = set.sprite.bounds.size.x * (set.MirrorFlipX ? 2f : 1f) * 1.05f;
            for (int k = 0; k < set.VariantCount; k++)
            {
                var go = new GameObject(set.variantNames[k], typeof(SpriteRenderer));
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = new Vector3((k - (set.VariantCount - 1) * 0.5f) * width, 0, 0);
                var sv = go.AddComponent<SpriteVariantRenderer>();
                sv.VariantSet = set;
                sv.Variant = k;
            }

            Selection.activeGameObject = root;
        }
    }
}
