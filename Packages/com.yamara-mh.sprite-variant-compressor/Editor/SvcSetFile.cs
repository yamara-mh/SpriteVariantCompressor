using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>品質レポート (エディタ専用。.svcset の中にだけ保存され、ゲームには入らない)。</summary>
    [Serializable]
    public sealed class SpriteVariantReport
    {
        public int sourceWidth;
        public int sourceHeight;
        public RectInt indexRect;
        public string indexFormat;
        public long indexBytes;
        public long paletteBytes;
        public string overlayFormat;
        public int overlayTiles;
        public long overlayBytes;
        public bool measured;
        public float[] psnr = Array.Empty<float>();
        public bool baselineMeasured;
        public string baselineFormat;
        public long baselineBytesTotal;
        public float[] baselinePsnr = Array.Empty<float>();
        public bool decodedIndexUsed;
        public float buildSeconds;
        public string notes;

        public long TotalBytes => indexBytes + paletteBytes + overlayBytes;
        public float SizeRatio => baselineBytesTotal > 0 ? TotalBytes / (float)baselineBytesTotal : 0f;
    }

    /// <summary>.svcset の中身 (ヘッダ)。画像本体は blob として別に持つ。</summary>
    [Serializable]
    public sealed class SvcSetData
    {
        public const int FormatVersion = 2;

        // ---- ゲーム用データの元
        public string indexFile;   // インデックス画像のファイル名 (.svcset と同じフォルダ)
        public string indexGuid;   // インデックス画像の GUID (分かっていれば。移動・名前変更に強い)
        public int gridSize;
        public string[] variantNames = Array.Empty<string>();
        public int indexWidth;
        public int indexHeight;
        public float pixelsPerUnit = 100f;
        public Vector2 pivot = new Vector2(0.5f, 0.5f);
        public int overlayTileSize;
        public int overlayTilesX;
        public int overlayTilesY;
        public int overlayColumns;
        public int overlayTiles;
        public int atlasWidth;
        public int atlasHeight;

        // ---- テクスチャ形式 (インポート時にプラットフォームごとに選ぶ)
        public AstcBlockSize indexBlock;
        public AstcBlockSize overlayBlock;
        public int compressionQuality;
        public bool standaloneUseBC7;

        // ---- エディタ専用
        public string[] sourceGuids = Array.Empty<string>();
        public string[] sourcePaths = Array.Empty<string>();
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        public SpriteVariantReport report = new SpriteVariantReport();
        public string builderVersion;
        public string buildTime;

        // ---- blob の長さ (書き込み時に自動設定)
        public int[] blobLengths = Array.Empty<int>();

        // ---- ビルド中だけ使う (ファイルには書かない)
        [NonSerialized] public Color32[] indexPixels;          // インデックス画像 (<名前>_Index.png に書き出す)
        [NonSerialized] public List<Vector2[]> indexOutline;   // 元画像のアルファから作った輪郭

        // ---- blob (JSON には含めない)
        [NonSerialized] public byte[] palettePng;     // パレット (RGBA、非圧縮で使う)
        [NonSerialized] public byte[] overlayPng;     // 差分タイルのアトラス (RGBA)
        [NonSerialized] public byte[] overlayAstc;    // overlayBlock で圧縮済みの生データ
        [NonSerialized] public byte[] overlayMap;     // R8 生データ (幅 tilesX, 高さ tilesY × 色数)

        [NonSerialized] public Hash128 inputHash;

        public int VariantCount => variantNames?.Length ?? 0;
        public bool HasOverlay => overlayTiles > 0 && overlayPng != null && overlayMap != null;
    }

    /// <summary>
    /// .svcset ファイルの読み書き。
    /// 形式: "SVSET" + 版数 (1 byte) + 入力ハッシュ (16 byte, 非圧縮) + gzip[ ヘッダ JSON 長 + JSON + blob... ]
    /// 入力ハッシュを先頭に生で置くので、「作り直す必要があるか」の判定は 22 バイト読むだけで済む。
    /// </summary>
    public static class SvcSetFile
    {
        public const string Extension = "svcset";
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("SVSET");
        const int PrefixLength = 5 + 1 + 16;

        public static byte[] Serialize(SvcSetData data)
        {
            var blobs = Blobs(data);
            data.blobLengths = new int[blobs.Length];
            for (int i = 0; i < blobs.Length; i++) data.blobLengths[i] = blobs[i]?.Length ?? -1;
            var json = Encoding.UTF8.GetBytes(JsonUtility.ToJson(data));

            using (var ms = new MemoryStream())
            {
                ms.Write(Magic, 0, Magic.Length);
                ms.WriteByte(SvcSetData.FormatVersion);
                WriteHash(ms, data.inputHash);
                // PNG / ASTC はすでに圧縮済みなので Fastest で十分 (JSON 部分はよく縮む)
                using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                using (var bw = new BinaryWriter(gz))
                {
                    bw.Write(json.Length);
                    bw.Write(json);
                    foreach (var b in blobs)
                        if (b != null) bw.Write(b);
                }

                return ms.ToArray();
            }
        }

        public static void Write(string path, SvcSetData data) => File.WriteAllBytes(path, Serialize(data));

        public static SvcSetData Read(string path) => Deserialize(File.ReadAllBytes(path), path);

        public static SvcSetData Deserialize(byte[] bytes, string pathForErrors = "")
        {
            if (bytes.Length < PrefixLength || !StartsWithMagic(bytes))
                throw new InvalidDataException("Not a .svcset file: " + pathForErrors);
            int version = bytes[5];
            if (version != SvcSetData.FormatVersion)
                throw new InvalidDataException(SVCLoc.T($"対応していない .svcset の版です ({version})。ビルダーで作り直してください: ",
                    $"Unsupported .svcset version ({version}). Rebuild it with the Builder: ") + pathForErrors);
            var hash = ReadHash(bytes, 6);

            using (var ms = new MemoryStream(bytes, PrefixLength, bytes.Length - PrefixLength))
            using (var gz = new GZipStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(gz))
            {
                int jsonLen = br.ReadInt32();
                string json = Encoding.UTF8.GetString(br.ReadBytes(jsonLen));
                var data = JsonUtility.FromJson<SvcSetData>(json);
                data.inputHash = hash;
                var blobs = new byte[data.blobLengths.Length][];
                for (int i = 0; i < blobs.Length; i++)
                    blobs[i] = data.blobLengths[i] >= 0 ? br.ReadBytes(data.blobLengths[i]) : null;
                SetBlobs(data, blobs);
                return data;
            }
        }

        /// <summary>入力ハッシュだけを読む (ファイルが無い・壊れていれば false)。</summary>
        public static bool TryReadInputHash(string path, out Hash128 hash)
        {
            hash = default;
            try
            {
                if (!File.Exists(path)) return false;
                var buf = new byte[PrefixLength];
                using (var fs = File.OpenRead(path))
                    if (fs.Read(buf, 0, buf.Length) != buf.Length) return false;
                if (!StartsWithMagic(buf) || buf[5] != SvcSetData.FormatVersion) return false;
                hash = ReadHash(buf, 6);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        // ------------------------------------------------------------ インスペクタ用キャッシュ (パス + 更新時刻)
        static readonly Dictionary<string, (DateTime time, SvcSetData data)> s_cache = new Dictionary<string, (DateTime, SvcSetData)>();

        public static SvcSetData ReadCached(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var t = File.GetLastWriteTimeUtc(path);
            if (s_cache.TryGetValue(path, out var e) && e.time == t) return e.data;
            SvcSetData data = null;
            try
            {
                data = Read(path);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SpriteVariantCompressor] " + ex.Message);
            }

            s_cache[path] = (t, data);
            return data;
        }

        // ------------------------------------------------------------
        static byte[][] Blobs(SvcSetData d) => new[] { d.palettePng, d.overlayPng, d.overlayAstc, d.overlayMap };

        static void SetBlobs(SvcSetData d, byte[][] b)
        {
            byte[] Get(int i) => i < b.Length ? b[i] : null;
            d.palettePng = Get(0);
            d.overlayPng = Get(1);
            d.overlayAstc = Get(2);
            d.overlayMap = Get(3);
        }

        static bool StartsWithMagic(byte[] b)
        {
            for (int i = 0; i < Magic.Length; i++)
                if (b[i] != Magic[i]) return false;
            return true;
        }

        static void WriteHash(Stream s, Hash128 h)
        {
            // Hash128 は 2 つの ulong として保存
            var str = h.ToString(); // 32 桁の 16 進
            for (int i = 0; i < 16; i++)
                s.WriteByte(str.Length == 32 ? Convert.ToByte(str.Substring(i * 2, 2), 16) : (byte)0);
        }

        static Hash128 ReadHash(byte[] b, int offset)
        {
            var sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++) sb.Append(b[offset + i].ToString("x2"));
            return Hash128.Parse(sb.ToString());
        }
    }
}
