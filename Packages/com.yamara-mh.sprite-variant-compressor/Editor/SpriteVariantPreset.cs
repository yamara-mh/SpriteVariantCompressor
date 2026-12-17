using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ビルド設定のプリセット (写真用・課金スキン用など)。普通の ScriptableObject のアセットなので、git で共有できる。
    /// 固定した項目 (settings.lockedFields) は、このプリセットを使うセットでいつもこの値になり、自動調整も変えない。
    /// 固定していない項目は、プリセットを選んだときの最初の値として使う。
    /// Unity 標準のプリセットは値を写すだけで、あとから直してもセットに伝わらず、「自動調整に変えさせない」も表せないので、専用のアセットにしている。
    /// </summary>
    [CreateAssetMenu(fileName = "SpriteVariantPreset", menuName = "Sprite Variant Compressor/Build Preset", order = 1000)]
    public sealed class SpriteVariantPreset : ScriptableObject
    {
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
    }

    /// <summary>新しいセットに使うプリセット (プロジェクトの設定。ProjectSettings に保存)。</summary>
    [FilePath("ProjectSettings/SpriteVariantCompressorSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    sealed class SVCProjectSettings : ScriptableSingleton<SVCProjectSettings>
    {
        [SerializeField] string defaultPresetGuid = "";

        public string DefaultPresetGuid
        {
            get => defaultPresetGuid;
            set
            {
                if (defaultPresetGuid == value) return;
                defaultPresetGuid = value;
                Save(true);
            }
        }
    }

    /// <summary>プリセットと項目の固定。</summary>
    public static class SVCPresets
    {
        static readonly Dictionary<string, FieldInfo> Fields =
            typeof(SpriteVariantBuildSettings).GetFields(BindingFlags.Instance | BindingFlags.Public).ToDictionary(f => f.Name);

        /// <summary>プリセットに入れない (セットごとに違う) 項目。</summary>
        static readonly HashSet<string> PerSet = new HashSet<string>
        {
            nameof(SpriteVariantBuildSettings.baseSetGuid), nameof(SpriteVariantBuildSettings.subAssetPattern), nameof(SpriteVariantBuildSettings.blockEdits),
            nameof(SpriteVariantBuildSettings.presetGuid), nameof(SpriteVariantBuildSettings.lockedFields),
        };

        public static SpriteVariantPreset Load(string guid)
        {
            string path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<SpriteVariantPreset>(path);
        }

        public static string GuidOf(SpriteVariantPreset p) => p == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(p));

        /// <summary>新しいセットに使うプリセット (無ければ null)。</summary>
        public static SpriteVariantPreset Default
        {
            get => Load(SVCProjectSettings.instance.DefaultPresetGuid);
            set => SVCProjectSettings.instance.DefaultPresetGuid = GuidOf(value);
        }

        /// <summary>新しいセットの設定 (既定のプリセットがあれば、その値)。</summary>
        public static SpriteVariantBuildSettings NewSettings()
        {
            var s = new SpriteVariantBuildSettings();
            var d = Default;
            if (d != null) Assign(s, d, true);
            return s;
        }

        /// <summary>プリセットを割り当てる。all = 固定していない項目の値も入れる。</summary>
        public static void Assign(SpriteVariantBuildSettings s, SpriteVariantPreset p, bool all)
        {
            s.presetGuid = GuidOf(p);
            if (p == null) return;
            if (all) CopyAll(p.settings, s, s.lockedFields);
            ApplyLocked(s, p);
        }

        /// <summary>セットごとの項目を除く全部を写す。except = 写さない項目。</summary>
        public static void CopyAll(SpriteVariantBuildSettings from, SpriteVariantBuildSettings to, ICollection<string> except = null)
        {
            foreach (var f in Fields.Values)
                if (!PerSet.Contains(f.Name) && (except == null || !except.Contains(f.Name))) f.SetValue(to, f.GetValue(from));
        }

        /// <summary>指定した項目だけを写す。</summary>
        public static void CopyFields(SpriteVariantBuildSettings from, SpriteVariantBuildSettings to, IEnumerable<string> names)
        {
            if (names == null) return;
            foreach (string n in names)
                if (!PerSet.Contains(n) && Fields.TryGetValue(n, out var f)) f.SetValue(to, f.GetValue(from));
        }

        /// <summary>プリセットで固定した項目の値を入れる。ほかの項目の既定値を決める項目 (補間のしかた・オリジナル維持度) が変わったら、それに連れて変わる項目も合わせる。</summary>
        public static void ApplyLocked(SpriteVariantBuildSettings s, SpriteVariantPreset p)
        {
            var locks = p != null ? p.settings.lockedFields : null;
            if (locks == null || locks.Count == 0) return;
            var filter = s.filterMode;
            int fidelity = s.originalFidelity;
            var own = s.Clone(); // セットで固定した項目は連れて変えない
            CopyFields(p.settings, s, locks);
            if (s.filterMode == filter && s.originalFidelity == fidelity) return;
            if (s.filterMode != filter) s.ApplyFilterDefaults(filter, s.filterMode);
            if (s.originalFidelity != fidelity) s.ApplyOriginalFidelity();
            CopyFields(own, s, s.lockedFields);
            CopyFields(p.settings, s, locks);
        }

        /// <summary>ビルドに使う設定にする: プリセットの固定した値を入れ、自動調整が変えてはいけない項目 (プリセットとセットの両方) を決める。s を直接変える。</summary>
        public static void Resolve(SpriteVariantBuildSettings s)
        {
            var p = Load(s.presetGuid);
            if (p == null && !string.IsNullOrEmpty(s.presetGuid))
                Debug.LogWarning("[SpriteVariantCompressor] " + SVCLoc.T("プリセットが見つかりません。セットに入っている値で作ります: ", "The preset was not found; building with the values stored in the set: ") + s.presetGuid);
            ApplyLocked(s, p);
            var keep = new HashSet<string>(s.lockedFields ?? new List<string>());
            if (p != null) keep.UnionWith(p.settings.lockedFields);
            s.keepFields = keep.Count > 0 ? keep : null;
        }

        /// <summary>自動調整などが作った設定 s の、固定した項目を original の値に戻す。</summary>
        internal static SpriteVariantBuildSettings Keep(SpriteVariantBuildSettings s, SpriteVariantBuildSettings original)
        {
            if (s != null && original.keepFields != null) CopyFields(original, s, original.keepFields);
            return s;
        }

        /// <summary>このプリセットを使っている .svcset のパス。</summary>
        public static List<string> SetsUsing(SpriteVariantPreset p)
        {
            string guid = GuidOf(p);
            if (guid.Length == 0) return new List<string>();
            return AssetDatabase.FindAssets("t:" + nameof(SpriteVariantSet)).Distinct().Select(AssetDatabase.GUIDToAssetPath)
                .Where(x => x.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase) && SvcSetFile.ReadCached(x)?.settings?.presetGuid == guid).ToList();
        }

        /// <summary>今の設定から新しいプリセットのアセットを作る (保存先を尋ねる)。</summary>
        public static SpriteVariantPreset CreateAsset(SpriteVariantBuildSettings from, string folder)
        {
            string path = EditorUtility.SaveFilePanelInProject("Sprite Variant Compressor", "SpriteVariantPreset", "asset", SVCLoc.T("プリセットの保存先", "Where to save the preset"),
                string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder) ? "Assets" : folder);
            if (string.IsNullOrEmpty(path)) return null;
            var p = AssetDatabase.LoadAssetAtPath<SpriteVariantPreset>(path);
            bool isNew = p == null;
            if (isNew) p = ScriptableObject.CreateInstance<SpriteVariantPreset>();
            CopyAll(from, p.settings);
            p.settings.lockedFields = new List<string>(from.lockedFields);
            if (isNew) AssetDatabase.CreateAsset(p, path);
            EditorUtility.SetDirty(p);
            AssetDatabase.SaveAssetIfDirty(p);
            return p;
        }
    }

    /// <summary>プリセットのインスペクタ: .svcset と同じ設定の画面と、使っているセットの作り直し。</summary>
    [CustomEditor(typeof(SpriteVariantPreset))]
    sealed class SpriteVariantPresetEditor : UnityEditor.Editor
    {
        readonly SVCSettingsGUI _gui = new SVCSettingsGUI { isPreset = true };
        List<string> _users;

        void OnEnable()
        {
            _gui.repaint = Repaint;
            _gui.record = () => Undo.RecordObject(target, "Sprite Variant Preset");
            Undo.undoRedoPerformed += Repaint;
        }

        void OnDisable() => Undo.undoRedoPerformed -= Repaint;

        public override void OnInspectorGUI()
        {
            var p = (SpriteVariantPreset)target;
            SVCLoc.LanguagePopup();
            EditorGUILayout.LabelField(SVCLoc.T(
                "項目名を右クリックして「固定する」と、このプリセットを使うセットではいつもこの値になり、自動調整も変えません。固定していない項目は、プリセットを選んだときの最初の値になります。",
                "Right-click a setting and choose \"Lock\" to force this value on every set that uses this preset; auto-tune won't change it either. Unlocked settings are only the starting values when the preset is chosen."),
                EditorStyles.wordWrappedMiniLabel);
            bool isDefault = SVCPresets.Default == p;
            bool def = EditorGUILayout.ToggleLeft(new GUIContent(SVCLoc.T("新しく作るセットに使う (プロジェクトで 1 つ)", "Use for new sets (one per project)"),
                SVCLoc.T("ProjectSettings に保存するので、git で共有できます", "Stored in ProjectSettings, so it can be shared with git")), isDefault);
            if (def != isDefault) SVCPresets.Default = def ? p : null;

            _users ??= SVCPresets.SetsUsing(p);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(SVCLoc.T($"使っているセット: {_users.Count}", $"Sets using this: {_users.Count}"));
                if (GUILayout.Button(SVCLoc.T("数え直す", "Refresh"), EditorStyles.miniButton, GUILayout.Width(70))) _users = null;
                using (new EditorGUI.DisabledScope(_users == null || _users.Count == 0))
                    if (GUILayout.Button(new GUIContent(SVCLoc.T("変わったものを作り直す", "Rebuild the outdated ones"),
                            SVCLoc.T("設定か元画像が変わったセットだけを作り直します", "Rebuilds only sets whose settings or sources changed")), EditorStyles.miniButton))
                    {
                        AssetDatabase.SaveAssetIfDirty(p);
                        SVCBatch.Log(SVCBatch.Rebuild(SVCPresets.SetsUsing(p), true));
                        GUIUtility.ExitGUI();
                    }
            }

            Undo.RecordObject(p, "Sprite Variant Preset");
            EditorGUI.BeginChangeCheck();
            _gui.settings = p.settings;
            _gui.Draw();
            p.settings = _gui.settings;
            if (EditorGUI.EndChangeCheck()) EditorUtility.SetDirty(p);
        }
    }
}
