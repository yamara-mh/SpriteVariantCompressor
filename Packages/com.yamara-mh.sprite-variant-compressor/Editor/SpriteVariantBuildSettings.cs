using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// テクスチャの形式 (モバイル向け)。ASTC の値はブロックの一辺 (4〜12)、ASTC HDR は + 100。
    /// PC (ASTC が使えない GPU) 向けには BC7 に作り直す。
    /// </summary>
    public enum SVCFormat
    {
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
        ASTC_10x10 = 10,
        ASTC_12x12 = 12,
        ASTC_HDR_4x4 = 104,
        ASTC_HDR_5x5 = 105,
        ASTC_HDR_6x6 = 106,
        ASTC_HDR_8x8 = 108,
        ASTC_HDR_10x10 = 110,
        ASTC_HDR_12x12 = 112,
    }

    /// <summary>
    /// パレットの圧縮 (モバイル向け)。ASTC の値はブロックの一辺。
    /// 色違いごとの段はブロックの倍数まで端の色を複製して広げてから圧縮する (となりの色違いの色が混ざらないように)。
    /// PC (ASTC が使えない GPU) 向けには、圧縮して展開した色をそのまま RGBA32 で持つ。
    /// </summary>
    public enum SVCPaletteFormat
    {
        Uncompressed = 0,
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
        ASTC_10x10 = 10,
        ASTC_12x12 = 12,
    }

    /// <summary>カラーシフトのカラーシフト区画の圧縮 (モバイル向け)。ASTC の値はブロックの一辺。</summary>
    public enum SVCMapFormat
    {
        Auto = -1, // 圧縮しても画質があまり下がらない (平均 1 dB まで) 中で、一番小さい形式 (無ければ無圧縮)
        Uncompressed = 0,
        ASTC_4x4 = 4,
        ASTC_5x5 = 5,
        ASTC_6x6 = 6,
        ASTC_8x8 = 8,
        ASTC_10x10 = 10,
        ASTC_12x12 = 12,
    }

    /// <summary>ピボットの決め方。</summary>
    public enum SVCPivot
    {
        Source, Center, TopLeft, Top, TopRight, Left, Right, BottomLeft, Bottom, BottomRight, Custom,
    }

    /// <summary>画質の測り方。どれも dB で表す (SSIM は −10 log10 (1 − 値)。差の大きさが PSNR と同じように読める)。2 は欠番。</summary>
    public enum SVCMetric
    {
        Psnr = 0,  // 画素ごとの誤差の大きさ
        Ssim = 1,  // 構造の似かた (明るさ・コントラスト・模様。7 × 7 の窓)
        Flip = 3,  // 2 枚を切り替えて見たときに気づく差 (見えない細かさは落とす)
    }

    /// <summary>描くときの補間 (インデックスを色にしてから混ぜる)。</summary>
    public enum SVCFilter
    {
        Point = 0,     // 一番近い 1 画素 (読み込み: インデックス 1 + パレット 1)
        Bilinear = 1,  // 近い 4 画素を混ぜる (4 + 4)
        Easu = 2,      // 拡大して描く所は FSR 1 (EASU) で境目をくっきり (12 + 12)。それ以外はバイリニア
    }

    /// <summary>FSR 1 (EASU) を使う所の決め方。</summary>
    public enum SVCEasuUse
    {
        Auto = 0,         // 区間ごとに、描いた結果が元画像に近い方 (FSR 1・バイリニア) を選ぶ (既定)
        NotMagnified = 1, // 拡大記録の所はいつもバイリニア。ほかは拡大して描く所で FSR 1
        UpToScale = 2,    // 1 画面画素あたりのテクセルが easuMaxScale 以下の所
        Always = 3,       // いつも (等倍・少し縮小して描く所も)
    }

    /// <summary>縮小のしかた (「縮小率」)。どれも、描くときに引き伸ばしても元に近く見えるもの。</summary>
    public enum SVCDownscale
    {
        Area = 0,     // エリア平均法: 覆う範囲を平均する (やわらかい)
        Fit = 1,      // 復元に合わせて強調: バイリニアで引き伸ばしたときに元に一番近くなるように、ぼける分を先に強調する (既定)
        Lanczos = 2,  // Lanczos: くっきり (細い線・文字。単色の境目に少し縁が出ることがある)
        Nearest = 3,  // 最近傍: 色を混ぜない (ドット絵・ポイント向け)
    }

    /// <summary>拡大記録の倍率の決め方。</summary>
    public enum SVCMagnifyMode
    {
        Block = 0,   // ブロック基準: テクセルの数がのりしろ込みで圧縮のブロックの倍数にちょうど収まる倍率 (品質優先)
        Size = 1,    // 容量優先: 縮小したときは元の解像度がちょうど入る倍率。縮小しないならブロック基準
    }

    /// <summary>ブロックごとの指定の種類。</summary>
    public enum SVCEditKind
    {
        Magnify = 0,     // 拡大記録する / しない
        Shrink = 1,      // 縮小記録する / しない
        VariantOwn = 2,  // 色違い variant 専用のブロックにする / しない
        MirrorShare = 3, // 線対称の反対側 (左右・上下・両方) へ反転して共有する / しない
        ShareSource = 4, // 共有の元にする (アトラスに入れる) / 共有の元にしない
        ShareDest = 5,   // 共有先: 点 (sx, sy) を含むブロックを、このブロックへ置く (on) / このブロックへは共有しない (off)
    }

    /// <summary>
    /// ブロックごとの指定。範囲 (作業用の画像の座標: 元画像から「切り取った範囲」(report.indexRect) の左下を原点、右・上が正) に
    /// 1 画素でもかかるブロックすべてに効く。後の指定ほど優先。ブロックの大きさ・境目が変わっても、範囲で指定しているので近いブロックに効く。
    /// </summary>
    /// <summary>自動調整の下限・上限 (項目名を右クリックして「自動調整の下限に設定」「自動調整の上限に設定」)。</summary>
    [Serializable]
    public sealed class SVCAutoBound
    {
        public string field;   // この型のフィールドの名前
        public bool upper;     // true = 上限、false = 下限
        public float value;    // 数の項目はその値、インデックスの圧縮はブロックの一辺、パレットの圧縮は列挙の値 (無圧縮 = 0)
    }

    [Serializable]
    public sealed class SVCBlockEdit
    {
        public SVCEditKind kind;
        public bool on = true;
        public int x, y, w = 1, h = 1;
        /// <summary>VariantOwn: 色違いの番号。</summary>
        public int variant = -1;
        /// <summary>ShareDest (on): 共有元のブロックに含まれる点 (作業用の画像の座標)。</summary>
        public int sx = -1, sy = -1;

        public SVCBlockEdit Clone() => (SVCBlockEdit)MemberwiseClone();
        public bool Hits(int rx, int ry, int rw, int rh) => x < rx + rw && rx < x + w && y < ry + rh && ry < y + h;
    }

    /// <summary>描画用の Sprite のメッシュ。</summary>
    public enum SVCMeshType
    {
        Tight,     // 帯ごとの区間の四角形 (透明な所をなるべく描かない)
        FullRect,  // 四角形 1 枚 (インデックスは詰めない)
    }

    /// <summary>
    /// ビルド設定。各項目の説明は設定の画面のツールチップ (SVCTexts) を参照。
    /// JsonUtility でそのまま保存・復元できる (外部ツールから JSON で渡してもよい)。
    /// </summary>
    [Serializable]
    public sealed partial class SpriteVariantBuildSettings
    {
        // ---- 追加の色違い: ベースのセット (.svcset) の GUID。空なら通常のセット (自分のインデックスを作る)
        public string baseSetGuid = "";

        // ---- プリセットと固定
        // プリセット (SpriteVariantPreset) の GUID。プリセットで固定した項目は、ビルドのときにいつもプリセットの値になる
        public string presetGuid = "";
        // このセットで固定した項目 (この型のフィールドの名前)。自動調整・画像の特徴から値を設定・既定値に戻す で変えない
        public List<string> lockedFields = new List<string>();
        // ビルド中だけ使う: 変えてはいけない項目 (プリセットとセットで固定したものの両方。SVCPresets.Resolve が決める。無ければ null)
        [NonSerialized] internal HashSet<string> keepFields;
        // このセットで決めた、自動調整 (と「画像の特徴から値を設定」) で決める値の下限・上限。固定した項目には使わない
        public List<SVCAutoBound> autoBounds = new List<SVCAutoBound>();
        // ビルド中だけ使う: プリセットの下限・上限も合わせたもの (SVCPresets.Resolve が決める。無ければ autoBounds を使う)
        [NonSerialized] internal List<SVCAutoBound> boundsResolved;

        public bool HasBase => !string.IsNullOrEmpty(baseSetGuid);

        // ---- 自動調整 (有効なら、下の「調整される項目」は自動で決める)
        public bool autoTune;
        public float autoTuneMinutes = 5f;   // 試行時間 (分)。この時間に収まるだけ試す (最低 1 回)
        public int autoTuneTrials = 3;       // 試行回数 (1〜40)。試行時間とどちらかに達したら打ち切る (試行の一覧に出る回数。最低 1 回)
        // 自動調整の目安 (目安の画質との差 dB、−10〜+10): 最低限 = すべての色違いがこれ以上、目標 = 1 つ以上の色違いがこれ以上。
        // 両方を満たした設定の中で一番小さいものを選ぶ。最初の設定 (最適加工・RDO・拡大記録の基準) も、高い方の値で画質寄り・容量寄りにする
        public float autoTuneMinDb = -1f;
        public float autoTuneGoalDb = 0f;
        // 画質と容量の交換比 (0〜4、既定 1。0 = 使わない): 最低限を満たした試行から 1 つ選ぶ基準。「画質 1 % あたり容量 N % まで増えてよい」。
        // 画質 1 % = 目安の方式 (元画像をそのまま ASTC) で容量を 1 % 増やしたときに上がる画質。目安の形式と 1 段細かい形式の画質・容量から求めるので、
        // 画質の測り方・画像・色違いの数によらず同じ意味になる。画質は色違いの平均 (目安との差)
        public float autoTuneTradeoff = 1f;
        // 判定精度 (0〜100、既定 100): 作るときの「判定のための作り」を速くする。低いほど判定を誤ることが増える (書き出す内容の圧縮品質は変えない)。
        // 拡大記録を描き戻した誤差で選ぶときの 1 回目 (崩れを見るためだけに作る) を速く作る: 100 未満で ASTC の圧縮品質を下げ、
        // 50 未満でパレットとインデックスの見直しも省く。自動調整では使わない (試行ごとに自動調整が決める)
        public int precision = 100;
        /// <summary>判定のために作るときの ASTC の圧縮品質 (判定精度 100 なら通常の圧縮品質。50 以下でないと速くならない)。</summary>
        public int JudgeCompressionQuality(int prec) => prec >= 100 ? compressionQuality : System.Math.Min(compressionQuality, Mathf.RoundToInt(Mathf.Lerp(30f, 50f, Mathf.Clamp01(prec / 50f))));
        /// <summary>画質を作業用の画像 (縮小した画像) と比べる (自動調整の半分の大きさの試行用。保存しない)。</summary>
        [System.NonSerialized] internal bool measureAtWorkScale;
        /// <summary>目安の形式と 1 段違う形式でも目安を測る (自動調整の画質と容量の交換比に使う。保存しない)。</summary>
        [System.NonSerialized] internal bool measureReferenceSlope;
        /// <summary>カラーシフトが中で使う (保存しない): 縮小した絵 (縮小する代わりに使う) と、対称線を探す範囲 (左下からの大きさ。0 = 全体)。</summary>
        [System.NonSerialized] internal Color32[] presetSmall;
        [System.NonSerialized] internal int presetSmallW, presetSmallH, mirrorAreaW, mirrorAreaH;
        /// <summary>カラーシフトの専用のブロックの範囲 (並べた絵の座標) と、それが始まる高さ。区間を格子で分けず、この範囲のままにする。</summary>
        [System.NonSerialized] internal RectInt[] ownPieces;
        [System.NonSerialized] internal int ownPiecesFrom, ownBlock;
        /// <summary>拡大記録で、崩れを確かめて作り直す 3 回目以降をしない。</summary>
        [System.NonSerialized] internal bool noRepair;
        // オリジナル維持度 (0〜100): 元の見た目を保つか、多少違ってもきれいなら許すか。動かすと RDO と共有の判定
        // (shareByLines・shareClumpTolerance・shareLooseness・mirrorFlipExceptDiff) をまとめて決める
        public int originalFidelity = 100;

        // ---- 基本
        public SVCFormat indexBlock = SVCFormat.ASTC_8x8;
        public int gridSize = 32;
        public SVCPaletteFormat paletteFormat = SVCPaletteFormat.ASTC_4x4; // パレットの圧縮 (自動調整がオンなら自動で決める)
        public bool cropToContent;
        // 色違いの位置ズレを調べ、1 枚目に合わせて (周りに透明な余白を足して) から使う
        public bool alignVariants = true;
        public int diceBlockSize = 16;      // ダイシングの帯の高さ (目安)。0 = 自動 (容量が一番小さいもの)、-1 = 詰めない
        public int gridSearch = 10; // ブロックの境目探索品質 (0 = 調べない〜100 = 丁寧に)。期待できる候補から効率よく調べる
        /// <summary>ブロックの境目探索品質の内部の値 (0〜0.5。gridSearch / 200)。</summary>
        public float GridSearchQ => Mathf.Clamp(gridSearch, 0, 100) / 200f;
        public bool reuseBlocks = true;       // 類似ブロックを共有する (同じ絵のブロックを、複製・反転・回転して使う。インデックスが小さくなる)
        // 共有の許容誤差 (目立ち度の上限、ΔE 0〜30): 共有して描かれる絵と本当の絵の差が、どの色違いのどの画素でもこれ以下なら共有する
        // (目立ち度 = 見た目の色の差。1 画素の位置ずれは一部だけ数え、輪郭・模様の所 (まわりとの差が大きい所) は割り引く)
        public float shareDeltaE = 3f;
        /// <summary>共有の全体の誤差 (乗算済み RGBA の RMS) の上限。目立ち度の上限から決める (ΔE 15 で 7.5 %)。</summary>
        public float ReuseTolRms => Mathf.Clamp(shareDeltaE * 0.005f, 0f, 0.15f);
        public float noiseTolerance = 0.5f; // ノイズ許容度 (0〜1): 共有・反転の判定で、1 画素のずれ・孤立した点の誤差を無視する度合い
        public bool shiftShare = true; // 対称な相手と比べるとき、共有元を横に 1 画素ずらしたものも試す
        // 線対称の許容度 (目立ち度の上限、ΔE 0〜50。0 で使わない): 反転して重ねた差の目立ち度がこれ以上の画素の塊 (差のマップの白い所) に
        // かからないブロックを、対称な位置で共有する (左右・上下)
        public float mirrorDeltaE = 10f;
        // 線対称は共有を前提とする: 反対側と違う塊 (差のマップの白い所) とそのまわり以外は、後の側を最初の側の反転そのものにする (多くのブロックを共有できる)
        public bool mirrorFlipExceptDiff;
        // 塊のまわりのなじませ幅 (0〜16 px。常に使う): 線対称は共有を前提とするとき、塊から何画素かけて元の絵から反転した絵へ移るか。
        // 共有したブロックとのつなぎ目も、この幅でとなりのブロックへなじませる (0 でなじませない)
        public int mirrorBlendWidth = 4;
        // 単純な所 (縮小して引き伸ばしても変わらない所) を、縮小して記録する (描くときにバイリニアで引き伸ばす)。ダイシングするときだけ
        public bool shrinkSimpleAreas = true;
        // 縮小記録の許容色変化量 (ΔE、0〜25): その向きのとなりの画素との色の差がこれ以下で、引き伸ばしたときにどの画素もこれ以上
        // 変わらない (ΔE。不透明度の差は × 100 で合わせる) 一番低い解像度にする
        public float shrinkDeltaE = 2f;
        // 縮小記録の情報量の上限 (0〜10): 縮める向きの色の変化が、16 画素あたりこの ΔE を超える所 (グラデーションなど) は縮小しない。10 = 見ない
        public float shrinkMaxInfo = 4f;
        public const float ShrinkInfoOff = 10f;
        // 複雑な箇所を拡大記録: 拡大なしで一度作って描き戻し、誤差の減り ÷ 増える容量が大きいブロックを高い解像度で
        // インデックスに入れて作り直す (圧縮のノイズが目立たなくなる。2 回作る)。描き戻すと縮小記録の許容色変化量を超えた縮小の所は、
        // 作り直すときに通常の記録にする
        public bool magnifyComplexAreas = true;
        public SVCMagnifyMode magnifyMode = SVCMagnifyMode.Block; // 拡大記録の倍率の決め方
        const float BlockFitMin = 1.2f;
        public float magnifyLambda = 0.02f; // 拡大記録の基準 (0.01〜0.2): 誤差の減り ÷ 増える容量がこれ以上のブロックを拡大する。小さいほど拡大する
        // 繊細な模様の拡大記録 (0〜100、0 = しない): 織り目・斜線などの細かい模様と判定したブロックを、上の基準に関係なく拡大する。大きいほど薄い模様も拡大する
        public int magnifyPattern = 50;
        // 元画像を waifu2x で 2 倍に拡大した絵を参考にする度合い (0〜100、0 = 使わない): テクセルを拡大した絵にも合わせ (拡大記録はこの度合い、通常・縮小記録は半分)、
        // FSR 1 とバイリニアの使い分けの手本にもする。大きいほど拡大表示がくっきりし、等倍は元画像からわずかに離れる
        public int upscaleHint = 50;
        // 解像度が違うブロックの境目で、解像度が高い側をなめらかにぼかしてなじませる度合い (0〜1。ぼかす幅 = 度合い × ブロックの大きさ)
        public float seamBlend = 1f;
        // ---- 画像の最適加工: ASTC・ブロックの共有で扱いやすいように、元画像を少しだけ描き直す (最初に行う)。処理ごとに強さを決める。
        // 色の差はどれも ΔE (CIE76)。0.108 までの「最適加工度」から読み替えた値は SetOptimize (SpriteVariantBuildSettings.Optimize.cs)
        public bool optimizeEnabled = true;     // 最適加工を行う (false なら、下の 7 項目の値は残したまま使わない)
        public float optimizeSmoothDeltaE = 4f;  // 似た色をならす: となりの画素との差がこのくらいまでなら混ぜる (0 = しない)
        public float optimizeFlatDeltaE = 0.5f;  // 平らな所のノイズを消す: 平面からのずれがこれ未満の画素を平面に合わせ、平らな所を 1 色にする (0 = しない)
        public float optimizeMirrorDeltaE = 2f;  // 左右 (上下) の色をそろえる: 対称な位置の画素との差がこれ以下なら、両方を平均の色にする (0 = しない)
        public float optimizeStrayDeltaE = 80f;  // 浮いた点を消す: まわりのどの色ともこれより離れた 1 画素の点を、まわりの色で塗る (100 = しない)
        public int optimizeRedrawPixels = 3;     // 縮小・共有のための描き直し: 外れているのが 16 × 16 画素あたりこの数までのブロックを描き直して通す (0 = しない)
        public float optimizeSpotDeltaE = 8f;    // 共有でできる点を薄める: 共有元と共有先の差がこれ以上の点を、中間の色にする (10 = しない)
        public float optimizeSeamDeltaE = 8f;    // 共有の境目をなじませる: 境目の色のずれがこれ以上なら、となりへ広げてなじませる (10 = しない)
        // RDO (レート歪み最適化。ΔE 0〜10): インデックスの ASTC のブロックを、前にある似たブロックと同じバイト列に置き換えて LZ4 で縮みやすくする。
        // 置き換えで増える誤差 (ブロックの中の ΔE の二乗平均平方根) がこれ以下のときだけ置き換える
        public float rdoDeltaE = 1f;
        // 配布時の容量の目標 (目安に対する %。0 = 決めない): 色違いなしのセットで、配布時 (LZ4 圧縮後) の大きさがこれに収まるまで、RDO を強めて作る。
        // RDO は rdoDeltaE より弱くはせず、SizeTargetMaxRdo で止める (それより強いと、四角い崩れが目立つ)
        public int sizeTarget = 0;
        internal const float SizeTargetMaxRdo = 2f;
        // 単色とみなす色の差 (ΔE、0 = しない): インデックスの ASTC のブロックのうち、全色違いで描いた色がブロックの中のある画素の色から
        // どれもこの差以内なら、そのブロックを単色 (void-extent) にする。同じ色の単色ブロックはバイト列も同じなので LZ4 で縮む
        public float uniformBlockDeltaE = 1f;
        // 1 セットに複数の Sprite を入れるとき: 画像の名前を組 (色違い。(?<group>…)) とサブアセット ((?<sub>…)) に分ける正規表現。空なら単体の画像 (SubAssets)
        public string subAssetPattern = "";
        public bool lz4AwareCost = true; // 縮小・共有などの損得を、LZ4 (AssetBundle) で圧縮したあとの大きさで判断する
        public bool noPadding;  // 区間のまわりののりしろ (1px) を使わない。補間しない (Point) 向け。バイリニアでは区間の境目でとなりの色を少し拾う
        public bool noVariants;        // 単純描画 (パレット不使用。色違いが 1 つのときだけ効く。PlainDrawing): パレットを使わず素直に描く
        // ---- 色違いの持ち方。カラーシフト (朝・昼・夜、季節違いなど。不透明な絵が 2 枚以上のとき) は、パレットの代わりに、基準の 1 枚 + 色の変化の粗い地図 + 絵ごとの専用のブロックで描く
        public SVCColorMethod colorMethod = SVCColorMethod.Auto;
        public bool sharedBackground;      // 0.102 までの設定 (true = カラーシフト)。colorMethod が自動判定のときだけ見る
        /// <summary>指定されている持ち方 (0.102 までの設定も合わせたもの)。</summary>
        internal SVCColorMethod EffectiveMethod => colorMethod == SVCColorMethod.Auto && sharedBackground ? SVCColorMethod.Shift : colorMethod;
        internal bool AsksShift => EffectiveMethod == SVCColorMethod.Shift;
        // ビルド中だけ使う: 自動判定の結果 (ColorMethod.Resolve が決める) と、自動でカラーシフトにしたときに変えた項目の元の値
        [NonSerialized] internal bool? useShift, askedMagnify;
        // ビルド中だけ使う: 手直しの own (色違い特有にする所) を、作業用の画像の座標のブロックの指定に直したもの
        [NonSerialized] internal List<SVCBlockEdit> ownEdits;
        [NonSerialized] internal float[] askedOptimize;
        [NonSerialized] internal bool askedPlain; // 単純描画がオンだが、使えないのでオフとして作っている (PlainDrawing)
        public int sharedTolerance = 5;    // 目立ち度 (FLIP、%) がこれを超えるブロックは、その絵の専用にする。小さいほどきれいで大きい
        // カラーシフトの中間の見た目の許容誤差 (sharedTolerance に対する割合、%。0 = 使わない)。許容誤差を超えたブロックでも、
        // 基準の絵を色違いの中間の見た目に描き換えて、全部の色違いがこの差に収まるなら、専用にしない
        public int sharedMiddle = 140;
        public float sharedMapCell;         // カラーシフト区画の点の間隔 (画素)。0 = 自動 (全体が一番小さくなる間隔を絵ごとに探す)
        internal const float DefaultMapCell = 14f; // 自動のときに探し始める間隔 (探さないときは、この間隔で作る)
        /// <summary>カラーシフト区画の間隔。自動なら標準の間隔。</summary>
        internal float MapCell => sharedMapCell > 0 ? Mathf.Clamp(sharedMapCell, 4, 64) : DefaultMapCell;
        public SVCMapFormat sharedMapFormat = SVCMapFormat.Auto; // カラーシフト区画の圧縮
        public int compressionQuality = 100;

        // ---- 描画用の Sprite・テクスチャ (画像のインポート設定に相当)
        public SVCFilter filterMode = SVCFilter.Bilinear; // Point なら補間せずに画素をそのまま描く (ドット絵向け)
        /// <summary>知らない値をバイリニアに直す (読み込んだ設定用)。</summary>
        public void FixFilter() { if (filterMode != SVCFilter.Point && filterMode != SVCFilter.Easu) filterMode = SVCFilter.Bilinear; }
        /// <summary>FSR 1 (EASU) を使う所の決め方。</summary>
        public SVCEasuUse easuUse = SVCEasuUse.Auto;
        /// <summary>FSR 1 で描く所の上限 (1 画面画素あたりのテクセル数)。シェーダー・描き戻しの計算に渡す値。3 以上に縮小する所は 1 テクセルだけ読む。</summary>
        public float EasuScale => easuUse == SVCEasuUse.Always ? 3f : easuUse == SVCEasuUse.UpToScale ? Mathf.Clamp(easuMaxScale, 0.1f, 1f) : 0.99f;
        /// <summary>拡大記録の所を、FSR 1 ではなくバイリニアで描く前提で作るか (等倍で描くとバイリニアになる決め方)。</summary>
        public bool MagnifiedIsBilinear => filterMode == SVCFilter.Bilinear || filterMode == SVCFilter.Easu && (easuUse == SVCEasuUse.Auto || easuUse == SVCEasuUse.NotMagnified);
        /// <summary>「一定以下の倍率で使う」のとき、FSR 1 で描く所: 1 画面画素あたりのテクセル数 (縦横の大きい方) がこれ以下 (0.1〜1)。1 なら等倍の所も (拡大記録の所以外)。</summary>
        public float easuMaxScale = 0.99f;
        // 画面全体が FSR 1 で拡大されるカメラ (URP の Render Scale が 1 未満) では、画像側の FSR 1 を使わない (描くときだけの設定)
        public bool leaveFsrToScreen;
        public bool snapPaletteCoords = true;     // パレットを読む位置を整数 (マスの中心) に丸める (オフ: インデックスの値どおりにマスの間も混ぜる)
        /// <summary>
        /// 縮小記録・拡大記録が使える。補間のしかたによらず使える (ポイントでは、拡大記録した所は細かい画素のまま、
        /// 縮小記録した所は粗い画素で描かれる)。画質の計測はその補間のしかたで行う。
        /// </summary>
        public bool AllowsScaledAreas => true;
        /// <summary>シェーダーに渡すフラグ (_IndexParams.w。SpriteVariantCompressor.hlsl の SVC_FLAG_*)。</summary>
        public int ShaderFlags => (snapPaletteCoords ? 1 : 0) | (leaveFsrToScreen && filterMode == SVCFilter.Easu ? 2 : 0);
        public float pixelsPerUnit;    // 0 = 先頭の元画像の Sprite と同じ
        // 縮小率 (0.1〜1): 元画像をこの大きさに縮小してから作る。表示の大きさは変わらないよう Pixels Per Unit も同じ割合で小さくする
        public float downscale = 1f;
        public SVCDownscale downscaleMethod = SVCDownscale.Fit;
        // 輪郭のギザギザをならす強さ (0〜100、0 = しない): 縮小する前の元画像を、線に沿ってならす (AntiAlias)。FSR 1 は、階段状の輪郭をそのまま強めるため
        public int sourceAntialias;
        /// <summary>縮小したときの元の解像度に当たる拡大記録の倍率 (1 / 縮小率。縮小しないなら 0)。</summary>
        public float OriginalMagnifyFactor => downscale < 0.999f ? 1f / Mathf.Max(0.1f, downscale) : 0f;
        /// <summary>拡大記録の倍率の決め方 (ブロック基準・容量優先のどちらでもない値は、ブロック基準として読む)。</summary>
        public SVCMagnifyMode MagnifyMode => magnifyMode == SVCMagnifyMode.Size ? SVCMagnifyMode.Size : SVCMagnifyMode.Block;

        /// <summary>ダイシングの大きさ・インデックスの形式から決めた、実際に使う拡大記録の倍率 (block = ブロックの実際の一辺)。</summary>
        public float MagnifyFactorFor(int block)
        {
            var mode = MagnifyMode;
            if (block <= 0) return 1.5f;
            // 元の解像度 (縮小しないなら 1 倍) が入るテクセルの数
            int orig = Mathf.CeilToInt(block * Mathf.Max(1f, OriginalMagnifyFactor) - 1e-3f);
            if (mode == SVCMagnifyMode.Size && orig > block) return (float)orig / block;
            // のりしろ込みで圧縮のブロックの倍数になる数のうち、元の解像度が入り、1.2 倍以上で一番小さいもの
            // (それより大きくしても、増える容量のわりに画質はほとんど上がらない)
            int fb = Math.Max(1, SVCFormats.Block(indexBlock)), pad = Padding;
            int texels = Math.Max(orig, Mathf.CeilToInt(block * BlockFitMin - 1e-3f));
            return (float)((texels + pad + fb - 1) / fb * fb - pad) / block;
        }

        /// <summary>
        /// 区間の上下左右ののりしろの合計 (px)。FSR 1 は 2 画素先まで読むので、色違いなしなら 2 px ずつ (1 px だと区間の境目に細い筋が出る)、それ以外は 1 px ずつ
        /// (色違いありは区間が細かく、2 px にすると容量が 1 割近く増えるので 1 px のまま)。
        /// 追加の色違いは、ベースの区間をそのまま使うので関係しない。
        /// </summary>
        public int Padding => noPadding ? 0 : filterMode == SVCFilter.Easu && noVariants && !HasBase && WidePad ? 4 : 2;
        internal static bool WidePad = true;

        /// <summary>補間のしかたごとの既定値: 縮小記録の許容色変化量 (ポイントは粗い画素がそのまま見えるので厳しく)。</summary>
        public static float DefaultShrinkDeltaE(SVCFilter f) => f == SVCFilter.Point ? 1f : 2f;
        /// <summary>補間のしかたごとの既定値: 縮小のしかた (ポイントは引き伸ばすときに混ざらないので、強調すると縁が見える)。</summary>
        public static SVCDownscale DefaultDownscaleMethod(SVCFilter f) => f == SVCFilter.Point ? SVCDownscale.Nearest : SVCDownscale.Fit;
        /// <summary>補間のしかたごとの既定値: のりしろを用いない (ポイントならとなりの区間の色を拾わないので不要)。</summary>
        public static bool DefaultNoPadding(SVCFilter f) => f == SVCFilter.Point;

        /// <summary>補間のしかたを変えたとき: 既定値のままの項目を、新しい補間のしかたの既定値にする。</summary>
        public void ApplyFilterDefaults(SVCFilter from, SVCFilter to)
        {
            if (Mathf.Approximately(shrinkDeltaE, DefaultShrinkDeltaE(from))) shrinkDeltaE = DefaultShrinkDeltaE(to);
            if (noPadding == DefaultNoPadding(from)) noPadding = DefaultNoPadding(to);
            if (downscaleMethod == DefaultDownscaleMethod(from)) downscaleMethod = DefaultDownscaleMethod(to);
        }

        /// <summary>のりしろの設定が補間のしかたと合っていない (ポイントなのに用いる / 補間するのに用いない)。</summary>
        public bool PaddingMismatch => noPadding != DefaultNoPadding(filterMode);
        public SVCPivot pivot = SVCPivot.Source;
        public Vector2 customPivot = new Vector2(0.5f, 0.5f); // 元画像の範囲での位置 (0〜1)
        public bool generatePhysicsShape;
        public SVCMeshType meshType = SVCMeshType.Tight;

        // ---- 色違いごとのブロック: 色違いごとに大きく違う所 (表情差分など) は、その色違い専用のインデックスのブロックを持つ
        // (ダイシングするとき。常に有効)。下は「違う所」を見つけるときの設定
        public float differenceThreshold = 0.3f;
        public int differenceMinPixels = 8;
        public int differenceDilate = 2;
        // 同一箇所の許容誤差 (目立ち度の上限、ΔE 0〜30): 色違いの同じ箇所の絵と、ほかの色違いから予測した色の差の目立ち度が、
        // どの画素でもこれ以下なら、色違いごとのブロックにしない
        public float sameSpotDeltaE = 5f;

        // ---- uGUI
        public bool generateUiMaterial;
        // 色違いごとの SpriteRenderer 用マテリアルを .svcset に作っておく。オフなら実行時に作る
        // (Renderer Shader User Value が SpriteRenderer で使える版では作らない)
        public bool variantMaterials;

        // Skinning Editor のメッシュ・ボーン・ウェイトを元画像から取り込む (元画像を先頭から見て、最初に見つかった 1 件)。
        // できる Sprite のメッシュ (ブロックの四角形で切ったもの) にウェイトとボーンを入れるので、元画像用の SpriteSkin でそのまま動く
        public bool useSkinning;

        // ---- 品質レポート
        public bool measureQuality = true;
        public bool measureBaseline = true;
        public SVCFormat baselineBlock = SVCFormat.ASTC_8x8;
        // 画質の測り方 (品質レポート・自動調整の判定・パレットの圧縮の選び方に使う)。既定 FLIP
        public SVCMetric qualityMetric = SVCMetric.Flip;

        // ---- 速度
        public bool useGpu = true;

        // ---- 細かい調整 (通常は変更不要)
        // ---- 共有の判定 (オリジナル維持度でまとめて決まる)
        public bool shareByLines;            // 線の途切れ・まとまった差だけで判定する (細かな差・陰影の違いは見ない)
        public float shareClumpTolerance;    // まとまった差の許容度 (0〜1): 大きいほど、差の塊を大きく・濃くまで許す
        public float shareLooseness;         // ずれ・陰影の緩さ (0〜1): 全体の誤差・面のずれの上限を最大 2 倍まで緩める

        /// <summary>オリジナル維持度から共有の判定の項目を決める (100 = 元の見た目を保つ、0 = 多少違ってもきれいなら許す)。</summary>
        public void ApplyOriginalFidelity()
        {
            float t = 1f - Mathf.Clamp(originalFidelity, 0, 100) / 100f;
            shareByLines = t > 0;
            shareClumpTolerance = t;
            shareLooseness = t;
            mirrorFlipExceptDiff = t >= 0.5f;
            // 多少違ってもよいなら、RDO (LZ4 向け) も強める (100 で既定の ΔE 1、50 で 1.5、0 で 2)
            rdoDeltaE = DefaultRdo + FidelityRdo;
        }

        internal const float DefaultRdo = 1f;
        /// <summary>オリジナル維持度を下げた分だけ RDO に足す ΔE (維持度 100 で 0、0 で 1)。</summary>
        public float FidelityRdo => (100 - Mathf.Clamp(originalFidelity, 0, 100)) / 100f;
        public float smoothness = 1e-4f;
        public int smoothIterations = 30;
        public int paletteRefinePasses = 1;
        public float somContrastWeight = 32f;
        public float somBlendSamples = 0.5f;
        public int somIterations = 50;
        public int somSamples = 40000;
        public float somFinalSigma = 0.6f;
        public float paletteSmoothness = 1e-3f;
        public int seed = 1;
        public int seedTries = 3; // 学習の種を最大いくつ試して、一番良いものを使うか (1〜8。1 = seed だけ。最初の 2 つがほとんど同じなら 2 つで終わる)


        public static readonly int[] DiceBlockChoices = { 16, 24, 32, 48, 64, 96, 128 };

        // ---- ブロックごとの指定 (エージェント用 API で編集。後の指定ほど優先)
        public List<SVCBlockEdit> blockEdits = new List<SVCBlockEdit>();

        // ---- 元画像の手直し (エージェント用 API で編集。汚れを消す・ジャギーを整えるなど。読み込んだ直後に、書いた順に当てる)
        public List<SVCRetouch> retouch = new List<SVCRetouch>();
        public bool aiRetouch; // インスペクタの「ビルド」の前に、AI に絵を見せて手直しを決めさせる (AiRetouch)
        public string aiRetouchKey = ""; // 最後に AI が見た絵 (同じなら頼み直さない)

        public SpriteVariantBuildSettings Clone()
        {
            var c = (SpriteVariantBuildSettings)MemberwiseClone();
            c.lockedFields = lockedFields != null ? new List<string>(lockedFields) : new List<string>();
            c.autoBounds = autoBounds?.Select(b => new SVCAutoBound { field = b.field, upper = b.upper, value = b.value }).ToList() ?? new List<SVCAutoBound>();
            c.blockEdits = blockEdits?.Select(e => e.Clone()).ToList() ?? new List<SVCBlockEdit>();
            c.retouch = retouch?.Select(e => e.Clone()).ToList() ?? new List<SVCRetouch>();
            return c;
        }
    }
}
