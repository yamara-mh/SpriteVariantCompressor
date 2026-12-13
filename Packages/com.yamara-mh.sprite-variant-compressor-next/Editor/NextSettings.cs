using UnityEditor;

namespace SpriteVariantCompressorNext.Editor
{
    /// <summary>
    /// Sprite Variant Compressor Next の設定 (エディターの設定として保存)。判断に使う値は「画質の目安」1 つと、線対称の緩さだけ。
    /// </summary>
    public static class NextSettings
    {
        const string Prefix = "SpriteVariantCompressorNext.v2."; // v0.2 で既定値を変えたので、前の値は引き継がない

        // 既定値: 見分けられない差 (ΔE 0.3) で判定する。比べた 4 つでは、これで拡大記録なしの Sprite Variant Compressor より小さく、画質も高い
        public const float DefaultQuality = 0.3f, DefaultMirrorLooseness = 1f, DefaultMaxFactor = 1f, DefaultVramWeight = 0.5f, DefaultMagnifyLambda = 0.04f;

        public static void ResetToDefaults()
        {
            QualityDeltaE = DefaultQuality;
            MirrorLooseness = DefaultMirrorLooseness;
            MaxFactor = DefaultMaxFactor;
            VramWeight = DefaultVramWeight;
            Lz4Aware = true;
            Magnify = true;
            MagnifyLambda = DefaultMagnifyLambda;
        }

        /// <summary>拡大記録する (実際に作って、得なブロックだけ 2 倍に)。</summary>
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

        /// <summary>画質の目安 (ΔE)。縮小・共有で、ブロックの画素の色の差の平均がこれ以下、最大がこれの MaxFactor 倍以下なら許す。</summary>
        public static float QualityDeltaE
        {
            get => EditorPrefs.GetFloat(Prefix + "QualityDeltaE", DefaultQuality);
            set => EditorPrefs.SetFloat(Prefix + "QualityDeltaE", value);
        }

        /// <summary>線対称の相手との共有だけ、画質の目安を何倍まで緩めるか (1 = 緩めない)。左右で陰影が少し違う手描きの衣装向け。</summary>
        public static float MirrorLooseness
        {
            get => EditorPrefs.GetFloat(Prefix + "MirrorLooseness", DefaultMirrorLooseness);
            set => EditorPrefs.SetFloat(Prefix + "MirrorLooseness", value);
        }

        /// <summary>1 画素の色の差の最大を、画質の目安の何倍まで許すか。</summary>
        public static float MaxFactor
        {
            get => EditorPrefs.GetFloat(Prefix + "MaxFactor", DefaultMaxFactor);
            set => EditorPrefs.SetFloat(Prefix + "MaxFactor", value);
        }

        /// <summary>損得での、圧縮前の大きさ (VRAM・メモリ) の重み (0〜1)。残りは LZ4 後の大きさ (配布サイズ)。</summary>
        public static float VramWeight
        {
            get => EditorPrefs.GetFloat(Prefix + "VramWeight", DefaultVramWeight);
            set => EditorPrefs.SetFloat(Prefix + "VramWeight", value);
        }

        /// <summary>損得を LZ4 (AssetBundle) で圧縮したあとの大きさでも見積もる。</summary>
        public static bool Lz4Aware
        {
            get => EditorPrefs.GetBool(Prefix + "Lz4Aware", true);
            set => EditorPrefs.SetBool(Prefix + "Lz4Aware", value);
        }
    }
}
