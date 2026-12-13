using SpriteVariantCompressor.Editor;
using UnityEditor;

namespace SpriteVariantCompressorNext.Editor
{
    /// <summary>
    /// Sprite Variant Compressor Next の設定 (エディターの設定として保存)。ふだん触るのは「画質の目安」と「拡大記録」だけ。
    /// </summary>
    public static class NextSettings
    {
        const string Prefix = "SpriteVariantCompressorNext.v3."; // v0.4 で設定と既定値を変えたので、前の値は引き継がない

        // 既定値: 見分けられない差 (ΔE 0.3) で縮小・共有を判定し、拡大記録は 1.5 倍
        public const float DefaultQuality = 0.3f, DefaultVramWeight = 0.5f, DefaultMagnifyLambda = 0.02f,
            DefaultMagnifyFactor = 1.5f;

        /// <summary>今の設定を、Sprite Variant Compressor 本体の並べ方の設定にする。</summary>
        internal static RdLayoutPlanner.Options ToOptions() => new RdLayoutPlanner.Options
        {
            quality = QualityDeltaE, vramWeight = VramWeight, magnifyFactor = MagnifyFactor, magnify = Magnify, magnifyLambda = MagnifyLambda,
        };

        public static void ResetToDefaults()
        {
            QualityDeltaE = DefaultQuality;
            VramWeight = DefaultVramWeight;
            MagnifyFactor = DefaultMagnifyFactor;
            Magnify = true;
            MagnifyLambda = DefaultMagnifyLambda;
        }

        /// <summary>画質の目安 (ΔE)。縮小・共有したブロックの、画素ごとの色の差がこれ以下なら許す。</summary>
        public static float QualityDeltaE
        {
            get => EditorPrefs.GetFloat(Prefix + "QualityDeltaE", DefaultQuality);
            set => EditorPrefs.SetFloat(Prefix + "QualityDeltaE", value);
        }

        /// <summary>損得での、圧縮前の大きさ (VRAM・メモリ) の重み (0〜1)。残りは LZ4 後の大きさ (配布サイズ)。1 = メモリだけを見る。</summary>
        public static float VramWeight
        {
            get => EditorPrefs.GetFloat(Prefix + "VramWeight", DefaultVramWeight);
            set => EditorPrefs.SetFloat(Prefix + "VramWeight", value);
        }

        /// <summary>拡大記録の倍率 (1.1〜2)。</summary>
        public static float MagnifyFactor
        {
            get => EditorPrefs.GetFloat(Prefix + "MagnifyFactor", DefaultMagnifyFactor);
            set => EditorPrefs.SetFloat(Prefix + "MagnifyFactor", value);
        }

        /// <summary>拡大記録する (一度作って描き戻し、得なブロックだけ拡大して作り直す)。</summary>
        public static bool Magnify
        {
            get => EditorPrefs.GetBool(Prefix + "Magnify", true);
            set => EditorPrefs.SetBool(Prefix + "Magnify", value);
        }

        /// <summary>拡大記録の基準 (誤差の減り / 増えるバイト数)。小さいほど拡大する。</summary>
        public static float MagnifyLambda
        {
            get => EditorPrefs.GetFloat(Prefix + "MagnifyLambda", DefaultMagnifyLambda);
            set => EditorPrefs.SetFloat(Prefix + "MagnifyLambda", value);
        }
    }
}
