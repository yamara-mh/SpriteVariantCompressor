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

        public static TextureFormat ToTextureFormat(AstcBlockSize b)
        {
            switch (b)
            {
                case AstcBlockSize.ASTC_4x4: return TextureFormat.ASTC_4x4;
                case AstcBlockSize.ASTC_5x5: return TextureFormat.ASTC_5x5;
                case AstcBlockSize.ASTC_6x6: return TextureFormat.ASTC_6x6;
                case AstcBlockSize.ASTC_10x10: return TextureFormat.ASTC_10x10;
                case AstcBlockSize.ASTC_12x12: return TextureFormat.ASTC_12x12;
                default: return TextureFormat.ASTC_8x8;
            }
        }

        public static long AstcBytes(int width, int height, int block)
        {
            long bx = (width + block - 1) / block;
            long by = (height + block - 1) / block;
            return bx * by * 16;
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

                if (!LooksValid(decoded, pixels))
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

                if (!LooksValid(decoded, pixels))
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

        static bool LooksValid(Color32[] decoded, Color32[] reference)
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
}
