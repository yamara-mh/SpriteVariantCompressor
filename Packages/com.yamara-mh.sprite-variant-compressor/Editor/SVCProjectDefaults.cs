using System;
using System.IO;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// プロジェクトの既定値: ウィンドウの「プロジェクト共通」の項目を ProjectSettings/SpriteVariantCompressorDefaults.json に保存しておき、
    /// 新しく作るとき・既定値に戻すときに使う。ProjectSettings の中なので、バージョン管理でチームと共有できる。
    /// </summary>
    internal static class SVCProjectDefaults
    {
        const string FilePath = "ProjectSettings/SpriteVariantCompressorDefaults.json";

        /// <summary>プロジェクトで固定することが多い項目 (ウィンドウの「プロジェクト共通」のタブ)。</summary>
        public static readonly string[] Fields =
        {
            nameof(SpriteVariantBuildSettings.filterMode), nameof(SpriteVariantBuildSettings.noPadding),
            nameof(SpriteVariantBuildSettings.snapPaletteCoords), nameof(SpriteVariantBuildSettings.edgeInset),
            nameof(SpriteVariantBuildSettings.pixelsPerUnit), nameof(SpriteVariantBuildSettings.pivot), nameof(SpriteVariantBuildSettings.customPivot),
            nameof(SpriteVariantBuildSettings.meshType), nameof(SpriteVariantBuildSettings.generatePhysicsShape),
            nameof(SpriteVariantBuildSettings.generateUiMaterial), nameof(SpriteVariantBuildSettings.variantMaterials),
            nameof(SpriteVariantBuildSettings.baselineBlock), nameof(SpriteVariantBuildSettings.qualityMetric),
            nameof(SpriteVariantBuildSettings.measureQuality), nameof(SpriteVariantBuildSettings.measureBaseline),
            nameof(SpriteVariantBuildSettings.compressionQuality), nameof(SpriteVariantBuildSettings.gridSearch),
            nameof(SpriteVariantBuildSettings.precision), nameof(SpriteVariantBuildSettings.lz4AwareCost),
        };

        static SpriteVariantBuildSettings s_saved;
        static DateTime s_stamp;

        public static bool Exists => File.Exists(FilePath);

        /// <summary>新しい設定 (プロジェクトの既定値があれば、その項目を入れたもの)。</summary>
        public static SpriteVariantBuildSettings Create()
        {
            var s = new SpriteVariantBuildSettings();
            var saved = Load();
            if (saved == null) return s;
            s.ApplyFilterDefaults(s.filterMode, saved.filterMode); // 補間のしかたに合わせて変わる既定値 (縮小記録の許容色変化量など)
            Copy(saved, s);
            return s;
        }

        /// <summary>プロジェクト共通の項目だけを写す。</summary>
        public static void Copy(SpriteVariantBuildSettings from, SpriteVariantBuildSettings to)
        {
            foreach (string f in Fields)
            {
                var fi = typeof(SpriteVariantBuildSettings).GetField(f);
                fi.SetValue(to, fi.GetValue(from));
            }
        }

        public static void Save(SpriteVariantBuildSettings s)
        {
            var only = new SpriteVariantBuildSettings();
            Copy(s, only);
            // 共通の項目だけを書く (ほかの項目まで書くと、固定されているように見えて紛らわしい)
            var lines = new System.Collections.Generic.List<string>();
            foreach (string line in JsonUtility.ToJson(only, true).Split('\n'))
                foreach (string f in Fields)
                    if (f != nameof(SpriteVariantBuildSettings.customPivot) && line.TrimStart().StartsWith("\"" + f + "\"")) lines.Add(line.TrimEnd().TrimEnd(','));
            lines.Add("    \"customPivot\": " + JsonUtility.ToJson(only.customPivot));
            File.WriteAllText(FilePath, "{\n" + string.Join(",\n", lines) + "\n}\n");
            s_saved = null;
        }

        public static void Delete()
        {
            if (Exists) File.Delete(FilePath);
            s_saved = null;
        }

        static SpriteVariantBuildSettings Load()
        {
            if (!Exists) return null;
            var t = File.GetLastWriteTimeUtc(FilePath);
            if (s_saved != null && t == s_stamp) return s_saved;
            try
            {
                var s = new SpriteVariantBuildSettings();
                JsonUtility.FromJsonOverwrite(File.ReadAllText(FilePath), s);
                s.FixFilter();
                s_saved = s;
                s_stamp = t;
                return s;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SpriteVariantCompressor] {FilePath}: {e.Message}");
                return null;
            }
        }
    }
}
