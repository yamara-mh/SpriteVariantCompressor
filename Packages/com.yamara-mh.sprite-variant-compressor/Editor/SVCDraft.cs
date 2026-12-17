using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// .svcset のインスペクタで編集している途中の設定・元画像 (ビルドすると .svcset に入る)。
    /// 選択を外しても・スクリプトを作り直しても残る (Unity を閉じると消える)。Undo も効く。
    /// </summary>
    sealed class SVCDraft : ScriptableObject
    {
        public string guid;
        public string stamp; // 読み込んだときの .svcset (ビルドし直されたら読み込み直す)
        public List<Texture2D> sources = new List<Texture2D>();
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();

        static string StampOf(SvcSetData d) => d.inputHash + "/" + d.buildTime;

        public static SVCDraft For(string path, SvcSetData data)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            var d = Resources.FindObjectsOfTypeAll<SVCDraft>().FirstOrDefault(x => x.guid == guid);
            if (d == null)
            {
                d = CreateInstance<SVCDraft>();
                d.hideFlags = HideFlags.HideAndDontSave;
                d.guid = guid;
                d.Load(data);
            }
            else if (d.stamp != StampOf(data)) d.Load(data);
            return d;
        }

        /// <summary>.svcset に入っている設定・元画像に戻す。</summary>
        public void Load(SvcSetData data)
        {
            stamp = StampOf(data);
            settings = (data.settings ?? new SpriteVariantBuildSettings()).Clone();
            sources = PathsOf(data).Select(AssetDatabase.LoadAssetAtPath<Texture2D>).ToList();
        }

        /// <summary>.svcset の元画像の今のパス (移動・名前の変更に GUID で追従する。無くなっていれば前のパス)。</summary>
        public static string[] PathsOf(SvcSetData data) => (data.InputPaths ?? new string[0]).Select((p, i) =>
        {
            string g = data.InputGuids != null && i < data.InputGuids.Length ? AssetDatabase.GUIDToAssetPath(data.InputGuids[i]) : "";
            return string.IsNullOrEmpty(g) ? p : g;
        }).ToArray();

        /// <summary>色違いの名前: 画像のファイル名。前のビルドでファイル名と違う名前が付けてあれば、それを残す (API で付けた名前)。</summary>
        public static string[] NamesFor(SvcSetData data, IList<string> paths)
        {
            var old = new Dictionary<string, string>();
            if (data != null && !data.HasParts && data.sourcePaths != null && data.sourceGuids != null && data.variantNames != null)
                for (int i = 0; i < data.sourcePaths.Length && i < data.variantNames.Length && i < data.sourceGuids.Length; i++)
                    if (data.variantNames[i] != Path.GetFileNameWithoutExtension(data.sourcePaths[i])) old[data.sourceGuids[i]] = data.variantNames[i];
            return paths.Select(p => old.TryGetValue(AssetDatabase.AssetPathToGUID(p), out string n) ? n : Path.GetFileNameWithoutExtension(p)).ToArray();
        }

        public bool Changed(SvcSetData data) => !SameSources(data) || JsonUtility.ToJson(settings) != JsonUtility.ToJson(data.settings);

        /// <summary>変えたのがプリセットの選択・固定だけで、値は同じ (ビルドせずに保存できる)。</summary>
        public bool OnlyLocksChanged(SvcSetData data)
        {
            if (data.settings == null || !SameSources(data)) return false;
            var s = settings.Clone();
            s.presetGuid = data.settings.presetGuid;
            s.lockedFields = data.settings.lockedFields;
            return JsonUtility.ToJson(s) == JsonUtility.ToJson(data.settings);
        }

        bool SameSources(SvcSetData data) =>
            sources.Select(t => t == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(t))).SequenceEqual(data.InputGuids ?? new string[0]);
    }
}
