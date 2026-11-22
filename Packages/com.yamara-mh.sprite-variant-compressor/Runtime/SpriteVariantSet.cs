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

        public const string OverlayKeyword = "SVC_OVERLAY";

        static readonly int PaletteTexId = Shader.PropertyToID("_PaletteTex");
        static readonly int PaletteParamsId = Shader.PropertyToID("_PaletteParams");
        static readonly int OverlayAtlasId = Shader.PropertyToID("_OverlayAtlas");
        static readonly int OverlayMapId = Shader.PropertyToID("_OverlayMap");
        static readonly int OverlayParamsId = Shader.PropertyToID("_OverlayParams");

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

        [Tooltip("SpriteRenderer 用マテリアル (ビルダーが自動生成)。")]
        public Material spriteMaterial;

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

        /// <summary>マテリアルにパレットを設定する (自前のマテリアルを使う場合用)。</summary>
        public Vector4 OverlayParams => new Vector4(overlayTilesX, overlayTilesY, Mathf.Max(1, overlayColumns), overlayTileSize);

        public void ApplyTo(Material material)
        {
            if (material == null) return;
            material.SetTexture(PaletteTexId, palette);
            material.SetVector(PaletteParamsId, PaletteParams);
            if (HasOverlay)
            {
                material.SetTexture(OverlayAtlasId, overlayAtlas);
                material.SetTexture(OverlayMapId, overlayMap);
                material.SetVector(OverlayParamsId, OverlayParams);
                material.EnableKeyword(OverlayKeyword);
            }
            else
            {
                material.SetTexture(OverlayAtlasId, null);
                material.SetTexture(OverlayMapId, null);
                material.DisableKeyword(OverlayKeyword);
            }
        }

        public void ApplyTo(MaterialPropertyBlock block)
        {
            if (block == null) return;
            if (palette != null) block.SetTexture(PaletteTexId, palette);
            block.SetVector(PaletteParamsId, PaletteParams);
            if (HasOverlay)
            {
                block.SetTexture(OverlayAtlasId, overlayAtlas);
                block.SetTexture(OverlayMapId, overlayMap);
                block.SetVector(OverlayParamsId, OverlayParams);
            }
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
