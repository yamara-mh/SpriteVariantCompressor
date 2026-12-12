using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ビルダーウィンドウの「図解」: 項目にカーソルを合わせると、ヒントと挙動のイメージ (簡単な絵・数コマのアニメーション) を出す。
    /// 絵はすべてその場で描く (画像ファイルは持たない)。
    /// </summary>
    static class SVCDiagrams
    {
        // ------------------------------------------------------------------ 項目 (ヒントの文) → SVCTexts の名前
        static Dictionary<string, string> s_byTip;
        static bool s_tipJa, s_tipDetail;

        /// <summary>カーソルの下の項目のヒント (GUI.tooltip) から、SVCTexts の名前を引く。無ければ null。</summary>
        public static string KeyOfTooltip(string tip)
        {
            if (string.IsNullOrEmpty(tip)) return null;
            if (s_byTip == null || s_tipJa != SVCLoc.IsJapanese || s_tipDetail != SVCLoc.DetailedHints)
            {
                s_byTip = new Dictionary<string, string>();
                s_tipJa = SVCLoc.IsJapanese;
                s_tipDetail = SVCLoc.DetailedHints;
                foreach (var f in typeof(SVCTexts).GetFields(BindingFlags.Public | BindingFlags.Static))
                    if (f.GetValue(null) is LocText t && !string.IsNullOrEmpty(t.Tooltip))
                        s_byTip[t.Tooltip] = f.Name;
            }

            return s_byTip.TryGetValue(tip, out var k) ? k : null;
        }

        public static LocText TextOf(string key) =>
            key == null ? null : typeof(SVCTexts).GetField(key, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as LocText;

        // ------------------------------------------------------------------ 描く
        static readonly Color Bg = new Color(0.16f, 0.16f, 0.17f);
        static readonly Color Ink = new Color(0.85f, 0.85f, 0.85f);
        static readonly Color Dim = new Color(0.45f, 0.45f, 0.48f);
        static readonly Color Red = new Color(1f, 0.35f, 0.3f);
        static readonly Color Blue = new Color(0.35f, 0.6f, 1f);
        static readonly Color Green = new Color(0.3f, 0.85f, 0.4f);
        static readonly Color Yellow = new Color(1f, 0.85f, 0.2f);
        static readonly Color Cloth = new Color(0.25f, 0.4f, 0.7f);
        static readonly Color Cloth2 = new Color(0.75f, 0.35f, 0.35f);

        /// <summary>絵を r に描く。アニメーションするなら true (描き直しを続ける)。絵の無い項目は false。</summary>
        public static bool Draw(string key, Rect r)
        {
            EditorGUI.DrawRect(r, Bg);
            float t = (float)(EditorApplication.timeSinceStartup % 4.0) / 4f; // 4 秒で一周
            var c = new Rect(r.x + 8, r.y + 8, r.width - 16, r.height - 24);
            switch (key)
            {
                case "AutoTune":
                case "AutoTuneTrials":
                case "AutoTuneBalance":
                    Trials(c, t);
                    return true;
                case "MeasureQuality":
                case "MeasureBaseline":
                case "BaselineBlock":
                    QualityBars(c, t);
                    return true;
                case "IndexBlock":
                case "Quality":
                    AstcBlocks(c, t);
                    return true;
                case "GridSize":
                case "PaletteFormat":
                case "SnapPaletteCoords":
                    Palette(c, t, key == "SnapPaletteCoords");
                    return true;
                case "DiceBlockSize":
                case "DiceBlockCustom":
                case "GridSearch":
                    Dicing(c, t);
                    return true;
                case "ReuseBlocks":
                case "ReuseTolerance":
                case "NoiseTolerance":
                case "ShareCenterLooseness":
                    Share(c, t, key);
                    return true;
                case "ShareNatural":
                    Fidelity(c, t);
                    return true;
                case "MirrorDiffTolerance":
                case "MirrorFlipExceptDiff":
                case "ShiftShare":
                    Mirror(c, t, key == "MirrorFlipExceptDiff");
                    return true;
                case "MirrorBlendWidth":
                    Blend(c, t);
                    return true;
                case "SameSpotTolerance":
                case "DifferenceThreshold":
                case "DifferenceMinPixels":
                case "DifferenceDilate":
                case "VariantSpread":
                    Badge(c, t);
                    return true;
                case "ShrinkSimpleAreas":
                case "ShrinkMaxStep":
                    Shrink(c, t);
                    return true;
                case "MagnifyComplexAreas":
                case "MagnifyThreshold":
                case "MagnifySpread":
                case "SeamBlend":
                    Magnify(c, t);
                    return true;
                case "FilterMode":
                    Filter(c, t);
                    return true;
                case "OptimizeImage":
                case "RdoLz4":
                    Optimize(c, t);
                    return true;
                case "MeshType":
                case "Crop":
                    Mesh(c, t);
                    return true;
                case "AlignVariants":
                    Align(c, t);
                    return true;
            }

            Label(c, SVCLoc.T("(この項目の図はありません)", "(no picture for this item)"), Dim);
            return false;
        }

        // ------------------------------------------------------------------ 部品
        static void Box(Rect r, Color col) => EditorGUI.DrawRect(r, col);

        static void Frame(Rect r, Color col, float w = 1)
        {
            Box(new Rect(r.x, r.y, r.width, w), col);
            Box(new Rect(r.x, r.yMax - w, r.width, w), col);
            Box(new Rect(r.x, r.y, w, r.height), col);
            Box(new Rect(r.xMax - w, r.y, w, r.height), col);
        }

        static void Line(Color col, float w, params Vector2[] pts)
        {
            Handles.BeginGUI();
            var old = Handles.color;
            Handles.color = col;
            Handles.DrawAAPolyLine(w, Array.ConvertAll(pts, v => (Vector3)v));
            Handles.color = old;
            Handles.EndGUI();
        }

        static void Arrow(Vector2 a, Vector2 b, Color col)
        {
            Line(col, 2.5f, a, b);
            var d = (b - a).normalized;
            var n = new Vector2(-d.y, d.x);
            Line(col, 2.5f, b - d * 8 + n * 5, b, b - d * 8 - n * 5);
        }

        static GUIStyle s_label;

        static void Label(Rect r, string text, Color col, TextAnchor anchor = TextAnchor.MiddleCenter)
        {
            s_label ??= new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
            s_label.alignment = anchor;
            s_label.normal.textColor = col;
            GUI.Label(r, text, s_label);
        }

        static Rect Square(Rect c, float cx, float cy, float size) => new Rect(c.x + c.width * cx - size / 2, c.y + c.height * cy - size / 2, size, size);

        static float Ease(float x) => x * x * (3 - 2 * x);

        /// <summary>小さな「服」の絵 (色違いの代わり)。</summary>
        static void Garment(Rect r, Color body, bool badge = false, bool mirrored = false)
        {
            Box(new Rect(r.x + r.width * 0.25f, r.y + r.height * 0.15f, r.width * 0.5f, r.height * 0.8f), body);
            Box(new Rect(r.x, r.y + r.height * 0.15f, r.width * 0.25f, r.height * 0.45f), body * 0.85f);
            Box(new Rect(r.xMax - r.width * 0.25f, r.y + r.height * 0.15f, r.width * 0.25f, r.height * 0.45f), body * 0.85f);
            Box(new Rect(r.x + r.width * 0.42f, r.y + r.height * 0.15f, r.width * 0.16f, r.height * 0.12f), Ink);
            if (badge) Box(new Rect(r.x + r.width * (mirrored ? 0.55f : 0.3f), r.y + r.height * 0.4f, r.width * 0.15f, r.height * 0.15f), Yellow);
        }

        // ------------------------------------------------------------------ 絵
        static void Trials(Rect c, float t)
        {
            // 何通りか試して、目標の線を越えるうち一番小さいものを選ぶ
            int n = 5;
            float goal = c.y + c.height * 0.35f;
            Line(Green, 1.5f, new Vector2(c.x, goal), new Vector2(c.xMax, goal));
            Label(new Rect(c.x, goal - 16, 80, 14), SVCLoc.T("目標の画質", "target"), Green, TextAnchor.MiddleLeft);
            float[] q = { 0.25f, 0.5f, 0.8f, 0.7f, 0.9f };
            float[] size = { 0.3f, 0.45f, 0.6f, 0.5f, 0.85f };
            int shown = Mathf.Min(n, 1 + (int)(t * 1.25f * n));
            float bw = c.width / (n * 2f);
            for (int i = 0; i < shown; i++)
            {
                float x = c.x + bw * (0.5f + i * 2);
                float h = c.height * q[i];
                bool pick = i == 3 && t > 0.8f;
                Box(new Rect(x, c.yMax - h, bw, h), pick ? Green : Blue * 0.8f);
                Label(new Rect(x - 10, c.yMax - h - 14, bw + 20, 14), $"{size[i] * 100:0} KB", Dim);
            }

            Label(new Rect(c.x, c.yMax + 2, c.width, 14), SVCLoc.T("高さ = 画質。目標を越えるうち一番小さいものを選ぶ", "Height = quality. Picks the smallest above the target"), Ink);
        }

        static void QualityBars(Rect c, float t)
        {
            float w = c.width / 2 - 10;
            var a = new Rect(c.x, c.y + 10, w, c.height - 30);
            var b = new Rect(c.x + w + 20, c.y + 10, w, c.height - 30);
            Garment(a, Cloth);
            Garment(b, Cloth);
            // 目安 (ふつうの ASTC) はにじみ、このセットはくっきり
            for (int i = 0; i < 6; i++)
                Box(new Rect(b.x + (i * 37 % 100) / 100f * b.width, b.y + (i * 53 % 100) / 100f * b.height, 4, 4), new Color(1, 1, 1, 0.35f));
            Label(new Rect(a.x, a.yMax, a.width, 16), SVCLoc.T("このセット", "this set"), Ink);
            Label(new Rect(b.x, b.yMax, b.width, 16), SVCLoc.T("目安 (ふつうの ASTC)", "reference (plain ASTC)"), Ink);
        }

        static void AstcBlocks(Rect c, float t)
        {
            // ブロックが大きいほど 1 画素あたりのデータが少なく (小さく)、細部が粗くなる
            int[] sizes = { 4, 6, 8, 12 };
            int si = (int)(t * sizes.Length) % sizes.Length;
            int b = sizes[si];
            var img = new Rect(c.x, c.y, c.height, c.height);
            Garment(img, Cloth, true);
            float cell = img.width / 48f * b;
            for (float x = img.x; x < img.xMax; x += cell) Box(new Rect(x, img.y, 1, img.height), new Color(1, 1, 1, 0.4f));
            for (float y = img.y; y < img.yMax; y += cell) Box(new Rect(img.x, y, img.width, 1), new Color(1, 1, 1, 0.4f));
            var txt = new Rect(img.xMax + 10, c.y, c.width - img.width - 10, c.height);
            Label(txt, $"ASTC {b}x{b}\n{128f / (b * b):0.00} bit / px\n" + SVCLoc.T(b <= 4 ? "細かい・大きい" : b >= 10 ? "粗い・小さい" : "ふつう", b <= 4 ? "fine, large" : b >= 10 ? "coarse, small" : "medium"), Ink);
        }

        static void Palette(Rect c, float t, bool snap)
        {
            // インデックス (場所) → パレット (色)。丸めるならマスの中心で読む
            int g = 8;
            var p = new Rect(c.xMax - c.height, c.y, c.height, c.height);
            float cs = p.width / g;
            for (int y = 0; y < g; y++)
                for (int x = 0; x < g; x++)
                    Box(new Rect(p.x + x * cs, p.y + y * cs, cs - 1, cs - 1), Color.HSVToRGB((x / (float)g + 0.6f) % 1f, 0.6f, 0.35f + 0.6f * y / g));
            var img = new Rect(c.x, c.y, c.height, c.height);
            Garment(img, Cloth);
            float fx = 2.4f + 3f * Mathf.PingPong(t * 2, 1), fy = 4.6f;
            var pos = new Vector2(p.x + (snap ? Mathf.Floor(fx) + 0.5f : fx) * cs, p.y + (snap ? Mathf.Floor(fy) + 0.5f : fy) * cs);
            Arrow(new Vector2(img.center.x, img.center.y), pos, Yellow);
            Frame(new Rect(pos.x - 3, pos.y - 3, 6, 6), Ink);
            Label(new Rect(img.xMax, c.yMax - 16, p.x - img.xMax, 16), SVCLoc.T("場所 → 色", "place → color"), Ink);
        }

        static void Dicing(Rect c, float t)
        {
            // 透明な所を除いて、ブロックだけをアトラスに詰める
            var img = new Rect(c.x, c.y, c.height, c.height);
            Garment(img, Cloth);
            int n = 6;
            float cs = img.width / n;
            var atlas = new Rect(c.xMax - c.height * 0.8f, c.y, c.height * 0.8f, c.height * 0.8f);
            Frame(atlas, Dim);
            int k = 0;
            float e = Ease(Mathf.Clamp01(t * 1.6f));
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    bool body = x >= 1 && x <= 4 || y < 3;
                    if (!body) continue;
                    var from = new Vector2(img.x + x * cs, img.y + y * cs);
                    var to = new Vector2(atlas.x + (k % 5) * cs * 0.8f, atlas.y + (k / 5) * cs * 0.8f);
                    var at = Vector2.Lerp(from, to, e);
                    Frame(new Rect(at.x, at.y, cs * Mathf.Lerp(1, 0.8f, e) - 1, cs * Mathf.Lerp(1, 0.8f, e) - 1), Yellow);
                    k++;
                }

            Label(new Rect(atlas.x, atlas.yMax, atlas.width, 16), SVCLoc.T("アトラス", "atlas"), Ink);
        }

        static void Share(Rect c, float t, string key)
        {
            // 似ているブロックは、1 つだけ記録して指し示す
            float s = c.height * 0.6f;
            var a = new Rect(c.x + 10, c.y + 10, s, s);
            var b = new Rect(c.xMax - s - 10, c.y + 10, s, s);
            Box(a, Cloth);
            Box(b, Cloth);
            Box(new Rect(a.x + s * 0.2f, a.y + s * 0.3f, s * 0.6f, s * 0.1f), Ink);
            Box(new Rect(b.x + s * 0.2f, b.y + s * 0.3f + (key == "NoiseTolerance" ? 2 : 0), s * 0.6f, s * 0.1f), Ink);
            if (key == "ShareCenterLooseness")
            {
                // 辺 (つなぎ目) は厳しく、中心は緩く
                Frame(b, Red, 3);
                Box(new Rect(b.center.x - s * 0.15f, b.center.y - s * 0.15f, s * 0.3f, s * 0.3f), new Color(0.3f, 0.85f, 0.4f, 0.5f));
                Label(new Rect(c.x, c.yMax - 14, c.width, 14), SVCLoc.T("赤 = つなぎ目は厳しく / 緑 = 中心は緩く", "red = strict seams / green = loose center"), Ink);
                return;
            }

            if (t > 0.3f)
            {
                Arrow(new Vector2(b.x, b.center.y), new Vector2(a.xMax, a.center.y), Green);
                Frame(a, Green, 2);
                Frame(b, Yellow, 2);
            }

            Label(new Rect(c.x, c.yMax - 14, c.width, 14),
                key == "ReuseTolerance" ? SVCLoc.T("どの画素も、差 (目立ち度) が上限以下なら共有", "Shared if every pixel's difference (visibility) is within the limit")
                : key == "NoiseTolerance" ? SVCLoc.T("1 画素のずれ・点は少なめに数える", "1-pixel offsets and dots count less")
                : SVCLoc.T("黄 (共有先) は 緑 (共有元) の絵で描く", "yellow (copy) is drawn with green (source)"), Ink);
        }

        static void Fidelity(Rect c, float t)
        {
            // オリジナル維持度: 高いと元の見た目のまま、低いと細かな差を無視して共有を増やす
            float v = Mathf.PingPong(t * 2, 1);
            int shared = Mathf.RoundToInt(Mathf.Lerp(8, 2, v));
            float s = c.width / 10f;
            for (int i = 0; i < 10; i++)
            {
                var b = new Rect(c.x + i * s + 1, c.y + 10, s - 2, s - 2);
                Box(b, Cloth);
                if (i < shared) Frame(b, Yellow, 2);
            }

            Box(new Rect(c.x, c.y + c.height * 0.6f, c.width, 4), Dim);
            Box(new Rect(c.x + c.width * v - 3, c.y + c.height * 0.6f - 5, 6, 14), Ink);
            Label(new Rect(c.x, c.y + c.height * 0.6f + 10, c.width, 16),
                SVCLoc.T($"オリジナル維持度 {v * 100:0}: 共有 {shared} / 10", $"Original fidelity {v * 100:0}: {shared} of 10 shared"), Ink);
            Label(new Rect(c.x, c.yMax - 14, c.width, 14), SVCLoc.T("低いほど陰影の違いを無視して共有 (つなぎ目は面に沿ってなじませる)", "Lower ignores shading differences (seams blended along surfaces)"), Dim);
        }

        static void Mirror(Rect c, float t, bool flip)
        {
            var img = new Rect(c.x + c.width / 2 - c.height / 2, c.y, c.height, c.height);
            Garment(img, Cloth, true, false);
            Line(Green, 1.5f, new Vector2(img.center.x, img.y), new Vector2(img.center.x, img.yMax));
            float e = Ease(Mathf.PingPong(t * 2, 1));
            // 左半分を反転して右へ重ねる
            var half = new Rect(img.x, img.y, img.width / 2, img.height);
            var ghost = new Rect(Mathf.Lerp(half.x, img.center.x, e), half.y, half.width, half.height);
            Frame(ghost, Yellow, 2);
            Frame(new Rect(img.x + img.width * 0.3f - 2, img.y + img.height * 0.4f - 2, img.width * 0.15f + 4, img.height * 0.15f + 4), Red, 2);
            Label(new Rect(c.x, c.yMax - 14, c.width, 14), flip
                ? SVCLoc.T("赤い塊 (違う所) 以外は、反対側の反転そのものにする", "Everything except the red blob becomes the mirror of the other side")
                : SVCLoc.T("赤い塊 (目立つ違い) にかからない所は、反対側を反転して共有", "Areas away from the red blob share the mirrored other side"), Ink);
        }

        static void Blend(Rect c, float t)
        {
            // なじませ幅: 境目の色を何画素かけて移すか
            int w = 1 + (int)(Mathf.PingPong(t * 2, 1) * 8);
            int n = 24;
            float cs = c.width / n;
            for (int i = 0; i < n; i++)
            {
                float f = Mathf.Clamp01((i - (n / 2 - w / 2f)) / Mathf.Max(1, w));
                Box(new Rect(c.x + i * cs, c.y + 10, cs, c.height * 0.5f), Color.Lerp(Cloth, Cloth * 1.4f, f));
            }

            Label(new Rect(c.x, c.y + c.height * 0.5f + 14, c.width, 16), SVCLoc.T($"なじませ幅 {w} px", $"blend width {w} px"), Ink);
            Label(new Rect(c.x, c.yMax - 14, c.width, 14), SVCLoc.T("共有したブロックのつなぎ目・違う塊のまわりに使う", "Used at shared-block seams and around differing blobs"), Dim);
        }

        static void Badge(Rect c, float t)
        {
            // 色違いごとに違う所 (バッジ) は、その色違い専用のブロックにする
            float s = c.height * 0.8f;
            var a = new Rect(c.x, c.y, s, s);
            var b = new Rect(c.x + s + 20, c.y, s, s);
            Garment(a, Cloth);
            Garment(b, Cloth2, true);
            if (t > 0.4f)
            {
                var badge = new Rect(b.x + s * 0.3f - 3, b.y + s * 0.4f - 3, s * 0.15f + 6, s * 0.15f + 6);
                Frame(badge, Ink, 2);
                Label(new Rect(b.xMax + 6, c.y, c.width - (b.xMax - c.x) - 6, s), SVCLoc.T("この色違いだけ違う → 専用のブロック", "Only this variant differs → its own block"), Ink, TextAnchor.MiddleLeft);
            }
        }

        static void Shrink(Rect c, float t)
        {
            // なだらかな所は低い解像度で記録して、描くときに引き伸ばす
            float s = c.height * 0.7f;
            var a = new Rect(c.x, c.y, s, s);
            for (int i = 0; i < 8; i++) Box(new Rect(a.x, a.y + i * s / 8, s, s / 8 + 1), Color.Lerp(Cloth, Cloth * 1.5f, i / 7f));
            float e = Ease(Mathf.PingPong(t * 2, 1));
            float sm = Mathf.Lerp(s, s * 0.4f, e);
            var b = new Rect(a.xMax + 30, c.y, sm, sm);
            for (int i = 0; i < 4; i++) Box(new Rect(b.x, b.y + i * sm / 4, sm, sm / 4 + 1), Color.Lerp(Cloth, Cloth * 1.5f, i / 3f));
            Frame(b, Red, 2);
            Label(new Rect(c.x, c.yMax - 14, c.width, 14), SVCLoc.T("引き伸ばしても色の差が許容色変化量 (ΔE) 以内なら縮小", "Shrunk if stretching back changes colors by at most the allowed ΔE"), Ink);
        }

        static void Magnify(Rect c, float t)
        {
            // 細かい所は 2 倍の解像度で記録する (圧縮のにじみが目立たない)
            float s = c.height * 0.5f;
            var a = new Rect(c.x, c.y + 10, s, s);
            Box(a, Cloth);
            Line(Ink, 2, new Vector2(a.x, a.yMax), new Vector2(a.xMax, a.y));
            float e = Ease(Mathf.PingPong(t * 2, 1));
            float sb = Mathf.Lerp(s, s * 2, e);
            var b = new Rect(a.xMax + 30, c.y, sb, sb);
            Box(b, Cloth);
            Line(Ink, 2, new Vector2(b.x, b.yMax), new Vector2(b.xMax, b.y));
            Frame(b, Blue, 2);
            Label(new Rect(c.x, c.yMax - 14, c.width, 14), SVCLoc.T("情報量の多い所を 2 倍で記録 (輪郭はなめらかに補間)", "Detailed areas stored at 2× (edges interpolated smoothly)"), Ink);
        }

        static void Filter(Rect c, float t)
        {
            float s = c.height * 0.8f;
            var a = new Rect(c.x, c.y, s, s);
            var b = new Rect(c.x + s + 20, c.y, s, s);
            int n = 4;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var col = (x + y) % 2 == 0 ? Cloth : Cloth2;
                    Box(new Rect(a.x + x * s / n, a.y + y * s / n, s / n, s / n), col);
                }

            int m = 16;
            for (int y = 0; y < m; y++)
                for (int x = 0; x < m; x++)
                {
                    float u = (x + 0.5f) / m * n - 0.5f, v = (y + 0.5f) / m * n - 0.5f;
                    float f = Mathf.Abs(Mathf.Sin(u * Mathf.PI / 2 + v * Mathf.PI / 2));
                    Box(new Rect(b.x + x * s / m, b.y + y * s / m, s / m + 1, s / m + 1), Color.Lerp(Cloth, Cloth2, 1 - f));
                }

            Label(new Rect(a.x, a.yMax, a.width, 14), SVCLoc.T("ポイント", "point"), Ink);
            Label(new Rect(b.x, b.yMax, b.width, 14), SVCLoc.T("バイリニア", "bilinear"), Ink);
        }

        static void Optimize(Rect c, float t)
        {
            float s = c.height * 0.8f;
            var a = new Rect(c.x, c.y, s, s);
            var b = new Rect(c.x + s + 20, c.y, s, s);
            Box(a, Cloth);
            Box(b, Cloth);
            var rnd = new System.Random(3);
            for (int i = 0; i < 40; i++)
            {
                float x = (float)rnd.NextDouble() * (s - 3), y = (float)rnd.NextDouble() * (s - 3);
                Box(new Rect(a.x + x, a.y + y, 3, 3), Cloth * (0.8f + 0.4f * (float)rnd.NextDouble()));
            }

            Label(new Rect(a.x, a.yMax, a.width, 14), SVCLoc.T("元 (ノイズ)", "source (noise)"), Ink);
            Label(new Rect(b.x, b.yMax, b.width, 14), SVCLoc.T("加工後 (均した)", "optimized (smoothed)"), Ink);
        }

        static void Mesh(Rect c, float t)
        {
            float s = c.height * 0.8f;
            var a = new Rect(c.x, c.y, s, s);
            var b = new Rect(c.x + s + 20, c.y, s, s);
            Garment(a, Cloth);
            Garment(b, Cloth);
            Frame(a, Red, 2);
            for (int i = 0; i < 4; i++) Frame(new Rect(b.x + (i == 0 ? 0 : b.width * 0.25f), b.y + b.height * (0.15f + i * 0.2f), i == 0 ? b.width : b.width * 0.5f, b.height * 0.2f), Green, 1);
            Label(new Rect(a.x, a.yMax, a.width, 14), "Full Rect", Ink);
            Label(new Rect(b.x, b.yMax, b.width, 14), "Tight", Ink);
        }

        static void Align(Rect c, float t)
        {
            float s = c.height * 0.8f;
            var a = new Rect(c.x, c.y, s, s);
            float e = Ease(Mathf.PingPong(t * 2, 1));
            var b = new Rect(c.x + Mathf.Lerp(12, 0, e), c.y + Mathf.Lerp(8, 0, e), s, s);
            Garment(a, Cloth);
            Frame(b, Cloth2, 2);
            Label(new Rect(c.x + s + 10, c.y, c.width - s - 10, s), SVCLoc.T("ずれた色違いを 1 枚目に合わせる", "Aligns shifted variants to the first one"), Ink, TextAnchor.MiddleLeft);
        }
    }
}
