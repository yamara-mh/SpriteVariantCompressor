using System;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// テクスチャの形式 (モバイル向け)。ASTC の値はブロックの一辺 (4〜12)、ASTC HDR は + 100。
    /// PC (ASTC が使えない GPU) 向けには BC7 に作り直す。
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
        // 色違いの位置ズレを調べ、1 枚目に合わせて (周りに透明な余白を足して) から使う
        public bool alignVariants = true;
        public bool useMirror;     // 線対称 (左右対称・上下対称) で扱う: インデックスは広い側だけ。対称線は自動で探す
        public bool mirrorSharePalette = true; // 線対称のとき、反転側も同じパレットを使う (違う所は差分タイル)
        public int diceBlockSize;      // ダイシングの帯の高さ (目安)。0 = 自動 (容量が一番小さいもの)、-1 = 詰めない
        public bool reuseBlocks;       // 同じ絵のブロックを、複製・反転・回転して使い回す (インデックスが小さくなる)
        public float reuseTolerance = 0.01f; // 使い回すブロックの許容誤差 (全色違いの乗算済み RGBA の RMS、0〜0.1)
        public float reuseSevereRatio = 0.01f; // 色の差が激しい画素 (どれかのチャンネルの差が 10 % 超) の許容割合 (0〜0.1)
        // 単純な所 (縮小して引き伸ばしても変わらない所) を、縮小して記録する (描くときにバイリニアで引き伸ばす)。ダイシングするときだけ
        public bool shrinkSimpleAreas;
        public float shrinkTolerance = 0.01f; // その許容誤差 (引き伸ばしたときの乗算済み RGBA の RMS、0〜0.05)
        public float shrinkSevereRatio = 0.01f; // 色の差が激しい画素の許容割合 (0〜0.1)
        public bool noVariants;        // 色違いを作る予定がない (元画像が 1 枚のときだけ): パレットを使わず素直に描く
        public int compressionQuality = 100;

        // ---- 描画用の Sprite・テクスチャ (画像のインポート設定に相当)
        public FilterMode filterMode = FilterMode.Bilinear; // Point なら補間せずに画素をそのまま描く (ドット絵向け)
        public float pixelsPerUnit;    // 0 = 先頭の元画像の Sprite と同じ
        public SVCPivot pivot = SVCPivot.Source;
        public Vector2 customPivot = new Vector2(0.5f, 0.5f); // 元画像の範囲での位置 (0〜1)
        public bool generatePhysicsShape;
        public SVCMeshType meshType = SVCMeshType.Tight;

        // ---- 差分タイル (色違いごとに異なる部分を、共通インデックスとは別に保存する)
        public bool detectDifferences = true;
        // 色違いごとに大きく違う所 (表情差分など) は、その色違い専用のインデックスのブロックを持つ (ダイシングするときだけ。線対称では使わない)
        public bool variantBlocks;
        public SVCFormat overlayBlock = SVCFormat.ASTC_8x8;
        public int overlayTileSize = 16;
        public float differenceThreshold = 0.3f;
        public int differenceMinPixels = 8;
        // 描いてみて大きくずれる場所も差分タイルにする色の差 (0 = しない)。自動調整が「少し足りない」ときに使う (ウィンドウには出さない)
        public float errorTileThreshold;
        public int differenceDilate = 2;

        // ---- uGUI
        public bool generateUiMaterial;
        // 色違い (線対称では反転側も) ごとの SpriteRenderer 用マテリアルを .svcset に作っておく。オフなら実行時に作る
        // (Renderer Shader User Value が SpriteRenderer で使える版では作らない)
        public bool variantMaterials;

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
