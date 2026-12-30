using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色違い画像群から「共通インデックス画像 + バリアント別 2D パレット」を生成し、.svcset ファイルに書き出す。
    ///
    /// 1. 全バリアントの (乗算済み) RGBA を連結した 4K 次元ベクトルを画素ごとに作る
    /// 2. G×G の SOM でそのベクトル群を 2 次元に埋め込み、各画素を連続座標 (u,v) に射影
    /// 3. 座標マップを平滑化 (ASTC で崩れにくくする)
    /// 4. インデックス画像 (RGB=u, A=v) を ASTC で実際に圧縮・展開し、
    ///    展開後の座標で最もよく元画像を再現するようにパレットを最小二乗で解き直す
    ///
    /// 外部のエディタ拡張からも使える:
    /// <code>
    /// var req = SpriteVariantBuilder.BuildRequest.Create(textures, "Assets/Out", "Jacket", settings);
    /// var result = SpriteVariantBuilder.Build(req);           // 1 件
    /// var results = SpriteVariantBuilder.BuildMany(requests); // 大量 (インポートをまとめて 1 回で行う)
    /// </code>
    /// メインスレッドから呼ぶこと (Unity の圧縮 API を使うため)。
    /// </summary>
    public static partial class SpriteVariantBuilder
    {
        /// <summary>面積の割合で決める判定の基準の面積 (16 x 16 画素)。ブロックが大きくても、許す画素の数はこの面積の割合で決める。</summary>
        public const int AreaRef = 16 * 16;

        /// <summary>共有の判定で、ブロックの辺 (つなぎ目になる一番外の 1 列) で許す差の倍率 (1 より小さい = 厳しい)。</summary>
        public static float EdgeStrictness = 0.8f;
        /// <summary>共有の判定で、ブロックの中心ほど差を許す度合い (中心で 1 + この値 倍)。中心付近の線画・輪郭の 1〜2 画素のぶれは目立ちにくいため。</summary>
        const float CenterLooseness = 1f;
        /// <summary>なだらかなグラデーションの多い絵で、インデックスを半調 (誤差拡散) にする (パレットを読む位置を丸めるときだけ)。</summary>
        internal static bool HalftoneIndex = true;
        /// <summary>
        /// 半調: インデックスを直接作り直すとき、混ぜ方で決めたマスの色へ目標の色を寄せる割合。0 = 画素ごとの元の色 (段の境目が出やすい)、
        /// 1 = 混ぜ方のとおり (圧縮で再現しきれず、かえってざらつく)。
        /// </summary>
        internal static float HalftoneBlend = 0.7f;
        /// <summary>半調の誤差の測り方: 画素ごとの差の重み (まわり 3 × 3 の平均の差は 1)。</summary>
        internal static float HalftonePixelWeight = 0.3f;
        /// <summary>誤差拡散で次の画素へ持ち越す誤差の上限 (色の成分ごと、0〜1)。</summary>
        internal static float HalftoneMaxCarry = 0.04f;
        /// <summary>半調にしない、輪郭・模様の強さ (となりとの色の差 ΔE)。</summary>
        internal static float HalftoneEdgeDE = 8f;
        /// <summary>半調にする画素の不透明度の下限 (半透明へのぼかしも、不透明度の段が見えるので混ぜる)。</summary>
        internal static float HalftoneMinAlpha = 0.05f;
        internal static bool HalftoneFinalSearch = true;
        /// <summary>インデックスのブロックを、色にしたあとの誤差で直接作り直すか (しなければ、入力を変えて何度も圧縮して選ぶ) と、最初・2 回目からの丁寧さ。</summary>
        internal static bool DirectIndex = true;
        internal static float DirectFirst = 0.3f, DirectNext = 0.3f;
        /// <summary>パレットを圧縮したあとに、展開した色でインデックスを選び直す度合い (0 = しない)。</summary>
        internal static float PostPaletteRefine = 0.3f;
        /// <summary>誤差拡散で選ぶマスの範囲 (狙いのマスから上下左右にこのマスまで)。</summary>
        internal static int HalftoneRadius = 1;
        /// <summary>共有の面のずれを見る窓の大きさ (画素)。</summary>
        internal static int FlatShiftWindow = 6;
        /// <summary>共有の面のずれの上限 (共有の許容誤差に対する倍率)。なめらかな所では、ブロックごとの 1 ΔE ほどの色のずれでも四角く見える。</summary>
        internal static float FlatShiftRatio = 0.3f;
        /// <summary>面のずれの割り引き: 共有先の模様の強さ (まわりとの差の平均 ΔE) がこれだけあると、ずれが半分に見える。</summary>
        internal const float FlatShiftMaskDE = 5f;
        /// <summary>補間しない (ポイント) とき・のりしろが無いとき、描く四角形の UV を区間の内側へ寄せる量 (アトラスのテクセル)。
        /// 区間の端の画素で UV の計算の誤差がとなりの区間のテクセルを読み、ブロックの境目に線が出るのを防ぐ。</summary>
        const float EdgeInset = 0.05f;

        /// <summary>差のマップによる線対称の共有でも、つなぎ目の目立ち度を調べる。</summary>
        public static bool RegionSeamCheck = true;

        /// <summary>差のマップによる共有のつなぎ目の上限の基準 (0 = 共有の許容誤差、1 = 線対称の許容度、2 = 2 つの平均)。</summary>
        public static int RegionSeamBase = 1;

        /// <summary>共有の判定で、ブロックの辺 (つなぎ目) を割り引かない色の差 (ΔE) でも調べる。</summary>
        public static bool EdgeRawCheck = true;

        // ---- 共有の判定を緩めるとき (「まとまった差の許容度」「ずれ・陰影の緩さ」= t)。下の値は t = 1 のとき
        /// <summary>まとまった差とみなす目立ち度 (共有の許容誤差の何倍)。t に比例して 1 → 2。</summary>
        const float NaturalObjectFactor = 2f;
        /// <summary>まとまった差とみなす画素の数 (16 x 16 の面積に対する割合。これを超えたら共有しない)。t に比例して 0 → 2 %。</summary>
        const float NaturalObjectArea = 0.02f;
        /// <summary>輪郭・模様の所とみなす、まわりとの差 (ΔE)。つなぎ目でここの色が大きく違うと、線が途切れて見える。</summary>
        const float NaturalLineContrast = 25f;
        /// <summary>つなぎ目で線が途切れる画素を、いくつまで許すか。</summary>
        const int NaturalSeamAllow = 1;
        /// <summary>色違いなしの圧縮で、縮小記録した所の、のりしろとキワのテクセルの重み (中のテクセルに対する倍率)。どちらも区間の境目に描かれるので、ここがずれると境目が見える。</summary>
        const float ShrunkPadWeight = 0.2f, ShrunkRimWeight = 2f;
        /// <summary>学習の種の候補どうしの間隔 (種 + 1 の候補と重ならないように) と、最初の 2 つの画質の差 (dB) がこれ未満なら残りを試さない線引き。</summary>
        const int SeedStep = 1000;
        const double SeedSpread = 0.2;
        /// <summary>FSR 1 とバイリニアの使い分けに waifu2x の拡大を使う、画素の数 (全色違いの合計) の上限。</summary>
        const long UpscaleChoicePixels = 8L << 20;
        /// <summary>全体の誤差・ずれの平均の上限を、何倍まで緩めるか (面のずれは、なじませで消える)。t に比例して 1 → 2。</summary>
        const float NaturalLooseness = 2f;

        /// <summary>作られるものが変わった版。入力ハッシュに入るので、画面だけの変更では上げない (全部作り直しになるため)。</summary>
        public const string BuilderVersion = "0.117.0";

        /// <summary>線対称の自動利用で、一致度がこれ未満の向きは対称とみなさない。</summary>
        public const float MinMirrorScore = 0.5f;

        /// <summary>
        /// もう一方の向きの対称線は、強い方の一致度のこの割合に届くときだけ使う。
        /// ベタ塗りや余白が多いだけの向き (左右対称のズボンの上下など) に境目を合わせると、境目を選べる余地が減って、かえって容量が増える。
        /// </summary>
        internal static float SecondMirrorRatio = 0.75f;

        /// <summary>パレットのセットの RDO で、1 画素あたりに増えてよい ΔE の 2 乗 (全部の色違いの和)。0 でも、見分けられない ΔE 0.3 までは許す。</summary>
        static float RdoLimit(float deltaE, int variants) => Mathf.Pow(Mathf.Max(RdoFloor, deltaE), 2) * variants;
        internal const float RdoFloor = 0.3f;

        /// <summary>縦・横の対称線の候補のうち、この向きを対称とみなすか。</summary>
        internal static bool UsesMirror(float score, float otherScore) => score >= MinMirrorScore && score >= otherScore * SecondMirrorRatio;

        /// <summary>1 セット分のビルド指定。</summary>
        public sealed class BuildRequest
        {
            /// <summary>色違い画像 (同じサイズ)。sourcePaths とどちらか一方を指定。</summary>
            public IList<Texture2D> sources;

            /// <summary>色違い画像のアセットパス (sources の代わり)。</summary>
            public IList<string> sourcePaths;

            /// <summary>出力先 (Assets/…/名前.svcset)。拡張子は省略可。</summary>
            public string outputPath;

            /// <summary>ビルド設定 (null なら既定値)。</summary>
            public SpriteVariantBuildSettings settings;

            /// <summary>色違いの名前 (null なら画像のファイル名)。</summary>
            public IList<string> variantNames;

            public static BuildRequest Create(IList<Texture2D> sources, string outputFolder, string setName,
                SpriteVariantBuildSettings settings = null, IList<string> variantNames = null) => new BuildRequest
            {
                sources = sources,
                outputPath = $"{outputFolder.TrimEnd('/')}/{setName}.{SvcSetFile.Extension}",
                settings = settings,
                variantNames = variantNames,
            };
        }

        public sealed class BuildOptions
        {
            /// <summary>元画像・設定が前回と同じなら作り直さない (ファイル先頭のハッシュで判定)。</summary>
            public bool skipIfUpToDate = true;

            /// <summary>進捗バーを出す (キャンセル可)。</summary>
            public bool showProgress = true;

            /// <summary>結果をコンソールに出す。</summary>
            public bool logResult = true;

            /// <summary>1 件の Build で失敗したとき例外を投げる (BuildMany では各 Result.error に入る)。</summary>
            public bool throwOnError = true;

            /// <summary>
            /// 並べ方 (縮小・拡大・共有・色違いごとのブロック) だけを決めて止める (ファイルは書かない)。
            /// Result.data に、区画のマップを描くのに要るもの (四角形・元画像・切り取り範囲) だけが入る。ビルド前の予測用。
            /// </summary>
            public bool layoutOnly;
        }

        public sealed class Result
        {
            public BuildRequest request;
            public string path;
            public SpriteVariantSet set;
            public SvcSetData data;
            public bool skipped;
            public Exception error;
            public string log;

            public bool Succeeded => error == null;
        }

        // ------------------------------------------------------------------ public API

        /// <summary>1 件ビルド。</summary>
        public static Result Build(BuildRequest request, BuildOptions options = null)
        {
            options = options ?? new BuildOptions();
            var r = BuildMany(new[] { request }, options)[0];
            if (r.error != null && options.throwOnError)
                throw r.error is OperationCanceledException ? r.error : new InvalidOperationException(r.error.Message, r.error);
            return r;
        }

        /// <summary>
        /// まとめてビルド。.svcset の書き出し中は AssetDatabase のインポートを止め、最後に 1 回でまとめてインポートする。
        /// 更新不要なもの (元画像・設定が同じ) は飛ばす。1 件失敗しても残りは続ける。
        /// </summary>
        public static List<Result> BuildMany(IEnumerable<BuildRequest> requests, BuildOptions options = null)
        {
            options = options ?? new BuildOptions();
            var list = requests.ToList();
            var results = new List<Result>(list.Count);
            s_showProgress = options.showProgress;
            bool cancelled = false;
            var total = System.Diagnostics.Stopwatch.StartNew();

            AssetDatabase.StartAssetEditing();
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var res = new Result { request = list[i] };
                    results.Add(res);
                    if (cancelled)
                    {
                        res.error = new OperationCanceledException();
                        continue;
                    }

                    s_progressPrefix = list.Count > 1 ? $"[{i + 1}/{list.Count}] " : "";
                    s_progressBase = i / (float)list.Count;
                    s_progressSpan = 1f / list.Count;
                    try
                    {
                        BuildOne(res, options);
                    }
                    catch (OperationCanceledException e)
                    {
                        res.error = e;
                        cancelled = true;
                    }
                    catch (Exception e)
                    {
                        res.error = e;
                        Debug.LogException(e);
                        if (e is BurstOps.WorkerStalledException) cancelled = true; // 残りも作れないので続けない
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing(); // ここでまとめてインポートされる
                if (s_showProgress) EditorUtility.ClearProgressBar();
                s_showProgress = false;
            }

            foreach (var r in results)
                if (r.error == null && r.path != null)
                    r.set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(r.path);

            if (options.logResult && list.Count > 1)
                Debug.Log($"[SpriteVariantCompressor] BuildMany: {results.Count(r => r.Succeeded && !r.skipped)} built, " +
                          $"{results.Count(r => r.skipped)} skipped, {results.Count(r => !r.Succeeded)} failed " +
                          $"({total.Elapsed.TotalSeconds:F1}s)");
            return results;
        }

        /// <summary>この内容でビルドしたときの入力ハッシュ (元画像のインポート結果 + 設定 + 版)。</summary>
        public static Hash128 ComputeInputHash(IList<string> sourcePaths, SpriteVariantBuildSettings settings,
            IList<string> variantNames)
        {
            settings = PlainDrawing.AsAsked(ColorMethod.Resolve(settings, sourcePaths));
            var h = new Hash128();
            h.Append(BuilderVersion);
            // useGpu は速さだけの設定なので、切り替えても作り直さない
            // 自動調整がオンなら、自動で決める項目は結果なので含めない
            bool tuned = settings.autoTune;
            var hs = tuned ? SpriteVariantAutoTuner.Normalize(settings) : settings.Clone();
            hs.useGpu = true;
            // 最適加工がオフなら、残してある 7 項目の値は使わない
            if (!hs.optimizeEnabled) hs.SetOptimize(0);
            // プリセットの GUID・固定は結果に関わらないので除く (値は入れてある)。固定は自動調整の結果だけ変える
            string keep = tuned && settings.keepFields != null ? string.Join(",", settings.keepFields.OrderBy(x => x, StringComparer.Ordinal)) : "";
            hs.presetGuid = "";
            hs.lockedFields.Clear();
            // 下限・上限は自動調整の結果だけ変える
            var bounds = settings.boundsResolved ?? settings.autoBounds;
            string bound = tuned && bounds != null && bounds.Count > 0
                ? string.Join(",", bounds.Select(x => $"{x.field}{(x.upper ? "<=" : ">=")}{x.value.ToString(System.Globalization.CultureInfo.InvariantCulture)}").OrderBy(x => x, StringComparer.Ordinal)) : "";
            hs.autoBounds.Clear();
            // 使っていない項目は文字列に入れない (結果に関わらないので、作り直しにならないように)
            string json = JsonUtility.ToJson(hs).Replace("\"presetGuid\":\"\",\"lockedFields\":[],\"autoBounds\":[],", "").Replace("\"useSkinning\":false,", "");
            // 持ち方は、決まった結果だけを見る
            json = MethodFields.Replace(json, "").Replace("\"sourceAntialias\":0,", "").Replace("\"leaveFsrToScreen\":false,", "").Replace("\"optimizeEnabled\":true,", "").Replace("\"optimizeEnabled\":false,", "");
            if (UsesShared(settings, sourcePaths.Count)) json += "shift5"; // カラーシフトで作られるものが変わった版 (カラーパレットのセットは作り直しにしない)
            else json = SharedFields.Replace(json, "");
            if (settings.HasBase && !UsesShared(settings, sourcePaths.Count)) json += "addon2"; // カラーパレットの追加の色違いだけ、作られるものが変わった版
            h.Append(json);
            if (keep.Length > 0) h.Append(keep);
            if (bound.Length > 0) h.Append(bound);
            h.Append(sourcePaths.Count);
            foreach (var p in sourcePaths)
            {
                h.Append(p);
                h.Append(AssetDatabase.GetAssetDependencyHash(p).ToString());
            }

            if (variantNames != null)
                foreach (var n in variantNames)
                    h.Append(n ?? "");
            return h;
        }

        static readonly System.Text.RegularExpressions.Regex SharedFields = new System.Text.RegularExpressions.Regex("\"shared(Tolerance|Middle|MapCell|MapFormat)\":[^,}]*,");
        static readonly System.Text.RegularExpressions.Regex MethodFields = new System.Text.RegularExpressions.Regex("\"(colorMethod|sharedBackground)\":[^,}]*,");

        /// <summary>色違い画像の名前の先頭から共通している部分 (区切り文字 _ - . 空白 は末尾から除く)。</summary>
        public static string CommonPrefix(IEnumerable<string> names)
        {
            string p = null;
            foreach (var n in names)
            {
                if (n == null) continue;
                if (p == null)
                {
                    p = n;
                    continue;
                }

                int i = 0;
                while (i < p.Length && i < n.Length && p[i] == n[i]) i++;
                p = p.Substring(0, i);
            }

            return (p ?? "").TrimEnd('_', '-', ' ', '.', '(', '[');
        }

        // ------------------------------------------------------------------ 1 件分
        static void BuildOne(Result res, BuildOptions options)
        {
            var req = res.request;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // ---- 入力の解決
            IList<Texture2D> sources = req.sources;
            IList<string> sourcePaths;
            if (sources != null && sources.Count > 0)
            {
                if (sources.Any(s => s == null)) throw new ArgumentException(SVCLoc.T("元画像に空の要素があります", "A source image is missing"));
                sourcePaths = sources.Select(AssetDatabase.GetAssetPath).ToList();
            }
            else if (req.sourcePaths != null && req.sourcePaths.Count > 0)
            {
                sourcePaths = req.sourcePaths;
                sources = sourcePaths.Select(p => AssetDatabase.LoadAssetAtPath<Texture2D>(p)
                    ?? throw new ArgumentException(SVCLoc.T("画像が見つかりません: ", "Image not found: ") + p)).ToList();
            }
            else throw new ArgumentException(SVCLoc.T("元画像がありません", "No source images"));

            if (string.IsNullOrEmpty(req.outputPath)) throw new ArgumentException(SVCLoc.T("出力先が空です", "Output path is empty"));
            string path = req.outputPath.Replace('\\', '/');
            if (!path.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)) path += "." + SvcSetFile.Extension;
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder))
                throw new ArgumentException(SVCLoc.T("出力フォルダが存在しません: ", "Output folder does not exist: ") + folder);
            res.path = path;

            var settings = (req.settings ?? new SpriteVariantBuildSettings()).Clone();
            SVCPresets.Resolve(settings);
            settings = ColorMethod.Resolve(settings, sourcePaths);
            var variantNames = Enumerable.Range(0, sources.Count)
                .Select(k => req.variantNames != null && k < req.variantNames.Count && !string.IsNullOrEmpty(req.variantNames[k])
                    ? req.variantNames[k]
                    : sources[k].name)
                .ToArray();

            // ---- 更新不要なら飛ばす
            var inputHash = ComputeInputHash(sourcePaths, settings, variantNames);
            if (settings.HasBase)
            {
                // ベースが作り直されたら、こちらも作り直す
                string basePath = AssetDatabase.GUIDToAssetPath(settings.baseSetGuid);
                if (!string.IsNullOrEmpty(basePath) && SvcSetFile.TryReadInputHash(basePath, out var baseHash))
                    HashUtilities.AppendHash(ref baseHash, ref inputHash);
            }

            if (options.skipIfUpToDate && SvcSetFile.TryReadInputHash(path, out var oldHash) && oldHash == inputHash)
            {
                res.skipped = true;
                res.log = "up to date";
                return;
            }

            if (string.IsNullOrEmpty(settings.subAssetPattern))
            {
                BuildResolved(res, options, sources, sourcePaths, settings, variantNames, inputHash, sw, null);
                return;
            }

            if (settings.HasBase && settings.useShift == true)
                throw new InvalidOperationException(SVCLoc.T("「カラーシフト」は複数の Sprite を入れるセットでは使えません", "\"Color Shift\" cannot be used with sub-assets"));

            // ---- 複数の Sprite: 組ごとにサブアセットを 1 枚にまとめて、それを色違い画像として作る
            var baseData = settings.HasBase ? SvcSetFile.ReadHeaderOnly(AssetDatabase.GUIDToAssetPath(settings.baseSetGuid)) : null;
            var parts = SubAssets.Compose(sources, sourcePaths, settings, baseData);
            parts.inputNames = variantNames;
            try
            {
                var names = parts.table.groups.Select(g => g.Length > 0 ? g : Path.GetFileNameWithoutExtension(path)).ToArray();
                BuildResolved(res, options, parts.textures, parts.paths, settings, names, inputHash, sw, parts);
            }
            finally
            {
                parts.Dispose();
            }
        }

        /// <summary>入力が決まったあとのビルドと書き出し。parts = 複数の Sprite を入れるとき (sources はまとめた画像)。</summary>
        static void BuildResolved(Result res, BuildOptions options, IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings,
            string[] variantNames, Hash128 inputHash, System.Diagnostics.Stopwatch sw, SubAssets.Composite parts)
        {
            string path = res.path;
            SvcSetData data;
            string log;
            settings = PlainDrawing.Resolve(settings, sources.Count);
            if (UsesShared(settings, sources.Count))
            {
                if (options.layoutOnly)
                    throw new InvalidOperationException(SVCLoc.T("カラーシフトでは、並べ方の予測は使えません (そのままビルドしてください)", "Layout prediction is not available with Color Shift (just build)"));
                Quality.Metric = settings.qualityMetric;
                BurstOps.Warm();
                if (settings.autoTune && !settings.HasBase) // 追加の色違いは、地図のほかに選ぶものが無い
                {
                    // 何通りか試して一番良い設定を使う。試行は拡大記録なしなので、使うなら選んだ設定で作り直す
                    var tune = SpriteVariantAutoTuner.Tune(sources, sourcePaths, settings, variantNames);
                    settings = tune.best;
                    (data, log) = (tune.bestData, tune.bestLog);
                    if (MeasuredRefine.Enabled(settings)) data = BuildShared(sources, sourcePaths, settings, variantNames, out log);
                    data.settings = ColorMethod.AsAsked(settings);
                    data.report.autoTune = tune.Summary();
                    log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", data.report.autoTune) + "\n" + log;
                }
                else data = BuildShared(sources, sourcePaths, settings, variantNames, out log);

                log += MeasureEnlarged(data, sources, settings);
                ReturnBorrowedIndex(data);
                Flip.ClearCache();
                BurstOps.ClearPool();
                WriteResult(res, options, data, log, settings, inputHash, sw);
                return;
            }

            if (options.layoutOnly)
            {
                // ビルド前の予測: 並べ方だけ (自動調整はしない。ファイルも書かない)
                s_layoutOnly = true;
                try
                {
                    data = BuildDataOnce(sources, sourcePaths, settings, variantNames, out log);
                }
                finally
                {
                    s_layoutOnly = false;
                }

                AttachParts(data, parts);
                res.data = data;
                res.log = log;
                res.skipped = true;
                return;
            }

            if (settings.autoTune)
            {
                // 自動調整: 何通りか試して一番良い設定のビルド結果を使う
                var tune = SpriteVariantAutoTuner.Tune(sources, sourcePaths, settings, variantNames);
                data = tune.bestData;
                // 縮小率・拡大記録・ダイシングの大きさ・パレットの位置を丸めるかを自動調整が変えたら、書き出す設定のハッシュにする (元の設定のままだと、次も「作り直しが必要」になる)
                if (tune.best.downscale != settings.downscale || tune.best.magnifyComplexAreas != settings.magnifyComplexAreas || tune.best.diceBlockSize != settings.diceBlockSize || tune.best.snapPaletteCoords != settings.snapPaletteCoords)
                    inputHash = ComputeInputHash(parts?.sourcePaths ?? sourcePaths, tune.best, parts?.inputNames ?? variantNames);
                settings = tune.best;
                data.settings = settings;
                data.report.autoTune = tune.Summary();
                log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", data.report.autoTune) + "\n" + tune.bestLog;
                if (MeasuredRefine.Enabled(settings))
                {
                    // 描き戻した誤差で拡大を選ぶときは 2 回作る (試すときは拡大なし)。選んだ設定で作り直す
                    // 拡大を選ぶ 1 回目は、自動調整が決めた判定精度で (設定の判定精度は使わない)
                    var auto = data.report.autoTune;
                    var best = settings.Clone();
                    best.precision = tune.judgePrecision;
                    string lg = null;
                    data = MeasuredRefine.Build(best, () => BuildDataOnce(sources, sourcePaths, best, variantNames, out lg));
                    data.settings = settings;
                    data.report.autoTune = auto;
                    log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", auto) + "\n" + lg;
                }
                else if (tune.fast)
                {
                    // 一番良かったのが速い試行 (ASTC の圧縮品質を下げた) なので、書き出す品質で作り直す
                    var auto = data.report.autoTune;
                    data = BuildDataOnce(sources, sourcePaths, settings, variantNames, out string lg);
                    data.settings = settings;
                    data.report.autoTune = auto;
                    log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", auto) + "\n" + lg;
                }
            }
            else
            {
                string lg = null;
                data = MeasuredRefine.Build(settings, () => BuildDataOnce(sources, sourcePaths, settings, variantNames, out lg));
                log = lg;
            }

            log += MeasureEnlarged(data, sources, settings);
            AttachParts(data, parts);
            if (settings.useSkinning && parts == null && !data.IsAddOn) CustomMesh.CaptureFromSources(data, sources);
            WriteResult(res, options, data, log, settings, inputHash, sw);
        }

        /// <summary>できた中身をファイルに書いてインポートする。</summary>
        static void WriteResult(Result res, BuildOptions options, SvcSetData data, string log, SpriteVariantBuildSettings settings, Hash128 inputHash, System.Diagnostics.Stopwatch sw)
        {
            string path = res.path;
            data.settings = PlainDrawing.AsAsked(data.settings);
            data.settings.NormalizeOptimize();
            data.inputHash = inputHash.ToString();
            data.report.buildSeconds = (float)sw.Elapsed.TotalSeconds;
            data.buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            Progress(SVCLoc.T("書き出し中", "Writing"), 0.97f);

            // 編集用の画像から取り込んだ Physics Shape・ピボットは、作り直しても残す
            KeepEdits(path, data);

            SvcSetFile.Write(path, data);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); // StartAssetEditing 中は予約だけされる

            res.data = data;
            res.log = log + Describe(data);
            if (options.logResult)
                Debug.Log($"[SpriteVariantCompressor] {Path.GetFileName(path)} ({sw.Elapsed.TotalSeconds:F1}s)\n{res.log}");
        }

        /// <summary>できたデータにサブアセットの情報を入れて、四角形の数・容量の内訳・比べる相手を Sprite ごとに数え直す。</summary>
        static void AttachParts(SvcSetData data, SubAssets.Composite parts)
        {
            if (parts == null) return;
            data.parts = parts.parts;
            data.partsWidth = parts.width;
            data.partsHeight = parts.height;
            data.partMissing = SubAssets.Missing(parts.table);
            data.partSourcePaths = parts.sourcePaths.ToArray();
            data.partSourceGuids = parts.sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray();
            data.physicsShape = null; // まとめた画像のものは使わない (Sprite ごとに parts に入っている)
            data.physicsShapeCounts = null;
            if (data.isPreview) return;
            var r = data.report;
            // 目安は元画像を 1 枚ずつ圧縮したもの (まとめた画像のすき間を含めない)
            r.baselineBytesTotal = parts.table.images.Sum(g => data.parts.Where((_, n) => g[n] >= 0).Sum(p => (long)SVCFormats.Bytes(data.settings.baselineBlock, p.w, p.h)));
            r.baselineDrawPixels = parts.sources.Sum(SpriteMeshPixels) / Math.Max(1, data.VariantCount);
            r.indexQuads = DicedSprite.QuadCount(data);
            RefreshMeshStats(data);
        }

        /// <summary>サブアセットの Pixels Per Unit・ピボット・Physics Shape (元画像の Sprite とウィンドウの設定から)。</summary>
        internal static void PartSpriteInfo(Texture2D tex, SvcPart p, SpriteVariantBuildSettings s, Color32[][] variants)
        {
            GetSpriteInfo(tex, p.w, p.h, out var pivotPx, out float ppu);
            p.ppu = s.pixelsPerUnit > 0 ? s.pixelsPerUnit : ppu;
            p.pivot = s.pivot != SVCPivot.Source ? PivotFraction(s.pivot, s.customPivot) : new Vector2(pivotPx.x / p.w, pivotPx.y / p.h);
            if (!s.generatePhysicsShape) return;
            var shape = GetSourcePhysicsShape(tex, p.w, p.h);
            if (shape == null || shape.Count == 0)
            {
                var half = new Vector2(p.w * 0.5f, p.h * 0.5f);
                shape = TextureUtil.GenerateOutline(UnionAlpha(variants, new RectInt(0, 0, p.w, p.h), p.w), p.w, p.h)?.Select(q => q.Select(v => v + half).ToArray()).ToList();
            }

            if (shape == null) return;
            p.shapeCounts = shape.Select(q => q.Length).ToArray();
            p.shape = shape.SelectMany(q => q.SelectMany(v => new[] { v.x, v.y })).ToArray();
        }

        [ThreadStatic] static bool s_layoutOnly;

        /// <summary>ダイシングのブロックの大きさの指定 → 実際の一辺 (圧縮のブロックの倍数からのりしろを引いたもの)。</summary>
        public static int DiceBlockActual(int requested, int formatBlock) => DiceLayout.CellSize(requested, formatBlock) - DiceLayout.Pad;

        /// <summary>のりしろの合計 (SpriteVariantBuildSettings.Padding) を指定したときの、ダイシングのブロックの実際の一辺。</summary>
        public static int DiceBlockActual(int requested, int formatBlock, int pad)
        {
            int b = Math.Max(1, formatBlock);
            return Math.Max(b, (requested + pad + b - 1) / b * b) - pad;
        }

        /// <summary>診断用: null 以外なら、線対称の並びで対称な相手と比べた値を書く。</summary>
        public static System.Text.StringBuilder ShareDiagnostics { get => DiceLayout.ShareDiag; set => DiceLayout.ShareDiag = value; }

        /// <summary>
        /// 画像を読み込んで .svcset の中身を作る (ファイルには書かない)。Build と同じく、拡大記録を使う設定なら 2 回作る。
        /// 自動調整はしない (設定のまま作る)。
        /// </summary>
        public static SvcSetData BuildData(IList<Texture2D> sources, IList<string> sourcePaths,
            SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            BurstOps.Warm();
            string lg = null;
            settings = PlainDrawing.Resolve(ColorMethod.Resolve(settings, sourcePaths), sources.Count);
            if (UsesShared(settings, sources.Count))
            {
                Quality.Metric = settings.qualityMetric;
                var shared = BuildShared(sources, sourcePaths, settings, variantNames, out logText);
                logText += MeasureEnlarged(shared, sources, settings);
                ReturnBorrowedIndex(shared);
                Flip.ClearCache();
                BurstOps.ClearPool();
                shared.settings = PlainDrawing.AsAsked(shared.settings);
                return shared;
            }

            var data = MeasuredRefine.Build(settings, () => BuildDataOnce(sources, sourcePaths, settings, variantNames, out lg));
            lg += MeasureEnlarged(data, sources, settings);
            Flip.ClearCache();
            BurstOps.ClearPool();
            data.settings = PlainDrawing.AsAsked(data.settings);
            logText = lg;
            return data;
        }

        /// <summary>手動で選んだパレットの圧縮を細かくする、なめらかな所の境目の線の割合の下限。</summary>
        const float ManualBandLimit = 0.01f;

        /// <summary>中身を 1 回だけ作る (拡大記録を描き戻した誤差で選ぶときは、MeasuredRefine.Build から 2 回呼ばれる)。</summary>
        internal static SvcSetData BuildDataOnce(IList<Texture2D> sources, IList<string> sourcePaths,
            SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            int K = sources.Count;
            int D = 4 * K;
            Quality.Metric = settings.qualityMetric;
            // 拡大記録を描き戻した誤差で選ぶときの 1 回目は、崩れを見るためだけに作る: 画質は測らない。
            // 判定精度 100 未満なら ASTC の圧縮品質を下げ、50 未満ならパレットとインデックスの見直しと、圧縮し直しての確かめも省いて速くする
            // (どちらも 1 回目の崩れが大きめに出て、拡大する所が増える)
            bool judgeOnly = MeasuredRefine.Current != null && MeasuredRefine.Current.pass1;
            bool quickJudge = judgeOnly && settings.precision < 50;
            if (judgeOnly)
            {
                settings = settings.Clone();
                settings.compressionQuality = settings.JudgeCompressionQuality(settings.precision);
                if (quickJudge) settings.paletteRefinePasses = 0;
                settings.measureQuality = false;
                settings.measureBaseline = false;
            }

            // のりしろ: 追加の色違いはベースの区間をそのまま使うので関係しない
            DiceLayout.Pad = settings.Padding;
            DiceLayout.FineWidths = settings.noVariants;
            // 描くときの補間 (縮小率の縮小・引き伸ばしを合わせる)
            Downscaler.easu = settings.filterMode == SVCFilter.Easu;
            Downscaler.shape = settings.noVariants;
            s_quadCostScale = settings.lz4AwareCost ? Lz4QuadRatio / Lz4IndexRatio : 1;
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double lastLap = 0;
            void Lap(string stage)
            {
                double now = sw.Elapsed.TotalSeconds;
                log.AppendLine($"  {stage}: {now - lastLap:F2}s");
                lastLap = now;
            }
            {
                // ---------------------------------------------------------- read
                Progress(SVCLoc.T("元画像を読み込み中", "Reading sources"), 0.02f);
                var src = new Color32[K][];
                int W = 0, H = 0;
                for (int k = 0; k < K; k++)
                {
                    src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                    if (k == 0)
                    {
                        W = w;
                        H = h;
                    }
                    else if (w != W || h != H)
                    {
                        throw new InvalidOperationException(SVCLoc.T("画像サイズが一致しません", "Image sizes differ") +
                            $": {sources[0].name} {W}x{H} / {sources[k].name} {w}x{h}");
                    }
                }

                // ---------------------------------------------------------- 元画像の手直し。以後の「元画像」はこの手直しした画像
                if (settings.retouch != null && settings.retouch.Count > 0)
                {
                    foreach (var r in settings.retouch)
                        if (Retouch.Check(r, W, H) is string bad) log.AppendLine($"  retouch skipped: {r.tool} ({r.x}, {r.y}): {bad}");
                    System.Threading.Tasks.Parallel.For(0, K, k => src[k] = Retouch.Apply(src[k], W, H, settings.retouch, k));
                    Lap($"retouch ({settings.retouch.Count})");
                }

                if (AntiAlias.Strength(settings) > 0)
                {
                    for (int k = 0; k < K; k++) src[k] = AntiAlias.Source(src[k], W, H, sources[k], settings, k);
                    Lap("smooth jagged edges");
                }

                // ---------------------------------------------------------- 縮小 (「縮小率」。追加の色違いはベースと同じ)
                var srcHi = src;
                int Whi = W, Hhi = H;
                float ds = 1f;
                var dsMethod = SVCDownscale.Fit;
                DetailSource detail = null;
                float[] downscalePsnr = null;
                {
                    var bs = settings.HasBase ? BaseSettings(settings.baseSetGuid) : settings;
                    ds = Mathf.Clamp(bs?.downscale ?? 1f, 0.1f, 1f);
                    if (bs != null) dsMethod = bs.downscaleMethod;
                    if (ds < 0.999f)
                    {
                        Progress(SVCLoc.T("元画像を縮小中", "Downscaling sources"), 0.022f);
                        int nw, nh;
                        var fbk = MeasuredRefine.Current;
                        if (fbk != null && !fbk.pass1 && fbk.small != null)
                            (src, nw, nh, detail, downscalePsnr) = (fbk.small, fbk.smallW, fbk.smallH, fbk.detail, fbk.downscalePsnr);
                        else
                        {
                            var pm = src.Select(Downscaler.Premul).ToArray();
                            float[][] smoothed = null, smoothWeight = null;
                            // FSR 1 で描くとき: 階段・点線になった線を先にならす (そのまま縮小すると、EASU が段や濃淡のむらを強める)
                            if (EdgeSmooth.Enabled && Downscaler.easu && bs.downscaleMethod != SVCDownscale.Nearest)
                            {
                                smoothed = new float[K][];
                                smoothWeight = new float[K][];
                                for (int k = 0; k < K; k++) pm[k] = EdgeSmooth.Apply(pm[k], W, H, out smoothed[k], out smoothWeight[k], keep: Retouch.Keep(W, H, settings.retouch, k));
                                Lap("smooth along lines for FSR 1");
                            }

                            // カラーシフト: 縮小した絵は渡されたものを使う (専用のブロックは、縮小した絵の画素に合わせて並べてある)
                            if (settings.presetSmall != null) (src, nw, nh) = (new[] { (Color32[])settings.presetSmall.Clone() }, settings.presetSmallW, settings.presetSmallH);
                            else src = Downscaler.Apply(pm, smoothWeight, W, H, ds, bs.downscaleMethod, out nw, out nh);
                            // 縮小で失われた分 (縮小して描き戻した絵と元の差)。拡大記録で取り戻す所を選ぶのと、品質レポートに使う
                            // 拡大記録のテクセル: バイリニアで描くなら、線に沿ってならす前の元画像から作る (ならすのは FSR 1 のためなので、
                            // 細かい文字がかすれるだけになる)。FSR 1 で描くなら、ならした絵から、FSR 1 で描いた結果が合うように作る
                            detail = new DetailSource
                            {
                                hi = pm, raw = smoothed != null && settings.MagnifiedIsBilinear ? srcHi.Select(Downscaler.Premul).ToArray() : pm, hw = W, hh = H, smoothed = smoothed,
                                easuScale = Downscaler.easu && !settings.MagnifiedIsBilinear ? settings.EasuScale : 0,
                            };
                            downscalePsnr = detail.MeasureLoss(src, nw, nh);
                            log.AppendLine($"  downscale {ds:0.###} ({bs.downscaleMethod}): {W}x{H} -> {nw}x{nh}, PSNR vs original {string.Join(", ", downscalePsnr.Select(v => v.ToString("F2")))} dB");
                            if (fbk != null) (fbk.small, fbk.smallW, fbk.smallH, fbk.detail, fbk.downscalePsnr) = (src, nw, nh, detail, downscalePsnr);
                        }

                        W = nw;
                        H = nh;
                    }
                    else ds = 1f;
                }

                // ---------------------------------------------------------- 追加の色違い: ベースのインデックスを使う
                var bi = settings.HasBase ? LoadBase(settings.baseSetGuid, W, H) : null;

                // ---------------------------------------------------------- 位置ズレの確認・補正
                // 色違いの位置がずれていれば 1 枚目に合わせ、全部が入るように周りに透明な余白を足す。
                // 以後の「元画像」はこの合わせた画像 (目安の画質・大きさだけは元画像そのものと比べる)
                int Ws = W, Hs = H;
                var rawSrc = src;
                int[] alignOx = null, alignOy = null;
                string alignNote = null;
                if (bi != null && bi.data.report.alignOffsets != null && bi.data.report.alignOffsets.Length >= 2)
                {
                    // 追加の色違い: ベースの 1 枚目と同じ位置に置く
                    int bx = bi.data.report.alignOffsets[0], by = bi.data.report.alignOffsets[1];
                    var placed = new Color32[K][];
                    int nw = bi.data.report.sourceWidth, nh = bi.data.report.sourceHeight;
                    for (int k = 0; k < K; k++)
                    {
                        placed[k] = new Color32[nw * nh];
                        for (int y = 0; y < H && y + by < nh; y++)
                            Array.Copy(src[k], y * W, placed[k], (y + by) * nw + bx, Math.Min(W, nw - bx));
                    }

                    src = placed;
                    W = nw;
                    H = nh;
                    alignOx = Enumerable.Repeat(bx, K).ToArray();
                    alignOy = Enumerable.Repeat(by, K).ToArray();
                }
                else if (bi == null && settings.alignVariants && K >= 2 && !SubAssets.IsComposite(sourcePaths[0])) // サブアセットをまとめた画像は、全体を一度にはずらせない
                {
                    Progress(SVCLoc.T("位置ズレを確認中", "Checking alignment"), 0.025f);
                    var fbAlign = MeasuredRefine.Current;
                    int[] dx = fbAlign?.alignX, dy = fbAlign?.alignY;
                    if (dx == null) VariantAligner.Detect(src, W, H, out dx, out dy);
                    if (fbAlign != null) (fbAlign.alignX, fbAlign.alignY) = (dx, dy);
                    if (dx.Any(v => v != 0) || dy.Any(v => v != 0))
                    {
                        src = VariantAligner.Apply(src, W, H, dx, dy, out int nw, out int nh, out alignOx, out alignOy);
                        var moved = Enumerable.Range(1, K - 1).Where(k => dx[k] != 0 || dy[k] != 0)
                            .Select(k => $"{(variantNames != null && k < variantNames.Count ? variantNames[k] : "#" + k)} ({dx[k]:+0;-0;0}, {dy[k]:+0;-0;0})").ToList();
                        alignNote = SVCLoc.T($"位置ズレを補正: {string.Join("、", moved)} → {nw} x {nh}", $"Alignment fixed: {string.Join(", ", moved)} -> {nw} x {nh}");
                        log.AppendLine("  " + alignNote);
                        W = nw;
                        H = nh;
                    }
                    else alignNote = SVCLoc.T("位置ズレなし", "No misalignment");
                }
                int G = bi != null ? bi.data.gridSize : Mathf.Clamp(settings.gridSize, 4, 128);

                int K0 = K, W0 = W, H0 = H;
                var orig = src;
                Vector2 alignShift0 = alignOx != null ? new Vector2(alignOx[0], alignOy[0]) : Vector2.zero; // 1 枚目の元画像の左下

                // パレットを使わずに素直に描く (色違いが 1 枚で、作る予定もないとき)
                bool plain = bi == null && settings.noVariants && K0 == 1;

                // ---------------------------------------------------------- crop (元画像の座標。画像の外にはみ出してもよい)
                RectInt crop = new RectInt(0, 0, W, H);
                if (bi != null) crop = bi.data.report.indexRect;
                else
                {
                    if (settings.cropToContent)
                    {
                        int minX = W, minY = H, maxX = -1, maxY = -1;
                        for (int y = 0; y < H; y++)
                            for (int x = 0; x < W; x++)
                            {
                                int i = y * W + x;
                                bool any = false;
                                for (int k = 0; k < K && !any; k++) any = src[k][i].a > 0;
                                if (!any) continue;
                                if (x < minX) minX = x;
                                if (x > maxX) maxX = x;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }

                        if (maxX < 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));
                        // バイリニア用に 1px 余白
                        minX = Math.Max(0, minX - 1);
                        minY = Math.Max(0, minY - 1);
                        maxX = Math.Min(W - 1, maxX + 1);
                        maxY = Math.Min(H - 1, maxY + 1);
                        crop = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
                    }

                    // 幅・高さを 4 の倍数に広げる (PC 向けの BC7 などブロック圧縮のため)
                    crop = AlignTo4(crop, W, H);
                }

                RectInt indexRect = crop;

                // ---------------------------------------------------------- 作業用の画像 (切り取った範囲)
                // 以後は crop = (0, 0, W, H) の画像として扱う。元画像の座標との対応は o2w / wOrig で持つ
                int cwW = crop.width, chW = crop.height;
                {
                    var work = new Color32[K][];
                    for (int k = 0; k < K; k++)
                    {
                        work[k] = new Color32[cwW * chW];
                        // 4 の倍数に広げて画像の外に出た所は、端の画素をコピーする (テクスチャの Clamp と同じ。端で切れている絵が、端で薄くならない)
                        for (int y = 0; y < chW; y++)
                        {
                            int sy = Mathf.Clamp(y + crop.y, 0, H - 1);
                            for (int x = 0; x < cwW; x++)
                            {
                                int sx = Mathf.Clamp(x + crop.x, 0, W - 1);
                                work[k][y * cwW + x] = src[k][sy * W + sx];
                            }
                        }
                    }

                    src = work;
                }

                // 対称線を探す範囲の幅 (左下から): カラーシフトでは基準の絵、サブアセットをまとめた画像では左端の列 (対称なサブアセットだけを、対称線をそろえて並べてある)
                int mirrorAreaW = settings.mirrorAreaW > 0 ? Math.Min(cwW, settings.mirrorAreaW) : cwW;
                if (SubAssets.MirrorWidth(sources[0]) is int partsW && partsW > 0) mirrorAreaW = Mathf.Clamp(Mathf.RoundToInt(partsW * (float)Ws / Whi) - crop.x, 1, cwW);

                // ---------------------------------------------------------- 縮小したときの元の解像度 (拡大記録のブロックで細かさを取り戻す)
                if (MeasuredRefine.Current != null && MeasuredRefine.Current.asked == null)
                    MeasuredRefine.Current.asked = Enumerable.Range(0, K).SelectMany(k => Retouch.Magnify(Whi, Hhi, settings.retouch, k).Select(r => new Rect(
                        r.x * Ws / Whi + (alignOx?[k] ?? 0) - crop.x, (float)(Hhi - r.yMax) * Hs / Hhi + (alignOy?[k] ?? 0) - crop.y, (float)r.width * Ws / Whi, (float)r.height * Hs / Hhi))).ToArray();
                // 手直しの own: この色違い専用のブロックにする (縮小の記録はブロックごと使うので、しないようにする)
                settings.ownEdits = plain || K < 2 || K > DiceLayout.MaxVariantBlocks ? null : Enumerable.Range(0, K).SelectMany(k => Retouch.Rects("own", Whi, Hhi, settings.retouch, k).Select(r =>
                {
                    float kx = Ws / (float)Whi, ky = Hs / (float)Hhi, dx = (alignOx?[k] ?? 0) - crop.x, dy = (alignOy?[k] ?? 0) - crop.y;
                    int x0 = Mathf.Clamp(Mathf.FloorToInt(r.xMin * kx + dx), 0, cwW - 1), y0 = Mathf.Clamp(Mathf.FloorToInt((Hhi - r.yMax) * ky + dy), 0, chW - 1);
                    int x1 = Mathf.Clamp(Mathf.CeilToInt(r.xMax * kx + dx), x0 + 1, cwW), y1 = Mathf.Clamp(Mathf.CeilToInt((Hhi - r.yMin) * ky + dy), y0 + 1, chW);
                    return new SVCBlockEdit { kind = SVCEditKind.VariantOwn, variant = k, x = x0, y = y0, w = x1 - x0, h = y1 - y0 };
                })).SelectMany(e =>
                {
                    var keep = e.Clone();
                    (keep.kind, keep.on, keep.variant) = (SVCEditKind.Shrink, false, -1);
                    return new[] { e, keep };
                }).ToList();
                // 等倍・縮小の記録も waifu2x に合わせるか。拡大記録を選ぶ 1 回目 (崩れを見るためだけに作る) では、合わせてずれた分を崩れに数えないように、しない
                bool hintAll = settings.upscaleHint > 0 && bi == null && settings.filterMode != SVCFilter.Point && !judgeOnly && (long)Whi * Hhi * K <= UpscaleChoicePixels;
                bool useHint = hintAll || settings.upscaleHint > 0 && settings.magnifyComplexAreas && bi == null && settings.filterMode != SVCFilter.Point;
                if (detail != null && (bi != null || !settings.magnifyComplexAreas && !useHint)) detail = null; // 拡大記録も waifu2x も使わないなら要らない
                if (detail == null && useHint) // 縮小しないとき: 元画像そのものから作る
                {
                    var pm = srcHi.Select(Downscaler.Premul).ToArray();
                    detail = new DetailSource { hi = pm, raw = pm, hw = Whi, hh = Hhi };
                }

                if (detail != null)
                {
                    if (useHint)
                    {
                        detail.up = detail.raw.Select(f => Upscaler.Get(f, Whi, Hhi)).ToArray();
                        detail.hint = Mathf.Min(0.95f, settings.upscaleHint / 100f);
                        if (detail.up.Any(u => u == null)) detail.up = null;
                        detail.whole = hintAll;
                        detail.easu2x = settings.filterMode == SVCFilter.Easu && settings.EasuScale >= 0.5f;
                    }

                    detail.clampEdge = alignOx == null; // 位置ズレを直した絵は、まわりに透明な余白を足してある
                    detail.sx = Whi / (double)Ws;
                    detail.sy = Hhi / (double)Hs;
                    detail.offX = Enumerable.Range(0, K).Select(k => crop.x - (alignOx?[k] ?? 0)).ToArray();
                    detail.offY = Enumerable.Range(0, K).Select(k => crop.y - (alignOy?[k] ?? 0)).ToArray();
                    if (MeasuredRefine.Current != null && settings.magnifyPattern > 0 && MeasuredRefine.Current.pattern == null)
                        MeasuredRefine.Current.pattern = detail.ToWork(detail.hi.Select(f => FinePattern.Map(f, Whi, Hhi)).ToArray(), cwW, chW).Select(v => v / K).ToArray();
                    if (MeasuredRefine.Current != null && detail.errHi != null) MeasuredRefine.Current.detailLoss = detail.Loss(cwW, chW);
                    if (MeasuredRefine.Current != null && detail.smoothed != null) MeasuredRefine.Current.smoothed = detail.ToWork(detail.smoothed, cwW, chW);
                }

                // ---------------------------------------------------------- 画像の最適加工 (ノイズ・ディザを均し、ほぼ同じ色をそろえる)
                // なだらかなグラデーションの多い絵か (インデックスを半調にするかの目安。最適加工の前の作業用の画像で測る)
                float gentleShare = 0;
                bool gentleImage = false;
                if (HalftoneIndex && bi == null && !settings.noVariants)
                {
                    var fbGentle = MeasuredRefine.Current;
                    if (fbGentle?.gentle != null) (gentleImage, gentleShare) = fbGentle.gentle.Value;
                    else gentleImage = IsGentleImage(src, cwW, chW, out gentleShare);
                    if (fbGentle != null) fbGentle.gentle = (gentleImage, gentleShare);
                }

                var preOptimize = src;
                // 最適加工は、拡大を描き戻した誤差で選ぶときの 2 回目では 1 回目の結果を使う (同じ設定・同じ画像なので同じになる)
                var fbOpt = MeasuredRefine.Current;
                if (settings.OptimizesSource && bi == null && fbOpt != null && !fbOpt.pass1 && fbOpt.optimized != null &&
                    fbOpt.optimized.Length == src.Length && fbOpt.optimized.Select(a => a.Length).SequenceEqual(src.Select(a => a.Length)))
                {
                    src = fbOpt.optimized.Select(a => (Color32[])a.Clone()).ToArray();
                    log.Append(fbOpt.optimizedLog);
                    Lap("optimize images (reused)");
                }
                else if (settings.OptimizesSource && bi == null)
                {
                    int logAt = log.Length;
                    Progress(SVCLoc.T("画像を最適加工中", "Optimizing images"), 0.02f);
                    float mirrorDE = settings.reuseBlocks && settings.meshType != SVCMeshType.FullRect ? settings.optimizeMirrorDeltaE : 0f;
                    if (settings.optimizeSmoothDeltaE > 0 || mirrorDE > 0) src = OptimizeImages(src, cwW, chW, settings.optimizeSmoothDeltaE, mirrorDE, mirrorAreaW);
                    if (settings.optimizeSmoothDeltaE > 0 && LastGentleShare >= GentleShare)
                        log.AppendLine(SVCLoc.T($"  最適加工: なだらかなグラデーションが多い ({LastGentleShare:P0}) ので、その箇所の細かな揺れ (ディザの役) は均さなかった",
                            $"  optimization: mostly gentle gradients ({LastGentleShare:P0}), so their fine variation (acting as dither) was kept"));
                    if (settings.RemovesStray)
                    {
                        RemoveStrayPixels(src, cwW, chW, settings.optimizeStrayDeltaE, out int strayMix, out int strayRare);
                        log.AppendLine(SVCLoc.T($"  最適加工: 3 色の混合点 {strayMix}・珍しい色の点 {strayRare} 画素を、まわりの色で塗った", $"  optimization: filled {strayMix} three-color mix points and {strayRare} rare-color dots with surrounding colors"));
                    }

                    if (settings.optimizeFlatDeltaE > 0)
                    {
                        int flatPx = SmoothFlatNoise(src, cwW, chW, settings.optimizeFlatDeltaE);
                        log.AppendLine(SVCLoc.T($"  最適加工: わずかなノイズを均した画素 {flatPx}", $"  optimization: smoothed faint noise in {flatPx} pixels"));
                    }

                    if (fbOpt != null && fbOpt.pass1)
                    {
                        fbOpt.optimized = src.Select(a => (Color32[])a.Clone()).ToArray();
                        fbOpt.optimizedLog = log.ToString(logAt, log.Length - logAt);
                    }
                    Lap("optimize images");
                }

                // 輪郭 (Physics Shape 用) は切り取った範囲の座標で作る
                // (最適加工の前の不透明度で作る: 輪郭のガタつきを整えても、Physics Shape・メッシュの輪郭は変わらない)
                byte[] outlineAlpha = bi != null ? null : UnionAlpha(preOptimize, new RectInt(0, 0, cwW, chW), cwW);

                // ---------------------------------------------------------- ダイシング
                // 作業用の画像をブロックに分け、どれかの色違いで不透明な画素があるブロックだけを、上下左右 1px の
                // のりしろ付きでアトラスに詰める。のりしろはバイリニアでとなりのブロックの色を拾わないため
                // 詰めないときも、透明な所をなるべく描かないよう、帯ごとの区間でメッシュを作る (画像はそのまま)
                DiceLayout dice;
                int[] meshRects;
                string mirrorNote = null, gridNote = null;
                if (bi != null)
                {
                    dice = DiceLayout.FromData(bi.data);
                    meshRects = bi.data.meshRects;
                }
                else
                {
                    // 線対称利用: 縦・横の対称線を探す。画素の境目にある対称線なら、ブロックの境目を対称線に合わせる
                    // (反対側のブロックを反転して共有しやすくなる)。見つからない向きは境目の位置を総当たりで決める
                    int fixX = -1, fixY = -1; // 対称線 (作業用の画像の画素 i の相手 = fix − i。-1 = なし)
                    // 共有するなら、対称線を自動で探す (縮小した画像での粗い比較から詰めるので速い)
                    if (settings.reuseBlocks && settings.diceBlockSize >= 0 && settings.meshType != SVCMeshType.FullRect)
                    {
                        Progress(SVCLoc.T("対称線を探しています", "Finding mirror lines"), 0.03f);
                        var notes = new List<string>();
                        var fbMirror = MeasuredRefine.Current;
                        // カラーシフトでは、基準の絵の範囲 (左下) だけで探す (上に並べた専用のブロックは対称でない)
                        int mirrorW = mirrorAreaW, mirrorH = settings.mirrorAreaH > 0 ? Math.Min(chW, settings.mirrorAreaH) : chW;
                        var axes = fbMirror?.mirrorAxes ?? MirrorDetector.DetectBoth(mirrorW == cwW && mirrorH == chW ? src : src.Select(p => CropCorner(p, cwW, mirrorW, mirrorH)).ToArray(), mirrorW, mirrorH);
                        if (fbMirror != null) fbMirror.mirrorAxes = axes;
                        foreach (bool vert in new[] { true, false })
                        {
                            var m = vert ? axes.v : axes.h;

                            string where = vert ? SVCLoc.T($"縦 x = {m.Line + crop.x:0.#}", $"vertical x = {m.Line + crop.x:0.#}")
                                : SVCLoc.T($"横 y = {m.Line + crop.y:0.#}", $"horizontal y = {m.Line + crop.y:0.#}");
                            if (!UsesMirror(m.score, (vert ? axes.h : axes.v).score))
                            {
                                notes.Add(SVCLoc.T($"{where} は対称でない (一致度 {m.score:P1})", $"{where} not symmetric ({m.score:P1})"));
                                continue;
                            }

                            if (vert) fixX = m.sum;
                            else fixY = m.sum;
                            string center = m.sum % 2 == 0 ? SVCLoc.T(" (画素の中央)", " (through pixel centers)") : "";
                            notes.Add(SVCLoc.T($"{where}{center} で対称 (一致度 {m.score:P1})", $"symmetric about {where}{center} ({m.score:P1})"));
                        }

                        mirrorNote = string.Join(SVCLoc.T("、", ", "), notes);
                        log.AppendLine("  mirror: " + mirrorNote);

                        // 線対称は共有を前提とする: 反対側と違う塊とそのまわり以外は、後の側を最初の側の反転そのものにする (共有しやすくなる)
                        if (settings.mirrorFlipExceptDiff && settings.mirrorDeltaE > 0 && (fixX >= 0 || fixY >= 0))
                        {
                            int flipped = 0;
                            if (fixX >= 0) flipped += FlipExceptDiff(src, cwW, chW, fixX, false, settings.mirrorDeltaE, settings.mirrorBlendWidth);
                            if (fixY >= 0) flipped += FlipExceptDiff(src, cwW, chW, fixY, true, settings.mirrorDeltaE, settings.mirrorBlendWidth);
                            log.AppendLine(SVCLoc.T($"  mirror: 差分以外を反転 ({flipped} 画素)", $"  mirror: flipped all but differences ({flipped} px)"));
                        }
                    }

                    Lap("mirror lines");

                    // 色違いごとのブロック: 作業用の画像で「その色違いだけ絵が違う」画素を探す
                    bool[][] variantDiff = null;
                    float[][] variantResidual = null;
                    PaletteUnits units = null;
                    bool detects = !plain && K >= 2 && K <= DiceLayout.MaxVariantBlocks && settings.meshType != SVCMeshType.FullRect && settings.diceBlockSize >= 0;
                    bool canUnits = detects && settings.reuseBlocks && !settings.useSkinning && !SubAssets.IsComposite(sourcePaths[0]) && (settings.blockEdits == null || !settings.blockEdits.Any(e => e.kind == SVCEditKind.VariantOwn));

                    void FindUnits(bool[][] vd, float[][] vr)
                    {
                        var found = MeasuredRefine.Current;
                        if (found == null || !found.unitsFound)
                        {
                            int from = log.Length;
                            units = FindPaletteUnits(src, cwW, chW, vd, vr, settings, log);
                            // 違う所を調べる前 (vd = null) に見つからなければ、調べたあとにもう一度探す
                            if (found != null) (found.units, found.unitsFound, found.unitsLog) = (units, units != null || vd != null, log.ToString(from, log.Length - from));
                        }
                        else
                        {
                            units = found.units;
                            log.Append(found.unitsLog);
                        }

                        if (units != null)
                        {
                            src = units.fill.Select(p => (Color32[])p.Clone()).ToArray();
                            (variantDiff, variantResidual) = (units.rest, units.restResidual);
                            // 切り出せなかった (透ける) 所の指定だけを、格子のブロックに残す
                            settings.ownEdits = settings.ownEdits?.Where(e => units.left.Where((_, k) => e.variant < 0 || e.variant == k).Any(l => l.Any(r => e.Hits(r.x, r.y, r.width, r.height)))).ToList();
                            units.drawn = units.pics;
                        }

                        Lap("repeated pictures");
                    }

                    // 大部分が同じ絵の組 (トランプなど) は、同じ絵がたくさん出るなら、時間のかかる検出をしないで決まる
                    if (canUnits && !(MeasuredRefine.Current is { unitsFound: true, units: null })) FindUnits(null, null);
                    if (detects && units == null)
                    {
                        Progress(SVCLoc.T("色違いごとに違う箇所を検出中", "Detecting per-variant blocks"), 0.03f);
                        int wn = cwW * chW;
                        var wxf = new float[wn * K * 4];
                        var wop = new List<int>();
                        for (int p = 0; p < wn; p++)
                        {
                            bool any = false;
                            for (int k = 0; k < K; k++)
                            {
                                var c = src[k][p];
                                float a = c.a / 255f;
                                int o = (p * K + k) * 4;
                                wxf[o] = c.r / 255f * a;
                                wxf[o + 1] = c.g / 255f * a;
                                wxf[o + 2] = c.b / 255f * a;
                                wxf[o + 3] = a;
                                any |= c.a > 0;
                            }

                            if (any) wop.Add(p);
                        }

                        string vkey = BuildCache.Key("vdiff", BuildCache.Hash(wxf), cwW, chW, K, settings.differenceThreshold,
                            settings.differenceMinPixels, settings.differenceDilate, settings.seed, settings.useGpu);
                        if (!BuildCache.TryGet(vkey, out variantDiff) || !BuildCache.TryGet(vkey + "r", out variantResidual))
                        {
                            variantDiff = DifferenceDetector.Detect(wxf, cwW, chW, K, wop, settings.differenceThreshold,
                                settings.differenceMinPixels, settings.differenceDilate, settings.seed, out variantResidual, settings.useGpu);
                            BuildCache.Put(vkey, variantDiff, (long)K * wn);
                            BuildCache.Put(vkey + "r", variantResidual, (long)K * wn * 4);
                        }
                    }

                    Lap("variant differences");
                    // 違う所に同じ絵が繰り返し出るなら、切り出して使い回す
                    if (canUnits && units == null && variantDiff != null) FindUnits(variantDiff, variantResidual);

                    Progress(SVCLoc.T("ブロックの並べ方を探しています", "Searching the block layout"), 0.035f);
                    ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, fixX, fixY, variantDiff, variantResidual, out gridNote, null, units);
                    Lap("block layout");
                    // 画像の最適加工 (仕上げ): ぎりぎり縮小記録・共有できなかったブロックを描き直して、並べ方を決め直す
                    if (settings.OptimizesLayout && bi == null && dice != null)
                    {
                        Progress(SVCLoc.T("並べ方に合わせて仕上げています", "Touching up for the layout"), 0.045f);
                        int fixedN = DiceLayout.TouchUp(src, cwW, chW, dice, fixX, fixY, settings.optimizeRedrawPixels, settings.optimizeSpotDeltaE,
                            settings.shrinkSimpleAreas ? settings.shrinkDeltaE : -1f, settings.reuseBlocks ? settings.ReuseTolRms : 0f,
                            SVCFormats.Block(settings.indexBlock), variantDiff, out int fixShrink, out int fixShare, out int fixSpot);
                        log.AppendLine(SVCLoc.T($"  layout: 最適加工の仕上げ (縮小記録 {fixShrink}・共有 {fixShare} ブロックを描き直し、共有の点 {fixSpot} 画素を中間色に)", $"  layout: optimization touch-up (redrew {fixShrink} blocks for shrinking, {fixShare} for sharing, softened {fixSpot} shared spot pixels)"));
                        if (fixedN > 0)
                        {
                            ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, fixX, fixY, variantDiff, variantResidual, out gridNote,
                                s_relayoutSearch ? null : dice, units);
                        }
                    }
                    if (mirrorNote != null && gridNote != null) mirrorNote += SVCLoc.T("。", ". ") + gridNote;
                }

                Lap("layout touch-up");

                if (s_layoutOnly)
                {
                    // ビルド前の予測: 区画のマップに要るものだけ
                    var pd = new SvcSetData
                    {
                        variantNames = variantNames.ToArray(),
                        sourcePaths = sourcePaths.ToArray(),
                        settings = settings,
                        report = new SpriteVariantReport { sourceWidth = W0, sourceHeight = H0, indexRect = indexRect },
                        builderVersion = BuilderVersion,
                        isPreview = true,
                    };
                    dice?.WriteTo(pd);
                    pd.meshRects = meshRects;
                    pd.processedPng = ProcessedPng(ProcessedFull()); // 区画のマップの「加工後」を作り直すときにも使う
                    logText = log.ToString();
                    return pd;
                }

                // 加工後の画像 (元画像の座標。区画のマップの「加工後」と、品質レポートの「加工後との画質」に使う)
                Color32[][] processedFull = null;
                Color32[][] ProcessedFull()
                {
                    if (bi != null || !settings.Optimizes || ds < 0.999f) return null;
                    var res = new Color32[K0][];
                    var made = dice?.units != null ? dice.units.Composite(src) : src;
                    for (int k = 0; k < K0; k++)
                    {
                        var full = (Color32[])orig[k].Clone();
                        for (int y = 0; y < chW; y++)
                            for (int x = 0; x < cwW; x++)
                            {
                                int sx = x + crop.x, sy = y + crop.y;
                                if (sx >= 0 && sy >= 0 && sx < W0 && sy < H0) full[sy * W0 + sx] = made[k][y * cwW + x];
                            }

                        res[k] = full;
                    }

                    return res;
                }

                byte[][] ProcessedPng(Color32[][] full) => full?.Select(f => TextureUtil.EncodePng(f, W0, H0)).ToArray();

                int canvasW = cwW, canvasH = chW;
                var wOrigX = new int[canvasW * canvasH];
                var wOrigY = new int[canvasW * canvasH];
                if (dice != null)
                {
                    var beforeSeams = src;
                    if (settings.HarmonizesSeams && bi == null && dice.Reused > 0)
                    {
                        // 画像の最適加工: 共有先の境目を、同じ面のとなりの画素へなじませる
                        src = src.Select(p => (Color32[])p.Clone()).ToArray(); // 元の絵は beforeSeams に残す
                        int seamPx = dice.HarmonizeShareSeams(src, cwW, chW, settings.optimizeSeamDeltaE);
                        log.AppendLine(SVCLoc.T($"  layout: 最適加工 (共有先の境目 {seamPx} 画素をなじませた)", $"  layout: optimization (blended {seamPx} pixels at shared-block seams)"));
                    }
                    else if (settings.mirrorBlendWidth > 0 && dice.Reused > 0)
                        // つなぎ目を面に沿ってなじませる (塊のまわりのなじませ幅で。線・色の境目は越えない)
                        src = dice.FeatherShareSeamsAlongSurfaces(src, cwW, chW, settings.mirrorBlendWidth);
                    processedFull = ProcessedFull();
                    dice.PointMagnify = settings.filterMode == SVCFilter.Point;
                    dice.Detail = detail;
                    if (detail?.up != null)
                    {
                        int tiles = detail.PrepareHint(dice);
                        if (tiles > 0) log.AppendLine($"  upscale hint (waifu2x): {tiles} tiles of {Upscaler.Tile}x{Upscaler.Tile}");
                        if (detail.whole)
                        {
                            var plainSrc = src;
                            src = detail.HintWork(src, cwW, chW, dice.RecordKind);
                            if (dice.units != null)
                            {
                                dice.units.drawn = detail.HintWork(dice.units.pics, cwW, chW, dice.RecordKind);
                                src = dice.units.Covered(src, plainSrc);
                            }

                            // まだ崩れている所を探すときの手本も、合わせた絵にする (合わせてずれた分を崩れに数えない)
                            if (MeasuredRefine.Current?.work2 != null) MeasuredRefine.Current.work2 = src;
                        }

                        Lap("upscale hint");
                    }

                    src = dice.ToAtlas(src, cwW, chW, settings.seamBlend, settings.shrinkDeltaE, beforeSeams);

                    canvasW = dice.atlasWidth;
                    canvasH = dice.atlasHeight;
                    wOrigX = new int[canvasW * canvasH];
                    wOrigY = new int[canvasW * canvasH];
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        dice.AtlasToWork(p % canvasW, p / canvasW, out int wx, out int wy);
                        wOrigX[p] = wx + crop.x;
                        wOrigY[p] = wy + crop.y;
                    }

                    log.AppendLine($"  dicing: {dice.Count} pieces, band {dice.block}px -> {canvasW}x{canvasH} (was {cwW}x{chW})");
                }
                else
                {
                    processedFull = ProcessedFull();
                    if (detail?.up != null && detail.whole)
                    {
                        foreach (var u in detail.up) u.Need(new[] { new RectInt(0, 0, Whi, Hhi) });
                        src = detail.HintWork(src, cwW, chW, (_, _, _) => 1);
                        Lap("upscale hint");
                    }

                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        wOrigX[p] = p % canvasW + crop.x;
                        wOrigY[p] = p / canvasW + crop.y;
                    }
                }

                // 元画像の画素の中心 → インデックス画像の連続座標 (x, y の組。x < 0 = 描かれない)。
                // 縮小した区間ではテクセルの間に来るので、画質はシェーダーと同じバイリニアで測る
                var o2a = new float[W0 * H0 * 2];
                for (int i = 0; i < o2a.Length; i++) o2a[i] = -1;
                // 色違いごとのブロックがあれば、色違いごとに別の表
                float[][] o2aV = null;
                if (dice != null)
                {
                    void FillPos(float[] dst, int variant)
                    {
                        System.Threading.Tasks.Parallel.For(0, H0, oy =>
                        {
                            for (int ox = 0; ox < W0; ox++)
                            {
                                int wx = ox - crop.x, wy = oy - crop.y;
                                if (wx < 0 || wy < 0 || wx >= cwW || wy >= chW) continue;
                                if (dice.WorkToAtlasPos(wx, wy, out var ap, variant))
                                {
                                    dst[(oy * W0 + ox) * 2] = ap.x;
                                    dst[(oy * W0 + ox) * 2 + 1] = ap.y;
                                }
                            }
                        });
                    }

                    FillPos(o2a, 0);

                    if (dice.HasMasks)
                    {
                        o2aV = new float[K][];
                        for (int k = 0; k < K; k++)
                        {
                            o2aV[k] = Enumerable.Repeat(-1f, W0 * H0 * 2).ToArray();
                            FillPos(o2aV[k], k);
                        }
                    }
                }
                else
                {
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        int ox = wOrigX[p], oy = wOrigY[p];
                        if (ox < 0 || oy < 0 || ox >= W0 || oy >= H0) continue;
                        o2a[(oy * W0 + ox) * 2] = p % canvasW + 0.5f;
                        o2a[(oy * W0 + ox) * 2 + 1] = p / canvasW + 0.5f;
                    }
                }

                W = canvasW;
                H = canvasH;
                crop = new RectInt(0, 0, W, H);
                int cw = W, ch = H, N = cw * ch;

                // ダイシング: アトラスで隣り合っていても、別の区間 (や使わない場所) の画素は元の絵では隣ではない。
                // なめらかにする処理・境目の学習では、同じ区間の画素どうしだけを隣とみなす
                int[] piece = null;
                if (dice != null)
                {
                    piece = new int[N];
                    for (int p = 0; p < N; p++) piece[p] = dice.PieceAt(p % cw, p / cw);
                }

                bool Neighbors(int p, int q) => piece == null || (piece[p] >= 0 && piece[p] == piece[q]);

                // パレットの段の数 (= 色違いの数)
                int KR = src.Length, DR = 4 * KR;
                float[] care = null;
                if (dice != null && dice.HasMasks)
                {
                    // 色違いごとのブロック: その区間を描かない色違いの画素は気にしなくてよい
                    care = dice.units != null ? dice.CareMap(KR) : new float[N * KR];
                    for (int p = 0; p < N && dice.units == null; p++)
                    {
                        int r = piece[p];
                        long m = r >= 0 ? dice.MaskOf(r) : 0;
                        for (int k = 0; k < KR; k++) care[p * KR + k] = DiceLayout.InMask(m, k) ? 1f : 0f;
                    }
                }

                // ---------------------------------------------------------- features
                var X = new float[N * DR];
                var opaque = new List<int>(N);
                bool anyTransparent = false;
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        int p = y * cw + x;
                        int si = (y + crop.y) * W + (x + crop.x);
                        bool any = false;
                        for (int k = 0; k < KR; k++)
                        {
                            var c = src[k][si];
                            float a = c.a / 255f;
                            int o = p * DR + k * 4;
                            X[o] = c.r / 255f * a;
                            X[o + 1] = c.g / 255f * a;
                            X[o + 2] = c.b / 255f * a;
                            X[o + 3] = a;
                            any |= c.a > 0;
                        }

                        if (any) opaque.Add(p);
                        else anyTransparent = true;
                    }

                Lap("read + features");
                float[] gw = null;
                float[] XI = X; // インデックスを直接作り直すときの目標の色 (半調では、混ぜ方で決めたマスの色へ寄せる)
                // 色違いごとのブロック: 描かない色違いは学習から除く
                if (care != null)
                {
                    gw ??= Enumerable.Repeat(1f, N * KR).ToArray();
                    for (int p = 0; p < N; p++)
                    {
                        float sum = 0;
                        for (int k = 0; k < KR; k++)
                        {
                            gw[p * KR + k] *= care[p * KR + k];
                            sum += gw[p * KR + k];
                        }

                        if (sum == 0)
                            for (int k = 0; k < KR; k++) gw[p * KR + k] = 1e-3f;
                    }
                }

                var ifmt = bi != null ? bi.data.indexBlock : settings.indexBlock;
                Color32[] CompressIdx(Color32[] px, out string e) => SVCFormats.CompressIndex(px, cw, ch, ifmt, settings.compressionQuality, out e, out _);

                // パレットを、今のインデックスでの使われ方に合わせて圧縮し、展開した色 (無圧縮の設定ならそのまま)
                Color32[] CompressForUse(Color32[] pal, Color32[] dec) => settings.paletteFormat == SVCPaletteFormat.Uncompressed ? pal
                    : PaletteEncoder.Compress(pal, G, KR, settings.paletteFormat, settings.compressionQuality,
                        PaletteEncoder.Measure(dec, cw, ch, G, KR, X, care, settings.snapPaletteCoords, piece, Neighbors), out _, out _) ?? pal;

                Color32[] indexF, decodedF, paletteF;
                float[] plainImp = null; // 色違いなし: 目立つ細い線の重み
                float[] uniformScale = null; // 色違いなし: ブロックごとの、単色にする許容誤差の倍率 (縮小記録した所は厳しく)
                byte[] plainRaw = null; // 色違いなし: 入力を変えて試した中から選んだブロックの並び
                bool usedDecodedF;
                if (bi != null)
                {
                    // 追加の色違い: インデックスはベースのものをそのまま使い、パレットだけ作る
                    indexF = null;
                    decodedF = bi.decoded;
                    usedDecodedF = true;
                    paletteF = AddOnPalettes(bi, X, DR, KR, cw, ch, piece, settings);
                    Lap("add-on palettes");
                }
                else if (plain)
                {
                    // パレットを使わない: 元画像の色をそのままインデックスとして圧縮する
                    indexF = (Color32[])src[0].Clone();
                    float[] plainLine = null;
                    var spare = dice == null ? null : FillSpare(indexF, cw, ch, SVCFormats.Block(ifmt), (x, y) => dice.PieceAt(x + crop.x, y + crop.y) >= 0);
                    if (LineBoost > 0)
                    {
                        plainImp = LineImportance(indexF, cw, ch, out plainLine);
                        if (LineEmphasis > 0)
                            for (int i = 0; i < indexF.Length; i++)
                                if (plainImp[i] > 1)
                                    indexF[i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(indexF[i].r + LineEmphasis * plainLine[i * 4]), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(indexF[i].g + LineEmphasis * plainLine[i * 4 + 1]), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(indexF[i].b + LineEmphasis * plainLine[i * 4 + 2]), 0, 255), indexF[i].a);
                    }

                    if (spare != null)
                    {
                        // 描かない画素の誤差はほとんど数えない
                        plainImp ??= Enumerable.Repeat(1f, indexF.Length).ToArray();
                        for (int i = 0; i < spare.Length; i++) if (spare[i]) plainImp[i] = 0.02f;
                    }

                    // 縮小記録した所は、1 テクセルが何画素にも引き伸ばされるので、その分だけ誤差を重く数え、単色にする許容誤差も厳しくする
                    // (そうしないと、引き伸ばされたブロックの形の色むらが見える)
                    if (dice != null && dice.Shrunk > 0)
                    {
                        plainImp ??= Enumerable.Repeat(1f, indexF.Length).ToArray();
                        int bs = SVCFormats.Block(ifmt), bw = (cw + bs - 1) / bs;
                        uniformScale = Enumerable.Repeat(1f, bw * ((ch + bs - 1) / bs)).ToArray();
                        for (int r = 0; r < dice.Count; r++)
                        {
                            int o = r * DiceLayout.Stride, t = dice.rects[o + 6];
                            float ratio = (float)DiceLayout.AreaRatio(dice.rects, r);
                            if ((t & DiceLayout.ReuseFlag) != 0 || ratio >= 1) continue;
                            int ax = dice.rects[o + 4], ay = dice.rects[o + 5];
                            int tw = DiceLayout.TexW(t, dice.rects[o + 2]), th = DiceLayout.TexH(t, dice.rects[o + 3]), ring = DiceLayout.Pad / 2;
                            for (int y = Math.Max(0, ay - ring); y < Math.Min(ch, ay + th + ring); y++)
                                for (int x = Math.Max(0, ax - ring); x < Math.Min(cw, ax + tw + ring); x++)
                                {
                                    int outer = Math.Max(Math.Max(ax - x, x - (ax + tw - 1)), Math.Max(ay - y, y - (ay + th - 1)));
                                    if (outer > 1)
                                    {
                                        // 描くときに読まない所。となりの絵 (暗い枠など) が入っていると、同じ圧縮のブロックの色がそちらに引かれ、
                                        // 何十画素にも引き伸ばされた四角い色むらになるので、一番近い「読むテクセル」の色にする
                                        indexF[y * cw + x] = indexF[Mathf.Clamp(y, Math.Max(0, ay - 1), Math.Min(ch - 1, ay + th)) * cw + Mathf.Clamp(x, Math.Max(0, ax - 1), Math.Min(cw - 1, ax + tw))];
                                        plainImp[y * cw + x] = Math.Min(plainImp[y * cw + x], 0.02f);
                                        continue;
                                    }

                                    plainImp[y * cw + x] *= Math.Max(1, Math.Min(16f, 1 / ratio) * (outer == 1 ? ShrunkPadWeight : Math.Min(Math.Min(x - ax, ax + tw - 1 - x), Math.Min(y - ay, ay + th - 1 - y)) == 0 ? ShrunkRimWeight : 1));
                                    int b = y / bs * bw + x / bs;
                                    uniformScale[b] = Math.Min(uniformScale[b], Mathf.Sqrt(ratio));
                                }
                        }
                    }

                    decodedF = CompressIdx(indexF, out _);
                    usedDecodedF = decodedF != null;
                    if (usedDecodedF && PlainRounds > 0)
                    {
                        (decodedF, plainRaw) = SearchPlain(indexF, decodedF, plainImp, plainLine, cw, ch, ifmt, settings.compressionQuality, judgeOnly ? 0 : PlainRounds, log);
                    }

                    decodedF ??= indexF;
                    paletteF = null;
                    Lap("plain index");
                }
                else
                {
                // ---------------------------------------------------------- SOM
                // 学習に使う色を種で選ぶ (1 スレッドの計算。読むだけなので、次の候補の分を裏で用意できる)
                (float[] train, float[] weights, int count, int real) SomSamples(int seed)
                {
                    var rng = new System.Random(seed);
                    int S = Math.Min(opaque.Count, Math.Max(1000, settings.somSamples));
                    // 部分 Fisher-Yates で無作為抽出
                    var pool = opaque.ToArray();
                    for (int i = 0; i < S; i++)
                    {
                        int j = rng.Next(i, pool.Length);
                        (pool[i], pool[j]) = (pool[j], pool[i]);
                    }

                    int Z = anyTransparent ? Math.Max(1, Math.Min(2000, S / 20)) : 0;
                    // 境目の中間色 (隣り合う 2 画素の平均) も学習させると、ASTC で座標が中途半端になったときに
                    // 無関係な色ではなく「混ざった色」が出やすくなる
                    var blendPairs = new List<(int p, int q)>();
                    if (settings.somBlendSamples > 0)
                    {
                        for (int y = 0; y < ch; y++)
                            for (int x = 0; x < cw; x++)
                            {
                                int p = y * cw + x;
                                for (int dir = 0; dir < 2; dir++)
                                {
                                    int qx = x + (dir == 0 ? 2 : 0), qy = y + (dir == 1 ? 2 : 0);
                                    if (qx >= cw || qy >= ch) continue;
                                    int q = qy * cw + qx;
                                    if (!Neighbors(p, q)) continue;
                                    float m = 0;
                                    for (int c = 0; c < DR; c++) m = Math.Max(m, Math.Abs(X[p * DR + c] - X[q * DR + c]));
                                    if (m > 0.3f) blendPairs.Add((p, q));
                                }
                            }

                        for (int i = blendPairs.Count - 1; i > 0; i--)
                        {
                            int j = rng.Next(i + 1);
                            (blendPairs[i], blendPairs[j]) = (blendPairs[j], blendPairs[i]);
                        }

                        int maxB = (int)(S * settings.somBlendSamples);
                        if (blendPairs.Count > maxB) blendPairs.RemoveRange(maxB, blendPairs.Count - maxB);
                    }

                    int Bn = blendPairs.Count;
                    var train = new float[(S + Bn + Z) * DR];
                    for (int i = 0; i < S; i++) Array.Copy(X, pool[i] * DR, train, i * DR, DR);
                    for (int i = 0; i < Bn; i++)
                        for (int c = 0; c < DR; c++)
                            train[(S + i) * DR + c] = 0.5f * (X[blendPairs[i].p * DR + c] + X[blendPairs[i].q * DR + c]);
                    float[] trainW = null;
                    if (gw != null || settings.somContrastWeight > 0)
                    {
                        trainW = new float[(S + Bn + Z) * KR];
                        for (int i = 0; i < trainW.Length; i++) trainW[i] = 1f;
                        if (gw != null)
                        {
                            for (int i = 0; i < S; i++) Array.Copy(gw, pool[i] * KR, trainW, i * KR, KR);
                            for (int i = 0; i < Bn; i++)
                                for (int k = 0; k < KR; k++)
                                    trainW[(S + i) * KR + k] = Math.Min(gw[blendPairs[i].p * KR + k], gw[blendPairs[i].q * KR + k]);
                        }

                        if (settings.somContrastWeight > 0)
                        {
                            // 色違いで明暗が大きく違う境目の画素ほど重く学習する (パレット上で場所を広く取る)
                            for (int i = 0; i < S; i++)
                            {
                                int p = pool[i], x = p % cw, y = p / cw;
                                float lmin = 1, lmax = 0;
                                int KC = KR;
                                for (int k = 0; k < KC; k++)
                                {
                                    float l = Luma(X, p * DR + k * 4);
                                    lmin = Math.Min(lmin, l); lmax = Math.Max(lmax, l);
                                }

                                float edge = 0;
                                for (int dir = 0; dir < 4; dir++)
                                {
                                    int qx = x + (dir == 0 ? 1 : dir == 1 ? -1 : 0), qy = y + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                                    if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) continue;
                                    int q = qy * cw + qx;
                                    if (!Neighbors(p, q)) continue;
                                    for (int c = 0; c < KC * 4; c++) edge = Math.Max(edge, Math.Abs(X[p * DR + c] - X[q * DR + c]));
                                }

                                float wmul = 1 + settings.somContrastWeight * edge * (lmax - lmin);
                                for (int k = 0; k < KR; k++) trainW[i * KR + k] *= wmul;
                            }
                        }
                    }

                    return (train, trainW, S + Bn + Z, S);
                }

                SomEmbedding TrainSom((float[] train, float[] weights, int count, int real) samples)
                {
                    var (train, trainW, count, real) = samples;
                    string skey = BuildCache.Key("som", BuildCache.Hash(train), BuildCache.Hash(trainW), G, DR, KR,
                        settings.somIterations, settings.somFinalSigma, settings.useGpu, real, SomEmbedding.FocusPower, SomEmbedding.FocusDeltaE, SomEmbedding.FocusCap);
                    SomEmbedding made;
                    if (BuildCache.TryGet(skey, out float[] cachedNodes))
                    {
                        made = new SomEmbedding(G, DR) { Groups = KR };
                        Array.Copy(cachedNodes, made.Nodes, cachedNodes.Length);
                    }
                    else
                    {
                        made = SomEmbedding.Train(train, count, DR, G, settings.somIterations, settings.somFinalSigma,
                            t => Progress(SVCLoc.T("色の並べ方を学習中 (SOM)", "Training color layout (SOM)"), 0.05f + 0.25f * t), trainW, KR, settings.useGpu, real);
                        BuildCache.Put(skey, (float[])made.Nodes.Clone(), made.Nodes.Length * 4L);
                    }

                    return made;
                }

                bool trySeeds = settings.seedTries > 1 && !judgeOnly;
                // 種の候補 t の学習データを裏で用意し始める (GPU の学習・ほかの計算と並べて進める)
                System.Threading.Tasks.Task<(float[] train, float[] weights, int count, int real)> nextSamples = null;
                void PrepareSeed(int t) => nextSamples = trySeeds && t < settings.seedTries ? System.Threading.Tasks.Task.Run(() => SomSamples(settings.seed + t * SeedStep)) : null;
                PrepareSeed(1);
                var som = TrainSom(SomSamples(settings.seed));
                Lap("SOM");

                // ---------------------------------------------------------- projection (重複画素はまとめる)
                Progress(SVCLoc.T("画素を配置中", "Projecting pixels"), 0.32f);
                // 画素の配置となめらかにする処理 (同じ入力なら前回の結果を使う)
                float[] ProjectAndSmooth(SomEmbedding e)
                {
                    string pkey = BuildCache.Key("proj", BuildCache.Hash(e.Nodes), BuildCache.Hash(X), BuildCache.Hash(gw), BuildCache.Hash(piece), cw, ch,
                        settings.smoothness, settings.smoothIterations, settings.useGpu);
                    if (BuildCache.TryGet(pkey, out float[] cachedUv)) return (float[])cachedUv.Clone();
                    var r = ProjectUnique(e, X, N, DR, src, crop, W, gw, settings.useGpu);
                    e.Smooth(X, cw, ch, r, settings.smoothness, settings.smoothIterations,
                        t => Progress(SVCLoc.T("マップならし中", "Smoothing index"), 0.45f + 0.2f * t), gw, piece);
                    BuildCache.Put(pkey, (float[])r.Clone(), r.Length * 4L);
                    return r;
                }

                var uv = ProjectAndSmooth(som);
                Lap("project + smooth");

                // ---------------------------------------------------------- index image -> compress -> decode
                // ASTC はブロックごとに独立して圧縮される。少しずつ違う入力 (丸め方・ずれの打ち消し・ディザ・
                // ブロック内の展開済み座標への寄せ) をいくつか圧縮し、ブロックごとに「展開後の色が元画像に
                // 一番近い」ものを選んで組み合わせる。通常の 1 回圧縮より悪くなることはない
                Progress(SVCLoc.T("インデックスを圧縮中", "Compressing index"), 0.68f);
                float toByte = 255f / (G - 1);
                float toGrid = (G - 1) / 255f;
                // パレットを読む位置を丸めるなら、誤差もシェーダーと同じく丸めた位置で測る
                bool snap = settings.snapPaletteCoords;
                float Gr(byte c) => Quality.ToGrid(c, G, snap);
                // 丸めるなら、狙う座標もマスの中心にする
                if (snap)
                    for (int i = 0; i < uv.Length; i++) uv[i] = Mathf.Round(uv[i]);
                // 圧縮のブロックの格子
                var blocks = new List<RectInt>();
                {
                    int bs = SVCFormats.Block(ifmt);
                    for (int by = 0; by < ch; by += bs)
                        for (int bx = 0; bx < cw; bx += bs)
                            blocks.Add(new RectInt(bx, by, Math.Min(bs, cw - bx), Math.Min(bs, ch - by)));
                }
                Color32[] index = null, decoded = null;
                float[] inBest = null;
                double[] bestE = null;
                string err = null;
                // 誤差を測る「パレット」。最初は SOM、パレットを計算したあとはそのパレット
                SomEmbedding evalSom = som;
                float[] target = uv;
                var wins = new List<int>();
                int mismatch = 0;

                Color32[] Quantize(float[] f)
                {
                    var idx = new Color32[N];
                    for (int p = 0; p < N; p++)
                    {
                        byte u8 = (byte)Mathf.Clamp(Mathf.RoundToInt(f[p * 2] * toByte), 0, 255);
                        byte v8 = (byte)Mathf.Clamp(Mathf.RoundToInt(f[p * 2 + 1] * toByte), 0, 255);
                        idx[p] = new Color32(u8, u8, u8, v8);
                    }

                    return idx;
                }

                // ---- 半調 (なだらかなグラデーションの多い絵): マスの色の段 (元画像に無い境目の線) を、となりのマスの色を
                // 細かく混ぜる誤差拡散で消す。誤差は「画素ごとの差 × HalftonePixelWeight + まわり 3 × 3 の平均の差」で測る
                // (人の目は細かな混ざりを平均した色で見る。平均の色が合えば、段も面のずれも見えない)
                bool[] htMask = snap && gentleImage ? HalftoneMask(X, gw, cw, ch, KR, piece, gentleShare, log) : null;
                float[] htRes = htMask != null ? new float[N * DR] : null;

                double[] BlockErrors(Color32[] dec)
                {
                    if (htMask != null) return BlockErrorsHalftone(dec);
                    var be = new double[blocks.Count];
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        double e = 0;
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                e += evalSom.Error(Gr(dec[p].r), Gr(dec[p].a), X, p * DR, gw, p);
                            }

                        be[b] = e;
                    });
                    return be;
                }

                double[] BlockErrorsHalftone(Color32[] dec)
                {
                    var be = new double[blocks.Count];
                    var nodes = evalSom.Nodes;
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                int u = Mathf.Clamp(Mathf.RoundToInt(Gr(dec[p].r)), 0, G - 1), v = Mathf.Clamp(Mathf.RoundToInt(Gr(dec[p].a)), 0, G - 1);
                                int no = (v * G + u) * DR, xo = p * DR;
                                for (int d = 0; d < DR; d++)
                                {
                                    float wk = gw == null ? 1f : gw[p * KR + d / 4];
                                    htRes[xo + d] = (nodes[no + d] - X[xo + d]) * (float)Math.Sqrt(wk);
                                }
                            }

                        double e = 0;
                        var acc = new float[DR];
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x, xo = p * DR;
                                double pe = 0;
                                for (int d = 0; d < DR; d++) pe += htRes[xo + d] * htRes[xo + d];
                                if (!htMask[p])
                                {
                                    e += pe;
                                    continue;
                                }

                                Array.Clear(acc, 0, DR);
                                int n = 0;
                                for (int yy = Math.Max(r.yMin, y - 1); yy <= Math.Min(r.yMax - 1, y + 1); yy++)
                                    for (int xx = Math.Max(r.xMin, x - 1); xx <= Math.Min(r.xMax - 1, x + 1); xx++)
                                    {
                                        int q = yy * cw + xx;
                                        if (!htMask[q] || !Neighbors(p, q)) continue;
                                        n++;
                                        for (int d = 0; d < DR; d++) acc[d] += htRes[q * DR + d];
                                    }

                                double le = 0;
                                for (int d = 0; d < DR; d++)
                                {
                                    float a = acc[d] / Math.Max(1, n);
                                    le += a * a;
                                }

                                e += pe * HalftonePixelWeight + le;
                            }

                        be[b] = e;
                    });
                    return be;
                }

                // 誤差拡散 (Floyd–Steinberg、行ごとに向きを変える): 狙いの座標 (マスの中心) のまわり 3 × 3 のマスから、
                // 前の画素の残りの誤差を足した色に一番近いマスを選ぶ。半調にしない画素 (輪郭・模様) と別の区間には誤差を渡さない
                float[] Halftone(float[] tgt)
                {
                    var outF = (float[])tgt.Clone();
                    var nodes = evalSom.Nodes;
                    var carry = new float[N * DR];
                    var want = new float[DR];
                    var wv = new float[KR];
                    float lim = HalftoneMaxCarry;
                    for (int y = 0; y < ch; y++)
                    {
                        bool rev = (y & 1) == 1;
                        for (int i = 0; i < cw; i++)
                        {
                            int x = rev ? cw - 1 - i : i, p = y * cw + x, xo = p * DR;
                            if (!htMask[p]) continue;
                            for (int k = 0; k < KR; k++) wv[k] = gw == null ? 1f : gw[p * KR + k];
                            for (int d = 0; d < DR; d++) want[d] = X[xo + d] + Mathf.Clamp(carry[xo + d], -lim, lim);
                            int u0 = Mathf.Clamp(Mathf.RoundToInt(tgt[p * 2]), 0, G - 1), v0 = Mathf.Clamp(Mathf.RoundToInt(tgt[p * 2 + 1]), 0, G - 1);
                            int bu = u0, bv = v0;
                            double best = double.MaxValue;
                            int hr = HalftoneRadius;
                            for (int dv = -hr; dv <= hr; dv++)
                                for (int du = -hr; du <= hr; du++)
                                {
                                    int u = u0 + du, v = v0 + dv;
                                    if (u < 0 || v < 0 || u >= G || v >= G) continue;
                                    int no = (v * G + u) * DR;
                                    double s = 0;
                                    for (int d = 0; d < DR; d++)
                                    {
                                        float r = nodes[no + d] - want[d];
                                        s += wv[d >> 2] * r * r;
                                    }

                                    if (du != 0 || dv != 0) s += 1e-7;
                                    if (s < best)
                                    {
                                        best = s;
                                        bu = u;
                                        bv = v;
                                    }
                                }

                            outF[p * 2] = bu;
                            outF[p * 2 + 1] = bv;
                            int nb = (bv * G + bu) * DR;
                            void Give(int qx, int qy, float f)
                            {
                                if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) return;
                                int q = qy * cw + qx;
                                if (!htMask[q] || !Neighbors(p, q)) return;
                                for (int d = 0; d < DR; d++) carry[q * DR + d] += (want[d] - nodes[nb + d]) * f;
                            }

                            int fx = rev ? -1 : 1;
                            Give(x + fx, y, 7 / 16f);
                            Give(x - fx, y + 1, 3 / 16f);
                            Give(x, y + 1, 5 / 16f);
                            Give(x + fx, y + 1, 1 / 16f);
                        }
                    }

                    return outF;
                }

                // 入力を 1 つ試し、良くなったブロックだけ採用する
                int TryInput(float[] inF)
                {
                    for (int i = 0; i < N * 2; i++) inF[i] = Mathf.Clamp(inF[i], 0, G - 1);
                    var idx = Quantize(inF);
                    var dec = CompressIdx(idx, out _);
                    if (dec == null) return 0;
                    var be = BlockErrors(dec);
                    int won = 0;
                    for (int b = 0; b < be.Length; b++)
                    {
                        if (be[b] >= bestE[b] * 0.999) continue;
                        bestE[b] = be[b];
                        won++;
                        var r = blocks[b];
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                index[p] = idx[p];
                                decoded[p] = dec[p];
                                inBest[p * 2] = inF[p * 2];
                                inBest[p * 2 + 1] = inF[p * 2 + 1];
                            }
                    }

                    wins.Add(won);
                    return won;
                }

                // ブロック内の展開済み座標 (= ASTC が表せる座標) のうち、色が一番近いものへ各画素を寄せる。
                // 色違いで明暗が大きく違う境目では、中途半端な座標が別の色を拾ってノイズになるのを防ぐ
                float[] Snap(Color32[] dec, float[] cur)
                {
                    var outF = (float[])cur.Clone();
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        var cand = new List<(float u, float v)>();
                        var seen = new HashSet<int>();
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                var c = dec[y * cw + x];
                                if (seen.Add(c.r | (c.a << 8))) cand.Add((Gr(c.r), Gr(c.a)));
                            }

                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                float be = evalSom.Error(Gr(dec[p].r), Gr(dec[p].a), X, p * DR, gw, p);
                                foreach (var c in cand)
                                {
                                    float e = evalSom.Error(c.u, c.v, X, p * DR, gw, p);
                                    if (e < be * 0.98f)
                                    {
                                        be = e;
                                        outF[p * 2] = c.u;
                                        outF[p * 2 + 1] = c.v;
                                    }
                                }
                            }
                    });
                    return outF;
                }

                // 直接の探索: 1 回だけふつうに圧縮し、そのブロックを「色にしたあとの誤差」が小さくなるように作り直す (AstcIndexEncoder)。
                // 入力を変えて何十回も圧縮し直すより、速くて誤差も小さい。使えないとき (圧縮形式など) は、下の探索を使う
                byte[] directRaw = null;
                // 丸めないなら、マスの間の色も調べる
                int between = AstcIndexEncoder.CellTable.Steps(G, snap);
                bool direct = DirectIndex;
                bool SearchDirect(bool fresh)
                {
                    if (fresh)
                    {
                        index = Quantize(target);
                        decoded = SVCFormats.CompressIndex(index, cw, ch, ifmt, settings.compressionQuality, out err, out directRaw);
                        if (decoded == null || directRaw == null) return direct = false;
                    }

                    var r = RefineIndex(directRaw, decoded, cw, ch, ifmt, new AstcIndexEncoder.CellTable(evalSom.Nodes, G, KR, X, gw, piece).Between(between), htMask != null ? 1f : fresh ? DirectFirst : DirectNext, log);
                    if (r == null) return true;
                    directRaw = r;
                    decoded = TextureUtil.DecodeRaw(r, cw, ch, ifmt);
                    index = (Color32[])decoded.Clone();
                    return true;
                }

                void Search(int rounds, bool fresh)
                {
                    if (fresh)
                    {
                        inBest = (float[])target.Clone();
                        index = Quantize(inBest);
                        decoded = CompressIdx(index, out err);
                        if (decoded == null) return;
                        bestE = BlockErrors(decoded);
                    }
                    else
                    {
                        bestE = BlockErrors(decoded);
                        TryInput((float[])target.Clone());
                    }

                    if (htMask != null) TryInput(Halftone(target));

                    float h = 0.5f * toGrid; // 8bit の半段
                    var blur = new float[N * 2];
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                            for (int c = 0; c < 2; c++)
                            {
                                float sum = 0; int n = 0;
                                for (int dy = -1; dy <= 1; dy++)
                                    for (int dx = -1; dx <= 1; dx++)
                                    {
                                        int qx = x + dx, qy = y + dy;
                                        if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) continue;
                                        sum += target[(qy * cw + qx) * 2 + c]; n++;
                                    }
                                blur[(y * cw + x) * 2 + c] = sum / n;
                            }

                    float Dith(int p, int phase) => ((Bayer4[(((p / cw) + phase) & 3) * 4 + ((p % cw + phase * 3) & 3)] + 0.5f) / 16f - 0.5f) * 2 * toGrid;
                    for (int round = 0; round < rounds; round++)
                    {
                        var cur = (float[])inBest.Clone();
                        var curDec = (Color32[])decoded.Clone();
                        float Res(int i) => target[i] - ((i & 1) == 0 ? curDec[i >> 1].r : curDec[i >> 1].a) * toGrid;
                        var cands = new List<Func<int, float>>
                        {
                            i => cur[i] + 0.5f * Res(i),
                            i => cur[i] + Res(i),
                            i => cur[i] + 0.25f * Res(i),
                            i => cur[i] + ((i & 1) == 0 ? h : 0),
                            i => cur[i] - ((i & 1) == 0 ? h : 0),
                            i => cur[i] + ((i & 1) == 1 ? h : 0),
                            i => cur[i] - ((i & 1) == 1 ? h : 0),
                            i => cur[i] + Dith(i >> 1, (i & 1) * 2 + round),
                        };
                        if (round == 0 && fresh)
                        {
                            cands.Add(i => 0.5f * (target[i] + blur[i]));
                            cands.Add(i => blur[i]);
                        }

                        for (int ci = 0; ci < cands.Count; ci++)
                        {
                            var f = cands[ci];
                            var inF = new float[N * 2];
                            for (int i = 0; i < N * 2; i++) inF[i] = f(i);
                            TryInput(inF);
                        }

                        TryInput(Snap(curDec, cur));
                        Progress(SVCLoc.T("インデックスを圧縮中", "Compressing index"), 0.68f + 0.06f * (round + 1f) / rounds);
                    }
                }

                Color32[] SolvePalettes()
                {
                    string key = BuildCache.Key("pal", direct ? BuildCache.Hash(piece) : 0, BuildCache.Hash(decoded), BuildCache.Hash(X), BuildCache.Hash(gw),
                        BuildCache.Hash(evalSom.Nodes), G, KR, settings.paletteSmoothness);
                    if (BuildCache.TryGet(key, out Color32[] cachedPal)) return (Color32[])cachedPal.Clone();
                    var result = SolvePalettesCore();
                    BuildCache.Put(key, (Color32[])result.Clone(), result.Length * 4L);
                    return result;
                }

                Color32[] SolvePalettesCore()
                {
                    var uvDec = new float[N * 2];
                    for (int p = 0; p < N; p++)
                    {
                        uvDec[p * 2] = Gr(decoded[p].r);
                        uvDec[p * 2 + 1] = Gr(decoded[p].a);
                    }

                    var px = new Color32[G * G * KR];
                    System.Threading.Tasks.Parallel.For(0, KR, k =>
                    {
                        var xk = new float[N * 4];
                        var wk = new float[N];
                        var initK = new float[G * G * 4];
                        for (int p = 0; p < N; p++)
                        {
                            Array.Copy(X, p * DR + k * 4, xk, p * 4, 4);
                            wk[p] = direct && piece != null && piece[p] < 0 ? 0f : gw == null ? 1f : gw[p * KR + k] + 1e-6f; // 使わない場所は何を指しているか分からない
                        }

                        for (int i = 0; i < G * G; i++) Array.Copy(evalSom.Nodes, i * DR + k * 4, initK, i * 4, 4);
                        var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, initK, settings.paletteSmoothness, wk);
                        for (int i = 0; i < G * G; i++)
                            px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]),
                                ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                    });

                    return px;
                }

                SomEmbedding PaletteAsSom(Color32[] px)
                {
                    var e = new SomEmbedding(G, DR) { Groups = KR };
                    for (int k = 0; k < KR; k++)
                        for (int i = 0; i < G * G; i++)
                        {
                            var c = px[k * G * G + i];
                            int o = i * DR + k * 4;
                            e.Nodes[o] = c.r / 255f; e.Nodes[o + 1] = c.g / 255f; e.Nodes[o + 2] = c.b / 255f; e.Nodes[o + 3] = c.a / 255f;
                        }

                    return e;
                }

                if (!direct || !SearchDirect(true)) Search(3, true);
                if (decoded == null)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] ASTC の展開結果を取得できなかったため、圧縮前の座標でパレットを推定します: " + err);
                    decoded = index;
                }

                // 学習の種: 画素の選ばれ方で色の並び方が変わり、パレットを圧縮したときの崩れ方も変わる (色の少ない絵・なめらかな絵で差が大きい)。
                // 種を変えて並べ直し、仮に仕上げた絵の画質が一番良いものを使う。最初の 2 つがほとんど同じなら、差の出ない絵なのでそこでやめる
                if (trySeeds && direct)
                {
                    Lap("compress index (first)");
                    double Score()
                    {
                        var pal = CompressForUse(SolvePalettes(), decoded);
                        var c = new Quality.ReconSource(o2a, cw, ch, decoded, pal, G) { posByVariant = o2aV, snap = settings.snapPaletteCoords, point = settings.filterMode == SVCFilter.Point, easu = settings.filterMode == SVCFilter.Easu, easuMaxScale = settings.EasuScale };
                        var v = new double[K0];
                        System.Threading.Tasks.Parallel.For(0, K0, k => v[k] = Quality.Score(orig[k], W0, c, k));
                        return v.Average();
                    }

                    var best = (som, index, decoded, directRaw, score: Score(), t: 0);
                    var scores = new List<double> { best.score };
                    for (int t = 1; t < settings.seedTries; t++)
                    {
                        Progress(SVCLoc.T("色の並べ方の候補を比べ中", "Comparing color layouts"), 0.68f + 0.07f * t / settings.seedTries);
                        var samples = nextSamples.GetAwaiter().GetResult();
                        PrepareSeed(t + 1);
                        evalSom = som = TrainSom(samples);
                        target = ProjectAndSmooth(som);
                        if (snap)
                            for (int i = 0; i < target.Length; i++) target[i] = Mathf.Round(target[i]);
                        if (!SearchDirect(true))
                        {
                            direct = true; // 最初の候補では使えたので、この候補だけを捨てる
                            continue;
                        }

                        double q = Score();
                        scores.Add(q);
                        if (q > best.score) best = (som, index, decoded, directRaw, q, t);
                        if (t == 1 && Math.Abs(scores[1] - scores[0]) < SeedSpread) break;
                    }

                    (som, index, decoded, directRaw) = (best.som, best.index, best.decoded, best.directRaw);
                    evalSom = som;
                    log.AppendLine($"  seeds: {string.Join(" / ", scores.Select(v => v.ToString("F2")))} dB -> #{best.t}");
                    Lap("compare seeds");
                }

                double e0 = BlockErrors(decoded).Sum();
                Lap("compress index");
                Progress(SVCLoc.T("パレットを計算中", "Solving palettes"), 0.75f);
                var palettePx = SolvePalettes();
                // パレット ⇔ インデックスを交互に見直す: できたパレットで画素を置き直し、そのパレットで
                // 誤差を測ってブロックを選び直し、パレットを計算し直す
                for (int pass = 0; pass < settings.paletteRefinePasses && decoded != index; pass++)
                {
                    evalSom = PaletteAsSom(palettePx);
                    double before = BlockErrors(decoded).Sum();
                    if (direct) SearchDirect(false);
                    else
                    {
                        target = ProjectAndSmooth(evalSom);
                        if (snap)
                            for (int i = 0; i < target.Length; i++) target[i] = Mathf.Round(target[i]);
                        Search(2, false);
                    }

                    double after = BlockErrors(decoded).Sum();
                    palettePx = SolvePalettes();
                    log.AppendLine($"  refine pass {pass}: error {before:F1} -> {after:F1}");
                }

                // 半調: パレットを解き直すと、マスの色が混ぜ方の前提からずれる (画素ごとの誤差を小さくする向きに動く)。
                // できたパレットのまま、もう一度混ぜ方を選び直す (パレットは解き直さない)
                if (htMask != null && !direct && decoded != index && HalftoneFinalSearch)
                {
                    evalSom = PaletteAsSom(palettePx);
                    double before = BlockErrors(decoded).Sum();
                    Search(1, false);
                    log.AppendLine($"  halftone final search: error {before:F1} -> {BlockErrors(decoded).Sum():F1}");
                }

                // 組み合わせた画像を圧縮し直して、ブロックが独立に圧縮されていることを確かめる (判定のためだけに速く作るときは省く)
                if (direct) plainRaw = directRaw;
                else if (decoded != index && !quickJudge)
                {
                    var check = CompressIdx(index, out _);
                    if (check != null)
                    {
                        for (int p = 0; p < N; p++)
                            if (check[p].r != decoded[p].r || check[p].a != decoded[p].a) mismatch++;
                        if (mismatch > 0)
                        {
                            decoded = check;
                            palettePx = SolvePalettes();
                        }
                    }

                    log.AppendLine($"  index block search: first error {e0:F1}, wins [{string.Join(",", wins)}], mismatch {mismatch}");
                }

                bool usedDecoded = decoded != index;
                Lap("palettes");
                if (htMask != null && direct)
                {
                    // 半調: できたパレットで 1 回だけ混ぜ方 (誤差拡散) を決め、直接の探索の目標の色をそのマスの色へ寄せる
                    // (入力を変えて何十回も圧縮し直すより速く、なめらかな所の段も同じくらい目立たない)
                    evalSom = PaletteAsSom(palettePx);
                    var tg = new float[N * 2];
                    for (int p = 0; p < N; p++)
                    {
                        tg[p * 2] = Gr(decoded[p].r);
                        tg[p * 2 + 1] = Gr(decoded[p].a);
                    }

                    var ht = Halftone(tg);
                    XI = (float[])X.Clone();
                    for (int p = 0; p < N; p++)
                    {
                        if (!htMask[p]) continue;
                        int no = ((int)ht[p * 2 + 1] * G + (int)ht[p * 2]) * DR;
                        for (int d = 0; d < DR; d++) XI[p * DR + d] += (evalSom.Nodes[no + d] - X[p * DR + d]) * HalftoneBlend;
                    }

                    Lap("halftone");
                }
                    indexF = index;
                    decodedF = decoded;
                    paletteF = palettePx;
                    usedDecodedF = usedDecoded;
                }

                // ---------------------------------------------------------- RDO (LZ4 向け): ASTC のブロックを前の似たブロックのバイト列に置き換える
                byte[] rdoRaw = plainRaw;
                int rdoReplaced = 0;
                float rdoUsed = 0;
                bool rdoMissed = false;
                long lz4Before = 0, lz4After = 0;
                if (bi == null && usedDecodedF && indexF != null)
                {
                    byte[] raw0 = plainRaw;
                    if (raw0 == null) SVCFormats.CompressIndex(indexF, cw, ch, ifmt, settings.compressionQuality, out _, out raw0);
                    // パレットで色にしたあとの誤差を直接小さくする、インデックス専用の圧縮。丸めないなら、マスの間の色も調べる
                    int between = AstcIndexEncoder.CellTable.Steps(G, settings.snapPaletteCoords);
                    bool byColor = raw0 != null && paletteF != null;
                    if (byColor && !judgeOnly)
                        foreach (float effort in new[] { 1f, 0.3f }) // 2 回目は、合わせ直したパレットでの仕上げなので軽く
                        {
                            // 誤差は、圧縮して展開したパレットの色で測る (描くときの色。圧縮前の色で選ぶと、圧縮でずれたマスを指したままになる)
                            var palC = CompressForUse(paletteF, decodedF);
                            var r0 = RefineIndex(raw0, decodedF, cw, ch, ifmt, new AstcIndexEncoder.CellTable(palC, G, KR, XI, gw, piece).Between(between), effort, log);
                            if (r0 == null) break;
                            raw0 = rdoRaw = r0;
                            decodedF = indexF = TextureUtil.DecodeRaw(r0, cw, ch, ifmt);
                            paletteF = ResolvePalettes(decodedF, paletteF, G, KR, X, N, gw, piece, settings);
                            Lap("index encoder");
                        }

                    if (raw0 != null)
                    {
                        lz4Before = TextureUtil.Lz4Size(raw0);
                        var (rawExact, decExact) = (raw0, decodedF); // 単色化・RDO の前
                        // ほぼ単色のブロックを単色にする (同じ色の単色ブロックはバイト列も同じになり、LZ4 で縮む)
                        if (settings.uniformBlockDeltaE > 0)
                        {
                            var dec1 = (Color32[])decodedF.Clone();
                            var u = UniformBlocks(raw0, dec1, cw, ch, SVCFormats.Block(ifmt), paletteF, G, KR, settings.snapPaletteCoords, settings.uniformBlockDeltaE, uniformScale, out int uniformN);
                            if (uniformN > 0)
                            {
                                raw0 = u;
                                rdoRaw = u;
                                decodedF = dec1;
                            }

                            log.AppendLine($"  uniform blocks: {uniformN} (ΔE {settings.uniformBlockDeltaE:0.#}), lz4 {lz4Before} -> {TextureUtil.Lz4Size(raw0)}");
                            Lap("uniform blocks");
                        }

                        // 色違いなし: 配布時の容量の目標から、画像以外と目安の大きさを引いた、インデックスに使ってよい大きさ
                        long sizeGoal = plain && settings.sizeTarget > 0 && !judgeOnly
                            ? IndexSizeGoal(settings, srcHi[0], Whi, Hhi, dice?.Count ?? meshRects?.Length / DiceLayout.Stride ?? 1) : 0;
                        if (settings.rdoDeltaE > 0 || byColor || sizeGoal > 0)
                        {
                            // LZ4 で実際に縮んだときだけ使う
                            var dec2 = (Color32[])decodedF.Clone();
                            byte[] r2;
                            string grow = "";
                            if (byColor)
                            {
                                // 色にしたあとの誤差で選ぶ。0 でも、誤差がほとんど増えない置き換えはする
                                float limit = RdoLimit(settings.rdoDeltaE, KR);
                                r2 = AstcIndexEncoder.Rdo(raw0, dec2, cw, ch, SVCFormats.Block(ifmt), new AstcIndexEncoder.CellTable(paletteF, G, KR, XI, gw, piece).Between(between).InLab(), limit, out rdoReplaced, out double inc);
                                grow = $", ΔE² +{inc:F0}";
                            }
                            else
                            {
                                // 縮小記録した所は、小さなずれも大きな四角に引き伸ばされるので置き換えない
                                var hold = uniformScale?.Select(v => (byte)(v < 1 ? 1 : 0)).ToArray();
                                byte[] Try(float strength, Color32[] dec, out int n) => RdoAstc(raw0, dec, indexF, plainImp, cw, ch, SVCFormats.Block(ifmt), strength, out n, hold);
                                float strength = settings.rdoDeltaE;
                                if (sizeGoal > 0)
                                {
                                    // 目標に収まる一番弱い RDO を探す (強いほど小さくなる)
                                    bool Fits(float v) => TextureUtil.Lz4HcSize(Try(v, (Color32[])decodedF.Clone(), out _)) <= sizeGoal;
                                    if (!Fits(strength))
                                    {
                                        float lo = strength, hi = Math.Max(strength, SpriteVariantBuildSettings.SizeTargetMaxRdo);
                                        rdoMissed = !Fits(hi);
                                        for (int i = 0; i < 6 && !rdoMissed; i++)
                                        {
                                            float mid = (lo + hi) / 2;
                                            if (Fits(mid)) hi = mid;
                                            else lo = mid;
                                        }

                                        strength = hi;
                                    }

                                    rdoUsed = strength;
                                    grow = $", ΔE {strength:0.##} for the size target {settings.sizeTarget} %{(rdoMissed ? " (missed)" : "")}";
                                }

                                r2 = Try(strength, dec2, out rdoReplaced);
                            }

                            long l0 = TextureUtil.Lz4Size(raw0), l2 = TextureUtil.Lz4Size(r2);
                            log.AppendLine($"  rdo: replaced {rdoReplaced} blocks, lz4 {l0} -> {l2}{grow}{(l2 < l0 ? "" : " (not used)")}");
                            if (rdoReplaced > 0 && l2 < l0)
                            {
                                rdoRaw = r2;
                                decodedF = dec2;
                                lz4After = l2;
                            }
                            else
                            {
                                rdoReplaced = 0;
                                lz4After = l0;
                            }

                            Lap("rdo");
                        }
                        else lz4After = TextureUtil.Lz4Size(raw0);

                        // なめらかな所に段差を作った置き換えは、もどす (配布時の容量の目標があるときは、容量を優先する)
                        if (sizeGoal <= 0 && rdoRaw != null && rdoRaw != rawExact)
                        {
                            rdoRaw = (byte[])rdoRaw.Clone();
                            decodedF = (Color32[])decodedF.Clone();
                            int back = RestoreSeams(rdoRaw, decodedF, rawExact, decExact, X, cw, ch, SVCFormats.Block(ifmt), paletteF, G, KR, settings.snapPaletteCoords, dice);
                            long l3 = TextureUtil.Lz4Size(rdoRaw);
                            log.AppendLine($"  block seams: restored {back} blocks, lz4 {lz4After} -> {l3}");
                            lz4After = l3;
                            Lap("block seams");
                        }

                        // ブロックを入れ替えたので、パレットを合わせ直す
                        if (byColor && rdoRaw != null && !judgeOnly) paletteF = ResolvePalettes(decodedF, paletteF, G, KR, X, N, gw, piece, settings);
                    }
                }

                // 区画は色違いごとの元画像 (位置ズレを補正する前) の範囲を 6 × 6 に分ける (目安と同じ区画で比べる)
                Quality.Grid GridOf(int k) => new Quality.Grid(alignOx != null ? alignOx[k] : 0, alignOy != null ? alignOy[k] : 0, Ws, Hs);
                // 線対称の許容度で共有したブロックは、共有元の画質を流用する (元の画素と比べる代わりに、共有元の元の画素と比べる)
                Color32[] OrigFor(int k)
                {
                    if (dice == null || !dice.HasRegionShares) return orig[k];
                    var o = orig[k];
                    var res = (Color32[])o.Clone();
                    for (int oy = 0; oy < H0; oy++)
                        for (int ox = 0; ox < W0; ox++)
                        {
                            int wx = ox - crop.x, wy = oy - crop.y;
                            if (wx < 0 || wy < 0 || wx >= cwW || wy >= chW) continue;
                            if (!dice.RegionSourceOf(wx, wy, k, out int sx, out int sy)) continue;
                            int ix = sx + crop.x, iy = sy + crop.y;
                            if (ix >= 0 && iy >= 0 && ix < W0 && iy < H0) res[oy * W0 + ox] = o[iy * W0 + ix];
                        }

                    return res;
                }

                // ---------------------------------------------------------- パレットの圧縮。画質の計測・プレビュー・.svcset のパレットの色は、圧縮して展開した色にする
                byte[] paletteRaw = null;
                string palNote = null;
                var palFmt = plain || paletteF == null ? SVCPaletteFormat.Uncompressed : settings.paletteFormat;
                // マスの使われ方 (圧縮で、よく使うマスとグラデーションで隣り合うマスの色を優先して保つ)
                var usage = palFmt == SVCPaletteFormat.Uncompressed && !settings.autoTune || plain || paletteF == null || decodedF == null || decodedF.Length < N
                    ? null : PaletteEncoder.Measure(decodedF, cw, ch, G, KR, X, care, settings.snapPaletteCoords, piece, Neighbors);
                bool palLocked = settings.keepFields != null && settings.keepFields.Contains(nameof(settings.paletteFormat)) ||
                                 settings.lockedFields != null && settings.lockedFields.Contains(nameof(settings.paletteFormat));
                if (!plain && paletteF != null && settings.measureQuality && settings.measureBaseline && !palLocked && // 固定したらその形式のまま
                    (settings.autoTune || palFmt != SVCPaletteFormat.Uncompressed))
                {
                    // 自動調整: パレットの圧縮はインデックスが決まったあとの処理なので、作り直さずに画質だけ測って決める。
                    // 最低限・目標 (目安との差。すべての色違い / 1 つ以上の色違い) と、目立つ点の上限を満たす中で一番粗い形式にする。最初の値 (画像の複雑さから) の近くから調べる
                    Progress(SVCLoc.T("パレットの圧縮を調整中", "Tuning palette compression"), 0.78f);
                    var baseFmt0 = SVCFormats.ToTextureFormat(settings.baselineBlock);
                    var basePs = new float[K0];
                    for (int k = 0; k < K0; k++) basePs[k] = BaselinePsnr(rawSrc[k], Ws, Hs, baseFmt0, settings.compressionQuality, out _, out _);
                    var origs = new Color32[K0][];
                    for (int k = 0; k < K0; k++) origs[k] = OrigFor(k);
                    var evals = new Dictionary<SVCPaletteFormat, (Color32[] pal, byte[] raw, float margin, float spots, float bands)>();
                    var srcPal = paletteF;
                    (Color32[] pal, byte[] raw, float margin, float spots, float bands)? Eval(SVCPaletteFormat f)
                    {
                        if (evals.TryGetValue(f, out var e)) return e;
                        var pal = PaletteEncoder.Compress(srcPal, G, KR, f, settings.compressionQuality, usage, out byte[] raw, out _);
                        if (pal == null || (f != SVCPaletteFormat.Uncompressed && raw == null)) return null;
                        var c = new Quality.ReconSource(o2a, cw, ch, decodedF, pal, G) { posByVariant = o2aV, snap = settings.snapPaletteCoords, point = settings.filterMode == SVCFilter.Point, easu = settings.filterMode == SVCFilter.Easu, easuMaxScale = settings.EasuScale };
                        var ps = new float[K0];
                        var sp = new float[K0];
                        var bd = new float[K0];
                        System.Threading.Tasks.Parallel.For(0, K0, k => ps[k] = Quality.PsnrReconstruction(origs[k], W0, H0, c, k, GridOf(k), out _, out sp[k], out bd[k]));
                        float worst = float.MaxValue, best = float.MinValue;
                        for (int k = 0; k < K0; k++)
                            if (!float.IsNaN(basePs[k]))
                            {
                                worst = Math.Min(worst, ps[k] - basePs[k]);
                                best = Math.Max(best, ps[k] - basePs[k]);
                            }

                        float margin = worst == float.MaxValue ? 0f : SpriteVariantAutoTuner.Margin(worst, best, settings.autoTuneMinDb, settings.autoTuneGoalDb);
                        e = (pal, raw, margin, sp.Max(), bd.Max());
                        evals[f] = e;
                        log.AppendLine($"  palette {f}: worst {worst:+0.00;-0.00} dB, best {best:+0.00;-0.00} dB, margin {margin:+0.00;-0.00} dB, spots {e.spots:P3}, bands {e.bands:P2}");
                        return e;
                    }

                    var steps = SVCFormats.PaletteFormats; // 無圧縮 → 4x4 → … → 12x12 (粗くなる順)
                    var refE = Eval(SVCPaletteFormat.Uncompressed);
                    if (refE != null)
                    {
                        float baseSpots = 0, baseBands = 0;
                        for (int k = 0; k < K0; k++)
                        {
                            var (bsp, bbd) = BaselineSpots(rawSrc[k], Ws, Hs, baseFmt0, settings.compressionQuality);
                            baseSpots = Math.Max(baseSpots, bsp);
                            baseBands = Math.Max(baseBands, bbd);
                        }

                        // なめらかな所の境目の線は、パレットの圧縮で増えやすい: 上限か、無圧縮のときの 1.2 倍まで
                        float bandLim = Math.Max(SpriteVariantAutoTuner.BandLimitFor(baseBands), refE.Value.bands * 1.2f);
                        float spotLim = Math.Max(SpriteVariantAutoTuner.SpotLimitFor(baseSpots), refE.Value.spots * 1.2f);
                        // 無圧縮は 4x4 の 4 倍の容量になる: 4x4 で残る線が上限の 4 倍までなら 4x4 のままにし、残りは設定の見直し (パレットの位置を丸めないなど) で減らす
                        float BandLim(SVCPaletteFormat f) => f == SVCPaletteFormat.ASTC_4x4 ? bandLim * 4 : bandLim;
                        bool Ok(SVCPaletteFormat f) => Eval(f) is var e && e != null && e.Value.margin >= 0 && e.Value.spots <= spotLim && e.Value.bands <= BandLim(f);
                        int i = Math.Max(0, Array.IndexOf(steps, settings.paletteFormat));
                        if (!settings.autoTune)
                        {
                            // 手動で選んだ形式: なめらかな所の境目の線が、無圧縮の 2 倍 (と目安から決まる上限) を超えるなら、超えない所まで細かくする
                            // (パレットの圧縮で近い色どうしが別々の方向へずれると、広いグラデーションに段の線・色の偏りが出る。パレットは小さいので容量の差はわずか)
                            // 線がはっきり多い (1 % 以上) ときだけ。細かくして増える容量は、インデックス (圧縮前) の 6 % まで (小さな絵ではパレットの割合が大きいので変えない)
                            float manLim = Math.Max(Math.Max(SpriteVariantAutoTuner.BandLimitFor(baseBands), refE.Value.bands * 2f), ManualBandLimit);
                            long budget = (long)(SVCFormats.Bytes(ifmt, cw, ch) * 0.06);
                            long palB0 = SVCFormats.PaletteBytes(G, KR, steps[i]);
                            int i0 = i;
                            while (i > 0 && Eval(steps[i]) is var em && em != null && em.Value.bands > manLim &&
                                   SVCFormats.PaletteBytes(G, KR, steps[i - 1]) - palB0 <= budget) i--;
                            if (i != i0)
                                palNote = SVCLoc.T(
                                    $"パレットの圧縮 {SVCFormats.Label(steps[i0])} ではなめらかな箇所に境目の線が増える ({Eval(steps[i0]).Value.bands:P2}。無圧縮 {refE.Value.bands:P2}) ため、{SVCFormats.Label(steps[i])} で作りました (形式を「固定する」と、選んだ形式のままにします)。",
                                    $"Palette compression {SVCFormats.Label(steps[i0])} adds lines in smooth areas ({Eval(steps[i0]).Value.bands:P2}; uncompressed {refE.Value.bands:P2}), so {SVCFormats.Label(steps[i])} was used (lock the format to keep your choice).");
                        }
                        else if (Ok(steps[i]))
                        {
                            while (i + 1 < steps.Length && Ok(steps[i + 1])) i++;
                        }
                        else
                        {
                            int j = i - 1;
                            while (j >= 1 && !Ok(steps[j])) j--;
                            if (j >= 1) i = j;
                            else if (Ok(steps[0])) i = 0;
                            else
                            {
                                // どれも目標に届かない (インデックスの方が足りない): パレットで払いすぎないよう、
                                // 無圧縮より 0.25 dB 以上は悪くならず、目立つ点も増えない中で一番粗い形式にする (無ければ無圧縮)
                                i = 0;
                                for (int c = steps.Length - 1; c >= 1; c--)
                                    if (Eval(steps[c]) is var ec && ec != null && ec.Value.margin >= refE.Value.margin - 0.25f && ec.Value.spots <= spotLim && ec.Value.bands <= BandLim(steps[c]))
                                    {
                                        i = c;
                                        break;
                                    }
                            }
                        }

                        // 自動調整の下限・上限 (外れたら、範囲の中で一番近い形式)
                        if (settings.autoTune && SVCPresets.Range(settings, nameof(settings.paletteFormat), out float plo, out float phi) && ((int)steps[i] < plo || (int)steps[i] > phi))
                        {
                            int best = -1;
                            for (int c = 0; c < steps.Length; c++)
                                if ((int)steps[c] >= plo && (int)steps[c] <= phi && Eval(steps[c]) != null && (best < 0 || Math.Abs(c - i) < Math.Abs(best - i))) best = c;
                            if (best >= 0) i = best;
                        }

                        palFmt = steps[i];
                        var chosen = Eval(palFmt).Value;
                        paletteF = chosen.pal;
                        paletteRaw = palFmt == SVCPaletteFormat.Uncompressed ? null : chosen.raw;
                        if (settings.autoTune) settings.paletteFormat = palFmt; // .svcset の設定に、決めた形式を残す (手動の設定は書き換えない)
                        log.AppendLine($"  palette compression ({(settings.autoTune ? "auto" : "checked")}): {palFmt}");
                    }
                }
                else if (palFmt != SVCPaletteFormat.Uncompressed)
                {
                    var pdec = PaletteEncoder.Compress(paletteF, G, KR, palFmt, settings.compressionQuality, usage, out paletteRaw, out string perr);
                    if (pdec != null && paletteRaw != null) paletteF = pdec;
                    else
                    {
                        log.AppendLine("  palette compression failed: " + perr);
                        palFmt = SVCPaletteFormat.Uncompressed;
                        paletteRaw = null;
                    }
                }

                Lap("palette compression");

                // パレットを圧縮してずれた色を、インデックスで取り戻す: 展開したパレットの色で誤差を測り直し、
                // インデックスのブロックを選び直す (パレットは解き直さない。ずれたマスの代わりに、色の近いとなりのマスを指す)
                if (PostPaletteRefine > 0 && palFmt != SVCPaletteFormat.Uncompressed && rdoRaw != null && paletteF != null && !judgeOnly && bi == null)
                {
                    var cells = new AstcIndexEncoder.CellTable(paletteF, G, KR, XI, gw, piece).Between(AstcIndexEncoder.CellTable.Steps(G, settings.snapPaletteCoords));
                    var r1 = RefineIndex(rdoRaw, decodedF, cw, ch, ifmt, cells, PostPaletteRefine, log);
                    if (r1 != null)
                    {
                        var dec1 = TextureUtil.DecodeRaw(r1, cw, ch, ifmt);
                        // 選び直したブロックは、RDO で前のブロックと同じバイト列にした所も変わる。RDO をかけ直す
                        if (lz4After > 0)
                        {
                            float limit = RdoLimit(settings.rdoDeltaE, KR);
                            var dec2 = (Color32[])dec1.Clone();
                            var r2 = AstcIndexEncoder.Rdo(r1, dec2, cw, ch, SVCFormats.Block(ifmt), cells.InLab(), limit, out int rep2, out _);
                            long l1 = TextureUtil.Lz4Size(r1), l2 = TextureUtil.Lz4Size(r2);
                            if (rep2 > 0 && l2 < l1)
                            {
                                int back = RestoreSeams(r2, dec2, r1, dec1, X, cw, ch, SVCFormats.Block(ifmt), paletteF, G, KR, settings.snapPaletteCoords, dice);
                                if (back > 0)
                                {
                                    l2 = TextureUtil.Lz4Size(r2);
                                    log.AppendLine($"  block seams: restored {back} blocks");
                                }

                                r1 = r2;
                                dec1 = dec2;
                                l1 = l2;
                            }

                            log.AppendLine($"  rdo again: replaced {rep2} blocks, lz4 {lz4After} -> {l1}");
                            // LZ4 が大きく増えるなら選び直さない (配布の大きさを優先)
                            if (l1 > lz4After * 1.02) r1 = null;
                            else lz4After = l1;
                        }

                        if (r1 != null)
                        {
                            rdoRaw = r1;
                            decodedF = indexF = dec1;
                        }
                    }

                    Lap("index for compressed palette");
                }

                // ---------------------------------------------------------- report (CPU で再構成して PSNR)
                var report = new SpriteVariantReport
                {
                    sourceWidth = W0,
                    sourceHeight = H0,
                    indexRect = indexRect,
                    indexFormat = bi != null ? SVCLoc.T("ベースと共通 ", "shared with base ") + bi.data.indexBlock : settings.indexBlock.ToString(),
                    indexBytes = bi != null ? 0 : SVCFormats.Bytes(settings.indexBlock, cw, ch),
                    paletteBytes = plain ? 0 : SVCFormats.PaletteBytes(G, KR, palFmt),
                    baselineFormat = settings.baselineBlock.ToString(),
                    // 目安の容量は、元画像をそのまま (縮小しないで) 圧縮したもの
                    baselineBytesTotal = K0 * SVCFormats.Bytes(settings.baselineBlock, ds < 0.999f ? Whi : Ws, ds < 0.999f ? Hhi : Hs),
                    downscale = ds,
                    alignSourceWidth = alignOx != null ? Ws : 0,
                    alignSourceHeight = alignOx != null ? Hs : 0,
                    alignOffsets = alignOx?.SelectMany((x, i) => new[] { x, alignOy[i] }).ToArray(),
                    mirror = mirrorNote ?? gridNote ?? "",
                    alignment = alignNote ?? "",
                };

                // 描くときにパレットを 1 回だけ読む所 (2×2 のインデックスが同じ) の割合
                if (paletteF != null && decodedF != null && decodedF.Length >= cw * ch && cw > 1 && ch > 1)
                {
                    long same = 0, all = 0;
                    for (int y = 0; y + 1 < ch; y++)
                        for (int x = 0; x + 1 < cw; x++)
                        {
                            var c00 = decodedF[y * cw + x];
                            var c10 = decodedF[y * cw + x + 1];
                            var c01 = decodedF[(y + 1) * cw + x];
                            var c11 = decodedF[(y + 1) * cw + x + 1];
                            // シェーダーと同じ判定: 丸めるなら丸めた位置が同じか、丸めないなら値が同じか
                            bool snapQ = settings.snapPaletteCoords;
                            float U(byte c) => Quality.ToGrid(c, G, snapQ);
                            bool eq = snapQ
                                ? U(c00.r) == U(c10.r) && U(c00.r) == U(c01.r) && U(c00.r) == U(c11.r) && U(c00.a) == U(c10.a) && U(c00.a) == U(c01.a) && U(c00.a) == U(c11.a)
                                : c00.r == c10.r && c00.r == c01.r && c00.r == c11.r && c00.a == c10.a && c00.a == c01.a && c00.a == c11.a;
                            if (eq)
                            {
                                Quality.Recon(c00, paletteF, G, 0, out _, out _, out _, out float a0, settings.snapPaletteCoords);
                                if (a0 <= 0) continue; // 透明な所は数えない
                            }

                            all++;
                            if (eq) same++;
                        }

                    report.uniformQuads = all > 0 ? same / (float)all : -1;
                }

                // ---------------------------------------------------------- FSR 1 とバイリニアの使い分け (区間ごと。描いた結果で選ぶ)
                bool[][] bilOf = null;
                if (dice != null && settings.filterMode == SVCFilter.Easu && !(MeasuredRefine.Current != null && MeasuredRefine.Current.pass1))
                {
                    // 追加の色違いは、ベースが描いた結果で選んだ印をそのまま使う
                    if (bi == null || settings.easuUse != SVCEasuUse.Auto)
                    {
                        // 2 倍に拡大したときの手本。大きな絵では時間がかかりすぎるので使わない
                        Upscaler[] up = null;
                        if (settings.upscaleHint > 0 && settings.easuUse == SVCEasuUse.Auto && (long)Whi * Hhi * srcHi.Length <= UpscaleChoicePixels)
                        {
                            up = detail?.up ?? srcHi.Select(s => Upscaler.Get(Downscaler.Premul(s), Whi, Hhi)).ToArray();
                            if (up.Any(u => u == null)) up = null;
                            else
                                foreach (var u in up) u.Need(new[] { new RectInt(0, 0, Whi, Hhi) });
                        }

                        FilterChoice.Choose(dice, indexRect, new Quality.ReconSource(o2a, cw, ch, decodedF, paletteF, G) { snap = settings.snapPaletteCoords }, srcHi, Whi, Hhi, Ws, Hs, alignOx, alignOy, settings.easuUse, log, up);
                    }
                    if (dice.bilinear != null) bilOf = FilterChoice.Pixels(dice, W0, H0, indexRect, dice.HasMasks ? K0 : 1);
                    Lap("filter choice");
                }

                float[][] ourCells = null;
                if (settings.measureQuality)
                {
                    Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.8f);
                    report.measured = true;
                    report.psnr = new float[K0];
                    report.metric = (int)Quality.UsedMetric;
                    ourCells = new float[K0][];
                    var cellsOut = ourCells;
                    report.spotRatio = new float[K0];
                    report.bandRatio = new float[K0];
                    var ctx = new Quality.ReconSource(o2a, cw, ch, decodedF, paletteF, G)
                    { posByVariant = o2aV, snap = settings.snapPaletteCoords, point = settings.filterMode == SVCFilter.Point, easu = settings.filterMode == SVCFilter.Easu, easuMaxScale = settings.EasuScale, bilinear = bilOf };

                    System.Threading.Tasks.Parallel.For(0, K0, k =>
                        report.psnr[k] = Quality.PsnrReconstruction(OrigFor(k), W0, H0, ctx, k, GridOf(k), out cellsOut[k], out report.spotRatio[k], out report.bandRatio[k]));
                    log.AppendLine($"  bands: {string.Join(", ", report.bandRatio.Select(v => v.ToString("P2")))}");
                    report.psnrCellMedian = cellsOut.Select(Quality.Median).ToArray();
                    // 加工後の画像との画質 (= 圧縮でどれだけ再現できたか) と、大きな誤差の画素の割合
                    if (processedFull != null)
                    {
                        report.psnrProcessed = new float[K0];
                        report.spotRatioProcessed = new float[K0];
                        var pf = processedFull;
                        System.Threading.Tasks.Parallel.For(0, K0, k =>
                            report.psnrProcessed[k] = Quality.PsnrReconstruction(pf[k], W0, H0, ctx, k, GridOf(k), out _, out report.spotRatioProcessed[k], out _));
                    }
                }

                Lap("quality");
                // 縮小したら、目安は書き出す内容ができてから元画像の大きさで測る (下の MeasureAgainstOriginal)
                if (settings.measureBaseline && ds < 0.999f && !settings.measureAtWorkScale) { }
                else if (settings.measureBaseline)
                {
                    report.baselineMeasured = true;
                    report.baselinePsnr = new float[K0];
                    report.baselineSpotRatio = new float[K0];
                    report.baselineBandRatio = new float[K0];
                    report.diffCellMedian = new float[K0];
                    report.cellsBelowBaseline = new float[K0];
                    const int NC = Quality.Grid.N * Quality.Grid.N;
                    report.cellDiff = Enumerable.Repeat(float.NaN, K0 * NC).ToArray();
                    var baseFmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
                    for (int k = 0; k < K0; k++)
                    {
                        report.baselinePsnr[k] = BaselinePsnr(rawSrc[k], Ws, Hs, baseFmt, settings.compressionQuality, out long bd, out var baseCells);
                        (report.baselineSpotRatio[k], report.baselineBandRatio[k]) = BaselineSpots(rawSrc[k], Ws, Hs, baseFmt, settings.compressionQuality);
                        report.baselineDistTextureBytes += bd;
                        // 区画ごとの差 (このセット − 目安) の中央値・最低
                        if (ourCells != null && ourCells[k] != null && baseCells != null)
                        {
                            var d = ourCells[k].Select((v, i) => i < baseCells.Length ? v - baseCells[i] : float.NaN).ToArray();
                            report.diffCellMedian[k] = Quality.Median(d);
                            for (int c = 0; c < NC && c < d.Length; c++) report.cellDiff[k * NC + c] = d[c];
                            var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                            report.cellsBelowBaseline[k] = valid.Length > 0 ? valid.Count(v => v < 0) / (float)valid.Length : float.NaN;
                        }
                        else report.diffCellMedian[k] = report.cellsBelowBaseline[k] = float.NaN;

                        Progress(SVCLoc.T("目安の画質を計測中", "Measuring the reference"), 0.82f + 0.12f * (k + 1) / K0);
                    }

                    MeasureReferenceSlope(report, settings, rawSrc, Ws, Hs, K0, 1f, SVCDownscale.Fit);
                }
                else report.baselineDistTextureBytes = report.baselineBytesTotal; // 圧縮していないので、圧縮されないものとみなす

                Lap("baseline");
                report.notes = usedDecodedF ? "" : SVCLoc.T("ASTC の展開結果を取得できず、圧縮前の座標で推定しました。",
                    "Could not decode ASTC; palettes were solved against uncompressed coordinates.");
                if (palNote != null) report.notes = (report.notes.Length > 0 ? report.notes + "\n" : "") + palNote;
                if (downscalePsnr != null)
                {
                    // 画質は元画像の大きさで描いて元画像と比べる (縮小で失われた分を含む)。縮小だけで失われた分も書いておく
                    report.downscalePsnr = downscalePsnr;
                    report.notes = (report.notes.Length > 0 ? report.notes + "\n" : "") + SVCLoc.T(
                        $"縮小率 {ds:0.##}: 画質は元画像の大きさで描いて元画像と比べています (縮小で失われた分を含む。目安の画質も同じ縮小率で縮小してから圧縮したもの、目安の容量は縮小しない元画像のもの)。縮小して描き戻しただけの絵は {string.Join(" / ", downscalePsnr.Select(v => v.ToString("F1")))} dB です。",
                        $"Downscale {ds:0.##}: quality is measured by drawing at the original size and comparing with the original (including what downscaling lost; the reference quality is the original downscaled the same way and compressed; the reference size is that of the full-size original). The downscaled image drawn back alone scores {string.Join(" / ", downscalePsnr.Select(v => v.ToString("F1")))} dB.");
                }

                // ---------------------------------------------------------- 書き出す内容
                GetSpriteInfo(sources[0], Ws, Hs, out Vector2 pivotPx, out float ppu);
                // ウィンドウの設定で上書き (画像のインポート設定の Pixels Per Unit・Pivot に相当)
                if (settings.pixelsPerUnit > 0) ppu = settings.pixelsPerUnit * Ws / Whi; // 縮小したら、表示の大きさが変わらないように
                if (settings.pivot != SVCPivot.Source) pivotPx = Vector2.Scale(PivotFraction(settings.pivot, settings.customPivot), new Vector2(Ws, Hs));
                pivotPx += alignShift0; // 位置ズレを補正したら、1 枚目の元画像の位置に合わせる
                var pivot = new Vector2((pivotPx.x - indexRect.x) / indexRect.width, (pivotPx.y - indexRect.y) / indexRect.height);
                if (bi != null)
                {
                    ppu = bi.data.pixelsPerUnit;
                    pivot = bi.data.pivot;
                }

                var data = new SvcSetData
                {
                    baseSetGuid = bi?.guid,
                    baseInputHash = bi?.data.inputHash,
                    gridSize = G,
                    edgeInset = bi != null ? bi.data.edgeInset : settings.filterMode == SVCFilter.Point || settings.noPadding ? EdgeInset : 0f,
                    variantNames = variantNames.ToArray(),
                    indexWidth = cw,
                    indexHeight = ch,
                    pixelsPerUnit = ppu,
                    heightScale = bi != null ? bi.data.heightScale : Hs / (float)Hhi * Whi / Ws,
                    pivot = pivot,
                    indexBlock = ifmt,
                    compressionQuality = settings.compressionQuality,
                    sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                    sourcePaths = sourcePaths.ToArray(),
                    settings = settings,
                    report = report,
                    builderVersion = BuilderVersion,
                    indexOutline = outlineAlpha != null ? TextureUtil.GenerateOutline(outlineAlpha, cwW, chW) : null,
                    palettePng = plain ? null : TextureUtil.EncodePng(paletteF, G, G * KR),
                    paletteAstc = plain ? null : paletteRaw,
                    paletteFormat = plain ? SVCPaletteFormat.Uncompressed : palFmt,
                    plain = plain,
                    processedPng = MeasuredRefine.Current != null && MeasuredRefine.Current.pass1 ? null : ProcessedPng(processedFull),
                };

                dice?.WriteTo(data);
                data.meshRects = meshRects;
                if (bi == null)
                {
                    // インデックスは .svcset の中に入れる: 圧縮前の画像と、品質を測ったのと同じ圧縮済みデータ
                    var indexTex = indexF;
                    data.indexPng = TextureUtil.EncodePng(indexTex, cw, ch);
                    if (rdoRaw != null) data.indexAstc = rdoRaw;
                    else SVCFormats.CompressIndex(indexTex, cw, ch, ifmt, settings.compressionQuality, out _, out data.indexAstc);

                    // Physics Shape: 先頭の元画像の Sprite のもの。無ければ全色違いのアルファから作った輪郭
                    var shape = settings.generatePhysicsShape ? GetSourcePhysicsShape(sources[0], Ws, Hs)?.Select(poly => poly.Select(v => v + alignShift0).ToArray()).ToList() : null;
                    if (!settings.generatePhysicsShape)
                    {
                        // 作らない
                    }
                    else if (shape != null && shape.Count > 0)
                    {
                        SetPhysicsShape(data, shape.Select(poly => poly.Select(v => v - new Vector2(indexRect.x, indexRect.y)).ToArray()).ToList(), "source");
                    }
                    else if (data.indexOutline != null)
                    {
                        var half = new Vector2(cwW * 0.5f, chW * 0.5f);
                        SetPhysicsShape(data, data.indexOutline.Select(poly => poly.Select(v => v + half).ToArray()).ToList(), "alpha");
                    }
                }

                // 描く画素数 (描画負荷の目安): Sprite の四角形の面積
                long drawnPx = DicedSprite.CoveredPixels(data);

                long opaqueCount = 0;
                for (int i = 0; i < W0 * H0; i++)
                    foreach (var ov in orig)
                        if (ov[i].a > 0)
                        {
                            opaqueCount++;
                            break;
                        }

                report.drawPixels = drawnPx;
                // インデックスの内訳 (区間の面積は作業用の画像の画素)
                {
                    var qr = data.QuadRects;
                    const int S7 = DiceLayout.Stride;
                    int nq = qr.Length / S7;
                    report.indexQuads = DicedSprite.QuadCount(data);
                    double baseArea = 0, shrunk = 0, reused = 0, alt = 0, magnified = 0;
                    for (int r = 0; r < nq; r++)
                    {
                        double a = (double)qr[r * S7 + 2] * qr[r * S7 + 3];
                        int t = qr[r * S7 + 6];
                        long m = data.diceMasks != null && r < data.diceMasks.Length ? data.diceMasks[r] : 0;
                        double ar = DiceLayout.AreaRatio(qr, r);
                        if (ar > 1) magnified += a;
                        if (data.IsVariantOnly(r))
                        {
                            alt += a;
                            report.variantBlocks++;
                            continue;
                        }

                        baseArea += a;
                        if (ar < 1) shrunk += a;
                        if ((t & DiceLayout.ReuseFlag) != 0) reused += a;
                    }

                    if (dice?.units != null) (report.ownPictures, report.ownPlaces) = (dice.units.slots.Count, dice.units.places.Sum(p => BitCount(p.mask)));
                    report.shrunkAreaRatio = baseArea > 0 ? (float)(shrunk / baseArea) : 0;
                    report.magnifiedAreaRatio = baseArea > 0 ? (float)(magnified / baseArea) : 0;
                    report.reusedAreaRatio = baseArea > 0 ? (float)(reused / baseArea) : 0;
                    report.variantBlockAreaRatio = baseArea > 0 ? (float)(alt / baseArea) : 0;
                }

                // 配布時の大きさ (画像): 実際にゲームに入る生データを LZ4 (Unity のビルド・AssetBundle が端末に置く形) で圧縮した大きさ
                report.distTextureBytes = TextureUtil.Lz4HcSize(data.indexAstc)
                                          + (plain ? 0 : paletteRaw != null ? TextureUtil.Lz4HcSize(paletteRaw) : TextureUtil.Lz4HcSize(paletteF));
                report.opaquePixels = opaqueCount;
                report.rdoBlocks = rdoReplaced;
                report.rdoUsed = rdoUsed;
                report.sizeTargetMissed = rdoMissed;
                if (rdoMissed)
                    report.notes = (string.IsNullOrEmpty(report.notes) ? "" : report.notes + "\n") + SVCLoc.T(
                        $"「配布時の容量の目標」{settings.sizeTarget} % に届きませんでした (これ以上 RDO を強めると崩れが目立つので止めました)。縮小率を下げるか、拡大記録をオフにするか、インデックスの圧縮を粗くしてください。",
                        $"The distribution size target of {settings.sizeTarget} % was not reached (stronger RDO would show visible damage). Lower the downscale, turn off magnify recording, or use a coarser index block.");
                report.translucentRatio = drawnPx > 0 ? (float)(orig[0].Count(c => c.a > 0 && c.a < 255) / (double)drawnPx) : 0;
                report.lz4BeforeRdo = lz4Before;
                report.lz4AfterRdo = lz4After;
                // 比べる相手: 元画像の Sprite を Unity が作ったメッシュ (Tight) で描いたときの画素数 (1 枚の平均)
                long meshPx = 0;
                int meshN = 0;
                foreach (var srcTex in sources)
                {
                    long a = SpriteMeshPixels(srcTex);
                    if (a <= 0) continue;
                    meshPx += a;
                    meshN++;
                }

                report.baselineDrawPixels = meshN > 0 ? meshPx / meshN : (long)(opaqueCount * 1.15);

                if (ds < 0.999f && !settings.measureAtWorkScale && (settings.measureQuality || settings.measureBaseline))
                {
                    Progress(SVCLoc.T("元画像の大きさで画質を計測中", "Measuring quality at the original size"), 0.96f);
                    MeasureAgainstOriginal(data, srcHi, Whi, Hhi, settings, K0, ds, dsMethod, log);
                    Lap("quality (original size)");
                }

                EstimateOtherBytes(data);
                Lap("encode png");
                log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
                var fbLog = MeasuredRefine.Current;
                if (fbLog?.repairLog != null) log.AppendLine(fbLog.repairLog);
                if (fbLog != null && fbLog.pass1)
                    fbLog.pass1Times = string.Join(", ", log.ToString().Split('\n').Select(l => l.Trim())
                        .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[a-zA-Z +()]+: \d+\.\d\ds$")));
                else if (fbLog != null && fbLog.pass1Times != null)
                    log.AppendLine($"  pass 1: {fbLog.pass1Times}; render + plan {fbLog.betweenSeconds:F2}s");
                logText = log.ToString();
                return data;
            }
        }

        // ------------------------------------------------------------------ 追加の色違い (ベースのインデックスを共通で使う)
        /// <summary>ベースのセットから、インデックスを使うのに必要な情報。</summary>
        internal sealed class BaseIndex
        {
            public string guid;
            public string path;
            public SvcSetData data;
            public Color32[] decoded;      // インデックスを ASTC で圧縮・展開したもの (実際に描画で使われる値)
            public Color32[] palette;      // ベースのパレット (初期値に使う)
            public int baseVariants;
        }

        /// <summary>ベースのセットを読む。ベース自身が追加の色違いなら、さらにそのベースをたどる。</summary>
        /// <summary>追加の色違いのベース (をたどった一番元) のセットの設定。見つからなければ null。</summary>
        internal static SpriteVariantBuildSettings BaseSettings(string guid)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var d = SvcSetFile.Read(path);
                if (!d.IsAddOn) return d.settings;
                guid = d.baseSetGuid;
            }

            return null;
        }

        internal static BaseIndex LoadBase(string guid, int W, int H)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットが見つかりません (GUID ", "Base set not found (GUID ") + guid + ")");
                var d = SvcSetFile.Read(path);
                if (d.IsAddOn)
                {
                    guid = d.baseSetGuid;
                    continue;
                }

                if (d.plain)
                    throw new InvalidOperationException(SVCLoc.T("「色違いを作る予定がない」で作ったセットはベースにできません",
                        "A set built with \"No color variants planned\" cannot be a base"));
                if (d.diceMasks != null && d.diceMasks.Any(m => m != 0)) // JSON から読むと、無いときも空の配列になる
                    throw new InvalidOperationException(SVCLoc.T("「色違いごとのブロックを持つ」で作ったセットはベースにできません", "A set built with \"Per-variant blocks\" can't be used as a base"));
                // 位置ズレを補正したベースは、補正前の元画像の大きさと比べる
                int bw = d.report.alignSourceWidth > 0 ? d.report.alignSourceWidth : d.report.sourceWidth;
                int bh = d.report.alignSourceHeight > 0 ? d.report.alignSourceHeight : d.report.sourceHeight;
                if (bw != W || bh != H)
                    throw new InvalidOperationException(SVCLoc.T(
                        $"画像サイズがベースのセットと違います (ベース {bw}x{bh} / 追加 {W}x{H})",
                        $"Image size differs from the base set (base {bw}x{bh} / add-on {W}x{H})"));
                if (d.indexPng == null && d.indexAstc == null)
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットにインデックスがありません。ベースを作り直してください: ",
                        "The base set has no index. Rebuild the base: ") + path);
                var px = d.IndexPixels(out int iw, out int ih);
                string err = null;
                // 圧縮前の PNG があれば圧縮して展開、無ければ ASTC を展開したもの (IndexPixels) がそのまま描かれる値
                var dec = d.indexPng != null ? SVCFormats.CompressIndex(px, iw, ih, d.indexBlock, d.compressionQuality, out err, out _) : px;
                if (dec == null) throw new InvalidOperationException(d.indexBlock + ": " + err);
                var pal = d.palettePng != null ? TextureUtil.DecodePng(d.palettePng, out _, out _) : null;
                return new BaseIndex { guid = guid, path = path, data = d, decoded = dec, palette = pal, baseVariants = pal != null ? pal.Length / Math.Max(1, d.gridSize * d.gridSize) : 0 };
            }

            throw new InvalidOperationException(SVCLoc.T("ベースのセットのたどりが深すぎます", "Base set chain is too deep"));
        }

        /// <summary>
        /// パレットで色にしたあとの誤差が小さくなるように、インデックスの ASTC のブロックを作り直す (AstcIndexEncoder)。良くならなければ null。
        /// </summary>
        static byte[] RefineIndex(byte[] raw, Color32[] decoded, int cw, int ch, SVCFormat fmt, AstcIndexEncoder.CellTable errors, float effort, System.Text.StringBuilder log)
        {
            var dec = (Color32[])decoded.Clone();
            var r = AstcIndexEncoder.Refine(raw, dec, cw, ch, SVCFormats.Block(fmt), errors, effort, out int n, out double before, out double after);
            var chk = n > 0 ? TextureUtil.DecodeRaw(r, cw, ch, fmt) : null;
            int bad = 0;
            if (chk != null)
                for (int p = 0; p < chk.Length; p++)
                    if (chk[p].r != dec[p].r || chk[p].a != dec[p].a) bad++;
            log?.AppendLine($"  index encoder: {n} blocks, error {before:F2} -> {after:F2}, lz4 {TextureUtil.Lz4Size(raw)} -> {TextureUtil.Lz4Size(r)}{(bad > 0 ? $", {bad} pixels decode differently (not used)" : "")}");
            return n > 0 && bad == 0 ? r : null;
        }

        /// <summary>決まったインデックス (展開後) のまま、パレットを最小二乗で解き直す。init = 今のパレット (使われないマスはこの色に近いまま)。</summary>
        static Color32[] ResolvePalettes(Color32[] decoded, Color32[] init, int G, int K, float[] X, int N, float[] gw, int[] piece, SpriteVariantBuildSettings settings)
        {
            int D = K * 4, GG = G * G;
            var uv = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                uv[p * 2] = Quality.ToGrid(decoded[p].r, G, settings.snapPaletteCoords);
                uv[p * 2 + 1] = Quality.ToGrid(decoded[p].a, G, settings.snapPaletteCoords);
            }

            var px = new Color32[GG * K];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var xk = new float[N * 4];
                var wk = new float[N];
                for (int p = 0; p < N; p++)
                {
                    Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                    wk[p] = piece != null && piece[p] < 0 ? 0f : gw == null ? 1f : gw[p * K + k] + 1e-6f; // 使わない場所は何を指しているか分からない
                }

                var i4 = new float[GG * 4];
                for (int i = 0; i < GG; i++)
                {
                    var c = init[k * GG + i];
                    i4[i * 4] = c.r / 255f;
                    i4[i * 4 + 1] = c.g / 255f;
                    i4[i * 4 + 2] = c.b / 255f;
                    i4[i * 4 + 3] = c.a / 255f;
                }

                var pal = PaletteSolver.Solve(xk, N, 4, uv, G, i4, settings.paletteSmoothness, wk);
                for (int i = 0; i < GG; i++)
                    px[k * GG + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]), ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
            });
            return px;
        }

        /// <summary>
        /// 追加の色違いのパレットを作る。インデックスは固定なので、色違いごとに最小二乗でパレットを解くだけ。
        /// </summary>
        static Color32[] AddOnPalettes(BaseIndex bi, float[] X, int D, int K, int cw, int ch, int[] piece, SpriteVariantBuildSettings settings)
        {
            int G = bi.data.gridSize, N = cw * ch;
            float toGrid = (G - 1) / 255f;
            var uvDec = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                uvDec[p * 2] = Quality.ToGrid(bi.decoded[p].r, G, settings.snapPaletteCoords);
                uvDec[p * 2 + 1] = Quality.ToGrid(bi.decoded[p].a, G, settings.snapPaletteCoords);
            }

            // パレットの初期値: ベースの色違いの平均 (使われないマスの色が自然になる)
            var init = new float[G * G * 4];
            if (bi.palette != null && bi.baseVariants > 0)
            {
                for (int k = 0; k < bi.baseVariants; k++)
                    for (int i = 0; i < G * G; i++)
                    {
                        var c = bi.palette[k * G * G + i];
                        init[i * 4] += c.r / 255f / bi.baseVariants;
                        init[i * 4 + 1] += c.g / 255f / bi.baseVariants;
                        init[i * 4 + 2] += c.b / 255f / bi.baseVariants;
                        init[i * 4 + 3] += c.a / 255f / bi.baseVariants;
                    }
            }

            // どの区間も使わないテクセルは、インデックスが何を指しているか分からないので数えない
            // (透明な画素として数えると、使っているマスの色が透明へ引っ張られる)
            var w = piece?.Select(r => r < 0 ? 0f : 1f).ToArray();
            var px = new Color32[G * G * K];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var xk = new float[N * 4];
                for (int p = 0; p < N; p++) Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, init, settings.paletteSmoothness, w);
                for (int i = 0; i < G * G; i++)
                    px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]), ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
            });
            return px;
        }

        // ---- 画像以外でゲームに入るものの大きさ。Unity 6 で、同じ型のオブジェクトを 1 つ / 2 つバイナリでシリアライズした
        // 差 (= 1 つ増えたときの大きさ。型情報などの固定分を除く) を測った値 (InternalEditorUtility.SaveToSerializedFileAndForget)
        const int MaterialBytes = 560;          // マテリアル 1 つ (UI 用は約 690)
        const int SetBaseBytes = 400;           // SpriteVariantSet (ScriptableObject) の固定分 (+ 色違いの名前)
        const int SpriteBaseBytes = 850;        // Sprite 1 つの固定分 (メッシュ・Physics Shape を除く)
        /// <summary>
        /// レイアウトの損得の判断での、四角形 1 つの重み。実際の大きさは 92 B (SpriteVertexBytes × 4) だが、四角形が増えると描く負荷も増え、
        /// 見積もりほどインデックスが減らないことが多いので重くする。
        /// </summary>
        const int SpriteQuadBytesRaw = 172;
        /// <summary>
        /// LZ4 (AssetBundle の圧縮) で縮む割合の目安: Sprite の頂点・三角形のデータは約 55 %、インデックスの ASTC は約 85 % になる。
        /// 損得の判断で LZ4 を考えるときは、四角形 1 つの重みをこの比 (約 0.65 倍) にする。
        /// </summary>
        const double Lz4QuadRatio = 0.55, Lz4IndexRatio = 0.85;
        /// <summary>損得の判断での四角形 1 つの重み (LZ4 を考えるなら軽くする)。ビルドの最初に設定から決める。</summary>
        static double s_quadCostScale = 1;
        internal static double SpriteQuadBytes => SpriteQuadBytesRaw * s_quadCostScale;
        const int SpriteVertexBytes = 23;       // Sprite の頂点 1 つ: 位置 12 + UV 8 + 添字 3 (AssetBundle の中身で確認。四角形 1 つ 92 B)
        const int PhysicsShapeBytes = 1500;     // 元画像の Sprite の Physics Shape (目安との比較用。ジャケットで約 1.1〜1.7 KB)
        const int PhysicsShapeBaseBytes = 0;    // このセットの Physics Shape: 固定分 + 形 1 つあたり + 点 1 つあたり 8 バイト
        const int PhysicsShapePerShapeBytes = 60;
        const int TextureHeaderBytes = 210;     // テクスチャ 1 枚の画素以外

        // ---- 実行時のメモリ (画像以外)。エディタで Profiler.GetRuntimeMemorySizeLong を測った値 (プレイヤーでは少し小さい)
        const int MaterialRuntimeBytes = 2300;
        const int SetRuntimeBytes = 500;
        const int SpriteRuntimeBytes = 1500;
        const int SpriteRuntimeQuadBytes = 100;
        const int PhysicsRuntimePointBytes = 8;
        const int TextureRuntimeBytes = 300;              // テクスチャ 1 枚の画素以外 (画素は GPU 上の大きさで数える)
        const int BaselineSpriteRuntimeMeshBytes = 3100;  // 目安: 元画像の Sprite (Tight メッシュ、ジャケットで 127 頂点) の頂点・三角形
        const int BaselinePhysicsPoints = 120;
        // 画像以外をビルドで圧縮したときの大きさの比 (マテリアル・Sprite を Deflate で測ると約 0.26〜0.33。LZ4 はその 1.5 倍ほど)
        const float OtherLz4Ratio = 0.45f;

        /// <summary>目安 (元画像をそのまま Sprite にしたもの) 1 枚あたりの画像以外の大きさ (Sprite + Physics Shape + テクスチャの画素以外)。</summary>
        public const int BaselineOtherBytesPerImage = SpriteBaseBytes + 4 * SpriteVertexBytes + PhysicsShapeBytes + TextureHeaderBytes;

        /// <summary>
        /// 画像以外でゲームに入るもの (マテリアル・ScriptableObject・Sprite・Physics Shape・テクスチャの画素以外) を推定し、
        /// 内訳と合計を report に入れる。
        /// </summary>
        public static void EstimateOtherBytes(SvcSetData d)
        {
            var r = d.report;
            // マテリアル: SpriteRenderer 用 1 つ (色違いは Renderer Shader User Value) + UI 用
            bool ui = d.settings != null && d.settings.generateUiMaterial;
            int variantMats = VariantMaterialCount(d);
            r.materialBytes = (long)MaterialBytes * (1 + variantMats) + (ui ? MaterialBytes + 130 : 0);
            r.setBytes = SetBaseBytes;
            if (d.variantNames != null)
                foreach (var n in d.variantNames) r.setBytes += 8 + System.Text.Encoding.UTF8.GetByteCount(n ?? "");
            // Sprite (.svcset が作る。追加の色違いはベースのものを使う)
            r.spriteBytes = 0;
            r.physicsShapeBytes = 0;
            if (!d.IsAddOn)
            {
                // 頂点 1 つ 23 B (四角形 1 つ = 4 頂点で 92 B)。ボーンのウェイトは頂点 1 つ 32 B、ボーン 1 本約 120 B
                int bonesN = d.HasBones ? d.boneData.Length / 13 : 0;
                r.spriteBytes = SpriteBaseBytes * (d.HasParts ? d.parts.Length : 1) + (long)SpriteVertexBytes * DicedSprite.VertexCount(d)
                                + (bonesN > 0 ? (long)32 * DicedSprite.VertexCount(d) + 120L * bonesN : 0);
                r.physicsShapeBytes = PhysicsShapeSize(d.HasParts
                    ? d.parts.Where(p => p.shapeCounts != null).SelectMany(p => p.shapeCounts).ToArray() : d.physicsShapeCounts);
            }

            int textures = (d.IsAddOn ? 0 : 1) + (d.plain && !d.IsShared ? 0 : 1);
            r.textureHeaderBytes = (long)TextureHeaderBytes * textures;
            r.otherBytes = r.materialBytes + r.setBytes + r.spriteBytes + r.physicsShapeBytes + r.textureHeaderBytes;

            // 実行時のメモリ (画像以外)・配布時 (圧縮後) の目安
            // 実行時: マテリアル (+ Renderer Shader User Value が使えない版では、表示する段のマテリアルを実行時に作る)
            // 色違いごとのマテリアルを作っておくなら、全部読み込まれる
            int mats = 1 + (ui ? 1 : 0) + (variantMats > 0 ? variantMats : SpriteVariantSet.UserValueSupported ? 0 : 1);
            int quads = d.IsAddOn ? 0 : DicedSprite.VertexCount(d) / 4;
            int sprites = d.IsAddOn ? 0 : 1;
            int points = d.IsAddOn || d.physicsShapeCounts == null ? 0 : d.physicsShapeCounts.Sum();
            r.runtimeOtherBytes = (long)MaterialRuntimeBytes * mats + SetRuntimeBytes + (long)SpriteRuntimeBytes * sprites
                                  + (long)SpriteRuntimeQuadBytes * quads + (long)PhysicsRuntimePointBytes * points + (long)TextureRuntimeBytes * textures;
            r.distOtherBytes = (long)(r.otherBytes * OtherLz4Ratio);
            int K = Math.Max(1, d.VariantCount);
            r.baselineOtherBytes = (long)K * BaselineOtherBytesPerImage;
            r.baselineDistOtherBytes = (long)(r.baselineOtherBytes * OtherLz4Ratio);
            r.baselineRuntimeOtherBytes = (long)K * (SpriteRuntimeBytes + BaselineSpriteRuntimeMeshBytes + PhysicsRuntimePointBytes * BaselinePhysicsPoints + TextureRuntimeBytes);
        }

        /// <summary>「色違いごとのマテリアルを作っておく」で増えるマテリアルの数 (段 0 は共通のマテリアルを使う)。</summary>
        public static int VariantMaterialCount(SvcSetData d)
        {
            if (d.settings == null || !d.settings.variantMaterials) return 0;
            int views = Math.Max(1, d.VariantCount);
            return views - 1;
        }

        /// <summary>Physics Shape の大きさ (形の数・点の数から)。</summary>
        static long PhysicsShapeSize(int[] counts)
        {
            if (counts == null || counts.Length == 0) return 0;
            return PhysicsShapeBaseBytes + (long)PhysicsShapePerShapeBytes * counts.Length + 8L * counts.Sum();
        }

        /// <summary>レポートの要約文。</summary>
        public static string Describe(SvcSetData d)
        {
            var r = d.report;
            var sb = new System.Text.StringBuilder();
            sb.Append(SVCLoc.T("容量: ", "Size: ")).Append($"{r.TotalBytes:N0} B (index {r.indexBytes:N0} + {(d.IsShared ? "color shift grid" : "palette")} {r.paletteBytes:N0} + other {r.otherBytes:N0} [materials {r.materialBytes:N0}, set {r.setBytes:N0}, sprites {r.spriteBytes:N0}, physics {r.physicsShapeBytes:N0}, texture headers {r.textureHeaderBytes:N0}])");
            if (r.baselineBytesTotal > 0) sb.Append($" / {r.baselineFormat}×{d.VariantCount} {r.BaselineTotal:N0} B = {r.SizeRatio * 100:F1}%");
            sb.AppendLine();
            if (!string.IsNullOrEmpty(r.mirror)) sb.AppendLine("  " + r.mirror);
            for (int k = 0; k < d.VariantCount; k++)
            {
                float a = r.measured && k < r.psnr.Length ? r.psnr[k] : float.NaN;
                float b = r.baselineMeasured && k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                sb.AppendLine($"  {d.variantNames[k]}: {SVCInspectorGUI.MetricName(r.metric)} {a:F2} dB  ({r.baselineFormat}: {b:F2} dB, {a - b:+0.00;-0.00} dB)");
            }

            return sb.ToString();
        }

        // ------------------------------------------------------------------ ベースライン (元画像をそのまま ASTC) のキャッシュ
        // 同じ元画像で設定だけ変えて何度もビルドするとき、毎回元画像を圧縮し直さない
        static readonly Dictionary<string, (float psnr, long deflated, float[] cells)> s_baselineCache = new Dictionary<string, (float psnr, long deflated, float[] cells)>();

        static readonly Dictionary<string, long> s_fullSizeCache = new Dictionary<string, long>(); // 縮小しない元画像を圧縮した、配布時の大きさ

        /// <param name="deflated">圧縮後の生データを LZ4 で圧縮した大きさ (配布時の目安)。</param>
        /// <summary>
        /// 縮小したとき: 書き出す内容を元画像の大きさで (シェーダーと同じ計算で) 描いて元画像と比べ、psnr を置き換える。
        /// 目安も、元画像を同じやり方・同じ縮小率で縮小して圧縮し、元画像の大きさへ引き伸ばしたものを元画像と比べる
        /// (縮小で失われる分は目安にも同じだけ入るので、目安との差は、縮小したあとの作り方の差だけになる)。
        /// </summary>
        static void MeasureAgainstOriginal(SvcSetData data, Color32[][] hi, int Whi, int Hhi,
            SpriteVariantBuildSettings settings, int K0, float ds, SVCDownscale dsMethod, System.Text.StringBuilder log)
        {
            var r = data.report;
            var grid = new Quality.Grid(0, 0, Whi, Hhi);
            float[][] ours = new float[K0][];
            if (settings.measureQuality && r.psnr != null && r.psnr.Length == K0)
            {
                r.psnrDownscaled = r.psnr.ToArray();
                for (int k = 0; k < K0 && k < hi.Length; k++)
                {
                    var img = SVCRender.RenderVariant(data, k, 1, out int w, out int h);
                    if (img == null || w != Whi || h != Hhi) continue;
                    r.psnr[k] = Quality.PsnrStraight(hi[k], img, grid, out ours[k], out float sp, out float bd);
                    if (r.bandRatio != null && k < r.bandRatio.Length) r.bandRatio[k] = bd;
                    if (r.spotRatio != null && k < r.spotRatio.Length) r.spotRatio[k] = sp;
                    if (r.psnrCellMedian != null && k < r.psnrCellMedian.Length) r.psnrCellMedian[k] = Quality.Median(ours[k]);
                }

                log?.AppendLine($"  quality at the original size: {string.Join(", ", r.psnr.Select(v => v.ToString("F2")))} dB (downscaled {string.Join(", ", r.psnrDownscaled.Select(v => v.ToString("F2")))})");
            }

            if (!settings.measureBaseline) return;
            const int NC = Quality.Grid.N * Quality.Grid.N;
            r.baselineMeasured = true;
            r.baselinePsnr = new float[K0];
            r.baselineSpotRatio = new float[K0];
            r.baselineBandRatio = new float[K0];
            r.diffCellMedian = new float[K0];
            r.cellsBelowBaseline = new float[K0];
            r.cellDiff = Enumerable.Repeat(float.NaN, K0 * NC).ToArray();
            r.baselineDistTextureBytes = 0;
            var baseFmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            for (int k = 0; k < K0 && k < hi.Length; k++)
            {
                r.baselinePsnr[k] = BaselinePsnr(hi[k], Whi, Hhi, baseFmt, settings.compressionQuality, out _, out var baseCells, ds, dsMethod);
                (r.baselineSpotRatio[k], r.baselineBandRatio[k]) = BaselineSpots(hi[k], Whi, Hhi, baseFmt, settings.compressionQuality, ds, dsMethod);
                if (ours[k] != null && baseCells != null)
                {
                    var d = ours[k].Select((v, i) => i < baseCells.Length ? v - baseCells[i] : float.NaN).ToArray();
                    r.diffCellMedian[k] = Quality.Median(d);
                    for (int c = 0; c < NC && c < d.Length; c++) r.cellDiff[k * NC + c] = d[c];
                    var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                    r.cellsBelowBaseline[k] = valid.Length > 0 ? valid.Count(v => v < 0) / (float)valid.Length : float.NaN;
                }
                else r.diffCellMedian[k] = r.cellsBelowBaseline[k] = float.NaN;
            }

            // 目安の配布時の大きさは、縮小しない元画像を圧縮したもの
            for (int k = 0; k < K0 && k < hi.Length; k++) r.baselineDistTextureBytes += FullSizeDistBytes(hi[k], Whi, Hhi, settings);

            MeasureReferenceSlope(r, settings, hi, Whi, Hhi, K0, ds, dsMethod);
        }

        /// <summary>縮小しない元画像を目安の形式で圧縮した、配布時 (LZ4 圧縮後) の大きさ。</summary>
        static long FullSizeDistBytes(Color32[] px, int w, int h, SpriteVariantBuildSettings settings)
        {
            var fmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            string key = BaselineKey(px, w, h, fmt, settings.compressionQuality, 1f, SVCDownscale.Fit);
            if (s_fullSizeCache.TryGetValue(key, out long bytes)) return bytes;
            TextureUtil.CompressAndDecode(px, w, h, fmt, settings.compressionQuality, out _, out byte[] full);
            return s_fullSizeCache[key] = full != null ? TextureUtil.Lz4HcSize(full) : SVCFormats.Bytes(settings.baselineBlock, w, h);
        }

        /// <summary>「配布時の容量の目標」に収めるための、インデックスの大きさ (LZ4 圧縮後) の上限。画像以外の分 (EstimateOtherBytes と同じ見積もり) を引く。</summary>
        static long IndexSizeGoal(SpriteVariantBuildSettings settings, Color32[] source, int w, int h, int quads)
        {
            double all = (FullSizeDistBytes(source, w, h, settings) + BaselineOtherBytesPerImage * OtherLz4Ratio) * settings.sizeTarget / 100.0;
            long other = MaterialBytes + (settings.generateUiMaterial ? MaterialBytes + 130 : 0) + SetBaseBytes + 32 + SpriteBaseBytes + 4L * SpriteVertexBytes * quads
                         + (settings.generatePhysicsShape ? PhysicsShapeBytes : 0) + TextureHeaderBytes;
            return Math.Max(1, (long)(all - other * OtherLz4Ratio));
        }

        /// <summary>
        /// 自動調整の画質と容量の交換比のために、目安の形式と 1 段違う形式 (細かい方。4x4 なら 5x5) でも目安を測る
        /// (settings.measureReferenceSlope のときだけ。結果は保存しない)。
        /// </summary>
        static void MeasureReferenceSlope(SpriteVariantReport r, SpriteVariantBuildSettings settings, Color32[][] px, int w, int h, int K0,
            float ds, SVCDownscale dsMethod)
        {
            r.referenceAltPsnr = null;
            if (!settings.measureReferenceSlope) return;
            int[] sizes = { 4, 5, 6, 8, 10, 12 };
            int b = SVCFormats.Block(settings.baselineBlock), i = Array.IndexOf(sizes, b);
            if (i < 0) return;
            var alt = SVCFormats.With(sizes[i > 0 ? i - 1 : 1], SVCFormats.IsHdr(settings.baselineBlock));
            var fmt = SVCFormats.ToTextureFormat(alt);
            int sw = ds < 0.999f ? Downscaler.Size(w, ds) : w, sh = ds < 0.999f ? Downscaler.Size(h, ds) : h;
            r.referenceAltBytesRatio = SVCFormats.Bytes(alt, sw, sh) / (float)Math.Max(1, SVCFormats.Bytes(settings.baselineBlock, sw, sh));
            var v = new float[K0];
            for (int k = 0; k < K0 && k < px.Length; k++)
                v[k] = BaselinePsnr(px[k], w, h, fmt, settings.compressionQuality, out _, out _, ds, dsMethod);
            r.referenceAltPsnr = v;
        }

        static readonly Dictionary<string, (float spots, float bands)> s_baselineSpots = new Dictionary<string, (float spots, float bands)>();

        /// <summary>目安の、色の差が大きい画素の割合と、なめらかな所の境目の線の割合 (BaselinePsnr と同じものを測る。測れなければ 0)。</summary>
        static (float spots, float bands) BaselineSpots(Color32[] px, int w, int h, TextureFormat fmt, int quality,
            float ds = 1f, SVCDownscale dsMethod = SVCDownscale.Fit)
        {
            BaselinePsnr(px, w, h, fmt, quality, out _, out _, ds, dsMethod);
            string key = BaselineKey(px, w, h, fmt, quality, ds, dsMethod);
            return s_baselineSpots.TryGetValue(key, out var s) ? s : (0f, 0f);
        }

        /// <summary>目安の結果を使い回す鍵。画素の中身で決める (同じファイルでも、手直し・縮小で中身が変われば測り直す)。</summary>
        static string BaselineKey(Color32[] px, int w, int h, TextureFormat fmt, int quality, float ds, SVCDownscale dsMethod) =>
            $"{BuildCache.Hash(px):x16}|{fmt}|{quality}|{w}x{h}|{Quality.UsedMetric}" + (ds < 0.999f ? $"|ds {ds:0.####} {dsMethod}" + (Downscaler.easu ? " easu" + Downscaler.BackProjectIterations : "") + (Downscaler.shape ? " shape" : "") : "");

        /// <summary>
        /// 目安の画質: 元画像 px をそのまま圧縮して元画像と比べる。ds が 1 未満なら、同じやり方 (dsMethod)・同じ縮小率で縮小してから圧縮し、
        /// 元の大きさへ引き伸ばして比べる (deflated は縮小した大きさで圧縮したもの)。
        /// </summary>
        static float BaselinePsnr(Color32[] px, int w, int h, TextureFormat fmt, int quality, out long deflated, out float[] cells,
            float ds = 1f, SVCDownscale dsMethod = SVCDownscale.Fit)
        {
            string key = BaselineKey(px, w, h, fmt, quality, ds, dsMethod);
            if (s_baselineCache.TryGetValue(key, out var hit))
            {
                deflated = hit.deflated;
                cells = hit.cells;
                return hit.psnr;
            }

            Color32[] b;
            string err;
            byte[] raw;
            if (ds < 0.999f)
            {
                var small = Downscaler.Apply(new[] { px }, w, h, ds, dsMethod, out int nw, out int nh)[0];
                var bs = TextureUtil.CompressAndDecode(small, nw, nh, fmt, quality, out err, out raw);
                b = bs != null ? Downscaler.Stretch(bs, nw, nh, w, h) : null;
            }
            else b = TextureUtil.CompressAndDecode(px, w, h, fmt, quality, out err, out raw);
            if (b == null)
            {
                Debug.LogWarning("[SpriteVariantCompressor] baseline: " + err);
                deflated = 0;
                cells = null;
                return float.NaN;
            }

            float v = Quality.PsnrStraight(px, b, new Quality.Grid(0, 0, w, h), out cells, out float spots, out float bands);
            s_baselineSpots[key] = (spots, bands);
            deflated = TextureUtil.Lz4HcSize(raw);
            if (s_baselineCache.Count > 4096)
            {
                s_baselineCache.Clear();
                s_baselineSpots.Clear();
                s_baselineSpots[key] = (spots, bands);
            }
            s_baselineCache[key] = (v, deflated, cells);
            return v;
        }

        // ------------------------------------------------------------------ 進捗 (間引いて表示)
        static bool s_showProgress;
        static string s_progressPrefix = "";
        static string s_progressLabel = "";

        /// <summary>進捗バーの文の前に付ける文字 (自動調整の何回目か など)。</summary>
        internal static void SetProgressLabel(string label) => s_progressLabel = label ?? "";
        static float s_progressBase, s_progressSpan = 1f;
        static double s_lastProgressTime;

        static void Progress(string msg, float t)
        {
            if (!s_showProgress) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - s_lastProgressTime < 0.1 && t > 0.02f && t < 0.97f) return; // 頻繁な更新は重いので 0.1 秒おき
            s_lastProgressTime = now;
            if (EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", s_progressPrefix + s_progressLabel + msg, s_progressBase + s_progressSpan * t))
                throw new OperationCanceledException(SVCLoc.T("キャンセルされました", "Cancelled"));
        }

        static float Luma(float[] x, int o) => 0.2126f * x[o] + 0.7152f * x[o + 1] + 0.0722f * x[o + 2];

        static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        static float[] ProjectUnique(SomEmbedding som, float[] X, int N, int D, Color32[][] src, RectInt crop, int W,
            float[] gw, bool useGpu)
        {
            int K = src.Length;
            int cw = crop.width;

            int SrcIndex(int p) => (p / cw + crop.y) * W + (p % cw + crop.x);

            var dict = new Dictionary<ulong, int>(N / 2);
            var rep = new int[N];
            var uniques = new List<int>(N / 2);
            for (int p = 0; p < N; p++)
            {
                int si = SrcIndex(p);
                ulong h = 14695981039346656037UL;
                for (int k = 0; k < K; k++)
                {
                    var c = src[k][si];
                    // 完全透明は色に関係なく同一扱い
                    uint v = c.a == 0 ? 0u : (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                    h = (h ^ v) * 1099511628211UL;
                    if (gw != null && gw[p * K + k] < 1f) h = (h ^ (0x9E3779B97F4A7C15UL + (ulong)k)) * 1099511628211UL;
                }

                if (dict.TryGetValue(h, out int r) && SameTransparentAware(p, r))
                {
                    rep[p] = r;
                }
                else
                {
                    if (!dict.ContainsKey(h)) dict[h] = p;
                    rep[p] = p;
                    uniques.Add(p);
                }
            }

            bool SameTransparentAware(int p, int q)
            {
                int a = SrcIndex(p), b = SrcIndex(q);
                for (int k = 0; k < K; k++)
                {
                    var c1 = src[k][a];
                    var c2 = src[k][b];
                    if (gw != null && gw[p * K + k] != gw[q * K + k]) return false;
                    if (c1.a == 0 && c2.a == 0) continue;
                    if (c1.r != c2.r || c1.g != c2.g || c1.b != c2.b || c1.a != c2.a) return false;
                }

                return true;
            }

            int U = uniques.Count;
            var xu = new float[U * D];
            var wu = gw == null ? null : new float[U * K];
            var slot = new int[N];
            for (int i = 0; i < U; i++)
            {
                Array.Copy(X, uniques[i] * D, xu, i * D, D);
                if (wu != null) Array.Copy(gw, uniques[i] * K, wu, i * K, K);
                slot[uniques[i]] = i;
            }

            var uvu = new float[U * 2];
            som.Project(xu, U, uvu, null, wu, useGpu);

            var uv = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                int s = slot[rep[p]];
                uv[p * 2] = uvu[s * 2];
                uv[p * 2 + 1] = uvu[s * 2 + 1];
            }

            return uv;
        }

        static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static void GetSpriteInfo(Texture2D source, int W, int H, out Vector2 pivotPx, out float ppu)
        {
            pivotPx = new Vector2(W * 0.5f, H * 0.5f);
            ppu = 100f;
            string path = AssetDatabase.GetAssetPath(source);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null) return;
            var rect = sprite.rect;
            float scaleX = W / (float)Mathf.Max(1, source.width);
            float scaleY = H / (float)Mathf.Max(1, source.height);
            pivotPx = new Vector2((rect.x + sprite.pivot.x) * scaleX, (rect.y + sprite.pivot.y) * scaleY);
            ppu = sprite.pixelsPerUnit * scaleX;
        }

        // ------------------------------------------------------------------ Physics Shape
        /// <summary>元画像の Sprite の Physics Shape (元画像の画素座標、左下が原点)。無ければ null。</summary>
        static List<Vector2[]> GetSourcePhysicsShape(Texture2D source, int W, int H)
        {
            string path = AssetDatabase.GetAssetPath(source);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null || sprite.GetPhysicsShapeCount() == 0) return null;
            float scaleX = W / (float)Mathf.Max(1, source.width), scaleY = H / (float)Mathf.Max(1, source.height);
            var origin = sprite.rect.position + sprite.pivot;
            return SpritePhysicsShapes(sprite, v => new Vector2((v.x * sprite.pixelsPerUnit + origin.x) * scaleX, (v.y * sprite.pixelsPerUnit + origin.y) * scaleY));
        }

        /// <summary>Sprite の Physics Shape (3 点以上のもの) を、点ごとに map で変換して返す。</summary>
        internal static List<Vector2[]> SpritePhysicsShapes(Sprite sprite, Func<Vector2, Vector2> map)
        {
            var result = new List<Vector2[]>();
            var pts = new List<Vector2>();
            for (int i = 0; i < sprite.GetPhysicsShapeCount(); i++)
            {
                pts.Clear();
                sprite.GetPhysicsShape(i, pts);
                if (pts.Count >= 3) result.Add(pts.Select(map).ToArray());
            }

            return result;
        }

        /// <summary>元画像の Sprite のメッシュ (Unity が作った Tight メッシュなど) が覆う画素数。Sprite が無ければ 0。</summary>
        static long SpriteMeshPixels(Texture2D tex)
        {
            string path = AssetDatabase.GetAssetPath(tex);
            if (string.IsNullOrEmpty(path)) return 0;
            var sp = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().OrderByDescending(x => x.rect.width * x.rect.height).FirstOrDefault();
            if (sp == null) return 0;
            var v = sp.vertices;
            var t = sp.triangles;
            double area = 0;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector2 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                area += Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
            }

            // 単位 → 画素
            float ppu = sp.pixelsPerUnit;
            return (long)(area * ppu * ppu);
        }

        /// <summary>ピボットの位置 (元画像の範囲での 0〜1)。</summary>
        public static Vector2 PivotFraction(SVCPivot p, Vector2 custom)
        {
            switch (p)
            {
                case SVCPivot.TopLeft: return new Vector2(0, 1);
                case SVCPivot.Top: return new Vector2(0.5f, 1);
                case SVCPivot.TopRight: return new Vector2(1, 1);
                case SVCPivot.Left: return new Vector2(0, 0.5f);
                case SVCPivot.Right: return new Vector2(1, 0.5f);
                case SVCPivot.BottomLeft: return new Vector2(0, 0);
                case SVCPivot.Bottom: return new Vector2(0.5f, 0);
                case SVCPivot.BottomRight: return new Vector2(1, 0);
                case SVCPivot.Custom: return custom;
                default: return new Vector2(0.5f, 0.5f);
            }
        }

        /// <summary>Physics Shape (切り取った範囲の画素座標、左下が原点) を書き込む。</summary>
        public static void SetPhysicsShape(SvcSetData data, List<Vector2[]> shapes, string from)
        {
            data.physicsShapeCounts = shapes.Select(p => p.Length).ToArray();
            data.physicsShape = shapes.SelectMany(p => p.SelectMany(v => new[] { v.x, v.y })).ToArray();
            data.physicsShapeFrom = from;
            if (data.report != null) EstimateOtherBytes(data); // 容量の内訳 (Physics Shape) を合わせる
        }

        /// <summary>Physics Shape を読み出す (切り取った範囲の画素座標)。</summary>
        public static List<Vector2[]> GetPhysicsShape(SvcSetData data) => ReadShape(data.physicsShape, data.physicsShapeCounts);

        /// <summary>x, y の並びと形ごとの点の数 → 形の一覧。</summary>
        internal static List<Vector2[]> ReadShape(float[] pts, int[] counts)
        {
            var r = new List<Vector2[]>();
            if (pts == null || counts == null) return r;
            int o = 0;
            foreach (int c in counts)
            {
                var p = new Vector2[c];
                for (int j = 0; j < c && o * 2 + 1 < pts.Length; j++, o++)
                    p[j] = new Vector2(pts[o * 2], pts[o * 2 + 1]);
                r.Add(p);
            }

            return r;
        }

        /// <summary>前のビルドで編集用の画像から取り込んだ Physics Shape・ピボットを引き継ぐ。</summary>
        static void KeepEdits(string path, SvcSetData data)
        {
            SvcSetData old;
            try
            {
                old = File.Exists(path) ? SvcSetFile.ReadHeaderOnly(path) : null;
            }
            catch
            {
                return;
            }

            if (old == null || data.IsAddOn || data.HasParts || old.HasParts) return;
            var oldRect = old.report.indexRect;
            var newRect = data.report.indexRect;
            // 位置ズレの補正で余白が変わったら、1 枚目の元画像の位置がそろうようにずらす
            Vector2Int Origin(SvcSetData d) => d.report.alignOffsets != null && d.report.alignOffsets.Length >= 2
                ? new Vector2Int(d.report.alignOffsets[0], d.report.alignOffsets[1]) : Vector2Int.zero;
            var delta = Origin(data) - Origin(old);
            oldRect.position += delta;
            var shift = new Vector2(oldRect.x - newRect.x, oldRect.y - newRect.y);
            if (old.physicsShapeFrom == "edit")
            {
                SetPhysicsShape(data, GetPhysicsShape(old).Select(p => p.Select(v => v + shift).ToArray()).ToList(), "edit");
            }

            if (old.pivotEdited)
            {
                var px = new Vector2(oldRect.x + old.pivot.x * oldRect.width, oldRect.y + old.pivot.y * oldRect.height);
                var pv = new Vector2((px.x - newRect.x) / Math.Max(1, newRect.width), (px.y - newRect.y) / Math.Max(1, newRect.height));
                data.pivot = pv;
                data.pivotEdited = true;
            }

            // Custom Outline / Skinning のメッシュ・ボーン (元画像の座標なので、そのまま引き継ぐ)
            if (old.meshFrom != null && !old.meshFromSource)
            {
                CustomMesh.CopyTo(old, data);
                if (delta != Vector2Int.zero) CustomMesh.Shift(data, delta);
            }

            if (old.ppuEdited)
            {
                data.pixelsPerUnit = old.pixelsPerUnit;
                data.ppuEdited = true;
            }

            if (old.borderEdited && old.spriteBorder != null && old.spriteBorder.Length == 4)
            {
                // 枠は範囲の端からの距離なので、切り取り範囲が変わった分だけずらす
                var b = old.spriteBorder;
                data.spriteBorder = new[]
                {
                    Math.Max(0, b[0] + oldRect.xMin - newRect.xMin), Math.Max(0, b[1] + oldRect.yMin - newRect.yMin),
                    Math.Max(0, b[2] + newRect.xMax - oldRect.xMax), Math.Max(0, b[3] + newRect.yMax - oldRect.yMax),
                };
                data.borderEdited = true;
            }

            RefreshMeshStats(data);
        }

        /// <summary>メッシュが変わったとき (取り込み・引き継ぎ) に、描く画素数と容量の内訳を合わせる。</summary>
        public static void RefreshMeshStats(SvcSetData d)
        {
            if (d.report == null) return;
            d.report.drawPixels = DicedSprite.CoveredPixels(d);
            EstimateOtherBytes(d);
        }

        /// <summary>全色違いのアルファの最大値 (輪郭・Physics Shape 用)。</summary>
        static byte[] UnionAlpha(Color32[][] src, RectInt crop, int W)
        {
            var a = new byte[crop.width * crop.height];
            for (int y = 0; y < crop.height; y++)
                for (int x = 0; x < crop.width; x++)
                {
                    int si = (y + crop.y) * W + x + crop.x;
                    byte m = 0;
                    foreach (var s in src)
                        if (s[si].a > m) m = s[si].a;
                    a[y * crop.width + x] = m;
                }

            return a;
        }

        /// <summary>
        /// 範囲の幅・高さを 4 の倍数に広げる。なるべく画像の中で広げ、足りなければ画像の外 (透明) まで広げる。
        /// fixLow / fixHigh の辺 (線対称の対称線の側) は動かさない。
        /// </summary>
        static RectInt AlignTo4(RectInt r, int W, int H, bool fixLowX = false, bool fixHighX = false, bool fixLowY = false, bool fixHighY = false)
        {
            (int start, int size) Axis(int start, int size, int limit, bool fixLow, bool fixHigh)
            {
                int need = (size + 3) / 4 * 4 - size;
                int grow = fixHigh ? 0 : Math.Min(need, Math.Max(0, limit - (start + size)));
                size += grow;
                need -= grow;
                grow = fixLow ? 0 : Math.Min(need, Math.Max(0, start));
                start -= grow;
                size += grow;
                need -= grow;
                if (need > 0)
                {
                    // 画像の外へ (透明)
                    if (!fixHigh) size += need;
                    else if (!fixLow)
                    {
                        start -= need;
                        size += need;
                    }
                }

                return (start, size);
            }

            var (x, w) = Axis(r.x, r.width, W, fixLowX, fixHighX);
            var (y, h) = Axis(r.y, r.height, H, fixLowY, fixHighY);
            return new RectInt(x, y, w, h);
        }

    }
}
