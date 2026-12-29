using System;
using System.Linq;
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
        public bool measured;
        public float[] psnr = Array.Empty<float>(); // 画質 (dB)。測り方は metric
        public int metric; // SVCMetric (0 = PSNR、1 = SSIM、3 = FLIP)
        public bool baselineMeasured;
        public string baselineFormat;
        public long baselineBytesTotal;
        public float[] baselinePsnr = Array.Empty<float>();
        // 元画像を 6 × 6 の区画に分けて区画ごとに測った PSNR の中央値・最低と、区画ごとの差 (このセット − 目安) の中央値・最低
        public float[] psnrCellMedian = Array.Empty<float>();
        public float[] diffCellMedian = Array.Empty<float>();
        public float[] cellsBelowBaseline = Array.Empty<float>(); // 目安の画質を下回る区画の割合 (0〜1)
        // 区画ごとの差 (このセット − 目安、dB。色違い k の区画 c = [k * 36 + c]、c = 下から行 × 6 + 列。測れない区画は NaN)
        public float[] cellDiff = Array.Empty<float>();
        // 小さくても目立つ点: 色の差 (黒・白・灰の背景のどれかで RGB の 2 乗平均の平方根) が 25 % を超える画素の割合 (色違いごと)
        public float[] spotRatio = Array.Empty<float>();
        public float[] baselineSpotRatio = Array.Empty<float>(); // 目安 (元画像をそのまま圧縮) の、色の差が大きい画素の割合
        // なめらかな所の境目の線: 元画像がなめらかな所のうち、描画結果だけに ΔE 3 を超える段差のある画素の割合 (色違いごと。Quality.BandRatio)
        public float[] bandRatio = Array.Empty<float>();
        public float[] baselineBandRatio = Array.Empty<float>();
        // 画像の最適加工をしたとき: 加工後の画像との画質 (dB。圧縮でどれだけ再現できたか) と、加工後の画像との色の差が大きい画素の割合 (色違いごと。無ければ空)
        public float[] psnrProcessed = Array.Empty<float>();
        public float[] spotRatioProcessed = Array.Empty<float>();
        // 2 倍に拡大して表示したときの画質 (dB): 元画像 (手直しがあれば当てたもの) を waifu2x で 2 倍にした絵と比べる。目安も同じ (色違いごと。測っていなければ空)
        public float[] psnrEnlarged = Array.Empty<float>();
        public float[] baselinePsnrEnlarged = Array.Empty<float>();
        // インデックスの内訳: 描く四角形の数、縮小・共有・色違いごとのブロックの面積の割合 (共通の区間の面積に対して)
        public int indexQuads;
        public float shrunkAreaRatio, reusedAreaRatio, variantBlockAreaRatio, magnifiedAreaRatio;
        public int variantBlocks;
        public int ownPlaces, ownPictures; // カラーシフト: 色違い特有のブロックを描く所の数 (色違いごとに数える) と、記録した絵の数 (少ないほど使い回している)
        public float buildSeconds;
        public float[] downscalePsnr = Array.Empty<float>(); // 縮小したとき: 縮小して描き戻した絵の、元画像との PSNR (色違いごと)
        // 縮小率 (1 = 縮小しない。0 以下も 1 とみなす)。縮小したら psnr・目安は元画像の大きさで描いて元画像と比べる
        public float downscale = 1f;
        public float[] psnrDownscaled = Array.Empty<float>(); // 縮小したとき: 縮小した画像と比べた PSNR (縮小で失われた分を含まない)
        public string notes;
        public string[] autoTune = Array.Empty<string>(); // 自動調整で試した設定と結果 (★ = 採用)
        public string mirror;      // 線対称・ブロックの境目の判定結果 (空 = 調べていない)
        public int gridOffsetX, gridOffsetY; // ブロックの境目の位置 (切り取った範囲の座標で、境目 ≡ この値 (mod ブロックの一辺))
        // 位置ズレの補正: 元画像の大きさ (0 = 補正していない) と、色違いごとに元画像の左下が作業用の画像のどこに来るか (x, y の組)
        public int alignSourceWidth;
        public int alignSourceHeight;
        public int[] alignOffsets;
        public string alignment;   // 位置ズレの確認結果 (空 = 調べていない)
        public long drawPixels;          // 描く画素数 (メッシュの面積)
        public float uniformQuads = -1;  // インデックスの隣り合う 2×2 が全部同じ値の割合 (透明でない所。パレットを 1 回だけ読む所。-1 = 測っていない)
        public long opaquePixels;        // 元画像のどれかの色違いで不透明な画素数
        public long baselineDrawPixels;  // 元画像の Sprite (Unity の Tight メッシュ) が覆う画素数 (1 枚の平均)
        public long otherBytes;          // 画像以外でゲームに入るもの (下の内訳の合計。推定)
        public long materialBytes;       // 内訳: マテリアル (+ UI 用)
        public long setBytes;            // 内訳: SpriteVariantSet (ScriptableObject) と色違いの名前
        public long spriteBytes;         // 内訳: Sprite (メッシュ)
        public long physicsShapeBytes;   // 内訳: Physics Shape
        public long textureHeaderBytes;  // 内訳: テクスチャの画素以外 (名前・設定など)
        // 配布時 (端末に置かれる LZ4 圧縮の大きさの目安) と実行時のメモリ。目安 (元画像をそれぞれ Sprite にしたもの) と比べる
        public long distTextureBytes;          // 画像を圧縮した大きさ
        public long distOtherBytes;            // 画像以外を圧縮した大きさ (推定)
        public float rdoUsed;                  // 「配布時の容量の目標」に合わせて決めた RDO の度合い (0 = 目標を使っていない)
        public bool sizeTargetMissed;          // 目標に届かなかった
        public float translucentRatio;         // 描く画素のうち、半透明の画素の割合 (輪郭など。色違いなしで、ここだけ 4 テクセルを読んで混ぜる)
        public int rdoBlocks;                  // RDO で置き換えた ASTC のブロックの数
        public long lz4BeforeRdo, lz4AfterRdo; // インデックス (ASTC) を LZ4 で圧縮した大きさの目安 (単色ブロック・RDO の前・後)
        public long runtimeOtherBytes;         // 実行時のメモリ: 画像以外 (推定)
        public long baselineDistTextureBytes;  // 比較用: 元画像 (縮小しない) を目安の形式にして圧縮した大きさ
        public long baselineDistOtherBytes;
        public long baselineRuntimeOtherBytes;
        public long baselineOtherBytes;  // 比較用: 画像以外 (Sprite) の推定
        // 自動調整の画質と容量の交換比に使う: 目安と 1 段違う形式で測った目安の画質 (色違いごと) と、その形式の容量 ÷ 目安の形式の容量
        [NonSerialized] public float[] referenceAltPsnr;
        [NonSerialized] public float referenceAltBytesRatio;

        /// <summary>画像 (インデックス・パレット) の合計。</summary>
        public long TextureBytes => indexBytes + paletteBytes;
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
    /// .svcset の中身。1 つのファイルに、読みやすい JSON で設定・結果を書き、画像本体 (インデックス・パレット) は
    /// 末尾の Base64 文字列に入れる。
    /// 「追加の色違い」セットは、ベースのセットのインデックス (Sprite) を使う (自分のインデックスは持たない)。
    /// </summary>
    [Serializable]
    public sealed class SvcSetData
    {
        public const int FormatVersion = 8;

        public int formatVersion = FormatVersion;
        public string inputHash;   // 元画像・設定のハッシュ (同じなら作り直さない)

        // ---- ゲーム用データの元
        public string baseSetGuid; // 追加の色違いのとき: ベースのセット (.svcset) の GUID。インデックスはベースのものを使う
        public string baseInputHash; // 作ったときのベースの inputHash (ベースが作り直されたら、こちらも作り直しが必要)
        public int gridSize;
        public SVCPaletteFormat paletteFormat; // パレットの圧縮 (ファイルに入っている形式)
        public string[] variantNames = Array.Empty<string>();
        public int indexWidth;
        public int indexHeight;
        public float pixelsPerUnit = 100f;
        public float heightScale; // 縮小したときの、縦の倍率 / 横の倍率 (画素数を整数に丸めるのでわずかに違う。0 = 1)。Pixels Per Unit は横に合わせ、縦はこれで割る
        public float edgeInset; // 描く四角形の UV を区間の内側へ寄せる量 (アトラスのテクセル。0 = 寄せない)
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
        public bool meshFromSource;      // 元画像の Skinning Editor から取った (作り直すたびに取り直す。編集用の画像から取り込んだものは引き継ぐ)
        public bool HasCustomMesh => meshTris != null && meshTris.Length >= 3 && meshVerts != null;
        public bool HasBones => boneData != null && boneData.Length >= 13;
        // ---- 単純描画 (パレット不使用)。インデックスに色をそのまま入れる
        public bool plain;
        // ---- カラーシフト (plain = true)。基準の絵がインデックスの左下に丸ごと入り、その上に専用のブロックが並ぶ。
        // ほかの絵は、基準の絵の色にカラーシフト区画 (RGB = ずれ、A = 倍率。縦に基準以外の絵) を当てて描く
        public int sharedBase;             // 基準の絵の番号
        public int mapNodesX, mapNodesY;   // 地図の点の数 (0 = 共有していない)
        public int mapWidth, mapHeight;    // 地図のテクスチャの大きさ
        public bool mapWhite;              // 白さの係数の地図 (RGB) が、全部の絵の 1 枚目の地図の上に同じ並びで続く
        public bool mapTone;               // その A に中間の明るさが入っている (0.118 までは 255 で埋めてあり、意味が無い)
        public SVCMapFormat mapFormat;     // 地図の圧縮 (ファイルに入っている形式。無圧縮か ASTC)
        public bool sharedAlpha;           // 透明な所のある絵 (false = 全部不透明。描くときアルファを必ず 1 にする)
        public bool IsShared => mapNodesX > 0;
        /// <summary>カラーシフト区画の枚数: 基準以外の絵の数。追加の色違いは、基準の絵がベースのセットにあるので、全部の色違いの分。</summary>
        internal int MapCount => IsAddOn || HasCommonBase ? VariantCount : VariantCount - 1;
        /// <summary>カラーシフトの基準が、色違いのどれかではなく、全部の色違いに共通の絵 (sharedBase = 色違いの数)。</summary>
        internal bool HasCommonBase => IsShared && !IsAddOn && sharedBase >= VariantCount;
        /// <summary>地図の画素 (圧縮するなら、圧縮して展開した値)。中間の明るさの無い古いセットは、変えない値 (128) を入れて返す。無ければ null。</summary>
        internal Color32[] MapPixels(out int w, out int h)
        {
            w = h = 0;
            var png = mapPng ?? (string.IsNullOrEmpty(mapPngBase64) ? null : Convert.FromBase64String(mapPngBase64));
            if (png == null) return null;
            var px = TextureUtil.DecodePng(png, out w, out h);
            if (mapWhite && !mapTone)
                for (int i = px.Length / 2; i < px.Length; i++) px[i].a = 128;
            return px;
        }
        /// <summary>色違い k の地図が、縦に並べた地図の何段目か。</summary>
        internal int MapRow(int k) => IsAddOn ? k : SpriteVariantBuilder.SharedMap.Row(k, sharedBase);
        /// <summary>
        /// カラーシフト: 区間 r が専用のブロックか (地図を当てずにそのまま描く)。基準の絵の区間は全部の色違いで描く (0) か、
        /// 透ける専用のブロックの下で一部の色違いだけ描かない (その場合も、基準の絵の番号のビットは必ず立っている)。
        /// </summary>
        internal bool IsOwnBlock(int r) => IsShared && diceMasks != null && r >= 0 && r < diceMasks.Length && IsOwnMask(diceMasks[r]);
        /// <summary>区間 r を、ほかの区間に重ねて (あとに) 描くか。</summary>
        internal bool IsOverlay(int r) => IsOwnBlock(r) || diceOverlay > 0 && r >= diceOverlay;
        internal bool IsOwnMask(long mask) => mask != 0 && (mask >> sharedBase & 1) == 0;
        /// <summary>区間 r が色違い特有のブロックか (カラーパレットでは、描く色違いが半分以下のもの)。</summary>
        internal bool IsVariantOnly(int r)
        {
            long m = diceMasks != null && r >= 0 && r < diceMasks.Length ? diceMasks[r] : 0;
            if (m == 0 || IsShared) return m != 0 && IsOwnMask(m);
            if (IsOverlay(r)) return true;
            int n = 0;
            for (long b = m; b != 0; b &= b - 1) n++;
            return n == 1 || n * 2 <= VariantCount;
        }
        [NonSerialized] public bool isPreview; // ビルド前の予測 (並べ方だけ)
        // 画像の最適加工をしたとき、加工後の元画像 (区画のマップで見比べる用。色違いごと)。人が見るためだけのものなので .svcset には書かず、
        // このコンピューターの Library にだけ置く (SVCProcessedCache。無ければ区画のマップから作り直せる)
        [NonSerialized] public byte[][] processedPng;

        // ---- インデックスのダイシング。diceRects = 区間ごとの (x0, y0, w, h, ax, ay, t): 切り取った範囲での位置と大きさ、
        // アトラス (インデックス画像) での位置 (のりしろの内側)、向き (共有するブロックの反転・回転・縮小率。DiceLayout を参照)
        public int diceBlock;   // 帯の高さ (作業用の画像の画素)
        public int[] diceRects;
        public long[] diceMasks;   // 区間ごとの描く色違い (ビット。0 = 全部)。null なら全部。色違いごとのブロックを作ったときだけ
        public int diceOverlay;    // カラーパレット: この番号からの区間は、使い回す色違い特有のブロック。前の区間に重ねるので、必ずあとに描く (0 = 無し)
        public int[] diceBilinear; // 区間ごとの、FSR 1 のセットでもバイリニアで描く印 (1)。null・空なら全部同じ (倍率だけで決まる)
        // カラーシフトだけ: 区間ごとの、実際に描く範囲 (x0, y0, w, h。作業用の画像の画素)。基準の絵と専用のブロックを 1 枚に並べて詰めたあと、
        // 区間を元の位置へ戻すので、区間がとなりのブロックにまたがっていれば切り取って描く。null・空なら区間の全部を描く
        public int[] diceClips;
        /// <summary>四角形 r の描く範囲 (作業用の画像の画素)。</summary>
        public RectInt VisibleRect(int r)
        {
            var q = diceClips != null && diceClips.Length >= (r + 1) * 4 && IsDiced ? diceClips : null;
            if (q != null) return new RectInt(q[r * 4], q[r * 4 + 1], q[r * 4 + 2], q[r * 4 + 3]);
            q = QuadRects;
            int o = r * SpriteVariantBuilder.DiceLayout.Stride;
            return new RectInt(q[o], q[o + 1], q[o + 2], q[o + 3]);
        }
        /// <summary>区間 r をバイリニアで描く印があるか。</summary>
        public bool IsBilinear(int r) => diceBilinear != null && r >= 0 && r < diceBilinear.Length && diceBilinear[r] != 0;
        /// <summary>色違いが 20 枚より多いセット: 頂点の 20 ビットを、色違い 17 枚分のビットと、何組目の 17 枚か (3 ビット) に分けて使う。</summary>
        internal const int NarrowVariants = 20, WindowBits = 17;
        /// <summary>描く四角形の区間の番号のうち、これより上のビットは何組目の 17 枚か (DicedSprite.Geometry が、組ごとに四角形を分ける)。</summary>
        internal const int WindowShift = 24;
        /// <summary>VertexMask: カラーシフトの専用のブロック (地図を当てない)。</summary>
        internal const int OwnBit = 1 << 29;
        internal bool WideMasks => IsShared && VariantCount > NarrowVariants;
        /// <summary>頂点に入れる印: 描く色違い (ビット 0〜19。WideMasks なら 17 枚の組の中のビットと組の番号) とバイリニアで描く印。</summary>
        internal int VertexMask(int r)
        {
            int win = r >> WindowShift;
            r &= (1 << WindowShift) - 1;
            long m = diceMasks != null && r < diceMasks.Length ? diceMasks[r] : 0;
            int v = (int)m;
            if (WideMasks && m != 0)
            {
                v = (int)(m >> (win * WindowBits) & ((1L << WindowBits) - 1)) | win << WindowBits;
            }

            return v | (IsOwnBlock(r) ? OwnBit : 0) | (IsBilinear(r) ? SpriteVariantBuilder.DiceLayout.BilinearBit : 0);
        }

        /// <summary>区間 r の四角形を、描く色違いの組ごとに分けた番号 (1 組で足りれば r だけ)。</summary>
        internal IEnumerable<int> Windows(int r)
        {
            long m = WideMasks && diceMasks != null && r < diceMasks.Length ? diceMasks[r] : 0;
            if (m == 0) yield return r;
            for (int win = 0; m != 0; win++, m >>= WindowBits)
                if ((m & ((1L << WindowBits) - 1)) != 0) yield return r | win << WindowShift;
        }

        /// <summary>VertexMask の印を、描く色違いのビットに戻す (0 = 全部)。</summary>
        internal long MaskOfVertex(int v)
        {
            v &= ~SpriteVariantBuilder.DiceLayout.BilinearBit & ~OwnBit;
            return WideMasks ? (long)(v & ((1 << WindowBits) - 1)) << ((v >> WindowBits) * WindowBits) : v;
        }
        /// <summary>FSR 1 で描く倍率の上限。区間ごとの印が無い (0.88 以前に作った) セットは、保存してある値のまま描く。</summary>
        public float EasuScale => settings == null ? 0.99f
            : settings.easuUse == SVCEasuUse.Auto && (diceBilinear == null || diceBilinear.Length == 0) ? Mathf.Clamp(settings.easuMaxScale, 0.1f, 1f) : settings.EasuScale;
        public bool IsDiced => diceRects != null && diceRects.Length > 0;
        // 詰めないときのメッシュ (同じ形の組。ax = x0, ay = y0)。透明な所をなるべく描かないための四角形
        public int[] meshRects;

        /// <summary>Sprite の四角形 (x0, y0, w, h, ax, ay) の組。ダイシングの区間、無ければメッシュ、無ければ全体 1 つ。</summary>
        public int[] QuadRects =>
            IsDiced ? diceRects : meshRects != null && meshRects.Length > 0 ? meshRects
            : SpriteVariantBuilder.DiceLayout.FullRect(report.indexRect.width, report.indexRect.height);

        // ---- テクスチャ形式 (インポート時にプラットフォームごとに選ぶ)
        public SVCFormat indexBlock;
        public int compressionQuality;

        // ---- エディタ専用
        public string[] sourceGuids = Array.Empty<string>();
        public string[] sourcePaths = Array.Empty<string>();
        // ---- 複数の Sprite (サブアセット。SubAssets)。sourcePaths は組ごとにまとめた画像の仮のパスになり、元画像はこちらに入る
        public SvcPart[] parts;
        public int partsWidth, partsHeight; // まとめた画像の大きさ (縮小する前)
        public string[] partMissing;        // 画像の無い組み合わせ (ほかの色違いの絵を使った所。表示用)
        public string[] partSourceGuids;    // 元画像 (ビルドに渡した順)
        public string[] partSourcePaths;
        public bool HasParts => parts != null && parts.Length > 0;
        /// <summary>ビルドに渡した元画像 (作り直すときはこれを渡す)。</summary>
        public string[] InputPaths => HasParts ? partSourcePaths : sourcePaths;
        public string[] InputGuids => HasParts ? partSourceGuids : sourceGuids;
        /// <summary>作り直すときに渡す色違いの名前 (サブアセットがあるときは正規表現で決まるので null)。</summary>
        public string[] InputNames => HasParts ? null : variantNames;
        public SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        public SpriteVariantReport report = new SpriteVariantReport();
        public string builderVersion;
        public string buildTime;


        // ---- ビルド中だけ使う (ファイルには書かない)
        [NonSerialized] public List<Vector2[]> indexOutline;   // 元画像のアルファから作った輪郭 (中心が原点)

        // ---- blob (JSON には含めない)
        [NonSerialized] public byte[] indexPng;       // インデックス (RGBA。圧縮前)
        [NonSerialized] public byte[] indexAstc;      // indexBlock で圧縮済みの生データ (ビルドで品質を測ったものと同じ)
        [NonSerialized] public byte[] palettePng;     // パレット (RGBA。圧縮するなら、圧縮して展開した色。幅 G・高さ G × 段数)
        [NonSerialized] public byte[] mapPng;         // カラーシフト区画 (RGBA。圧縮するなら、圧縮して展開した値)
        [NonSerialized] public byte[] mapAstc;        // mapFormat で圧縮済みの生データ (1 枚ずつブロックの倍数へ広げた配置)。無圧縮なら null
        [NonSerialized] public byte[] paletteAstc;    // paletteFormat で圧縮済みの生データ (段ごとにブロックの倍数へ広げた配置)。無圧縮なら null


        // ---- 画像本体 (Base64。ファイルの末尾に置くため最後に宣言する。読み込み時に上の byte[] へ戻す)
        public string indexPngBase64;
        public string indexAstcBase64;
        public string palettePngBase64;
        public string paletteAstcBase64;
        public string mapPngBase64;
        public string mapAstcBase64;

        /// <summary>
        /// インデックスの PNG を詰めて書いた (R = パレットの X、A = Y、G・B = 0。展開すると G・B を R と同じにする)。
        /// RGB が同じ値の画像より PNG が約 2 割小さい。単純描画 (色をそのまま入れる) では詰めない。
        /// </summary>
        public bool indexPacked;

        /// <summary>
        /// インデックスの画素 (詰めて書いたものは展開する)。圧縮前の PNG が無ければ、圧縮済みの ASTC を展開したもの
        /// (ゲームで描くのと同じ値)。無ければ null。
        /// </summary>
        public Color32[] IndexPixels(out int w, out int h)
        {
            w = h = 0;
            var png = indexPng ?? (string.IsNullOrEmpty(indexPngBase64) ? null : Convert.FromBase64String(indexPngBase64));
            if (png == null)
            {
                var raw = indexAstc ?? (string.IsNullOrEmpty(indexAstcBase64) ? null : Convert.FromBase64String(indexAstcBase64));
                var dec = TextureUtil.DecodeRaw(raw, indexWidth, indexHeight, indexBlock);
                if (dec == null) return null;
                w = indexWidth;
                h = indexHeight;
                return dec;
            }

            var px = TextureUtil.DecodePng(png, out w, out h);
            if (indexPacked) UnpackIndex(px);
            return px;
        }

        /// <summary>詰めたインデックス (R, 0, 0, A) を (R, R, R, A) に戻す。</summary>
        public static void UnpackIndex(Color32[] px)
        {
            for (int i = 0; i < px.Length; i++)
            {
                var c = px[i];
                px[i] = new Color32(c.r, c.r, c.r, c.a);
            }
        }

        /// <summary>ビルドした中身がある (無ければ、元画像と設定だけが入った作りかけのファイル)。</summary>
        public bool IsBuilt => indexWidth > 0;
        public bool IsAddOn => !string.IsNullOrEmpty(baseSetGuid);
        public int VariantCount => variantNames?.Length ?? 0;
        public int PaletteRows => plain ? 0 : VariantCount;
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
            // 圧縮前のインデックスの PNG は書かない (ファイルの大部分を占める)。要るとき (PC 用の BC7・編集用の画像・追加の色違い) は
            // 圧縮済みの ASTC を展開して使う (ゲームで描くのと同じ値)。ASTC が無い・大きさが合わないときだけ PNG を書く
            byte[] keepPng = data.indexPng;
            if (data.indexPng != null && data.indexAstc != null && data.indexAstc.Length == SVCFormats.Bytes(data.indexBlock, data.indexWidth, data.indexHeight))
                data.indexPng = null;
            // インデックスの PNG を詰める (RGB は同じ値なので G・B を 0 に。PNG が約 2 割小さい)
            if (data.indexPng != null && !data.indexPacked && !data.plain)
            {
                var px = TextureUtil.DecodePng(data.indexPng, out int iw, out int ih);
                bool same = true;
                for (int i = 0; i < px.Length && same; i++) same = px[i].r == px[i].g && px[i].r == px[i].b;
                if (same)
                {
                    for (int i = 0; i < px.Length; i++) px[i] = new Color32(px[i].r, 0, 0, px[i].a);
                    data.indexPng = TextureUtil.EncodePng(px, iw, ih);
                    data.indexPacked = true;
                }
            }

            data.indexPngBase64 = B64(data.indexPng);
            data.indexAstcBase64 = B64(data.indexAstc);
            data.palettePngBase64 = B64(data.palettePng);
            data.paletteAstcBase64 = B64(data.paletteAstc);
            data.mapPngBase64 = B64(data.mapPng);
            data.mapAstcBase64 = B64(data.mapAstc);
            // 加工後の元画像は人が見るためだけのものなので、.svcset には書かずに Library に置く (.svcset を小さく・読み込みを速く)
            if (data.processedPng != null) SVCProcessedCache.Save(data.inputHash, data.processedPng);
            try
            {
                // 改行・字下げなし (大量の .svcset を扱うので、小さく・速く読めるように)
                File.WriteAllText(path, JsonUtility.ToJson(data, false) + "\n", new UTF8Encoding(false));
            }
            finally
            {
                data.indexPngBase64 = data.indexAstcBase64 = null;
                data.palettePngBase64 = data.paletteAstcBase64 = data.mapPngBase64 = data.mapAstcBase64 = null;
                if (data.indexPng == null && keepPng != null && !data.indexPacked) data.indexPng = keepPng; // 呼び出し元の手元のデータは元のまま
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
            data.paletteAstc = Bytes(data.paletteAstcBase64);
            data.mapPng = Bytes(data.mapPngBase64);
            data.mapAstc = Bytes(data.mapAstcBase64);
            data.processedPng = SVCProcessedCache.Load(data.inputHash);
            data.indexPngBase64 = data.indexAstcBase64 = null;
            data.palettePngBase64 = data.paletteAstcBase64 = data.mapPngBase64 = data.mapAstcBase64 = null;
            return data;
        }

        /// <summary>.svcset の設定・結果を読む (画像本体の byte[] は作らない)。</summary>
        public static SvcSetData ReadHeaderOnly(string path)
        {
            string json = File.ReadAllText(path);
            var h = JsonUtility.FromJson<Header>(json);
            if (h == null || h.formatVersion != SvcSetData.FormatVersion)
                throw new InvalidDataException(SVCLoc.T($"対応していない .svcset の版です ({h?.formatVersion})。作り直してください: ",
                    $"Unsupported .svcset version ({h?.formatVersion}). Rebuild it: ") + path);
            var data = JsonUtility.FromJson<SvcSetData>(json);
            // 0.102 までに作ったセット: 作ったときの持ち方のままにする (自動判定にして、作り直しで描き方が変わらないように)
            if (data.settings != null && data.IsBuilt && json.IndexOf("\"colorMethod\":", StringComparison.Ordinal) < 0)
                data.settings.colorMethod = data.settings.sharedBackground ? SVCColorMethod.Shift : SVCColorMethod.Palette;
            return data;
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

    /// <summary>
    /// 加工後の元画像 (画像の最適加工) の置き場: このコンピューターの Library/SpriteVariantCompressor/Processed/ に、
    /// .svcset の inputHash (元画像・設定のハッシュ) ごとに PNG で置く。人が区画のマップで見比べるためだけのもの。
    /// </summary>
    public static class SVCProcessedCache
    {
        const string Dir = "Library/SpriteVariantCompressor/Processed";

        static string PathOf(string hash, int k) => $"{Dir}/{hash}_{k}.png";

        public static void Save(string hash, byte[][] pngs)
        {
            if (string.IsNullOrEmpty(hash) || pngs == null) return;
            try
            {
                Directory.CreateDirectory(Dir);
                for (int k = 0; k < pngs.Length; k++)
                    if (pngs[k] != null) File.WriteAllBytes(PathOf(hash, k), pngs[k]);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SpriteVariantCompressor] " + e.Message);
            }
        }

        /// <summary>置いてあれば色違いの数だけの PNG (1 つでも欠けていれば null)。</summary>
        public static byte[][] Load(string hash)
        {
            if (string.IsNullOrEmpty(hash) || !File.Exists(PathOf(hash, 0))) return null;
            var list = new List<byte[]>();
            for (int k = 0; File.Exists(PathOf(hash, k)); k++) list.Add(File.ReadAllBytes(PathOf(hash, k)));
            return list.Count > 0 ? list.ToArray() : null;
        }

        public static bool Has(string hash) => !string.IsNullOrEmpty(hash) && File.Exists(PathOf(hash, 0));
    }
}
