using System;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    public enum IndexBlockSize
    {
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
    }

    [Serializable]
    public sealed class SpriteVariantBuildSettings
    {
        [Tooltip("インデックス画像の ASTC ブロックサイズ (Android / iOS)。小さいほど高画質・大容量。")]
        public IndexBlockSize indexBlock = IndexBlockSize.ASTC_6x6;

        [Tooltip("パレット 1 枚の一辺。32 で十分なことが多い。")]
        public int gridSize = 32;

        [Tooltip("座標マップの平滑化の強さ。大きいほど ASTC 劣化に強いが細部が甘くなる。")]
        public float smoothness = 1e-4f;

        [Tooltip("平滑化の反復回数。")]
        public int smoothIterations = 30;

        [Tooltip("SOM 学習の反復回数。")]
        public int somIterations = 25;

        [Tooltip("SOM 学習に使う最大画素数 (多いほど遅いが安定)。")]
        public int somSamples = 40000;

        [Tooltip("SOM の最終近傍幅 (グリッド単位)。")]
        public float somFinalSigma = 0.6f;

        [Tooltip("パレット再推定の平滑化係数。")]
        public float paletteSmoothness = 1e-5f;

        [Tooltip("全バリアントで透明な外周を切り詰める。")]
        public bool cropToContent = true;

        [Tooltip("ASTC 圧縮品質 (0-100)。インポート設定とパレット再推定の両方に使う。")]
        [Range(0, 100)] public int compressionQuality = 100;

        [Tooltip("PC (Standalone) 向けインデックスの形式。ASTC 非対応のため BC7 か非圧縮。")]
        public bool standaloneUseBC7 = true;

        [Tooltip("比較用ベースライン (元画像をそのまま ASTC 圧縮した場合) のブロックサイズ。")]
        public IndexBlockSize baselineBlock = IndexBlockSize.ASTC_8x8;

        [Tooltip("バリアント固有の装飾 (他の色違いに無い紋章など) を検出し、共通インデックスから外して別タイルに保存する。")]
        public bool detectDecorations = true;

        [Tooltip("装飾とみなす色の差 (0-1)。小さいほど敏感。")]
        public float decorationThreshold = 0.15f;

        [Tooltip("これより小さい装飾領域 (画素数) は無視する。")]
        public int decorationMinPixels = 8;

        [Tooltip("装飾領域の膨張 (画素)。")]
        public int decorationDilate = 2;

        [Tooltip("装飾タイルの ASTC ブロックサイズ (Android / iOS)。")]
        public IndexBlockSize overlayBlock = IndexBlockSize.ASTC_4x4;

        [Tooltip("乱数シード。")]
        public int seed = 1;

        public int BlockSize => (int)indexBlock;
    }
}
