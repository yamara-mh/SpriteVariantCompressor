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
    /// 流れ (試す回数 n):
    /// 1. 画像の特徴 (色の種類・明るさ / 彩度 / 色相のばらつき・グラデーションの多さ) から上級者向けの値まで決め、
    ///    インデックスを目安と同じブロックの大きさにして 1 回目をビルド。
    /// 2. 2 〜 n−1 回目も目安と同じブロックの大きさのまま、特徴に合った見直し (見直し回数・パレットの大きさ・
    ///    乱数の種・学習の仕上げの細かさ など) を 1 つずつ試し、一番悪い色違いが良くなったものを残す。
    /// 3. 最後の 1 回: 一番悪い色違いが目標に届かず、目安より 0.5 dB 以内の不足なら差分タイルの条件を緩め
    ///    (色違いどうしの差をより拾い、描いてみて大きくずれる場所もタイルにし、タイルの圧縮を目安より 1 段きれいにする)、それより悪ければ
    ///    インデックスを 1 段高画質なブロックにする。目標を満たしていれば、残りの見直しをもう 1 つ試す。
    /// 目標を満たしたものの中で一番小さいもの、満たすものが無ければ一番悪い色違いが一番良いものを採用する。
    ///
    /// 外部のエディタ拡張からも使える:
    /// <code>
    /// var s = new SpriteVariantBuildSettings { autoTune = true, autoTuneTrials = 5 };
    /// var r = SpriteVariantAutoTuner.Tune(textures, s);          // 最適な設定だけ欲しいとき
    /// SpriteVariantBuilder.Build(BuildRequest.Create(textures, "Assets/Out", "Jacket", s)); // ビルドまで (自動調整される)
    /// </code>
    /// メインスレッドから呼ぶこと。途中結果はキャッシュ (<see cref="BuildCache"/>) される。
    /// </summary>
    public static class SpriteVariantAutoTuner
    {
        public const int MinTrials = 1;
        public const int MaxTrials = 10;
        public const int DefaultTrials = 3;

        public sealed class Trial
        {
            public int number;
            public string label;
            public string reason;
            public SpriteVariantBuildSettings settings;
            public long bytes;
            public float psnr;
            public float worstDiff;  // 目安との差が一番小さい (悪い) 色違いの差 (dB)
            public float meanDiff;
            public float seconds;
            public bool best;
        }

        public sealed class TuneResult
        {
            /// <summary>一番良かった設定 (autoTune などの自動調整の項目はそのまま)。</summary>
            public SpriteVariantBuildSettings best;

            /// <summary>一番良かったビルドの中身 (そのまま .svcset に書ける)。</summary>
            public SvcSetData bestData;

            public string bestLog;
            public float target;
            public List<Trial> trials = new List<Trial>();
            public Features features;

            /// <summary>試行の一覧 (レポート用の文字列)。</summary>
            public string[] Summary() => new[] { FeatureLine(features, target) }.Concat(trials.Select(Describe)).ToArray();
        }

        /// <summary>画像の特徴 (最初の設定を決めるのに使う)。</summary>
        [Serializable]
        public sealed class Features
        {
            public int width, height, variants;
            public float opaqueRatio;      // 少しでも不透明な画素の割合
            public float gradientRatio;    // なめらかなグラデーション (明るさが少しずつ変わる) の画素の割合
            public float edgeRatio;        // 色違いで明暗が大きく違う境目の画素の割合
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

        static readonly SVCFormat[] IndexBlocks =
            { SVCFormat.ASTC_4x4, SVCFormat.ASTC_5x5, SVCFormat.ASTC_6x6, SVCFormat.ASTC_8x8, SVCFormat.ASTC_10x10, SVCFormat.ASTC_12x12 };

        /// <summary>
        /// 目標: 一番悪い色違いが目安を何 dB 上回ればよいか。バランス 0 → −1 dB (容量優先)、0.5 → +0.25 dB、1 → +1.5 dB。
        /// </summary>
        public static float TargetMargin(float balance) => Mathf.Lerp(-1f, 1.5f, Mathf.Clamp01(balance));

        /// <summary>
        /// 自動で決める項目を既定値に戻した設定 (それ以外の項目と、自動調整の設定はそのまま)。
        /// 自動調整がオンのときの「作り直しが必要か」の判定に使う。
        /// </summary>
        public static SpriteVariantBuildSettings Normalize(SpriteVariantBuildSettings s)
        {
            var r = s.Clone();
            CopyTuned(new SpriteVariantBuildSettings(), r);
            return r;
        }

        /// <summary>自動で決める項目だけを from から to へ写す。</summary>
        public static void CopyTuned(SpriteVariantBuildSettings from, SpriteVariantBuildSettings to)
        {
            to.indexBlock = from.indexBlock;
            to.gridSize = from.gridSize;
            to.compressionQuality = from.compressionQuality;
            to.overlayBlock = from.overlayBlock;
            to.overlayTileSize = from.overlayTileSize;
            to.differenceThreshold = from.differenceThreshold;
            to.differenceMinPixels = from.differenceMinPixels;
            to.differenceDilate = from.differenceDilate;
            to.errorTileThreshold = from.errorTileThreshold;
            to.smoothness = from.smoothness;
            to.smoothIterations = from.smoothIterations;
            to.indexBlockSearch = from.indexBlockSearch;
            to.indexSnap = from.indexSnap;
            to.paletteRefinePasses = from.paletteRefinePasses;
            to.somContrastWeight = from.somContrastWeight;
            to.somBlendSamples = from.somBlendSamples;
            to.somIterations = from.somIterations;
            to.somSamples = from.somSamples;
            to.somFinalSigma = from.somFinalSigma;
            to.paletteSmoothness = from.paletteSmoothness;
            to.seed = from.seed;
            to.useMirror = from.useMirror;
        }

        /// <summary>画像を調べて特徴を返す。</summary>
        public static Features Analyze(IList<Texture2D> sources)
        {
            int K = sources.Count, W = 0, H = 0;
            var src = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                if (k == 0) { W = w; H = h; }
                else if (w != W || h != H) throw new InvalidOperationException(SVCLoc.T("画像サイズが一致しません", "Image sizes differ"));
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
            var mir = MirrorDetector.Detect(src, W, H);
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
                distinctColors = colors.Count,
                mirrorScore = mir.score,
                mirrorAxis = (int)mir.axis,
                mirrorLine = mir.Line,
            };
        }

        static bool IsRich(Features f) => f.distinctColors >= 20000 || f.colorRichness >= 0.65f;
        static bool IsGradient(Features f) => f.gradientRatio >= 0.3f;
        static bool IsFlat(Features f) => f.distinctColors < 1000;

        /// <summary>これ以上対称なら、最初から線対称で試す。</summary>
        public const float MirrorFirstScore = 0.9f;
        /// <summary>これ以上対称なら、線対称を試す候補に入れる。</summary>
        public const float MirrorTryScore = 0.7f;

        /// <summary>
        /// 画像の特徴から最初の設定を決める (インデックスは目安と同じブロックの大きさ)。
        /// 値は、性質の違う画像 (少ない色のベタ塗り・グラデーション・明暗差の大きい色違い・模様違い・色の豊かなテクスチャ・
        /// 検証用の衣装) で、上級者向けの値を極端に振って PSNR を比べた結果から決めた。
        /// </summary>
        public static SpriteVariantBuildSettings InitialGuess(Features f, SpriteVariantBuildSettings baseSettings)
        {
            var s = baseSettings.Clone();
            CopyTuned(new SpriteVariantBuildSettings(), s);
            s.indexBlock = baseSettings.baselineBlock;
            // 色が豊かな画像だけ、パレットを大きくすると効く (それ以外は容量が増えるだけ)
            s.gridSize = IsRich(f) ? 48 : 32;
            // 見直しを 2 回にすると、ほぼすべての画像で良くなる (ビルドは約 2 秒延びる)
            s.paletteRefinePasses = 2;
            // ベタ塗り・模様の多い画像は、地図をよくなめらかにすると少し良くなる
            s.smoothIterations = IsGradient(f) ? 30 : 60;
            s.overlayTileSize = Mathf.Max(f.width, f.height) <= 256 ? 8 : 16;
            // 差分タイル: ASTC なら 8x8、それ以外は目安と同じ種類の形式 (アルファが無ければ ETC2 RGBA8)
            s.overlayBlock = SVCFormats.IsAstc(baseSettings.baselineBlock) ? SVCFormat.ASTC_8x8
                : SVCFormats.HasAlpha(baseSettings.baselineBlock) ? baseSettings.baselineBlock : SVCFormat.ETC2_RGBA8;
            // 十分に対称なら片側だけで作る (インデックスがほぼ半分になる)
            s.useMirror = f.mirrorScore >= MirrorFirstScore;
            return s;
        }

        /// <summary>
        /// 「画像の特徴から値を設定」: ビルドせずに、自動調整と同じ考え方で値を決める (自動調整はオフにして返す)。
        /// previous (同じ元画像で前に作った結果) があれば、その設定と結果 (目安との差) から 1 段階調整する。
        /// </summary>
        public static SpriteVariantBuildSettings Suggest(IList<Texture2D> sources, SpriteVariantBuildSettings current,
            SvcSetData previous, out string message)
        {
            var f = Analyze(sources);
            float target = TargetMargin(current.autoTuneBalance);
            bool plain = current.noVariants && sources.Count == 1 && !current.HasBase;
            if (plain) target = Mathf.Min(target, -0.1f);
            var r = previous?.report;
            bool hasResult = r != null && r.measured && r.baselineMeasured && r.psnr.Length > 0 && r.baselinePsnr.Length == r.psnr.Length;
            SpriteVariantBuildSettings s;
            if (!hasResult)
            {
                s = InitialGuess(f, current);
                message = SVCLoc.T($"画像の特徴から値を設定しました (色 {f.distinctColors:N0} 種、色の豊かさ {f.colorRichness:F2}、グラデーション {f.gradientRatio:P0}、対称 {f.mirrorScore:P0})。",
                    $"Set values from the image's features ({f.distinctColors:N0} colors, richness {f.colorRichness:F2}, gradients {f.gradientRatio:P0}, symmetry {f.mirrorScore:P0}).");
            }
            else
            {
                // 前回の設定 (手で変えた値も含む) から出発する
                s = current.Clone();
                CopyTuned(previous.settings, s);
                float worst = Enumerable.Range(0, r.psnr.Length).Min(k => r.psnr[k] - r.baselinePsnr[k]);
                string what;
                SVCFormat? Step(SVCFormat b, int dir)
                {
                    int i = Array.IndexOf(IndexBlocks, b) + dir;
                    return i >= 0 && i < IndexBlocks.Length ? IndexBlocks[i] : (SVCFormat?)null;
                }

                if (worst >= target + 1.5f && Step(s.indexBlock, 1) is SVCFormat coarser)
                {
                    s.indexBlock = coarser;
                    what = SVCLoc.T($"目標より十分きれいなので、インデックスを 1 段小さく ({coarser}) しました", $"well above the target, so the index is one step smaller ({coarser})");
                }
                else if (worst >= target + 0.5f && !s.useMirror && f.mirrorScore >= MirrorTryScore && !current.HasBase)
                {
                    s.useMirror = true;
                    what = SVCLoc.T("目標に余裕があり、そこそこ対称なので、線対称で扱うようにしました", "above the target and fairly symmetric, so mirroring is turned on");
                }
                else if (worst >= target)
                {
                    what = SVCLoc.T("目標を満たしているので、前回の値のままです", "the target is met, so the previous values are kept");
                }
                else if (s.useMirror && worst < target - 0.5f)
                {
                    s.useMirror = false;
                    what = SVCLoc.T("線対称で大きく足りなかったので、線対称をやめました", "mirroring fell well short, so it is turned off");
                }
                else if (worst >= target - 0.5f && !plain)
                {
                    s.differenceThreshold = Mathf.Max(0.1f, s.differenceThreshold * 0.5f);
                    s.differenceMinPixels = Math.Max(2, s.differenceMinPixels / 2);
                    s.errorTileThreshold = 0.12f;
                    if (Step(s.baselineBlock, -1) is SVCFormat ob && SVCFormats.IsAstc(s.overlayBlock) && (int)s.overlayBlock > (int)ob) s.overlayBlock = ob;
                    what = SVCLoc.T("目標に少し足りないので、差分タイルの条件を緩めました", "slightly below the target, so difference tiles are relaxed");
                }
                else if (Step(s.indexBlock, -1) is SVCFormat finer)
                {
                    s.indexBlock = finer;
                    what = SVCLoc.T($"目標に足りないので、インデックスを 1 段きれい ({finer}) にしました", $"below the target, so the index is one step finer ({finer})");
                }
                else
                {
                    what = SVCLoc.T("これ以上きれいにできる値がありません", "no finer values are available");
                }

                message = SVCLoc.T($"前回の結果 (一番悪い色違い: 目安 {worst:+0.00;-0.00} dB、目標 {target:+0.00;-0.00} dB) から: {what}。",
                    $"From the previous result (worst variant {worst:+0.00;-0.00} dB vs reference, target {target:+0.00;-0.00} dB): {what}.");
            }

            s.autoTune = false;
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
                // 明暗差の大きい色違い・模様のある画像: 地図のなめらかさを弱める / 学習の仕上げを粗くすると良くなりやすい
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
            int budget = Mathf.Clamp(settings.autoTuneTrials, MinTrials, MaxTrials);
            float target = TargetMargin(settings.autoTuneBalance);
            bool addOn = settings.HasBase;
            // パレットなし (色違いを作る予定がない) は目安と同じ形式で圧縮するので、目安と同じくらいなら良しとする
            bool plain = settings.noVariants && sources.Count == 1 && !addOn;
            if (plain) target = Mathf.Min(target, -0.1f);
            result.target = target;
            result.features = Analyze(sources);
            var tried = new Dictionary<string, Trial>();
            Trial best = null;

            bool Ok(Trial t) => t.worstDiff >= target;
            bool Better(Trial a, Trial b)
            {
                if (b == null) return true;
                if (Ok(a) && Ok(b)) return a.bytes < b.bytes || (a.bytes == b.bytes && a.worstDiff > b.worstDiff);
                if (Ok(a) != Ok(b)) return Ok(a);
                return a.worstDiff > b.worstDiff + 0.005f || (Mathf.Abs(a.worstDiff - b.worstDiff) <= 0.005f && a.bytes < b.bytes);
            }

            Trial Evaluate(SpriteVariantBuildSettings s, string reason)
            {
                if (s == null) return null;
                string key = Label(s);
                if (tried.TryGetValue(key, out var done)) return done;
                if (result.trials.Count >= budget) return null;
                var run = s.Clone();
                run.measureQuality = true;
                run.measureBaseline = true;
                SpriteVariantBuilder.SetProgressLabel(SVCLoc.T($"[自動調整 {result.trials.Count + 1}/{budget}] ", $"[Auto-tune {result.trials.Count + 1}/{budget}] "));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var data = SpriteVariantBuilder.BuildData(sources, sourcePaths, run, variantNames, out string log);
                var r = data.report;
                var diffs = Enumerable.Range(0, r.psnr.Length)
                    .Select(k => k < r.baselinePsnr.Length && !float.IsNaN(r.baselinePsnr[k]) ? r.psnr[k] - r.baselinePsnr[k] : 0f).ToArray();
                var t = new Trial
                {
                    number = result.trials.Count + 1,
                    label = key,
                    reason = reason,
                    settings = s.Clone(),
                    bytes = r.TotalBytes,
                    psnr = r.psnr.Length > 0 ? r.psnr.Average() : 0f,
                    worstDiff = diffs.Length > 0 ? diffs.Min() : 0f,
                    meanDiff = diffs.Length > 0 ? diffs.Average() : 0f,
                    seconds = (float)sw.Elapsed.TotalSeconds,
                };
                tried[key] = t;
                result.trials.Add(t);
                if (Better(t, best))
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

            SVCFormat? StepIndex(SVCFormat b, int dir)
            {
                int i = Array.IndexOf(IndexBlocks, b) + dir;
                return i >= 0 && i < IndexBlocks.Length ? IndexBlocks[i] : (SVCFormat?)null;
            }

            try
            {
                var first = InitialGuess(result.features, settings);
                Evaluate(first, "features");

                // 線対称: 試した結果が大きく足りなければ普通に作り直す。普通に作って余裕があり、そこそこ対称なら線対称も試す
                if (!addOn && result.trials.Count < budget)
                {
                    var f = result.features;
                    if (best.settings.useMirror && best.worstDiff < target - 0.5f)
                        Evaluate(With(best.settings, x => x.useMirror = false), "mirror falls short → no mirror");
                    else if (!best.settings.useMirror && f.mirrorScore >= MirrorTryScore && best.worstDiff >= target + 0.5f)
                        Evaluate(With(best.settings, x => x.useMirror = true), "fairly symmetric → try mirror");
                }

                // 2 〜 n−1 回目: 目安と同じブロックの大きさのまま見直す
                var moves = plain ? new List<(string reason, Func<SpriteVariantBuildSettings, SpriteVariantBuildSettings> apply)>() : Moves(result.features, addOn);
                int mi = 0;
                while (result.trials.Count < budget - 1 && mi < moves.Count)
                {
                    var (reason, apply) = moves[mi++];
                    Evaluate(apply(best.settings), reason);
                }

                // 最後の 1 回: 結果を見て大きく変える
                if (result.trials.Count < budget)
                {
                    float w = best.worstDiff;
                    if (w >= target && mi < moves.Count)
                        Evaluate(moves[mi].apply(best.settings), moves[mi].reason);
                    else if (w >= target)
                    {
                        // 目標は満たしている。見直す項目も無いので終わり
                    }
                    else if ((w >= -0.5f || addOn) && !plain)
                        Evaluate(With(best.settings, x =>
                        {
                            // 差分タイルの条件を緩める: 色違いどうしの差をより拾い、描いてみて大きくずれる場所もタイルにする
                            x.differenceThreshold = Mathf.Max(0.1f, x.differenceThreshold * 0.5f);
                            x.differenceMinPixels = Math.Max(2, x.differenceMinPixels / 2);
                            x.errorTileThreshold = 0.12f;
                            // タイルを目安と同じ形式で圧縮すると、目安を超えられない。1 段きれいにする
                            if (StepIndex(settings.baselineBlock, -1) is SVCFormat ob && SVCFormats.IsAstc(x.overlayBlock) && (int)x.overlayBlock > (int)ob) x.overlayBlock = ob;
                        }), "slightly below → more difference tiles");
                    else if (StepIndex(best.settings.indexBlock, -1) is SVCFormat finer)
                        Evaluate(With(best.settings, x => x.indexBlock = finer), "below → finer index");
                }
            }
            finally
            {
                SpriteVariantBuilder.SetProgressLabel(null);
            }

            best.best = true;
            result.best = best.settings.Clone();
            return result;
        }

        static string Label(SpriteVariantBuildSettings s) =>
            $"index {Short(s.indexBlock)}, palette {s.gridSize}, tiles {Short(s.overlayBlock)}, diff {s.differenceThreshold:0.00}/{s.differenceMinPixels}{(s.errorTileThreshold > 0 ? $"+err{s.errorTileThreshold:0.00}" : "")}, " +
            $"refine {s.paletteRefinePasses}, sigma {s.somFinalSigma:0.0#}, smooth {s.smoothness:0e0}/{s.smoothIterations}, palSmooth {s.paletteSmoothness:0e0}, seed {s.seed}{(s.useMirror ? ", mirror" : "")}{(s.diceBlockSize > 0 ? $", dice {s.diceBlockSize}" : s.diceBlockSize < 0 ? ", no pack" : "")}{(s.reuseBlocks ? ", reuse" : "")}{(s.noVariants ? ", plain" : "")}";

        static string FeatureLine(Features f, float target) => f == null ? "" :
            SVCLoc.T($"特徴: 色 {f.distinctColors:N0} 種、明るさのばらつき {f.lumStd:F2}、彩度 {f.satMean:F2}、色相の広がり {f.hueSpread:F2}、グラデーション {f.gradientRatio:P0}、色の豊かさ {f.colorRichness:F2}、対称 {f.mirrorScore:P0} / 目標: 目安 {target:+0.00;-0.00} dB 以上",
                $"Features: {f.distinctColors:N0} colors, lightness spread {f.lumStd:F2}, saturation {f.satMean:F2}, hue spread {f.hueSpread:F2}, gradients {f.gradientRatio:P0}, richness {f.colorRichness:F2}, symmetry {f.mirrorScore:P0} / target: reference {target:+0.00;-0.00} dB or better");

        static string Short(SVCFormat f) => SVCFormats.IsAstc(f) ? $"{(int)f}x{(int)f}" : f.ToString();


        public static string Describe(Trial t) =>
            $"{(t.best ? "★" : "  ")} #{t.number} [{t.reason}] {t.label}: {t.bytes:N0} B, {t.psnr:F2} dB, worst {t.worstDiff:+0.00;-0.00} dB ({t.seconds:F1}s)";
    }
}
