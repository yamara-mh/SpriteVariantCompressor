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

            // 線対称: Sprite の座標 (ワールド単位) と UI の座標の対応から対称線の位置を求め、反転側の三角形を足す
            s_stream.Clear();
            vh.GetUIVertexStream(s_stream);
            int n = s_stream.Count;
            if (n == 0) return;
            var sp = variantSet.sprite;
            Vector2 uMin, uMax;
            if (sp != null && _image != null && _image.useSpriteMesh)
            {
                var sv = sp.vertices;
                uMin = sv[0];
                uMax = sv[0];
                foreach (var v in sv)
                {
                    uMin = Vector2.Min(uMin, v);
                    uMax = Vector2.Max(uMax, v);
                }
            }
            else if (sp != null)
            {
                uMin = sp.bounds.min;
                uMax = sp.bounds.max;
            }
            else return;

            Vector2 lMin = s_stream[0].position, lMax = s_stream[0].position;
            for (int i = 1; i < n; i++)
            {
                lMin = Vector2.Min(lMin, s_stream[i].position);
                lMax = Vector2.Max(lMax, s_stream[i].position);
            }

            Vector2 Map(Vector2 u) => new Vector2(
                uMax.x - uMin.x > 1e-6f ? lMin.x + (u.x - uMin.x) * (lMax.x - lMin.x) / (uMax.x - uMin.x) : lMin.x,
                uMax.y - uMin.y > 1e-6f ? lMin.y + (u.y - uMin.y) * (lMax.y - lMin.y) / (uMax.y - uMin.y) : lMin.y);

            int axis = variantSet.MirrorFlipX ? 0 : 1;
            var lineUnits = Vector2.zero;
            lineUnits[axis] = variantSet.mirrorLineUnits;
            float line = Map(lineUnits)[axis];
            float v0 = variantSet.ViewIndex(k), v1 = variantSet.ViewIndex(k, true);
            for (int i = 0; i < n; i++)
            {
                var vert = s_stream[i];
                vert.uv1 = new Vector4(v0, 0, 0, 0);
                s_stream[i] = vert;
            }

            var ms = variantSet.mirrorSprite;
            if (ms != null)
            {
                // 反転側は専用の Sprite (画像の外にはみ出す部分を除いたもの) の形で描く
                var mv = ms.vertices;
                var muv = ms.uv;
                var mt = ms.triangles;
                var baseVert = s_stream[0];
                for (int t = 0; t + 2 < mt.Length; t += 3)
                    for (int j = 2; j >= 0; j--)
                    {
                        int vi = mt[t + j];
                        var vert = baseVert;
                        var pos = (Vector3)Map(mv[vi]);
                        pos[axis] = 2 * line - pos[axis];
                        vert.position = pos;
                        vert.uv0 = muv[vi];
                        vert.uv1 = new Vector4(v1, 0, 0, 0);
                        s_stream.Add(vert);
                    }
            }
            else
            {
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
            }

            vh.Clear();
            vh.AddUIVertexTriangleStream(s_stream);
            s_stream.Clear();
        }
    }
}
