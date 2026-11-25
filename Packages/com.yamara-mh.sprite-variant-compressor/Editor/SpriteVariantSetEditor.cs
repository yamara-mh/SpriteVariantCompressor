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
                if (GUILayout.Button(SVCTexts.Rebuild)) SpriteVariantBuilderWindow.OpenForRebuild(path);
            }

            string indexPath = SpriteVariantSetImporter.ResolveIndexPath(path, data);
            var indexTex = indexPath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(indexPath) : null;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField(SVCTexts.IndexImage, indexTex, typeof(Texture2D), false);
                using (new EditorGUI.DisabledScope(indexTex == null))
                    if (GUILayout.Button(SVCLoc.T("選択", "Select"), GUILayout.Width(60))) Selection.activeObject = indexTex;
            }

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
                Field("spriteVariantMaterials", SVCTexts.SetVariantMaterials);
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
            string idxSize = data.IsDiced
                ? SVCLoc.T($"{data.indexWidth} x {data.indexHeight} (ダイシング: {r.indexRect.width} x {r.indexRect.height} を {data.diceRects.Length / 6} 区間に)",
                    $"{data.indexWidth} x {data.indexHeight} (diced: {r.indexRect.width} x {r.indexRect.height} into {data.diceRects.Length / 6} pieces)")
                : $"{r.indexRect.width} x {r.indexRect.height}";
            EditorGUILayout.LabelField(SVCLoc.T("インデックス", "Index"), $"{idxSize}  {r.indexFormat}  {r.indexBytes:N0} B");
            if (data.plain)
                EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), SVCLoc.T("なし (色をそのまま記録)", "none (colors stored as is)"));
            else
                EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), $"{data.gridSize} x {data.gridSize * data.PaletteRows}  RGBA32  {r.paletteBytes:N0} B");
            EditorGUILayout.LabelField(SVCLoc.T("差分タイル", "Difference tiles"),
                r.overlayTiles > 0 ? $"{r.overlayTiles}  {r.overlayFormat}  {r.overlayBytes:N0} B" : "-");
            EditorGUILayout.LabelField(new GUIContent(SVCLoc.T("マテリアルなど", "Materials etc."),
                    SVCLoc.T("画像以外でゲームに入るもの (マテリアル・SpriteVariantSet・Sprite のメッシュ・テクスチャの画素以外) の推定",
                        "Estimated size of non-image data included in the game (materials, the SpriteVariantSet, sprite meshes, texture headers)")),
                new GUIContent($"{r.otherBytes:N0} B"));
            EditorGUILayout.LabelField(SVCLoc.T("合計 (モバイル)", "Total (mobile)"), $"{r.TotalBytes:N0} B", EditorStyles.boldLabel);
            if (r.baselineBytesTotal > 0)
            {
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T($"目安 ({r.baselineFormat} × {K})", $"Reference ({r.baselineFormat} × {K})"),
                        SVCLoc.T("元画像をそのまま圧縮した場合。画像 + Sprite などの推定", "Each original simply compressed: images + sprites etc. (estimated)")),
                    new GUIContent($"{r.BaselineTotal:N0} B"));
                EditorGUILayout.LabelField(SVCLoc.T("容量比", "Size ratio"), $"{r.SizeRatio * 100:F1} %", EditorStyles.boldLabel);
            }

            if (r.measured)
            {
                EditorGUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(SVCLoc.T("色違い", "Variant"), EditorStyles.miniBoldLabel, GUILayout.MinWidth(100));
                    GUILayout.Label("PSNR", EditorStyles.miniBoldLabel, GUILayout.Width(64));
                    if (r.baselineMeasured)
                    {
                        GUILayout.Label(r.baselineFormat, EditorStyles.miniBoldLabel, GUILayout.Width(80));
                        GUILayout.Label(SVCLoc.T("差", "Diff"), EditorStyles.miniBoldLabel, GUILayout.Width(55));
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
                        GUILayout.Label(data.variantNames[k], GUILayout.MinWidth(100));
                        GUILayout.Label($"{a:F2} dB", GUILayout.Width(64));
                        if (r.baselineMeasured)
                        {
                            GUILayout.Label($"{b:F2} dB", GUILayout.Width(80));
                            float d = a - b;
                            var style = new GUIStyle(k == worst ? EditorStyles.boldLabel : EditorStyles.label);
                            if (!float.IsNaN(d))
                                style.normal.textColor = d >= 0
                                    ? (EditorGUIUtility.isProSkin ? new Color(0.45f, 0.7f, 1f) : new Color(0.1f, 0.3f, 0.85f))
                                    : (EditorGUIUtility.isProSkin ? new Color(1f, 0.45f, 0.45f) : new Color(0.8f, 0.1f, 0.1f));
                            GUILayout.Label($"{d:+0.00;-0.00}", style, GUILayout.Width(55));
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
