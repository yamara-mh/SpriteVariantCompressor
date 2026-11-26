using System;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// .svcset を SpriteVariantSet (メイン) と、パレット / 差分タイル / 差分タイルの地図 / マテリアル (サブアセット) に展開する。
    /// インデックス・パレット・差分タイル・描画用の Sprite・マテリアルをすべてサブアセットとして作る。
    /// 差分タイルの形式はビルド先に合わせて選ぶ (モバイル = ASTC、PC = BC7)。ビルド先を切り替えると自動で作り直される。
    /// ASTC はビルダーが作った圧縮済みデータをそのまま使うので、インポートは速い。
    /// </summary>
    [ScriptedImporter(Version, SvcSetFile.Extension)]
    public sealed class SpriteVariantSetImporter : ScriptedImporter
    {
        public const int Version = 9;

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
            bool pc = data.standaloneUseBC7 && IsPcLike(ctx.selectedBuildTarget);

            // ---- インデックス (.svcset の中)。ビルダーが品質を測ったのと同じ圧縮済みデータをそのまま使う (PC は BC7 に圧縮)。
            // 元の大きさで描く Sprite もここで作る (ダイシングしていれば区間ごとの四角形)
            Sprite sprite = null, mirrorSprite = null;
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
                        mirrorSprite = baseSet.mirrorSprite;
                    }
                }

                if (sprite == null)
                    ctx.LogImportWarning(SVCLoc.T("ベースのセットが見つかりません: ", "Base set not found: ") + (basePath ?? data.baseSetGuid));
            }
            else if (data.indexPng != null)
            {
                var indexTex = MakeColorTexture(data.indexPng, data.indexAstc, data.indexWidth, data.indexHeight,
                    pc ? TextureFormat.BC7 : TextureUtil.ToTextureFormat(data.indexBlock), data.compressionQuality,
                    FilterMode.Point, baseName + "_Index");
                ctx.AddObjectToAsset("index", indexTex);
                sprite = DicedSprite.Create(indexTex, data, false, baseName + "_Sprite");
                ctx.AddObjectToAsset("sprite", sprite);
                if (data.IsMirrored && DicedSprite.NeedsMirrorClip(data))
                {
                    mirrorSprite = DicedSprite.Create(indexTex, data, true, baseName + "_SpriteFlip");
                    ctx.AddObjectToAsset("spriteFlip", mirrorSprite);
                }
            }
            else
            {
                ctx.LogImportError(SVCLoc.T("インデックスがありません。ビルダーで作り直してください。", "No index. Rebuild with the Builder."));
            }

            // ---- パレット (非圧縮)。パレットを使わないセットには無い
            Texture2D palette = null;
            if (!data.plain && data.palettePng != null)
            {
                var paletteRgba = TextureUtil.DecodePng(data.palettePng, out int pw, out int ph);
                palette = new Texture2D(pw, ph, TextureFormat.RGBA32, false, true)
                {
                    name = baseName + "_Palette", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                };
                palette.SetPixels32(paletteRgba);
                palette.Apply(false, false);
                MarkNotReadable(palette);
                ctx.AddObjectToAsset("palette", palette);
            }

            // ---- 差分タイル
            Texture2D atlas = null, map = null;
            if (data.HasOverlay)
            {
                atlas = MakeColorTexture(data.overlayPng, data.overlayAstc, data.atlasWidth, data.atlasHeight,
                    pc ? TextureFormat.BC7 : TextureUtil.ToTextureFormat(data.overlayBlock), data.compressionQuality,
                    FilterMode.Point, baseName + "_Overlay");
                ctx.AddObjectToAsset("overlay", atlas);

                int mw = data.overlayTilesX, mh = data.overlayTilesY * data.ViewCount;
                map = new Texture2D(mw, mh, TextureFormat.R8, false, true)
                {
                    name = baseName + "_OverlayMap", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                };
                map.LoadRawTextureData(data.overlayMap);
                map.Apply(false, false);
                MarkNotReadable(map);
                ctx.AddObjectToAsset("overlayMap", map);
            }

            // ---- セット本体
            var set = ScriptableObject.CreateInstance<SpriteVariantSet>();
            set.name = baseName;
            set.sprite = sprite;
            set.palette = palette;
            set.gridSize = data.gridSize;
            set.variantNames = data.variantNames;
            set.overlayAtlas = atlas;
            set.overlayMap = map;
            set.overlayTileSize = data.overlayTileSize;
            set.overlayTilesX = data.overlayTilesX;
            set.overlayTilesY = data.overlayTilesY;
            set.overlayColumns = data.overlayColumns;
            set.mirrorAxis = data.mirrorAxis;
            set.mirrorSharedPalette = data.mirrorSharedPalette;
            set.mirrorSprite = mirrorSprite;
            set.plain = data.plain;
            set.diced = data.IsDiced;
            set.spriteMesh = data.QuadRects.Length > 6;
            if (data.IsMirrored && sprite != null)
            {
                // 対称線の位置 (Sprite のローカル座標、ワールド単位)。ピボットを対称線に置けば 0
                var ir = data.report.indexRect;
                bool v = data.mirrorAxis == 1;
                float linePx = (data.mirrorSum + 1) * 0.5f - (v ? ir.x : ir.y); // 切り取った範囲の画素座標
                float pivotPx = v ? data.pivot.x * ir.width : data.pivot.y * ir.height;
                float ppu = data.pixelsPerUnit;
                set.mirrorLineUnits = (linePx - pivotPx) / Mathf.Max(1e-3f, ppu);
                set.mirrorOffset = 2 * set.mirrorLineUnits;
                if (data.IsDiced)
                {
                    // アトラスの座標では範囲を判定できない。反転側の範囲は Sprite (mirrorSprite) の形で切る
                    set.mirrorMin = -1000000;
                    set.mirrorMax = 1000000;
                }
                else
                {
                    int origin = v ? ir.x : ir.y;
                    set.mirrorMin = data.mirrorMin - origin;
                    set.mirrorMax = data.mirrorMax - origin;
                }
            }

            // ---- マテリアル (色違いごと + UI)
            var spriteShader = Shader.Find(SpriteVariantSet.SpriteShaderName);
            var uiShader = Shader.Find(SpriteVariantSet.UIShaderName);
            if (spriteShader == null || (uiShader == null && data.settings != null && (data.settings.generateUiMaterial || data.IsMirrored)))
            {
                ctx.LogImportError("Sprite Variant Compressor shaders not found (URP is required).");
                return;
            }

            int K = Mathf.Max(1, data.VariantCount);
            int V = data.IsMirrored ? K * 2 : K; // 線対称なら色違いごとに「そのまま側」「反転側」の 2 つ
            var mats = new Material[V];
            for (int v = 0; v < V; v++)
            {
                int k = data.IsMirrored ? v / 2 : v;
                string vn = k < data.VariantCount ? data.variantNames[k] : k.ToString();
                string side = data.IsMirrored ? (v % 2 == 0 ? "" : "_Flip") : "";
                mats[v] = new Material(spriteShader) { name = $"{baseName}_Sprite_{k}_{vn}{side}" };
                set.ApplyTo(mats[v], v);
                ctx.AddObjectToAsset("mat_sprite_" + v, mats[v]);
            }

            set.spriteMaterial = mats[0];
            set.spriteVariantMaterials = mats;
            if (data.settings != null && (data.settings.generateUiMaterial || data.IsMirrored))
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

        static Texture2D MakeColorTexture(byte[] png, byte[] precompressed, int w, int h, TextureFormat format,
            int quality, FilterMode filter, string name)
        {
            Texture2D tex;
            if (precompressed != null && IsAstc(format) && precompressed.Length == ExpectedAstcBytes(w, h, format))
            {
                // ビルダーが同じ形式で圧縮済み → そのまま使う (本格的な再圧縮はしない)。
                // ASTC 非対応の GPU (PC) で ASTC 形式を直接 new すると警告が出るため、
                // 空の画像を最低品質で圧縮して器を作り、中身を差し替える
                tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                EditorUtility.CompressTexture(tex, format, 0);
                tex.LoadRawTextureData(precompressed);
            }
            else
            {
                var px = TextureUtil.DecodePng(png, out int pw, out int ph);
                if (format == TextureFormat.BC7 && (pw % 4 != 0 || ph % 4 != 0))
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

        static bool IsAstc(TextureFormat f) => f.ToString().StartsWith("ASTC_", StringComparison.Ordinal);

        static int ExpectedAstcBytes(int w, int h, TextureFormat f)
        {
            int b;
            switch (f)
            {
                case TextureFormat.ASTC_4x4: b = 4; break;
                case TextureFormat.ASTC_5x5: b = 5; break;
                case TextureFormat.ASTC_6x6: b = 6; break;
                case TextureFormat.ASTC_8x8: b = 8; break;
                case TextureFormat.ASTC_10x10: b = 10; break;
                case TextureFormat.ASTC_12x12: b = 12; break;
                default: return -1;
            }

            return (int)TextureUtil.AstcBytes(w, h, b);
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
