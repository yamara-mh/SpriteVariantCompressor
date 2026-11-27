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
        // 元画像を 6 × 6 の区画に分けて区画ごとに測った PSNR の中央値・最低と、区画ごとの差 (このセット − 目安) の中央値・最低
        public float[] psnrCellMedian = Array.Empty<float>();
        public float[] diffCellMedian = Array.Empty<float>();
        public float[] cellsBelowBaseline = Array.Empty<float>(); // 目安の画質を下回る区画の割合 (0〜1)
        // インデックスの内訳: 描く四角形の数、縮小・使い回し・色違いごとのブロックの面積の割合 (共通の区間の面積に対して)
        public int indexQuads;
        public float shrunkAreaRatio, reusedAreaRatio, variantBlockAreaRatio;
        public int variantBlocks;
        public bool decodedIndexUsed;
        public float buildSeconds;
        public string notes;
        public string[] autoTune = Array.Empty<string>(); // 自動調整で試した設定と結果 (★ = 採用)
        public string mirror;      // 線対称の判定結果 (空 = 調べていない)
        // 位置ズレの補正: 元画像の大きさ (0 = 補正していない) と、色違いごとに元画像の左下が作業用の画像のどこに来るか (x, y の組)
        public int alignSourceWidth;
        public int alignSourceHeight;
        public int[] alignOffsets;
        public string alignment;   // 位置ズレの確認結果 (空 = 調べていない)
        public long drawPixels;          // 描く画素数 (メッシュの面積。線対称なら反転側も)
        public long opaquePixels;        // 元画像のどれかの色違いで不透明な画素数
        public long baselineDrawPixels;  // 元画像の Sprite (Unity の Tight メッシュ) が覆う画素数 (1 枚の平均)
        public long otherBytes;          // 画像以外でゲームに入るもの (下の内訳の合計。推定)
        public long materialBytes;       // 内訳: マテリアル (色違い × そのまま側・反転側 + UI 用)
        public long setBytes;            // 内訳: SpriteVariantSet (ScriptableObject) と色違いの名前
        public long spriteBytes;         // 内訳: Sprite (メッシュ。線対称の反転側用も)
        public long physicsShapeBytes;   // 内訳: Physics Shape
        public long textureHeaderBytes;  // 内訳: テクスチャの画素以外 (名前・設定など)
        // 配布時 (ビルドの圧縮後の目安。Deflate で測る) と実行時のメモリ。目安 (元画像をそれぞれ Sprite にしたもの) と比べる
        public long distTextureBytes;          // 画像を圧縮した大きさ
        public long distOtherBytes;            // 画像以外を圧縮した大きさ (推定)
        public long runtimeOtherBytes;         // 実行時のメモリ: 画像以外 (推定)
        public long baselineDistTextureBytes;
        public long baselineDistOtherBytes;
        public long baselineRuntimeOtherBytes;
        public long baselineOtherBytes;  // 比較用: 画像以外 (Sprite) の推定

        /// <summary>画像 (インデックス・パレット・差分タイル) の合計。</summary>
        public long TextureBytes => indexBytes + paletteBytes + overlayBytes;
        /// <summary>ゲームに入るものの合計 (画像 + マテリアルなど)。</summary>
        public long TotalBytes => TextureBytes + otherBytes;
        public long BaselineTotal => baselineBytesTotal + baselineOtherBytes;
        public float SizeRatio => BaselineTotal > 0 ? TotalBytes / (float)BaselineTotal : 0f;
        /// <summary>配布時 (ビルドの圧縮後の目安)。</summary>
        public long DistributionTotal => distTextureBytes + distOtherBytes;
        public long BaselineDistributionTotal => baselineDistTextureBytes + baselineDistOtherBytes;
        /// <summary>実行時のメモリ (画像は GPU 上の大きさ。読み書き不可なので CPU 側にコピーは残らない)。</summary>
        public long RuntimeTotal => TextureBytes + runtimeOtherBytes;
        public long BaselineRuntimeTotal => baselineBytesTotal + baselineRuntimeOtherBytes;
    }

    /// <summary>
    /// .svcset の中身。1 つのファイルに、読みやすい JSON で設定・結果を書き、画像本体 (インデックス・パレット・差分タイル) は
    /// 末尾の Base64 文字列に入れる。
    /// 「追加の色違い」セットは、ベースのセットのインデックス (Sprite) を使う (自分のインデックスは持たない)。
    /// </summary>
    [Serializable]
    public sealed class SvcSetData
    {
        public const int FormatVersion = 6;

        public int formatVersion = FormatVersion;
        public string inputHash;   // 元画像・設定のハッシュ (同じなら作り直さない)

        // ---- ゲーム用データの元
        public string baseSetGuid; // 追加の色違いのとき: ベースのセット (.svcset) の GUID。インデックスはベースのものを使う
        public string baseInputHash; // 作ったときのベースの inputHash (ベースが作り直されたら、こちらも作り直しが必要)
        public int gridSize;
        public string[] variantNames = Array.Empty<string>();
        public int indexWidth;
        public int indexHeight;
        public float pixelsPerUnit = 100f;
        public Vector2 pivot = new Vector2(0.5f, 0.5f);

        // ---- Physics Shape (切り取った範囲の画素座標、左下が原点。x, y の並びと、形ごとの点の数)
        public float[] physicsShape;
        public int[] physicsShapeCounts;
        public string physicsShapeFrom;  // "source" = 先頭の元画像の Sprite / "alpha" = 元画像の形から自動 / "edit" = 編集用の画像から取り込み
        public bool pivotEdited;         // ピボットを編集用の画像から取り込んだ (作り直しても残す)
        public float[] spriteBorder;   // Sprite の 9 スライスの枠 (左, 下, 右, 上。切り取った範囲の画素)。編集用の画像から取り込む
        public bool ppuEdited;        // Pixels Per Unit を編集用の画像から取り込んだ (作り直しても残す)
        public bool borderEdited;     // 枠を編集用の画像から取り込んだ (作り直しても残す)

        // ---- 描画用のメッシュ・ボーン (編集用の画像の Custom Outline / Skinning Editor から取り込む。無ければブロックの四角形だけ)
        // 取り込んだら作り直しても残す。メッシュはブロックの四角形で切って使う
        public string meshFrom;          // "outline" (Custom Outline) / "skin" (Skinning Editor) / null
        public float[] meshVerts;        // 頂点 (元画像の画素座標 x, y の組)
        public int[] meshTris;
        public float[] meshWeights;      // 頂点ごとに 4 つ (Skinning)
        public int[] meshBoneIdx;        // 頂点ごとに 4 つ
        public string[] boneNames;       // Sprite のボーン (Sprite の単位。根はピボットが基準)
        public string[] boneGuids;
        public float[] boneData;         // ボーンごとに 13 (位置 3・回転 4・長さ・親・色 4)
        public float[] bindPoses;        // ボーンごとに 16
        public float meshPpu;            // 取り込んだときの Pixels Per Unit
        public Vector2 meshPivot;        // 取り込んだときのピボット (元画像の画素座標)
        // Sprite Editor に書き戻す用 (編集用の画像を書き出すとき)
        public float[] outlinePts;       // Custom Outline (元画像の画素座標)
        public int[] outlineCounts;
        public int[] meshEdges;          // Skinning のメッシュの辺 (頂点番号の組)
        public string[] editBoneNames;   // Skinning Editor のボーン (根の位置は元画像の画素座標、子は親からの画素)
        public string[] editBoneGuids;
        public float[] editBoneData;     // ボーンごとに 13
        public bool HasCustomMesh => meshTris != null && meshTris.Length >= 3 && meshVerts != null;
        public bool HasBones => boneData != null && boneData.Length >= 13;
        public int overlayTileSize;
        public int overlayTilesX;
        public int overlayTilesY;
        public int overlayColumns;
        public int overlayTiles;
        public int atlasWidth;
        public int atlasHeight;

        // ---- 線対称 (左右対称・上下対称) で扱うとき
        public int mirrorAxis;     // 0 = なし, 1 = 縦の対称線 (左右対称), 2 = 横の対称線 (上下対称)
        public int mirrorSum;      // 元画像の画素 i の相手 = mirrorSum − i (縦なら x、横なら y)
        public float mirrorScore;  // 対称の一致度 (0〜1)
        public int mirrorMin;      // 反転側で描く範囲 (元画像の座標。縦の対称線なら x、横なら y)。範囲外は透明
        public int mirrorMax;
        public bool mirrorSharedPalette; // そのまま側と反転側でパレットを共通にした (パレットは色違いの数だけ)

        // ---- パレットを使わない (色違いを作る予定がない)。インデックスに色をそのまま入れる
        public bool plain;

        // ---- インデックスのダイシング。diceRects = 区間ごとの (x0, y0, w, h, ax, ay, t): 切り取った範囲での位置と大きさ、
        // アトラス (インデックス画像) での位置 (のりしろの内側)、向き (使い回すブロックの反転・回転。DiceLayout を参照)
        public int diceBlock;   // 帯の高さ (作業用の画像の画素)
        public int[] diceRects;
        public int[] diceMasks;    // 区間ごとの描く色違い (ビット。0 = 全部)。null なら全部。色違いごとのブロックを作ったときだけ
        public bool IsDiced => diceRects != null && diceRects.Length > 0;
        // 詰めないときのメッシュ (同じ形の組。ax = x0, ay = y0)。透明な所をなるべく描かないための四角形
        public int[] meshRects;

        /// <summary>Sprite の四角形 (x0, y0, w, h, ax, ay) の組。ダイシングの区間、無ければメッシュ、無ければ全体 1 つ。</summary>
        public int[] QuadRects =>
            IsDiced ? diceRects : meshRects != null && meshRects.Length > 0 ? meshRects
            : SpriteVariantBuilder.DiceLayout.FullRect(report.indexRect.width, report.indexRect.height);

        // ---- テクスチャ形式 (インポート時にプラットフォームごとに選ぶ)
        public SVCFormat indexBlock;
        public SVCFormat overlayBlock;
        public int compressionQuality;

        // ---- エディタ専用
        public string[] sourceGuids = Array.Empty<string>();
        public string[] sourcePaths = Array.Empty<string>();
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        public SpriteVariantReport report = new SpriteVariantReport();
        public string builderVersion;
        public string buildTime;


        // ---- ビルド中だけ使う (ファイルには書かない)
        [NonSerialized] public List<Vector2[]> indexOutline;   // 元画像のアルファから作った輪郭 (中心が原点)

        // ---- blob (JSON には含めない)
        [NonSerialized] public byte[] indexPng;       // インデックス (RGBA。圧縮前)
        [NonSerialized] public byte[] indexAstc;      // indexBlock で圧縮済みの生データ (ビルダーが品質を測ったものと同じ)
        [NonSerialized] public byte[] palettePng;     // パレット (RGBA、非圧縮で使う)
        [NonSerialized] public byte[] overlayPng;     // 差分タイルのアトラス (RGBA)
        [NonSerialized] public byte[] overlayAstc;    // overlayBlock で圧縮済みの生データ
        [NonSerialized] public byte[] overlayMap;     // R8 生データ (幅 tilesX, 高さ tilesY × 色数)


        // ---- 画像本体 (Base64。ファイルの末尾に置くため最後に宣言する。読み込み時に上の byte[] へ戻す)
        public string indexPngBase64;
        public string indexAstcBase64;
        public string palettePngBase64;
        public string overlayPngBase64;
        public string overlayAstcBase64;
        public string overlayMapBase64;

        public bool IsAddOn => !string.IsNullOrEmpty(baseSetGuid);
        public int VariantCount => variantNames?.Length ?? 0;
        public bool IsMirrored => mirrorAxis != 0;
        /// <summary>パレットと差分タイルの段数。線対称なら色違いごとに「そのまま側」と「反転側」の 2 段。</summary>
        public int ViewCount => IsMirrored ? VariantCount * 2 : VariantCount;
        public int PaletteRows => plain ? 0 : IsMirrored && !mirrorSharedPalette ? VariantCount * 2 : VariantCount;
        public bool HasOverlay => overlayTiles > 0 && overlayPng != null && overlayMap != null;
    }

    /// <summary>
    /// .svcset ファイルの読み書き。中身は整形した JSON 1 つ (Git で設定や結果の差分が読める)。
    /// </summary>
    public static class SvcSetFile
    {
        public const string Extension = "svcset";

        [Serializable]
        sealed class Header
        {
            public int formatVersion;
            public string inputHash;
        }

        /// <summary>.svcset を書く。</summary>
        public static void Write(string path, SvcSetData data)
        {
            data.formatVersion = SvcSetData.FormatVersion;
            string B64(byte[] b) => b != null ? Convert.ToBase64String(b) : "";
            data.indexPngBase64 = B64(data.indexPng);
            data.indexAstcBase64 = B64(data.indexAstc);
            data.palettePngBase64 = B64(data.palettePng);
            data.overlayPngBase64 = B64(data.overlayPng);
            data.overlayAstcBase64 = B64(data.overlayAstc);
            data.overlayMapBase64 = B64(data.overlayMap);
            try
            {
                File.WriteAllText(path, JsonUtility.ToJson(data, true) + "\n", new UTF8Encoding(false));
            }
            finally
            {
                data.indexPngBase64 = data.indexAstcBase64 = null;
                data.palettePngBase64 = data.overlayPngBase64 = data.overlayAstcBase64 = data.overlayMapBase64 = null;
            }
        }

        /// <summary>.svcset を読む (画像本体も)。</summary>
        public static SvcSetData Read(string path)
        {
            var data = ReadHeaderOnly(path);
            byte[] Bytes(string s) => string.IsNullOrEmpty(s) ? null : Convert.FromBase64String(s);
            data.indexPng = Bytes(data.indexPngBase64);
            data.indexAstc = Bytes(data.indexAstcBase64);
            data.palettePng = Bytes(data.palettePngBase64);
            data.overlayPng = Bytes(data.overlayPngBase64);
            data.overlayAstc = Bytes(data.overlayAstcBase64);
            data.overlayMap = Bytes(data.overlayMapBase64);
            data.indexPngBase64 = data.indexAstcBase64 = null;
            data.palettePngBase64 = data.overlayPngBase64 = data.overlayAstcBase64 = data.overlayMapBase64 = null;
            return data;
        }

        /// <summary>.svcset の設定・結果を読む (画像本体の byte[] は作らない)。</summary>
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
    }
}
