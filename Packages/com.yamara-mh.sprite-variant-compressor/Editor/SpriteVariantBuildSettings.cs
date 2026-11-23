using System;
using UnityEngine.Serialization;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>ASTC のブロックサイズ。数字が大きいほど容量が小さく、画質は粗くなる。値はブロックの一辺。</summary>
    public enum AstcBlockSize
    {
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
        ASTC_10x10 = 10,
        ASTC_12x12 = 12,
    }

    /// <summary>
    /// ビルド設定。各項目の説明はビルダーウィンドウのツールチップ (SVCTexts) を参照。
    /// JsonUtility でそのまま保存・復元できる (外部ツールから JSON で渡してもよい)。
    /// </summary>
    [Serializable]
    public sealed class SpriteVariantBuildSettings
    {
        // ---- 基本
        public AstcBlockSize indexBlock = AstcBlockSize.ASTC_6x6;
        public int gridSize = 32;
        public bool cropToContent = true;
        public int compressionQuality = 100;
        public bool standaloneUseBC7 = true;

        // ---- 差分タイル (色違いごとに異なる部分を、共通インデックスとは別に保存する)
        [FormerlySerializedAs("detectDecorations")] public bool detectDifferences = true;
        public AstcBlockSize overlayBlock = AstcBlockSize.ASTC_4x4;
        public int overlayTileSize = 16;
        [FormerlySerializedAs("decorationThreshold")] public float differenceThreshold = 0.3f;
        [FormerlySerializedAs("decorationMinPixels")] public int differenceMinPixels = 8;
        [FormerlySerializedAs("decorationDilate")] public int differenceDilate = 2;

        // ---- 品質レポート
        public bool measureQuality = true;
        public bool measureBaseline = true;
        public AstcBlockSize baselineBlock = AstcBlockSize.ASTC_8x8;

        // ---- 速度
        public bool useGpu = true;

        // ---- 上級者向け (通常は変更不要)
        public float smoothness = 1e-4f;
        public int smoothIterations = 30;
        public int somIterations = 25;
        public int somSamples = 40000;
        public float somFinalSigma = 0.6f;
        public float paletteSmoothness = 1e-5f;
        public int seed = 1;

        public int BlockSize => (int)indexBlock;

        public const int MinTileSize = 4;
        public const int MaxTileSize = 64;

        public SpriteVariantBuildSettings Clone() => (SpriteVariantBuildSettings)MemberwiseClone();

        /// <summary>JSON から読む。0.3.0 以前の名前 (decoration…) も読める。</summary>
        public static SpriteVariantBuildSettings FromJson(string json)
        {
            var s = new SpriteVariantBuildSettings();
            if (string.IsNullOrEmpty(json)) return s;
            UnityEngine.JsonUtility.FromJsonOverwrite(json, s);
            s.ApplyLegacyKeys(json);
            return s;
        }

        /// <summary>
        /// 旧名のキーが JSON にあれば新しい項目に反映する (JsonUtility は FormerlySerializedAs を見ないため)。
        /// 入れ子の JSON (.svcset のヘッダ) 全体を渡してもよい。
        /// </summary>
        public void ApplyLegacyKeys(string json)
        {
            if (string.IsNullOrEmpty(json) || json.IndexOf("decoration", StringComparison.OrdinalIgnoreCase) < 0) return;
            if (TryGet(json, "detectDecorations", out string v)) detectDifferences = v == "true";
            if (TryGet(json, "decorationThreshold", out v) && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)) differenceThreshold = f;
            if (TryGet(json, "decorationMinPixels", out v) && int.TryParse(v, out int i)) differenceMinPixels = i;
            if (TryGet(json, "decorationDilate", out v) && int.TryParse(v, out i)) differenceDilate = i;
        }

        static bool TryGet(string json, string key, out string value)
        {
            var m = System.Text.RegularExpressions.Regex.Match(json, "\"" + key + "\"\\s*:\\s*([^,}\\s]+)");
            value = m.Success ? m.Groups[1].Value : null;
            return m.Success;
        }
    }
}
