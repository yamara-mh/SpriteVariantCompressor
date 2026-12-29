using System;
using UnityEngine;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// 1 着分の色違いセット。全バリアント共通のインデックス画像 (Sprite) と、
    /// バリアントごとの 2D カラーパレット (1 枚のテクスチャに縦に並べたもの) を持つ。
    /// 通常はビルドで作る .svcset ファイルのインポート結果 (メインオブジェクト) として作られ、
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
        static readonly int MapParamsId = Shader.PropertyToID("_MapParams");
        static readonly int VariantId = Shader.PropertyToID("_Variant");

        // 各項目の説明はインスペクタ (SpriteVariantSetEditor) に日英で表示する
        public Sprite sprite;
        /// <summary>
        /// 複数の Sprite (サブアセット) を入れたときの全部 (1 つだけのセットでは空。先頭は sprite と同じ)。
        /// インデックス・パレット・マテリアルは共通なので、SpriteRenderer にどれを入れても同じマテリアルで描ける。
        /// </summary>
        public Sprite[] sprites = Array.Empty<Sprite>();
        public Texture2D palette;
        public int gridSize = 32;
        public string[] variantNames = Array.Empty<string>();

        /// <summary>単純描画 (パレット不使用)。インデックス画像に色がそのまま入っている。</summary>
        public bool plain;
        /// <summary>カラーシフト (朝・昼・夜など): 丸ごと入っている基準の絵の番号 (色違いの数と同じなら、どの色違いでもない共通の絵)。ほかの絵は、基準の絵にカラーシフト区画 (palette に入っている) を当てて描く。</summary>
        public int sharedBase;
        /// <summary>カラーシフトの追加の色違い: 基準の絵はベースのセットのもので、このセットの色違いは全部、地図を当てて描く。</summary>
        public bool sharedAddOn;
        /// <summary>カラーシフト区画の、1 枚あたりの点の数 (0 = カラーシフトを使っていない)。</summary>
        public Vector2Int mapNodes;
        /// <summary>白さの係数の地図も持つ (白い柄を残して地の色相だけを変える絵。読み込みが 1 回増える)。</summary>
        public bool mapWhite;
        /// <summary>カラーシフトの絵に透明な所がある。</summary>
        public bool sharedAlpha;
        /// <summary>カラーシフトを使っている。</summary>
        public bool IsShared => mapNodes.x > 1 && palette != null;
        /// <summary>インデックスをダイシングしている (sprite はブロックごとの四角形でアトラスを指す)。uGUI では Use Sprite Mesh が必要。</summary>
        public bool diced;
        /// <summary>Sprite が複数の四角形でできている (透明な所を描かない)。uGUI では Use Sprite Mesh で描くと負荷が下がる。</summary>
        public bool spriteMesh;

        /// <summary>SpriteRenderer 用のマテリアル (全部の色違いで共通。色違いは Renderer Shader User Value で選ぶ)。</summary>
        public Material spriteMaterial;
        /// <summary>
        /// 色違いごとの SpriteRenderer 用マテリアル (「色違いごとのマテリアルを作っておく」で作ったときだけ。
        /// 0 番は spriteMaterial)。あればこちらを使い、Renderer Shader User Value・実行時のマテリアルは使わない。
        /// </summary>
        public Material[] variantMaterials;
        /// <summary>uGUI 用のマテリアル (色違いは頂点の uv1 で選ぶ)。「uGUI 用マテリアルも作る」で作ったときだけ。</summary>
        public Material uiMaterial;

        public int VariantCount => variantNames != null ? variantNames.Length : 0;

        /// <summary>入っている Sprite の数 (普通のセットは 1)。</summary>
        public int SpriteCount => sprites != null && sprites.Length > 0 ? sprites.Length : 1;

        /// <summary>index 番の Sprite (範囲外なら端のもの)。</summary>
        public Sprite GetSprite(int index) => sprites != null && sprites.Length > 0 ? sprites[Mathf.Clamp(index, 0, sprites.Length - 1)] : sprite;

        /// <summary>名前で Sprite の番号を探す (無ければ -1)。</summary>
        public int IndexOfSprite(string spriteName)
        {
            for (int i = 0; i < SpriteCount; i++)
            {
                var s = GetSprite(i);
                if (s != null && s.name == spriteName) return i;
            }

            return -1;
        }

        /// <summary>このセットの Sprite か。</summary>
        public bool Contains(Sprite s) => s != null && (s == sprite || (sprites != null && Array.IndexOf(sprites, s) >= 0));

        /// <summary>範囲内に収めた色違いの番号 (シェーダーに渡す段の番号: Renderer Shader User Value / UI の uv1)。</summary>
        public int ClampVariant(int variant) => Mathf.Clamp(variant, 0, Mathf.Max(1, VariantCount) - 1);

        public int IndexOf(string variantName) => variantNames == null ? -1 : Array.IndexOf(variantNames, variantName);

        /// <summary>
        /// シェーダーに渡すパレット情報 (G, パレットの段数, 1 / テクスチャの幅, 1 / テクスチャの高さ)。パレットを使わないなら 0。
        /// パレットを圧縮したセットは、段ごとにブロックの倍数へ広げてある (幅・1 段の高さ ≧ G)。シェーダーは段の間隔を (高さ / 段数) で求める。
        /// </summary>
        public Vector4 PaletteParams
        {
            get
            {
                // カラーシフト: x = -1 (不透明な絵) か -2 (透明な所のある絵)、(基準の絵の番号 (追加の色違いは -1 - 番号), 1 / 地図の幅, 1 / 地図の高さ)
                if (IsShared) return new Vector4(sharedAlpha ? -2f : -1f, sharedAddOn ? -1 - sharedBase : sharedBase, 1f / palette.width, 1f / palette.height);
                if (plain) return Vector4.zero; // x = 0: パレットを使わない
                float g = Mathf.Max(2, gridSize);
                float k = Mathf.Max(1, VariantCount);
                float w = palette != null ? palette.width : g;
                float h = palette != null ? palette.height : g * k;
                return new Vector4(g, k, 1f / w, 1f / h);
            }
        }

        /// <summary>カラーシフト: 絵の中の位置 (0〜1。頂点の UV1) を地図の点の位置に変える倍率 (x, y)、白さの係数の地図までの高さ (z、テクセル。0 = 無い)、地図の 1 枚分の高さ (w、テクセル)。使わないなら 0。</summary>
        public Vector4 MapParams
        {
            get
            {
                if (!IsShared) return Vector4.zero;
                // 圧縮した地図は 1 枚ずつブロックの倍数へ広げてあるので、1 枚分の高さはテクスチャの高さから求める
                int maps = Mathf.Max(1, sharedAddOn || sharedBase >= VariantCount ? VariantCount : VariantCount - 1), stride = palette.height / (mapWhite ? maps * 2 : maps);
                return new Vector4(mapNodes.x - 1, mapNodes.y - 1, mapWhite ? stride * maps : 0, stride);
            }
        }

        /// <summary>描くときの補間 (0 = ポイント、1 = バイリニア、2 = FSR 1 (EASU))。</summary>
        public int filter = 1;

        /// <summary>FSR 1 で描く所: 1 画面画素あたりのテクセル数がこれ以下 (0.1〜3)。バイリニアで描く印のある四角形 (頂点の u が負) は、倍率によらずバイリニア。</summary>
        public float easuMaxScale = 0.99f;

        /// <summary>描き方のフラグ (1 = パレットの位置を丸める、2 = 画面全体が FSR 1 で拡大されるときは FSR 1 で描かない、4 = 色違いが 20 枚より多い)。</summary>
        public int flags;

        /// <summary>インデックス画像のサイズ (幅, 高さ)、補間 (z: 0 = バイリニア、1 = ポイント、2 + 倍率 (2.1〜5) = FSR 1 (EASU) とそれを使う倍率)、フラグ (w)。</summary>
        public Vector4 IndexParams
        {
            get
            {
                var tex = sprite != null ? sprite.texture : null;
                return new Vector4(tex != null ? tex.width : 1, tex != null ? tex.height : 1, filter == 0 ? 1 : filter == 2 ? 2 + Mathf.Clamp(easuMaxScale, 0.1f, 3f) : 0, flags);
            }
        }

        /// <summary>
        /// マテリアルにこのセットの情報を書き込む。インポート時に呼ばれるので通常は不要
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
            material.SetVector(MapParamsId, MapParams);
        }

        /// <summary>
        /// SpriteRenderer 用マテリアル (全部の色違いで共通)。色違いは ApplyTo で Renderer Shader User Value に設定する。
        /// </summary>
        public Material GetSpriteMaterial(int variant = 0) => VariantMaterial(ClampVariant(variant)) ?? spriteMaterial;

        /// <summary>色違いごとのマテリアルを作ってあるか。</summary>
        public bool HasVariantMaterials => variantMaterials != null && variantMaterials.Length > 1;

        /// <summary>作っておいた色違い variant 用のマテリアル (無ければ null)。</summary>
        Material VariantMaterial(int variant) =>
            HasVariantMaterials && variant < variantMaterials.Length && variantMaterials[variant] != null ? variantMaterials[variant] : null;

        /// <summary>
        /// SpriteRenderer にこのセットとバリアントを設定する (コンポーネントを使わない場合用)。
        /// マテリアルは共通で、色違いは Renderer Shader User Value で渡す
        /// (SRP Batcher が効く)。
        /// Renderer Shader User Value は保存されないので、読み込んだあと (OnEnable など) に毎回呼ぶこと。
        /// 複数の Sprite を入れたセットで、すでにこのセットの Sprite が入っていれば、それをそのまま使う。
        /// </summary>
        public void ApplyTo(SpriteRenderer renderer, int variant)
        {
            if (renderer == null) return;
            if (!Contains(renderer.sprite)) renderer.sprite = sprite;
            variant = ClampVariant(variant);
            var mat = VariantMaterial(variant); // 作っておいたマテリアル
            if (mat != null) TrySetUserValue(renderer, 0u);
            else
            {
                mat = spriteMaterial;
                if (!TrySetUserValue(renderer, (uint)variant)) mat = RuntimeMaterial(variant); // Renderer Shader User Value が使えない版
            }
            if (mat != null && renderer.sharedMaterial != mat) renderer.sharedMaterial = mat;
        }

        // ---- Renderer Shader User Value (Unity 6.3 以降。SpriteRenderer 用の API が無い版では使えない)
        static Action<SpriteRenderer, uint> s_setUserValue;
        static bool s_searched;

        /// <summary>
        /// SpriteRenderer で Renderer Shader User Value が使えるか (Unity 6.3 では MeshRenderer などだけで、SpriteRenderer はそれより新しい版)。
        /// 使えなければ、段ごとのマテリアルを実行時に作る (保存はしないので、配布する大きさは増えない)。
        /// </summary>
        public static bool UserValueSupported
        {
            get
            {
                TrySetUserValue(null, 0);
                return s_setUserValue != null;
            }
        }

        static bool TrySetUserValue(SpriteRenderer renderer, uint value)
        {
            if (!s_searched)
            {
                s_searched = true;
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                         System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
                var ext = typeof(SpriteRenderer).Assembly.GetType("UnityEngine.U2D.SpriteRendererDataAccessExtensions");
                var m = ext?.GetMethod("SetShaderUserValue", F, null, new[] { typeof(SpriteRenderer), typeof(uint) }, null);
                if (m != null) s_setUserValue = (Action<SpriteRenderer, uint>)Delegate.CreateDelegate(typeof(Action<SpriteRenderer, uint>), m);
                else
                {
                    var im = typeof(SpriteRenderer).GetMethod("SetShaderUserValue", F, null, new[] { typeof(uint) }, null)
                             ?? typeof(Renderer).GetMethod("SetShaderUserValue", F, null, new[] { typeof(uint) }, null);
                    if (im != null) s_setUserValue = (r, v) => im.Invoke(r, new object[] { v });
                }
            }

            if (s_setUserValue == null) return false;
            if (renderer != null) s_setUserValue(renderer, value);
            return true;
        }

        [NonSerialized] Material[] _runtimeMaterials;

        /// <summary>
        /// Renderer Shader User Value が使えないとき: 色違いごとのマテリアルを実行時に作る (使う色違いの分だけ、保存はしない)。
        /// HideFlags.DontSave は DontUnloadUnusedAsset を含み、セットを捨てたあともマテリアルとテクスチャが残り続けるので使わない。
        /// ここで作ったものは、どの Renderer も使わなくなれば Resources.UnloadUnusedAssets (シーンの切り替えなど) で解放される。
        /// </summary>
        Material RuntimeMaterial(int variant)
        {
            if (spriteMaterial == null) return null;
            if (_runtimeMaterials == null || _runtimeMaterials.Length < VariantCount) _runtimeMaterials = new Material[Mathf.Max(1, VariantCount)];
            if (variant < 0 || variant >= _runtimeMaterials.Length) return spriteMaterial;
            var m = _runtimeMaterials[variant];
            if (m == null)
            {
                m = _runtimeMaterials[variant] = new Material(spriteMaterial) { name = spriteMaterial.name + "_" + variant, hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild };
                m.SetFloat(VariantId, variant);
            }
            else if (IsStale(m))
            {
                // セットが作り直された (エディタ): 元のマテリアルの値を写し直す
                m.CopyPropertiesFromMaterial(spriteMaterial);
                m.SetFloat(VariantId, variant);
            }

            return m;
        }

        /// <summary>
        /// 実行時に作ったマテリアルの値が、今の spriteMaterial と違うか。作り直してもテクスチャの参照は変わらないので、値も全部比べる
        /// (パレットの大きさだけを変えたときは、_PaletteParams しか変わらない。古い大きさのまま新しいパレットを読むと、少しずれた別の色になる)。
        /// </summary>
        bool IsStale(Material m) =>
            m.shader != spriteMaterial.shader ||
            m.GetTexture(MainTexId) != spriteMaterial.GetTexture(MainTexId) || m.GetTexture(PaletteTexId) != spriteMaterial.GetTexture(PaletteTexId) ||
            !m.GetVector(IndexParamsId).Equals(spriteMaterial.GetVector(IndexParamsId)) ||
            !m.GetVector(PaletteParamsId).Equals(spriteMaterial.GetVector(PaletteParamsId)) ||
            !m.GetVector(MapParamsId).Equals(spriteMaterial.GetVector(MapParamsId));
    }
}
