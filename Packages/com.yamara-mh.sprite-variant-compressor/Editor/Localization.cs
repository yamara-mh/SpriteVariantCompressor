using System;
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

        /// <summary>現在の言語の文字列。</summary>
        public static string T(string ja, string en) => IsJapanese ? ja : en;

        /// <summary>言語切り替えのポップアップ (ウィンドウ・インスペクタの右上用)。</summary>
        public static void LanguagePopup() => LanguagePopup(null);

        /// <summary>言語切り替えのポップアップ。left で同じ行の左側に別の項目を置ける。</summary>
        public static void LanguagePopup(Action left)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                left?.Invoke();
                GUILayout.FlexibleSpace();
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
        GUIContent _cJa, _cEn;

        public LocText(string ja, string en, string tipJa = null, string tipEn = null)
        {
            _ja = ja;
            _en = en;
            _tipJa = tipJa;
            _tipEn = tipEn;
        }

        public string Text => SVCLoc.IsJapanese ? _ja : _en;
        public string Tooltip => SVCLoc.IsJapanese ? _tipJa : _tipEn;

        public GUIContent Content => SVCLoc.IsJapanese
            ? _cJa ??= new GUIContent(_ja, _tipJa)
            : _cEn ??= new GUIContent(_en, _tipEn);

        public static implicit operator GUIContent(LocText t) => t.Content;
        public override string ToString() => Text;
    }
}
