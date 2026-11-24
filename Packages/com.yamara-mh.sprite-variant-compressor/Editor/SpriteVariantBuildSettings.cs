using System;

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
        public bool detectDifferences = true;
        public AstcBlockSize overlayBlock = AstcBlockSize.ASTC_8x8;
        public int overlayTileSize = 16;
        public float differenceThreshold = 0.3f;
        public int differenceMinPixels = 8;
        public int differenceDilate = 2;
        public bool renderCheck = true;
        public float renderErrorThreshold = 0.25f;
        public float renderErrorMinRatio = 0.02f;

        // ---- uGUI
        public bool generateUiMaterial;

        // ---- 品質レポート
        public bool measureQuality = true;
        public bool measureBaseline = true;
        public AstcBlockSize baselineBlock = AstcBlockSize.ASTC_8x8;

        // ---- 速度
        public bool useGpu = true;

        // ---- 上級者向け (通常は変更不要)
        public float smoothness = 1e-4f;
        public int smoothIterations = 30;
        public bool indexBlockSearch = true;
        public bool indexSnap = true;
        public int paletteRefinePasses = 1;
        public float somContrastWeight = 16f;
        public float somBlendSamples = 0.5f;
        public int somIterations = 30;
        public int somSamples = 40000;
        public float somFinalSigma = 0.6f;
        public float paletteSmoothness = 1e-5f;
        public int seed = 1;

        public int BlockSize => (int)indexBlock;

        public const int MinTileSize = 4;
        public const int MaxTileSize = 64;
        public const float MinRenderErrorRatio = 0.01f;
        public const float MaxRenderErrorRatio = 0.2f;

        public SpriteVariantBuildSettings Clone() => (SpriteVariantBuildSettings)MemberwiseClone();
    }
}
