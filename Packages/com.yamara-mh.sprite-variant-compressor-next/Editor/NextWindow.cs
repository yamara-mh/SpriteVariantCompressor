using System;
using System.Linq;
using SpriteVariantCompressor.Editor;
using UnityEditor;
using UnityEngine;
using DL = SpriteVariantCompressor.Editor.SpriteVariantBuilder.DiceLayout;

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
            var sel = Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(".svcset")).ToArray();

            NextSettings.QualityDeltaE = EditorGUILayout.Slider(new GUIContent("画質の目安 (ΔE)",
                    "縮小・共有したブロックの、画素ごとの色の差 (ΔE) がこれ以下なら許します。小さいほど画質優先。1 未満は見分けられない差。"),
                NextSettings.QualityDeltaE, 0.1f, 10f);
            NextSettings.Magnify = EditorGUILayout.Toggle(new GUIContent("拡大記録",
                    "一度作って描き戻し、誤差が大きく、拡大すると得なブロックだけを細かいテクセルで作り直します (ビルドは約 2 倍の時間)。"),
                NextSettings.Magnify);
            using (new EditorGUI.DisabledScope(!NextSettings.Magnify))
            {
                NextSettings.MagnifyFactor = EditorGUILayout.Slider(new GUIContent("拡大記録の倍率",
                        "拡大して記録するブロックのテクセルの倍率。小さいほど 1 ブロックあたりの増え方が小さく、多くの所を拡大できます。"),
                    NextSettings.MagnifyFactor, 1.1f, 2f);
                FitInfo(sel, NextSettings.MagnifyFactor);
            }

            _detail = EditorGUILayout.Foldout(_detail, "詳しい設定", true);
            if (_detail)
            {
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(!NextSettings.Magnify))
                    NextSettings.MagnifyLambda = EditorGUILayout.Slider(new GUIContent("拡大記録の基準",
                            "誤差の減り ÷ 増える容量がこれ以上のブロックを拡大します。小さいほど拡大する (画質優先)。"),
                        NextSettings.MagnifyLambda, 0.005f, 0.2f);
                NextSettings.VramWeight = EditorGUILayout.Slider(new GUIContent("メモリ (VRAM) の重み",
                        "損得で、圧縮前の大きさ (VRAM・メモリ) をどれだけ重く見るか。残りは LZ4 後の大きさ (配布サイズ)。1 = メモリだけを見る。"),
                    NextSettings.VramWeight, 0f, 1f);
                if (GUILayout.Button("既定に戻す")) NextSettings.ResetToDefaults();
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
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

        /// <summary>
        /// 選択中の .svcset のブロックの大きさで、この倍率のテクセルが、のりしろ込みでインデックスの圧縮のブロックの倍数に
        /// 切り上げられて無駄が出るなら、ぴったりの倍率を教える。
        /// </summary>
        static void FitInfo(string[] sel, float factor)
        {
            if (sel.Length == 0) return;
            SvcSetData d;
            try
            {
                d = SvcSetFile.ReadHeaderOnly(sel[0]);
            }
            catch (Exception)
            {
                return;
            }

            var s = d?.settings;
            if (s == null || s.diceBlockSize < 0) return;
            int fb = Math.Max(1, SVCFormats.Block(s.indexBlock));
            int pad = s.noPadding ? 0 : 2;
            int cell = Math.Max(fb, ((s.diceBlockSize > 0 ? s.diceBlockSize : 16) + pad + fb - 1) / fb * fb);
            int B = cell - pad;
            int T = Math.Max(B + 1, (int)Math.Round(B * factor));
            int c = Math.Max(fb, (T + pad + fb - 1) / fb * fb);
            double waste = (double)(c - T - pad) / c;
            if (waste < 0.1) return;
            // ぴったり (のりしろ込みで圧縮のブロックの倍数) になるテクセルの数と、その倍率
            const float lo = 1.1f, hi = 2f;
            var fits = Enumerable.Range(1, 64).Select(k => k * fb - pad).Where(t => t > 0 && t >= B * lo && t <= B * hi)
                .Select(t => $"{(double)t / B:0.##} ({t} テクセル)").ToList();
            EditorGUILayout.HelpBox(
                $"{System.IO.Path.GetFileNameWithoutExtension(sel[0])}: ブロック {B} px → {T} テクセル。のりしろ込みで圧縮のブロック ({fb}) の倍数 {c} に切り上げるので、約 {waste:P0} が無駄になります。" +
                (fits.Count > 0 ? $"ぴったりの倍率: {string.Join("、", fits)}" : ""),
                MessageType.Info);
        }
    }
}
