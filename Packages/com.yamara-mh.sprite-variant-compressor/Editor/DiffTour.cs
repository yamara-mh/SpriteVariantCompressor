using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 結果のタブの「元画像との差が大きい所」: DiffSpots が見つけた所を 1 つずつ拡大して見せ、その違いに効きそうな設定を、押すと値が変わるボタンで並べる。
    /// 値は編集中の設定 (SVCDraft) に入り、ビルドで反映される。もう一度押すと、ビルドしたときの値に戻る。
    /// </summary>
    internal static class DiffTour
    {
        const string OpenKey = "SpriteVariantCompressor.Open.diffTour";
        const int MaxFixes = 7, Margin = 12, MinView = 56;

        sealed class State
        {
            public string key;                 // どのビルドの結果か
            public List<DiffSpots.Spot> spots; // null = まだ探していない
            public int index;
            public bool auto;                  // 一度探したセットは、作り直したら続けて探す
            public DiffSpots.Spot watch;       // 直そうとした所 (設定のボタンを押したときに見ていた所)
            public float before = float.NaN, after = float.NaN;
        }

        static readonly Dictionary<string, State> States = new Dictionary<string, State>();

        static string KeyOf(SvcSetData d) => d.inputHash + "/" + d.buildTime;

        static State StateOf(string path, SvcSetData data)
        {
            if (!States.TryGetValue(path, out var s)) States[path] = s = new State();
            return s;
        }

        /// <summary>差の大きい所を探す (続けて、直そうとした所の前後の差も測る)。</summary>
        internal static void Search(string path, SvcSetData data)
        {
            var s = StateOf(path, data);
            s.key = KeyOf(data);
            s.auto = true;
            s.index = 0;
            s.after = float.NaN;
            try
            {
                EditorUtility.DisplayProgressBar("Sprite Variant Compressor", SVCLoc.T("差の大きい箇所を探しています…", "Looking for differences…"), 0.5f);
                var drawn = SVCInspectorGUI.RenderedTextures(data);
                s.spots = drawn == null ? new List<DiffSpots.Spot>() : DiffSpots.Find(data, drawn);
                if (s.watch != null && drawn != null && s.watch.variant < drawn.Length) s.after = DiffSpots.Measure(data, s.watch.variant, drawn[s.watch.variant], s.watch.rect);
                if (float.IsNaN(s.after)) s.watch = null;
                // 直そうとした所がまだ残っていれば、そこから見せる
                int same = s.watch == null ? -1 : s.spots.FindIndex(t => (t.variant == s.watch.variant || t.also.Contains(s.watch.variant)) && DiffSpots.Overlap(t.rect, s.watch.rect) > 0.5f);
                if (same >= 0) s.index = same;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                s.spots = new List<DiffSpots.Spot>();
            }
            finally
            {
                Flip.ClearCache();
                EditorUtility.ClearProgressBar();
            }
        }

        internal static void Draw(string path, SvcSetData data, SVCSettingsGUI gui, SVCDraft draft, Action repaint)
        {
            if (!SVCInspectorGUI.CanRender(data)) return;
            EditorGUILayout.Space(4);
            bool was = EditorPrefs.GetBool(OpenKey, true);
            bool open = EditorGUILayout.Foldout(was, new GUIContent(SVCLoc.T("元画像との差が大きい箇所", "Where the result differs most"),
                SVCLoc.T("元画像と描画結果を見比べて、差の大きい箇所を順番に見せます。効きそうな設定のボタンを押すと、設定の値が変わります (反映はビルドのとき)。",
                    "Compares each original with the result and steps through the places that differ most. The buttons change settings likely to help (applied when you build).")), true, EditorStyles.foldoutHeader);
            if (open != was) EditorPrefs.SetBool(OpenKey, open);
            if (!open) return;

            var s = StateOf(path, data);
            bool found = s.spots != null && s.key == KeyOf(data);
            if (!found)
            {
                // 描いている途中で重い計算をしない。前に探したセットは、作り直したら自動で探す
                void Later() => EditorApplication.delayCall += () =>
                {
                    if (s.key != KeyOf(data) || s.spots == null) Search(path, data);
                    repaint();
                };
                if (s.auto)
                {
                    if (Event.current.type == EventType.Repaint) Later();
                    GUILayout.Label(SVCLoc.T("差の大きい箇所を探しています…", "Looking for differences…"), EditorStyles.miniLabel);
                }
                else if (GUILayout.Button(SVCLoc.T("差の大きい箇所を探す", "Find the largest differences"), GUILayout.Height(24))) Later();
                return;
            }

            DrawWatch(s);
            if (s.spots.Count == 0)
            {
                EditorGUILayout.HelpBox(SVCLoc.T("とくに差の大きい箇所はありません。", "No place differs noticeably."), MessageType.Info);
                return;
            }

            s.index = Mathf.Clamp(s.index, 0, s.spots.Count - 1);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("◀", GUILayout.Width(36), GUILayout.Height(22))) s.index = (s.index + s.spots.Count - 1) % s.spots.Count;
                GUILayout.Label($"{s.index + 1} / {s.spots.Count}", new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter }, GUILayout.Width(60), GUILayout.Height(22));
                if (GUILayout.Button("▶", GUILayout.Width(36), GUILayout.Height(22))) s.index = (s.index + 1) % s.spots.Count;
                GUILayout.Space(8);
                var now = s.spots[s.index];
                string also = now.also.Count == 0 ? "" : SVCLoc.T($"  (ほか {now.also.Count} 枚も同じ箇所)", $"  (+{now.also.Count} more variants)");
                GUILayout.Label(new GUIContent(Name(data, now.variant) + also, string.Join("\n", new[] { now.variant }.Concat(now.also).Select(k => Name(data, k)))), GUILayout.Height(22));
                GUILayout.FlexibleSpace();
                GUILayout.Label(new GUIContent(SVCLoc.T($"差 {now.diff:0.00}", $"diff {now.diff:0.00}"),
                    SVCLoc.T("見て気づく差 (FLIP) の、この範囲の平均。0 = 同じ、1 = まったく違う", "Average visible difference (FLIP) in this area. 0 = same, 1 = completely different")), GUILayout.Height(22));
            }

            var spot = s.spots[s.index];
            var raw = RetouchView.Source(data, spot.variant);
            var all = SVCInspectorGUI.RenderedTextures(data);
            var drawn = all != null && spot.variant < all.Length ? all[spot.variant] : null;
            if (!DiffSpots.Comparable(raw, drawn))
            {
                EditorGUILayout.LabelField(SVCLoc.T("元画像を読めないので表示できません。", "Cannot show: the source image is not readable."), EditorStyles.wordWrappedMiniLabel);
                return;
            }

            float avail = Mathf.Max(160, SpriteVariantBuilderWindow.ViewWidth - 40);
            DrawCrops(spot, raw, drawn, SVCInspectorGUI.DiffTexture(raw, drawn), avail);
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawWhole(s, spot, raw, Mathf.Clamp(avail * 0.24f, 60, 130));
                GUILayout.Space(6);
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(DiffSpots.LookText(spot) + SVCLoc.T("。", ". ") + DiffSpots.PlaceText(spot, data) + SVCLoc.T("。", "."), EditorStyles.wordWrappedLabel);
                    DrawFixes(s, spot, data, gui, draft, raw.width, raw.height);
                }
            }
        }

        static string Name(SvcSetData data, int k) => data.variantNames != null && k < data.variantNames.Length ? data.variantNames[k] : "#" + k;

        /// <summary>前に直そうとした所が、作り直してどうなったか。</summary>
        static void DrawWatch(State s)
        {
            if (s.watch == null || float.IsNaN(s.after)) return;
            float d = s.after - s.before;
            string how = d < -0.05f * s.before ? SVCLoc.T("良くなりました", "improved") : d > 0.05f * s.before ? SVCLoc.T("悪くなりました", "got worse") : SVCLoc.T("ほとんど変わりません", "barely changed");
            EditorGUILayout.HelpBox(SVCLoc.T($"前に直そうとした箇所: 差 {s.before:0.000} → {s.after:0.000} ({how})", $"The place you tried to fix: diff {s.before:0.000} → {s.after:0.000} ({how})"), MessageType.None);
        }

        static void DrawCrops(DiffSpots.Spot spot, Texture2D raw, Texture2D drawn, Texture2D diff, float avail)
        {
            int W = raw.width, H = raw.height;
            // 範囲に余裕を付け、狭すぎるときは広げて、まわりも見えるようにする
            int w = Mathf.Min(W, Mathf.Max(MinView, spot.rect.width + Margin * 2)), h = Mathf.Min(H, Mathf.Max(MinView, spot.rect.height + Margin * 2));
            int x = Mathf.Clamp(spot.rect.x + spot.rect.width / 2 - w / 2, 0, W - w), y = Mathf.Clamp(spot.rect.y + spot.rect.height / 2 - h / 2, 0, H - h);
            const float Gap = 4;
            float col = (avail - Gap * 2) / 3, zoom = Mathf.Min(col / w, 260f / h);
            var line = GUILayoutUtility.GetRect(avail, h * zoom + 16);
            if (Event.current.type != EventType.Repaint) return;
            var cols = new[] { (SVCLoc.T("元画像", "Original"), raw), (SVCLoc.T("描画結果", "Rendered"), drawn), (SVCLoc.T("差 ×4", "Diff ×4"), diff) };
            for (int c = 0; c < 3; c++)
            {
                var r = new Rect(line.x + c * (col + Gap), line.y, w * zoom, h * zoom);
                EditorGUI.DrawRect(r, new Color(0.5f, 0.5f, 0.5f));
                if (cols[c].Item2 != null)
                {
                    cols[c].Item2.filterMode = FilterMode.Point;
                    GUI.DrawTextureWithTexCoords(r, cols[c].Item2, new Rect(x / (float)W, 1 - (y + h) / (float)H, w / (float)W, h / (float)H), true);
                }

                Frame(new Rect(r.x + (spot.rect.x - x) * zoom, r.y + (spot.rect.y - y) * zoom, spot.rect.width * zoom, spot.rect.height * zoom), new Color(1f, 0.85f, 0.1f, 0.9f));
                GUI.Label(new Rect(r.x, r.yMax, col, 16), cols[c].Item1, EditorStyles.miniLabel);
            }
        }

        /// <summary>絵の全体と、見つけた所の枠。枠を押すと、そこへ移る。</summary>
        static void DrawWhole(State s, DiffSpots.Spot spot, Texture2D raw, float width)
        {
            float z = Mathf.Min(width / raw.width, 170f / raw.height);
            var r = GUILayoutUtility.GetRect(raw.width * z, raw.height * z, GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(false));
            Rect On(DiffSpots.Spot t) => new Rect(r.x + t.rect.x * z - 1, r.y + t.rect.y * z - 1, t.rect.width * z + 2, t.rect.height * z + 2);
            bool Here(DiffSpots.Spot t) => t.variant == spot.variant || t.also.Contains(spot.variant);
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && ev.button == 0 && r.Contains(ev.mousePosition))
            {
                var near = s.spots.Where(Here).OrderBy(t => (On(t).center - ev.mousePosition).sqrMagnitude).First();
                s.index = s.spots.IndexOf(near);
                ev.Use();
                GUI.changed = true;
            }

            if (ev.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, new Color(0.5f, 0.5f, 0.5f));
            GUI.DrawTexture(r, raw, ScaleMode.StretchToFill, true);
            foreach (var t in s.spots.Where(t => t != spot && Here(t))) Frame(On(t), new Color(1f, 1f, 1f, 0.8f));
            Frame(On(spot), new Color(1f, 0.85f, 0.1f));
        }

        static void Frame(Rect r, Color c)
        {
            // 明るい絵でも暗い絵でも見えるように、外側に暗い線を添える
            var dark = new Color(0, 0, 0, 0.6f);
            Lines(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), dark);
            Lines(r, c);

            void Lines(Rect g, Color col)
            {
                EditorGUI.DrawRect(new Rect(g.x, g.y, g.width, 1), col);
                EditorGUI.DrawRect(new Rect(g.x, g.yMax - 1, g.width, 1), col);
                EditorGUI.DrawRect(new Rect(g.x, g.y, 1, g.height), col);
                EditorGUI.DrawRect(new Rect(g.xMax - 1, g.y, 1, g.height), col);
            }
        }

        static void DrawFixes(State s, DiffSpots.Spot spot, SvcSetData data, SVCSettingsGUI gui, SVCDraft draft, int W, int H)
        {
            var built = data.settings ?? new SpriteVariantBuildSettings();
            var list = new SVCHelp.List(built, null);
            DiffSpots.Fixes(spot, data, list);
            var fixes = gui.Fixes(built, list.items, MaxFixes);
            GUILayout.Label(SVCLoc.T("この違いに効きそうな設定 (押すと値が変わります。もう一度押すと戻ります)", "Settings likely to help (press to change, press again to undo)"), EditorStyles.wordWrappedMiniLabel);
            bool changed = false;
            foreach (var f in fixes)
            {
                string tip = f.item.reason + (f.locks ? SVCLoc.T("\n\n自動で変わらないように、この項目を固定します。", "\n\nThis setting gets locked so that it isn't changed automatically.") : "");
                var label = new GUIContent($"{(f.on ? "✔ " : "")}{f.name}:  {f.from} → {f.to}", tip);
                if (GUILayout.Toggle(f.on, label, EditorStyles.miniButton, GUILayout.MinHeight(20)) == f.on) continue;
                gui.Apply(f, built);
                changed = true;
            }

            // この所だけを直す: 記録のしかたの指定 (手直しの一覧に入る)。違い方に合う方を先に出す
            bool canMagnify = !data.HasParts && gui.CanMagnify && spot.place != DiffSpots.Place.Magnified;
            bool canOwn = !data.HasParts && !data.IsAddOn && !draft.settings.HasBase && !spot.own && data.VariantCount > 1 &&
                          (data.IsShared ? spot.variant != data.sharedBase : data.VariantCount <= SvcSetData.NarrowVariants);
            bool looksOther = spot.look == DiffSpots.Look.Color || spot.look == DiffSpots.Look.Shape;
            string best = SVCLoc.T("  (おすすめ)", "  (recommended)");
            if (looksOther && canOwn) OwnButton();
            if (canMagnify) MagnifyButton();
            if (!looksOther && canOwn) OwnButton();

            void OwnButton()
            {
                bool Mine(SVCRetouch t) => t.tool == "own" && t.by == "tour" && t.x == spot.rect.x && t.y == spot.rect.y && t.w == spot.rect.width && t.h == spot.rect.height;
                var who = new[] { spot.variant }.Concat(spot.also).Where(k => !data.IsShared || k != data.sharedBase).ToArray();
                bool on = draft.settings.retouch.Any(t => Mine(t) && t.variant == spot.variant);
                var label = new GUIContent((on ? "✔ " : "") + SVCLoc.T("この箇所を色違い特有にする", "Make this place variant-only") + (looksOther ? best : ""),
                    SVCLoc.T("ほかの色違いと見た目が異なる箇所に向いています。この範囲を、この色違い (同じ箇所に差のある色違いも含む) だけのブロックとして記録し、ほかの色違いの色・形に引きずられないようにします。同じ絵の箇所があれば、1 つの記録を使い回します。",
                        "Best where this variant looks different from the others. Stores this area as blocks only this variant uses (and other variants that differ at the same place), so the other variants' colors and shapes no longer affect it. Places with the same picture share one stored copy."));
                if (GUILayout.Toggle(on, label, EditorStyles.miniButton, GUILayout.MinHeight(20)) == on) return;
                gui.record?.Invoke();
                draft.settings.retouch.RemoveAll(t => Mine(t) && who.Contains(t.variant));
                if (!on)
                    draft.settings.retouch.AddRange(who.Select(k => new SVCRetouch
                    {
                        tool = "own", x = spot.rect.x, y = spot.rect.y, w = spot.rect.width, h = spot.rect.height, variant = k, by = "tour",
                        note = SVCLoc.T("差の大きい箇所", "large difference"),
                    }));
                changed = true;
            }

            void MagnifyButton()
            {
                var r = draft.settings.retouch.FirstOrDefault(t => t.tool == "magnify" && t.by == "tour" && t.variant == spot.variant && t.x == spot.rect.x && t.y == spot.rect.y);
                var label = new GUIContent((r != null ? "✔ " : "") + SVCLoc.T("この箇所だけ拡大記録する", "Magnify only this place") + (looksOther && canOwn ? "" : best),
                    SVCLoc.T("情報量が多く、圧縮で劣化している箇所に向いています。この範囲を高い解像度で記録します。絵全体の設定を変えるより、容量の増え方がずっと小さく済みます。「複雑な箇所を拡大記録」がオフなら、ほかの箇所はほとんど拡大しない値でオンにします。",
                        "Best for detailed areas degraded by compression. Stores this area at a higher resolution. It costs far less than changing a setting for the whole picture. If \"Magnify complex areas\" is off, it is turned on with values that hardly magnify anything else."));
                if (GUILayout.Toggle(r != null, label, EditorStyles.miniButton, GUILayout.MinHeight(20)) != (r != null))
                {
                    gui.record?.Invoke();
                    if (r != null)
                    {
                        draft.settings.retouch.Remove(r);
                        gui.UnmagnifyPlaces(built);
                    }
                    else
                    {
                        draft.settings.retouch.Add(new SVCRetouch
                        {
                            tool = "magnify", x = spot.rect.x, y = spot.rect.y, w = spot.rect.width, h = spot.rect.height, variant = spot.variant, by = "tour",
                            note = SVCLoc.T("差の大きい箇所", "large difference"),
                        });
                        gui.MagnifyPlaces();
                    }

                    changed = true;
                }
            }
            if (!canMagnify && !canOwn && fixes.Count == 0)
                EditorGUILayout.LabelField(SVCLoc.T("今の設定から動かせる項目はありません (固定してある項目は出しません)。", "Nothing left to change here (locked settings are not listed)."), EditorStyles.wordWrappedMiniLabel);

            if (!changed) return;
            s.watch = spot;
            s.before = spot.diff;
            s.after = float.NaN;
            GUI.changed = true;
        }
    }
}
