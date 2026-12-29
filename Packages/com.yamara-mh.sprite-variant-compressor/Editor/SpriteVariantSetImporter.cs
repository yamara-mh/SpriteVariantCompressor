using System;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// .svcset を SpriteVariantSet (メイン) と、サブアセット (インデックス・パレット・描画用の Sprite・マテリアル) に展開する。
    /// インデックスの形式はビルド先に合わせて選ぶ (モバイル = ASTC、PC = BC7)。ビルド先を切り替えると自動で作り直される。
    /// ASTC はビルドで作った圧縮済みデータをそのまま使うので、インポートは速い。
    /// </summary>
    [ScriptedImporter(Version, SvcSetFile.Extension)]
    public sealed class SpriteVariantSetImporter : ScriptedImporter
    {
        public const int Version = 21;

        // シェーダーの .meta の GUID
        const string SpriteShaderGuid = "f3b784aebcc345cf9c16b78d8e95bf2a", UIShaderGuid = "acde615b0a7a4703b26a6448114aa5d0";

        /// <summary>
        /// シェーダーを、先にインポートさせてから読む。Shader.Find だけでは、パッケージとセットを同時に取り込むとき
        /// (Library を消したあとなど) に見つからず、セットのインポートが失敗したままになる。
        /// </summary>
        static Shader LoadShader(AssetImportContext ctx, string guid, string name)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return Shader.Find(name);
            ctx.DependsOnArtifact(path);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            return shader != null ? shader : Shader.Find(name);
        }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            SvcSetData data;
            try
            {
                data = SvcSetFile.Read(ctx.assetPath);
            }
            catch (Exception e)
            {
                ctx.LogImportError(e.Message);
                return;
            }

            string baseName = System.IO.Path.GetFileNameWithoutExtension(ctx.assetPath);
            if (!data.IsBuilt)
            {
                // まだビルドしていない (元画像と設定だけ)
                var empty = ScriptableObject.CreateInstance<SpriteVariantSet>();
                empty.name = baseName;
                ctx.AddObjectToAsset("set", empty);
                ctx.SetMainObject(empty);
                return;
            }

            bool pc = IsPcLike(ctx.selectedBuildTarget);

            // ---- インデックス (.svcset の中)。ビルドで品質を測ったのと同じ圧縮済みデータをそのまま使う (PC は BC7 に圧縮)。
            // 元の大きさで描く Sprite もここで作る (ダイシングしていれば区間ごとの四角形)
            Sprite sprite = null;
            Sprite[] sprites = null; // 複数の Sprite (サブアセット) を入れたとき
            if (data.IsAddOn)
            {
                // 追加の色違い: ベースのセットのインデックス (Sprite) を使う
                string basePath = AssetDatabase.GUIDToAssetPath(data.baseSetGuid);
                if (!string.IsNullOrEmpty(basePath))
                {
                    ctx.DependsOnArtifact(basePath);
                    var baseSet = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(basePath);
                    if (baseSet != null)
                    {
                        sprite = baseSet.sprite;
                        sprites = baseSet.sprites;
                    }
                }

                if (sprite == null)
                    ctx.LogImportWarning(SVCLoc.T("ベースのセットが見つかりません: ", "Base set not found: ") + (basePath ?? data.baseSetGuid));
            }
            else if (data.indexPng != null || data.indexAstc != null)
            {
                var indexTex = MakeColorTexture(data.indexPng, data.indexAstc, data.indexWidth, data.indexHeight,
                    data.indexBlock, pc, data.compressionQuality,
                    FilterMode.Point, baseName + "_Index", data.indexPacked);
                ctx.AddObjectToAsset("index", indexTex);
                if (data.HasParts)
                {
                    sprites = new Sprite[data.parts.Length];
                    for (int i = 0; i < sprites.Length; i++)
                    {
                        sprites[i] = DicedSprite.Create(indexTex, data, data.parts[i].name, i);
                        ctx.AddObjectToAsset("sprite_" + data.parts[i].name, sprites[i]);
                    }

                    sprite = sprites[0];
                }
                else
                {
                    sprite = DicedSprite.Create(indexTex, data, baseName + "_Sprite");
                    ctx.AddObjectToAsset("sprite", sprite);
                }
            }
            else
            {
                ctx.LogImportError(SVCLoc.T("インデックスがありません。インスペクタで作り直してください。", "No index. Rebuild it in the Inspector."));
            }

            // ---- パレット。圧縮するなら段ごとにブロックの倍数へ広げた配置 (シェーダーは段の間隔をテクスチャの高さ / 段数で求める)。
            // モバイルはビルドで品質を測ったのと同じ ASTC のデータ、PC (ASTC が使えない GPU) は圧縮して展開した色を RGBA32 で。パレットを使わないセットには無い
            Texture2D palette = null;
            if (!data.plain && data.palettePng != null)
            {
                var paletteRgba = TextureUtil.DecodePng(data.palettePng, out int pw, out int ph);
                var pf = data.paletteFormat;
                int rows = Math.Max(1, ph / Math.Max(1, pw));
                int stride = SVCFormats.PaletteStride(pw, pf);
                bool useAstc = pf != SVCPaletteFormat.Uncompressed && !pc && data.paletteAstc != null &&
                               data.paletteAstc.Length == SVCFormats.PaletteBytes(pw, rows, pf);
                if (useAstc)
                {
                    // 器を作って中身を差し替える (インデックスと同じ。PC で ASTC を直接 new すると警告が出るため)
                    palette = new Texture2D(stride, stride * rows, TextureFormat.RGBA32, false, true);
                    EditorUtility.CompressTexture(palette, SVCFormats.ToTextureFormat(pf), 0);
                    palette.LoadRawTextureData(data.paletteAstc);
                }
                else
                {
                    var px = SVCFormats.PadPalette(paletteRgba, pw, rows, stride);
                    palette = new Texture2D(stride, stride * rows, TextureFormat.RGBA32, false, true);
                    palette.SetPixels32(px);
                    palette.Apply(false, false);
                }

                palette.name = baseName + "_Palette";
                palette.filterMode = FilterMode.Bilinear;
                palette.wrapMode = TextureWrapMode.Clamp;
                MarkNotReadable(palette);
                ctx.AddObjectToAsset("palette", palette);
            }

            // ---- カラーシフト区画 (カラーシフト)。パレットの場所に入れる
            if (data.IsShared && data.mapPng != null)
            {
                // 圧縮するなら 1 枚ずつブロックの倍数へ広げた配置 (シェーダーは 1 枚の高さをテクスチャの高さ / 枚数で求める)。PC (ASTC が使えない GPU) は、圧縮して展開した値を RGBA32 で
                var px = data.MapPixels(out int mw, out int mh);
                int n = mh / data.mapNodesY;
                var (sx, sy) = SpriteVariantBuilder.MapStride(mw, data.mapNodesY, data.mapFormat);
                palette = new Texture2D(sx, sy * n, TextureFormat.RGBA32, false, true);
                if (!pc && data.mapFormat > SVCMapFormat.Uncompressed && data.mapAstc != null)
                {
                    EditorUtility.CompressTexture(palette, SVCFormats.ToTextureFormat((SVCPaletteFormat)(int)data.mapFormat), 0);
                    palette.LoadRawTextureData(data.mapAstc);
                }
                else
                {
                    palette.SetPixels32(SpriteVariantBuilder.PadMap(px, mw, data.mapNodesY, n, sx, sy));
                    palette.Apply(false, false);
                }

                palette.name = baseName + "_ColorMap";
                palette.filterMode = FilterMode.Bilinear;
                palette.wrapMode = TextureWrapMode.Clamp;
                MarkNotReadable(palette);
                ctx.AddObjectToAsset("palette", palette);
            }

            // ---- セット本体
            var set = ScriptableObject.CreateInstance<SpriteVariantSet>();
            set.name = baseName;
            set.sprite = sprite;
            set.sprites = sprites ?? Array.Empty<Sprite>();
            set.palette = palette;
            set.gridSize = data.gridSize;
            set.variantNames = data.variantNames;
            set.plain = data.plain;
            set.sharedBase = data.sharedBase;
            set.sharedAddOn = data.IsShared && data.IsAddOn;
            set.mapNodes = new Vector2Int(data.mapNodesX, data.mapNodesY);
            set.mapWhite = data.mapWhite;
            set.sharedAlpha = data.sharedAlpha;
            set.filter = data.settings == null ? 1 : data.settings.filterMode == SVCFilter.Point ? 0 : data.settings.filterMode == SVCFilter.Easu ? 2 : 1;
            set.easuMaxScale = data.EasuScale;
            set.flags = data.settings == null ? 0 : data.settings.ShaderFlags;
            if (data.WideMasks) set.flags |= 4;
            set.diced = data.IsDiced;
            set.spriteMesh = data.QuadRects.Length > 6;

            // ---- マテリアル (SpriteRenderer 用 1 つ + UI 用)
            var spriteShader = LoadShader(ctx, SpriteShaderGuid, SpriteVariantSet.SpriteShaderName);
            var uiShader = LoadShader(ctx, UIShaderGuid, SpriteVariantSet.UIShaderName);
            bool wantUi = data.settings != null && data.settings.generateUiMaterial;
            if (spriteShader == null || (uiShader == null && wantUi))
            {
                ctx.LogImportError("Sprite Variant Compressor shaders not found (URP is required).");
                return;
            }

            // マテリアルは全部の色違いで 1 つ (色違いは Renderer Shader User Value で選ぶ)
            set.spriteMaterial = new Material(spriteShader) { name = baseName + "_Sprite" };
            set.ApplyTo(set.spriteMaterial, 0);
            ctx.AddObjectToAsset("mat_sprite", set.spriteMaterial);
            // 色違いごとのマテリアルを作っておく (段 0 は共通のマテリアル)
            if (data.settings != null && data.settings.variantMaterials && set.VariantCount > 1)
            {
                set.variantMaterials = new Material[set.VariantCount];
                set.variantMaterials[0] = set.spriteMaterial;
                for (int v = 1; v < set.VariantCount; v++)
                {
                    var m = new Material(spriteShader) { name = baseName + "_Sprite_" + v };
                    set.ApplyTo(m, v);
                    set.variantMaterials[v] = m;
                    ctx.AddObjectToAsset("mat_sprite_" + v, m);
                }
            }
            if (wantUi)
            {
                set.uiMaterial = new Material(uiShader) { name = baseName + "_UI" };
                set.ApplyTo(set.uiMaterial, 0);
                ctx.AddObjectToAsset("mat_ui", set.uiMaterial);
            }

            ctx.AddObjectToAsset("set", set);
            ctx.SetMainObject(set);
        }

        /// <summary>ASTC が使えない (PC 系の) ビルド先か。</summary>
        public static bool IsPcLike(BuildTarget t)
        {
            switch (t)
            {
                case BuildTarget.Android:
                case BuildTarget.iOS:
                case BuildTarget.tvOS:
                case BuildTarget.VisionOS:
                    return false;
                default:
                    return true;
            }
        }

        /// <param name="mobile">モバイル向けの形式 (raw はこの形式で圧縮済み)。</param>
        /// <param name="pc">PC 向け (ASTC が使えない GPU) なら BC7 に作り直す。</param>
        static Texture2D MakeColorTexture(byte[] png, byte[] raw, int w, int h, SVCFormat mobile, bool pc,
            int quality, FilterMode filter, string name, bool packedIndex = false)
        {
            var format = pc ? TextureFormat.BC7 : SVCFormats.ToTextureFormat(mobile);
            Texture2D tex;
            if (!pc && raw != null && raw.Length == SVCFormats.Bytes(mobile, w, h))
            {
                // ビルドで品質を測ったのと同じ ASTC のデータをそのまま使う。
                // その GPU で使えない形式 (PC での ASTC) を直接 new すると警告が出るため、
                // 空の画像を最低品質で圧縮して器を作り、中身を差し替える
                tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                EditorUtility.CompressTexture(tex, format, 0);
                tex.LoadRawTextureData(raw);
            }
            else
            {
                // 圧縮前の PNG が無ければ、ASTC を展開した値から作る (PC は BC7)
                int pw = w, ph = h;
                var px = png != null ? TextureUtil.DecodePng(png, out pw, out ph) : TextureUtil.DecodeRaw(raw, w, h, mobile);
                if (px == null) throw new InvalidOperationException("index decode failed");
                if (png != null && packedIndex) SvcSetData.UnpackIndex(px);
                if (pc && (pw % 4 != 0 || ph % 4 != 0))
                {
                    // BC7 は 4 の倍数のサイズが必要。端の画素を複製して広げる
                    // (Sprite の範囲は元のまま。シェーダーはテクスチャの実サイズで読むので見た目は変わらない)
                    px = PadToMultiple(px, pw, ph, 4, out pw, out ph);
                }

                tex = new Texture2D(pw, ph, TextureFormat.RGBA32, false, true);
                tex.SetPixels32(px);
                tex.Apply(false, false);
                EditorUtility.CompressTexture(tex, format, quality);
            }

            tex.name = name;
            tex.filterMode = filter;
            tex.wrapMode = TextureWrapMode.Clamp;
            MarkNotReadable(tex);
            return tex;
        }

        static Color32[] PadToMultiple(Color32[] px, int w, int h, int m, out int nw, out int nh)
        {
            nw = (w + m - 1) / m * m;
            nh = (h + m - 1) / m * m;
            var o = new Color32[nw * nh];
            for (int y = 0; y < nh; y++)
            {
                int sy = Math.Min(y, h - 1);
                for (int x = 0; x < nw; x++) o[y * nw + x] = px[sy * w + Math.Min(x, w - 1)];
            }

            return o;
        }

        /// <summary>
        /// 読み書き不可として保存する (ゲーム中に CPU 側へ画素のコピーが残らず、メモリが 2 倍にならない)。
        /// 画素データ自体はアセットに保存される。
        /// </summary>
        static void MarkNotReadable(Texture2D tex)
        {
            var so = new SerializedObject(tex);
            var p = so.FindProperty("m_IsReadable");
            if (p == null) return;
            p.boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
