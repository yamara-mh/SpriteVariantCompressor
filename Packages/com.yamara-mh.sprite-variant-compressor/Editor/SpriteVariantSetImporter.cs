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
        public const int Version = 11;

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
            bool pc = IsPcLike(ctx.selectedBuildTarget);

            // ---- インデックス (.svcset の中)。ビルダーが品質を測ったのと同じ圧縮済みデータをそのまま使う (PC は BC7 に圧縮)。
            // 元の大きさで描く Sprite もここで作る (ダイシングしていれば区間ごとの四角形)
            Sprite sprite = null, mirrorSprite = null;
            Texture2D index2 = null;
            Vector2Int indexSize = new Vector2Int(data.indexWidth, data.indexHeight);
            int indexSplit = data.IsIndexSplit ? data.indexSplit : 0;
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
                        index2 = baseSet.indexTexture2;
                        indexSize = baseSet.indexSize;
                        indexSplit = baseSet.indexSplit;
                    }
                }

                if (sprite == null)
                    ctx.LogImportWarning(SVCLoc.T("ベースのセットが見つかりません: ", "Base set not found: ") + (basePath ?? data.baseSetGuid));
            }
            else if (data.indexPng != null)
            {
                Texture2D indexTex;
                if (data.IsIndexSplit)
                {
                    // 2 枚に分けたインデックス: 行 0〜indexSplit−1 (細かい形式) と、それより上 (単純な所。大きなブロックの形式)
                    var all = TextureUtil.DecodePng(data.indexPng, out int iw, out int ih);
                    int hA = data.indexSplit, hB = ih - hA;
                    indexTex = MakeColorTexture(TextureUtil.EncodePng(SplitIndex.Rows(all, iw, 0, hA), iw, hA), data.indexAstc, iw, hA,
                        data.indexBlock, pc, data.compressionQuality, FilterMode.Point, baseName + "_Index");
                    index2 = MakeColorTexture(TextureUtil.EncodePng(SplitIndex.Rows(all, iw, hA, hB), iw, hB), data.index2Astc, iw, hB,
                        data.index2Block, pc, data.compressionQuality, FilterMode.Point, baseName + "_Index2");
                    ctx.AddObjectToAsset("index2", index2);
                }
                else
                {
                    indexTex = MakeColorTexture(data.indexPng, data.indexAstc, data.indexWidth, data.indexHeight,
                        data.indexBlock, pc, data.compressionQuality,
                        FilterMode.Point, baseName + "_Index");
                }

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
                    data.overlayBlock, pc, data.compressionQuality,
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
            set.indexTexture2 = index2;
            set.indexSize = indexSize;
            set.indexSplit = index2 != null ? indexSplit : 0;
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
            set.pointFilter = data.settings != null && data.settings.filterMode == FilterMode.Point;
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

            // ---- マテリアル (SpriteRenderer 用 1 つ + UI 用)
            var spriteShader = Shader.Find(SpriteVariantSet.SpriteShaderName);
            var uiShader = Shader.Find(SpriteVariantSet.UIShaderName);
            bool wantUi = data.settings != null && data.settings.generateUiMaterial;
            if (spriteShader == null || (uiShader == null && wantUi))
            {
                ctx.LogImportError("Sprite Variant Compressor shaders not found (URP is required).");
                return;
            }

            // マテリアルは全部の色違いで 1 つ (色違い・反転側は Renderer Shader User Value で選ぶ)
            set.spriteMaterial = new Material(spriteShader) { name = baseName + "_Sprite" };
            set.ApplyTo(set.spriteMaterial, 0);
            ctx.AddObjectToAsset("mat_sprite", set.spriteMaterial);
            // 色違いごとのマテリアルを作っておく (段 0 は共通のマテリアル)
            if (data.settings != null && data.settings.variantMaterials && set.ViewCount > 1)
            {
                set.variantMaterials = new Material[set.ViewCount];
                set.variantMaterials[0] = set.spriteMaterial;
                for (int v = 1; v < set.ViewCount; v++)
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
            int quality, FilterMode filter, string name)
        {
            var format = pc ? TextureFormat.BC7 : SVCFormats.ToTextureFormat(mobile);
            Texture2D tex;
            if (!pc && raw != null && raw.Length == SVCFormats.Bytes(mobile, w, h))
            {
                // ビルダーが品質を測ったのと同じ ASTC のデータをそのまま使う。
                // その GPU で使えない形式 (PC での ASTC) を直接 new すると警告が出るため、
                // 空の画像を最低品質で圧縮して器を作り、中身を差し替える
                tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                EditorUtility.CompressTexture(tex, format, 0);
                tex.LoadRawTextureData(raw);
            }
            else
            {
                var px = TextureUtil.DecodePng(png, out int pw, out int ph);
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
