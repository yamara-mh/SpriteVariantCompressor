using System;
using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// 1 着分の色違いセット。全バリアント共通のインデックス画像 (Sprite) と、
    /// バリアントごとの 2D カラーパレット (1 枚のテクスチャに縦に並べたもの) を持つ。
    /// 通常はビルダーが生成する .svcset ファイルのインポート結果 (メインオブジェクト) として作られ、
    /// テクスチャ・マテリアルはすべてそのサブアセット。ゲームで使う情報だけを持ち、
    /// 品質レポートや元画像の情報 (エディタ専用) は .svcset 側にだけ保存される。
    /// </summary>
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

        // 各項目の説明はインスペクタ (SpriteVariantSetEditor) に日英で表示する
        public Sprite sprite;
        public Texture2D palette;
        public int gridSize = 32;
        public string[] variantNames = Array.Empty<string>();

        public Texture2D overlayAtlas;
        public Texture2D overlayMap;
        public int overlayTileSize = 16;
        public int overlayTilesX;
        public int overlayTilesY;
        public int overlayColumns;

        public bool HasOverlay => overlayAtlas != null && overlayMap != null;

        public Material spriteMaterial;
        public Material[] spriteVariantMaterials = Array.Empty<Material>();
        public Material uiMaterial;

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

            return spriteMaterial;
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
        }
    }
}
