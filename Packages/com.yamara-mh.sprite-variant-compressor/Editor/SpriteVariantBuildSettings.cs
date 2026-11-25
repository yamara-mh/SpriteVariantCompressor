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
        // ---- 追加の色違い: ベースのセット (.svcset) の GUID。空なら通常のセット (自分のインデックスを作る)
        public string baseSetGuid = "";

        public bool HasBase => !string.IsNullOrEmpty(baseSetGuid);

        // ---- 自動調整 (有効なら、下の「調整される項目」は自動で決める)
        public bool autoTune = true;
        public int autoTuneTrials = 3;
        public float autoTuneBalance = 0.5f;

        // ---- 基本
        public AstcBlockSize indexBlock = AstcBlockSize.ASTC_6x6;
        public int gridSize = 32;
        public bool cropToContent;
        public bool useMirror;     // 線対称 (左右対称・上下対称) で扱う: インデックスは広い側だけ。対称線は自動で探す
        public bool mirrorSharePalette = true; // 線対称のとき、反転側も同じパレットを使う (違う所は差分タイル)
        public bool dice;              // インデックスのダイシング: ブロックに分け、透明なブロックを除いて詰める
        public int diceBlockSize = 32; // ダイシングのブロックの大きさ (目安。のりしろ込みで ASTC のブロックの倍数にそろえる)
        public bool noVariants;        // 色違いを作る予定がない (元画像が 1 枚のときだけ): パレットを使わず素直に描く
        public int compressionQuality = 100;
        public bool standaloneUseBC7 = true;

        // ---- 差分タイル (色違いごとに異なる部分を、共通インデックスとは別に保存する)
        public bool detectDifferences = true;
        public AstcBlockSize overlayBlock = AstcBlockSize.ASTC_8x8;
        public int overlayTileSize = 16;
        public float differenceThreshold = 0.3f;
        public int differenceMinPixels = 8;
        // 描いてみて大きくずれる場所も差分タイルにする色の差 (0 = しない)。自動調整が「少し足りない」ときに使う (ウィンドウには出さない)
        public float errorTileThreshold;
        public int differenceDilate = 2;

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
        public float somContrastWeight = 32f;
        public float somBlendSamples = 0.5f;
        public int somIterations = 30;
        public int somSamples = 40000;
        public float somFinalSigma = 0.6f;
        public float paletteSmoothness = 1e-3f;
        public int seed = 1;

        public int BlockSize => (int)indexBlock;

        public const int MinTileSize = 4;
        public const int MinDiceBlock = 8;
        public const int MaxDiceBlock = 128;
        public const int MaxTileSize = 64;

        public SpriteVariantBuildSettings Clone() => (SpriteVariantBuildSettings)MemberwiseClone();
    }
}
