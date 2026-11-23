using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
            if (!imported) SVCLoc.LanguagePopup();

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
            if (imported) return;

            // ---- 旧形式 (0.1 / 0.2 の .asset + PNG)
            EditorGUILayout.Space();
            if (GUILayout.Button(SVCTexts.Preview)) SVCInspectorGUI.CreatePreview(set);

            int k = set.VariantCount;
            if (set.sprite != null && (set.spriteVariantMaterials == null || set.spriteVariantMaterials.Length != k
                                       || Array.Exists(set.spriteVariantMaterials, m => m == null)))
            {
                EditorGUILayout.HelpBox(SVCLoc.T("色違いごとのマテリアルがありません (古い版で作ったセット)。作ると SRP Batcher で描画されます。",
                    "Per-variant materials are missing (set made by an older version). Create them to render with the SRP Batcher."), MessageType.Warning);
                if (GUILayout.Button(SVCTexts.UpdateMaterials))
                {
                    SpriteVariantBuilder.UpdateMaterials(set);
                    AssetDatabase.SaveAssets();
                }
            }

            EditorGUILayout.HelpBox(SVCTexts.ConvertLegacy.Tooltip, MessageType.Info);
            if (GUILayout.Button(SVCTexts.ConvertLegacy)) OpenLegacyInBuilder(path);
        }

        void Field(string name, LocText label)
        {
            var p = serializedObject.FindProperty(name);
            if (p != null) EditorGUILayout.PropertyField(p, label, true);
        }

        /// <summary>旧形式の .asset (YAML) から元画像の GUID とビルド設定を読み、ビルダーに渡す。</summary>
        static void OpenLegacyInBuilder(string assetPath)
        {
            string text = File.ReadAllText(assetPath);
            var guids = new System.Collections.Generic.List<string>();
            var m = Regex.Match(text, @"sourceGuids:\s*\n((?:\s*-\s*[0-9a-fA-F]{32}\s*\n)+)");
            if (m.Success)
                foreach (Match g in Regex.Matches(m.Groups[1].Value, "[0-9a-fA-F]{32}"))
                    guids.Add(g.Value);

            var settings = new SpriteVariantBuildSettings();
            var js = Regex.Match(text, @"buildSettingsJson:\s*'(.*?)'\s*\n", RegexOptions.Singleline);
            if (js.Success)
            {
                try
                {
                    settings = SpriteVariantBuildSettings.FromJson(js.Groups[1].Value.Replace("''", "'").Replace("\n", "").Replace("\r", ""));
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] legacy settings: " + e.Message);
                }
            }

            SpriteVariantBuilderWindow.Load(guids, null, settings, Path.GetFileNameWithoutExtension(assetPath),
                Path.GetDirectoryName(assetPath));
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
            EditorGUILayout.LabelField(SVCLoc.T("インデックス", "Index"), $"{r.indexRect.width} x {r.indexRect.height}  {r.indexFormat}  {r.indexBytes:N0} B");
            EditorGUILayout.LabelField(SVCLoc.T("パレット", "Palette"), $"{data.gridSize} x {data.gridSize * K}  RGBA32  {r.paletteBytes:N0} B");
            EditorGUILayout.LabelField(SVCLoc.T("差分タイル", "Difference tiles"),
                r.overlayTiles > 0 ? $"{r.overlayTiles}  {r.overlayFormat}  {r.overlayBytes:N0} B" : "-");
            EditorGUILayout.LabelField(SVCLoc.T("合計 (モバイル)", "Total (mobile)"), $"{r.TotalBytes:N0} B", EditorStyles.boldLabel);
            if (r.baselineBytesTotal > 0)
            {
                EditorGUILayout.LabelField(SVCLoc.T($"比較 ({r.baselineFormat} × {K})", $"Baseline ({r.baselineFormat} × {K})"), $"{r.baselineBytesTotal:N0} B");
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
                            GUILayout.Label($"{a - b:+0.00;-0.00}", GUILayout.Width(55));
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

            if (!string.IsNullOrEmpty(r.notes)) EditorGUILayout.HelpBox(r.notes, MessageType.Warning);
            EditorGUILayout.LabelField(SVCLoc.T("ビルド", "Built"), $"{data.buildTime}  ({r.buildSeconds:F1}s, v{data.builderVersion})", EditorStyles.miniLabel);
        }

        public static void CreatePreview(SpriteVariantSet set)
        {
            if (set == null || set.sprite == null) return;
            var root = new GameObject(set.name + " Preview");
            Undo.RegisterCreatedObjectUndo(root, "Create Sprite Variant Preview");
            float width = set.sprite.bounds.size.x * 1.05f;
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
