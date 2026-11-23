using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// SpriteRenderer に SpriteVariantSet を表示し、バリアント (色違い) を切り替える。
    /// バリアントごとの共有マテリアル (全セット共通のシェーダーバリアント) を割り当てる。
    /// MaterialPropertyBlock を使わないので SRP Batcher が効き、セットや色違いが混在しても SetPass Call は増えにくい。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    [AddComponentMenu("Sprite Variant Compressor/Sprite Variant Renderer")]
    public sealed class SpriteVariantRenderer : MonoBehaviour
    {
        [SerializeField] SpriteVariantSet variantSet;
        [SerializeField, Min(0)] int variant;

        SpriteRenderer _renderer;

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

            variantSet.ApplyTo(_renderer, variant);
        }
    }
}
