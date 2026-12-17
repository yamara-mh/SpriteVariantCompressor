using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// SpriteRenderer に SpriteVariantSet を表示し、バリアント (色違い) を切り替える。
    /// セットに 1 つの共有マテリアル (全セット共通のシェーダーバリアント) を割り当て、色違いは Renderer Shader User Value で渡す
    /// (使えない版では色違いごとのマテリアル)。SRP Batcher が効き、セットや色違いが混在しても SetPass Call は増えにくい。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    [AddComponentMenu("Sprite Variant Compressor/Sprite Variant Renderer")]
    public sealed class SpriteVariantRenderer : MonoBehaviour
    {
        [SerializeField] SpriteVariantSet variantSet;
        [SerializeField, Min(0)] int variant;
        [SerializeField, Min(0), Tooltip("複数の Sprite を入れたセットで、どれを描くか (0 から)。 / Which sprite to draw in a set with several sprites (0-based).")] int spriteIndex;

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
            var s = variantSet.GetSprite(spriteIndex);
            if (_renderer.sprite != s) _renderer.sprite = s;
            variantSet.ApplyTo(_renderer, variant);
        }
    }
}
