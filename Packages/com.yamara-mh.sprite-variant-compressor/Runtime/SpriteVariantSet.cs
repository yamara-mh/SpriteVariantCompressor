using System;
using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// 1 着分の色違いセット。全バリアント共通のインデックス画像 (Sprite) と、
    /// バリアントごとの 2D カラーパレット (1 枚のテクスチャに縦に並べたもの) を持つ。
    /// </summary>
    [CreateAssetMenu(menuName = "Sprite Variant Compressor/Variant Set (empty)", fileName = "SpriteVariantSet")]
    public sealed class SpriteVariantSet : ScriptableObject
    {
        public const string SpriteShaderName = "SpriteVariantCompressor/Sprite";
        public const string UIShaderName = "SpriteVariantCompressor/UI";

        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        static readonly int IndexParamsId = Shader.PropertyToID("_IndexParams");
        static readonly int PaletteTexId = Shader.PropertyToID("_PaletteTex");
        static readonly int PaletteParamsId = Shader.PropertyToID("_PaletteParams");
        static readonly int OverlayAtlasId = Shader.PropertyToID("_OverlayAtlas");
        static readonly int OverlayMapId = Shader.PropertyToID("_OverlayMap");
        static readonly int OverlayParamsId = Shader.PropertyToID("_OverlayParams");
        static readonly int VariantId = Shader.PropertyToID("_Variant");

        [Tooltip("全バリアント共通のインデックス画像。RGB = パレット X, A = パレット Y。")]
        public Sprite sprite;

        [Tooltip("バリアントごとの G×G パレットを縦に並べたテクスチャ (幅 G, 高さ G×バリアント数)。")]
        public Texture2D palette;

        [Tooltip("パレット 1 枚の一辺 (G)。")]
        public int gridSize = 32;

        public string[] variantNames = Array.Empty<string>();

        [Header("装飾タイル (バリアント固有の部分)")]
        [Tooltip("バリアント固有の装飾を含むタイルを並べたアトラス (無ければ空)。")]
        public Texture2D overlayAtlas;

        [Tooltip("タイル → アトラス番号の対応表 (幅 tilesX, 高さ tilesY×バリアント数, R8)。")]
        public Texture2D overlayMap;

        public int overlayTileSize = 16;
        public int overlayTilesX;
        public int overlayTilesY;
        public int overlayColumns;

        public bool HasOverlay => overlayAtlas != null && overlayMap != null;

        [Tooltip("SpriteRenderer 用マテリアル (バリアント 0 と同じ。ビルダーが自動生成)。")]
        public Material spriteMaterial;

        [Tooltip("SpriteRenderer 用のバリアント別マテリアル (ビルダーが自動生成)。" +
                 "シェーダーバリアントは共通なので、どれを使っても SRP Batcher のバッチは途切れない。")]
        public Material[] spriteVariantMaterials = Array.Empty<Material>();

        [NonSerialized] Material[] _runtimeVariantMaterials;

        [Tooltip("uGUI Image 用マテリアル (ビルダーが自動生成)。")]
        public Material uiMaterial;

        public SpriteVariantReport report = new SpriteVariantReport();

        // 再ビルド用 (エディタ専用の情報だが、参照で元画像がビルドに含まれないよう GUID 文字列で持つ)
        [HideInInspector] public string[] sourceGuids = Array.Empty<string>();
        [HideInInspector] public string buildSettingsJson;

        public int VariantCount => variantNames != null ? variantNames.Length : 0;

        public int IndexOf(string variantName) => variantNames == null ? -1 : Array.IndexOf(variantNames, variantName);

        /// <summary>シェーダーに渡すパレット情報 (G, バリアント数, 1/G, 1/(G*数))。</summary>
        public Vector4 PaletteParams
        {
            get
            {
                float g = Mathf.Max(2, gridSize);
                float k = Mathf.Max(1, VariantCount);
                return new Vector4(g, k, 1f / g, 1f / (g * k));
            }
        }

        public Vector4 OverlayParams => HasOverlay
            ? new Vector4(overlayTilesX, overlayTilesY, Mathf.Max(1, overlayColumns), overlayTileSize)
            : new Vector4(0, 0, 1, overlayTileSize);

        /// <summary>インデックス画像のサイズ (幅, 高さ)。</summary>
        public Vector4 IndexParams
        {
            get
            {
                var tex = sprite != null ? sprite.texture : null;
                return tex != null ? new Vector4(tex.width, tex.height, 0, 0) : new Vector4(1, 1, 0, 0);
            }
        }

        void OnEnable()
        {
            // 旧版 (Built-in / キーワード方式) で生成したマテリアルを現行シェーダーの値に合わせる
            if (sprite == null) return;
            var ip = IndexParams;
            foreach (var m in new[] { spriteMaterial, uiMaterial })
                if (m != null && m.HasProperty(IndexParamsId) && m.GetVector(IndexParamsId) != ip) ApplyTo(m);
            if (spriteVariantMaterials != null)
                for (int k = 0; k < spriteVariantMaterials.Length; k++)
                {
                    var m = spriteVariantMaterials[k];
                    if (m != null && m.HasProperty(IndexParamsId) && m.GetVector(IndexParamsId) != ip) ApplyTo(m, k);
                }
        }

        /// <summary>
        /// マテリアルにこのセットの情報を書き込む。ビルダーが生成時に呼ぶので通常は不要
        /// (自前のマテリアルを使う場合用)。
        /// </summary>
        public void ApplyTo(Material material) => ApplyTo(material, 0);

        /// <summary>マテリアルにこのセットの情報と基準バリアントを書き込む。</summary>
        public void ApplyTo(Material material, int variant)
        {
            if (material == null) return;
            material.SetFloat(VariantId, variant);
            material.shaderKeywords = Array.Empty<string>();
            if (sprite != null) material.SetTexture(MainTexId, sprite.texture);
            material.SetVector(IndexParamsId, IndexParams);
            material.SetTexture(PaletteTexId, palette);
            material.SetVector(PaletteParamsId, PaletteParams);
            material.SetTexture(OverlayAtlasId, HasOverlay ? overlayAtlas : null);
            material.SetTexture(OverlayMapId, HasOverlay ? overlayMap : null);
            material.SetVector(OverlayParamsId, OverlayParams);
        }

        /// <summary>
        /// バリアント k を描く SpriteRenderer 用マテリアル。マテリアルが違ってもシェーダーバリアントは同じなので、
        /// SRP Batcher では SetPass Call を増やさずに切り替わる。
        /// </summary>
        public Material GetSpriteMaterial(int variant)
        {
            int count = Mathf.Max(1, VariantCount);
            variant = Mathf.Clamp(variant, 0, count - 1);
            if (spriteVariantMaterials != null && variant < spriteVariantMaterials.Length && spriteVariantMaterials[variant] != null)
                return spriteVariantMaterials[variant];

            // 旧版のアセット (バリアント別マテリアルなし) 用の代替。保存はされないので再ビルドを推奨
            if (spriteMaterial == null) return null;
            if (_runtimeVariantMaterials == null || _runtimeVariantMaterials.Length != count)
                _runtimeVariantMaterials = new Material[count];
            var m = _runtimeVariantMaterials[variant];
            if (m == null)
            {
                m = new Material(spriteMaterial) { name = spriteMaterial.name + "_" + variant, hideFlags = HideFlags.DontSave };
                ApplyTo(m, variant);
                _runtimeVariantMaterials[variant] = m;
            }
            return m;
        }

        /// <summary>
        /// SpriteRenderer にこのセットとバリアントを設定する (コンポーネントを使わない場合用)。
        /// MaterialPropertyBlock は使わない (SRP Batcher が無効になるため)。
        /// </summary>
        public void ApplyTo(SpriteRenderer renderer, int variant)
        {
            if (renderer == null) return;
            if (renderer.sprite != sprite) renderer.sprite = sprite;
            var mat = GetSpriteMaterial(variant);
            if (mat != null && renderer.sharedMaterial != mat) renderer.sharedMaterial = mat;
            // 旧版が残した MaterialPropertyBlock は SRP Batcher を無効にするので消す
            if (renderer.HasPropertyBlock()) renderer.SetPropertyBlock(null);
        }
    }

    [Serializable]
    public sealed class SpriteVariantReport
    {
        public int sourceWidth;
        public int sourceHeight;
        public RectInt indexRect;
        public string indexFormat;
        public long indexBytes;
        public long paletteBytes;
        public int overlayTiles;
        public long overlayBytes;
        public string baselineFormat;
        public long baselineBytesTotal;
        public float[] psnr = Array.Empty<float>();
        public float[] baselinePsnr = Array.Empty<float>();
        public bool decodedIndexUsed;
        public string notes;

        public long TotalBytes => indexBytes + paletteBytes + overlayBytes;
        public float SizeRatio => baselineBytesTotal > 0 ? TotalBytes / (float)baselineBytesTotal : 0f;
    }
}
