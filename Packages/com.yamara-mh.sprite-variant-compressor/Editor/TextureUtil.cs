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
        /// 画素を指定形式で圧縮し、展開した結果を返す (Unity 標準の ASTC エンコーダを使用)。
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

            if (decoded == null || decoded.Length != reference.Length) return false;
            long diff = 0;
            int step = Math.Max(1, reference.Length / 4096);
            int n = 0;
            for (int i = 0; i < reference.Length; i += step, n++)
            {
                diff += Math.Abs(decoded[i].r - reference[i].r) + Math.Abs(decoded[i].g - reference[i].g) +
                        Math.Abs(decoded[i].b - reference[i].b) + Math.Abs(decoded[i].a - reference[i].a);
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
        public static bool IsHdr(SVCFormat f) => (int)f >= 100;

        /// <summary>ブロックの一辺 (4〜12)。</summary>
        public static int Block(SVCFormat f) => (int)f % 100;

        /// <summary>同じブロックの大きさで、HDR かどうかを切り替えた形式。</summary>
        public static SVCFormat With(int block, bool hdr) => (SVCFormat)(block + (hdr ? 100 : 0));

        /// <summary>メモリ (GPU) 上の大きさ (16 バイト / ブロック)。</summary>
        public static long Bytes(SVCFormat f, int w, int h)
        {
            int b = Block(f);
            return (long)((w + b - 1) / b) * ((h + b - 1) / b) * 16;
        }

        /// <summary>1 画素あたりのビット数。</summary>
        public static float BitsPerPixel(SVCFormat f) => 128f / (Block(f) * Block(f));

        public static TextureFormat ToTextureFormat(SVCFormat f)
        {
            switch (f)
            {
                case SVCFormat.ASTC_4x4: return TextureFormat.ASTC_4x4;
                case SVCFormat.ASTC_5x5: return TextureFormat.ASTC_5x5;
                case SVCFormat.ASTC_6x6: return TextureFormat.ASTC_6x6;
                case SVCFormat.ASTC_10x10: return TextureFormat.ASTC_10x10;
                case SVCFormat.ASTC_12x12: return TextureFormat.ASTC_12x12;
                case SVCFormat.ASTC_HDR_4x4: return TextureFormat.ASTC_HDR_4x4;
                case SVCFormat.ASTC_HDR_5x5: return TextureFormat.ASTC_HDR_5x5;
                case SVCFormat.ASTC_HDR_6x6: return TextureFormat.ASTC_HDR_6x6;
                case SVCFormat.ASTC_HDR_8x8: return TextureFormat.ASTC_HDR_8x8;
                case SVCFormat.ASTC_HDR_10x10: return TextureFormat.ASTC_HDR_10x10;
                case SVCFormat.ASTC_HDR_12x12: return TextureFormat.ASTC_HDR_12x12;
                default: return TextureFormat.ASTC_8x8;
            }
        }

        /// <summary>表示名。</summary>
        public static string Label(SVCFormat f) => $"ASTC {(IsHdr(f) ? "HDR " : "")}{Block(f)}x{Block(f)}";

        /// <summary>インデックスを圧縮して展開する。raw は圧縮後の生データ。</summary>
        public static Color32[] CompressIndex(Color32[] index, int w, int h, SVCFormat f, int quality, out string error, out byte[] raw) =>
            TextureUtil.CompressAndDecode(index, w, h, ToTextureFormat(f), quality, out error, out raw);
    }

    /// <summary>
    /// インデックスを上下 2 つの領域に分けて、別の形式で圧縮する (「単純な所は大きなブロックで」)。
    /// 行 0〜split−1 (Sprite のテクスチャ) は細かい形式、split〜 (2 枚目のテクスチャ) は大きなブロックの形式。
    /// split = 0 なら分けない (全部 fine)。
    /// </summary>
    public sealed class SplitIndex
    {
        public int width, height, split;
        public SVCFormat fine, coarse;

        public bool IsSplit => split > 0 && split < height;
        public int HeightA => IsSplit ? split : height;
        public int HeightB => IsSplit ? height - split : 0;

        /// <summary>GPU 上の大きさ (2 枚の合計)。</summary>
        public long Bytes => SVCFormats.Bytes(fine, width, HeightA) + (IsSplit ? SVCFormats.Bytes(coarse, width, HeightB) : 0);

        public string Label => IsSplit ? $"{SVCFormats.Label(fine)} + {SVCFormats.Label(coarse)}" : SVCFormats.Label(fine);

        /// <summary>行 y0 から h 行を取り出す。</summary>
        public static Color32[] Rows(Color32[] px, int w, int y0, int h)
        {
            var r = new Color32[w * h];
            Array.Copy(px, y0 * w, r, 0, w * h);
            return r;
        }

        /// <summary>圧縮して展開する (2 つの領域をそれぞれの形式で)。rawA / rawB は圧縮後の生データ (分けないなら rawB = null)。</summary>
        public Color32[] Compress(Color32[] px, int quality, out string error, out byte[] rawA, out byte[] rawB)
        {
            rawB = null;
            if (!IsSplit) return SVCFormats.CompressIndex(px, width, height, fine, quality, out error, out rawA);
            var a = SVCFormats.CompressIndex(Rows(px, width, 0, split), width, split, fine, quality, out error, out rawA);
            if (a == null) return null;
            var b = SVCFormats.CompressIndex(Rows(px, width, split, height - split), width, height - split, coarse, quality, out error, out rawB);
            if (b == null) return null;
            var r = new Color32[width * height];
            Array.Copy(a, 0, r, 0, a.Length);
            Array.Copy(b, 0, r, a.Length, b.Length);
            return r;
        }

        public Color32[] Compress(Color32[] px, int quality, out string error) => Compress(px, quality, out error, out _, out _);

        /// <summary>圧縮のブロック (それぞれの領域の形式のブロックの格子)。</summary>
        public System.Collections.Generic.List<RectInt> Blocks()
        {
            var list = new System.Collections.Generic.List<RectInt>();
            void Grid(int y0, int y1, int bs)
            {
                for (int y = y0; y < y1; y += bs)
                    for (int x = 0; x < width; x += bs)
                        list.Add(new RectInt(x, y, Math.Min(bs, width - x), Math.Min(bs, y1 - y)));
            }

            Grid(0, HeightA, SVCFormats.Block(fine));
            if (IsSplit) Grid(split, height, SVCFormats.Block(coarse));
            return list;
        }

        /// <summary>大きなブロックの形式 (ブロックを 2 段大きく。12x12 なら無し)。</summary>
        public static bool CoarseOf(SVCFormat f, out SVCFormat coarse)
        {
            int[] sizes = { 4, 5, 6, 8, 10, 12 };
            int i = Array.IndexOf(sizes, SVCFormats.Block(f));
            coarse = f;
            if (i < 0 || i >= sizes.Length - 1) return false;
            coarse = SVCFormats.With(sizes[Math.Min(sizes.Length - 1, i + 2)], SVCFormats.IsHdr(f));
            return true;
        }
    }
}
