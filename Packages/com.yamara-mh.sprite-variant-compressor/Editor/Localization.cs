using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// エディタ UI の日英切り替え。
    /// UnityEditor.L10n は internal API なので使わず、エディタの言語設定 (Preferences → Languages) を
    /// 読み取って自前の対訳表で切り替える。ウィンドウ/インスペクタから手動でも切り替えられる。
    /// </summary>
    public static class SVCLoc
    {
        public enum Language
        {
            Auto = 0,
            Japanese = 1,
            English = 2,
        }

        const string PrefKey = "SpriteVariantCompressor.Language";
        static bool? s_editorJapanese;

        public static Language Setting
        {
            get => (Language)EditorPrefs.GetInt(PrefKey, 0);
            set => EditorPrefs.SetInt(PrefKey, (int)value);
        }

        public static bool IsJapanese
        {
            get
            {
                switch (Setting)
                {
                    case Language.Japanese: return true;
                    case Language.English: return false;
                    default: return s_editorJapanese ??= DetectEditorJapanese();
                }
            }
        }

        static bool DetectEditorJapanese()
        {
            try
            {
                var t = typeof(EditorWindow).Assembly.GetType("UnityEditor.LocalizationDatabase");
                var p = t?.GetProperty("currentEditorLanguage", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (p?.GetValue(null) is SystemLanguage lang) return lang == SystemLanguage.Japanese;
            }
            catch
            {
                // 取得できなければ OS の言語で判定
            }

            return Application.systemLanguage == SystemLanguage.Japanese;
        }

        const string DetailKey = "SpriteVariantCompressor.DetailedHints";

        /// <summary>詳しいヒント (オフなら、ヒントは説明の最初の一文だけ)。</summary>
        public static bool DetailedHints
        {
            get => EditorPrefs.GetBool(DetailKey, true);
            set => EditorPrefs.SetBool(DetailKey, value);
        }

        /// <summary>現在の言語の文字列。</summary>
        public static string T(string ja, string en) => IsJapanese ? ja : en;

        /// <summary>言語切り替えのポップアップ (ウィンドウ・インスペクタの右上用)。</summary>
        public static void LanguagePopup() => LanguagePopup(null);

        /// <summary>言語切り替えのポップアップ。left で同じ行の左側に、beforeHints で「詳しいヒント」の左隣に別の項目を置ける。</summary>
        public static void LanguagePopup(Action left, Action beforeHints = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                left?.Invoke();
                GUILayout.FlexibleSpace();
                beforeHints?.Invoke();
                bool detail = GUILayout.Toggle(DetailedHints, new GUIContent(T("詳しいヒント", "Detailed hints"),
                    T("オンなら、項目のヒントに詳しい説明・メリット・デメリットを出します。オフなら、短い説明だけにします。", "When on, item hints show the full explanation with pros and cons. When off, only a short explanation.")), GUILayout.ExpandWidth(false));
                if (detail != DetailedHints) DetailedHints = detail;
                GUILayout.Space(6);
                var options = new[] { T("自動 (エディタの言語)", "Auto (Editor language)"), "日本語", "English" };
                var next = (Language)EditorGUILayout.Popup((int)Setting, options, GUILayout.Width(170));
                if (next != Setting)
                {
                    Setting = next;
                    s_editorJapanese = null;
                }
            }
        }
    }

    /// <summary>ラベル + 説明 (ツールチップ) の日英対訳。GUIContent を言語ごとにキャッシュする。</summary>
    public sealed class LocText
    {
        readonly string _ja, _en, _tipJa, _tipEn;
        GUIContent _cJa, _cEn, _sJa, _sEn;

        public LocText(string ja, string en, string tipJa = null, string tipEn = null)
        {
            _ja = ja;
            _en = en;
            _tipJa = tipJa;
            _tipEn = tipEn;
        }

        /// <summary>項目名 (日英どちらでも)、tips なら説明の文にも、word が入っているか。</summary>
        internal bool Matches(string word, bool tips) => Has(_ja, word) || Has(_en, word) || (tips && (Has(_tipJa, word) || Has(_tipEn, word)));

        static bool Has(string text, string word) => text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>日本語の項目名 (日本語の資料の見出しを指すのに使う)。</summary>
        internal string Ja => _ja;
        public string Text => SVCLoc.IsJapanese ? _ja : _en;
        public string Tooltip => SVCLoc.DetailedHints ? (SVCLoc.IsJapanese ? _tipJa : _tipEn) : (SVCLoc.IsJapanese ? Short(_tipJa, true) : Short(_tipEn, false));

        public GUIContent Content => SVCLoc.DetailedHints
            ? SVCLoc.IsJapanese ? _cJa ??= new GUIContent(_ja, _tipJa) : _cEn ??= new GUIContent(_en, _tipEn)
            : SVCLoc.IsJapanese ? _sJa ??= new GUIContent(_ja, Short(_tipJa, true)) : _sEn ??= new GUIContent(_en, Short(_tipEn, false));

        /// <summary>尋ねる窓に出す説明: 最初の一文と、メリット・デメリット (「詳しいヒント」の切り替えによらない)。</summary>
        internal string Brief
        {
            get
            {
                string tip = SVCLoc.IsJapanese ? _tipJa : _tipEn;
                if (string.IsNullOrEmpty(tip)) return "";
                var marks = tip.Split('\n').Where(l => l.StartsWith("◎", StringComparison.Ordinal) || l.StartsWith("△", StringComparison.Ordinal) ||
                    l.StartsWith("Pros: ", StringComparison.Ordinal) || l.StartsWith("Cons: ", StringComparison.Ordinal));
                return string.Join("\n", new[] { Short(tip, SVCLoc.IsJapanese) }.Concat(marks));
            }
        }

        /// <summary>短いヒント: 説明の最初の一文 (メリット・デメリット・注記は除く)。</summary>
        static string Short(string tip, bool ja)
        {
            if (string.IsNullOrEmpty(tip)) return tip;
            int cut = tip.IndexOf("\n", StringComparison.Ordinal);
            string first = cut >= 0 ? tip.Substring(0, cut) : tip;
            // 括弧の中の句点では切らない
            int depth = 0;
            for (int i = 0; i < first.Length; i++)
            {
                char c = first[i];
                if (c == '(' || c == '（' || c == '「') depth++;
                else if ((c == ')' || c == '）' || c == '」') && depth > 0) depth--;
                else if (depth == 0 && (ja ? c == '。' : c == '.' && (i + 1 == first.Length || first[i + 1] == ' ')))
                    return first.Substring(0, i + 1);
            }

            return first;
        }

        public static implicit operator GUIContent(LocText t) => t.Content;
        public override string ToString() => Text;
    }
}
