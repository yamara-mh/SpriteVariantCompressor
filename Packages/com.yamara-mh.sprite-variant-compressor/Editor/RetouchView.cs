using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 手直しした所だけを拡大して並べる表示 (手直し前・手直し後・描画結果)。.svcset に入っているのは手直しの座標だけで、
    /// 絵は開いている間だけ元画像から作る (保存しない)。
    /// </summary>
    internal static class RetouchView
    {
        const int PerPage = 8, Margin = 12;
        static bool s_open;
        static int s_variant, s_page;
        static readonly Dictionary<(Texture2D raw, string items, int k), Texture2D> Cache = new Dictionary<(Texture2D, string, int), Texture2D>();

        [Serializable]
        sealed class Items
        {
            public List<SVCRetouch> items;
        }

        /// <summary>色違い k の、比較で正しいものとして使う元画像 (手直しがあれば当てたもの。無ければ元画像そのまま)。</summary>
        internal static Texture2D Source(SvcSetData data, int k)
        {
            var raw = k < data.sourcePaths.Length ? SVCInspectorGUI.RawSource(data.sourcePaths[k]) : null;
            var list = data.settings?.retouch;
            if (raw == null || !raw.isReadable || list == null || !list.Any(r => Changes(r, k, raw.width, raw.height))) return raw;
            var key = (raw, JsonUtility.ToJson(new Items { items = list }), k);
            if (Cache.TryGetValue(key, out var t) && t != null) return t;
            if (Cache.Count >= 32)
            {
                foreach (var old in Cache.Values)
                    if (old != null) UnityEngine.Object.DestroyImmediate(old);
                Cache.Clear();
            }

            t = new Texture2D(raw.width, raw.height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            t.SetPixels32(Retouch.Apply(raw.GetPixels32(), raw.width, raw.height, list, k));
            t.Apply(false, false);
            Cache[key] = t;
            return t;
        }

        static bool Changes(SVCRetouch r, int k, int W, int H) => r.Paints && Shows(r, k, W, H);

        static bool Shows(SVCRetouch r, int k, int W, int H) => r.tool != "keep" && r.strength > 0 && (r.variant < 0 || r.variant == k) && Retouch.Check(r, W, H) == null;

        /// <summary>手直しの範囲とそのまわり (画像座標。左上が原点)。</summary>
        internal static RectInt Box(SVCRetouch r, int W, int H)
        {
            bool line = r.tool == "line";
            float hw = line ? r.width / 2 : 0;
            float x0 = line ? Math.Min(r.x, r.x2) - hw : r.x, x1 = line ? Math.Max(r.x, r.x2) + 1 + hw : r.x + r.w;
            float y0 = line ? Math.Min(r.y, r.y2) - hw : r.y, y1 = line ? Math.Max(r.y, r.y2) + 1 + hw : r.y + r.h;
            int bx = Mathf.Clamp(Mathf.FloorToInt(x0) - Margin, 0, W - 1), by = Mathf.Clamp(Mathf.FloorToInt(y0) - Margin, 0, H - 1);
            return new RectInt(bx, by, Mathf.Clamp(Mathf.CeilToInt(x1) + Margin, bx + 1, W) - bx, Mathf.Clamp(Mathf.CeilToInt(y1) + Margin, by + 1, H) - by);
        }

        /// <param name="rendered">描画結果 (色違いごと。作れなければ null)。表示を開いているときだけ呼ぶ。</param>
        internal static void Draw(SvcSetData data, bool smooth, Func<Texture2D[]> rendered)
        {
            var list = data.settings?.retouch;
            int K = data.VariantCount;
            if (data.isPreview || list == null || K == 0 || !list.Any(r => r.tool != "keep")) return;
            EditorGUILayout.Space(4);
            s_open = EditorGUILayout.Foldout(s_open, new GUIContent(SVCLoc.T($"手直しした箇所の拡大 ({list.Count(r => r.tool != "keep")} か所)", $"Retouched spots, enlarged ({list.Count(r => r.tool != "keep")})"),
                SVCLoc.T("元画像を手直しした箇所だけを拡大して、手直し前・手直し後・描画結果を並べます。絵は保存せず、開いている間だけ作ります。",
                    "Shows only the retouched spots, enlarged: before, after and rendered. Nothing is saved; the pictures are made only while this is open.")), true);
            if (!s_open) return;

            s_variant = Mathf.Clamp(s_variant, 0, K - 1);
            if (K > 1)
                s_variant = EditorGUILayout.Popup(SVCLoc.T("色違い", "Variant"), s_variant, data.variantNames.Select((n, i) => $"{i + 1}: {n}".Replace('/', '∕')).ToArray());
            var before = s_variant < data.sourcePaths.Length ? SVCInspectorGUI.RawSource(data.sourcePaths[s_variant]) : null;
            if (before == null || !before.isReadable)
            {
                EditorGUILayout.LabelField(SVCLoc.T("元画像を読めないので表示できません。", "Cannot show: the source image is not readable."), EditorStyles.wordWrappedMiniLabel);
                return;
            }

            int W = before.width, H = before.height;
            var items = Enumerable.Range(0, list.Count).Where(i => Shows(list[i], s_variant, W, H)).ToArray();
            if (items.Length == 0)
            {
                EditorGUILayout.LabelField(SVCLoc.T("この色違いに手直しはありません。", "This variant has no retouches."), EditorStyles.miniLabel);
                return;
            }

            var after = Source(data, s_variant);
            var all = rendered();
            var drawn = all != null && s_variant < all.Length ? all[s_variant] : null;
            var cols = new List<(string name, Texture2D tex)> { (SVCLoc.T("手直し前", "Before"), before), (SVCLoc.T("手直し後", "After"), after) };
            if (drawn != null) cols.Add((SVCLoc.T("描画結果", "Rendered"), drawn));

            int pages = (items.Length + PerPage - 1) / PerPage;
            s_page = Mathf.Clamp(s_page, 0, pages - 1);
            if (pages > 1)
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(s_page == 0))
                        if (GUILayout.Button("◀", EditorStyles.miniButton, GUILayout.Width(28))) s_page--;
                    GUILayout.Label($"{s_page + 1} / {pages}", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    using (new EditorGUI.DisabledScope(s_page == pages - 1))
                        if (GUILayout.Button("▶", EditorStyles.miniButton, GUILayout.Width(28))) s_page++;
                    GUILayout.FlexibleSpace();
                }

            const float Gap = 4, MaxSide = 220;
            float avail = Mathf.Max(96, SpriteVariantBuilderWindow.ViewWidth - 40);
            float colW = Mathf.Min(MaxSide, (avail - Gap * (cols.Count - 1)) / cols.Count);
            foreach (int i in items.Skip(s_page * PerPage).Take(PerPage))
            {
                var r = list[i];
                var b = Box(r, W, H);
                EditorGUILayout.LabelField($"{i}: {r.tool} ({r.x:0}, {r.y:0})" + (string.IsNullOrEmpty(r.note) ? "" : "  " + r.note), EditorStyles.miniLabel);
                float zoom = Mathf.Min(colW / b.width, MaxSide / b.height);
                var line = GUILayoutUtility.GetRect(avail, b.height * zoom + 16);
                if (Event.current.type != EventType.Repaint) continue;
                for (int c = 0; c < cols.Count; c++)
                {
                    var rect = new Rect(line.x + c * (colW + Gap), line.y, b.width * zoom, b.height * zoom);
                    EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f));
                    cols[c].tex.filterMode = smooth ? FilterMode.Bilinear : FilterMode.Point;
                    GUI.DrawTextureWithTexCoords(rect, cols[c].tex, new Rect(b.x / (float)W, 1 - b.yMax / (float)H, b.width / (float)W, b.height / (float)H), true);
                    GUI.Label(new Rect(rect.x, rect.yMax, colW, 16), cols[c].name, EditorStyles.miniLabel);
                }
            }
        }
    }
}
