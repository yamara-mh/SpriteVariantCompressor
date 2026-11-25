using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// uGUI Image に SpriteVariantSet を表示する。
    /// セットに UI 用マテリアルがあれば、バリアント番号を頂点の UV1 に書き込むので、同じセットなら色違いが混在していても
    /// 1 つのマテリアルでバッチングされ、Mask / RectMask2D も使える。
    /// UI 用マテリアルが無ければ (既定)、色違いごとの Sprite 用マテリアルで描く (Mask / RectMask2D は効かない)。
    /// 線対称で記録されたセットでは、メッシュを対称線で折り返して複製し、反転側も 1 回の描画で描く
    /// (Image Type は Simple / Filled を想定。Sliced / Tiled は非対応)。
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
                // UI 用マテリアルがあればそれ (Mask / RectMask2D 対応、色違いが混ざっても 1 バッチ)、
                // 無ければ色違いごとの Sprite 用マテリアルを使う
                var mat = variantSet.uiMaterial != null ? variantSet.uiMaterial : variantSet.GetSpriteMaterial(variant);
                if (variantSet.IsMirrored && variantSet.uiMaterial == null)
                    Debug.LogWarning("[SpriteVariantCompressor] 線対称のセットには UI 用マテリアルが必要です。セットを作り直してください: " + variantSet.name, this);
                if (mat != null && _image.material != mat) _image.material = mat;
            }

            var canvas = _image.canvas;
            if (canvas != null)
                canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;

            _image.SetVerticesDirty();
        }

        static readonly List<UIVertex> s_stream = new List<UIVertex>();

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive()) return;
            int count = variantSet != null ? Mathf.Max(1, variantSet.VariantCount) : 1;
            int k = Mathf.Clamp(variant, 0, count - 1);
            bool mirrored = variantSet != null && variantSet.IsMirrored;
            if (!mirrored)
            {
                var vert = new UIVertex();
                for (int i = 0; i < vh.currentVertCount; i++)
                {
                    vh.PopulateUIVertex(ref vert, i);
                    vert.uv1 = new Vector4(k, 0, 0, 0);
                    vh.SetUIVertex(vert, i);
                }

                return;
            }

            // 線対称: UV と位置の対応から対称線の位置を求め、三角形を折り返して足す
            s_stream.Clear();
            vh.GetUIVertexStream(s_stream);
            int n = s_stream.Count;
            if (n == 0) return;
            int axis = variantSet.MirrorFlipX ? 0 : 1;
            int iMin = 0, iMax = 0;
            for (int i = 1; i < n; i++)
            {
                if (s_stream[i].uv0[axis] < s_stream[iMin].uv0[axis]) iMin = i;
                if (s_stream[i].uv0[axis] > s_stream[iMax].uv0[axis]) iMax = i;
            }

            float u0 = s_stream[iMin].uv0[axis], u1 = s_stream[iMax].uv0[axis];
            float p0 = s_stream[iMin].position[axis], p1 = s_stream[iMax].position[axis];
            float line = u1 - u0 > 1e-6f ? p0 + (variantSet.mirrorLineUV - u0) * (p1 - p0) / (u1 - u0) : p0;
            float v0 = variantSet.ViewIndex(k), v1 = variantSet.ViewIndex(k, true);
            for (int i = 0; i < n; i++)
            {
                var vert = s_stream[i];
                vert.uv1 = new Vector4(v0, 0, 0, 0);
                s_stream[i] = vert;
            }

            for (int t = 0; t + 2 < n; t += 3)
                for (int j = 2; j >= 0; j--) // 折り返すと向きが逆になるので並びも逆にする
                {
                    var vert = s_stream[t + j];
                    var pos = vert.position;
                    pos[axis] = 2 * line - pos[axis];
                    vert.position = pos;
                    vert.uv1 = new Vector4(v1, 0, 0, 0);
                    s_stream.Add(vert);
                }

            vh.Clear();
            vh.AddUIVertexTriangleStream(s_stream);
            s_stream.Clear();
        }
    }
}
