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
        public int autoTuneTrials = 4;
        public float autoTuneBalance = 0.5f;

        // ---- 基本
        public SVCFormat indexBlock = SVCFormat.ASTC_6x6;
        public int gridSize = 32;
        public bool cropToContent;
        // 色違いの位置ズレを調べ、1 枚目に合わせて (周りに透明な余白を足して) から使う
        public bool alignVariants = true;
        public int diceBlockSize;      // ダイシングの帯の高さ (目安)。0 = 自動 (容量が一番小さいもの)、-1 = 詰めない
        public int gridSearch = 10; // ブロックの境目探索品質 (0 = 調べない〜100 = 丁寧に)。期待できる候補から効率よく調べる
        /// <summary>ブロックの境目探索品質の内部の値 (0〜0.5。gridSearch / 200)。</summary>
        public float GridSearchQ => Mathf.Clamp(gridSearch, 0, 100) / 200f;
        public bool reuseBlocks;       // 同じブロックを共有する (同じ絵のブロックを、複製・反転・回転して使う。インデックスが小さくなる)
        public float reuseTolerance = 0.05f; // 共有の許容誤差 (色違いごと。不透明の割合 × 不透明の乗算済み RGBA の RMS、0〜0.15)
        public float noiseTolerance = 0.5f; // ノイズ許容度 (0〜1): 共有・反転の判定で、1 画素のずれ・孤立した点の誤差を無視する度合い
        public bool shiftShare = true; // 対称な相手と比べるとき、共有元を横に 1 画素ずらしたものも試す
        public float mirrorDiffTolerance = 0.15f; // 左右の差の許容 (0〜0.5): 反転して重ねた差をぼかした「差の地図」がこれ未満の所を左右で共有する (0 で使わない)
        public bool featherSeams = true; // 共有したブロックとのつなぎ目をなじませる
        // 単純な所 (縮小して引き伸ばしても変わらない所) を、縮小して記録する (描くときにバイリニアで引き伸ばす)。ダイシングするときだけ
        public bool shrinkSimpleAreas;
        // 縮小記録の許容色変化量 (0〜0.2): その向きのとなりの画素との色の差がこれ以下で、引き伸ばしたときにどの画素もこれ以上
        // 変わらない (乗算済み RGBA のどのチャンネルも) 一番低い解像度にする
        public float shrinkMaxStep = 0.03f;
        // 複雑な箇所を拡大記録: 情報量 (となりの画素との色の差の平均。横・縦それぞれ) が多い所を、多いほど高い解像度 (2 倍まで) で
        // インデックスに入れる (圧縮のノイズが目立たなくなる)
        public bool magnifyComplexAreas;
        public float magnifyThreshold = 0.1f; // 拡大記録にする情報量 (0〜0.5。16 px の升目で、透明な所は 0)
        public bool scale2x; // 拡大した区間を Scale2x (EPX) で 2 倍にした絵から作る
        public float magnifySpread = 0.3f; // 複雑な箇所のまわりも複雑とみなす度合い (0〜1。1 = まわりと同じ解像度に)
        // 解像度が違うブロックの境目で、解像度が高い側をなめらかにぼかしてなじませる度合い (0〜1。ぼかす幅 = 度合い × ブロックの大きさ)
        public float seamBlend = 0.15f;
        // 反転用のパレット: 線対称に近い画像で、対称な位置のブロックを共有するとき、共有先は 2 つ目のパレット (反転用) で描く。
        // 同じインデックスを左右で別の色に対応させられるので、陰影などで左右が少し違っても共有できる (パレットは 2 倍)
        public bool mirrorPalette;
        // 反転の許容誤差 (0〜0.3): 色の切り替わる所の食い違い・予測との差の RMS がこれ以内なら反転用のパレットで描く
        public float mirrorTolerance = 0.15f;
        // 画像の最適加工度 (0〜100): ASTC・ブロックの共有で扱いやすいよう、ノイズ・ディザを均し、ほぼ同じ色をそろえる (最初に行う)
        public int optimizeImage = 0;
        // RDO (レート歪み最適化) の度合い (0〜100): わずかに画質を犠牲にして、インデックスの ASTC のブロック列を LZ4 で縮みやすくする
        public int rdoLz4 = 0;
        public bool noVariants;        // 単純描画 (パレット不使用。元画像が 1 枚のときだけ): パレットを使わず素直に描く
        public int compressionQuality = 100;

        // ---- 描画用の Sprite・テクスチャ (画像のインポート設定に相当)
        public FilterMode filterMode = FilterMode.Bilinear; // Point なら補間せずに画素をそのまま描く (ドット絵向け)
        public float pixelsPerUnit;    // 0 = 先頭の元画像の Sprite と同じ
        public SVCPivot pivot = SVCPivot.Source;
        public Vector2 customPivot = new Vector2(0.5f, 0.5f); // 元画像の範囲での位置 (0〜1)
        public bool generatePhysicsShape;
        public SVCMeshType meshType = SVCMeshType.Tight;

        // ---- 色違いごとのブロック: 色違いごとに大きく違う所 (表情差分など) は、その色違い専用のインデックスのブロックを持つ
        // (ダイシングするとき。常に有効)。下は「違う所」を見つけるときの設定
        public float differenceThreshold = 0.3f;
        public int differenceMinPixels = 8;
        public int differenceDilate = 2;
        // 同一箇所の許容誤差 (0〜0.2): 色違いの同じ箇所の絵が、ほかの色違いから予測した色とこれ以内 (RMS) なら、色違いごとのブロックにしない
        public float sameSpotTolerance = 0.1f;
        // まわりも固有とみなす度合い (0〜1): 色違いごとのブロックにしたブロックのとなりは、同一箇所の許容誤差をこの割合だけ厳しくする
        public float variantSpread = 0.3f;

        // ---- uGUI
        public bool generateUiMaterial;
        // 色違いごとの SpriteRenderer 用マテリアルを .svcset に作っておく。オフなら実行時に作る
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
        public int somIterations = 50;
        public int somSamples = 40000;
        public float somFinalSigma = 0.6f;
        public float paletteSmoothness = 1e-3f;
        public int seed = 1;


        public static readonly int[] DiceBlockChoices = { 16, 24, 32, 48, 64, 96, 128 };

        public SpriteVariantBuildSettings Clone() => (SpriteVariantBuildSettings)MemberwiseClone();
    }
}
