using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 押し間違えやすい 2 択を、色・印・2 行の説明で見分けられるように描く (タブとボタン)。
    /// 選んでいるタブは、上に色の帯を付けて塗り、選んでいない方は薄くする。
    /// </summary>
    static class SVCTabs
    {
        internal readonly struct Item
        {
            public readonly GUIContent title;
            public readonly string sub; // 2 行目の小さな説明 (無ければ 1 行)
            public readonly Color color;

            public Item(string title, string sub, string tooltip, Color color)
            {
                this.title = new GUIContent(title, tooltip);
                this.sub = sub;
                this.color = color;
            }
        }

        // 同じ画面に出る組どうしも、色が重ならないようにする
        internal static Color Settings => Pick(new Color(0.42f, 0.62f, 0.95f), new Color(0.15f, 0.36f, 0.75f));
        internal static Color Result => Pick(new Color(0.76f, 0.56f, 0.95f), new Color(0.48f, 0.22f, 0.7f));
        internal static Color PerImage => Pick(new Color(0.45f, 0.8f, 0.5f), new Color(0.1f, 0.48f, 0.2f));
        internal static Color Project => Pick(new Color(0.98f, 0.68f, 0.3f), new Color(0.72f, 0.38f, 0f));
        internal static Color Quality => Pick(new Color(0.4f, 0.8f, 0.95f), new Color(0f, 0.42f, 0.6f));
        internal static Color Size => Pick(new Color(0.98f, 0.55f, 0.62f), new Color(0.75f, 0.12f, 0.28f));

        internal static Color Help => Pick(new Color(0.8f, 0.8f, 0.8f), new Color(0.35f, 0.35f, 0.35f));

        static Color Pick(Color dark, Color light) => EditorGUIUtility.isProSkin ? dark : light;

        static GUIStyle s_title, s_sub;
        const float Gap = 8; // 境目を押してとなりに入らないように空ける

        /// <summary>横に並べたタブ。選んだ番号を返す。</summary>
        internal static int Draw(int selected, float height, params Item[] items)
        {
            int next = Row(selected, height, items);
            return next >= 0 ? next : selected;
        }

        /// <summary>横に並べたボタン。押した番号を返す (押していなければ -1)。</summary>
        internal static int Buttons(float height, params Item[] items) => Row(-1, height, items);

        /// <summary>画面で一番目立たせるボタン: 濃い色で塗りつぶし、白い大きな文字と小さな説明を出す。押したら true。</summary>
        internal static bool MainButton(GUIContent title, string sub, float height)
        {
            s_main ??= new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, fontSize = 14 };
            s_mainSub ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            foreach (var st in new[] { s_main, s_mainSub }) st.normal.textColor = st.hover.textColor = st.active.textColor = Color.white;
            var r = GUILayoutUtility.GetRect(60, 10000, height, height);
            bool hit = GUI.Button(r, new GUIContent("", title.tooltip));
            EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
            if (Event.current.type != EventType.Repaint) return hit;
            bool hover = GUI.enabled && r.Contains(Event.current.mousePosition);
            var c = hover ? new Color(0.2f, 0.53f, 0.95f) : new Color(0.13f, 0.43f, 0.85f);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, new Color(c.r, c.g, c.b, GUI.enabled ? 1f : 0.4f), 0, 5);
            float mid = r.y + r.height / 2;
            s_main.Draw(new Rect(r.x + 6, mid - 20, r.width - 12, 22), new GUIContent(title.text), false, false, false, false);
            s_mainSub.Draw(new Rect(r.x + 6, mid + 3, r.width - 12, 15), new GUIContent(sub), false, false, false, false);
            return hit;
        }

        static GUIStyle s_main, s_mainSub;

        static int Row(int selected, float height, Item[] items)
        {
            s_title ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            s_sub ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            bool tabs = selected >= 0;
            var all = GUILayoutUtility.GetRect(60, 10000, height, height);
            float w = (all.width - Gap * (items.Length - 1)) / items.Length;
            int clicked = -1;
            for (int i = 0; i < items.Length; i++)
            {
                var r = new Rect(all.x + i * (w + Gap), all.y, w, all.height);
                var it = items[i];
                bool on = i == selected;
                if (GUI.Button(r, new GUIContent("", it.title.tooltip))) clicked = i;
                if (Event.current.type != EventType.Repaint) continue;
                if (on || !tabs) EditorGUI.DrawRect(new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2), Alpha(it.color, on ? 0.3f : 0.12f));
                if (on) EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 3), it.color);
                else if (!tabs) EditorGUI.DrawRect(new Rect(r.x, r.y, 4, r.height), it.color);
                var old = GUI.color;
                GUI.color = new Color(old.r, old.g, old.b, old.a * (GUI.enabled ? on || !tabs ? 1f : 0.85f : 0.5f));
                s_title.fontStyle = on || !tabs ? FontStyle.Bold : FontStyle.Normal;
                bool two = !string.IsNullOrEmpty(it.sub);
                float mid = r.y + r.height / 2;
                s_title.Draw(two ? new Rect(r.x + 4, mid - 17, r.width - 8, 18) : r, new GUIContent(it.title.text), false, false, false, false);
                if (two) s_sub.Draw(new Rect(r.x + 4, mid + 1, r.width - 8, 15), new GUIContent(it.sub), false, false, false, false);
                GUI.color = old;
            }

            return clicked;
        }

        internal static Color Alpha(Color c, float a) => new Color(c.r, c.g, c.b, a);
    }
}
