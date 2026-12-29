using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 設定の自動調整。「目安の画質 (元画像をそのまま ASTC にしたもの) を、すべての色違いで少し上回る」ことを目標に、
    /// 画像の特徴から最初の設定を決め、実際にビルドして色違いごとの画質 (PSNR) を比べながら設定を見直す。
    ///
    /// 流れ (試行時間の中で、次の 1 回が収まるかぎり試す):
    /// 1. 画像の特徴 (色の種類・明るさ / 彩度 / 色相のばらつき・グラデーションの多さ・写真らしさ) から、パレット・学習・
    ///    共有 / 縮小の許容誤差・画像の最適加工・拡大記録の基準まで決め (共有の判定はオリジナル維持度から)、
    ///    インデックスを目安と同じブロックの大きさにして 1 回目をビルド。
    /// 2. 2 回目以降も目安と同じブロックの大きさのまま、特徴に合った見直し (見直し回数・パレットの大きさ・
    ///    乱数の種・学習の仕上げの細かさ など) を 1 つずつ試し、一番悪い色違いが良くなったものを残す。
    /// 3. 最後の 1 回: 一番悪い色違いが目標に届かず、目安より 0.5 dB 以内の不足ならパレットを大きくし、それより悪ければ
    ///    インデックスを 1 段高画質なブロックにする。目標を満たしていれば、容量の減る見直し (許容誤差・最適加工を上げる) を試す。
    /// 目標を満たしたものの中で一番小さいもの、満たすものが無ければ一番悪い色違いが一番良いものを採用する。
    ///
    /// カラーシフトのセットでは、パレットの代わりに、並べ方・RDO・専用のブロックにする許容誤差を見直す (ShiftTweaks)。
    ///
    /// 外部のエディタ拡張からも使える:
    /// <code>
    /// var s = new SpriteVariantBuildSettings { autoTune = true, autoTuneMinutes = 0.5f };
    /// var r = SpriteVariantAutoTuner.Tune(textures, s);          // 最適な設定だけ欲しいとき
    /// SpriteVariantBuilder.Build(BuildRequest.Create(textures, "Assets/Out", "Jacket", s)); // ビルドまで (自動調整される)
    /// </code>
    /// メインスレッドから呼ぶこと。途中結果はキャッシュ (<see cref="BuildCache"/>) される。
    /// </summary>
    public static class SpriteVariantAutoTuner
    {
        /// <summary>試行時間の中でも、これより多くは試さない。</summary>
        public const int MaxTrials = 40;
        /// <summary>目安と 1 段違う形式を測れなかったときの、画質 1 dB あたりの容量の倍率 (自然対数。ASTC 8x8 → 6x6 で約 1 dB・1.78 倍)。</summary>
        const float DefaultRefSlope = 0.58f;

        public sealed class Trial
        {
            public int number;
            public string label;
            public string reason;
            public SpriteVariantBuildSettings settings;
            public long bytes;
            public float psnr;
            public float worstDiff;  // 目安との差が一番小さい (悪い) 色違いの差 (dB)
            public float bestDiff;   // 目安との差が一番大きい (良い) 色違いの差 (dB)
            public float meanDiff;
            public float spots;      // 小さくても目立つ点 (色の差が 25 % を超える画素) の割合。一番多い色違い
            public float bands;      // なめらかな所の境目の線の割合 (Quality.BandRatio)。一番多い色違い
            public float seconds;
            public bool best;
            /// <summary>比べない試行 (半分の大きさで傾向を見たもの・精度 100 で補正に使ったもの)。</summary>
            public bool aside;
            /// <summary>速い試行 (ASTC の圧縮品質を下げた) で作った: 書き出すには作り直す。</summary>
            public bool fastRun;
            /// <summary>目立つ点の上限 (目安の点の多さから)。</summary>
            public float spotLimit = SpotLimit;
            /// <summary>なめらかな所の境目の線の上限 (目安の多さから)。</summary>
            public float bandLimit = BandLimit;
            // 精度 100 で補正に作った試行だけ: 以後を精度 100 で試すときに 1 回目として使う
            internal SvcSetData data;
            internal string log;
        }

        /// <summary>自動調整で許す、小さくても目立つ点 (色の差が 25 % を超える画素) の割合 (1 万画素に 1 つ)。</summary>
        public const float SpotLimit = 1e-4f;

        /// <summary>
        /// 目立つ点の上限: 1 万画素に 1 つか、目安 (元画像をそのまま圧縮) にもある点の 1.5 倍の多い方。
        /// 目安でも点が出る絵 (硬い輪郭・細かい模様) で、点を減らすために容量を大きく払わないように。
        /// </summary>
        public static float SpotLimitFor(float baselineSpots) => Mathf.Max(SpotLimit, baselineSpots * 1.5f);

        /// <summary>自動調整で許す、なめらかな所の境目の線の割合 (なめらかな所の 0.3 %)。</summary>
        public const float BandLimit = 0.003f;

        /// <summary>境目の線の上限: 0.3 % か、目安 (元画像をそのまま圧縮) にもある分の 1.5 倍の多い方。</summary>
        public static float BandLimitFor(float baselineBands) => Mathf.Max(BandLimit, baselineBands * 1.5f);

        public sealed class TuneResult
        {
            /// <summary>一番良かった設定 (autoTune などの自動調整の項目はそのまま)。</summary>
            public SpriteVariantBuildSettings best;

            /// <summary>一番良かったビルドの中身 (そのまま .svcset に書ける)。</summary>
            public SvcSetData bestData;

            public string bestLog;
            /// <summary>最低限 (すべての色違い) と目標 (1 つ以上の色違い)。目安の画質との差 (dB)。</summary>
            public float minDb, goalDb;
            /// <summary>一番良かったのが速い試行: bestData は書き出す品質ではないので作り直す。</summary>
            public bool fast;
            /// <summary>自動調整が決めた判定精度 (最後に作るときの、拡大を選ぶ 1 回目に使う)。</summary>
            public int judgePrecision = 100;
            public List<Trial> trials = new List<Trial>();
            public Features features;

            /// <summary>試行の一覧 (レポート用の文字列)。</summary>
            /// <summary>自動調整が試行に使った判定精度。</summary>
            public int trialPrecision = 50;
            /// <summary>画質と容量の交換比 (0 = 使わない) と、画質 1 % にあたる dB (目安の方式で容量を 1 % 増やしたときに上がる画質)。</summary>
            public float tradeoff, percentDb;
            public string[] Summary() => new[] { FeatureLine(features, minDb, goalDb) }
                .Concat(tradeoff > 0 ? new[] { SVCLoc.T($"画質と容量の交換比 {tradeoff:0.##}: 最低限を満たした中から、画質 1 % (= 平均 {percentDb:0.000} dB。目安の方式で容量 1 % 分) あたり容量 {tradeoff:0.##} % まで増えてよいとして選ぶ",
                    $"Quality-size exchange {tradeoff:0.##}: among trials meeting the minimum, accept up to {tradeoff:0.##} % more size per 1 % of quality (= {percentDb:0.000} dB on average; what 1 % more size buys with the reference)") } : new string[0])
                .Concat(trials.Select(Describe))
                .Append(SVCLoc.T($"判定精度 (自動): 試行 {trialPrecision}・最後のビルド {judgePrecision}", $"Judging precision (auto): trials {trialPrecision}, final build {judgePrecision}")).ToArray();
        }

        /// <summary>画像の特徴 (最初の設定を決めるのに使う)。</summary>
        [Serializable]
        public sealed class Features
        {
            public int width, height, variants;
            public float opaqueRatio;      // 少しでも不透明な画素の割合
            public float gradientRatio;    // なめらかなグラデーション (明るさが少しずつ変わる) の画素の割合
            public float edgeRatio;        // 色違いで明暗が大きく違う境目の画素の割合
            public bool gentle;            // なだらかなグラデーションが大半の絵 (6 割以上)
            public int distinctColors;     // 色違いをまとめた色の種類数 (目安)
            public float lumStd;           // 明るさのばらつき (0〜1、全画素・全色違い)
            public float satMean;          // 彩度の平均 (0〜1)
            public float hueSpread;        // 色相のばらつき (0〜1、彩度のある画素の色相の円周上の広がり)
            public float variantLumStd;    // 同じ画素での色違いどうしの明るさの差 (平均)
            public float colorRichness;    // 色の豊かさ (上の値をまとめた 0〜1 の目安)
            public float mirrorScore;      // 線対称の一致度 (0〜1)
            public int mirrorAxis;         // 一番合う対称線 (1 = 縦, 2 = 横)
            public float mirrorLine;
        }

        static readonly int[] IndexBlockSizes = { 4, 5, 6, 8, 10, 12 };

        /// <summary>
        /// 目安との差 (dB) の、最低限・目標に対する余裕。0 以上なら、すべての色違いが最低限 (minDb) を、1 つ以上の色違いが目標 (goalDb) を満たしている。
        /// 足りなければ、足りない分 (大きい方) だけ負。
        /// </summary>
        public static float Margin(float worstDiff, float bestDiff, float minDb, float goalDb) => Mathf.Min(worstDiff - minDb, bestDiff - goalDb);

        /// <summary>最初の設定の画質寄りの度合い (0〜1。0.5 = 目安と同じくらい)。最低限・目標の高い方が 1 dB 上がるごとに 0.4 画質寄り。</summary>
        static float QualityLean(SpriteVariantBuildSettings s) => Mathf.Clamp01(0.5f + 0.4f * Mathf.Max(s.autoTuneMinDb, s.autoTuneGoalDb));

        /// <summary>
        /// 自動で決める項目を既定値に戻した設定 (それ以外の項目と、自動調整の設定はそのまま)。
        /// 自動調整がオンのときの「作り直しが必要か」の判定に使う。
        /// </summary>
        public static SpriteVariantBuildSettings Normalize(SpriteVariantBuildSettings s)
        {
            var r = s.Clone();
            CopyTuned(new SpriteVariantBuildSettings(), r);
            // オリジナル維持度は自動調整の設定 (使う人が決める)。共有の判定はそこから決まる
            r.originalFidelity = s.originalFidelity;
            r.ApplyOriginalFidelity();
            return SVCPresets.Keep(r, s); // 固定した項目は結果ではなく、使う人が決めた値
        }

        /// <summary>
        /// 色違いなしの絵の作り方: 縮小も拡大記録もせず、元の大きさのまま持つ。容量は RDO (と、透明な所があれば詰めること) で減らす。
        /// 透明な所のある絵 6 枚で、拡大記録ありと比べて配布サイズは 32〜48 % 小さく、画質は目安の −0.5〜+1.1 dB。
        /// 同じ配布サイズなら、縮小して一部を拡大記録するより細部が残る (縦長の背景で 1 dB 前後)。
        /// 縮小が勝るのは実行時のメモリだけなので、メモリを優先するときは縮小率を固定する。
        /// </summary>
        static void PlainDefaults(SpriteVariantBuildSettings s, bool opaque)
        {
            s.downscale = 1f;
            // 最適加工は共有・縮小のための加工。1 枚のまま持つなら容量は減らず、画質だけ下がる
            s.SetOptimize(0);
            // 拡大すると決めた所 (人・AI) があるなら、拡大記録は残す
            if ((s.blockEdits == null || s.blockEdits.Count == 0) && (s.retouch == null || !s.retouch.Any(r => r.tool == "magnify"))) s.magnifyComplexAreas = false;
            // 透明な所のある絵: 色をそのまま持つので、番号のときほど細かく詰めても得をしない。ブロックが大きいほど、のりしろと四角形が減る
            if (!opaque && !s.noPadding && s.diceBlockSize == 16) s.diceBlockSize = 32;
        }

        /// <summary>カラーシフトのセットの最初の設定: パレットの項目は使わない。拡大記録は、使うと決めてあるときだけ最後に作り直して足す。</summary>
        static void ShiftDefaults(SpriteVariantBuildSettings s)
        {
            var d = new SpriteVariantBuildSettings();
            s.SetOptimize(0);
            s.sharedTolerance = d.sharedTolerance;
            // 専用のブロックにするかの判定にも効くので、写真らしさで緩めない
            s.noiseTolerance = d.noiseTolerance;
        }

        /// <summary>カラーシフトのセットの見直し (forOk = 目標を満たしているときに容量を減らす方。それ以外は画質を上げる方)。
        /// 測った順 (不透明な背景 3 枚): RDO は画質がほとんど変わらずに縮み、許容誤差は大きく効く。並べ方の許容誤差はほとんど効かないので後。</summary>
        static List<(string reason, bool forOk, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)> ShiftTweaks(Func<SVCFormat, SVCFormat?> finer)
        {
            SpriteVariantBuildSettings With(SpriteVariantBuildSettings s, Action<SpriteVariantBuildSettings> a)
            {
                var r = s.Clone();
                a(r);
                return r;
            }

            return new List<(string reason, bool forOk, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)>
            {
                ("RDO ↑", true, s => s.rdoDeltaE >= PlainMaxRdo ? null : With(s, x => x.rdoDeltaE = Math.Min(PlainMaxRdo, s.rdoDeltaE + 0.4f))),
                ("own-block tolerance ↑", true, s => s.sharedTolerance >= 12 ? null : With(s, x => x.sharedTolerance = Math.Min(12, s.sharedTolerance + 3))),
                ("share tolerance ↑", true, s => !s.reuseBlocks || s.shareDeltaE >= 9f ? null : With(s, x => x.shareDeltaE = Mathf.Min(9f, s.shareDeltaE + 1.5f))),
                ("shrink tolerance ↑", true, s => !s.shrinkSimpleAreas || s.shrinkDeltaE >= 6f ? null : With(s, x => x.shrinkDeltaE = Mathf.Min(6f, s.shrinkDeltaE + 1f))),
                ("own-block tolerance ↓", false, s => s.sharedTolerance <= 2 ? null : With(s, x => x.sharedTolerance = Math.Max(2, s.sharedTolerance - 2))),
                ("finer index", false, s => finer(s.indexBlock) is SVCFormat f ? With(s, x => x.indexBlock = f) : null),
                ("shrink tolerance ↓", false, s => !s.shrinkSimpleAreas || s.shrinkDeltaE <= 1f ? null : With(s, x => x.shrinkDeltaE = Mathf.Max(1f, s.shrinkDeltaE - 1f))),
                ("RDO ↓", false, s => s.rdoDeltaE <= 0.1f ? null : With(s, x => x.rdoDeltaE = RoundRdo(s.rdoDeltaE / 2))),
                ("share tolerance ↓", false, s => !s.reuseBlocks || s.shareDeltaE <= 1f ? null : With(s, x => x.shareDeltaE = Mathf.Max(1f, s.shareDeltaE - 1f))),
            };
        }

        /// <summary>色違いなしで、目安より下がってよい画質 (dB)。</summary>
        const float PlainSlackDb = 0.5f;

        /// <summary>ほぼ全部が不透明とみなす割合。</summary>
        const float OpaquePicture = 0.98f;

        /// <summary>色違いなしの RDO を、画質を見ながら強める上限 (これより強いと崩れが目立つ)。</summary>
        const float PlainMaxRdo = SpriteVariantBuildSettings.SizeTargetMaxRdo;

        /// <summary>RDO を二分して探すときの細かさ (ΔE)。</summary>
        const float RdoStep = 0.05f;
        /// <summary>圧縮しないで持つときの、おすすめのパレットの大きさ。</summary>
        internal const int SmallGrid = 16;

        static float RoundRdo(float v) => (float)Math.Round(Math.Round(v / RdoStep) * RdoStep, 2);

        /// <summary>自動で決める項目だけを from から to へ写す。</summary>
        public static void CopyTuned(SpriteVariantBuildSettings from, SpriteVariantBuildSettings to)
        {
            to.indexBlock = from.indexBlock;
            to.gridSize = from.gridSize;
            to.paletteFormat = from.paletteFormat;
            to.downscaleMethod = from.downscaleMethod;
            to.compressionQuality = from.compressionQuality;
            to.differenceThreshold = from.differenceThreshold;
            to.differenceMinPixels = from.differenceMinPixels;
            to.differenceDilate = from.differenceDilate;
            to.smoothness = from.smoothness;
            to.smoothIterations = from.smoothIterations;
            to.paletteRefinePasses = from.paletteRefinePasses;
            to.somContrastWeight = from.somContrastWeight;
            to.somBlendSamples = from.somBlendSamples;
            to.somIterations = from.somIterations;
            to.somSamples = from.somSamples;
            to.somFinalSigma = from.somFinalSigma;
            to.paletteSmoothness = from.paletteSmoothness;
            to.seed = from.seed;
            // 並べ方 (画像の特徴から決め、容量・画質を見て見直す)
            to.noiseTolerance = from.noiseTolerance;
            to.OptimizeValues = from.OptimizeValues;
            to.rdoDeltaE = from.rdoDeltaE;
            to.noPadding = from.noPadding;
            to.shareDeltaE = from.shareDeltaE;
            to.shrinkDeltaE = from.shrinkDeltaE;
            to.magnifyLambda = from.magnifyLambda;
            if (to.useShift == true) to.sharedTolerance = from.sharedTolerance;
            // 共有の判定はオリジナル維持度から
            to.originalFidelity = from.originalFidelity;
            to.shareByLines = from.shareByLines;
            to.shareClumpTolerance = from.shareClumpTolerance;
            to.shareLooseness = from.shareLooseness;
            to.mirrorFlipExceptDiff = from.mirrorFlipExceptDiff;
        }

        /// <summary>画像を調べて特徴を返す。retouch = 元画像の手直し (ビルドと同じく、当てた画像を調べる)。</summary>
        public static Features Analyze(IList<Texture2D> sources, IList<SVCRetouch> retouch = null)
        {
            int K = sources.Count, W = 0, H = 0;
            var src = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                if (k == 0) { W = w; H = h; }
                else if (w != W || h != H) throw new InvalidOperationException(SVCLoc.T("画像サイズが一致しません", "Image sizes differ"));
                src[k] = Retouch.Apply(src[k], W, H, retouch, k);
            }

            float L(Color32 c) => (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) * c.a / (255f * 255f);
            int opaque = 0, grad = 0, edge = 0;
            double lsum = 0, lsq = 0, ssum = 0, hx = 0, hy = 0, hw = 0, vstd = 0;
            long ln = 0;
            var colors = new HashSet<ulong>();
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x;
                    bool any = false;
                    for (int k = 0; k < K && !any; k++) any = src[k][i].a > 0;
                    if (!any) continue;
                    opaque++;
                    float gmax = 0, lmin = 1, lmax = 0, emax = 0;
                    ulong ch = 1469598103934665603UL;
                    for (int k = 0; k < K; k++)
                    {
                        var px = src[k];
                        float l = L(px[i]);
                        float gx = (L(px[i + 1]) - L(px[i - 1])) * 0.5f, gy = (L(px[i + W]) - L(px[i - W])) * 0.5f;
                        float g = Mathf.Sqrt(gx * gx + gy * gy) * 255f;
                        gmax = Mathf.Max(gmax, g);
                        lmin = Mathf.Min(lmin, l);
                        lmax = Mathf.Max(lmax, l);
                        emax = Mathf.Max(emax, Mathf.Max(Mathf.Abs(L(px[i + 1]) - l), Mathf.Abs(L(px[i + W]) - l)));
                        var c = px[i];
                        ch = (ch ^ (ulong)((c.r >> 3) | (c.g >> 3) << 5 | (c.b >> 3) << 10 | (c.a >> 4) << 15)) * 1099511628211UL;
                    }

                    // 明るさ・彩度・色相のばらつき
                    float vm = 0, vq = 0;
                    for (int k = 0; k < K; k++)
                    {
                        var c = src[k][i];
                        if (c.a < 128) continue;
                        Color.RGBToHSV(c, out float hh, out float ss, out float vv);
                        float l = (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) / 255f;
                        lsum += l; lsq += l * l; ssum += ss; ln++;
                        vm += l; vq += l * l;
                        if (ss > 0.15f && vv > 0.15f)
                        {
                            hx += Math.Cos(hh * 2 * Math.PI) * ss;
                            hy += Math.Sin(hh * 2 * Math.PI) * ss;
                            hw += ss;
                        }
                    }

                    vm /= K;
                    vstd += Math.Sqrt(Math.Max(0, vq / K - vm * vm));
                    if (gmax >= 1f && gmax < 20f) grad++;
                    if (emax > 0.15f && lmax - lmin > 0.3f) edge++;
                    if (colors.Count < 200000) colors.Add(ch);
                }

            float lmean = ln > 0 ? (float)(lsum / ln) : 0;
            float lumStd = ln > 0 ? Mathf.Sqrt(Mathf.Max(0, (float)(lsq / ln) - lmean * lmean)) : 0;
            float satMean = ln > 0 ? (float)(ssum / ln) : 0;
            float hueSpread = hw > 0 ? 1f - Mathf.Sqrt((float)(hx * hx + hy * hy)) / (float)hw : 0; // 0 = 一色、1 = 全方向
            int distinct = colors.Count;
            int mirrorW = SubAssets.MirrorWidth(sources[0]); // サブアセットをまとめた画像では、対称なものを並べた左端の列だけで見る (ビルドと同じ)
            var mir = mirrorW > 0 && mirrorW < W ? MirrorDetector.Detect(src.Select(p => SpriteVariantBuilder.CropCorner(p, W, mirrorW, H)).ToArray(), mirrorW, H) : MirrorDetector.Detect(src, W, H);
            float richness = Mathf.Clamp01(0.35f * Mathf.InverseLerp(500, 60000, distinct) + 0.25f * Mathf.Clamp01(lumStd / 0.3f) +
                                           0.2f * hueSpread + 0.2f * Mathf.Clamp01(satMean / 0.6f));
            return new Features
            {
                lumStd = lumStd,
                satMean = satMean,
                hueSpread = hueSpread,
                variantLumStd = opaque > 0 ? (float)(vstd / opaque) : 0,
                colorRichness = richness,
                width = W,
                height = H,
                variants = K,
                opaqueRatio = opaque / (float)Math.Max(1, W * H),
                gradientRatio = grad / (float)Math.Max(1, opaque),
                edgeRatio = edge / (float)Math.Max(1, opaque),
                gentle = K > 1 && SpriteVariantBuilder.IsGentleImage(src, W, H, out _),
                distinctColors = colors.Count,
                mirrorScore = mir.score,
                mirrorAxis = (int)mir.axis,
                mirrorLine = mir.Line,
            };
        }

        static bool IsRich(Features f) => f.distinctColors >= 20000 || f.colorRichness >= 0.65f;
        static bool IsGradient(Features f) => f.gradientRatio >= 0.3f;
        static bool IsFlat(Features f) => f.distinctColors < 1000;

        /// <summary>
        /// 写真らしさ (0〜1): 色の種類が多く、なめらかなグラデーションが多いほど 1 (写真・厚塗り)。0 に近いのはイラスト・ベタ塗り。
        /// </summary>
        internal static float Photoness(Features f) =>
            Mathf.Clamp01(0.5f * Mathf.InverseLerp(2000, 60000, f.distinctColors) + 0.5f * Mathf.InverseLerp(0.1f, 0.5f, f.gradientRatio));

        /// <summary>縮小の許容色変化量 (ΔE): オリジナル維持度 100 で 1、50 で 2、0 で 3。グラデーションの多い絵は 0.5 厳しく (1 まで)。</summary>
        internal static float ShrinkFor(int fidelity, bool gradient) =>
            Mathf.Max(1f, Mathf.Round((3f - Mathf.Clamp(fidelity, 0, 100) / 50f - (gradient ? 0.5f : 0f)) * 10f) / 10f);

        /// <summary>
        /// 画像の特徴から最初の設定を決める (インデックスは目安と同じブロックの大きさ)。
        /// 値は、性質の違う画像 (少ない色のベタ塗り・グラデーション・明暗差の大きい色違い・模様違い・色の豊かなテクスチャ・
        /// 検証用の衣装) で画質と容量のつり合いがよいもの。
        /// </summary>
        public static SpriteVariantBuildSettings InitialGuess(Features f, SpriteVariantBuildSettings baseSettings)
        {
            var s = baseSettings.Clone();
            CopyTuned(new SpriteVariantBuildSettings(), s);
            s.indexBlock = baseSettings.baselineBlock;
            SVCPresets.Keep(s, baseSettings); // 固定した項目 (下の値の決め方にも使う)。最後にもう一度戻す
            // 色が豊かな画像だけ、パレットを大きくすると効く (それ以外は容量が増えるだけ)。色の少ないベタ塗りは 16 で足りる
            // (足りなければ見直しで大きくする)。その間の絵は、大きいパレットを粗く圧縮する (36・6x6) より、小さいパレットを細かく圧縮する
            // (28・4x4、1 色違いあたり約 200 バイト増) ほうが、グラデーションの帯が減り、測った 3 セットすべてで平均 1.0〜2.4 dB 良かった
            s.gridSize = IsRich(f) ? 48 : IsFlat(f) ? 16 : IsGradient(f) ? 32 : 28;
            // パレットの圧縮の出発点: ベタ塗りだけ粗く (グラデーションは、パレットの圧縮で境目の線が出やすい)。ビルドの中で、目標を満たす一番粗い形式を測って決める
            s.paletteFormat = IsFlat(f) && !IsRich(f) ? SVCPaletteFormat.ASTC_8x8 : SVCPaletteFormat.ASTC_4x4;
            // 色がとくに豊かでもベタ塗りでもない絵: 小さいパレットを圧縮せずに持ち、マスの間の色も使う。圧縮で色が別々の方向へずれないので、
            // 28・4x4 とほぼ同じ容量 (配布サイズ +1〜7 %) で、測った 6 セットすべてで 0.1〜4 dB 良く、グラデーションの段も減った
            if (!IsRich(f) && !IsFlat(f) && baseSettings.filterMode != SVCFilter.Point)
            {
                s.gridSize = SmallGrid;
                s.paletteFormat = SVCPaletteFormat.Uncompressed;
                s.snapPaletteCoords = false;
            }
            // 見直しを 2 回にすると、ほぼすべての画像で良くなる (ビルドは約 2 秒延びる)
            s.paletteRefinePasses = 2;
            // ベタ塗り・模様の多い画像は、マップをよくなめらかにすると少し良くなる
            s.smoothIterations = IsGradient(f) ? 30 : 60;

            // なだらかなグラデーションが大半の絵は、マスの間の色も使う (色や不透明度の段が見えにくい)。輪郭や模様の多い絵では
            // 圧縮の誤差に弱くなって 平均 0.1〜0.9 dB 下がるので、変えない
            if (f.gentle && s.gridSize <= 48) s.snapPaletteCoords = false;

            float ph = Photoness(f);
            // 学習の仕上げ: 写真調は色を細かく分ける (小さく)、イラスト調はパレットをなめらかに (大きく)。ベタ塗りは色が少ないので既定
            s.somFinalSigma = IsFlat(f) ? 0.6f : Mathf.Round(Mathf.Lerp(0.9f, 0.4f, ph) * 20f) / 20f;
            // ノイズ許容度・画像の最適加工: 写真調はノイズ・ディザが多いので強く、ベタ塗り・ドット絵は細部を残すため弱く
            bool point = baseSettings.filterMode == SVCFilter.Point;
            s.noiseTolerance = IsFlat(f) || point ? 0.3f : Mathf.Round(Mathf.Lerp(0.5f, 0.7f, ph) * 20f) / 20f;
            // 最低限・目標の高さで上下する: 目安より 1.25 dB 低い (容量寄り) で +15 %、1.25 dB 高い (画質寄り) で −15 %
            float bal = QualityLean(baseSettings);
            int opt0 = point ? 0 : IsFlat(f) ? 15 : Mathf.RoundToInt(Mathf.Lerp(25, 40, ph));
            s.SetOptimize(point ? 0 : Mathf.Clamp(opt0 + Mathf.RoundToInt((0.5f - bal) * 30f), 0, 70) / 100f);
            // 線対称でない絵には、対称な位置をそろえる処理は要らない
            if (f.mirrorScore < SpriteVariantBuilder.MinMirrorScore) s.optimizeMirrorDeltaE = 0;
            // RDO (LZ4 向け): 最低限・目標が目安と同じくらいで ΔE 1。画質寄りほど弱く (0 まで)、容量寄りほど強く (2 まで)
            float balRdo = SpriteVariantBuildSettings.DefaultRdo + (0.5f - bal) * 2f;
            // のりしろ: 補間しない (Point) なら用いない (となりの区間の色を拾わない)。バイリニアでは用いる
            s.noPadding = baseSettings.HasBase ? baseSettings.noPadding : point; // 追加の色違いはベースと同じ
            // のりしろを用いないときは、ダイシングの大きさを圧縮のブロックの倍数に (切り上げて使われるので、一番近い倍数に)
            int fbk = Math.Max(1, SVCFormats.Block(s.indexBlock));
            if (s.noPadding && s.diceBlockSize > 0 && s.diceBlockSize % fbk != 0)
                s.diceBlockSize = Math.Max(fbk, (int)Math.Round(s.diceBlockSize / (double)fbk) * fbk);
            // 共有の許容誤差: 写真調は細かな差が目立ちにくいので少し緩く
            s.shareDeltaE = Mathf.Round(Mathf.Lerp(3f, 4.5f, ph) * 2f) / 2f;
            // 縮小の許容色変化量: オリジナル維持度から。グラデーションが多いと縮小した所の段差 (バンディング) が目立つので厳しく
            // (ポイントは粗い画素がそのまま見えるので 1)
            s.shrinkDeltaE = point ? SpriteVariantBuildSettings.DefaultShrinkDeltaE(SVCFilter.Point) : ShrinkFor(baseSettings.originalFidelity, IsGradient(f));
            // 縮小のしかた (縮小率が 1 でも決めておく): ドット絵・ポイントは色を混ぜない、それ以外は復元に合わせて強調
            s.downscaleMethod = point || (f.distinctColors < 64 && f.gradientRatio < 0.1f) ? SVCDownscale.Nearest
                : SVCDownscale.Fit;
            // 拡大記録の基準: 写真調はどこも細かいので、拡大しすぎないよう厳しく。ベタ塗りは崩れた線だけ拡大されるよう緩く
            // さらに最低限・目標の高さで: 容量寄りで最大 2 倍、画質寄りで最大 1/2 倍
            float lam0 = IsFlat(f) ? 0.015f : Mathf.Lerp(0.02f, 0.03f, ph);
            s.magnifyLambda = Mathf.Max(0.01f, Mathf.Round(lam0 * Mathf.Pow(2f, (0.5f - bal) * 2f) * 1000f) / 1000f);
            // 共有の判定はオリジナル維持度から
            s.originalFidelity = baseSettings.originalFidelity;
            s.ApplyOriginalFidelity();
            // 線対称は共有を前提とする: 線対称の一致度 (%) がオリジナル維持度を超えたら使う (よく対称で、元の見た目をそれほど保たなくてよい絵)
            s.mirrorFlipExceptDiff = f != null && f.mirrorScore * 100f > s.originalFidelity;
            // RDO は目標の高さから決めた値に、オリジナル維持度を下げた分を足す
            s.rdoDeltaE = RoundRdo(balRdo + s.FidelityRdo);
            if (s.noVariants && f.variants == 1 && !s.HasBase) PlainDefaults(s, f.opaqueRatio >= OpaquePicture);
            if (s.useShift == true) ShiftDefaults(s);
            return SVCPresets.Keep(s, baseSettings);
        }

        /// <summary>
        /// 「画像の特徴から値を設定」: ビルドせずに、画像の特徴・最低限と目標の画質・オリジナル維持度から各種の値を決める
        /// (自動調整の最初の設定と同じ。前の結果からの微調整はしない)。自動調整はオフにして返す (決めた値でそのまま作れるように)。
        /// </summary>
        public static SpriteVariantBuildSettings Suggest(IList<Texture2D> sources, SpriteVariantBuildSettings current, out string message)
        {
            var f = Analyze(sources, current.retouch);
            var c = current.Clone();
            SVCPresets.Resolve(c);
            c = PlainDrawing.Resolve(ColorMethod.Resolve(c, sources.Select(UnityEditor.AssetDatabase.GetAssetPath).ToList()), sources.Count);
            var s = PlainDrawing.AsAsked(ColorMethod.AsAsked(InitialGuess(f, c)));
            s.autoTune = false;
            s.NormalizeOptimize();
            // パレットの大きさは、圧縮のブロックで無駄の出ない大きさにする
            if (c.keepFields == null || !c.keepFields.Contains(nameof(s.gridSize))) s.gridSize = SVCFormats.FitPalette(s.gridSize, s.paletteFormat);
            message = SVCLoc.T($"画像の特徴 (色 {f.distinctColors:N0} 種、色の豊かさ {f.colorRichness:F2}、グラデーション {f.gradientRatio:P0}、対称 {f.mirrorScore:P0})・最低限 {current.autoTuneMinDb:+0.0;-0.0} dB・目標 {current.autoTuneGoalDb:+0.0;-0.0} dB・維持度 {current.originalFidelity} から値を設定しました。",
                $"Set values from the image's features ({f.distinctColors:N0} colors, richness {f.colorRichness:F2}, gradients {f.gradientRatio:P0}, symmetry {f.mirrorScore:P0}), minimum {current.autoTuneMinDb:+0.0;-0.0} dB, goal {current.autoTuneGoalDb:+0.0;-0.0} dB and fidelity {current.originalFidelity}.");
            return s;
        }

        /// <summary>途中の試行で試す見直し (特徴によって順番を変える)。null を返したら飛ばす。</summary>
        static List<(string reason, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)> Moves(Features f, bool addOn)
        {
            var list = new List<(string, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)>();
            SpriteVariantBuildSettings With(SpriteVariantBuildSettings s, Action<SpriteVariantBuildSettings> a)
            {
                var r = s.Clone();
                a(r);
                return r;
            }

            if (addOn)
            {
                list.Add(("palette smoothness ↑", s => s.paletteSmoothness >= 1e-2f ? null : With(s, x => x.paletteSmoothness = 1e-2f)));
                list.Add(("difference threshold ↓", s => s.differenceThreshold <= 0.2f ? null : With(s, x => x.differenceThreshold = 0.2f)));
                list.Add(("palette smoothness ↓", s => s.paletteSmoothness <= 1e-5f ? null : With(s, x => x.paletteSmoothness = 1e-5f)));
                return list;
            }

            var seed = ("another random seed", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s => With(s, x => x.seed = s.seed + 1)));
            var refine = ("refinement passes ↑", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s =>
                s.paletteRefinePasses >= 3 ? null : With(s, x => x.paletteRefinePasses++)));
            var grid = ("palette size ↑", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s =>
                s.gridSize >= 64 ? null : With(s, x => x.gridSize += 16)));
            var sigmaFine = ("finer training finish", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s =>
                s.somFinalSigma <= 0.35f ? null : With(s, x => x.somFinalSigma = 0.3f)));
            var sigmaCoarse = ("coarser training finish", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s =>
                s.somFinalSigma >= 1.2f ? null : With(s, x => x.somFinalSigma = 1.2f)));
            var sharper = ("less map smoothing", (Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings>)(s =>
                s.smoothness <= 1e-6f ? null : With(s, x => x.smoothness = 1e-6f)));

            if (IsRich(f))
            {
                list.Add(grid);
                list.Add(refine);
                list.Add(sigmaFine);
                list.Add(seed);
            }
            else if (IsFlat(f))
            {
                // 色が少ない画像は、学習の乱数で結果が大きく変わる (±数 dB)。種を変えて当たりを探す
                list.Add(seed);
                list.Add(sigmaFine);
            }
            else if (IsGradient(f))
            {
                list.Add(sigmaFine);
                list.Add(grid);
                list.Add(seed);
            }
            else
            {
                // 明暗差の大きい色違い・模様のある画像: マップのなめらかさを弱める / 学習の仕上げを粗くすると良くなりやすい
                list.Add(sharper);
                list.Add(sigmaCoarse);
                list.Add(seed);
                list.Add(refine);
            }

            list.Add(("another random seed", s => With(s, x => x.seed = s.seed + 3)));
            return list;
        }

        /// <summary>色違い画像から最適な設定を探す (ファイルは書かない)。</summary>
        public static TuneResult Tune(IList<Texture2D> sources, SpriteVariantBuildSettings settings, IList<string> variantNames = null) =>
            Tune(sources, sources.Select(UnityEditor.AssetDatabase.GetAssetPath).ToList(), settings,
                variantNames ?? sources.Select(t => t.name).ToList());

        public static TuneResult Tune(IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings,
            IList<string> variantNames)
        {
            var result = new TuneResult();
            settings = PlainDrawing.Resolve(ColorMethod.Resolve(settings, sourcePaths), sources.Count);
            bool shift = SpriteVariantBuilder.UsesShared(settings, sources.Count);
            // 試行時間 (秒)。次の 1 回 (これまでの平均の時間) が収まるかぎり試す
            double budgetSec = Math.Max(0.05, settings.autoTuneMinutes) * 60;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            float minDb = Mathf.Clamp(settings.autoTuneMinDb, -10f, 10f), goalDb = Mathf.Clamp(settings.autoTuneGoalDb, -10f, 10f);
            int maxTrials = Math.Min(MaxTrials, Math.Max(1, settings.autoTuneTrials));
            // 画質と容量の交換比: refSlope = 目安の方式で、画質 1 dB あたり容量が何倍 (自然対数) になるか。最初の試行で、目安の形式と 1 段違う形式の目安から求める
            float tradeoff = Mathf.Clamp(settings.autoTuneTradeoff, 0f, 4f), refSlope = 0f;
            bool addOn = settings.HasBase;
            // パレットなし (色違いを作る予定がない) は目安と同じ形式で圧縮するので、目安と見分けにくい差 (0.5 dB) までなら良しとする。
            // 目安より良くと決めてある (0 より大きい) なら、そのまま従う
            bool plain = settings.noVariants && sources.Count == 1 && !addOn;
            if (plain)
            {
                if (minDb <= 0f) minDb = Mathf.Min(minDb, -PlainSlackDb);
                if (goalDb <= 0f) goalDb = Mathf.Min(goalDb, -PlainSlackDb);
                // 画質を目安とそろえ (絵によってばらつかないように)、その中で一番小さいものを選ぶ。交換比は使わない
                tradeoff = 0f;
            }

            result.minDb = minDb;
            result.goalDb = goalDb;
            result.tradeoff = tradeoff;
            result.percentDb = Mathf.Log(1.01f) / DefaultRefSlope;
            result.features = Analyze(sources, settings.retouch);
            var tried = new Dictionary<string, Trial>();
            Trial best = null;

            // 目標の画質に加え、小さくても目立つ点 (1 ドットの白い点など) が 1 万画素に 1 つ以下
            // (余裕 M: 最低限と目標を満たしていれば 0 以上。tg は半分の大きさの試行で目標をずらす分)
            float M(Trial t) => Margin(t.worstDiff, t.bestDiff, minDb, goalDb);
            // 交換比で選ぶときの値: 画質 (色違いの平均。目安の方式で容量に換算) × 交換比 − 容量 (どちらも自然対数)。大きいほど良い
            double Utility(Trial t) => tradeoff * (refSlope > 0 ? refSlope : DefaultRefSlope) * t.meanDiff - Math.Log(Math.Max(1, t.bytes));
            bool MinOk(Trial t, float tg) => t.worstDiff - minDb >= tg && t.spots <= t.spotLimit && t.bands <= t.bandLimit;
            bool Ok(Trial t) => OkFor(t, 0f);
            bool OkFor(Trial t, float tg) => M(t) >= tg && t.spots <= t.spotLimit && t.bands <= t.bandLimit;
            bool Better(Trial a, Trial b) => BetterFor(a, b, 0f);
            bool BetterFor(Trial a, Trial b, float tg)
            {
                bool Ok(Trial t) => OkFor(t, tg);
                if (b == null) return true;
                if (tradeoff > 0)
                {
                    // 交換比を使う: 最低限を満たしたものどうしは交換比で選ぶ (目標は見直しの向きだけに使う)
                    bool ma = MinOk(a, tg), mb = MinOk(b, tg);
                    if (ma && mb) return Utility(a) > Utility(b) + 1e-6 || (Math.Abs(Utility(a) - Utility(b)) <= 1e-6 && a.bytes < b.bytes);
                    if (ma != mb) return ma;
                }

                if (Ok(a) && Ok(b)) return a.bytes < b.bytes || (a.bytes == b.bytes && M(a) > M(b));
                if (Ok(a) != Ok(b)) return Ok(a);
                // どちらも満たさない: 目立つ点の多さを画質の差に換算 (目安を超えた 0.01 % ごとに −0.5 dB) して比べる。なめらかな所の境目の線は、上限を超えた 1 % ごとに −1 dB
                float Score(Trial t) => M(t) - Mathf.Max(0, t.spots - t.spotLimit) * 5000f - Mathf.Max(0, t.bands - t.bandLimit) * 100f;
                return Score(a) > Score(b) + 0.005f || (Mathf.Abs(Score(a) - Score(b)) <= 0.005f && a.bytes < b.bytes);
            }

            // 色違いなしの容量は配布時 (LZ4 圧縮後) の大きさで比べる: 縮小しないので、減らせるのは RDO で縮む分
            // カラーシフトも、RDO で縮む分が分かるように同じ
            long SizeOf(SpriteVariantReport r) => (plain || shift) && r.distTextureBytes > 0 ? r.distTextureBytes + r.distOtherBytes : r.TotalBytes;

            // 判定精度は自動調整が決める (設定の判定精度は使わない): 最初は 50 (ASTC の圧縮品質・境目探索・学習回数を下げた速い試行) で作り、
            // 同じ設定を精度 100 でも作ってずれを補正する。時間に余裕があれば (精度 100 で 8 回以上作れる) 以後は精度 100 で試す
            // 色違いなしは 1 回が速いので、はじめから 100 で試す (RDO の効きを正しく測るため)
            // カラーシフトは、速い試行でも計画 (地図と専用のブロック) の時間が減らないので、はじめから 100
            int prec = plain || shift ? 100 : 50;
            bool fast = !plain && !shift;
            float pf = prec / 100f;
            // 速い試行の補正 (最初の設定を精度 100 でも作って求める): 目安との差に足す dB・容量に掛ける割合
            float diffOffset = 0f, byteScale = 1f, spotOffset = 0f, bandOffset = 0f;
            // 速い試行では目安も粗く圧縮されて線が増え、上限が緩くなる: 精度 100 の試行で決めた上限を使う
            float exactBandLimit = 0f;

            SpriteVariantBuildSettings Fast(SpriteVariantBuildSettings s)
            {
                var r = s.Clone();
                if (!fast) return r;
                // ASTC の圧縮品質は 50 以下でないと速くならない。画質は少し低く出る (最初の 1 回で補正)
                r.compressionQuality = Math.Min(r.compressionQuality, Mathf.RoundToInt(Mathf.Lerp(20f, 50f, pf)));
                r.gridSearch = Mathf.RoundToInt(r.gridSearch * pf);
                r.seedTries = 1; // 種の候補は、選んだ設定で作り直すときに試す
                r.somIterations = Math.Max(20, Mathf.RoundToInt(r.somIterations * Mathf.Lerp(0.5f, 1f, pf)));
                return r;
            }

            // mode: 0 = 速い試行、1 = 半分の大きさで傾向を見る (比べない)、2 = 精度 100 (補正用。比べない)
            Trial Evaluate(SpriteVariantBuildSettings s, string reason, int mode = 0)
            {
                if (s == null) return null;
                SVCPresets.Keep(s, settings); // 固定した項目は変えない (同じ設定になったら、試さずに前の結果を返す)
                string key = (mode == 1 ? "½ " : mode == 2 ? "= " : "") + Label(s);
                if (tried.TryGetValue(key, out var done)) return done;
                if (!TimeFor(1, mode == 1)) return null;
                var run = mode == 2 ? s.Clone() : Fast(s);
                if (mode == 1)
                {
                    // 半分の大きさ: 画質は縮小した画像と、目安も縮小した画像を圧縮したものと比べる (縮小で失われた分は見ない)
                    run.downscale = Mathf.Max(0.1f, Mathf.Clamp(s.downscale, 0.1f, 1f) * 0.5f);
                    run.measureAtWorkScale = true;
                }

                run.measureQuality = true;
                run.measureBaseline = true;
                run.measureReferenceSlope = tradeoff > 0 && refSlope <= 0 && mode != 1;
                int left = Math.Max(0, (int)Math.Round(budgetSec - clock.Elapsed.TotalSeconds));
                SpriteVariantBuilder.SetProgressLabel(SVCLoc.T($"[自動調整 {result.trials.Count + 1} 回目・残り {left} 秒] ", $"[Auto-tune #{result.trials.Count + 1}, {left}s left] "));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (shift) run.magnifyComplexAreas = false; // 使うなら、最後に選んだ設定で作り直すときに足す
                var data = shift ? SpriteVariantBuilder.BuildShared(sources, sourcePaths, run, variantNames, out string log)
                    : SpriteVariantBuilder.BuildDataOnce(sources, sourcePaths, run, variantNames, out log);
                var r = data.report;
                if (run.measureReferenceSlope && r.referenceAltPsnr != null && r.baselinePsnr != null && r.referenceAltPsnr.Length == r.baselinePsnr.Length && r.baselinePsnr.Length > 0)
                {
                    float dq = r.referenceAltPsnr.Average() - r.baselinePsnr.Average();
                    float lr = Mathf.Log(Mathf.Max(1e-3f, r.referenceAltBytesRatio));
                    refSlope = Mathf.Abs(dq) >= 0.05f && lr / dq > 0 ? Mathf.Clamp(lr / dq, 0.05f, 5f) : DefaultRefSlope;
                    result.percentDb = Mathf.Log(1.01f) / refSlope;
                }

                var diffs = Enumerable.Range(0, r.psnr.Length)
                    .Select(k => k < r.baselinePsnr.Length && !float.IsNaN(r.baselinePsnr[k]) ? r.psnr[k] - r.baselinePsnr[k] : 0f).ToArray();
                var t = new Trial
                {
                    number = result.trials.Count > 0 ? result.trials.Max(x => x.number) + 1 : 1,
                    label = key,
                    reason = reason,
                    settings = s.Clone(),
                    bytes = SizeOf(r),
                    psnr = r.psnr.Length > 0 ? r.psnr.Average() : 0f,
                    worstDiff = diffs.Length > 0 ? diffs.Min() : 0f,
                    bestDiff = diffs.Length > 0 ? diffs.Max() : 0f,
                    meanDiff = diffs.Length > 0 ? diffs.Average() : 0f,
                    spots = r.spotRatio != null && r.spotRatio.Length > 0 ? r.spotRatio.Max() : 0f,
                    spotLimit = SpotLimitFor(r.baselineSpotRatio != null && r.baselineSpotRatio.Length > 0 ? r.baselineSpotRatio.Max() : 0f),
                    bands = r.bandRatio != null && r.bandRatio.Length > 0 ? r.bandRatio.Max() : 0f,
                    bandLimit = BandLimitFor(r.baselineBandRatio != null && r.baselineBandRatio.Length > 0 ? r.baselineBandRatio.Max() : 0f),
                    seconds = (float)sw.Elapsed.TotalSeconds,
                    aside = mode != 0,
                    fastRun = mode == 0 && fast,
                    data = mode == 2 ? data : null,
                    log = mode == 2 ? log : null,
                };
                if (mode == 0 && fast)
                {
                    t.worstDiff += diffOffset;
                    t.bestDiff += diffOffset;
                    t.meanDiff += diffOffset;
                    t.bytes = (long)Math.Round(t.bytes * byteScale);
                    t.spots = Mathf.Max(0f, t.spots + spotOffset);
                    t.bands = Mathf.Max(0f, t.bands + bandOffset);
                    if (exactBandLimit > 0) t.bandLimit = exactBandLimit;
                }

                tried[key] = t;
                result.trials.Add(t);
                if (mode == 0 && Better(t, best))
                {
                    best = t;
                    result.bestData = data;
                    result.bestLog = log;
                }

                return t;
            }

            SpriteVariantBuildSettings With(SpriteVariantBuildSettings s, Action<SpriteVariantBuildSettings> a)
            {
                var r = s.Clone();
                a(r);
                return r;
            }

            // あと n 回試す時間があるか (最初の 1 回は必ず)
            bool TimeFor(int n, bool probe = false)
            {
                if (result.trials.Count == 0) return true;
                if (result.trials.Count + n > maxTrials) return false;
                var main = result.trials.Where(x => x.reason.StartsWith("½") == probe).ToList();
                double avg = (main.Count > 0 ? main : result.trials).Average(x => x.seconds);
                return clock.Elapsed.TotalSeconds + avg * n <= budgetSec;
            }

            SVCFormat? StepIndex(SVCFormat b, int dir)
            {
                int i = Array.IndexOf(IndexBlockSizes, SVCFormats.Block(b)) + dir;
                return i >= 0 && i < IndexBlockSizes.Length ? SVCFormats.With(IndexBlockSizes[i], SVCFormats.IsHdr(b)) : (SVCFormat?)null;
            }

            try
            {
                var first = InitialGuess(result.features, settings);
                // 色違いなしの RDO は、弱い方から画質を測って決める
                if (plain) first = SVCPresets.Keep(With(first, x => x.rdoDeltaE = Math.Min(x.rdoDeltaE, RoundRdo(x.FidelityRdo))), settings);
                var t1 = Evaluate(first, "features");
                // 判定精度 25 以上: 最初の設定を精度 100 でも作り、速い試行のずれ (画質・容量) を求めて補正する
                if (fast && prec >= 25 && t1 != null && TimeFor(1))
                {
                    var exact = Evaluate(first, "precision 100 (calibration)", 2);
                    if (exact != null)
                    {
                        diffOffset = exact.worstDiff - t1.worstDiff;
                        byteScale = t1.bytes > 0 ? (float)exact.bytes / t1.bytes : 1f;
                        // 小さくても目立つ点も、圧縮品質が低いと増える
                        spotOffset = exact.spots - t1.spots;
                        t1.spots = exact.spots;
                        bandOffset = exact.bands - t1.bands;
                        t1.bands = exact.bands;
                        exactBandLimit = t1.bandLimit = exact.bandLimit;
                        exact.reason += $": {diffOffset:+0.00;-0.00} dB, ×{byteScale:0.000}";
                        // 補正前の 1 回目を直す (この時点で比べたのは 1 回目だけ)
                        t1.worstDiff += diffOffset;
                        t1.bestDiff += diffOffset;
                        t1.meanDiff += diffOffset;
                        t1.bytes = (long)Math.Round(t1.bytes * byteScale);
                        // 時間に余裕がある: 以後は精度 100 で試す (補正した速い 1 回目の代わりに、精度 100 の 1 回目を比べる)
                        double left = budgetSec - clock.Elapsed.TotalSeconds;
                        if (left >= exact.seconds * 8)
                        {
                            fast = false;
                            prec = 100;
                            exact.aside = false;
                            exact.reason = "features (precision 100)";
                            result.trials.Remove(t1);
                            tried.Remove(Label(first));
                            best = exact;
                            result.bestData = exact.data;
                            result.bestLog = exact.log;
                            exact.data = null;
                        }
                    }
                }

                // 色違いなし: 画質が目標を満たす範囲で、一番強い RDO を二分して探す。
                // 絵によって容量は変わるが、画質はそろう (容量の目標を決めると、効きにくい絵だけ画質が落ちる)
                if (plain && t1 != null && Ok(t1) && settings.sizeTarget == 0)
                {
                    float lo = t1.settings.rdoDeltaE, hi = PlainMaxRdo + RdoStep;
                    while (hi - lo > RdoStep * 1.5f && TimeFor(1))
                    {
                        float mid = RoundRdo((lo + hi) / 2);
                        var t = Evaluate(With(t1.settings, x => x.rdoDeltaE = mid), $"RDO ΔE {mid:0.##}: smaller while quality stays near the reference");
                        if (t == null || !Mathf.Approximately(t.settings.rdoDeltaE, mid)) break; // 固定されている
                        if (Ok(t)) lo = mid;
                        else hi = mid;
                    }
                }

                // 2 〜 n−1 回目: 目安と同じブロックの大きさのまま見直す
                var moves = plain || shift ? new List<(string reason, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)>() : Moves(result.features, addOn);
                int mi = 0, spotTries = 0, bandTries = 0;
                // なめらかなグラデーションに境目の線が出ているときの見直し (効きやすい順)。パレットの圧縮の粗さは、ビルドの中で線が増えない形式に決めている
                var bandMoves = new List<(string reason, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)>();
                if (!plain && !shift && !addOn)
                {
                    bandMoves.Add(("lines in gradients → palette snapping off", s => !s.snapPaletteCoords ? null : With(s, x => x.snapPaletteCoords = false)));
                    bandMoves.Add(("lines in gradients → less processing", s => !s.Optimizes && s.uniformBlockDeltaE <= 0 && s.rdoDeltaE <= 0 ? null : With(s, x =>
                    {
                        x.ShiftOptimize(-0.15f);
                        x.uniformBlockDeltaE *= 0.5f;
                        x.rdoDeltaE = RoundRdo(x.rdoDeltaE / 2);
                    })));
                    bandMoves.Add(("lines in gradients → larger palette", s => s.gridSize >= 64 ? null : With(s, x => x.gridSize += 16)));
                    bandMoves.Add(("lines in gradients → finer training finish", s => s.somFinalSigma <= 0.35f ? null : With(s, x => x.somFinalSigma = 0.3f)));
                }

                // 大きい画像 (1 枚 512 × 512 画素以上) で判定精度 75 未満: 見直しの傾向を半分の大きさで見る。
                // 半分の大きさの画質は目安との差が違う (細かさが増えて崩れやすい) ので、1 回目との差だけで比べ (目標を同じだけずらす)、
                // 一番良かったものを元の大きさで作る
                var f0 = result.features;
                if (fast && prec < 75 && !plain && t1 != null && f0 != null && (long)f0.width * f0.height >= 512L * 512)
                {
                    var p1 = Evaluate(first, "½ probe", 1);
                    if (p1 != null)
                    {
                        float ptg = M(p1) - M(t1);
                        Trial bestP = p1;
                        while (mi < moves.Count && TimeFor(1, true) && TimeFor(2))
                        {
                            var (reason, apply) = moves[mi++];
                            var pt = Evaluate(apply(bestP.settings), "½ " + reason, 1);
                            if (pt != null && BetterFor(pt, bestP, ptg)) bestP = pt;
                        }

                        if (bestP != p1) Evaluate(bestP.settings, "best of ½ probes");
                    }
                }

                while (TimeFor(2) && mi < moves.Count)
                {
                    if (best.bands > best.bandLimit && bandTries < bandMoves.Count)
                    {
                        var (why, fix) = bandMoves[bandTries++];
                        Evaluate(fix(best.settings), why);
                        continue;
                    }

                    // 小さくても目立つ点 (色の差が激しい 1 ドットのノイズ) が多ければ、先に色の並べ方を丁寧にする
                    // (明暗差の大きい境目を重視 +4、学習回数 +10。パレット上で目立つ色に広い場所を割り当てる)
                    if (!plain && best.spots > best.spotLimit && best.settings.somIterations < 100 && spotTries < 2)
                    {
                        spotTries++;
                        Evaluate(With(best.settings, x =>
                        {
                            x.somContrastWeight = Mathf.Min(64, x.somContrastWeight + 4);
                            x.somIterations = Mathf.Min(100, x.somIterations + 10);
                        }), "spots → contrast weight +4, training +10");
                        continue;
                    }

                    var (reason, apply) = moves[mi++];
                    Evaluate(apply(best.settings), reason);
                }

                // 結果を見て大きく変える
                if (TimeFor(1) && !shift)
                {
                    float w = M(best);
                    if (w >= 0 && mi < moves.Count)
                        Evaluate(moves[mi].apply(best.settings), moves[mi].reason);
                    else if (w >= 0)
                    {
                        // 目標は満たしている。見直す項目も無いので終わり
                    }
                    else if (w >= -0.5f && !plain && !addOn && best.settings.gridSize < 64)
                        Evaluate(With(best.settings, x => x.gridSize += 16), "slightly below → larger palette");
                    // 色違いなしは、最低限も満たさないときだけ (1 段細かくすると容量が 1.8 倍ほどになる)
                    else if ((!plain || best.worstDiff < minDb || best.settings.rdoDeltaE <= 0 && goalDb > 0) && StepIndex(best.settings.indexBlock, -1) is SVCFormat finer)
                        Evaluate(With(best.settings, x => x.indexBlock = finer), "below → finer index");
                }

                // 時間が残っていれば、並べ方の見直し: 目標を満たしていれば容量が減る方へ (許容誤差・最適加工を上げる)、
                // 満たさなければ画質が上がる方へ。どれも一番良いものから 1 段ずつ
                if (!plain)
                {
                    var tweaks = shift ? ShiftTweaks(b => StepIndex(b, -1)) : new List<(string reason, bool forOk, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)>
                    {
                        ("share tolerance ↑", true, s => !s.reuseBlocks || s.shareDeltaE >= 9f ? null : With(s, x => x.shareDeltaE = Mathf.Min(9f, s.shareDeltaE + 1.5f))),
                        ("shrink tolerance ↑", true, s => !s.shrinkSimpleAreas || s.shrinkDeltaE >= 6f ? null : With(s, x => x.shrinkDeltaE = Mathf.Min(6f, s.shrinkDeltaE + 1f))),
                        ("image optimization ↑", true, s => addOn || !s.optimizeEnabled || s.filterMode == SVCFilter.Point || s.OptimizeStrength >= 0.69f ? null : With(s, x => x.ShiftOptimize(0.15f, 0.7f))),
                        ("magnify criterion ↑", true, s => !s.magnifyComplexAreas || s.magnifyLambda >= 0.1f ? null : With(s, x => x.magnifyLambda = Mathf.Min(0.1f, Mathf.Round(s.magnifyLambda * 1.6f * 1000f) / 1000f))),
                        ("noise tolerance ↑", true, s => !s.reuseBlocks || s.noiseTolerance >= 0.9f ? null : With(s, x => x.noiseTolerance = Mathf.Min(0.9f, s.noiseTolerance + 0.15f))),
                        ("share tolerance ↓", false, s => !s.reuseBlocks || s.shareDeltaE <= 1f ? null : With(s, x => x.shareDeltaE = Mathf.Max(1f, s.shareDeltaE - 1f))),
                        ("shrink tolerance ↓", false, s => !s.shrinkSimpleAreas || s.shrinkDeltaE <= 1f ? null : With(s, x => x.shrinkDeltaE = Mathf.Max(1f, s.shrinkDeltaE - 1f))),
                        ("magnify criterion ↓", false, s => !s.magnifyComplexAreas || s.magnifyLambda <= 0.011f ? null : With(s, x => x.magnifyLambda = Mathf.Max(0.01f, Mathf.Round(s.magnifyLambda * 0.6f * 1000f) / 1000f))),
                        ("palette size ↑", false, s => addOn || s.gridSize >= 64 ? null : With(s, x => x.gridSize += 16)),
                        ("image optimization ↓", false, s => addOn || !s.Optimizes ? null : With(s, x => x.ShiftOptimize(-0.15f))),
                    };
                    var failed = new HashSet<string>(); // 試して良くならなかった見直し (一番良いものが変わるまで飛ばす)
                    Trial lastBest = null;
                    while (TimeFor(1))
                    {
                        if (best != lastBest)
                        {
                            failed.Clear();
                            lastBest = best;
                        }

                        bool ok = Ok(best);
                        SpriteVariantBuildSettings next = null;
                        string why = null;
                        foreach (var (reason, forOk, apply) in tweaks)
                        {
                            if (forOk != ok || failed.Contains(reason)) continue;
                            var cand = SVCPresets.Keep(apply(best.settings), settings);
                            if (cand == null || tried.ContainsKey(Label(cand)))
                            {
                                failed.Add(reason);
                                continue;
                            }

                            next = cand;
                            why = reason;
                            break;
                        }

                        if (next == null) break;
                        failed.Add(why);
                        if (Evaluate(next, why) == null) break;
                    }
                }
            }
            finally
            {
                SpriteVariantBuilder.SetProgressLabel(null);
            }

            best.best = true;
            result.best = best.settings.Clone();
            result.fast = best.fastRun;
            // 最後に作るとき (拡大を選ぶ 1 回目) の判定精度: 時間が残っていれば 100、なければ試行と同じ
            {
                double slowest = result.trials.Count > 0 ? result.trials.Max(x => x.seconds) : 0;
                result.trialPrecision = prec;
                result.judgePrecision = budgetSec - clock.Elapsed.TotalSeconds >= slowest * 2 ? 100 : prec;
            }
            return result;
        }

        static string Label(SpriteVariantBuildSettings s) => s.useShift == true
            ? $"color shift, index {Short(s.indexBlock)}, own blocks > {s.sharedTolerance} % (middle look {s.sharedMiddle} %), share {s.shareDeltaE:0.#}, shrink {s.shrinkDeltaE:0.#}, opt {s.OptimizeLabel}, rdo {s.rdoDeltaE:0.##}, noise {s.noiseTolerance:0.##}{(s.magnifyComplexAreas ? $", mag {s.magnifyLambda:0.###}" : "")}{(s.downscale < 1f ? $", ×{s.downscale:0.##}" : "")}" :
            $"index {Short(s.indexBlock)}, palette {s.gridSize}, diff {s.differenceThreshold:0.00}/{s.differenceMinPixels}, " +
            $"refine {s.paletteRefinePasses}, sigma {s.somFinalSigma:0.0#}, contrast {s.somContrastWeight:0}, smooth {s.smoothness:0e0}/{s.smoothIterations}, palSmooth {s.paletteSmoothness:0e0}, seed {s.seed}{(s.snapPaletteCoords ? "" : ", no snap")}, " +
            $"share {s.shareDeltaE:0.#}, shrink {s.shrinkDeltaE:0.#}, opt {s.OptimizeLabel}, rdo {s.rdoDeltaE:0.##}/{s.uniformBlockDeltaE:0.##}, noise {s.noiseTolerance:0.##}{(s.magnifyComplexAreas ? $", mag {s.magnifyLambda:0.###}" : "")}{(s.diceBlockSize > 0 ? $", dice {s.diceBlockSize}" : s.diceBlockSize < 0 ? ", no pack" : "")}{(s.reuseBlocks ? ", share" : "")}{(s.shrinkSimpleAreas ? ", shrink" : "")}{(s.noVariants ? ", plain" : "")}{(s.downscale < 1f ? $", ×{s.downscale:0.##}" : "")}";

        static string FeatureLine(Features f, float minDb, float goalDb) => f == null ? "" :
            SVCLoc.T($"特徴: 色 {f.distinctColors:N0} 種、明るさのばらつき {f.lumStd:F2}、彩度 {f.satMean:F2}、色相の広がり {f.hueSpread:F2}、グラデーション {f.gradientRatio:P0}、色の豊かさ {f.colorRichness:F2}、対称 {f.mirrorScore:P0} / 最低限: すべての色違いが目安 {minDb:+0.0;-0.0} dB 以上・目標: 1 つ以上が目安 {goalDb:+0.0;-0.0} dB 以上",
                $"Features: {f.distinctColors:N0} colors, lightness spread {f.lumStd:F2}, saturation {f.satMean:F2}, hue spread {f.hueSpread:F2}, gradients {f.gradientRatio:P0}, richness {f.colorRichness:F2}, symmetry {f.mirrorScore:P0} / minimum: every variant at reference {minDb:+0.0;-0.0} dB or better, goal: at least one at {goalDb:+0.0;-0.0} dB or better");

        static string Short(SVCFormat f) => (SVCFormats.IsHdr(f) ? "HDR " : "") + $"{SVCFormats.Block(f)}x{SVCFormats.Block(f)}";


        public static string Describe(Trial t) =>
            $"{(t.best ? "★" : t.aside ? "・" : "  ")} #{t.number} [{t.reason}] {t.label}: {t.bytes:N0} B, {t.psnr:F2} dB, worst {t.worstDiff:+0.00;-0.00} dB, best {t.bestDiff:+0.00;-0.00} dB, mean {t.meanDiff:+0.00;-0.00} dB, lines {t.bands * 100:0.00} % ({t.seconds:F1}s)";
    }
}
