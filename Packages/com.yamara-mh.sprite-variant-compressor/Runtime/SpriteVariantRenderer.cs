using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// SpriteRenderer に SpriteVariantSet を表示し、バリアント (色違い) を切り替える。
    /// バリアントは MaterialPropertyBlock で渡すため、マテリアルは複製されない。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    [AddComponentMenu("Sprite Variant Compressor/Sprite Variant Renderer")]
    public sealed class SpriteVariantRenderer : MonoBehaviour
    {
        static readonly int VariantId = Shader.PropertyToID("_Variant");

        [SerializeField] SpriteVariantSet variantSet;
        [SerializeField, Min(0)] int variant;

        SpriteRenderer _renderer;
        MaterialPropertyBlock _block;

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

        void OnEnable() => Apply();

#if UNITY_EDITOR
        void OnValidate()
        {
            // OnValidate 中に Renderer を書き換えると警告が出るため 1 フレーム遅らせる
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this != null) Apply();
            };
        }
#endif

        public void Apply()
        {
            if (_renderer == null) _renderer = GetComponent<SpriteRenderer>();
            if (_renderer == null || variantSet == null) return;

            if (_renderer.sprite != variantSet.sprite) _renderer.sprite = variantSet.sprite;
            if (variantSet.spriteMaterial != null && _renderer.sharedMaterial != variantSet.spriteMaterial)
                _renderer.sharedMaterial = variantSet.spriteMaterial;

            if (_block == null) _block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_block);
            variantSet.ApplyTo(_block);
            int count = Mathf.Max(1, variantSet.VariantCount);
            _block.SetFloat(VariantId, Mathf.Clamp(variant, 0, count - 1));
            _renderer.SetPropertyBlock(_block);
        }
    }
}
