using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    internal static class TextureUtil
    {
        /// <summary>
        /// テクスチャの元ファイルを RGBA32 (下から上の行順) で読む。インポート設定 (圧縮・縮小) の影響を受けない。
        /// PNG / JPG 以外は GPU 経由で読み出す。
        /// </summary>
        public static Color32[] ReadSourcePixels(Texture2D tex, out int width, out int height)
        {
            string path = AssetDatabase.GetAssetPath(tex);
            string key = BuildCache.Key("src", path, AssetDatabase.GetAssetDependencyHash(path), File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0);
            if (BuildCache.TryGet(key, out (Color32[] px, int w, int h) hit))
            {
                width = hit.w;
                height = hit.h;
                return (Color32[])hit.px.Clone();
            }

            var px = ReadSourcePixelsCore(tex, path, out width, out height);
            BuildCache.Put(key, ((Color32[])px.Clone(), width, height), px.Length * 4L);
            return px;
        }

        static Color32[] ReadSourcePixelsCore(Texture2D tex, string path, out int width, out int height)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg")
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                try
                {
                    if (!t.LoadImage(File.ReadAllBytes(path), false))
                        throw new InvalidOperationException("画像を読み込めませんでした: " + path);
                    width = t.width;
                    height = t.height;
                    return t.GetPixels32();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(t);
                }
            }

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            bool srgb = importer == null || importer.sRGBTexture;
            width = tex.width;
            height = tex.height;
            return ReadViaGpu(tex, width, height, srgb);
        }

        public static Color32[] ReadViaGpu(Texture src, int width, int height, bool srgb)
        {
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            var tmp = new Texture2D(width, height, TextureFormat.RGBA32, false, !srgb);
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                tmp.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                tmp.Apply(false, false);
                return tmp.GetPixels32();
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(tmp);
            }
        }

        public static TextureFormat ToTextureFormat(SVCFormat f) => SVCFormats.ToTextureFormat(f);

        /// <summary>
        /// アルファから輪郭 (Sprite の外形・Physics Shape 用) を作る。座標は Sprite の矩形の中心を原点としたピクセル単位。
        /// Sprite Editor と同じ Unity 内部の輪郭生成を使う。使えなければ null。
        /// </summary>
        public static System.Collections.Generic.List<Vector2[]> GenerateOutline(byte[] alpha, int w, int h,
            float detail = 0.25f, byte alphaTolerance = 0)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            try
            {
                var px = new Color32[w * h];
                for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, alpha[i]);
                tex.SetPixels32(px);
                tex.Apply(false, false);
                // Unity の版によって引数 (zeroExtrusion) の有無が違うので、名前と先頭の型で探す
                System.Reflection.MethodInfo m = null;
                foreach (var c in typeof(UnityEditor.Sprites.SpriteUtility).GetMethods(
                             System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    var ps = c.GetParameters();
                    if (c.Name == "GenerateOutline" && ps.Length >= 6 && ps[0].ParameterType == typeof(Texture2D) && ps[5].ParameterType.IsByRef)
                    {
                        m = c;
                        break;
                    }
                }

                if (m == null)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] outline generator not found");
                    return null;
                }

                var args = new object[m.GetParameters().Length];
                args[0] = tex;
                args[1] = new Rect(0, 0, w, h);
                args[2] = detail;
                args[3] = alphaTolerance;
                args[4] = true;  // 穴も検出する
                for (int i = 6; i < args.Length; i++) args[i] = false; // zeroExtrusion など
                m.Invoke(null, args);
                var paths = args[5] as Vector2[][];
                if (paths == null) return null;
                // ふちのかすかな画素などでできる、ごく小さな島 (16 px² 未満) は捨てる
                var list = new System.Collections.Generic.List<Vector2[]>();
                foreach (var p in paths)
                {
                    if (p == null || p.Length < 3) continue;
                    float area = 0;
                    for (int i = 0; i < p.Length; i++)
                    {
                        var a = p[i];
                        var b = p[(i + 1) % p.Length];
                        area += a.x * b.y - b.x * a.y;
                    }

                    if (Mathf.Abs(area) * 0.5f >= 16f) list.Add(p);
                }

                return list.Count == 0 ? null : list;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SpriteVariantCompressor] outline: " + (e.InnerException?.Message ?? e.Message));
                return null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        /// <summary>
        /// 画素を指定形式で圧縮し、展開した結果を返す (Unity 標準のエンコーダを使用。非圧縮の形式は変換するだけ)。
        /// 失敗した場合は null。
        /// </summary>
        public static Color32[] CompressAndDecode(Color32[] pixels, int width, int height, TextureFormat format,
            int quality, out string error) => CompressAndDecode(pixels, width, height, format, quality, out error, out _);

        /// <summary>同上。圧縮後の生データ (GPU にそのまま渡せるバイト列) も返す。</summary>
        public static Color32[] CompressAndDecode(Color32[] pixels, int width, int height, TextureFormat format,
            int quality, out string error, out byte[] compressed)
        {
            string key = BuildCache.Key("astc", BuildCache.Hash(pixels), width, height, format, quality);
            if (BuildCache.TryGet(key, out (Color32[] dec, byte[] raw) hit))
            {
                error = null;
                compressed = (byte[])hit.raw.Clone();
                return (Color32[])hit.dec.Clone();
            }

            var result = CompressAndDecodeCore(pixels, width, height, format, quality, out error, out compressed);
            if (result != null && compressed != null)
                BuildCache.Put(key, ((Color32[])result.Clone(), (byte[])compressed.Clone()), result.Length * 4L + compressed.Length);
            return result;
        }

        static Color32[] CompressAndDecodeCore(Color32[] pixels, int width, int height, TextureFormat format,
            int quality, out string error, out byte[] compressed)
        {
            error = null;
            compressed = null;
            if (format == TextureFormat.RGBA32 || format == TextureFormat.RGB565 || format == TextureFormat.RGBA4444 || format == TextureFormat.RG16)
            {
                // 非圧縮の形式: その形式のテクスチャに入れれば Unity が変換する
                var raw = new Texture2D(width, height, format, false, true);
                try
                {
                    raw.SetPixels32(pixels);
                    raw.Apply(false, false);
                    compressed = raw.GetRawTextureData();
                    return raw.GetPixels32();
                }
                catch (Exception e)
                {
                    error = format + ": " + e.Message;
                    return null;
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(raw);
                }
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                EditorUtility.CompressTexture(tex, format, quality);
                if (tex.format != format)
                {
                    error = $"{format} への圧縮に失敗しました (結果: {tex.format})";
                    return null;
                }

                compressed = tex.GetRawTextureData();

                Color32[] decoded = null;
                try
                {
                    decoded = tex.GetPixels32();
                }
                catch (Exception e)
                {
                    error = "GetPixels32: " + e.Message;
                }

                if (!LooksValid(decoded, pixels, format))
                {
                    try
                    {
                        tex.Apply(false, false);
                        decoded = ReadViaGpu(tex, width, height, false);
                    }
                    catch (Exception e)
                    {
                        error = (error != null ? error + " / " : "") + "GPU: " + e.Message;
                        decoded = null;
                    }
                }

                if (!LooksValid(decoded, pixels, format))
                {
                    error = (error != null ? error + " / " : "") + "展開結果が不正です";
                    return null;
                }

                return decoded;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        static bool LooksValid(Color32[] decoded, Color32[] reference, TextureFormat format)
        {
            // 形式が持たないチャンネル (アルファの無い形式のアルファ、2 チャンネル形式の B・A) は比べない
            bool noAlpha = !SVCFormats.HasAlpha(format), twoChannel = format == TextureFormat.EAC_RG || format == TextureFormat.RG16;
            if (decoded == null || decoded.Length != reference.Length) return false;
            long diff = 0;
            int step = Math.Max(1, reference.Length / 4096);
            int n = 0;
            for (int i = 0; i < reference.Length; i += step, n++)
            {
                diff += Math.Abs(decoded[i].r - reference[i].r) + Math.Abs(decoded[i].g - reference[i].g) +
                        (twoChannel ? 0 : Math.Abs(decoded[i].b - reference[i].b)) + (noAlpha || twoChannel ? 0 : Math.Abs(decoded[i].a - reference[i].a));
            }

            return n > 0 && diff / (double)(n * 4) < 24.0;
        }

        /// <summary>Deflate で圧縮した大きさ (配布時の大きさの目安。Unity のビルドの LZ4 だと少し大きめになる)。</summary>
        public static long DeflatedSize(byte[] data)
        {
            if (data == null || data.Length == 0) return 0;
            using (var ms = new MemoryStream())
            {
                using (var ds = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
                    ds.Write(data, 0, data.Length);
                return ms.Length;
            }
        }

        public static long DeflatedSize(Color32[] px) =>
            px == null ? 0 : DeflatedSize(System.Runtime.InteropServices.MemoryMarshal.AsBytes(px.AsSpan()).ToArray());

        public static byte[] EncodePng(Color32[] pixels, int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                return tex.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        /// <summary>PNG を RGBA32 (リニア扱い) の画素に戻す。</summary>
        public static Color32[] DecodePng(byte[] png, out int width, out int height)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!tex.LoadImage(png, false)) throw new InvalidOperationException("PNG decode failed");
                width = tex.width;
                height = tex.height;
                return tex.GetPixels32();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }
    }

    /// <summary>テクスチャの形式 (SVCFormat) の性質。</summary>
    public static class SVCFormats
    {
        public static bool IsAstc(SVCFormat f) => (int)f >= 4 && (int)f <= 12;
        public static bool IsAstcHdr(SVCFormat f) => (int)f >= 104 && (int)f <= 112;
        public static bool IsCompressed(SVCFormat f) => (int)f < 300;

        /// <summary>圧縮のブロックの一辺 (ASTC は 4〜12、ETC2・EAC は 4、非圧縮は 1)。</summary>
        public static int Block(SVCFormat f) => IsAstc(f) ? (int)f : IsAstcHdr(f) ? (int)f - 100 : (int)f < 300 ? 4 : 1;

        /// <summary>メモリ (GPU) 上の大きさ。</summary>
        public static long Bytes(SVCFormat f, int w, int h)
        {
            int b = Block(f);
            long blocks = (long)((w + b - 1) / b) * ((h + b - 1) / b);
            switch (f)
            {
                case SVCFormat.ETC2_RGB:
                case SVCFormat.ETC2_RGBA1: return blocks * 8;
                case SVCFormat.RGBA32: return (long)w * h * 4;
                case SVCFormat.RGB565:
                case SVCFormat.RGBA4444:
                case SVCFormat.RG16: return (long)w * h * 2;
                default: return blocks * 16; // ASTC (HDR も), ETC2_RGBA8, EAC_RG
            }
        }

        /// <summary>1 画素あたりのビット数 (表示用)。</summary>
        public static float BitsPerPixel(SVCFormat f) => Bytes(f, 120, 120) * 8f / (120 * 120);

        /// <summary>アルファを持つか。</summary>
        public static bool HasAlpha(SVCFormat f) => f != SVCFormat.ETC2_RGB && f != SVCFormat.RGB565 && f != SVCFormat.EAC_RG && f != SVCFormat.RG16;

        public static bool HasAlpha(TextureFormat f) =>
            f != TextureFormat.ETC2_RGB && f != TextureFormat.RGB565 && f != TextureFormat.EAC_RG && f != TextureFormat.RG16 &&
            f != TextureFormat.ETC_RGB4 && f != TextureFormat.RGB24;

        /// <summary>色の画像 (目安・差分タイル・パレットなし) に使えるか (RGB を持つ)。</summary>
        public static bool IsColor(SVCFormat f) => f != SVCFormat.EAC_RG && f != SVCFormat.RG16;

        /// <summary>
        /// インデックスでパレットの縦の位置 (v) を G に入れる形式か (アルファが無い・2 チャンネルの形式)。
        /// それ以外は RGB = 横の位置 (u)、A = v。
        /// </summary>
        public static bool IndexVInGreen(SVCFormat f) => !HasAlpha(f);

        public static TextureFormat ToTextureFormat(SVCFormat f)
        {
            switch (f)
            {
                case SVCFormat.ASTC_4x4: return TextureFormat.ASTC_4x4;
                case SVCFormat.ASTC_5x5: return TextureFormat.ASTC_5x5;
                case SVCFormat.ASTC_6x6: return TextureFormat.ASTC_6x6;
                case SVCFormat.ASTC_8x8: return TextureFormat.ASTC_8x8;
                case SVCFormat.ASTC_10x10: return TextureFormat.ASTC_10x10;
                case SVCFormat.ASTC_12x12: return TextureFormat.ASTC_12x12;
                case SVCFormat.ASTC_HDR_4x4: return TextureFormat.ASTC_HDR_4x4;
                case SVCFormat.ASTC_HDR_5x5: return TextureFormat.ASTC_HDR_5x5;
                case SVCFormat.ASTC_HDR_6x6: return TextureFormat.ASTC_HDR_6x6;
                case SVCFormat.ASTC_HDR_8x8: return TextureFormat.ASTC_HDR_8x8;
                case SVCFormat.ASTC_HDR_10x10: return TextureFormat.ASTC_HDR_10x10;
                case SVCFormat.ASTC_HDR_12x12: return TextureFormat.ASTC_HDR_12x12;
                case SVCFormat.ETC2_RGBA8: return TextureFormat.ETC2_RGBA8;
                case SVCFormat.ETC2_RGB: return TextureFormat.ETC2_RGB;
                case SVCFormat.ETC2_RGBA1: return TextureFormat.ETC2_RGBA1;
                case SVCFormat.EAC_RG: return TextureFormat.EAC_RG;
                case SVCFormat.RGBA32: return TextureFormat.RGBA32;
                case SVCFormat.RGB565: return TextureFormat.RGB565;
                case SVCFormat.RGBA4444: return TextureFormat.RGBA4444;
                case SVCFormat.RG16: return TextureFormat.RG16;
                default: return TextureFormat.ASTC_8x8;
            }
        }

        /// <summary>表示名 (1 画素あたりのビット数つき)。</summary>
        public static string Label(SVCFormat f)
        {
            string name = IsAstc(f) ? $"ASTC {(int)f}x{(int)f}" : IsAstcHdr(f) ? $"ASTC HDR {(int)f - 100}x{(int)f - 100}"
                : f == SVCFormat.ETC2_RGBA8 ? "ETC2 RGBA8" : f == SVCFormat.ETC2_RGB ? "ETC2 RGB" : f == SVCFormat.ETC2_RGBA1 ? "ETC2 RGB A1"
                : f == SVCFormat.EAC_RG ? "EAC RG" : f == SVCFormat.RGBA32 ? "RGBA 32 bit" : f == SVCFormat.RGB565 ? "RGB 16 bit (565)"
                : f == SVCFormat.RGBA4444 ? "RGBA 16 bit (4444)" : f == SVCFormat.RG16 ? "RG 16 bit" : f.ToString();
            return $"{name}  ({BitsPerPixel(f):0.##} bpp)";
        }

        static readonly SVCFormat[] s_all = (SVCFormat[])Enum.GetValues(typeof(SVCFormat));

        /// <summary>インデックスに使える形式 (すべて)。</summary>
        public static SVCFormat[] ForIndex => s_all;

        /// <summary>色の画像 (目安・パレットなしのインデックス) に使える形式。</summary>
        public static SVCFormat[] ForColor => Array.FindAll(s_all, IsColor);

        /// <summary>差分タイルに使える形式 (アルファが必要)。</summary>
        public static SVCFormat[] ForOverlay => Array.FindAll(s_all, f => IsColor(f) && HasAlpha(f));

        /// <summary>インデックスの (u, u, u, v) をテクスチャに入れる並びにする。</summary>
        public static Color32[] IndexToTexture(Color32[] canonical, SVCFormat f)
        {
            if (!IndexVInGreen(f)) return canonical;
            var r = new Color32[canonical.Length];
            for (int i = 0; i < r.Length; i++) r[i] = new Color32(canonical[i].r, canonical[i].a, canonical[i].r, 255);
            return r;
        }

        /// <summary>テクスチャから読んだインデックスを (u, u, u, v) に戻す。</summary>
        public static Color32[] IndexFromTexture(Color32[] tex, SVCFormat f)
        {
            var r = new Color32[tex.Length];
            bool g = IndexVInGreen(f);
            for (int i = 0; i < r.Length; i++)
                r[i] = g ? new Color32(tex[i].r, tex[i].r, tex[i].r, tex[i].g) : new Color32(tex[i].r, tex[i].r, tex[i].r, tex[i].a);
            return r;
        }

        /// <summary>インデックスを圧縮して展開する ((u, u, u, v) で受け取り、(u, u, u, v) で返す)。raw は圧縮後の生データ。</summary>
        public static Color32[] CompressIndex(Color32[] canonical, int w, int h, SVCFormat f, int quality, out string error, out byte[] raw)
        {
            var dec = TextureUtil.CompressAndDecode(IndexToTexture(canonical, f), w, h, ToTextureFormat(f), quality, out error, out raw);
            return dec == null ? null : IndexFromTexture(dec, f);
        }
    }
}
