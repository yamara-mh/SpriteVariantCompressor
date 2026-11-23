using System;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// .svcset を SpriteVariantSet (メイン) と、インデックス / パレット / 飾りタイル / 飾りタイルの地図 /
    /// Sprite / マテリアル (サブアセット) に展開する。
    /// テクスチャ形式はビルド先に合わせて選ぶ (モバイル = ASTC、PC = BC7)。ビルド先を切り替えると自動で作り直される。
    /// ASTC はビルダーが作った圧縮済みデータをそのまま使うので、インポートは速い。
    /// </summary>
    [ScriptedImporter(Version, SvcSetFile.Extension)]
    public sealed class SpriteVariantSetImporter : ScriptedImporter
    {
        public const int Version = 1;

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

            // ---- インデックス + Sprite
            var index = MakeColorTexture(data.indexPng, data.indexAstc, data.indexWidth, data.indexHeight,
                pc ? TextureFormat.BC7 : TextureUtil.ToTextureFormat(data.indexBlock), data.compressionQuality,
                FilterMode.Point, baseName + "_Index");
            ctx.AddObjectToAsset("index", index);
            var sprite = Sprite.Create(index, new Rect(0, 0, data.indexWidth, data.indexHeight), data.pivot, data.pixelsPerUnit,
                0, SpriteMeshType.FullRect, Vector4.zero, false);
            sprite.name = baseName;
            ctx.AddObjectToAsset("sprite", sprite);

            // ---- パレット (非圧縮)
            var paletteRgba = TextureUtil.DecodePng(data.palettePng, out int pw, out int ph);
            var palette = new Texture2D(pw, ph, TextureFormat.RGBA32, false, true)
            {
                name = baseName + "_Palette", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            palette.SetPixels32(paletteRgba);
            palette.Apply(false, false);
            MarkNotReadable(palette);
            ctx.AddObjectToAsset("palette", palette);

            // ---- 飾りタイル
            Texture2D atlas = null, map = null;
            if (data.HasOverlay)
            {
                atlas = MakeColorTexture(data.overlayPng, data.overlayAstc, data.atlasWidth, data.atlasHeight,
                    pc ? TextureFormat.BC7 : TextureUtil.ToTextureFormat(data.overlayBlock), data.compressionQuality,
                    FilterMode.Point, baseName + "_Overlay");
                ctx.AddObjectToAsset("overlay", atlas);

                int mw = data.overlayTilesX, mh = data.overlayTilesY * data.VariantCount;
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

            // ---- マテリアル (色違いごと + UI)
            var spriteShader = Shader.Find(SpriteVariantSet.SpriteShaderName);
            var uiShader = Shader.Find(SpriteVariantSet.UIShaderName);
            if (spriteShader == null || uiShader == null)
            {
                ctx.LogImportError("Sprite Variant Compressor shaders not found (URP is required).");
                return;
            }

            int K = Mathf.Max(1, data.VariantCount);
            var mats = new Material[K];
            for (int k = 0; k < K; k++)
            {
                string vn = k < data.VariantCount ? data.variantNames[k] : k.ToString();
                mats[k] = new Material(spriteShader) { name = $"{baseName}_Sprite_{k}_{vn}" };
                set.ApplyTo(mats[k], k);
                ctx.AddObjectToAsset("mat_sprite_" + k, mats[k]);
            }

            set.spriteMaterial = mats[0];
            set.spriteVariantMaterials = mats;
            set.uiMaterial = new Material(uiShader) { name = baseName + "_UI" };
            set.ApplyTo(set.uiMaterial, 0);
            ctx.AddObjectToAsset("mat_ui", set.uiMaterial);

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
