using System;
using System.Collections.Generic;
using System.IO;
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
        public string[] autoTune = Array.Empty<string>(); // 自動調整で試した設定と結果 (★ = 採用)

        public long TotalBytes => indexBytes + paletteBytes + overlayBytes;
        public float SizeRatio => baselineBytesTotal > 0 ? TotalBytes / (float)baselineBytesTotal : 0f;
    }

    /// <summary>.svcset の中身。.svcset には読みやすい JSON で設定・結果を書き、画像本体は <名前>.svcdata に入れる。</summary>
    [Serializable]
    public sealed class SvcSetData
    {
        public const int FormatVersion = 3;

        public int formatVersion = FormatVersion;
        public string inputHash;   // 元画像・設定のハッシュ (同じなら作り直さない)

        // ---- ゲーム用データの元
        public string indexFile;   // インデックス画像のファイル名 (.svcset と同じフォルダ)
        public string indexGuid;   // インデックス画像の GUID (分かっていれば。移動・名前変更に強い)
        public string dataFile;    // 画像本体 (パレット・差分タイル) のファイル名 (<名前>.svcdata)
        public string dataGuid;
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

        // ---- .svcdata 内の blob の長さ (書き込み時に自動設定。-1 = なし)
        public int[] blobLengths = Array.Empty<int>();

        // ---- ビルド中だけ使う (ファイルには書かない)
        [NonSerialized] public Color32[] indexPixels;          // インデックス画像 (<名前>_Index.png に書き出す)
        [NonSerialized] public List<Vector2[]> indexOutline;   // 元画像のアルファから作った輪郭

        // ---- blob (JSON には含めない)
        [NonSerialized] public byte[] palettePng;     // パレット (RGBA、非圧縮で使う)
        [NonSerialized] public byte[] overlayPng;     // 差分タイルのアトラス (RGBA)
        [NonSerialized] public byte[] overlayAstc;    // overlayBlock で圧縮済みの生データ
        [NonSerialized] public byte[] overlayMap;     // R8 生データ (幅 tilesX, 高さ tilesY × 色数)


        public int VariantCount => variantNames?.Length ?? 0;
        public bool HasOverlay => overlayTiles > 0 && overlayPng != null && overlayMap != null;
    }

    /// <summary>
    /// .svcset ファイルの読み書き。
    /// .svcset = 整形した JSON (設定・結果・参照するファイル名)。Git で差分が読める。
    /// &lt;名前&gt;.svcdata = 画像本体 ("SVCDATA" + 版数 1 byte + [長さ int32 + 中身]...)。
    /// </summary>
    public static class SvcSetFile
    {
        public const string Extension = "svcset";
        public const string DataExtension = "svcdata";
        static readonly byte[] DataMagic = Encoding.ASCII.GetBytes("SVCDATA");
        const byte DataVersion = 1;

        [Serializable]
        sealed class Header
        {
            public int formatVersion;
            public string inputHash;
        }

        /// <summary>.svcset と同じフォルダの &lt;名前&gt;.svcdata。</summary>
        public static string DataPathFor(string svcsetPath) =>
            Path.ChangeExtension(svcsetPath.Replace('\\', '/'), DataExtension).Replace('\\', '/');

        /// <summary>.svcset が参照する .svcdata のパス (GUID → 記録されたファイル名 → 既定の名前 の順で探す)。</summary>
        public static string ResolveDataPath(string svcsetPath, SvcSetData data)
        {
            if (!string.IsNullOrEmpty(data?.dataGuid))
            {
                string p = UnityEditor.AssetDatabase.GUIDToAssetPath(data.dataGuid);
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            }

            string dir = Path.GetDirectoryName(svcsetPath)?.Replace('\\', '/') ?? "";
            if (!string.IsNullOrEmpty(data?.dataFile))
            {
                string p = $"{dir}/{data.dataFile}";
                if (File.Exists(p)) return p;
            }

            return DataPathFor(svcsetPath);
        }

        /// <summary>.svcset (JSON) と .svcdata (画像本体) を書く。</summary>
        public static void Write(string path, SvcSetData data)
        {
            string dataPath = DataPathFor(path);
            var blobs = Blobs(data);
            data.formatVersion = SvcSetData.FormatVersion;
            data.dataFile = Path.GetFileName(dataPath);
            data.blobLengths = new int[blobs.Length];
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(DataMagic);
                bw.Write(DataVersion);
                for (int i = 0; i < blobs.Length; i++)
                {
                    data.blobLengths[i] = blobs[i]?.Length ?? -1;
                    bw.Write(data.blobLengths[i]);
                    if (blobs[i] != null) bw.Write(blobs[i]);
                }

                bw.Flush();
                File.WriteAllBytes(dataPath, ms.ToArray());
            }

            File.WriteAllText(path, JsonUtility.ToJson(data, true) + "\n", new UTF8Encoding(false));
        }

        public static SvcSetData Read(string path)
        {
            var data = ReadHeaderOnly(path);
            string dataPath = ResolveDataPath(path, data);
            if (!File.Exists(dataPath))
                throw new FileNotFoundException(SVCLoc.T("画像本体 (.svcdata) が見つかりません: ", "Image data (.svcdata) not found: ") + dataPath);
            var bytes = File.ReadAllBytes(dataPath);
            using (var br = new BinaryReader(new MemoryStream(bytes)))
            {
                var magic = br.ReadBytes(DataMagic.Length);
                for (int i = 0; i < DataMagic.Length; i++)
                    if (i >= magic.Length || magic[i] != DataMagic[i])
                        throw new InvalidDataException("Not a .svcdata file: " + dataPath);
                br.ReadByte();
                var blobs = new byte[data.blobLengths.Length][];
                for (int i = 0; i < blobs.Length; i++)
                {
                    int len = br.ReadInt32();
                    blobs[i] = len >= 0 ? br.ReadBytes(len) : null;
                }

                SetBlobs(data, blobs);
            }

            return data;
        }

        /// <summary>.svcset (JSON) だけを読む (画像本体は読まない)。</summary>
        public static SvcSetData ReadHeaderOnly(string path)
        {
            string json = File.ReadAllText(path);
            var h = JsonUtility.FromJson<Header>(json);
            if (h == null || h.formatVersion != SvcSetData.FormatVersion)
                throw new InvalidDataException(SVCLoc.T($"対応していない .svcset の版です ({h?.formatVersion})。ビルダーで作り直してください: ",
                    $"Unsupported .svcset version ({h?.formatVersion}). Rebuild it with the Builder: ") + path);
            return JsonUtility.FromJson<SvcSetData>(json);
        }

        /// <summary>入力ハッシュだけを読む (ファイルが無い・壊れていれば false)。</summary>
        public static bool TryReadInputHash(string path, out Hash128 hash)
        {
            hash = default;
            try
            {
                if (!File.Exists(path)) return false;
                var h = JsonUtility.FromJson<Header>(File.ReadAllText(path));
                if (h == null || h.formatVersion != SvcSetData.FormatVersion || string.IsNullOrEmpty(h.inputHash)) return false;
                if (!File.Exists(DataPathFor(path)) && !File.Exists(ResolveDataPath(path, ReadHeaderOnly(path)))) return false;
                hash = Hash128.Parse(h.inputHash);
                return true;
            }
            catch (Exception)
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
                data = ReadHeaderOnly(path); // インスペクタ・ウィンドウは設定と結果だけ使う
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
    }
}
