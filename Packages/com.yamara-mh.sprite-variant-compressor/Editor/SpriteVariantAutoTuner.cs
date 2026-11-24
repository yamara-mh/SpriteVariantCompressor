using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 設定の自動調整。画像の特徴から最初の設定を決め、実際にビルドして「容量」と「画質 (PSNR)」を測り、
    /// 1 項目ずつ隣の値を試して良くなる方へ進む (山登り)。良さ (スコア) は <see cref="Score"/> を参照。
    /// 途中結果はキャッシュ (<see cref="BuildCache"/>) されるので、変わらない工程は 2 回目以降飛ばされる。
    ///
    /// 外部のエディタ拡張からも使える:
    /// <code>
    /// var s = new SpriteVariantBuildSettings { autoTune = true, autoTuneTrials = 6, autoTuneBalance = 0.6f };
    /// var r = SpriteVariantAutoTuner.Tune(textures, s);          // 最適な設定だけ欲しいとき
    /// SpriteVariantBuilder.Build(BuildRequest.Create(textures, "Assets/Out", "Jacket", s)); // ビルドまで (自動調整される)
    /// </code>
    /// メインスレッドから呼ぶこと。
    /// </summary>
    public static class SpriteVariantAutoTuner
    {
        public const int MinTrials = 1;
        public const int MaxTrials = 10;

        /// <summary>容量の重み (log2 で 1 増えるごと = 2 倍ごとの減点)。</summary>
        public const float DbPerDoubling = 6f;

        public sealed class Trial
        {
            public int number;
            public string label;
            public SpriteVariantBuildSettings settings;
            public long bytes;
            public float psnr;
            public float score;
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
            public List<Trial> trials = new List<Trial>();
            public Features features;

            /// <summary>試行の一覧 (レポート用の文字列)。</summary>
            public string[] Summary() => trials.Select(Describe).ToArray();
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
        }

        static readonly AstcBlockSize[] IndexBlocks =
            { AstcBlockSize.ASTC_4x4, AstcBlockSize.ASTC_5x5, AstcBlockSize.ASTC_6x6, AstcBlockSize.ASTC_8x8, AstcBlockSize.ASTC_10x10, AstcBlockSize.ASTC_12x12 };

        static readonly int[] GridSizes = { 16, 32, 48, 64 };
        static readonly int[] TileSizes = { 8, 16, 32 };
        static readonly AstcBlockSize[] OverlayBlocks = { AstcBlockSize.ASTC_4x4, AstcBlockSize.ASTC_6x6, AstcBlockSize.ASTC_8x8, AstcBlockSize.ASTC_10x10 };
        static readonly float[] DiffThresholds = { 0.2f, 0.3f, 0.45f };

        /// <summary>
        /// 良さ。画質は「上がるほど効き目が小さくなる」形 (−20·exp(−(PSNR−30)/4)) にして、容量は log2 で数える。
        /// PSNR と log2(容量) はほぼ比例するので、両方を直線で足すとスライダーを少し動かしただけで極端な設定に飛ぶ。
        /// 画質の伸びを頭打ちにすると、balance に応じた中間の設定が選ばれる
        /// (サンプルでは 0.2 → 10x10、0.5 → 6x6、0.8 → 4x4 付近)。
        /// </summary>
        public static float Score(long bytes, float psnr, float balance)
        {
            balance = Mathf.Clamp01(balance);
            float quality = -20f * Mathf.Exp(-(psnr - 30f) / 4f);
            return balance * quality - (1 - balance) * DbPerDoubling * Mathf.Log(Mathf.Max(1, bytes), 2);
        }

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

                    if (gmax >= 1f && gmax < 20f) grad++;
                    if (emax > 0.15f && lmax - lmin > 0.3f) edge++;
                    if (colors.Count < 200000) colors.Add(ch);
                }

            return new Features
            {
                width = W,
                height = H,
                variants = K,
                opaqueRatio = opaque / (float)Math.Max(1, W * H),
                gradientRatio = grad / (float)Math.Max(1, opaque),
                edgeRatio = edge / (float)Math.Max(1, opaque),
                distinctColors = colors.Count,
            };
        }

        /// <summary>画像の特徴と「品質とサイズのバランス」から最初の設定を決める。</summary>
        public static SpriteVariantBuildSettings InitialGuess(Features f, SpriteVariantBuildSettings baseSettings)
        {
            var s = baseSettings.Clone();
            CopyTuned(new SpriteVariantBuildSettings(), s);
            float b = Mathf.Clamp01(baseSettings.autoTuneBalance);
            int idx = b < 0.2f ? 4 : b < 0.4f ? 3 : b < 0.65f ? 2 : b < 0.85f ? 1 : 0;
            // グラデーションが多い画像は大きいブロックで縞が出やすいので 1 段細かくする
            if (f.gradientRatio > 0.3f && idx >= 2) idx--;
            s.indexBlock = IndexBlocks[idx];
            s.gridSize = f.distinctColors < 1500 ? 16 : f.distinctColors < 40000 ? 32 : 48;
            s.overlayTileSize = Mathf.Max(f.width, f.height) <= 256 ? 8 : 16;
            s.overlayBlock = AstcBlockSize.ASTC_8x8;
            return s;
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
            float balance = Mathf.Clamp01(settings.autoTuneBalance);
            result.features = Analyze(sources);
            var tried = new Dictionary<string, Trial>();
            Trial best = null;

            Trial Evaluate(SpriteVariantBuildSettings s)
            {
                string key = Label(s);
                if (tried.TryGetValue(key, out var done)) return done;
                if (result.trials.Count >= budget) return null;
                var run = s.Clone();
                run.measureQuality = true;
                SpriteVariantBuilder.SetProgressLabel(SVCLoc.T($"[自動調整 {result.trials.Count + 1}/{budget}] ", $"[Auto-tune {result.trials.Count + 1}/{budget}] "));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var data = SpriteVariantBuilder.BuildData(sources, sourcePaths, run, variantNames, out string log);
                float psnr = data.report.psnr.Length > 0 ? data.report.psnr.Average() : 0f;
                var t = new Trial
                {
                    number = result.trials.Count + 1,
                    label = key,
                    settings = s.Clone(),
                    bytes = data.report.TotalBytes,
                    psnr = psnr,
                    score = Score(data.report.TotalBytes, psnr, balance),
                    seconds = (float)sw.Elapsed.TotalSeconds,
                };
                tried[key] = t;
                result.trials.Add(t);
                if (best == null || t.score > best.score)
                {
                    best = t;
                    result.bestData = data;
                    result.bestLog = log;
                }

                return t;
            }

            try
            {
                Evaluate(InitialGuess(result.features, settings));

                // 1 項目ずつ、隣の値を試して良くなる方へ進む
                bool quality = balance >= 0.5f;
                var dims = new List<(string name, Func<SpriteVariantBuildSettings, int, SpriteVariantBuildSettings> step, bool preferUp)>
                {
                    ("index", (s, d) => Step(s, d, IndexBlocks, x => x.indexBlock, (x, v) => x.indexBlock = v), !quality),
                    ("grid", (s, d) => Step(s, d, GridSizes, x => x.gridSize, (x, v) => x.gridSize = v), quality),
                };
                if (settings.detectDifferences)
                {
                    dims.Add(("tile", (s, d) => Step(s, d, TileSizes, x => x.overlayTileSize, (x, v) => x.overlayTileSize = v), !quality));
                    dims.Add(("overlay", (s, d) => Step(s, d, OverlayBlocks, x => x.overlayBlock, (x, v) => x.overlayBlock = v), !quality));
                    dims.Add(("diff", (s, d) => Step(s, d, DiffThresholds, x => x.differenceThreshold, (x, v) => x.differenceThreshold = v), !quality));
                }

                foreach (var dim in dims)
                {
                    if (result.trials.Count >= budget) break;
                    foreach (int dir in dim.preferUp ? new[] { 1, -1 } : new[] { -1, 1 })
                    {
                        bool improved = false;
                        while (result.trials.Count < budget)
                        {
                            var next = dim.step(best.settings, dir);
                            if (next == null) break;
                            var before = best;
                            var t = Evaluate(next);
                            if (t == null || best == before) break;
                            improved = true;
                        }

                        if (improved) break; // 片方向で良くなったら逆方向は試さない
                    }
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

        static SpriteVariantBuildSettings Step<T>(SpriteVariantBuildSettings s, int dir, T[] values,
            Func<SpriteVariantBuildSettings, T> get, Action<SpriteVariantBuildSettings, T> set)
        {
            var cur = get(s);
            int i = Array.IndexOf(values, cur);
            if (i < 0)
            {
                // 一覧に無い値なら、いちばん近いものから始める
                i = 0;
                for (int j = 0; j < values.Length; j++)
                    if (Comparer<T>.Default.Compare(values[j], cur) <= 0) i = j;
            }

            int n = i + dir;
            if (n < 0 || n >= values.Length) return null;
            var r = s.Clone();
            set(r, values[n]);
            return r;
        }

        static string Label(SpriteVariantBuildSettings s) =>
            $"index {(int)s.indexBlock}x{(int)s.indexBlock}, palette {s.gridSize}, tile {s.overlayTileSize}, overlay {(int)s.overlayBlock}x{(int)s.overlayBlock}, diff {s.differenceThreshold:0.00}";

        public static string Describe(Trial t) =>
            $"{(t.best ? "★" : "  ")} #{t.number} {t.label}: {t.bytes:N0} B, {t.psnr:F2} dB, score {t.score:F2} ({t.seconds:F1}s)";
    }
}
