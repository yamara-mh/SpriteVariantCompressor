using System;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// テクスチャの形式 (モバイル向け)。ASTC の値はブロックの一辺 (4〜12)。
    /// インデックスはどの形式でも使える (アルファの無い形式・2 チャンネルの形式では、パレットの縦の位置を G に入れる)。
    /// </summary>
    public enum SVCFormat
    {
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
        ASTC_10x10 = 10,
        ASTC_12x12 = 12,
        ASTC_HDR_4x4 = 104,
        ASTC_HDR_5x5 = 105,
        ASTC_HDR_6x6 = 106,
        ASTC_HDR_8x8 = 108,
        ASTC_HDR_10x10 = 110,
        ASTC_HDR_12x12 = 112,
        ETC2_RGBA8 = 201,
        ETC2_RGB = 202,
        ETC2_RGBA1 = 203,
        EAC_RG = 204,
        RGBA32 = 301,
        RGB565 = 302,
        RGBA4444 = 303,
        RG16 = 304,
    }

    /// <summary>PC (Standalone など、ASTC・ETC2 が使えない GPU) での形式。</summary>
    public enum SVCStandaloneFormat
    {
        BC7,      // ブロック圧縮 (1 画素 1 バイト)。圧縮形式のテクスチャだけ BC7 にする (非圧縮の形式はそのまま)
        Same,     // モバイルと同じ形式 (ASTC・ETC2 は PC では読み込み時に展開されてメモリが増える)
        RGBA32,   // 非圧縮
    }

    /// <summary>ピボットの決め方。</summary>
    public enum SVCPivot
    {
        Source, Center, TopLeft, Top, TopRight, Left, Right, BottomLeft, Bottom, BottomRight, Custom,
    }

    /// <summary>描画用の Sprite のメッシュ。</summary>
    public enum SVCMeshType
    {
        Tight,     // 帯ごとの区間の四角形 (透明な所をなるべく描かない)
        FullRect,  // 四角形 1 枚 (インデックスは詰めない)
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
        public SVCFormat indexBlock = SVCFormat.ASTC_6x6;
        public int gridSize = 32;
        public bool cropToContent;
        public bool useMirror;     // 線対称 (左右対称・上下対称) で扱う: インデックスは広い側だけ。対称線は自動で探す
        public bool mirrorSharePalette = true; // 線対称のとき、反転側も同じパレットを使う (違う所は差分タイル)
        public int diceBlockSize;      // ダイシングの帯の高さ (目安)。0 = 自動 (容量が一番小さいもの)、-1 = 詰めない
        public bool reuseBlocks;       // 同じ絵のブロックを、複製・反転・回転して使い回す (インデックスが小さくなる)
        public bool noVariants;        // 色違いを作る予定がない (元画像が 1 枚のときだけ): パレットを使わず素直に描く
        public int compressionQuality = 100;
        public SVCStandaloneFormat standaloneFormat = SVCStandaloneFormat.BC7;

        // ---- 描画用の Sprite・テクスチャ (画像のインポート設定に相当)
        public FilterMode filterMode = FilterMode.Bilinear; // Point なら補間せずに画素をそのまま描く (ドット絵向け)
        public float pixelsPerUnit;    // 0 = 先頭の元画像の Sprite と同じ
        public SVCPivot pivot = SVCPivot.Source;
        public Vector2 customPivot = new Vector2(0.5f, 0.5f); // 元画像の範囲での位置 (0〜1)
        public bool generatePhysicsShape = true;
        public SVCMeshType meshType = SVCMeshType.Tight;

        // ---- 差分タイル (色違いごとに異なる部分を、共通インデックスとは別に保存する)
        public bool detectDifferences = true;
        public SVCFormat overlayBlock = SVCFormat.ASTC_8x8;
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
        public SVCFormat baselineBlock = SVCFormat.ASTC_8x8;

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


        public const int MinTileSize = 4;
        public static readonly int[] DiceBlockChoices = { 16, 24, 32, 48, 64, 96, 128 };
        public const int MaxTileSize = 64;

        public SpriteVariantBuildSettings Clone() => (SpriteVariantBuildSettings)MemberwiseClone();
    }
}
