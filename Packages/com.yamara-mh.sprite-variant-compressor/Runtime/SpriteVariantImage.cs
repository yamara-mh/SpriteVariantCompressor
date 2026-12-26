using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;
using UnityEngine.UI;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// uGUI Image に SpriteVariantSet を表示する。
    /// セットの UI 用マテリアル (設定の「uGUI 用マテリアルも作る」) で描き、バリアント番号を頂点の UV1 に書き込むので、
    /// 同じセットなら色違いが混在していても 1 つのマテリアルでバッチングされ、Mask / RectMask2D も使える。
    /// ダイシングしたセットでは Use Sprite Mesh を自動でオンにする。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    [AddComponentMenu("Sprite Variant Compressor/Sprite Variant Image")]
    public sealed class SpriteVariantImage : BaseMeshEffect
    {
        [SerializeField] SpriteVariantSet variantSet;
        [SerializeField, Min(0)] int variant;
        [SerializeField, Min(0), Tooltip("複数の Sprite を入れたセットで、どれを描くか (0 から)。 / Which sprite to draw in a set with several sprites (0-based).")] int spriteIndex;

        Image _image;

        public SpriteVariantSet VariantSet
        {
            get => variantSet;
            set
            {
                variantSet = value;
                Apply();
            }
        }

        public int Variant
        {
            get => variant;
            set
            {
                variant = value;
                Apply();
            }
        }

        /// <summary>複数の Sprite (サブアセット) を入れたセットで、どれを描くか。</summary>
        public int SpriteIndex
        {
            get => spriteIndex;
            set
            {
                spriteIndex = value;
                Apply();
            }
        }

        /// <summary>サブアセットの名前で Sprite を選ぶ。</summary>
        public bool SetSprite(string spriteName)
        {
            int i = variantSet != null ? variantSet.IndexOfSprite(spriteName) : -1;
            if (i < 0) return false;
            SpriteIndex = i;
            return true;
        }

        public void SetVariant(int index) => Variant = index;

        public bool SetVariant(string variantName)
        {
            if (variantSet == null) return false;
            int i = variantSet.IndexOf(variantName);
            if (i < 0) return false;
            Variant = i;
            return true;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            Apply();
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this != null) Apply();
            };
        }
#endif

        public void Apply()
        {
            if (_image == null) _image = GetComponent<Image>();
            if (_image == null) return;

            if (variantSet != null)
            {
                var s = variantSet.GetSprite(spriteIndex);
                if (_image.sprite != s) _image.sprite = s;
                // ダイシングした Sprite はブロックごとの四角形なので、Sprite のメッシュで描く必要がある。
                // ダイシングしていなくても、Sprite のメッシュで描くと透明な所を描かずに済む
                if ((variantSet.diced || variantSet.spriteMesh) && !_image.useSpriteMesh) _image.useSpriteMesh = true;
                // UI 用マテリアル (Mask / RectMask2D 対応、色違いが混ざっても 1 バッチ。色違いは頂点の uv1 で渡す)
                var mat = variantSet.uiMaterial;
                if (mat == null)
                    Debug.LogWarning("[SpriteVariantCompressor] uGUI で描くには UI 用マテリアルが必要です。.svcset の設定で「uGUI 用マテリアルも作る」をオンにして作り直してください: " + variantSet.name, this);
                else if (_image.material != mat) _image.material = mat;
            }

            var canvas = _image.canvas;
            if (canvas != null)
                canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;

            _image.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive()) return;
            int k = variantSet != null ? variantSet.ClampVariant(variant) : 0;
            // 似た画像の共有: 色の変化の地図を読む位置 (Sprite の UV1) も渡す。Image は Sprite の頂点を同じ順に並べる
            NativeSlice<Vector2> map = default;
            var sprite = variantSet != null && variantSet.IsShared && _image != null ? _image.sprite : null;
            if (sprite != null && sprite.HasVertexAttribute(VertexAttribute.TexCoord1)) map = sprite.GetVertexAttribute<Vector2>(VertexAttribute.TexCoord1);
            bool hasMap = map.Length > 0 && map.Length == vh.currentVertCount;
            var vert = new UIVertex();
            for (int i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref vert, i);
                vert.uv1 = hasMap ? new Vector4(k, map[i].x, map[i].y, 0) : new Vector4(k, 0, 0, 0);
                vh.SetUIVertex(vert, i);
            }
        }
    }
}
