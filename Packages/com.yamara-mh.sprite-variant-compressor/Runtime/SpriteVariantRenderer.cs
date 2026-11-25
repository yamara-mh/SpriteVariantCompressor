using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// SpriteRenderer に SpriteVariantSet を表示し、バリアント (色違い) を切り替える。
    /// バリアントごとの共有マテリアル (全セット共通のシェーダーバリアント) を割り当てる。
    /// MaterialPropertyBlock を使わないので SRP Batcher が効き、セットや色違いが混在しても SetPass Call は増えにくい。
    /// 線対称で記録されたセットでは、反転した 2 枚目の SpriteRenderer (保存されない隠れた子) を自動で作って重ねる。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SpriteRenderer))]
    [AddComponentMenu("Sprite Variant Compressor/Sprite Variant Renderer")]
    public sealed class SpriteVariantRenderer : MonoBehaviour
    {
        const string MirrorChildName = "__SpriteVariantMirror";

        [SerializeField] SpriteVariantSet variantSet;
        [SerializeField, Min(0)] int variant;

        SpriteRenderer _renderer;
        SpriteRenderer _mirror;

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

        /// <summary>線対称のセットで、反転側を描いている SpriteRenderer (無ければ null)。</summary>
        public SpriteRenderer MirrorRenderer => _mirror;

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

        void OnDisable() => DestroyMirror();

        void OnDestroy() => DestroyMirror();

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
            if (_renderer == null || variantSet == null)
            {
                DestroyMirror();
                return;
            }

            variantSet.ApplyTo(_renderer, variant);
            if (variantSet.IsMirrored && isActiveAndEnabled)
            {
                EnsureMirror();
                variantSet.ApplyTo(_mirror, variant, true);
                SyncMirror();
            }
            else
            {
                DestroyMirror();
            }
        }

        // 色・並び順・反転などは毎フレーム本体に合わせる (本体を直接いじっても追従する)
        void LateUpdate()
        {
            if (_mirror != null) SyncMirror();
        }

        void EnsureMirror()
        {
            if (_mirror != null) return;
            // 以前の隠れた子が残っていれば使う
            var t = transform.Find(MirrorChildName);
            if (t != null) _mirror = t.GetComponent<SpriteRenderer>();
            if (_mirror != null) return;
            var go = new GameObject(MirrorChildName)
            {
                hideFlags = HideFlags.HideAndDontSave,
                layer = gameObject.layer,
            };
            go.transform.SetParent(transform, false);
            _mirror = go.AddComponent<SpriteRenderer>();
        }

        void SyncMirror()
        {
            var r = _renderer;
            var m = _mirror;
            if (r == null || m == null || variantSet == null) return;
            var fs = variantSet.FlippedSprite;
            if (m.sprite != fs) m.sprite = fs;
            m.enabled = r.enabled;
            m.color = r.color;
            m.sortingLayerID = r.sortingLayerID;
            m.sortingOrder = r.sortingOrder;
            m.maskInteraction = r.maskInteraction;
            m.renderingLayerMask = r.renderingLayerMask;
            m.drawMode = r.drawMode;
            if (r.drawMode != SpriteDrawMode.Simple) m.size = r.size;
            m.gameObject.layer = gameObject.layer;
            // 本体が反転されていれば、反転側は逆向き・位置ずらしも逆
            bool fx = r.flipX ^ variantSet.MirrorFlipX, fy = r.flipY ^ variantSet.MirrorFlipY;
            if (m.flipX != fx) m.flipX = fx;
            if (m.flipY != fy) m.flipY = fy;
            var off = variantSet.MirrorLocalOffset;
            if (r.flipX) off.x = -off.x;
            if (r.flipY) off.y = -off.y;
            var mt = m.transform;
            if (mt.localPosition != off) mt.localPosition = off;
            if (mt.localRotation != Quaternion.identity) mt.localRotation = Quaternion.identity;
            if (mt.localScale != Vector3.one) mt.localScale = Vector3.one;
        }

        void DestroyMirror()
        {
            if (_mirror == null)
            {
                var t = transform != null ? transform.Find(MirrorChildName) : null;
                if (t == null) return;
                _mirror = t.GetComponent<SpriteRenderer>();
                if (_mirror == null) return;
            }

            var go = _mirror.gameObject;
            _mirror = null;
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }
    }
}
