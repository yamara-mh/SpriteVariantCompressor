using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressorNext.Editor
{
    /// <summary>Sprite Variant Compressor Next の設定と、比べた結果を見るウィンドウ。</summary>
    public sealed class NextWindow : EditorWindow
    {
        string _report = "";
        Vector2 _scroll;
        bool _detail;

        [MenuItem("Window/Sprite Variant Compressor Next")]
        public static void Open() => GetWindow<NextWindow>("Sprite Variant Compressor Next");

        public static void ShowReport(string md)
        {
            var w = GetWindow<NextWindow>("Sprite Variant Compressor Next");
            w._report = md;
            w.Repaint();
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField("並べ方の判断 (実験的)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "縮小・共有を「画質の目安」1 つで判定し、LZ4 で圧縮したあとの大きさが一番小さくなる組み合わせを選びます。" +
                "描画・パレット・インデックスの計算は Sprite Variant Compressor と同じです。Project で .svcset を選び、右クリック > Sprite Variant Compressor Next から作る・比べる。",
                MessageType.None);
            NextSettings.QualityDeltaE = EditorGUILayout.Slider(new GUIContent("画質の目安 (ΔE)",
                    "縮小・共有したブロックの画素の色の差 (ΔE) の 2 乗平均がこれ以下なら許します。小さいほど画質優先。" +
                    "1 未満は見分けられない差。既定の 0.3 で、拡大記録なしの Sprite Variant Compressor より小さく・きれいになります。"),
                NextSettings.QualityDeltaE, 0.1f, 10f);
            NextSettings.Magnify = EditorGUILayout.Toggle(new GUIContent("拡大記録",
                    "一度作って描き戻し、誤差が大きく、拡大すると得なブロックだけを 2 倍のテクセルで作り直します (ビルドは約 2 倍の時間)。"),
                NextSettings.Magnify);
            _detail = EditorGUILayout.Foldout(_detail, "詳しい設定", true);
            if (_detail)
            {
                EditorGUI.indentLevel++;
                NextSettings.MirrorLooseness = EditorGUILayout.Slider(new GUIContent("線対称の緩さ (倍)", "線対称の相手との共有だけ、画質の目安をこの倍まで緩めます (左右で陰影が少し違う手描き向け)。"),
                    NextSettings.MirrorLooseness, 1f, 5f);
                NextSettings.MaxFactor = EditorGUILayout.Slider(new GUIContent("1 画素の最大 (倍)", "1 画素の色の差の最大を、画質の目安の何倍まで許すか。"),
                    NextSettings.MaxFactor, 1f, 6f);
                NextSettings.VramWeight = EditorGUILayout.Slider(new GUIContent("メモリ (VRAM) の重み", "損得で、圧縮前の大きさ (VRAM・メモリ) をどれだけ重く見るか。残りは LZ4 後の大きさ (配布サイズ)。"),
                    NextSettings.VramWeight, 0f, 1f);
                NextSettings.Lz4Aware = EditorGUILayout.Toggle(new GUIContent("LZ4 後の大きさで判断", "四角形・単色のブロックが LZ4 でよく縮むことを考えて損得を見積もります。"),
                    NextSettings.Lz4Aware);
                using (new EditorGUI.DisabledScope(!NextSettings.Magnify))
                    NextSettings.MagnifyLambda = EditorGUILayout.Slider(new GUIContent("拡大記録の基準",
                            "誤差の減り ÷ 増える容量がこれ以上のブロックを拡大します。小さいほど拡大する (画質優先)。0.04 で今の Sprite Variant Compressor より小さく・きれい、0.02 で画質優先。"),
                        NextSettings.MagnifyLambda, 0.005f, 0.2f);
                if (GUILayout.Button("既定に戻す")) NextSettings.ResetToDefaults();
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            var sel = Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(".svcset")).ToArray();
            using (new EditorGUI.DisabledScope(sel.Length == 0))
            {
                if (GUILayout.Button($"選択中の .svcset ({sel.Length}) を今の方式と比べる"))
                {
                    _report = NextBuild.Compare(sel);
                    GUIUtility.ExitGUI();
                }
            }

            EditorGUILayout.Space();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.TextArea(_report, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }
    }
}
