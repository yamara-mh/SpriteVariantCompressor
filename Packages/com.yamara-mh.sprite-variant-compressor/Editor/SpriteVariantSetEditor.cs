using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    [CustomEditor(typeof(SpriteVariantSet))]
    public sealed class SpriteVariantSetEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var set = (SpriteVariantSet)target;
            DrawDefaultInspector();

            int k = set.VariantCount;
            if (set.sprite != null && (set.spriteVariantMaterials == null || set.spriteVariantMaterials.Length != k
                                       || System.Array.Exists(set.spriteVariantMaterials, m => m == null)))
            {
                EditorGUILayout.HelpBox("バリアント別マテリアルがありません (旧版で生成したアセット)。生成すると SRP Batcher で描画されます。", MessageType.Warning);
                if (GUILayout.Button("マテリアルを更新"))
                {
                    SpriteVariantBuilder.UpdateMaterials(set);
                    AssetDatabase.SaveAssets();
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("レポート", EditorStyles.boldLabel);
            DrawReport(set);

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("シーンにプレビューを並べる")) CreatePreview(set);
                using (new EditorGUI.DisabledScope(set.sourceGuids == null || set.sourceGuids.Length == 0))
                {
                    if (GUILayout.Button("ビルダーで開く (再ビルド)")) SpriteVariantBuilderWindow.OpenForRebuild(set);
                }
            }
        }

        public static void DrawReport(SpriteVariantSet set)
        {
            var r = set.report;
            if (r == null || r.psnr == null || r.psnr.Length == 0)
            {
                EditorGUILayout.HelpBox("レポートがありません (ビルダーで生成してください)。", MessageType.None);
                return;
            }

            EditorGUILayout.LabelField("元画像", $"{r.sourceWidth} x {r.sourceHeight} × {set.VariantCount} 枚");
            EditorGUILayout.LabelField("インデックス", $"{r.indexRect.width} x {r.indexRect.height} {r.indexFormat}  {r.indexBytes:N0} B");
            EditorGUILayout.LabelField("パレット", $"{set.gridSize} x {set.gridSize * set.VariantCount} RGBA32  {r.paletteBytes:N0} B");
            EditorGUILayout.LabelField("合計", $"{r.TotalBytes:N0} B");
            EditorGUILayout.LabelField($"比較 ({r.baselineFormat} × {set.VariantCount})", $"{r.baselineBytesTotal:N0} B");
            var ratioStyle = new GUIStyle(EditorStyles.boldLabel);
            EditorGUILayout.LabelField("容量比", $"{r.SizeRatio * 100:F1} %", ratioStyle);

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("バリアント", EditorStyles.miniBoldLabel, GUILayout.MinWidth(100));
                GUILayout.Label("PSNR", EditorStyles.miniBoldLabel, GUILayout.Width(60));
                GUILayout.Label(r.baselineFormat, EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label("差", EditorStyles.miniBoldLabel, GUILayout.Width(55));
            }

            for (int k = 0; k < set.VariantCount; k++)
            {
                float a = k < r.psnr.Length ? r.psnr[k] : float.NaN;
                float b = k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(set.variantNames[k], GUILayout.MinWidth(100));
                    GUILayout.Label($"{a:F2} dB", GUILayout.Width(60));
                    GUILayout.Label($"{b:F2} dB", GUILayout.Width(70));
                    GUILayout.Label($"{a - b:+0.00;-0.00}", GUILayout.Width(55));
                }
            }

            EditorGUILayout.HelpBox(
                "PSNR は黒・灰・白背景に合成した結果の平均 (不透明部のみ)。どちらも Unity の ASTC エンコーダで実際に圧縮・展開して計測しています。",
                MessageType.None);
            if (!string.IsNullOrEmpty(r.notes)) EditorGUILayout.HelpBox(r.notes, MessageType.Warning);
        }

        static void CreatePreview(SpriteVariantSet set)
        {
            if (set.sprite == null) return;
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
