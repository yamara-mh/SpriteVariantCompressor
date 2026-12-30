using System;
using System.Collections.Generic;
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
        SVCSetPanel _panel;

        static int Tab
        {
            get => EditorPrefs.GetInt("SpriteVariantCompressor.InspectorTab", 0);
            set => EditorPrefs.SetInt("SpriteVariantCompressor.InspectorTab", value);
        }

        public override void OnInspectorGUI()
        {
            var importer = (SpriteVariantSetImporter)target;
            string path = importer.assetPath;
            var data = SvcSetFile.ReadCached(path);
            _panel ??= new SVCSetPanel(path, Repaint);
            // 「既定値に戻す」は設定を出しているときだけ、「詳しいヒント」の行の左に
            SVCLoc.LanguagePopup(data != null && (!data.IsBuilt || Tab == 0) ? () => _panel.DrawResetButton(data) : (Action)null);
            if (data == null)
            {
                EditorGUILayout.HelpBox(SVCLoc.T(".svcset を読み込めませんでした。", "Could not read the .svcset file."), MessageType.Error);
                return;
            }

            _panel.DrawBuildBar(data, !data.IsBuilt || Tab == 0);
            if (data.IsBuilt)
            {
                EditorGUILayout.Space(2);
                int tab = SVCTabs.Draw(Tab, 30,
                    new SVCTabs.Item("✎ " + SVCTexts.InspectorTabs.Text, null, SVCLoc.T("設定を変えて作り直す", "Change settings and rebuild"), SVCTabs.Settings),
                    new SVCTabs.Item("▦ " + SVCTexts.InspectorResult.Text, null, SVCLoc.T("できたものの容量・画質・区画のマップを見る", "Size, quality and the area map of the result"), SVCTabs.Result));
                if (tab != Tab)
                {
                    Tab = tab;
                    GUI.FocusControl(null);
                    GUIUtility.ExitGUI();
                }
            }

            if (!data.IsBuilt || Tab == 0)
            {
                _panel.Draw(data);
                return;
            }

            var set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(path);
            DrawSceneButtons(path, set, data);

            if (set != null && set.uiMaterial != null && GUILayout.Button(SVCTexts.PreviewUi, GUILayout.Height(EditorGUIUtility.singleLineHeight * 2)))
                SVCInspectorGUI.CreateUiPreview(set);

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
            SVCInspectorGUI.DrawSources(data.InputGuids, data.InputPaths, data.HasParts ? data.InputPaths.Select(Path.GetFileNameWithoutExtension).ToArray() : data.variantNames);
            if (data.HasParts)
                EditorGUILayout.LabelField(SVCLoc.T($"サブアセット {data.parts.Length}: ", $"{data.parts.Length} sub-assets: ") + string.Join(", ", data.parts.Select(p => p.name)), EditorStyles.wordWrappedMiniLabel);
            if (data.HasParts && data.partMissing != null && data.partMissing.Length > 0)
                EditorGUILayout.LabelField(SVCLoc.T("画像が無く、ほかの色違いの絵を使った箇所: ", "No image (another variant's is used): ") + string.Join(", ", data.partMissing), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();
            _panel.DrawDiffTour(data);
            EditorGUILayout.Space();
            SVCInspectorGUI.DrawReport(data);
        }

        static GUIStyle s_wrapButton;

        /// <summary>シーンに並べる 2 つと、手直し画像のインポート。すぐ上のタブ (2 列) と押し間違えないように、同じ幅の 3 列にする。</summary>
        static void DrawSceneButtons(string path, SpriteVariantSet set, SvcSetData data)
        {
            const float Gap = 4;
            s_wrapButton ??= new GUIStyle(GUI.skin.button) { wordWrap = true, padding = new RectOffset(2, 2, 2, 2) }; // 狭いときは 2 行に折り返す
            EditorGUILayout.Space(8); // タブから離す
            var row = GUILayoutUtility.GetRect(60, 10000, EditorGUIUtility.singleLineHeight * 2, EditorGUIUtility.singleLineHeight * 2);
            float w = (row.width - Gap * 2) / 3;
            bool Button(int column, LocText text, bool enabled)
            {
                using (new EditorGUI.DisabledScope(!enabled))
                    return GUI.Button(new Rect(row.x + column * (w + Gap), row.y, w, row.height), text, s_wrapButton);
            }

            if (Button(0, SVCTexts.Preview, set != null)) SVCInspectorGUI.CreatePreview(set);
            // 窓を出すことがあるものは、描き終わってから
            if (Button(1, SVCTexts.PlaceOriginals, set != null)) EditorApplication.delayCall += () => SVCInspectorGUI.CreateOriginals(set);
            if (Button(2, SVCTexts.ImportRetouched, SpriteVariantBuilder.CanImportRetouched(data))) EditorApplication.delayCall += () => ImportRetouched(path);
        }

        static void ImportRetouched(string path)
        {
            string dir = SpriteVariantBuilder.RetouchedFolder(path);
            if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.png").Any() &&
                !EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("前にインポートした手直し画像を上書きします:\n", "This overwrites the retouched images imported before:\n") + dir,
                    SVCLoc.T("上書きする", "Overwrite"), SVCLoc.T("やめる", "Cancel"))) return;
            try
            {
                var made = SpriteVariantBuilder.ImportRetouched(path);
                EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(made[0])); // 選ぶとこのインスペクタが閉じるので、場所だけ示す
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("手直し画像をインポートできませんでした:\n", "Could not import the retouched images:\n") + e.Message, "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>Physics Shape・ピボットを編集用の画像で直す。</summary>
        static void DrawEditImage(string path, SvcSetData data)
        {
            EditorGUILayout.Space(2);
            if (data.HasParts)
            {
                EditorGUILayout.LabelField(SVCTexts.EditImage, new GUIContent(SVCLoc.T("複数の Sprite を入れたセットでは使えません", "not available for sets with several sprites")));
                return;
            }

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
            using (new EditorGUI.DisabledScope(imported)) // .svcset から作られたものは読み取り専用 (下の設定でビルドすると変わる)
            {
                Field("sprite", SVCTexts.SetSprite);
                if (((SpriteVariantSet)target).SpriteCount > 1) Field("sprites", SVCTexts.SetSprites);
                Field("palette", SVCTexts.SetPalette);
                Field("gridSize", SVCTexts.SetGridSize);
                Field("variantNames", SVCTexts.SetVariantNames);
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

    /// <summary>インスペクタの表示 (品質レポート・区画のマップなど)。</summary>
    public static class SVCInspectorGUI
    {
        const int FoldMany = 6; // 色違いがこれより多いセットでは、一度も開け閉めしていない見出しを畳んでおく

        /// <summary>色違いの数だけ長くなる項目の見出し。クリックで開け閉めし、状態を (どのセットでも同じに) 覚える。</summary>
        static bool Fold(string key, GUIContent title, int count)
        {
            key = "SpriteVariantCompressor.Open." + key;
            bool open = EditorPrefs.HasKey(key) ? EditorPrefs.GetBool(key) : count <= FoldMany;
            bool now = EditorGUILayout.Foldout(open, title, true);
            if (now != open) EditorPrefs.SetBool(key, now);
            return now;
        }

        /// <summary>元画像の一覧。参照は持たず GUID から引く。クリックで Project ウィンドウに場所を示し、ダブルクリックで選択。</summary>
        public static void DrawSources(string[] guids, string[] paths, string[] variantNames)
        {
            int n = guids?.Length ?? 0;
            if (!Fold("sources", new GUIContent($"{SVCTexts.SourceImages.Text} ({n})", SVCTexts.SourceImages.Content.tooltip), n)) return;
            EditorGUI.indentLevel++;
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

        // 区画のマップ: 表示する種類 (縮小・拡大・共有元・共有先・目安を下回る・色違い特有) と、黒い点線
        static readonly bool[] MapShow = { true, true, true, true, true, true };
        static bool _mapDots;
        static float _mapZoom = 1f;
        static int _mapView; // 0 = 元画像、1 = 描画結果、2 = 元画像との差 (1・2 は開いたときに作る)

        static bool _mapSmooth; // 拡大した画像をなめらかに (バイリニアで) 表示する

        static readonly Color[] MapColors =
        {
            new Color(1f, 0.15f, 0.15f), // 縮小記録した箇所
            new Color(0.2f, 0.45f, 1f), // 拡大記録した箇所
            new Color(0.1f, 0.85f, 0.2f), // 共有元
            new Color(1f, 0.9f, 0.1f), // 共有先
            new Color(1f, 0f, 1f), // 目安を下回っている箇所 (#FF00FF)
            Color.white, // 色違い特有のブロック
        };

        static readonly LocText[] MapNames =
        {
            new LocText("縮小", "Shrunk", "縮小記録した箇所 (赤)", "Areas stored shrunk (red)"),
            new LocText("拡大", "Magnified", "拡大記録した箇所 (青)", "Areas stored magnified (blue)"),
            new LocText("共有元", "Source", "ブロックの共有元 (緑)。カーソルを合わせると共有先に線を引きます", "Shared-block sources (green). Hover to draw lines to where they are reused"),
            new LocText("共有先", "Reuse", "ブロックの共有先 (黄)。カーソルを合わせると共有元に線を引きます", "Reused blocks (yellow). Hover to draw a line to the source"),
            new LocText("目安未満", "Below ref.", "目安の画質を下回っている区画 (6 × 6。紫 #FF00FF)", "6 × 6 areas below the reference quality (purple #FF00FF)"),
            new LocText("色違い特有", "Per-variant", "その色違いだけのブロック (白)。ほかの色違いは同じ箇所に共通のブロックを使うか、共通のブロックの代わりに共有します。色違い特有のブロックは共有・縮小・拡大をしません",
                "Blocks used only by that variant (white). The other variants use a common block at the same place, or share another block instead. Per-variant blocks aren't shared, shrunk or magnified"),
        };

        static GUIContent MapTitle => new GUIContent(SVCLoc.T("区画のマップ", "Area map"),
                    SVCLoc.T("色違いの元画像に、縮小・拡大・共有・目安を下回る箇所を枠で示します。共有元・共有先にカーソルを合わせると、対応するブロックに線を引きます。画像をクリックすると、元画像 → 描画結果 → 元画像との差 の順に切り替えます。描画結果は、.svcset のインデックス (圧縮済み) ・パレットから、シェーダーと同じ計算で等倍に描いたもの (バイリニア・縮小記録の引き伸ばし・パレットの位置の丸めなどを含む。保存せず、表示するときに作る) で、どれも同じ表示のしかた (画素をそのまま、または「なめらか」) で並べるので、加工・設定の違いだけを見比べられます。差は、元画像との色の差を 4 倍にして赤で示します (灰色の背景に重ねた見た目の差)。",
                        "Frames on each variant's source image show shrunk, magnified, shared and below-reference areas. Hover over a shared block to draw lines to its counterparts. Click an image to cycle original → rendered → difference. Rendered is drawn at 1:1 with the shader's math (bilinear, stretching shrunk areas, palette snapping, etc.), and all views are shown the same way (raw pixels or \"Smooth\"), so only the processing and settings differ. Difference shows the color difference from the original ×4 in red (as composited over gray)."));

        /// <summary>区画のマップだけを描く (ビルド前の予測用)。</summary>
        public static void DrawAreaMap(SvcSetData data) => DrawBelowCells(data);

        /// <summary>なめらかな所の境目の線の割合と、上限を超えたときの直し方。</summary>
        static void DrawEnlarged(SpriteVariantReport r)
        {
            if (r.psnrEnlarged == null || r.psnrEnlarged.Length == 0) return;
            bool hasBase = r.baselinePsnrEnlarged != null && r.baselinePsnrEnlarged.Length == r.psnrEnlarged.Length;
            EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("2 倍表示の画質", "Quality at 2x"),
                    SVCLoc.T("2 倍に拡大して表示したときの画質 (色違いごと)。元画像 (手直しがあれば当てたもの) を waifu2x で 2 倍にした絵を正しいものとして比べます。かっこの中は目安との差",
                        "Quality when shown at 2x (per variant), compared with the original (with retouches applied) enlarged 2x by waifu2x. In parentheses: difference from the reference")),
                new GUIContent(string.Join(" / ", r.psnrEnlarged.Select((v, k) => $"{v:F2} dB" + (hasBase ? $" ({v - r.baselinePsnrEnlarged[k]:+0.00;-0.00})" : "")))));
        }

        static void DrawBands(SvcSetData data, SpriteVariantReport r, bool values)
        {
            if (r.bandRatio == null || r.bandRatio.Length == 0) return;
            float worst = Mathf.Max(r.bandRatio);
            float limit = SpriteVariantAutoTuner.BandLimitFor(r.baselineBandRatio != null && r.baselineBandRatio.Length > 0 ? Mathf.Max(r.baselineBandRatio) : 0f);
            if (values)
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("グラデーションの境目線", "Lines in gradients"),
                    SVCLoc.T("元画像がなめらかな箇所のうち、描画結果だけに ΔE 3 を超える段差のある画素の割合 (色違いごと)",
                        "Share of smooth pixels of the original where only the result has a step above ΔE 3 (per variant)")),
                new GUIContent(string.Join(" / ", r.bandRatio.Select(v => $"{v * 100:0.00} %")) + SVCLoc.T($"  (上限の目安 {limit * 100:0.0} %)", $"  (suggested limit {limit * 100:0.0} %)")));
            if (worst > limit)
                // 共有と色違いなしにはパレットがないので、効く設定だけを勧める
                EditorGUILayout.HelpBox(
                    data.IsShared && data.IsAddOn ? SVCLoc.T(
                        "なめらかなグラデーションに境目の線が出ています。「カラーシフト区画の間隔」を小さくするか、この画像をベースのセットに加えて作り直してください。",
                        "Smooth gradients show visible lines. Lower the color shift grid spacing, or add this image to the base set and rebuild it.")
                    : data.IsShared ? SVCLoc.T(
                        "なめらかなグラデーションに境目の線が出ています。「カラーシフトの許容誤差」を下げる・「単純な箇所を縮小記録」をオフ、の順に試してください (どちらも容量は増えます)。",
                        "Smooth gradients show visible lines. Try in this order: a lower color shift tolerance, shrinking simple areas off (both make the data larger).")
                    : data.plain ? SVCLoc.T(
                        "なめらかなグラデーションに境目の線が出ています。「単純な箇所を縮小記録」をオフ・「RDO (LZ4 向け)」を下げる、の順に試してください (どちらも容量は増えます)。",
                        "Smooth gradients show visible lines. Try in this order: shrinking simple areas off, a lower RDO (both make the data larger).")
                    : SVCLoc.T(
                        "なめらかなグラデーションに境目の線が出ています。「自動調整」をオンにすると、線が減るように設定を直します。手で直すなら、「パレットの圧縮」を細かく・「パレットの位置を丸める」をオフ・「画像の最適加工」を弱める・「パレットの大きさ」を上げる、の順に試してください。",
                        "Smooth gradients show visible lines. Auto-tune adjusts the settings to reduce them. By hand, try in this order: finer palette compression, palette snapping off, less image optimization, a larger palette."), MessageType.Warning);
        }

        /// <summary>
        /// 色違いの元画像を並べ、縮小 (赤)・拡大 (青)・共有元 (緑)・共有先 (黄)・目安を下回る区画 (紫) を枠で示す。
        /// 共有元・共有先にカーソルを合わせると、対応するブロックへ線を引く。画像をクリックすると、元画像・描画結果・差を切り替える。
        /// </summary>
        static void DrawBelowCells(SvcSetData data, bool title = true)
        {
            var r = data.report;
            const int N = 6;
            int K = data.VariantCount;
            if (data.sourcePaths == null || K == 0) return;
            const int S = 7;
            var rects = data.diceRects ?? data.meshRects ?? Array.Empty<int>();
            int R = rects.Length / S;
            bool cells = r.baselineMeasured && r.cellDiff != null && r.cellDiff.Length >= K * N * N;

            // 区間の種類と、共有先 → 共有元 (共有元は、共有先が指す部分だけを枠で示す)
            var kind = new int[R]; // ビット: 1 縮小, 2 拡大, 4 共有元, 8 共有先
            var srcOf = new int[R];
            var srcArea = new RectInt[R]; // 共有先 i が指す、共有元の作業用の画像での範囲
            for (int i = 0; i < R; i++)
            {
                srcOf[i] = -1;
                int t = rects[i * S + 6];
                // 共有先でも、縮小・拡大した区間を指すなら (大きさの印がある)、縮小・拡大の枠も付ける
                if ((t & 8) != 0) kind[i] |= 8;
                if ((t & 0x0FFFFFF0) == 0) continue;
                int tw = ((t >> 4) & 0xFFF) is int a1 && a1 != 0 ? a1 : rects[i * S + 2];
                int th = ((t >> 16) & 0xFFF) is int a2 && a2 != 0 ? a2 : rects[i * S + 3];
                long ta = (long)tw * th, pa = (long)rects[i * S + 2] * rects[i * S + 3];
                if (ta < pa) kind[i] |= 1;
                else if (ta > pa) kind[i] |= 2;
            }

            for (int i = 0; i < R; i++)
            {
                if ((kind[i] & 8) == 0) continue;
                int ax = rects[i * S + 4], ay = rects[i * S + 5];
                for (int j = 0; j < R; j++)
                {
                    if ((kind[j] & 8) != 0) continue;
                    int o = j * S;
                    int tw = ((rects[o + 6] >> 4) & 0xFFF) is int a1 && a1 != 0 ? a1 : rects[o + 2];
                    int th = ((rects[o + 6] >> 16) & 0xFFF) is int a2 && a2 != 0 ? a2 : rects[o + 3];
                    if (ax >= rects[o + 4] && ax < rects[o + 4] + tw && ay >= rects[o + 5] && ay < rects[o + 5] + th)
                    {
                        srcOf[i] = j;
                        kind[j] |= 4;
                        // 共有先の大きさ (90° 回すなら縦横を入れ替え)。元が拡大した区間なら、テクセルの位置を画素に戻す
                        int dw = rects[i * S + 2], dh = rects[i * S + 3];
                        if ((rects[i * S + 6] & 1) != 0) (dw, dh) = (dh, dw);
                        srcArea[i] = new RectInt(rects[o] + (ax - rects[o + 4]) * rects[o + 2] / tw, rects[o + 1] + (ay - rects[o + 5]) * rects[o + 3] / th, dw, dh);
                        break;
                    }
                }
            }

            EditorGUILayout.Space(4);
            if (title) EditorGUILayout.LabelField(MapTitle, EditorStyles.miniBoldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                _mapDots = GUILayout.Toggle(_mapDots, new GUIContent(SVCLoc.T("点線", "Dotted"), SVCLoc.T("枠の外側に黒い点線を付けます (枠が絵の色と同化して見えないとき)", "Adds a black dotted outline around frames (when frames blend into the picture)")), GUILayout.ExpandWidth(false));
                GUILayout.Space(8);
                GUILayout.Label(new GUIContent(SVCLoc.T("拡大", "Zoom"), SVCLoc.T("画像の表示の大きさ (幅に合わせた大きさに対する倍率)", "Display size of the images (relative to fitting the width)")), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                _mapZoom = GUILayout.HorizontalSlider(_mapZoom, 0.25f, 4f, GUILayout.Width(90));
                GUILayout.Label($"{_mapZoom * 100:0}%", EditorStyles.miniLabel, GUILayout.Width(40));
                GUILayout.Space(8);
                _mapSmooth = GUILayout.Toggle(_mapSmooth, new GUIContent(SVCLoc.T("なめらか", "Smooth"), SVCLoc.T("どの画像も、拡大したときバイリニアでなめらかに表示します (オフなら画素をそのまま)", "Shows every view with bilinear smoothing when enlarged (off: raw pixels)")), GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                bool Listed(int c) => !(c == 4 && !cells) && !(c == 5 && (data.diceMasks == null || !data.diceMasks.Any(m => m != 0)));
                // 枠表示: 全部の種類の枠をまとめて表示・非表示
                bool all = Enumerable.Range(0, MapShow.Length).Where(Listed).All(c => MapShow[c]);
                bool allNew = GUILayout.Toggle(all, GUIContent.none, GUILayout.Width(14));
                GUILayout.Label(new GUIContent(SVCLoc.T("枠表示", "Frames"), SVCLoc.T("全部の種類の枠をまとめて表示・非表示にします", "Shows or hides all kinds of frames at once")), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                if (allNew != all)
                    for (int c = 0; c < MapShow.Length; c++)
                        if (Listed(c)) MapShow[c] = allNew;
                GUILayout.Space(10);
                for (int c = 0; c < MapShow.Length; c++)
                {
                    if (!Listed(c)) continue;
                    var st = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = MapColors[c] } };
                    MapShow[c] = GUILayout.Toggle(MapShow[c], GUIContent.none, GUILayout.Width(14));
                    GUILayout.Label(MapNames[c], st, GUILayout.ExpandWidth(false));
                    GUILayout.Space(6);
                }

                GUILayout.FlexibleSpace();
            }

            var win = EditorWindow.mouseOverWindow;
            if (win != null) win.wantsMouseMove = true;
            var ev = Event.current;
            if (ev.type == EventType.MouseMove && win != null) win.Repaint();
            float avail = Mathf.Max(64, SpriteVariantBuilderWindow.ViewWidth - 40);
            float fit = Mathf.Min(384, (avail - 4 * (Mathf.Clamp(Mathf.FloorToInt((avail + 4) / 160f), 1, K) - 1)) / Mathf.Clamp(Mathf.FloorToInt((avail + 4) / 160f), 1, K));
            float tw0 = Mathf.Max(32, fit * _mapZoom);
            int cols = Mathf.Clamp(Mathf.FloorToInt((avail + 4) / (tw0 + 4)), 1, K);
            // 描画結果は、表示するときだけ作る (作れないセットは切り替えの候補にしない)
            bool renderable = CanRender(data);
            // 描画結果は、表示の大きさに合わせた倍率 (1〜4) で描く (拡大して見たときのテクセルの間の補間も、シェーダーと同じ)
            int renderScale = _mapView == 1 ? Mathf.Clamp(Mathf.RoundToInt(tw0 * EditorGUIUtility.pixelsPerPoint / Mathf.Max(1, r.sourceWidth)), 1, 4) : 1;
            var rendered = renderable && (_mapView == 1 || _mapView == 2) ? RenderedTextures(data, renderScale) : null;
            bool ViewOk(int v) => v == 0 || renderable;
            if (!ViewOk(_mapView)) _mapView = 0;
            var ir = r.indexRect;
            int sw = Mathf.Max(1, r.sourceWidth), sh = Mathf.Max(1, r.sourceHeight);
            for (int row = 0; row * cols < K; row++)
            {
                float th = tw0 * sh / sw;
                var line = GUILayoutUtility.GetRect(avail, th + 16);
                for (int k = row * cols; k < Mathf.Min(K, (row + 1) * cols); k++)
                {
                    var rect = new Rect(line.x + (k - row * cols) * (tw0 + 4), line.y, tw0, th);
                    float epx = rect.width / sw, epy = rect.height / sh;
                    if (ev.type == EventType.MouseDown && ev.button == 0 && rect.Contains(ev.mousePosition) && renderable)
                    {
                        do _mapView = (_mapView + 1) % 3;
                        while (!ViewOk(_mapView));
                        ev.Use();
                        win?.Repaint();
                    }

                    if (ev.type != EventType.Repaint) continue;
                    // カーソルが画像の上にある間は描き直し続ける (線をカーソルに追従させる)
                    if (rect.Contains(ev.mousePosition)) win?.Repaint();
                    var raw = RetouchView.Source(data, k); // 手直しがあれば当てたもの (画質の計測と同じ手本)
                    var tex = _mapView == 1 && rendered != null && k < rendered.Length ? rendered[k]
                        : _mapView == 2 && rendered != null && k < rendered.Length ? DiffTexture(raw, rendered[k])
                        : raw;
                    if (tex != null)
                    {
                        tex.filterMode = _mapSmooth ? FilterMode.Bilinear : FilterMode.Point;
                        GUI.DrawTexture(rect, tex, ScaleMode.StretchToFill);
                    }
                    else EditorGUI.DrawRect(rect, new Color(0, 0, 0, 0.2f));
                    string viewName = _mapView switch
                    {
                        1 => SVCLoc.T(" (描画結果)", " (rendered)"),
                        2 => SVCLoc.T(" (元画像との差 ×4)", " (difference ×4)"),
                        _ => renderable ? data.settings?.retouch != null && data.settings.retouch.Count > 0 ? SVCLoc.T(" (手直し後の元画像)", " (retouched original)") : SVCLoc.T(" (元画像)", " (original)") : "",
                    };
                    GUI.Label(new Rect(rect.x, line.y + th, tw0, 16), (k < data.variantNames.Length ? data.variantNames[k] : $"#{k}") + viewName, EditorStyles.miniLabel);
                    float px = rect.width / sw, py = rect.height / sh;
                    // 作業用の画像の座標 (下から) → 画面
                    Rect ToGui(float x, float y, float w, float h) =>
                        new Rect(rect.x + (ir.x + x) * px, rect.yMax - (ir.y + y + h) * py, w * px, h * py);

                    long mask = 1L << k;
                    bool Visible(int i) => data.diceMasks == null || i >= data.diceMasks.Length || data.diceMasks[i] == 0 || (data.diceMasks[i] & mask) != 0;
                    int hover = -1;
                    (string text, Vector2 pos)? belowTip = null;
                    for (int c = 0; c < 4; c++)
                    {
                        if (!MapShow[c]) continue;
                        int bit = 1 << c;
                        for (int i = 0; i < R; i++)
                        {
                            if (c == 2)
                            {
                                // 共有元: 共有先が指す部分 (区間全体ではなく)
                                if ((kind[i] & 8) == 0 || srcOf[i] < 0 || !Visible(i)) continue;
                                var a = srcArea[i];
                                var gs = ToGui(a.x, a.y, a.width, a.height);
                                Frame(gs, MapColors[2], 1);
                                if (gs.Contains(ev.mousePosition)) hover = ~i; // 負 = 共有先 i の元にカーソル
                                continue;
                            }

                            if ((kind[i] & bit) == 0 || !Visible(i)) continue;
                            var g = ToGui(data.VisibleRect(i).x, data.VisibleRect(i).y, data.VisibleRect(i).width, data.VisibleRect(i).height);
                            Frame(g, MapColors[c], c >= 2 ? 1 : 0);
                            if (c == 3 && g.Contains(ev.mousePosition)) hover = i;
                        }
                    }

                    // 色違い特有のブロック (この色違いだけが描く)
                    if (MapShow[5] && data.diceMasks != null)
                        for (int i = 0; i < R && i < data.diceMasks.Length; i++)
                            if ((data.diceMasks[i] & mask) != 0 && data.IsVariantOnly(i))
                                Frame(ToGui(data.VisibleRect(i).x, data.VisibleRect(i).y, data.VisibleRect(i).width, data.VisibleRect(i).height), MapColors[5], 1);

                    if (cells && MapShow[4])
                        for (int c = 0; c < N * N; c++)
                        {
                            float d = r.cellDiff[k * N * N + c];
                            if (float.IsNaN(d) || d >= 0) continue;
                            int cx = c % N, cy = c / N; // cy は下から
                            var g = new Rect(rect.x + rect.width * cx / N, rect.yMax - rect.height * (cy + 1) / N, rect.width / N, rect.height / N);
                            // 下回るほど濃く (不透明度): 0〜1 dB 16〜63、1〜2 dB 64〜127、2〜3 dB 128〜191、3〜4 dB 192〜223、4〜6 dB 224〜239、
                            // 6〜7 dB 240〜247、7〜8 dB 248〜251、8〜9 dB 252〜254、9 dB〜 255 (区間の中は比例)
                            var col = MapColors[4];
                            col.a = BelowAlpha(-d) / 255f;
                            Frame(g, col, 2);
                            if (g.Contains(ev.mousePosition)) belowTip = (SVCLoc.T($"目安の画質より {-d:0.00} dB 低い", $"{-d:0.00} dB below the reference"), ev.mousePosition);
                        }

                    // 目安未満の枠にカーソル: どれだけ下回るか
                    if (belowTip.HasValue)
                    {
                        var tip = new GUIContent(belowTip.Value.text);
                        var size = EditorStyles.helpBox.CalcSize(tip);
                        var tr = new Rect(belowTip.Value.pos.x + 12, belowTip.Value.pos.y + 12, size.x + 4, size.y);
                        EditorGUI.DrawRect(tr, new Color(0, 0, 0, 0.8f));
                        GUI.Label(tr, tip, new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Color.white } });
                        if (win != null) win.Repaint();
                    }

                    // 共有の対応に線を引く
                    if (hover != -1)
                    {
                        Vector2 Center(int i) => ToGui(data.VisibleRect(i).x, data.VisibleRect(i).y, data.VisibleRect(i).width, data.VisibleRect(i).height).center;
                        Vector2 SrcCenter(int i) => ToGui(srcArea[i].x, srcArea[i].y, srcArea[i].width, srcArea[i].height).center;
                        Handles.BeginGUI();
                        if (hover >= 0)
                        {
                            // 共有先 → 共有元
                            Handles.color = MapColors[3];
                            if (srcOf[hover] >= 0) Handles.DrawAAPolyLine(3f, Center(hover), SrcCenter(hover));
                        }
                        else
                        {
                            // 共有元 → それを指す共有先すべて (同じ範囲を指すもの)
                            int h0 = ~hover;
                            Handles.color = MapColors[2];
                            for (int i = 0; i < R; i++)
                                if (srcOf[i] == srcOf[h0] && srcArea[i].Equals(srcArea[h0]) && Visible(i))
                                    Handles.DrawAAPolyLine(3f, SrcCenter(h0), Center(i));
                        }

                        Handles.EndGUI();
                    }
                }
            }

            // 切り替えられない表示があるときは理由を書く
            if (!renderable)
                EditorGUILayout.LabelField(SVCLoc.T("このセットは描画結果・差を作れません (追加の色違いのセットはベースのセットで見てください)。",
                    "Rendered and difference views aren't available for this set (for add-on variant sets, view the base set)."), EditorStyles.wordWrappedMiniLabel);

            RetouchView.Draw(data, _mapSmooth, () => RenderedTextures(data, 2));

            void Frame(Rect g, Color col, int inset)
            {
                g = new Rect(g.x + inset, g.y + inset, g.width - inset * 2, g.height - inset * 2);
                const float t = 1f;
                EditorGUI.DrawRect(new Rect(g.x, g.y, g.width, t), col);
                EditorGUI.DrawRect(new Rect(g.x, g.yMax - t, g.width, t), col);
                EditorGUI.DrawRect(new Rect(g.x, g.y, t, g.height), col);
                EditorGUI.DrawRect(new Rect(g.xMax - t, g.y, t, g.height), col);
                if (!_mapDots) return;
                // 外側に黒い点線 (2 px 間隔)
                Handles.BeginGUI();
                Handles.color = Color.black;
                Handles.DrawDottedLine(new Vector3(g.x - 1, g.y - 1), new Vector3(g.xMax + 1, g.y - 1), 2f);
                Handles.DrawDottedLine(new Vector3(g.x - 1, g.yMax + 1), new Vector3(g.xMax + 1, g.yMax + 1), 2f);
                Handles.DrawDottedLine(new Vector3(g.x - 1, g.y - 1), new Vector3(g.x - 1, g.yMax + 1), 2f);
                Handles.DrawDottedLine(new Vector3(g.xMax + 1, g.y - 1), new Vector3(g.xMax + 1, g.yMax + 1), 2f);
                Handles.EndGUI();
            }
        }

        static readonly Dictionary<string, (DateTime time, Texture2D tex)> RawCache = new Dictionary<string, (DateTime, Texture2D)>();

        /// <summary>
        /// 区画のマップに出す元画像: インポート設定 (圧縮・縮小・フィルター) を通さず、ファイルの画素そのままを補間なし (Point) で。
        /// 読めない形式 (PSD など) はインポートしたテクスチャ。
        /// </summary>
        /// <summary>品質レポートの画質の測り方の名前。</summary>
        internal static string MetricName(int m) => m == 0 ? "PSNR" : m == 3 ? "FLIP" : "SSIM";

        internal static Texture2D RawSource(string path)
        {
            if (string.IsNullOrEmpty(path) || path == SpriteVariantBuilder.SharedCanvasPath) return null;
            try
            {
                var t = SubAssets.WriteTime(path);
                if (RawCache.TryGetValue(path, out var e) && e.time == t && e.tex != null) return e.tex;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                if (SubAssets.IsComposite(path))
                {
                    var px = SubAssets.ReadComposite(path, out int cw, out int ch);
                    tex.Reinitialize(cw, ch);
                    tex.SetPixels32(px);
                    tex.Apply(false, false);
                }
                else if (!tex.LoadImage(File.ReadAllBytes(path), false))
                {
                    UnityEngine.Object.DestroyImmediate(tex);
                    return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                }

                tex.filterMode = FilterMode.Point;
                if (e.tex != null) UnityEngine.Object.DestroyImmediate(e.tex);
                RawCache[path] = (t, tex);
                return tex;
            }
            catch (Exception)
            {
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
        }

        static readonly (float db, float a)[] BelowSteps =
            { (0, 16), (1, 63), (1, 64), (2, 127), (2, 128), (3, 191), (3, 192), (4, 223), (4, 224), (6, 239), (6, 240), (7, 247), (7, 248), (8, 251), (8, 252), (9, 254) };

        /// <summary>目安を下回る dB → 枠の不透明度 (16〜255)。</summary>
        static float BelowAlpha(float db)
        {
            if (db >= 9) return 255;
            for (int i = BelowSteps.Length - 1; i >= 1; i--)
            {
                var (d1, a1) = BelowSteps[i];
                var (d0, a0) = BelowSteps[i - 1];
                if (db >= d0 && d1 > d0 && db <= d1) return a0 + (a1 - a0) * (db - d0) / (d1 - d0);
            }

            return 16;
        }

        static readonly Dictionary<string, Texture2D[]> RenderedCache = new Dictionary<string, Texture2D[]>();
        static readonly Dictionary<(Texture2D, Texture2D), Texture2D> DiffCache = new Dictionary<(Texture2D, Texture2D), Texture2D>();

        /// <summary>
        /// 描画結果 (色違いごと。作れなければ null): .svcset のインデックス (品質を測ったのと同じ圧縮済みデータを展開したもの)・パレット・
        /// 並べ方から、シェーダーと同じ計算 (Quality.ReconImage) で色違いの元画像の範囲を等倍に描く。保存せず、開いたときに作る。
        /// </summary>
        internal static Texture2D[] RenderedTextures(SvcSetData data, int scale = 1)
        {
            if (!CanRender(data)) return null;
            string key = data.inputHash + "/" + data.buildTime + "/" + scale;
            if (RenderedCache.TryGetValue(key, out var cached)) return cached;
            Texture2D[] result = null;
            try
            {
                result = MakeRendered(data, scale);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SpriteVariantCompressor] 描画結果を作れませんでした: " + e.Message);
            }

            RenderedCache[key] = result;
            return result;
        }

        internal static bool CanRender(SvcSetData data) =>
            !data.IsAddOn && data.indexWidth > 0 &&
            (data.indexAstc != null || data.indexPng != null || !string.IsNullOrEmpty(data.indexAstcBase64) || !string.IsNullOrEmpty(data.indexPngBase64));

        static Texture2D[] MakeRendered(SvcSetData data, int scale)
        {
            int K = data.VariantCount;
            var res = new Texture2D[K];
            for (int k = 0; k < K; k++)
            {
                var px = SVCRender.RenderVariant(data, k, scale, out int w, out int h);
                if (px == null) return null;
                var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                t.SetPixels32(px);
                t.Apply(false, false);
                res[k] = t;
            }

            return res;
        }

        /// <summary>
        /// 元画像との差: 灰色の背景に重ねた見た目の色の差 (どれかのチャンネルの最大) を 4 倍にして赤で、元画像を暗くして下に敷く。
        /// 元画像が読めない (大きさが違う・読み込み不可) ときは null。
        /// </summary>
        internal static Texture2D DiffTexture(Texture2D raw, Texture2D rendered)
        {
            if (raw == null || rendered == null || raw.width != rendered.width || raw.height != rendered.height || !raw.isReadable) return null;
            if (DiffCache.TryGetValue((raw, rendered), out var t) && t != null) return t;
            var a = raw.GetPixels32();
            var b = rendered.GetPixels32();
            var o = new Color32[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                float aa = a[i].a / 255f, ba = b[i].a / 255f, d = 0, lum = 0;
                for (int c = 0; c < 3; c++)
                {
                    float ca = a[i][c] / 255f * aa + 0.5f * (1 - aa);
                    float cb = b[i][c] / 255f * ba + 0.5f * (1 - ba);
                    d = Math.Max(d, Math.Abs(ca - cb));
                    lum += ca / 3f;
                }

                float v = Mathf.Clamp01(d * 4);
                float g = lum * 0.3f;
                o[i] = new Color32((byte)(Mathf.Clamp01(g + v) * 255), (byte)(g * (1 - v) * 255), (byte)(g * (1 - v) * 255), 255);
            }

            t = new Texture2D(raw.width, raw.height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            t.SetPixels32(o);
            t.Apply(false, false);
            DiffCache[(raw, rendered)] = t;
            return t;
        }


        /// <summary>色違いごとの画質の表。</summary>
        static void DrawQuality(SvcSetData data, bool hasProc)
        {
            var r = data.report;
            int K = data.VariantCount;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(SVCLoc.T("色違い", "Variant"), EditorStyles.miniBoldLabel, GUILayout.MinWidth(80));
                string mn = MetricName(r.metric);
                GUILayout.Label(new GUIContent(mn, SVCLoc.T($"全体の {mn} (dB)", $"Overall {mn} (dB)")), EditorStyles.miniBoldLabel, GUILayout.Width(64));
                GUILayout.Label(new GUIContent(SVCLoc.T("区画の中央値", "Cell median"),
                    SVCLoc.T("元画像を 6 × 6 の区画に分けて区画ごとに測った PSNR の中央値 (画素がほとんど無い区画は除く)",
                        "Median PSNR over a 6 × 6 grid of cells of the original (cells with hardly any pixels are skipped)")),
                    EditorStyles.miniBoldLabel, GUILayout.Width(80));
                if (hasProc)
                    GUILayout.Label(new GUIContent(SVCLoc.T("加工後と", "Vs. optimized"),
                        SVCLoc.T($"画像の最適加工をした後の画像との {mn} (dB)。圧縮でどれだけ再現できたかを表します (加工で変えた分は含みません)",
                            $"{mn} (dB) against the image after optimization: how well compression reproduced it (changes made by optimization are not counted)")),
                        EditorStyles.miniBoldLabel, GUILayout.Width(64));
                GUILayout.Label(new GUIContent(SVCLoc.T("大きな誤差", "Big errors"),
                    SVCLoc.T("色の差が大きい画素 (黒・白・灰のどれかの背景で RGB の差の 2 乗平均が 25 % を超える) の割合。加工したときは「元画像と / 加工後と」",
                        "Share of pixels with a large color error (RGB RMS above 25 % on a black, white or gray background). When optimized: \"vs. original / vs. optimized\"")),
                    EditorStyles.miniBoldLabel, GUILayout.Width(hasProc ? 96 : 60));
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
                    if (hasProc) GUILayout.Label($"{F(At(r.psnrProcessed), "F2")} dB", GUILayout.Width(64));
                    string Sp(float v) => float.IsNaN(v) ? "-" : $"{v * 100:0.00} %";
                    GUILayout.Label(hasProc ? $"{Sp(At(r.spotRatio))} / {Sp(At(r.spotRatioProcessed))}" : Sp(At(r.spotRatio)), GUILayout.Width(hasProc ? 96 : 60));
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

            DrawEnlarged(r);
        }

        /// <summary>品質レポートの区画のマップ (見出しで折り畳める)。</summary>
        static void DrawMap(SvcSetData data)
        {
            if (data.sourcePaths == null || data.VariantCount == 0) return;
            if (Fold("areaMap", MapTitle, data.VariantCount)) DrawBelowCells(data, false);
        }

        public static void DrawReport(SvcSetData data)
        {
            var r = data.report;
            int K = data.VariantCount;
            EditorGUILayout.LabelField(SVCTexts.Report, EditorStyles.boldLabel);
            // いつも出す: 容量比・配布時・実行時のメモリ。元画像〜目安・画質比較・区画のマップは折り畳める
            if (r.baselineBytesTotal > 0)
            {
                EditorGUILayout.LabelField(SVCLoc.T("容量比", "Size ratio"), $"{r.SizeRatio * 100:F1} %", EditorStyles.boldLabel);
                DrawSizeComparison(r, K);
            }

            bool open = EditorPrefs.GetBool("SpriteVariantCompressor.Open.reportDetail", true);
            bool now = EditorGUILayout.Foldout(open, SVCLoc.T("内訳", "Breakdown"), true);
            if (now != open) EditorPrefs.SetBool("SpriteVariantCompressor.Open.reportDetail", now);
            if (now)
            {
                EditorGUILayout.LabelField(SVCLoc.T("元画像", "Sources"), $"{r.sourceWidth} x {r.sourceHeight} × {K}");
                // インデックス: 大きさ・形式・容量と、内訳 (ダイシング・縮小・共有・色違いごとのブロック)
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
                    if (r.magnifiedAreaRatio > 0)
                        EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("拡大した箇所", "Magnified area"),
                                SVCLoc.T("「複雑な箇所を拡大記録」で縦横 2 倍に拡大した区間の面積の割合 (共通の区間の面積に対して)", "Share of the area stored magnified 2× by \"Magnify complex areas\" (of the shared spans' area)")),
                            new GUIContent(Pct(r.magnifiedAreaRatio)));
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("共有した箇所", "Shared area"),
                            SVCLoc.T("「類似ブロックを共有する」で共有したブロックの面積の割合 (共通の区間の面積に対して)", "Share of the area covered by shared blocks (of the shared spans' area)")),
                        new GUIContent(Pct(r.reusedAreaRatio)));
                    if (r.lz4BeforeRdo > 0)
                        EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("インデックスの LZ4 後", "Index after LZ4"),
                                SVCLoc.T("インデックスの ASTC を LZ4 で圧縮した大きさの目安 (単色ブロック・RDO の前 → 後) と、RDO で置き換えたブロックの数", "Estimated LZ4 size of the index ASTC (before → after uniform blocks and RDO) and the number of blocks replaced by RDO")),
                            new GUIContent($"{r.lz4BeforeRdo / 1024f:F1} KB → {r.lz4AfterRdo / 1024f:F1} KB  ({r.rdoBlocks})"));
                    if (r.variantBlocks > 0)
                        EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("色違いごとのブロック", "Per-variant blocks"),
                                SVCLoc.T("色違いごとに大きく違う箇所 (表情差分など) に足した、その色違い専用のブロックの数と、面積の割合 (共通の区間の面積に対して)", "Number of variant-only blocks added where a variant differs a lot (e.g. facial expressions), and their area share (of the shared spans' area)")),
                            new GUIContent($"{r.variantBlocks}  ({Pct(r.variantBlockAreaRatio)})"));
                    if (r.ownPictures > 0 && r.ownPlaces > r.ownPictures)
                        EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("色違い特有の使い回し", "Reused variant-only pictures"),
                                SVCLoc.T("同じ絵 (トランプの記号・数字など) は 1 つだけ記録して、ほかの色違い・ほかの位置・反転した向きでも使います。記録した絵の数 → 描く箇所の数 (全部の色違いの合計)",
                                    "The same picture (e.g. the suits and numbers of playing cards) is stored once and used in other variants, positions and flipped directions. Stored pictures → places drawn (all variants together)")),
                            new GUIContent($"{r.ownPictures} → {r.ownPlaces}"));
                }

                if (data.IsShared)
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("カラーシフト区画", "Color shift grid"), SVCLoc.T("基準の絵の色を、ほかの絵の色に変えるための粗い区画 (1 枚あたりの点の数 × 基準以外の枚数)", "Coarse grid that turns the base image's colors into the other images' (nodes per image × images other than the base)")),
                        new GUIContent($"{data.mapNodesX} x {data.mapNodesY} × {data.MapCount}{(data.mapWhite ? " × 2" : "")}  {SVCFormats.Label((SVCPaletteFormat)(int)data.mapFormat)}  {r.paletteBytes:N0} B"));
                else if (data.plain)
                    EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), SVCLoc.T("なし (色をそのまま記録)", "none (colors stored as is)"));
                else
                    EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), $"{data.gridSize} x {data.gridSize * data.PaletteRows}  {SVCFormats.Label(data.paletteFormat)}  {r.paletteBytes:N0} B");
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
                    "SpriteRenderer 用 1 つ (全部の色違いで共通) と、uGUI 用。1 つ約 560 B。色違いは Renderer Shader User Value で選びます (SpriteRenderer で使えない Unity の版では、表示する色違いのマテリアルを実行時に作ります。保存はしないので配布する大きさは増えません)。「色違いごとのマテリアルを作っておく」なら、色違いの数だけ作っておきます",
                    "One for SpriteRenderer (shared by every variant), plus one for uGUI. About 560 B each. The variant is chosen with the Renderer Shader User Value (on Unity versions where SpriteRenderer lacks it, materials for the shown variants are created at runtime; they are not saved, so the distributed size does not grow). With \"Create a material per variant\", one is stored for each variant", r.materialBytes);
                Sub("SpriteVariantSet", "SpriteVariantSet", "セット本体 (ScriptableObject) と色違いの名前", "The set itself (ScriptableObject) and the variant names", r.setBytes);
                int q0 = DicedSprite.QuadCount(data);
                Sub($"Sprite ({q0} ブロック)", $"Sprite ({q0} blocks)",
                    "描画用の Sprite のメッシュ。ブロック = インデックスを帯ごとに分けた区間 (と共有するブロック) で、1 つにつき四角形 1 つ。固定分 約 850 B + ブロック 1 つ約 172 B",
                    "Mesh of the drawing sprite. A block is one span of the index per band (or a shared block), drawn as one quad. About 850 B + 172 B per block", r.spriteBytes);
                Sub($"Physics Shape (点 {(data.physicsShapeCounts ?? Array.Empty<int>()).Sum()})", $"Physics Shape ({(data.physicsShapeCounts ?? Array.Empty<int>()).Sum()} points)",
                    "Sprite の Physics Shape。点 1 つ 8 B", "The sprite's physics shape. 8 B per point", r.physicsShapeBytes);
                Sub("テクスチャの画素以外", "Texture headers", "テクスチャ (インデックス・パレット) 1 枚につき約 210 B (名前・設定など)",
                    "About 210 B per texture (index, palette) for its name and settings", r.textureHeaderBytes);
                EditorGUI.indentLevel--;
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("合計 (圧縮前)", "Total (uncompressed)"),
                    SVCLoc.T("モバイル向けの形式で、ビルドに入るものの合計 (圧縮前)。", "Everything included in the build in the mobile formats (before build compression).")),
                    new GUIContent($"{r.TotalBytes:N0} B"), EditorStyles.boldLabel);
                if (r.baselineBytesTotal > 0)
                {
                    EditorGUILayout.LabelField(new GUIContent(SVCLoc.T($"目安 ({r.baselineFormat} × {K})", $"Reference ({r.baselineFormat} × {K})"),
                            SVCLoc.T("元画像を (縮小率が 1 未満でも縮小しないで) そのまま圧縮した場合。画像 + Sprite などの推定", "Each original simply compressed: images + sprites etc. (estimated)")),
                        new GUIContent($"{r.BaselineTotal:N0} B"));
                }
            }

            DrawCostEstimate(data);

            if (r.measured)
            {
                EditorGUILayout.Space(4);
                bool hasProc = r.psnrProcessed != null && r.psnrProcessed.Length == K;
                var known = r.psnr.Where(v => !float.IsNaN(v)).ToArray();
                string sum = known.Length == 0 ? "" : SVCLoc.T($" ({MetricName(r.metric)} 平均 {known.Average():F1} dB・最低 {known.Min():F1} dB)", $" ({MetricName(r.metric)} average {known.Average():F1} dB, lowest {known.Min():F1} dB)");
                bool compare = Fold("quality", new GUIContent(SVCLoc.T("画質比較", "Quality comparison") + sum, SVCLoc.T("色違いごとの画質と、目安との差", "Quality of each variant, and the difference from the reference")), K);
                if (compare) DrawQuality(data, hasProc);
                DrawBands(data, r, compare);
                DrawMap(data);
                if (compare && r.metric != 0)
                    EditorGUILayout.HelpBox(SVCLoc.T(
                        $"画質は {MetricName(r.metric)} で測り、dB ({(r.metric == 3 ? "−20 log10 値" : "−10 log10 (1 − 値)")}) で表しています。差の読み方は PSNR と同じで、大きいほど元画像に近いです。",
                        $"Quality is measured with {MetricName(r.metric)} and shown in dB ({(r.metric == 3 ? "−20 log10 value" : "−10 log10 (1 − value)")}); read differences as with PSNR, higher is closer."), MessageType.None);
                if (compare)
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
                EditorGUILayout.LabelField(SVCLoc.T("線対称・ブロックの境目", "Mirror / block grid"), r.mirror, EditorStyles.wordWrappedMiniLabel);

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

            Line("配布時 (LZ4 圧縮後の目安)", "Distribution (LZ4, est.)",
                "端末に置かれる大きさ (Unity のビルド・AssetBundle の LZ4 圧縮。ダウンロードを LZMA にしても、端末では LZ4 にして置かれます) の目安を、縮小していない元画像を全部そのまま目安の形式で圧縮したものと比べます。画像はゲームに入る生データを実際に LZ4HC 相当 (128 KB ごと) で圧縮して測り、画像以外は約 45 % とみなします。ASTC などの圧縮形式はほとんど縮まず、パレット (非圧縮) はよく縮みます。",
                "Estimated size stored on the device (Unity's LZ4 build / asset bundle compression; even if downloaded as LZMA, bundles are cached as LZ4), compared with all the originals compressed at their full size. Images are measured by actually compressing the data that goes into the game the LZ4HC way (in 128 KB chunks); non-image data is taken as about 45%. Compressed formats such as ASTC barely shrink; palettes (uncompressed) shrink well.",
                r.DistributionTotal, r.BaselineDistributionTotal);
            Line("実行時のメモリ (1 枚表示)", "Runtime memory (one shown)",
                "1 枚を表示するために読み込んだときのメモリを、縮小していない元画像 1 枚 (平均) の Sprite と比べます。このセットは 1 色だけ使うときも全部の色違いのパレットを読み込みます。画像は GPU 上の大きさ (読み書き不可なので CPU 側にコピーは残りません)。マテリアル・Sprite などはエディタで測った値からの推定です。",
                "Memory loaded to show one image, compared with one full-size source sprite (average). This set loads every variant's palettes even when only one is used. Images count their GPU size (they are not readable, so no CPU copy remains). Materials, sprites and the like are estimated from values measured in the editor.",
                r.RuntimeTotal, r.BaselineRuntimeTotal / K);
        }

        /// <summary>色違いなしのセットを等倍で描くとき、FSR 1 (EASU) を使う面積の割合 (シェーダーと同じ条件)。</summary>
        static float PlainEasuShare(SvcSetData data)
        {
            if (data.settings == null || data.settings.filterMode != SVCFilter.Easu) return 0;
            float ds = data.report.downscale > 0 ? data.report.downscale : 1f, limit = data.EasuScale + 0.001f;
            var q = data.QuadRects;
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            double all = 0, easu = 0;
            for (int i = 0; i < q.Length / S; i++)
            {
                int w = q[i * S + 2], h = q[i * S + 3], t = q[i * S + 6];
                double a = (double)data.VisibleRect(i).width * data.VisibleRect(i).height;
                all += a;
                float scale = ds * Mathf.Max(SpriteVariantBuilder.DiceLayout.TexW(t, w) / (float)w, SpriteVariantBuilder.DiceLayout.TexH(t, h) / (float)h);
                if (scale <= limit && !data.IsBilinear(i)) easu += a;
            }

            return all > 0 ? (float)(easu / all) : 0;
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
            // こちら = インデックス 4 (Load) + パレット 4
            int taps = data.settings == null ? 4 : data.settings.filterMode == SVCFilter.Point ? 1 : 4;
            float reads = taps * (1 + (data.plain ? 0 : 1));
            if (taps == 4 && !data.plain)
            {
                // バイリニア: インデックスは Gather 2 回 (X と Y)。2×2 が同じ値ならパレットは 1 回、違えば 4 回
                float u = r.uniformQuads >= 0 ? r.uniformQuads : 0f;
                reads = 2 + 1 + 3 * (1 - u);
            }

            // 色違いなし: 不透明な所は GPU のバイリニア 1 回 + 輪郭の半透明だけ 4 回。縮小率が 1 未満の FSR 1 は、等倍でも拡大して描くことになり 12 回
            float easu = 0;
            if (taps == 4 && data.plain)
            {
                easu = PlainEasuShare(data);
                reads = easu * 12 + (1 - easu) * (1 + 4 * Mathf.Clamp01(r.translucentRatio));
                // カラーシフト: 基準以外の絵は、地図をもう 1 回読む。平均で出す
                if (data.IsShared) reads += (data.mapWhite ? 2f : 1f) * data.MapCount / data.VariantCount;
            }

            Row("1 画素の読み込み", "Reads per pixel",
                "1 画素を描くのに読むテクスチャの回数 (等倍で描くとき。標準はバイリニア 1 回。GPU が 4 画素をまとめて読む)。こちらはインデックスを色にしてから混ぜます。バイリニアでは、インデックスを Gather で 2 回 (X と Y を 4 画素ぶん) 読み、4 画素が同じ値の箇所 (ベタ塗り) はパレットを 1 回、違う箇所は 4 回読みます (Gather が使えない GPU ではインデックスも 4 回)。ポイントはそれぞれ 1 回。縮小表示・拡大表示では減ることがあります。" +
                (r.uniformQuads >= 0 ? $" 4 画素が同じ値の箇所: {r.uniformQuads * 100:0} %。" : "") +
                (data.plain ? $"\n\n色違いなしのセットは、バイリニアなら標準と同じ 1 回です (半透明の輪郭だけ 4 回多く読みます)。FSR 1 で描く箇所は 12 回: 縮小率が 1 未満だと、等倍でも引き伸ばして描くので使われます (面積の {easu * 100:0} %)。" : ""),
                "Texture reads to draw one pixel (at 1:1; standard: one bilinear sample, the GPU reads the 4 pixels at once). Here indices are turned into colors before blending. With Bilinear the index is read with 2 gathers (X and Y of 4 pixels), and the palette once where all 4 pixels match (flat areas) or 4 times otherwise (4 index reads on GPUs without gather). Point: 1 each. Fewer when minified or magnified." +
                (r.uniformQuads >= 0 ? $" Matching 4 pixels: {r.uniformQuads * 100:0} %." : "") +
                (data.plain ? $"\n\nSets without variants need one read with Bilinear, like the standard (4 more only on translucent edges). FSR 1 reads 12 texels; with a downscale below 1 it is used even at 1:1, since the image is stretched ({easu * 100:0} % of the area)." : ""),
                $"×{reads:0.#}");

            // 描く画素数: 標準は元画像の Sprite を Unity の Tight メッシュで描いたときの画素数 (1 枚の平均)
            double stdPixels = r.baselineDrawPixels > 0 ? r.baselineDrawPixels : Math.Max(1, r.opaquePixels) * 1.15;
            double pix = r.drawPixels > 0 ? r.drawPixels : (double)r.indexRect.width * r.indexRect.height;
            Row("描く画素数", "Pixels drawn",
                "メッシュが覆う画素数の比。標準は元画像の Sprite を Unity が作った Tight メッシュで描いたときの画素数 (1 枚の平均。メッシュの三角形の面積から計算)。このセットはブロックの四角形で描くので、透明な部分も少し描きます。",
                "Ratio of pixels covered by the mesh. The standard is the source sprite drawn with the Tight mesh Unity made (average per image, from the triangle areas). This set draws one quad per block, so some transparent area is drawn too.",
                $"×{pix / stdPixels:0.00}  ({pix:N0} / {stdPixels:N0} px)");
            Row("GPU の描画負荷", "GPU drawing cost",
                "上の 2 つの積 (テクスチャの読み込みが負荷の中心とみなした目安)。画面に占める割合が小さければ、全体への影響は小さいです。",
                "Product of the two above (assuming texture reads dominate). If the sprite covers little of the screen, the overall impact is small.",
                $"×{reads * pix / stdPixels:0.0}");

            int verts = 4 * DicedSprite.QuadCount(data);
            Row("Renderer・頂点", "Renderers / vertices",
                "1 つ表示するのに使う SpriteRenderer の数と頂点数。シェーダーはどのセット・色違いでも同じなので、SRP Batcher で SetPass Call は増えにくいです。",
                "SpriteRenderers and vertices per displayed object. The shader is the same for every set and variant, so the SRP Batcher keeps SetPass calls low.",
                SVCLoc.T($"×1  (頂点 {verts})", $"×1  ({verts} vertices)"));
        }

        /// <summary>uGUI のプレビュー: Canvas (Screen Space - Overlay) に、全部の色違いを Image で縦に並べる。</summary>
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
            float step = size.y * 1.05f;
            float fit = Mathf.Min(1f, 1800f / Mathf.Max(1f, size.x), 1000f / Mathf.Max(1f, step * set.VariantCount));
            for (int k = 0; k < set.VariantCount; k++)
            {
                var go = new GameObject(set.variantNames[k], typeof(RectTransform), typeof(UnityEngine.UI.Image));
                go.transform.SetParent(root.transform, false);
                var rt = (RectTransform)go.transform;
                rt.sizeDelta = size * fit;
                rt.pivot = set.sprite.pivot / set.sprite.rect.size;
                rt.anchoredPosition = new Vector2(0, ((set.VariantCount - 1) * 0.5f - k) * step * fit);
                var sv = go.AddComponent<SpriteVariantImage>();
                sv.VariantSet = set;
                sv.Variant = k;
            }

            Selection.activeGameObject = root;
        }

        /// <summary>全部の色違いをシーンに並べる。</summary>
        public static void CreatePreview(SpriteVariantSet set)
        {
            if (set == null || set.sprite == null) return;
            var root = new GameObject(set.name + " Preview");
            Undo.RegisterCreatedObjectUndo(root, "Create Sprite Variant Preview");
            foreach (var (i, k, pos) in PreviewPlaces(set))
            {
                var go = new GameObject(PreviewName(set, i, k), typeof(SpriteRenderer));
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = pos;
                var sv = go.AddComponent<SpriteVariantRenderer>();
                sv.VariantSet = set;
                sv.SpriteIndex = i;
                sv.Variant = k;
            }

            Selection.activeGameObject = root;
        }

        /// <summary>
        /// 元画像 (Sprite として読み込まれているもの) を、CreatePreview の色違いとぴったり重なる位置・大きさで、別の親の下に並べる。
        /// 親の表示を切り替えると見比べられる。
        /// </summary>
        public static void CreateOriginals(SpriteVariantSet set)
        {
            if (set == null || set.sprite == null) return;
            var data = SvcSetFile.ReadHeaderOnly(AssetDatabase.GetAssetPath(set));
            var root = new GameObject(set.name + " Original");
            var missing = new List<string>();
            foreach (var (i, k, pos) in PreviewPlaces(set))
            {
                if (!OriginalArea(set, data, i, k, out string path, out var corner, out float width))
                {
                    missing.Add(PreviewName(set, i, k));
                    continue;
                }

                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                var sprites = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().ToArray();
                if (tex == null || sprites.Length == 0) missing.Add(Path.GetFileName(path));
                else
                    foreach (var sp in sprites) // 1 枚を何個かに切り分けた画像は、全部を元の位置に置く
                    {
                        var go = new GameObject(sprites.Length > 1 ? sp.name : PreviewName(set, i, k), typeof(SpriteRenderer));
                        go.transform.SetParent(root.transform, false);
                        float sc = width / (tex.width / sp.pixelsPerUnit);
                        if (Mathf.Abs(sc - 1) < 0.002f) sc = 1; // 縮小した画素数を整数に丸めた分のずれ
                        go.transform.localScale = new Vector3(sc, sc, 1);
                        // 画像の左下が corner に来るように (Sprite の原点はピボット)
                        go.transform.localPosition = pos + (Vector3)(corner + (sp.rect.position + sp.pivot) / sp.pixelsPerUnit * sc);
                        go.GetComponent<SpriteRenderer>().sprite = sp;
                    }
            }

            bool any = root.transform.childCount > 0;
            if (any)
            {
                Undo.RegisterCreatedObjectUndo(root, "Create Original Sprites");
                Selection.activeGameObject = root;
            }
            else UnityEngine.Object.DestroyImmediate(root);

            if (missing.Count == 0) return;
            string list = string.Join("\n", missing.Distinct().Take(10));
            string message = SVCLoc.T("Sprite として読み込まれていない (または見つからない) 元画像は並べられません。Texture Type を Sprite にしてください:\n",
                "Source images that aren't imported as sprites (or are missing) can't be placed. Set their Texture Type to Sprite:\n") + list;
            if (any) Debug.LogWarning("[SpriteVariantCompressor] " + message, set);
            else EditorUtility.DisplayDialog("Sprite Variant Compressor", message, "OK");
        }

        static string PreviewName(SpriteVariantSet set, int sprite, int variant) =>
            set.SpriteCount > 1 ? $"{set.GetSprite(sprite).name} {set.variantNames[variant]}" : set.variantNames[variant];

        /// <summary>シーンに並べる位置 (Sprite の番号・色違いの番号・親からの位置)。縦 = 色違い (上から。全体の真ん中が 0)、横 = サブアセット (複数の Sprite を入れたとき)。</summary>
        internal static IEnumerable<(int sprite, int variant, Vector3 pos)> PreviewPlaces(SpriteVariantSet set)
        {
            float height = Enumerable.Range(0, set.SpriteCount).Max(i => set.GetSprite(i).bounds.size.y) * 1.05f, left = 0;
            for (int i = 0; i < set.SpriteCount; i++)
            {
                var b = set.GetSprite(i).bounds;
                float x = set.SpriteCount > 1 ? left - b.min.x : 0;
                left += b.size.x * 1.05f;
                for (int k = 0; k < set.VariantCount; k++) yield return (i, k, new Vector3(x, ((set.VariantCount - 1) * 0.5f - k) * height, 0));
            }
        }

        /// <summary>
        /// Sprite i・色違い k の元画像のパスと、Sprite の座標 (ユニット) での元画像の左下 corner・横幅 width。
        /// 透明な余白の切り取り・縮小・位置ズレの補正をしていても、描いた絵と重なる。
        /// </summary>
        static bool OriginalArea(SpriteVariantSet set, SvcSetData data, int i, int k, out string path, out Vector2 corner, out float width)
        {
            (path, corner, width) = (null, default, 0);
            if (data?.sourcePaths == null || k >= data.sourcePaths.Length) return false;
            var b = set.GetSprite(i).bounds;
            if (data.HasParts)
            {
                // サブアセットの Sprite の範囲は、元画像 1 枚ちょうど
                path = SubAssets.PartSource(data.sourcePaths[k], data.parts[i]);
                (corner, width) = (b.min, b.size.x);
                return path != null;
            }

            path = data.sourcePaths[k];
            var r = data.report;
            if (r.indexRect.width <= 0 || r.indexRect.height <= 0 || r.sourceWidth <= 0)
            {
                (corner, width) = (b.min, b.size.x);
                return true;
            }

            // 作業用の画像 (縮小したあと) の 1 画素の大きさ。sourceWidth・indexRect・alignOffsets はどれも縮小したあとの画素数
            var unit = new Vector2(b.size.x / r.indexRect.width, b.size.y / r.indexRect.height);
            bool aligned = r.alignSourceWidth > 0 && r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2;
            var from = (aligned ? new Vector2(r.alignOffsets[k * 2], r.alignOffsets[k * 2 + 1]) : Vector2.zero) - r.indexRect.position;
            corner = (Vector2)b.min + from * unit;
            width = (aligned ? r.alignSourceWidth : r.sourceWidth) * unit.x;
            return true;
        }
    }
}
