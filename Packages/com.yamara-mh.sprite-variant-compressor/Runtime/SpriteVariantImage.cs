using UnityEngine;
using UnityEngine.UI;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// uGUI Image に SpriteVariantSet を表示する。
    /// セットに UI 用マテリアルがあれば、バリアント番号を頂点の UV1 に書き込むので、同じセットなら色違いが混在していても
    /// 1 つのマテリアルでバッチングされ、Mask / RectMask2D も使える。
    /// UI 用マテリアルが無ければ (既定)、色違いごとの Sprite 用マテリアルで描く (Mask / RectMask2D は効かない)。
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
                if (_image.sprite != variantSet.sprite) _image.sprite = variantSet.sprite;
                // ダイシングした Sprite はブロックごとの四角形なので、Sprite のメッシュで描く必要がある。
                // ダイシングしていなくても、Sprite のメッシュで描くと透明な所を描かずに済む
                if ((variantSet.diced || variantSet.spriteMesh) && !_image.useSpriteMesh) _image.useSpriteMesh = true;
                // UI 用マテリアル (Mask / RectMask2D 対応、色違いが混ざっても 1 バッチ。色違いは頂点の uv1 で渡す)
                var mat = variantSet.uiMaterial;
                if (mat == null)
                    Debug.LogWarning("[SpriteVariantCompressor] uGUI で描くには UI 用マテリアルが必要です。ビルダーで「uGUI 用マテリアルも作る」をオンにして作り直してください: " + variantSet.name, this);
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
            int count = variantSet != null ? Mathf.Max(1, variantSet.VariantCount) : 1;
            int k = Mathf.Clamp(variant, 0, count - 1);
            var vert = new UIVertex();
            for (int i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref vert, i);
                vert.uv1 = new Vector4(k, 0, 0, 0);
                vh.SetUIVertex(vert, i);
            }
        }
    }
}
