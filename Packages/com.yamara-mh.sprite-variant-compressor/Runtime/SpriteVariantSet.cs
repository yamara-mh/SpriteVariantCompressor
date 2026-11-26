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
        static readonly int MirrorParamsId = Shader.PropertyToID("_MirrorParams");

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

        /// <summary>線対称: 0 = なし, 1 = 縦の対称線 (左右対称), 2 = 横の対称線 (上下対称)。</summary>
        public int mirrorAxis;
        /// <summary>反転側の位置ずらし (ローカル座標、ワールド単位。縦の対称線なら X、横なら Y)。</summary>
        public float mirrorOffset;
        /// <summary>対称線の位置 (Sprite のローカル座標、ワールド単位。縦の対称線なら X、横なら Y)。ピボットを対称線に置けば 0。</summary>
        public float mirrorLineUnits;
        /// <summary>反転側を描く Sprite (反転すると画像の外にはみ出す部分を除いたもの)。null なら sprite と同じ。</summary>
        public Sprite mirrorSprite;
        /// <summary>反転側で描くテクセルの範囲 (インデックス画像の座標。範囲外は透明)。</summary>
        public int mirrorMin;
        public int mirrorMax;
        /// <summary>反転側もそのまま側と同じパレットを使う (パレットは色違いの数だけ)。</summary>
        public bool mirrorSharedPalette;

        /// <summary>パレットを使わない (色違いを作る予定がない画像)。インデックス画像に色がそのまま入っている。</summary>
        public bool plain;
        /// <summary>インデックスをダイシングしている (sprite はブロックごとの四角形でアトラスを指す)。uGUI では Use Sprite Mesh が必要。</summary>
        public bool diced;
        /// <summary>Sprite が複数の四角形でできている (透明な所を描かない)。uGUI では Use Sprite Mesh で描くと負荷が下がる。</summary>
        public bool spriteMesh;

        /// <summary>反転側に使う Sprite。</summary>
        public Sprite FlippedSprite => mirrorSprite != null ? mirrorSprite : sprite;

        /// <summary>
        /// 線対称で記録されているか。そのときインデックスは片側だけで、反転した 2 枚目を重ねて全体を描く
        /// (SpriteVariantRenderer / SpriteVariantImage が自動で行う)。
        /// </summary>
        public bool IsMirrored => mirrorAxis != 0;
        public bool MirrorFlipX => mirrorAxis == 1;
        public bool MirrorFlipY => mirrorAxis == 2;

        /// <summary>反転側のローカル位置ずらし。</summary>
        public Vector3 MirrorLocalOffset => mirrorAxis == 1 ? new Vector3(mirrorOffset, 0, 0)
            : mirrorAxis == 2 ? new Vector3(0, mirrorOffset, 0) : Vector3.zero;

        public Material spriteMaterial;
        public Material[] spriteVariantMaterials = Array.Empty<Material>();
        public Material uiMaterial;

        public int VariantCount => variantNames != null ? variantNames.Length : 0;

        /// <summary>パレットの段数 (線対称なら色違いごとに「そのまま側」「反転側」の 2 段)。</summary>
        public int ViewCount => IsMirrored ? VariantCount * 2 : VariantCount;

        /// <summary>シェーダーに渡す段の番号 (_Variant / UI の uv1)。</summary>
        public int ViewIndex(int variant, bool flippedSide = false)
        {
            variant = Mathf.Clamp(variant, 0, Mathf.Max(1, VariantCount) - 1);
            return IsMirrored ? variant * 2 + (flippedSide ? 1 : 0) : variant;
        }

        public int IndexOf(string variantName) => variantNames == null ? -1 : Array.IndexOf(variantNames, variantName);

        /// <summary>シェーダーに渡すパレット情報 (G, パレットの段数, 1/G, 1/(G*段数))。パレットを使わないなら 0。</summary>
        public Vector4 PaletteParams
        {
            get
            {
                if (plain) return Vector4.zero; // x = 0: パレットを使わない
                float g = Mathf.Max(2, gridSize);
                float k = Mathf.Max(1, IsMirrored && !mirrorSharedPalette ? ViewCount : VariantCount);
                return new Vector4(g, k, 1f / g, 1f / (g * k));
            }
        }

        public Vector4 OverlayParams => HasOverlay
            ? new Vector4(overlayTilesX, overlayTilesY, Mathf.Max(1, overlayColumns), overlayTileSize)
            : new Vector4(0, 0, 1, overlayTileSize);

        /// <summary>インデックスでパレットの縦の位置を G に入れている (アルファの無い形式・2 チャンネルの形式)。</summary>
        public bool indexVInGreen;
        /// <summary>補間せずに画素をそのまま描く (フィルターモード Point)。</summary>
        public bool pointFilter;

        /// <summary>インデックス画像のサイズ (幅, 高さ)、Point なら z = 1、v が G なら w = 1。</summary>
        public Vector4 IndexParams
        {
            get
            {
                var tex = sprite != null ? sprite.texture : null;
                return new Vector4(tex != null ? tex.width : 1, tex != null ? tex.height : 1, pointFilter ? 1 : 0, indexVInGreen ? 1 : 0);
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
            material.SetVector(MirrorParamsId, IsMirrored ? new Vector4(mirrorAxis, mirrorMin, mirrorMax, mirrorSharedPalette ? 1 : 0) : Vector4.zero);
        }

        /// <summary>
        /// バリアント k を描く SpriteRenderer 用マテリアル。マテリアルが違ってもシェーダーバリアントは同じなので、
        /// SRP Batcher では SetPass Call を増やさずに切り替わる。
        /// 線対称のセットでは flippedSide = true で反転側 (2 枚目) 用のマテリアルを返す。
        /// </summary>
        public Material GetSpriteMaterial(int variant, bool flippedSide = false)
        {
            int v = ViewIndex(variant, flippedSide && IsMirrored);
            if (spriteVariantMaterials != null && v < spriteVariantMaterials.Length && spriteVariantMaterials[v] != null)
                return spriteVariantMaterials[v];

            return spriteMaterial;
        }

        /// <summary>
        /// SpriteRenderer にこのセットとバリアントを設定する (コンポーネントを使わない場合用)。
        /// MaterialPropertyBlock は使わない (SRP Batcher が無効になるため)。
        /// 線対称のセットでは片側しか描かれないので、反転側は SpriteVariantRenderer を使うか、
        /// 2 つ目の SpriteRenderer に flippedSide = true で設定し、flipX/flipY と MirrorLocalOffset を与える
        /// (ピボットが対称線にあれば MirrorLocalOffset は 0)。
        /// </summary>
        public void ApplyTo(SpriteRenderer renderer, int variant, bool flippedSide = false)
        {
            if (renderer == null) return;
            var sp = flippedSide && IsMirrored ? FlippedSprite : sprite;
            if (renderer.sprite != sp) renderer.sprite = sp;
            var mat = GetSpriteMaterial(variant, flippedSide);
            if (mat != null && renderer.sharedMaterial != mat) renderer.sharedMaterial = mat;
        }
    }
}
