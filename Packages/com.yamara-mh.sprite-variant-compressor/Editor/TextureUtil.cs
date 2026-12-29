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
            if (string.IsNullOrEmpty(path))
            {
                // アセットでない画像 (サブアセットを 1 枚にまとめたもの)
                width = tex.width;
                height = tex.height;
                return tex.GetPixels32();
            }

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
        /// 失敗した場合は null。compressed = 圧縮後の生データ (GPU にそのまま渡せるバイト列)。
        /// </summary>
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

        internal static Color32[] CompressAndDecodeCore(Color32[] pixels, int width, int height, TextureFormat format,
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

        /// <summary>
        /// LZ4 (ブロック形式) で圧縮したときのおおよその大きさ。貪欲法 (4 バイトのハッシュ、64KB の窓)。
        /// AssetBundle の LZ4 圧縮とまったく同じではないが、置き換えの効果を比べる目安にする。
        /// </summary>
        public static long Lz4Size(byte[] d)
        {
            if (d == null) return 0;
            int n = d.Length;
            const int HashBits = 16, MinMatch = 4, Window = 65535;
            var table = new int[1 << HashBits];
            for (int i = 0; i < table.Length; i++) table[i] = -1;
            uint Read(int p) => (uint)(d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24);
            int Hash(uint v) => (int)((v * 2654435761u) >> (32 - HashBits));
            long size = 0;
            int lit = 0, ip = 0;
            void Seq(int litLen, int matchLen)
            {
                size += 1 + litLen + (litLen >= 15 ? (litLen - 15) / 255 + 1 : 0);
                if (matchLen > 0) size += 2 + (matchLen - 4 >= 15 ? (matchLen - 4 - 15) / 255 + 1 : 0);
            }
            while (ip + MinMatch <= n - 5)
            {
                uint v = Read(ip);
                int h = Hash(v);
                int r = table[h];
                table[h] = ip;
                if (r >= 0 && ip - r <= Window && Read(r) == v)
                {
                    int len = MinMatch;
                    while (ip + len < n - 5 && d[r + len] == d[ip + len]) len++;
                    Seq(lit, len);
                    lit = 0;
                    for (int k = 1; k < len && ip + k + MinMatch <= n; k += 2) table[Hash(Read(ip + k))] = ip + k;
                    ip += len;
                }
                else
                {
                    lit++;
                    ip++;
                }
            }
            lit += n - ip;
            Seq(lit, 0);
            return size;
        }

        /// <summary>
        /// LZ4HC で圧縮したときのおおよその大きさ (配布時の目安)。Unity のビルド・AssetBundle (LZ4) が端末に置く形に合わせ、
        /// 128 KB ごとに分けて (前のかたまりは参照しない)、ハッシュの鎖で長い一致を探し、1 つ先の方が長ければそちらを使う。
        /// </summary>
        public static long Lz4HcSize(byte[] d)
        {
            if (d == null || d.Length == 0) return 0;
            const int Chunk = 128 * 1024, HashBits = 16, MinMatch = 4, Window = 65535, Depth = 64;
            var head = new int[1 << HashBits];
            var prev = new int[Chunk];
            long size = 0;
            for (int c0 = 0; c0 < d.Length; c0 += Chunk)
            {
                int n = Math.Min(Chunk, d.Length - c0);
                for (int i = 0; i < head.Length; i++) head[i] = -1;
                uint Read(int p) => (uint)(d[c0 + p] | d[c0 + p + 1] << 8 | d[c0 + p + 2] << 16 | d[c0 + p + 3] << 24);
                int Hash(int p) => (int)((Read(p) * 2654435761u) >> (32 - HashBits));
                int inserted = 0;
                void InsertUpTo(int p)
                {
                    for (; inserted < p && inserted + MinMatch <= n; inserted++)
                    {
                        int h = Hash(inserted);
                        prev[inserted] = head[h];
                        head[h] = inserted;
                    }
                }

                int limit = n - 5; // LZ4 の最後の 5 バイトは必ずリテラル
                int Longest(int p)
                {
                    if (p + MinMatch > limit) return 0;
                    InsertUpTo(p);
                    int best = 0, r = head[Hash(p)];
                    for (int depth = 0; r >= 0 && p - r <= Window && depth < Depth; depth++, r = prev[r])
                    {
                        if (r >= p) continue;
                        int len = 0;
                        while (p + len < limit && d[c0 + r + len] == d[c0 + p + len]) len++;
                        if (len > best) best = len;
                    }
                    return best >= MinMatch ? best : 0;
                }

                void Seq(int litLen, int matchLen)
                {
                    size += 1 + litLen + (litLen >= 15 ? (litLen - 15) / 255 + 1 : 0);
                    if (matchLen > 0) size += 2 + (matchLen - 4 >= 15 ? (matchLen - 4 - 15) / 255 + 1 : 0);
                }

                int lit = 0, ip = 0;
                while (ip < limit)
                {
                    int len = Longest(ip);
                    if (len == 0)
                    {
                        lit++;
                        ip++;
                        continue;
                    }

                    // 1 つ先から始めた方が 2 以上長ければ、ここはリテラルにする
                    if (Longest(ip + 1) > len + 1)
                    {
                        lit++;
                        ip++;
                        continue;
                    }

                    Seq(lit, len);
                    lit = 0;
                    ip += len;
                }

                Seq(lit + (n - ip), 0);
            }

            return size;
        }

        public static long Lz4HcSize(Color32[] px) =>
            px == null ? 0 : Lz4HcSize(System.Runtime.InteropServices.MemoryMarshal.AsBytes(px.AsSpan()).ToArray());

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

        /// <summary>
        /// 圧縮済みの生データ (ASTC など) を展開した画素。その GPU で使えない形式 (PC での ASTC) を直接 new すると警告が出るので、
        /// 空の画像を圧縮して器を作り、中身を差し替えて読む。大きさが合わなければ null。
        /// </summary>
        public static Color32[] DecodeRaw(byte[] raw, int w, int h, SVCFormat f)
        {
            if (raw == null || w <= 0 || h <= 0 || raw.Length != SVCFormats.Bytes(f, w, h)) return null;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            try
            {
                EditorUtility.CompressTexture(tex, SVCFormats.ToTextureFormat(f), 0);
                tex.LoadRawTextureData(raw);
                return tex.GetPixels32();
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

        /// <summary>
        /// 大きなパレット (g × g) を活かせるインデックスの圧縮のブロックの一辺 (0 = どれでもよい)。インデックスの圧縮の誤差は、マスの細かさによらずほぼ一定なので、
        /// 粗い圧縮のままパレットを大きくすると、となりのマスへずれるだけで、画質はほとんど上がらない (並べ方の学習を変えても差は 0.5 dB 以内だった)。
        /// 4 セット の実測: 48 で 8x8 → 6x6 は +2.1〜2.6 dB、64 で 8x8 → 4x4 は +5.4〜6.5 dB。8x8 のまま 32 → 64 は +0.4〜1.4 dB。
        /// </summary>
        public static int IndexBlockForPalette(int g) => g > 48 ? 4 : g > 32 ? 6 : 0;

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

        // ------------------------------------------------------------------ パレット

        /// <summary>size 以上で、パレットの圧縮のブロックで無駄が出ない (倍数の) 一番小さいパレットの大きさ (作れるのは 128 まで)。</summary>
        public static int FitPalette(int size, SVCPaletteFormat format)
        {
            int b = Math.Max(1, (int)format);
            return Math.Min((size + b - 1) / b, 128 / b) * b;
        }

        /// <summary>パレットの圧縮の選択肢 (無圧縮 → 粗くなる順)。</summary>
        public static readonly SVCPaletteFormat[] PaletteFormats =
        {
            SVCPaletteFormat.Uncompressed, SVCPaletteFormat.ASTC_4x4, SVCPaletteFormat.ASTC_5x5, SVCPaletteFormat.ASTC_6x6,
            SVCPaletteFormat.ASTC_8x8, SVCPaletteFormat.ASTC_10x10, SVCPaletteFormat.ASTC_12x12,
        };

        /// <summary>パレットの 1 段 (色違い 1 つ) の幅・高さ。圧縮するならブロックの倍数に広げる。</summary>
        public static int PaletteStride(int g, SVCPaletteFormat f) => f == SVCPaletteFormat.Uncompressed ? g : (g + (int)f - 1) / (int)f * (int)f;

        public static TextureFormat ToTextureFormat(SVCPaletteFormat f)
        {
            switch (f)
            {
                case SVCPaletteFormat.ASTC_5x5: return TextureFormat.ASTC_5x5;
                case SVCPaletteFormat.ASTC_6x6: return TextureFormat.ASTC_6x6;
                case SVCPaletteFormat.ASTC_8x8: return TextureFormat.ASTC_8x8;
                case SVCPaletteFormat.ASTC_10x10: return TextureFormat.ASTC_10x10;
                case SVCPaletteFormat.ASTC_12x12: return TextureFormat.ASTC_12x12;
                case SVCPaletteFormat.ASTC_4x4: return TextureFormat.ASTC_4x4;
                default: return TextureFormat.RGBA32;
            }
        }

        /// <summary>パレットのメモリ上の大きさ (rows = 色違いの段数)。</summary>
        public static long PaletteBytes(int g, int rows, SVCPaletteFormat f)
        {
            if (f == SVCPaletteFormat.Uncompressed) return (long)g * g * rows * 4;
            int b = (int)f, s = PaletteStride(g, f);
            return (long)(s / b) * (s / b) * rows * 16;
        }

        public static string Label(SVCPaletteFormat f) => f == SVCPaletteFormat.Uncompressed ? SVCLoc.T("無圧縮 (RGBA32)", "Uncompressed (RGBA32)") : $"ASTC {(int)f}x{(int)f}";

        /// <summary>段ごとに stride × stride へ広げる (端の画素を複製)。pal は幅 g・高さ g × rows (段 k は y = k*g から)。</summary>
        public static Color32[] PadPalette(Color32[] pal, int g, int rows, int stride)
        {
            if (stride == g) return (Color32[])pal.Clone();
            var o = new Color32[stride * stride * rows];
            for (int k = 0; k < rows; k++)
                for (int y = 0; y < stride; y++)
                {
                    int sy = k * g + Math.Min(y, g - 1);
                    for (int x = 0; x < stride; x++) o[(k * stride + y) * stride + x] = pal[sy * g + Math.Min(x, g - 1)];
                }

            return o;
        }

        /// <summary>PadPalette の逆 (広げた所を捨てる)。</summary>
        public static Color32[] UnpadPalette(Color32[] padded, int g, int rows, int stride)
        {
            if (stride == g) return (Color32[])padded.Clone();
            var o = new Color32[g * g * rows];
            for (int k = 0; k < rows; k++)
                for (int y = 0; y < g; y++)
                    for (int x = 0; x < g; x++) o[(k * g + y) * g + x] = padded[(k * stride + y) * stride + x];
            return o;
        }

        /// <summary>
        /// パレットを圧縮して展開する。戻り値は展開した色 (元と同じ g × g*rows の並び)、raw は広げた配置 (stride × stride*rows) で圧縮した生データ。
        /// 無圧縮なら pal をそのまま返し raw = null。失敗したら null。
        /// </summary>
        public static Color32[] CompressPalette(Color32[] pal, int g, int rows, SVCPaletteFormat f, int quality, out byte[] raw, out string error)
        {
            raw = null;
            error = null;
            if (f == SVCPaletteFormat.Uncompressed) return pal;
            int s = PaletteStride(g, f);
            var padded = PadPalette(pal, g, rows, s);
            var dec = TextureUtil.CompressAndDecode(padded, s, s * rows, ToTextureFormat(f), quality, out error, out raw);
            return dec == null ? null : UnpadPalette(dec, g, rows, s);
        }

        /// <summary>インデックスを圧縮して展開する。raw は圧縮後の生データ。</summary>
        public static Color32[] CompressIndex(Color32[] index, int w, int h, SVCFormat f, int quality, out string error, out byte[] raw) =>
            TextureUtil.CompressAndDecode(index, w, h, ToTextureFormat(f), quality, out error, out raw);
    }
}
