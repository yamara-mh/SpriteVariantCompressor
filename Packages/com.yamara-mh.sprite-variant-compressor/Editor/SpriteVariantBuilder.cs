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
    /// 色違い画像群から「共通インデックス画像 + バリアント別 2D パレット (+ 差分タイル)」を生成し、.svcset ファイルに書き出す。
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
    public static class SpriteVariantBuilder
    {
        public const string BuilderVersion = "0.17.0";
        public const int DefaultOverlayTileSize = 16;
        public const int MaxOverlayTiles = 255;

        /// <summary>「線対称で扱う」がオンでも、一致度がこれ未満なら普通に作る。</summary>
        public const float MinMirrorScore = 0.5f;

        /// <summary>線対称でパレットを共通にしたとき、描いてみてこれ以上ずれる場所を差分タイルにする。</summary>
        const float SharedPaletteErrorTile = 0.15f;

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
            var h = new Hash128();
            h.Append(BuilderVersion);
            // useGpu は速さだけの設定なので、切り替えても作り直さない
            // 自動調整がオンなら、自動で決める項目は結果なので含めない
            var hs = settings.autoTune ? SpriteVariantAutoTuner.Normalize(settings) : settings.Clone();
            hs.useGpu = true;
            h.Append(JsonUtility.ToJson(hs));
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

            SvcSetData data;
            string log;
            if (settings.autoTune)
            {
                // 自動調整: 何通りか試して一番良い設定のビルド結果を使う
                var tune = SpriteVariantAutoTuner.Tune(sources, sourcePaths, settings, variantNames);
                data = tune.bestData;
                settings = tune.best;
                data.settings = settings;
                data.report.autoTune = tune.Summary();
                log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", data.report.autoTune) + "\n" + tune.bestLog;
            }
            else
            {
                data = BuildData(sources, sourcePaths, settings, variantNames, out log);
            }

            data.inputHash = inputHash.ToString();
            data.report.buildSeconds = (float)sw.Elapsed.TotalSeconds;
            data.buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            Progress(SVCLoc.T("書き出し中", "Writing"), 0.97f);

            // 編集用の画像から取り込んだ Physics Shape・ピボットは、作り直しても残す
            KeepEdits(path, data);

            SvcSetFile.Write(path, data);
            // 0.9 で別ファイルにしていた画像本体 (.svcdata) が残っていれば消す
            string oldData = Path.ChangeExtension(path, "svcdata");
            if (File.Exists(oldData)) AssetDatabase.DeleteAsset(oldData);
            // 0.12 まで別ファイルにしていたインデックス画像 (<名前>_Index.png) が残っていれば消す (今は .svcset の中にある)
            string oldIndex = $"{Path.GetDirectoryName(path)?.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(path)}_Index.png";
            if (File.Exists(oldIndex))
            {
                AssetDatabase.DeleteAsset(oldIndex);
                Debug.Log(SVCLoc.T("[SpriteVariantCompressor] 以前の版のインデックス画像を削除しました (今は .svcset に入っています): ",
                    "[SpriteVariantCompressor] Deleted the index image from an older version (it is now inside the .svcset): ") + oldIndex);
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); // StartAssetEditing 中は予約だけされる

            res.data = data;
            res.log = log + Describe(data);
            if (options.logResult)
                Debug.Log($"[SpriteVariantCompressor] {Path.GetFileName(path)} ({sw.Elapsed.TotalSeconds:F1}s)\n{res.log}");
        }

        /// <summary>画像を読み込んで .svcset の中身を作る (ファイルには書かない)。</summary>
        public static SvcSetData BuildData(IList<Texture2D> sources, IList<string> sourcePaths,
            SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            int K = sources.Count;
            int D = 4 * K;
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
                else if (bi == null && settings.alignVariants && K >= 2)
                {
                    Progress(SVCLoc.T("位置ズレを確認中", "Checking alignment"), 0.025f);
                    VariantAligner.Detect(src, W, H, out var dx, out var dy);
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

                // ---------------------------------------------------------- 線対称
                // 色違い k を「そのまま側 (2k)」と「反転側 (2k+1)」の 2 枚にする。どちらも広い側だけを残した画像で、
                // 反転側は対称線で折り返した画像。以後は 2K 枚の色違いとして普通に作る (インデックスは広い側だけ)。
                // 対称線は画素の境目にあり (画素 i の相手は A − i、A は奇数)、広い側は対称線ちょうどで切る
                int K0 = K, W0 = W, H0 = H;
                var orig = src;
                Vector2 alignShift0 = alignOx != null ? new Vector2(alignOx[0], alignOy[0]) : Vector2.zero; // 1 枚目の元画像の左下
                var mir = new MirrorDetector.Result();
                RectInt keepRect = new RectInt(0, 0, W, H);
                int mirrorLo = 0, mirrorHi = -1; // 反転側で描く範囲 (元画像の座標。縦の対称線なら x、横なら y)
                bool keepLow = true;
                string mirrorNote = null;
                if (bi != null)
                {
                    if (bi.data.IsMirrored)
                        mir = new MirrorDetector.Result { axis = (MirrorDetector.Axis)bi.data.mirrorAxis, sum = bi.data.mirrorSum, score = bi.data.mirrorScore };
                }
                else if (settings.useMirror)
                {
                    Progress(SVCLoc.T("対称線を探しています", "Finding the mirror line"), 0.03f);
                    var found = MirrorDetector.Detect(src, W, H);
                    string where = found.axis == MirrorDetector.Axis.Vertical
                        ? SVCLoc.T($"縦の対称線 x = {found.Line:0.#} (幅 {W})", $"vertical line x = {found.Line:0.#} (width {W})")
                        : SVCLoc.T($"横の対称線 y = {found.Line:0.#} (高さ {H})", $"horizontal line y = {found.Line:0.#} (height {H})");
                    if (found.score >= MinMirrorScore)
                    {
                        mir = found;
                        mirrorNote = SVCLoc.T($"線対称で記録: {where}、一致度 {found.score:P1}", $"Mirrored: {where}, match {found.score:P1}");
                    }
                    else
                    {
                        mirrorNote = SVCLoc.T($"対称でないため普通に記録: 一番近い {where} でも一致度 {found.score:P1}",
                            $"Not symmetric enough, built normally: best {where} matches only {found.score:P1}");
                    }

                    log.AppendLine("  " + mirrorNote);
                }

                bool mirrored = mir.axis != MirrorDetector.Axis.None;
                bool vertAxis = mir.axis == MirrorDetector.Axis.Vertical;
                if (mirrored)
                {
                    int n = vertAxis ? W : H, A = mir.sum | 1;
                    mir.sum = A;
                    int e = Math.Min(n - 1, (A - 1) / 2), st = e + 1;              // 低い側 0..e / 高い側 st..n-1
                    keepLow = e + 1 >= n - st;
                    int k0 = keepLow ? 0 : st, k1 = keepLow ? e : n - 1;          // 広い側
                    // 反転側で描く範囲: 広い側のうち、相手 (A − c) が画像の中にある画素。範囲外は描かない
                    // (反転すると画像の外にはみ出すため)
                    mirrorLo = Math.Max(k0, A - (n - 1));
                    mirrorHi = Math.Min(k1, A);
                    keepRect = vertAxis ? new RectInt(k0, 0, k1 - k0 + 1, H) : new RectInt(0, k0, W, k1 - k0 + 1);
                    var views = new Color32[2 * K0][];
                    for (int k = 0; k < K0; k++)
                    {
                        var a = new Color32[W * H];
                        var b = new Color32[W * H];
                        var o = orig[k];
                        for (int y = 0; y < H; y++)
                            for (int x = 0; x < W; x++)
                            {
                                int i = y * W + x, c = vertAxis ? x : y;
                                if (c < k0 || c > k1) continue;
                                a[i] = o[i];
                                if (c >= mirrorLo && c <= mirrorHi)
                                {
                                    int m = A - c;
                                    b[i] = o[vertAxis ? y * W + m : m * W + x];
                                }
                                else
                                {
                                    // 描かれない画素: 学習を邪魔しないよう、そのまま側と同じ色にしておく
                                    b[i] = o[i];
                                }
                            }

                        views[2 * k] = a;
                        views[2 * k + 1] = b;
                    }

                    src = views;
                    K = 2 * K0;
                    D = 4 * K;
                }

                // パレットを使わずに素直に描く (色違いが 1 枚で、作る予定もないとき)
                bool plain = bi == null && settings.noVariants && K0 == 1;

                // ---------------------------------------------------------- crop (元画像の座標。画像の外にはみ出してもよい)
                RectInt crop = keepRect;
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
                        // バイリニア用に 1px 余白 (対称線の側は対称線ちょうどで切る)
                        minX = Math.Max(keepRect.xMin, minX - 1);
                        minY = Math.Max(keepRect.yMin, minY - 1);
                        maxX = Math.Min(keepRect.xMax - 1, maxX + 1);
                        maxY = Math.Min(keepRect.yMax - 1, maxY + 1);
                        if (mirrored)
                        {
                            if (vertAxis && keepLow) maxX = keepRect.xMax - 1;
                            if (vertAxis && !keepLow) minX = keepRect.xMin;
                            if (!vertAxis && keepLow) maxY = keepRect.yMax - 1;
                            if (!vertAxis && !keepLow) minY = keepRect.yMin;
                        }

                        crop = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
                    }

                    // 幅・高さを 4 の倍数に広げる (PC 向けの BC7 などブロック圧縮のため)。対称線の側は動かさない
                    crop = AlignTo4(crop, W, H,
                        mirrored && vertAxis && !keepLow, mirrored && vertAxis && keepLow,
                        mirrored && !vertAxis && !keepLow, mirrored && !vertAxis && keepLow);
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
                        for (int y = 0; y < chW; y++)
                        {
                            int sy = y + crop.y;
                            if (sy < 0 || sy >= H) continue;
                            for (int x = 0; x < cwW; x++)
                            {
                                int sx = x + crop.x;
                                if (sx < 0 || sx >= W) continue;
                                work[k][y * cwW + x] = src[k][sy * W + sx];
                            }
                        }
                    }

                    src = work;
                }

                // 輪郭 (Physics Shape 用) は切り取った範囲の座標で作る
                byte[] outlineAlpha = bi != null ? null : UnionAlpha(src, new RectInt(0, 0, cwW, chW), cwW);

                // ---------------------------------------------------------- ダイシング
                // 作業用の画像をブロックに分け、どれかの色違いで不透明な画素があるブロックだけを、上下左右 1px の
                // のりしろ付きでアトラスに詰める。のりしろはバイリニアでとなりのブロックの色を拾わないため
                // 詰めないときも、透明な所をなるべく描かないよう、帯ごとの区間でメッシュを作る (画像はそのまま)
                DiceLayout dice;
                int[] meshRects;
                if (bi != null)
                {
                    dice = DiceLayout.FromData(bi.data);
                    meshRects = bi.data.meshRects;
                }
                else
                {
                    // 線対称: 対称線のある辺 (1 = 右, 2 = 上, 3 = 左, 4 = 下)。帯・使い回すブロックをその辺から並べる
                    int mirrorSide = !mirrored ? 0 : vertAxis ? (keepLow ? 1 : 3) : (keepLow ? 2 : 4);
                    ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, mirrorSide);
                }

                int canvasW = cwW, canvasH = chW;
                var wOrigX = new int[canvasW * canvasH];
                var wOrigY = new int[canvasW * canvasH];
                if (dice != null)
                {
                    src = dice.ToAtlas(src, cwW, chW);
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
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        wOrigX[p] = p % canvasW + crop.x;
                        wOrigY[p] = p / canvasW + crop.y;
                    }
                }

                // 元画像の画素 → 作業用の画像の画素 (-1 = 描かれない)
                var o2w = new int[W0 * H0];
                for (int i = 0; i < o2w.Length; i++) o2w[i] = -1;
                if (dice != null)
                {
                    for (int oy = 0; oy < H0; oy++)
                        for (int ox = 0; ox < W0; ox++)
                        {
                            int wx = ox - crop.x, wy = oy - crop.y;
                            if (wx < 0 || wy < 0 || wx >= cwW || wy >= chW) continue;
                            o2w[oy * W0 + ox] = dice.WorkToAtlas(wx, wy);
                        }
                }
                else
                {
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        int ox = wOrigX[p], oy = wOrigY[p];
                        if (ox >= 0 && oy >= 0 && ox < W0 && oy < H0) o2w[oy * W0 + ox] = p;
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

                // 線対称: 反転側 (奇数の段) の、描かれない画素は気にしなくてよい
                float[] care = null;
                if (mirrored)
                {
                    care = new float[N * K];
                    for (int p = 0; p < N; p++)
                    {
                        int c = vertAxis ? wOrigX[p] : wOrigY[p];
                        float flip = c >= mirrorLo && c <= mirrorHi ? 1f : 0f;
                        for (int k = 0; k < K; k++) care[p * K + k] = (k & 1) == 0 ? 1f : flip;
                    }
                }

                // ---------------------------------------------------------- features
                var X = new float[N * D];
                var opaque = new List<int>(N);
                bool anyTransparent = false;
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        int p = y * cw + x;
                        int si = (y + crop.y) * W + (x + crop.x);
                        bool any = false;
                        for (int k = 0; k < K; k++)
                        {
                            var c = src[k][si];
                            float a = c.a / 255f;
                            int o = p * D + k * 4;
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
                // ---------------------------------------------------------- 差分 (色違いごとに異なる部分 → タイル)
                int T = Mathf.Clamp(settings.overlayTileSize, SpriteVariantBuildSettings.MinTileSize, SpriteVariantBuildSettings.MaxTileSize);
                int tilesX = (cw + T - 1) / T, tilesY = (ch + T - 1) / T;
                var tileSlot = new int[K * tilesX * tilesY]; // 0 = なし, それ以外 = アトラス内の番号 + 1
                var slots = new List<(int k, int tx, int ty)>();
                if (settings.detectDifferences && K >= 2 && bi == null && !plain)
                {
                    Progress(SVCLoc.T("色違いごとの差分を検出中", "Detecting per-variant differences"), 0.04f);
                    string dkey = BuildCache.Key("diff", BuildCache.Hash(X), cw, ch, K, settings.differenceThreshold,
                        settings.differenceMinPixels, settings.differenceDilate, settings.seed, settings.useGpu);
                    if (!BuildCache.TryGet(dkey, out bool[][] masks))
                    {
                        masks = DifferenceDetector.Detect(X, cw, ch, K, opaque, settings.differenceThreshold,
                            settings.differenceMinPixels, settings.differenceDilate, settings.seed, settings.useGpu);
                        BuildCache.Put(dkey, masks, (long)K * N);
                    }
                    // 候補タイルごとに「違う画素の割合 (半透明は軽く数える)」と「明るさの差」を求める
                    var candidates = new List<(int k, int tx, int ty, float ratio, float luma)>();
                    for (int k = 0; k < K; k++)
                        for (int ty = 0; ty < tilesY; ty++)
                            for (int tx = 0; tx < tilesX; tx++)
                            {
                                float wsum = 0, lsum = 0;
                                int area = 0;
                                for (int y = ty * T; y < Math.Min(ch, ty * T + T); y++)
                                    for (int x = tx * T; x < Math.Min(cw, tx * T + T); x++)
                                    {
                                        area++;
                                        int p = y * cw + x;
                                        if (!masks[k][p] || (care != null && care[p * K + k] == 0)) continue;
                                        // 他の色違いの平均との差 (乗算済みアルファなので透明に近いほど小さい)
                                        float lk = Luma(X, p * D + k * 4), lo = 0, ao = 0;
                                        for (int g = 0; g < K; g++)
                                        {
                                            if (g == k) continue;
                                            lo += Luma(X, p * D + g * 4);
                                            ao += X[p * D + g * 4 + 3];
                                        }

                                        lo /= K - 1;
                                        ao /= K - 1;
                                        wsum += Math.Max(X[p * D + k * 4 + 3], ao);
                                        lsum += Math.Abs(lk - lo);
                                    }

                                if (wsum > 0) candidates.Add((k, tx, ty, wsum / area, lsum / Math.Max(1e-6f, wsum)));
                            }

                    if (candidates.Count > MaxOverlayTiles)
                    {
                        Debug.LogWarning("[SpriteVariantCompressor] " + SVCLoc.T($"差分タイルが多すぎるため {MaxOverlayTiles} 枚に制限します ({candidates.Count} 枚検出)。違う画素の割合が高いタイル → 明るさの差が大きいタイルの順に残します。タイルを大きくするか、「違いとみなす色の差」を大きくしてください。",
                            $"Too many difference tiles; limited to {MaxOverlayTiles} ({candidates.Count} found). Tiles with a higher share of differing pixels, then a larger brightness difference, are kept. Use a larger tile size or a higher difference threshold."));
                        candidates = candidates.OrderByDescending(e => TileBand(e.ratio)).ThenByDescending(e => e.luma).Take(MaxOverlayTiles).ToList();
                    }

                    foreach (var e in candidates.OrderBy(e2 => e2.k).ThenBy(e2 => e2.ty).ThenBy(e2 => e2.tx))
                    {
                        slots.Add((e.k, e.tx, e.ty));
                        tileSlot[(e.k * tilesY + e.ty) * tilesX + e.tx] = slots.Count;
                    }

                    Lap($"unique regions ({slots.Count} tiles)");
                }

                // 差分タイルに入る (画素, 色違い) は共通インデックスの学習から除外する
                float[] gw = null;
                if (slots.Count > 0)
                {
                    gw = new float[N * K];
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                        {
                            int p = y * cw + x;
                            float sum = 0;
                            for (int k = 0; k < K; k++)
                            {
                                float wv = tileSlot[(k * tilesY + y / T) * tilesX + x / T] > 0 ? 0f : 1f;
                                gw[p * K + k] = wv;
                                sum += wv;
                            }

                            if (sum == 0)
                                for (int k = 0; k < K; k++) gw[p * K + k] = 1e-3f;
                        }
                }

                // インデックスの形式: 単純な所を大きなブロックにしたら、行 split から下は 2 枚目 (大きなブロックの形式)
                SplitIndex.CoarseOf(settings.indexBlock, out var coarseFmt);
                var idxSplit = new SplitIndex { width = cw, height = ch, fine = settings.indexBlock, coarse = coarseFmt, split = dice != null && bi == null ? dice.splitY : 0 };
                if (bi != null)
                {
                    idxSplit.fine = bi.data.indexBlock;
                    idxSplit.coarse = bi.data.index2Block;
                    idxSplit.split = bi.data.indexSplit;
                }
                else if (dice != null && dice.coarseOnly) idxSplit.fine = coarseFmt;

                Color32[] indexF, decodedF, paletteF;
                bool usedDecodedF;
                if (bi != null)
                {
                    // 追加の色違い: インデックスはベースのものをそのまま使い、パレットと差分タイルだけ作る
                    indexF = null;
                    decodedF = bi.decoded;
                    usedDecodedF = true;
                    paletteF = AddOnPalettes(bi, X, D, K, cw, ch, T, tilesX, tilesY, tileSlot, slots, settings, log);
                    Lap($"add-on palettes ({slots.Count} tiles)");
                }
                else if (plain)
                {
                    // パレットを使わない: 元画像の色をそのままインデックスとして圧縮する
                    indexF = (Color32[])src[0].Clone();
                    decodedF = idxSplit.Compress(indexF, settings.compressionQuality, out _);
                    usedDecodedF = decodedF != null;
                    decodedF ??= indexF;
                    paletteF = null;
                    Lap("plain index");
                }
                else
                {
                // ---------------------------------------------------------- SOM
                var rng = new System.Random(settings.seed);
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
                                for (int c = 0; c < D; c++) m = Math.Max(m, Math.Abs(X[p * D + c] - X[q * D + c]));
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
                var train = new float[(S + Bn + Z) * D];
                for (int i = 0; i < S; i++) Array.Copy(X, pool[i] * D, train, i * D, D);
                for (int i = 0; i < Bn; i++)
                    for (int c = 0; c < D; c++)
                        train[(S + i) * D + c] = 0.5f * (X[blendPairs[i].p * D + c] + X[blendPairs[i].q * D + c]);
                float[] trainW = null;
                if (gw != null || settings.somContrastWeight > 0)
                {
                    trainW = new float[(S + Bn + Z) * K];
                    for (int i = 0; i < trainW.Length; i++) trainW[i] = 1f;
                    if (gw != null)
                    {
                        for (int i = 0; i < S; i++) Array.Copy(gw, pool[i] * K, trainW, i * K, K);
                        for (int i = 0; i < Bn; i++)
                            for (int k = 0; k < K; k++)
                                trainW[(S + i) * K + k] = Math.Min(gw[blendPairs[i].p * K + k], gw[blendPairs[i].q * K + k]);
                    }

                    if (settings.somContrastWeight > 0)
                    {
                        // 色違いで明暗が大きく違う境目の画素ほど重く学習する (パレット上で場所を広く取る)
                        for (int i = 0; i < S; i++)
                        {
                            int p = pool[i], x = p % cw, y = p / cw;
                            float lmin = 1, lmax = 0;
                            for (int k = 0; k < K; k++)
                            {
                                float l = Luma(X, p * D + k * 4);
                                lmin = Math.Min(lmin, l); lmax = Math.Max(lmax, l);
                            }

                            float edge = 0;
                            for (int dir = 0; dir < 4; dir++)
                            {
                                int qx = x + (dir == 0 ? 1 : dir == 1 ? -1 : 0), qy = y + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                                if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) continue;
                                int q = qy * cw + qx;
                                if (!Neighbors(p, q)) continue;
                                for (int c = 0; c < D; c++) edge = Math.Max(edge, Math.Abs(X[p * D + c] - X[q * D + c]));
                            }

                            float wmul = 1 + settings.somContrastWeight * edge * (lmax - lmin);
                            for (int k = 0; k < K; k++) trainW[i * K + k] *= wmul;
                        }
                    }
                }

                string skey = BuildCache.Key("som", BuildCache.Hash(train), BuildCache.Hash(trainW), G, D, K,
                    settings.somIterations, settings.somFinalSigma, settings.useGpu);
                SomEmbedding som;
                if (BuildCache.TryGet(skey, out float[] cachedNodes))
                {
                    som = new SomEmbedding(G, D) { Groups = K };
                    Array.Copy(cachedNodes, som.Nodes, cachedNodes.Length);
                }
                else
                {
                    som = SomEmbedding.Train(train, S + Bn + Z, D, G, settings.somIterations, settings.somFinalSigma,
                        t => Progress(SVCLoc.T("色の並べ方を学習中 (SOM)", "Training color layout (SOM)"), 0.05f + 0.25f * t), trainW, K, settings.useGpu);
                    BuildCache.Put(skey, (float[])som.Nodes.Clone(), som.Nodes.Length * 4L);
                }
                Lap("SOM");

                // ---------------------------------------------------------- projection (重複画素はまとめる)
                Progress(SVCLoc.T("画素を配置中", "Projecting pixels"), 0.32f);
                // 画素の配置となめらかにする処理 (同じ入力なら前回の結果を使う)
                float[] ProjectAndSmooth(SomEmbedding e)
                {
                    string pkey = BuildCache.Key("proj", BuildCache.Hash(e.Nodes), BuildCache.Hash(X), BuildCache.Hash(gw), BuildCache.Hash(piece), cw, ch,
                        settings.smoothness, settings.smoothIterations, settings.useGpu);
                    if (BuildCache.TryGet(pkey, out float[] cachedUv)) return (float[])cachedUv.Clone();
                    var r = ProjectUnique(e, X, N, D, src, crop, W, gw, settings.useGpu);
                    e.Smooth(X, cw, ch, r, settings.smoothness, settings.smoothIterations,
                        t => Progress(SVCLoc.T("地図をなめらかに中", "Smoothing index"), 0.45f + 0.2f * t), gw, piece);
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
                // 圧縮のブロック (2 枚に分けたら、それぞれの形式の格子)
                var blocks = idxSplit.Blocks();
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

                double[] BlockErrors(Color32[] dec)
                {
                    var be = new double[blocks.Count];
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        double e = 0;
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                e += evalSom.Error(dec[p].r * toGrid, dec[p].a * toGrid, X, p * D, gw, p);
                            }

                        be[b] = e;
                    });
                    return be;
                }

                // 入力を 1 つ試し、良くなったブロックだけ採用する
                int TryInput(float[] inF)
                {
                    for (int i = 0; i < N * 2; i++) inF[i] = Mathf.Clamp(inF[i], 0, G - 1);
                    var idx = Quantize(inF);
                    var dec = idxSplit.Compress(idx, settings.compressionQuality, out _);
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
                                if (seen.Add(c.r | (c.a << 8))) cand.Add((c.r * toGrid, c.a * toGrid));
                            }

                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                float be = evalSom.Error(dec[p].r * toGrid, dec[p].a * toGrid, X, p * D, gw, p);
                                foreach (var c in cand)
                                {
                                    float e = evalSom.Error(c.u, c.v, X, p * D, gw, p);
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

                void Search(int rounds, bool fresh)
                {
                    if (fresh)
                    {
                        inBest = (float[])target.Clone();
                        index = Quantize(inBest);
                        decoded = idxSplit.Compress(index, settings.compressionQuality, out err);
                        if (decoded == null) return;
                        bestE = BlockErrors(decoded);
                    }
                    else
                    {
                        bestE = BlockErrors(decoded);
                        TryInput((float[])target.Clone());
                    }

                    if (!settings.indexBlockSearch) return;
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

                        if (settings.indexSnap) TryInput(Snap(curDec, cur));
                        Progress(SVCLoc.T("インデックスを圧縮中", "Compressing index"), 0.68f + 0.06f * (round + 1f) / rounds);
                    }
                }

                Color32[] SolvePalettes()
                {
                    string key = BuildCache.Key("pal", BuildCache.Hash(decoded), BuildCache.Hash(X), BuildCache.Hash(gw),
                        BuildCache.Hash(evalSom.Nodes), G, K, settings.paletteSmoothness);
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
                        uvDec[p * 2] = decoded[p].r * toGrid;
                        uvDec[p * 2 + 1] = decoded[p].a * toGrid;
                    }

                    var px = new Color32[G * G * K];
                    var xk = new float[N * 4];
                    var wk = new float[N];
                    var initK = new float[G * G * 4];
                    for (int k = 0; k < K; k++)
                    {
                        for (int p = 0; p < N; p++)
                        {
                            Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                            wk[p] = gw == null ? 1f : gw[p * K + k] + 1e-6f;
                        }

                        for (int i = 0; i < G * G; i++) Array.Copy(evalSom.Nodes, i * D + k * 4, initK, i * 4, 4);
                        var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, initK, settings.paletteSmoothness, wk);
                        for (int i = 0; i < G * G; i++)
                            px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]),
                                ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                    }

                    return px;
                }

                SomEmbedding PaletteAsSom(Color32[] px)
                {
                    var e = new SomEmbedding(G, D) { Groups = K };
                    for (int k = 0; k < K; k++)
                        for (int i = 0; i < G * G; i++)
                        {
                            var c = px[k * G * G + i];
                            int o = i * D + k * 4;
                            e.Nodes[o] = c.r / 255f; e.Nodes[o + 1] = c.g / 255f; e.Nodes[o + 2] = c.b / 255f; e.Nodes[o + 3] = c.a / 255f;
                        }

                    return e;
                }

                Search(3, true);
                if (decoded == null)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] ASTC の展開結果を取得できなかったため、圧縮前の座標でパレットを推定します: " + err);
                    decoded = index;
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
                    target = ProjectAndSmooth(evalSom);
                    Search(2, false);
                    double after = BlockErrors(decoded).Sum();
                    palettePx = SolvePalettes();
                    log.AppendLine($"  refine pass {pass}: error {before:F1} -> {after:F1}");
                }

                // 組み合わせた画像を圧縮し直して、ブロックが独立に圧縮されていることを確かめる
                if (settings.indexBlockSearch && decoded != index)
                {
                    var check = idxSplit.Compress(index, settings.compressionQuality, out _);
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
                    indexF = index;
                    decodedF = decoded;
                    paletteF = palettePx;
                    usedDecodedF = usedDecoded;
                }

                // 線対称でパレットを共通にする: 色違いごとに、そのまま側と反転側の画素をまとめて 1 枚のパレットを解く。
                // 左右で色が違う所は合わなくなるので、下で差分タイルにする
                bool sharePal = bi == null && mirrored && settings.mirrorSharePalette && !plain;
                string shareNote = null;
                if (sharePal)
                {
                    // 共通にしても差分タイルに収まり、それ以外の画素の誤差もあまり増えない (約 1 dB 以内) ときだけ採用する
                    var shared = SharePalettes(paletteF, decodedF, X, D, K, N, G, care, tileSlot, tilesX, tilesY, T, cw, settings.paletteSmoothness);
                    var slots2 = new List<(int k, int tx, int ty)>(slots);
                    var tileSlot2 = (int[])tileSlot.Clone();
                    int need = AddErrorTiles(shared, G, decodedF, X, D, K, cw, ch, T, tilesX, tilesY, tileSlot2, slots2,
                        SharedPaletteErrorTile, settings.differenceMinPixels, settings.differenceDilate, care);
                    double eSep = PaletteSse(paletteF, decodedF, X, D, K, N, G, care, tileSlot2, tilesX, tilesY, T, cw);
                    double eShared = PaletteSse(shared, decodedF, X, D, K, N, G, care, tileSlot2, tilesX, tilesY, T, cw);
                    bool fits = slots.Count + need <= MaxOverlayTiles;
                    if (fits && eShared <= eSep * 1.25 + 1e-9)
                    {
                        paletteF = shared;
                        slots.Clear();
                        slots.AddRange(slots2);
                        Array.Copy(tileSlot2, tileSlot, tileSlot.Length);
                        shareNote = SVCLoc.T($"パレットは左右で共通 (違う所は差分タイル {slots.Count} 枚)", $"palettes shared by both sides (differences in {slots.Count} tiles)");
                    }
                    else
                    {
                        sharePal = false;
                        shareNote = SVCLoc.T("左右の違いが大きいため、パレットは左右で別々", "sides differ too much, so each side has its own palettes");
                    }

                    log.AppendLine($"  shared palettes: need {need} tiles, error ratio {eShared / Math.Max(1e-12, eSep):F2} -> {(sharePal ? "shared" : "separate")}");
                    Lap("shared palettes");
                }

                // 自動調整で「少し足りない」とき / パレットを共通にしたとき: 描いてみて大きくずれる場所も差分タイルにする
                // パレットなしの線対称では、左右で違う所を差分タイルにするしかない
                float errThr = settings.errorTileThreshold > 0 ? settings.errorTileThreshold : plain && mirrored ? SharedPaletteErrorTile : 0f;
                if (bi == null && errThr > 0)
                {
                    int before = slots.Count;
                    AddErrorTiles(paletteF, G, decodedF, X, D, K, cw, ch, T, tilesX, tilesY, tileSlot, slots,
                        errThr, settings.differenceMinPixels, settings.differenceDilate, care);
                    Lap($"error tiles (+{slots.Count - before})");
                }

                // ---------------------------------------------------------- overlay atlas (差分タイル)
                Color32[] atlasPx = null, atlasDecoded = null;
                byte[] mapRaw = null, overlayAstc = null;
                int atlasCols = 0, atlasRows = 0;
                int cellCount = 0;
                if (slots.Count > 0)
                {
                    // タイルの中身 (切り出した元の色)
                    var tilePx = new Color32[slots.Count][];
                    for (int si = 0; si < slots.Count; si++)
                    {
                        var (k, tx, ty) = slots[si];
                        var tp = tilePx[si] = new Color32[T * T];
                        for (int y = 0; y < T; y++)
                            for (int x = 0; x < T; x++)
                            {
                                int sx = Math.Min(crop.x + tx * T + x, W - 1);
                                int sy = Math.Min(crop.y + ty * T + y, H - 1);
                                tp[y * T + x] = src[k][sy * W + sx];
                            }
                    }

                    // セル = タイル (アトラスの並び順)
                    var cells = Enumerable.Range(0, slots.Count).ToList();
                    cellCount = cells.Count;
                    atlasCols = Mathf.CeilToInt(Mathf.Sqrt(cells.Count));
                    atlasRows = (cells.Count + atlasCols - 1) / atlasCols;
                    int aw = atlasCols * T, ah = atlasRows * T;
                    atlasPx = new Color32[aw * ah];
                    for (int c = 0; c < cells.Count; c++)
                    {
                        int cx = c % atlasCols, cy = c / atlasCols;
                        var tp = tilePx[cells[c]];
                        for (int y = 0; y < T; y++)
                            for (int x = 0; x < T; x++)
                                atlasPx[(cy * T + y) * aw + cx * T + x] = tp[y * T + x];
                    }

                    var ofmt = TextureUtil.ToTextureFormat(settings.overlayBlock);
                    atlasDecoded = TextureUtil.CompressAndDecode(atlasPx, aw, ah, ofmt, settings.compressionQuality, out _, out overlayAstc) ?? atlasPx;

                    mapRaw = new byte[tilesX * tilesY * K];
                    for (int i = 0; i < mapRaw.Length; i++) mapRaw[i] = (byte)tileSlot[i];
                }

                var overlay = new OverlayInfo
                {
                    tileSize = T, tilesX = tilesX, tilesY = tilesY, cols = atlasCols,
                    slot = tileSlot, atlas = atlasDecoded,
                };

                Lap("overlay atlas");
                // ---------------------------------------------------------- report (CPU で再構成して PSNR)
                var report = new SpriteVariantReport
                {
                    sourceWidth = W0,
                    sourceHeight = H0,
                    indexRect = indexRect,
                    indexFormat = bi != null ? SVCLoc.T("ベースと共通 ", "shared with base ") + idxSplit.Label : idxSplit.Label,
                    indexBytes = bi != null ? 0 : idxSplit.Bytes,
                    paletteBytes = plain ? 0 : (long)G * G * (sharePal ? K0 : K) * 4,
                    overlayFormat = settings.overlayBlock.ToString(),
                    overlayTiles = cellCount,
                    overlayBytes = slots.Count > 0
                        ? SVCFormats.Bytes(settings.overlayBlock, atlasCols * T, atlasRows * T) + (long)tilesX * tilesY * K
                        : 0,
                    decodedIndexUsed = usedDecodedF,
                    baselineFormat = settings.baselineBlock.ToString(),
                    baselineBytesTotal = K0 * SVCFormats.Bytes(settings.baselineBlock, Ws, Hs),
                    alignSourceWidth = alignOx != null ? Ws : 0,
                    alignSourceHeight = alignOx != null ? Hs : 0,
                    alignOffsets = alignOx?.SelectMany((x, i) => new[] { x, alignOy[i] }).ToArray(),
                    mirror = mirrorNote != null && shareNote != null ? mirrorNote + SVCLoc.T("、", ", ") + shareNote : mirrorNote ?? (mir.axis != MirrorDetector.Axis.None ? SVCLoc.T("線対称 (ベースと共通)", "Mirrored (shared with base)") : ""),
                    alignment = alignNote ?? "",
                };

                if (settings.measureQuality)
                {
                    Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.8f);
                    report.measured = true;
                    report.psnr = new float[K0];
                    if (mirrored)
                        System.Threading.Tasks.Parallel.For(0, K0, k =>
                            report.psnr[k] = Quality.PsnrReconstructionMirror(orig[k], W0, H0, o2w, cw, decodedF, paletteF, G, k, overlay, (int)mir.axis, mir.sum, mirrorLo, mirrorHi));
                    else
                        System.Threading.Tasks.Parallel.For(0, K0, k =>
                            report.psnr[k] = Quality.PsnrReconstruction(orig[k], W0, H0, o2w, cw, decodedF, paletteF, G, k, overlay));
                }

                Lap("quality");
                if (settings.measureBaseline)
                {
                    report.baselineMeasured = true;
                    report.baselinePsnr = new float[K0];
                    var baseFmt = TextureUtil.ToTextureFormat(settings.baselineBlock);
                    for (int k = 0; k < K0; k++)
                    {
                        report.baselinePsnr[k] = BaselinePsnr(sourcePaths[k], rawSrc[k], Ws, Hs, baseFmt, settings.compressionQuality, out long bd);
                        report.baselineDistTextureBytes += bd;
                        Progress(SVCLoc.T("目安の画質を計測中", "Measuring the reference"), 0.82f + 0.12f * (k + 1) / K0);
                    }
                }
                else report.baselineDistTextureBytes = report.baselineBytesTotal; // 圧縮していないので、圧縮されないものとみなす

                Lap("baseline");
                report.notes = usedDecodedF ? "" : SVCLoc.T("ASTC の展開結果を取得できず、圧縮前の座標で推定しました。",
                    "Could not decode ASTC; palettes were solved against uncompressed coordinates.");

                // ---------------------------------------------------------- 書き出す内容
                GetSpriteInfo(sources[0], Ws, Hs, out Vector2 pivotPx, out float ppu);
                // ウィンドウの設定で上書き (画像のインポート設定の Pixels Per Unit・Pivot に相当)
                if (settings.pixelsPerUnit > 0) ppu = settings.pixelsPerUnit;
                if (settings.pivot != SVCPivot.Source) pivotPx = Vector2.Scale(PivotFraction(settings.pivot, settings.customPivot), new Vector2(Ws, Hs));
                pivotPx += alignShift0; // 位置ズレを補正したら、1 枚目の元画像の位置に合わせる
                var pivot = new Vector2((pivotPx.x - indexRect.x) / indexRect.width, (pivotPx.y - indexRect.y) / indexRect.height);
                if (bi != null)
                {
                    ppu = bi.data.pixelsPerUnit;
                    pivot = bi.data.pivot;
                }
                else if (mirrored)
                {
                    // 線対称: ピボットを対称線 (広い側の端) に置く。反転側はピボットを中心に反転するだけで合う
                    if (vertAxis) pivot.x = keepLow ? 1f : 0f;
                    else pivot.y = keepLow ? 1f : 0f;
                }

                var data = new SvcSetData
                {
                    baseSetGuid = bi?.guid,
                    baseInputHash = bi?.data.inputHash,
                    gridSize = G,
                    variantNames = variantNames.ToArray(),
                    indexWidth = cw,
                    indexHeight = ch,
                    pixelsPerUnit = ppu,
                    pivot = pivot,
                    overlayTileSize = T,
                    overlayTilesX = tilesX,
                    overlayTilesY = tilesY,
                    overlayColumns = atlasCols,
                    overlayTiles = cellCount,
                    atlasWidth = atlasCols * T,
                    atlasHeight = atlasRows * T,
                    indexBlock = idxSplit.fine,
                    index2Block = idxSplit.coarse,
                    indexSplit = idxSplit.IsSplit ? idxSplit.split : 0,
                    overlayBlock = settings.overlayBlock,
                    compressionQuality = settings.compressionQuality,
                    sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                    sourcePaths = sourcePaths.ToArray(),
                    settings = settings,
                    report = report,
                    builderVersion = BuilderVersion,
                    indexOutline = outlineAlpha != null ? TextureUtil.GenerateOutline(outlineAlpha, cwW, chW) : null,
                    palettePng = plain ? null : sharePal ? TextureUtil.EncodePng(EvenRows(paletteF, G, K0), G, G * K0) : TextureUtil.EncodePng(paletteF, G, G * K),
                    plain = plain,
                    mirrorSharedPalette = sharePal,
                    overlayPng = slots.Count > 0 ? TextureUtil.EncodePng(atlasPx, atlasCols * T, atlasRows * T) : null,
                    overlayAstc = slots.Count > 0 ? overlayAstc : null,
                    overlayMap = mapRaw,
                    mirrorAxis = (int)mir.axis,
                    mirrorSum = mir.sum,
                    mirrorScore = mir.score,
                    mirrorMin = mirrorLo,
                    mirrorMax = mirrorHi,
                };

                dice?.WriteTo(data);
                data.meshRects = meshRects;
                if (bi == null)
                {
                    // インデックスは .svcset の中に入れる: 圧縮前の画像と、品質を測ったのと同じ圧縮済みデータ
                    var indexTex = indexF;
                    data.indexPng = TextureUtil.EncodePng(indexTex, cw, ch);
                    idxSplit.Compress(indexTex, settings.compressionQuality, out _, out data.indexAstc, out data.index2Astc);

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

                // 描く画素数 (描画負荷の目安): Sprite の四角形の面積。線対称なら反転側の分も
                long drawnPx = DicedSprite.CoveredPixels(data, false) + (mirrored ? DicedSprite.CoveredPixels(data, true) : 0);

                long opaqueCount = 0;
                for (int i = 0; i < W0 * H0; i++)
                    foreach (var ov in orig)
                        if (ov[i].a > 0)
                        {
                            opaqueCount++;
                            break;
                        }

                report.drawPixels = drawnPx;
                // 配布時の大きさ (画像): 実際にゲームに入る生データを Deflate で圧縮した大きさ
                report.distTextureBytes = TextureUtil.DeflatedSize(data.indexAstc) + TextureUtil.DeflatedSize(data.index2Astc)
                                          + (plain ? 0 : TextureUtil.DeflatedSize(sharePal ? EvenRows(paletteF, G, K0) : paletteF))
                                          + TextureUtil.DeflatedSize(overlayAstc) + TextureUtil.DeflatedSize(mapRaw);
                report.opaquePixels = opaqueCount;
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

                EstimateOtherBytes(data);
                Lap("encode png");
                log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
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
                // 位置ズレを補正したベースは、補正前の元画像の大きさと比べる
                int bw = d.report.alignSourceWidth > 0 ? d.report.alignSourceWidth : d.report.sourceWidth;
                int bh = d.report.alignSourceHeight > 0 ? d.report.alignSourceHeight : d.report.sourceHeight;
                if (bw != W || bh != H)
                    throw new InvalidOperationException(SVCLoc.T(
                        $"画像サイズがベースのセットと違います (ベース {bw}x{bh} / 追加 {W}x{H})",
                        $"Image size differs from the base set (base {bw}x{bh} / add-on {W}x{H})"));
                if (d.indexPng == null)
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットにインデックスがありません。ベースを作り直してください: ",
                        "The base set has no index. Rebuild the base: ") + path);
                var px = TextureUtil.DecodePng(d.indexPng, out int iw, out int ih);
                var dec = new SplitIndex { width = iw, height = ih, fine = d.indexBlock, coarse = d.index2Block, split = d.indexSplit }.Compress(px, d.compressionQuality, out string err);
                if (dec == null) throw new InvalidOperationException(d.indexBlock + ": " + err);
                var pal = d.palettePng != null ? TextureUtil.DecodePng(d.palettePng, out _, out _) : null;
                return new BaseIndex { guid = guid, path = path, data = d, decoded = dec, palette = pal, baseVariants = pal != null ? pal.Length / Math.Max(1, d.gridSize * d.gridSize) : 0 };
            }

            throw new InvalidOperationException(SVCLoc.T("ベースのセットのたどりが深すぎます", "Base set chain is too deep"));
        }

        /// <summary>
        /// 追加の色違いのパレットを作る。インデックスは固定なので、色違いごとに最小二乗でパレットを解くだけ。
        /// 「違いを見つけて別に保存」がオンなら、パレットで描いてみて大きくずれる場所を差分タイルにし、
        /// その画素を除いてパレットを解き直す。
        /// </summary>
        static Color32[] AddOnPalettes(BaseIndex bi, float[] X, int D, int K, int cw, int ch, int T, int tilesX, int tilesY,
            int[] tileSlot, List<(int k, int tx, int ty)> slots, SpriteVariantBuildSettings settings, System.Text.StringBuilder log)
        {
            int G = bi.data.gridSize, N = cw * ch;
            float toGrid = (G - 1) / 255f;
            var uvDec = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                uvDec[p * 2] = bi.decoded[p].r * toGrid;
                uvDec[p * 2 + 1] = bi.decoded[p].a * toGrid;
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

            Color32[] Solve(bool[][] exclude)
            {
                var px = new Color32[G * G * K];
                System.Threading.Tasks.Parallel.For(0, K, k =>
                {
                    var xk = new float[N * 4];
                    var wk = new float[N];
                    for (int p = 0; p < N; p++)
                    {
                        Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                        wk[p] = exclude != null && exclude[k][p] ? 1e-6f : 1f;
                    }

                    var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, init, settings.paletteSmoothness, wk);
                    for (int i = 0; i < G * G; i++)
                        px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]), ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                });
                return px;
            }

            var palette = Solve(null);
            if (!settings.detectDifferences) return palette;

            // パレットで描いてみて、大きくずれる画素 → かたまり → タイル
            AddErrorTiles(palette, G, bi.decoded, X, D, K, cw, ch, T, tilesX, tilesY, tileSlot, slots,
                Mathf.Clamp(settings.differenceThreshold * 0.6f, 0.02f, 0.9f), settings.differenceMinPixels, settings.differenceDilate);

            if (slots.Count == 0) return palette;
            // タイルに入る画素を除いて解き直す (タイルの中身にパレットが引っ張られないように)
            var exclude = new bool[K][];
            for (int k = 0; k < K; k++)
            {
                exclude[k] = new bool[N];
                for (int p = 0; p < N; p++)
                    exclude[k][p] = tileSlot[(k * tilesY + (p / cw) / T) * tilesX + (p % cw) / T] > 0;
            }

            return Solve(exclude);
        }

        /// <summary>
        /// パレットで描いてみて元画像と大きくずれる場所を、差分タイルに加える (すでにタイルの場所は除く。上限 255 枚)。
        /// 追加の色違いと、自動調整で「少し足りない」ときに使う。
        /// </summary>
        // ---- 画像以外でゲームに入るものの大きさ。Unity 6 で、同じ型のオブジェクトを 1 つ / 2 つバイナリでシリアライズした
        // 差 (= 1 つ増えたときの大きさ。型情報などの固定分を除く) を測った値 (InternalEditorUtility.SaveToSerializedFileAndForget)
        const int MaterialBytes = 560;          // マテリアル 1 つ (UI 用は約 690)
        const int SetBaseBytes = 400;           // SpriteVariantSet (ScriptableObject) の固定分 (+ 色違いの名前)
        const int SpriteBaseBytes = 850;        // Sprite 1 つの固定分 (メッシュ・Physics Shape を除く)
        const int SpriteQuadBytes = 172;        // Sprite の四角形 1 つ (頂点 4 つ + 三角形 2 つ)
        const int SpriteVertexBytes = 43;       // Sprite の頂点 1 つ (位置・UV・添字)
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
        // 画像以外をビルドで圧縮したときの大きさの比 (マテリアル・Sprite を Deflate で測ると約 0.26〜0.33)
        const float OtherDeflateRatio = 0.3f;

        /// <summary>目安 (元画像をそのまま Sprite にしたもの) 1 枚あたりの画像以外の大きさ (Sprite + Physics Shape + テクスチャの画素以外)。</summary>
        public const int BaselineOtherBytesPerImage = SpriteBaseBytes + SpriteQuadBytes + PhysicsShapeBytes + TextureHeaderBytes;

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
                // 頂点 1 つ約 43 B (四角形 1 つ = 4 頂点で約 172 B)。ボーンのウェイトは頂点 1 つ 32 B、ボーン 1 本約 120 B
                int bonesN = d.HasBones ? d.boneData.Length / 13 : 0;
                r.spriteBytes = SpriteBaseBytes + (long)SpriteVertexBytes * DicedSprite.VertexCount(d, false)
                                + (bonesN > 0 ? (long)32 * DicedSprite.VertexCount(d, false) + 120L * bonesN : 0);
                if (d.IsMirrored && DicedSprite.NeedsMirrorClip(d))
                    r.spriteBytes += SpriteBaseBytes + (long)SpriteVertexBytes * DicedSprite.VertexCount(d, true); // 反転側の Sprite
                r.physicsShapeBytes = PhysicsShapeSize(d.physicsShapeCounts);
            }

            int textures = (d.IsAddOn ? 0 : d.IsIndexSplit ? 2 : 1) + (d.plain ? 0 : 1) + (d.overlayTiles > 0 ? 2 : 0);
            r.textureHeaderBytes = (long)TextureHeaderBytes * textures;
            r.otherBytes = r.materialBytes + r.setBytes + r.spriteBytes + r.physicsShapeBytes + r.textureHeaderBytes;

            // 実行時のメモリ (画像以外)・配布時 (圧縮後) の目安
            // 実行時: マテリアル (+ Renderer Shader User Value が使えない版では、表示する段のマテリアルを実行時に作る。1 枚表示で 1 つ、線対称で 2 つ)
            // 色違いごとのマテリアルを作っておくなら、全部読み込まれる
            int mats = 1 + (ui ? 1 : 0) + (variantMats > 0 ? variantMats : SpriteVariantSet.UserValueSupported ? 0 : d.IsMirrored ? 2 : 1);
            int quads = d.IsAddOn ? 0 : (DicedSprite.VertexCount(d, false) + (d.IsMirrored && DicedSprite.NeedsMirrorClip(d) ? DicedSprite.VertexCount(d, true) : 0)) / 4;
            int sprites = d.IsAddOn ? 0 : 1 + (d.IsMirrored && DicedSprite.NeedsMirrorClip(d) ? 1 : 0);
            int points = d.IsAddOn || d.physicsShapeCounts == null ? 0 : d.physicsShapeCounts.Sum();
            r.runtimeOtherBytes = (long)MaterialRuntimeBytes * mats + SetRuntimeBytes + (long)SpriteRuntimeBytes * sprites
                                  + (long)SpriteRuntimeQuadBytes * quads + (long)PhysicsRuntimePointBytes * points + (long)TextureRuntimeBytes * textures;
            r.distOtherBytes = (long)(r.otherBytes * OtherDeflateRatio);
            int K = Math.Max(1, d.VariantCount);
            r.baselineOtherBytes = (long)K * BaselineOtherBytesPerImage;
            r.baselineDistOtherBytes = (long)(r.baselineOtherBytes * OtherDeflateRatio);
            r.baselineRuntimeOtherBytes = (long)K * (SpriteRuntimeBytes + BaselineSpriteRuntimeMeshBytes + PhysicsRuntimePointBytes * BaselinePhysicsPoints + TextureRuntimeBytes);
        }

        /// <summary>「色違いごとのマテリアルを作っておく」で増えるマテリアルの数 (段 0 は共通のマテリアルを使う)。</summary>
        public static int VariantMaterialCount(SvcSetData d)
        {
            if (d.settings == null || !d.settings.variantMaterials) return 0;
            int views = Math.Max(1, d.VariantCount) * (d.IsMirrored ? 2 : 1);
            return views - 1;
        }

        /// <summary>Physics Shape の大きさ (形の数・点の数から)。</summary>
        static long PhysicsShapeSize(int[] counts)
        {
            if (counts == null || counts.Length == 0) return 0;
            return PhysicsShapeBaseBytes + (long)PhysicsShapePerShapeBytes * counts.Length + 8L * counts.Sum();
        }

        /// <summary>段 0, 2, 4, … (そのまま側) のパレットだけを取り出す。</summary>
        static Color32[] EvenRows(Color32[] palette, int G, int K0)
        {
            var r = new Color32[G * G * K0];
            for (int k = 0; k < K0; k++) Array.Copy(palette, 2 * k * G * G, r, k * G * G, G * G);
            return r;
        }

        /// <summary>
        /// 線対称: 色違いごとに、そのまま側 (段 2k) と反転側 (段 2k+1) の画素をまとめて 1 枚のパレットを解き、両方の段に入れる。
        /// 描かれない画素・差分タイルに入る画素は数えない。
        /// </summary>
        static Color32[] SharePalettes(Color32[] palette, Color32[] decoded, float[] X, int D, int K, int N, int G, float[] care,
            int[] tileSlot, int tilesX, int tilesY, int T, int cw, float smoothness)
        {
            float toGrid = (G - 1) / 255f;
            var uv = new float[N * 4];
            for (int p = 0; p < N; p++)
            {
                uv[p * 2] = uv[(N + p) * 2] = decoded[p].r * toGrid;
                uv[p * 2 + 1] = uv[(N + p) * 2 + 1] = decoded[p].a * toGrid;
            }

            var result = (Color32[])palette.Clone();
            System.Threading.Tasks.Parallel.For(0, K / 2, k0 =>
            {
                var xk = new float[2 * N * 4];
                var wk = new float[2 * N];
                var init = new float[G * G * 4];
                for (int side = 0; side < 2; side++)
                {
                    int v = 2 * k0 + side;
                    for (int p = 0; p < N; p++)
                    {
                        Array.Copy(X, p * D + v * 4, xk, (side * N + p) * 4, 4);
                        int x = p % cw, y = p / cw;
                        bool tile = tileSlot[(v * tilesY + y / T) * tilesX + x / T] > 0;
                        wk[side * N + p] = (care == null ? 1f : care[p * K + v]) * (tile ? 0f : 1f) + 1e-6f;
                    }

                    for (int i = 0; i < G * G; i++)
                    {
                        var c = palette[v * G * G + i];
                        init[i * 4] += c.r / 510f;
                        init[i * 4 + 1] += c.g / 510f;
                        init[i * 4 + 2] += c.b / 510f;
                        init[i * 4 + 3] += c.a / 510f;
                    }
                }

                var pal = PaletteSolver.Solve(xk, 2 * N, 4, uv, G, init, smoothness, wk);
                for (int i = 0; i < G * G; i++)
                {
                    var c = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]), ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                    result[2 * k0 * G * G + i] = c;
                    result[(2 * k0 + 1) * G * G + i] = c;
                }
            });
            return result;
        }

        /// <returns>タイルにしたい場所の数 (入りきらなかった分も含む)。</returns>
        static int AddErrorTiles(Color32[] palette, int G, Color32[] decoded, float[] X, int D, int K, int cw, int ch, int T,
            int tilesX, int tilesY, int[] tileSlot, List<(int k, int tx, int ty)> slots, float thr, int minPx, int dilate, float[] care = null)
        {
            int N = cw * ch;
            float toGrid = (G - 1) / 255f;
            var masks = new bool[K][];
            var err = new float[K][];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var m = new bool[N];
                var e = new float[N];
                for (int p = 0; p < N; p++)
                {
                    Quality.Recon(decoded[p], palette, G, k, out float r, out float g, out float b, out float a);
                    int o = p * D + k * 4;
                    float d = Mathf.Max(Mathf.Max(Mathf.Abs(r - X[o]), Mathf.Abs(g - X[o + 1])), Mathf.Max(Mathf.Abs(b - X[o + 2]), Mathf.Abs(a - X[o + 3])));
                    if (care != null && care[p * K + k] == 0) d = 0; // 描かれない画素
                    e[p] = d;
                    m[p] = d > thr;
                }

                masks[k] = FilterMask(m, cw, ch, minPx, dilate);
                err[k] = e;
            });

            var candidates = new List<(int k, int tx, int ty, float ratio, float luma)>();
            for (int k = 0; k < K; k++)
                for (int ty = 0; ty < tilesY; ty++)
                    for (int tx = 0; tx < tilesX; tx++)
                    {
                        if (tileSlot[(k * tilesY + ty) * tilesX + tx] > 0) continue;
                        float wsum = 0, lsum = 0;
                        int area = 0;
                        for (int y = ty * T; y < Math.Min(ch, ty * T + T); y++)
                            for (int x = tx * T; x < Math.Min(cw, tx * T + T); x++)
                            {
                                area++;
                                int p = y * cw + x;
                                if (!masks[k][p]) continue;
                                wsum += Mathf.Max(X[p * D + k * 4 + 3], 0.25f);
                                lsum += err[k][p];
                            }

                        if (wsum > 0) candidates.Add((k, tx, ty, wsum / area, lsum / Math.Max(1e-6f, wsum)));
                    }

            int room = MaxOverlayTiles - slots.Count;
            if (room <= 0) return candidates.Count;
            foreach (var e in candidates.OrderByDescending(e => TileBand(e.ratio)).ThenByDescending(e => e.luma).Take(room)
                         .OrderBy(e2 => e2.k).ThenBy(e2 => e2.ty).ThenBy(e2 => e2.tx))
            {
                slots.Add((e.k, e.tx, e.ty));
                tileSlot[(e.k * tilesY + e.ty) * tilesX + e.tx] = slots.Count;
            }

            return candidates.Count;
        }

        /// <summary>差分タイルの外で、描かれる画素の誤差 (乗算済み RGBA の 2 乗和)。</summary>
        static double PaletteSse(Color32[] palette, Color32[] decoded, float[] X, int D, int K, int N, int G, float[] care,
            int[] tileSlot, int tilesX, int tilesY, int T, int cw)
        {
            float toGrid = (G - 1) / 255f;
            var part = new double[K];
            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                double sum = 0;
                for (int p = 0; p < N; p++)
                {
                    if (care != null && care[p * K + k] == 0) continue;
                    int x = p % cw, y = p / cw;
                    if (tileSlot[(k * tilesY + y / T) * tilesX + x / T] > 0) continue;
                    Quality.Recon(decoded[p], palette, G, k, out float r, out float g, out float b, out float a);
                    int o = p * D + k * 4;
                    sum += (r - X[o]) * (r - X[o]) + (g - X[o + 1]) * (g - X[o + 1]) + (b - X[o + 2]) * (b - X[o + 2]) + (a - X[o + 3]) * (a - X[o + 3]);
                }

                part[k] = sum;
            });
            return part.Sum();
        }

        /// <summary>小さなかたまりを消し、残りを dilate 画素だけ広げる。</summary>
        static bool[] FilterMask(bool[] m, int w, int h, int minPx, int dilate)
        {
            var keep = new bool[m.Length];
            var seen = new bool[m.Length];
            var stack = new Stack<int>();
            var comp = new List<int>();
            for (int s0 = 0; s0 < m.Length; s0++)
            {
                if (!m[s0] || seen[s0]) continue;
                comp.Clear();
                stack.Push(s0);
                seen[s0] = true;
                while (stack.Count > 0)
                {
                    int p = stack.Pop();
                    comp.Add(p);
                    int x = p % w, y = p / w;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int qx = x + dx, qy = y + dy;
                            if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                            int q = qy * w + qx;
                            if (!m[q] || seen[q]) continue;
                            seen[q] = true;
                            stack.Push(q);
                        }
                }

                if (comp.Count >= minPx)
                    foreach (int p in comp) keep[p] = true;
            }

            if (dilate <= 0) return keep;
            var outM = (bool[])keep.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!keep[y * w + x]) continue;
                    for (int dy = -dilate; dy <= dilate; dy++)
                        for (int dx = -dilate; dx <= dilate; dx++)
                        {
                            int qx = x + dx, qy = y + dy;
                            if (qx >= 0 && qy >= 0 && qx < w && qy < h) outM[qy * w + qx] = true;
                        }
                }

            return outM;
        }

        /// <summary>レポートの要約文。</summary>
        public static string Describe(SvcSetData d)
        {
            var r = d.report;
            var sb = new System.Text.StringBuilder();
            sb.Append(SVCLoc.T("容量: ", "Size: ")).Append($"{r.TotalBytes:N0} B (index {r.indexBytes:N0} + palette {r.paletteBytes:N0} + overlay {r.overlayTiles} tiles {r.overlayBytes:N0} + other {r.otherBytes:N0} [materials {r.materialBytes:N0}, set {r.setBytes:N0}, sprites {r.spriteBytes:N0}, physics {r.physicsShapeBytes:N0}, texture headers {r.textureHeaderBytes:N0}])");
            if (r.baselineBytesTotal > 0) sb.Append($" / {r.baselineFormat}×{d.VariantCount} {r.BaselineTotal:N0} B = {r.SizeRatio * 100:F1}%");
            sb.AppendLine();
            if (!string.IsNullOrEmpty(r.mirror)) sb.AppendLine("  " + r.mirror);
            for (int k = 0; k < d.VariantCount; k++)
            {
                float a = r.measured && k < r.psnr.Length ? r.psnr[k] : float.NaN;
                float b = r.baselineMeasured && k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                sb.AppendLine($"  {d.variantNames[k]}: PSNR {a:F2} dB  ({r.baselineFormat}: {b:F2} dB, {a - b:+0.00;-0.00} dB)");
            }

            return sb.ToString();
        }

        // ------------------------------------------------------------------ ベースライン (元画像をそのまま ASTC) のキャッシュ
        // 同じ元画像で設定だけ変えて何度もビルドするとき、毎回元画像を圧縮し直さない
        static readonly Dictionary<string, (float psnr, long deflated)> s_baselineCache = new Dictionary<string, (float psnr, long deflated)>();

        /// <param name="deflated">圧縮後の生データを Deflate で圧縮した大きさ (配布時の目安)。</param>
        static float BaselinePsnr(string sourcePath, Color32[] px, int w, int h, TextureFormat fmt, int quality, out long deflated)
        {
            string key = $"{AssetDatabase.GetAssetDependencyHash(sourcePath)}|{fmt}|{quality}";
            if (s_baselineCache.TryGetValue(key, out var hit))
            {
                deflated = hit.deflated;
                return hit.psnr;
            }

            var b = TextureUtil.CompressAndDecode(px, w, h, fmt, quality, out string err, out byte[] raw);
            if (b == null)
            {
                Debug.LogWarning("[SpriteVariantCompressor] baseline: " + err);
                deflated = 0;
                return float.NaN;
            }

            float v = Quality.PsnrStraight(px, b);
            deflated = TextureUtil.DeflatedSize(raw);
            if (s_baselineCache.Count > 4096) s_baselineCache.Clear();
            s_baselineCache[key] = (v, deflated);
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

        /// <summary>タイルの優先度: 違う画素の割合を 5% 刻みで比べる (同じ刻みなら明るさの差で比べる)</summary>
        static int TileBand(float ratio) => (int)(ratio * 20f);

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
            var result = new List<Vector2[]>();
            var pts = new List<Vector2>();
            for (int i = 0; i < sprite.GetPhysicsShapeCount(); i++)
            {
                pts.Clear();
                sprite.GetPhysicsShape(i, pts);
                if (pts.Count < 3) continue;
                result.Add(pts.Select(v => new Vector2((v.x * sprite.pixelsPerUnit + origin.x) * scaleX, (v.y * sprite.pixelsPerUnit + origin.y) * scaleY)).ToArray());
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
        public static List<Vector2[]> GetPhysicsShape(SvcSetData data)
        {
            var r = new List<Vector2[]>();
            if (data.physicsShape == null || data.physicsShapeCounts == null) return r;
            int o = 0;
            foreach (int c in data.physicsShapeCounts)
            {
                var p = new Vector2[c];
                for (int j = 0; j < c && o * 2 + 1 < data.physicsShape.Length; j++, o++)
                    p[j] = new Vector2(data.physicsShape[o * 2], data.physicsShape[o * 2 + 1]);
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

            if (old == null || data.IsAddOn) return;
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
                // 線対称ではピボットの対称線方向は動かさない
                if (data.mirrorAxis == 1) pv.x = data.pivot.x;
                if (data.mirrorAxis == 2) pv.y = data.pivot.y;
                data.pivot = pv;
                data.pivotEdited = true;
            }

            // Custom Outline / Skinning のメッシュ・ボーン (元画像の座標なので、そのまま引き継ぐ)
            if (old.meshFrom != null)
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
            d.report.drawPixels = DicedSprite.CoveredPixels(d, false) + (d.IsMirrored ? DicedSprite.CoveredPixels(d, true) : 0);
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

        /// <summary>
        /// インデックスの並べ方を決める: 詰めない (画像はそのまま、メッシュだけ区間ごと) か、帯の高さいくつで詰めるか。
        /// 自動なら「インデックスの容量 + Sprite の容量 + 描く画素数 × 0.5 B」が一番小さいもの。
        /// </summary>
        static void ChooseLayout(Color32[][] work, int w, int h, SpriteVariantBuildSettings settings, System.Text.StringBuilder log,
            out DiceLayout dice, out int[] meshRects, int mirrorSide = 0)
        {
            dice = null;
            meshRects = null;
            if (settings.meshType == SVCMeshType.FullRect)
            {
                log.AppendLine("  layout: full rect (not packed)");
                return;
            }

            var fmt = settings.indexBlock;
            float bpp = SVCFormats.BitsPerPixel(fmt);
            const double PixelCost = 0.5; // 描く画素 1 つを何バイトとみなすか (四角形 1 つ 172 B ≈ 描く画素 約 340)
            double Cost(long indexBytes, int quads, long pixels) => indexBytes + (double)SpriteQuadBytes * quads + PixelCost * pixels;
            long Area(int[] r)
            {
                long a = 0;
                for (int i = 0; i < r.Length / DiceLayout.Stride; i++) a += (long)r[i * DiceLayout.Stride + 2] * r[i * DiceLayout.Stride + 3];
                return a;
            }

            // 単純な所は大きなブロックの形式に: 色違いの画像を細かい形式・大きなブロックの形式で圧縮してみて、
            // 誤差がほとんど増えない所を「単純」とする (色が単純ならインデックスも単純)
            Func<int, int, int, int, bool> coarseAt = null;
            var coarseFmt = fmt;
            if (settings.adaptiveIndexBlock && SplitIndex.CoarseOf(fmt, out coarseFmt))
            {
                var sum = CoarseCostSums(work, w, h, fmt, coarseFmt, settings.compressionQuality);
                float thr = Mathf.Max(0, settings.adaptiveBlockThreshold);
                coarseAt = (x0, y0, ww, hh) =>
                {
                    int x1 = Math.Min(w, x0 + ww), y1 = Math.Min(h, y0 + hh);
                    x0 = Math.Max(0, x0);
                    y0 = Math.Max(0, y0);
                    if (x1 <= x0 || y1 <= y0) return true;
                    double v = sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0];
                    return v / ((double)(x1 - x0) * (y1 - y0)) <= thr;
                };
            }

            double best = double.MaxValue;
            var notes = new List<string>();
            if (settings.diceBlockSize <= 0)
            {
                var m = DiceLayout.MeshRects(work, w, h);
                best = Cost(SVCFormats.Bytes(fmt, w, h), m.Length / DiceLayout.Stride, Area(m));
                meshRects = m;
                notes.Add($"none {best:F0}");
            }

            var blocks = settings.diceBlockSize > 0 ? new[] { settings.diceBlockSize }
                : settings.diceBlockSize == 0 ? SpriteVariantBuildSettings.DiceBlockChoices : Array.Empty<int>();
            foreach (int b in blocks)
            {
                if (b >= h && settings.diceBlockSize == 0) continue;
                // 単純な所を大きなブロックにしたものと、しないもの (棚の余りで得にならないことがある) の両方を比べる
                bool first = true;
                foreach (var ca in coarseAt != null ? new[] { coarseAt, null } : new Func<int, int, int, int, bool>[] { null })
                {
                    var d = DiceLayout.Create(work, w, h, b, SVCFormats.Block(fmt), settings.reuseBlocks, bpp, settings.reuseTolerance, mirrorSide,
                        ca, SVCFormats.Block(coarseFmt), SVCFormats.BitsPerPixel(coarseFmt));
                    double c = Cost(d.IndexBytes(fmt, coarseFmt), d.Count, Area(d.rects));
                    notes.Add($"{d.block}{(d.CoarseCount > 0 ? $"+{d.CoarseCount}c" : "")} {c:F0}");
                    if (c < best || (settings.diceBlockSize > 0 && first))
                    {
                        best = c;
                        dice = d;
                        meshRects = null;
                    }

                    first = false;
                }
            }

            log.AppendLine($"  layout: {(dice != null ? $"diced {dice.block}px, {dice.Count} quads ({dice.Reused} reused, {dice.CoarseCount} coarse, split {dice.splitY}{(dice.coarseOnly ? " all coarse" : "")}) -> {dice.atlasWidth}x{dice.atlasHeight}" : "not packed")} (cost {string.Join(", ", notes)})");
        }

        /// <summary>
        /// 画素ごとの「大きなブロックの形式にしたときに増える誤差」(乗算済みの RGBA、0〜255 の 2 乗、色違いとチャンネルの平均) の累積和
        /// ((w+1) × (h+1)、左下からの長方形の和)。
        /// </summary>
        static double[] CoarseCostSums(Color32[][] work, int w, int h, SVCFormat fine, SVCFormat coarse, int quality)
        {
            ulong hv = 0;
            foreach (var px in work) hv = BuildCache.Hash(px, hv);
            string key = BuildCache.Key("coarse", hv, w, h, fine, coarse, quality);
            if (BuildCache.TryGet(key, out double[] cached)) return cached;
            var diff = new double[w * h];
            int K = work.Length;
            foreach (var px in work)
            {
                var f = TextureUtil.CompressAndDecode(px, w, h, SVCFormats.ToTextureFormat(fine), quality, out _);
                var c = TextureUtil.CompressAndDecode(px, w, h, SVCFormats.ToTextureFormat(coarse), quality, out _);
                if (f == null || c == null) continue;
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        double ef = PremulSq(px[i], f[i]), ec = PremulSq(px[i], c[i]);
                        diff[i] += (ec - ef) / (4.0 * K);
                    }
                });
            }

            var sum = new double[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++)
            {
                double row = 0;
                for (int x = 0; x < w; x++)
                {
                    row += diff[y * w + x];
                    sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + row;
                }
            }

            BuildCache.Put(key, sum, sum.Length * 8L);
            return sum;
        }

        static double PremulSq(Color32 a, Color32 b)
        {
            float aa = a.a / 255f, ba = b.a / 255f;
            double dr = a.r * aa - b.r * ba, dg = a.g * aa - b.g * ba, db = a.b * aa - b.b * ba, da = a.a - b.a;
            return dr * dr + dg * dg + db * db + da * da;
        }

        /// <summary>
        /// インデックスのダイシング: 作業用の画像を高さ block の帯に分け、帯ごとに不透明な列の範囲 (区間) を画素単位で取り出す
        /// (block 未満のすき間はつなげる)。区間を上下左右 1px ののりしろ付きで 1 枚のアトラスに棚詰めする。
        /// 描くときは区間ごとに 1 つの四角形で元の位置に置く (頂点は区間 1 つに 4 つ)。
        /// 帯の高さ + のりしろ 2 は圧縮のブロックの倍数にそろえる。
        /// 「ブロックを使い回す」なら、区間の中の block × block のブロックのうち、周り 1px も含めて全色違いで同じ絵
        /// (反転・90° 回転を含む) が前にあれば、アトラスに入れずにそのブロックを指す四角形にする。
        /// 区間の組は (x0, y0, w, h, ax, ay, t): 作業用の画像での位置と大きさ、アトラスでの位置 (区間の左下にあたる所)、
        /// 向き t (0 = そのまま。bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数)。
        /// </summary>
        internal sealed class DiceLayout
        {
            public const int Stride = 7;
            /// <summary>向き t に立てる「使い回し (アトラスの場所を持たない)」の印。向きは t &amp; 7。</summary>
            public const int ReuseFlag = 8;
            public int block, atlasWidth, atlasHeight, workWidth, workHeight;
            public int[] rects;
            /// <summary>
            /// 単純な所を大きなブロックの形式にしたとき: 行 0〜splitY−1 が細かい形式 (1 枚目)、splitY〜 が大きなブロック (2 枚目)。
            /// 0 なら分けない。coarseOnly なら全部が大きなブロック (1 枚)。
            /// </summary>
            public int splitY;
            public bool coarseOnly;
            public int CoarseCount { get; private set; }

            /// <summary>インデックスの GPU 上の大きさ。</summary>
            public long IndexBytes(SVCFormat fine, SVCFormat coarse) =>
                coarseOnly ? SVCFormats.Bytes(coarse, atlasWidth, atlasHeight)
                : splitY > 0 ? SVCFormats.Bytes(fine, atlasWidth, splitY) + SVCFormats.Bytes(coarse, atlasWidth, atlasHeight - splitY)
                : SVCFormats.Bytes(fine, atlasWidth, atlasHeight);
            public int Count => rects.Length / Stride;
            public int Reused { get; private set; }
            int[] _map; // 作業用の画像の画素 → アトラスの画素 (-1 = なし)
            int[] _back; // アトラスの画素 → 区間番号 (-1 = なし)

            /// <summary>向き t のブロック (一辺 B) の画素 (i, j) が、元のブロックのどの画素か。周り 1px (−1, B) も同じ式で扱える。</summary>
            public static void Xf(int t, int B, int i, int j, out int si, out int sj)
            {
                if ((t & 4) != 0) i = B - 1 - i;
                for (int r = 0; r < (t & 3); r++)
                {
                    int ni = B - 1 - j;
                    j = i;
                    i = ni;
                }

                si = i;
                sj = j;
            }

            /// <summary>Xf の連続座標版 (四角形の角の UV 用)。</summary>
            public static Vector2 XfC(int t, float B, float u, float v)
            {
                if ((t & 4) != 0) u = B - u;
                for (int r = 0; r < (t & 3); r++)
                {
                    float nu = B - v;
                    v = u;
                    u = nu;
                }

                return new Vector2(u, v);
            }

            /// <summary>区間 r の中の点 (作業用の画像の連続座標) のアトラスでの位置。</summary>
            public static Vector2 AtlasPoint(int[] rects, int r, float x, float y)
            {
                int o = r * Stride;
                float u = x - rects[o], v = y - rects[o + 1];
                int t = rects[o + 6] & 7;
                var p = t == 0 ? new Vector2(u, v) : XfC(t, rects[o + 2], u, v);
                return p + new Vector2(rects[o + 4], rects[o + 5]);
            }

            /// <summary>
            /// 帯 (高さ band) ごとに、どれかの色違いで不透明な画素がある横の区間を求める。区間は上下左右 1px 広げる
            /// (バイリニアで透明な外側へ溶けていく半画素ぶんを描くため。ぴったりで切ると縁がギザギザになる)。
            /// すき間が joinGap 未満なら前の区間につなげる (四角形を増やさない)。
            /// </summary>
            /// <param name="fromTop">帯を上の辺から並べる (余りの帯は下に。線対称の対称線が上の辺にあるとき)。</param>
            public static List<(int x0, int y0, int w, int h)> Spans(Color32[][] work, int w, int h, int band, int joinGap, bool fromTop = false)
            {
                // 列ごと・行ごとに「どれかの色違いで不透明」
                var any = new bool[w * h];
                for (int i = 0; i < w * h; i++)
                    foreach (var s in work)
                        if (s[i].a > 0)
                        {
                            any[i] = true;
                            break;
                        }

                var bands = new List<(int y0, int bh)>();
                if (fromTop)
                    for (int top = h; top > 0; top -= band)
                        bands.Add((Math.Max(0, top - band), Math.Min(band, top)));
                else
                    for (int y0 = 0; y0 < h; y0 += band)
                        bands.Add((y0, Math.Min(band, h - y0)));
                bands.Sort((a, b) => a.y0.CompareTo(b.y0));

                var pieces = new List<(int x0, int y0, int w, int h)>();
                foreach (var (y0, bh) in bands)
                {
                    var occ = new bool[w];
                    for (int y = Math.Max(0, y0 - 1); y < Math.Min(h, y0 + bh + 1); y++)
                        for (int x = 0; x < w; x++)
                            if (any[y * w + x])
                            {
                                occ[x] = true;
                                if (x > 0) occ[x - 1] = true;
                                if (x + 1 < w) occ[x + 1] = true;
                            }

                    int start = -1, lastEnd = -1;
                    for (int x = 0; x <= w; x++)
                    {
                        bool o = x < w && occ[x];
                        if (o && start < 0)
                        {
                            if (lastEnd >= 0 && x - lastEnd < joinGap)
                            {
                                var p = pieces[pieces.Count - 1];
                                start = p.x0;
                                pieces.RemoveAt(pieces.Count - 1);
                            }
                            else start = x;
                        }
                        else if (!o && start >= 0)
                        {
                            pieces.Add((start, y0, x - start, bh));
                            lastEnd = x;
                            start = -1;
                        }
                    }
                }

                return pieces;
            }

            /// <summary>
            /// 詰めないときのメッシュ: 帯ごとの区間を、そのまま (UV = 位置) 四角形にする。
            /// 帯の高さは「描く画素数 + 四角形 1 つあたりの手間」が一番小さくなるものを選ぶ (1 枚の四角形も候補)。
            /// </summary>
            public static int[] MeshRects(Color32[][] work, int w, int h)
            {
                // 四角形 1 つのコスト (頂点 4 つの処理と、容量 約 172 B) を、描く画素数に換算した目安。
                // 小さくすると四角形が増えて容量が増える
                const int quadCost = 320;
                const int maxQuads = 64;
                long bestCost = (long)w * h + quadCost;
                List<(int x0, int y0, int w, int h)> best = null;
                foreach (int band in new[] { 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 })
                {
                    if (band >= h) break;
                    var sp = Spans(work, w, h, band, Math.Max(2, quadCost / band));
                    if (sp.Count == 0 || sp.Count > maxQuads) continue;
                    long cost = sp.Sum(p => (long)p.w * p.h) + (long)quadCost * sp.Count;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = sp;
                    }
                }

                if (best == null) return FullRect(w, h);
                var r = new int[best.Count * Stride];
                for (int i = 0; i < best.Count; i++)
                {
                    int o = i * Stride;
                    r[o] = r[o + 4] = best[i].x0;
                    r[o + 1] = r[o + 5] = best[i].y0;
                    r[o + 2] = best[i].w;
                    r[o + 3] = best[i].h;
                }

                return r;
            }

            public static int[] FullRect(int w, int h) => new[] { 0, 0, w, h, 0, 0, 0 };

            /// <summary>のりしろ 2px を足して圧縮のブロックの倍数にそろえた、アトラスの棚の高さ。帯の高さはこれ − 2。</summary>
            public static int CellSize(int requestedBlock, int formatBlock)
            {
                int b = Math.Max(1, formatBlock);
                return Math.Max(b, (requestedBlock + 2 + b - 1) / b * b);
            }

            /// <summary>区間の番号 (のりしろ込み)。使わない場所は -1。</summary>
            public int PieceAt(int ax, int ay) => _back[ay * atlasWidth + ax];

            /// <param name="bitsPerPixel">インデックスの形式の 1 画素あたりのビット数 (使い回すと得かの判断に使う)。</param>
            /// <param name="tolerance">使い回すブロックの許容誤差 (0〜0.1。画素ごとの各チャンネルの差の上限)。</param>
            /// <param name="mirrorSide">線対称の対称線がある辺 (0 = なし、1 = 右、2 = 上、3 = 左、4 = 下)。帯・使い回すブロックをその辺から並べ、対称線をブロックの境目にする。</param>
            /// <param name="coarseAt">単純な所か (作業用の画像の範囲 x, y, 幅, 高さ)。null なら全部細かい形式。</param>
            /// <param name="coarseBlock">大きなブロックの形式のブロックの一辺。</param>
            /// <param name="coarseBpp">大きなブロックの形式の 1 画素あたりのビット数。</param>
            public static DiceLayout Create(Color32[][] work, int w, int h, int requestedBlock, int formatBlock, bool reuse, float bitsPerPixel,
                float tolerance = 0f, int mirrorSide = 0, Func<int, int, int, int, bool> coarseAt = null, int coarseBlock = 0, float coarseBpp = 0f)
            {
                int fb = Math.Max(1, formatBlock);
                int cell = CellSize(requestedBlock, fb);
                int block = cell - 2;
                if (coarseBlock <= 0) coarseAt = null;
                int fbc = Math.Max(1, coarseBlock);
                int cellC = coarseAt != null ? CellSize(block, fbc) : cell;
                var spans = Spans(work, w, h, block, block, mirrorSide == 2);
                // 使い回すブロックの位置: 線対称なら対称線から一定の間隔 (対称線がブロックの境目になる)、それ以外は区間の左端から
                if (spans.Count == 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));

                // ---- 使い回すブロックを探す
                // dups: (x0, y0, 元のブロックの番号, 向き)。uniq: 元にできるブロック (x0, y0)
                var dups = new List<(int x0, int y0, int src, int t)>();
                var uniq = new List<(int x0, int y0)>();
                var isDup = new HashSet<(int, int)>();
                int B = block, E = B + 2;
                // 使い回すと得か: 消えるアトラスの画素 > 四角形 2 つ (使い回す側 + 区間が 2 つに分かれる分) + のりしろ 2 列
                bool worth = reuse && block * cell * bitsPerPixel / 8f > 2 * SpriteQuadBytes + 2 * cell * bitsPerPixel / 8f;
                if (worth)
                {
                    float tolv = Mathf.Clamp(tolerance, 0f, 0.1f) * 255f;
                    Color32 Px(int k, int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? default : work[k][y * w + x];

                    // 周り 1px を含むブロックの、色違いごとの平均 (向きによらない。候補を絞る)
                    float[] Mean(int x0, int y0)
                    {
                        var m = new float[work.Length * 4];
                        for (int k = 0; k < work.Length; k++)
                        {
                            for (int j = -1; j <= B; j++)
                                for (int i = -1; i <= B; i++)
                                {
                                    var c = Px(k, x0 + i, y0 + j);
                                    m[k * 4] += c.r;
                                    m[k * 4 + 1] += c.g;
                                    m[k * 4 + 2] += c.b;
                                    m[k * 4 + 3] += c.a;
                                }

                            for (int c = 0; c < 4; c++) m[k * 4 + c] /= E * E;
                        }

                        return m;
                    }

                    bool Same(int dx, int dy, int sx, int sy, int t)
                    {
                        // 使い回す側の (i, j) = 元のブロックの Xf(t, i, j)。全色違い・周り 1px も含めて、各チャンネルの差が許容誤差以内
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                            {
                                Xf(t, B, i, j, out int si, out int sj);
                                for (int k = 0; k < work.Length; k++)
                                {
                                    var a = Px(k, dx + i, dy + j);
                                    var b = Px(k, sx + si, sy + sj);
                                    if (a.a == 0 && b.a == 0) continue;
                                    if (Math.Abs(a.r - b.r) > tolv || Math.Abs(a.g - b.g) > tolv ||
                                        Math.Abs(a.b - b.b) > tolv || Math.Abs(a.a - b.a) > tolv) return false;
                                }
                            }

                        return true;
                    }

                    var uniqMean = new List<float[]>();
                    // 対称線のある側から並べる (線対称のとき、対称線がブロックの境目になる)
                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        var xs = new List<int>();
                        if (mirrorSide == 1)
                        {
                            for (int bx0 = w - B; bx0 >= sp.x0; bx0 -= B)
                                if (bx0 + B <= sp.x0 + sp.w) xs.Add(bx0);
                            xs.Reverse();
                        }
                        else if (mirrorSide == 3)
                        {
                            for (int bx0 = 0; bx0 + B <= sp.x0 + sp.w; bx0 += B)
                                if (bx0 >= sp.x0) xs.Add(bx0);
                        }
                        else
                            for (int bx0 = sp.x0; bx0 + B <= sp.x0 + sp.w; bx0 += B)
                                xs.Add(bx0);

                        foreach (int bx in xs)
                        {
                            var mean = Mean(bx, sp.y0);
                            int found = -1, ft = 0;
                            for (int ci = 0; ci < uniq.Count && found < 0; ci++)
                            {
                                var um = uniqMean[ci];
                                bool near = true;
                                for (int c = 0; c < mean.Length && near; c++) near = Math.Abs(mean[c] - um[c]) <= tolv;
                                if (!near) continue;
                                for (int t = 0; t < 8 && found < 0; t++)
                                    if (Same(bx, sp.y0, uniq[ci].x0, uniq[ci].y0, t))
                                    {
                                        found = ci;
                                        ft = t;
                                    }
                            }

                            if (found >= 0)
                            {
                                dups.Add((bx, sp.y0, found, ft));
                                isDup.Add((bx, sp.y0));
                            }
                            else
                            {
                                uniq.Add((bx, sp.y0));
                                uniqMean.Add(mean);
                            }
                        }
                    }
                }

                // ---- アトラスに入れる区間 (使い回すブロックで区間を分ける)
                var pieces = new List<(int x0, int y0, int w, int h)>();
                foreach (var sp in spans)
                {
                    int start = sp.x0, x = sp.x0;
                    while (x < sp.x0 + sp.w)
                    {
                        if (sp.h == B && isDup.Contains((x, sp.y0)))
                        {
                            if (x > start) pieces.Add((start, sp.y0, x - start, sp.h));
                            x += B;
                            start = x;
                        }
                        else x++;
                    }

                    if (sp.x0 + sp.w > start) pieces.Add((start, sp.y0, sp.x0 + sp.w - start, sp.h));
                }

                // ---- 単純な所は大きなブロックの形式に: 区間を幅 block ごとに判定し、同じ種類が続く所をまとめる。
                // 区間が分かれると四角形とのりしろが増えるので、それより得なときだけ大きなブロックにする
                var coarse = new List<bool>();
                if (coarseAt != null)
                {
                    // 使い回しの元のブロックは 2 つの区間にまたがらないようにする
                    var guard = new HashSet<(int y0, int x0)>();
                    foreach (var dp in dups) guard.Add((uniq[dp.src].y0, uniq[dp.src].x0));
                    var outPieces = new List<(int x0, int y0, int w, int h)>();
                    double bytesF = bitsPerPixel / 8.0, bytesC = coarseBpp / 8.0;
                    foreach (var p in pieces)
                    {
                        var runs = new List<(int x0, int w, bool c)>();
                        for (int x = p.x0; x < p.x0 + p.w; x += B)
                        {
                            int cwid = Math.Min(B, p.x0 + p.w - x);
                            bool c = coarseAt(x, p.y0, cwid, p.h);
                            if (runs.Count > 0 && runs[runs.Count - 1].c == c) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].w + cwid, c);
                            else runs.Add((x, cwid, c));
                        }

                        bool changed = true;
                        while (changed)
                        {
                            changed = false;
                            for (int i = 0; i < runs.Count; i++)
                            {
                                if (!runs[i].c) continue;
                                int splits = (i > 0 ? 1 : 0) + (i < runs.Count - 1 ? 1 : 0);
                                double gain = runs[i].w * cell * bytesF - (runs[i].w + 2) * cellC * bytesC - splits * (SpriteQuadBytes + 2.0 * cell * bytesF);
                                bool cut = false;
                                // 境目が使い回しの元のブロックの中に来るなら分けない
                                foreach (int bx in new[] { runs[i].x0, runs[i].x0 + runs[i].w })
                                    foreach (var g in guard)
                                        if (g.y0 == p.y0 && bx > g.x0 && bx < g.x0 + B) cut = true;
                                if (gain <= 0 || cut)
                                {
                                    runs[i] = (runs[i].x0, runs[i].w, false);
                                    changed = true;
                                }
                            }

                            for (int i = runs.Count - 1; i > 0; i--)
                                if (runs[i].c == runs[i - 1].c)
                                {
                                    runs[i - 1] = (runs[i - 1].x0, runs[i - 1].w + runs[i].w, runs[i].c);
                                    runs.RemoveAt(i);
                                }
                        }

                        foreach (var r in runs)
                        {
                            outPieces.Add((r.x0, p.y0, r.w, p.h));
                            coarse.Add(r.c);
                        }
                    }

                    pieces = outPieces;
                }
                else coarse.AddRange(Enumerable.Repeat(false, pieces.Count));

                // 棚詰め: 棚の高さ = cell (大きなブロックは cellC)。幅は全体の面積から正方形に近くなるように決める
                long area = pieces.Select((p, i) => (long)(p.w + 2) * (coarse[i] ? cellC : cell)).Sum();
                int maxW = pieces.Count > 0 ? pieces.Max(p => p.w + 2) : fb;
                int aw = Math.Max(maxW, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, area)) * 1.05));
                aw = (aw + fb - 1) / fb * fb;
                var rects = new int[(pieces.Count + dups.Count) * Stride];
                int nFine = coarse.Count(c => !c), nCoarse = coarse.Count(c => c);
                int Pack(bool kind, int baseY, int cellH, int align)
                {
                    var order = Enumerable.Range(0, pieces.Count).Where(i => coarse[i] == kind).OrderByDescending(i => pieces[i].w).ToList();
                    var shelfX = new List<int>();
                    foreach (int i in order)
                    {
                        var p = pieces[i];
                        int pw = p.w + 2;
                        int shelf = -1;
                        for (int sIdx = 0; sIdx < shelfX.Count && shelf < 0; sIdx++)
                            if (shelfX[sIdx] + pw <= aw) shelf = sIdx;
                        if (shelf < 0)
                        {
                            shelfX.Add(0);
                            shelf = shelfX.Count - 1;
                        }

                        int ax = shelfX[shelf];
                        // 次の区間の始まりを圧縮のブロックの境目にそろえる
                        shelfX[shelf] = Math.Min(aw, (ax + pw + align - 1) / align * align);
                        if (shelfX[shelf] < ax + pw) shelfX[shelf] = ax + pw;
                        int o = i * Stride;
                        rects[o] = p.x0;
                        rects[o + 1] = p.y0;
                        rects[o + 2] = p.w;
                        rects[o + 3] = p.h;
                        rects[o + 4] = ax + 1;
                        rects[o + 5] = baseY + shelf * cellH + 1;
                    }

                    return shelfX.Count;
                }

                int fineShelves = Pack(false, 0, cell, fb);
                int fineH = fineShelves * cell;
                int coarseShelves = nCoarse > 0 ? Pack(true, fineH, cellC, fbc) : 0;

                // 使い回すブロック: 元のブロックのアトラスでの位置を指す
                for (int d = 0; d < dups.Count; d++)
                {
                    var (sx, sy) = uniq[dups[d].src];
                    int pi = pieces.FindIndex(p => p.y0 == sy && sx >= p.x0 && sx + B <= p.x0 + p.w);
                    int o = (pieces.Count + d) * Stride;
                    rects[o] = dups[d].x0;
                    rects[o + 1] = dups[d].y0;
                    rects[o + 2] = B;
                    rects[o + 3] = B;
                    rects[o + 4] = rects[pi * Stride + 4] + sx - pieces[pi].x0;
                    rects[o + 5] = rects[pi * Stride + 5];
                    rects[o + 6] = dups[d].t | ReuseFlag;
                }

                var lay = new DiceLayout
                {
                    block = block, atlasWidth = aw, atlasHeight = Math.Max(1, fineH + coarseShelves * cellC), workWidth = w, workHeight = h, rects = rects, Reused = dups.Count,
                    splitY = nFine > 0 && nCoarse > 0 ? fineH : 0, coarseOnly = nFine == 0 && nCoarse > 0, CoarseCount = nCoarse,
                };
                lay.Init();
                return lay;
            }

            public static DiceLayout FromData(SvcSetData data)
            {
                if (data == null || !data.IsDiced) return null;
                var d = new DiceLayout
                {
                    block = data.diceBlock, atlasWidth = data.indexWidth, atlasHeight = data.indexHeight,
                    workWidth = data.report.indexRect.width, workHeight = data.report.indexRect.height, rects = data.diceRects,
                    splitY = data.indexSplit,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Init();
                return d;
            }

            void Init()
            {
                _map = new int[workWidth * workHeight];
                _back = new int[atlasWidth * atlasHeight];
                for (int i = 0; i < _map.Length; i++) _map[i] = -1;
                for (int i = 0; i < _back.Length; i++) _back[i] = -1;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    int x0 = rects[o], y0 = rects[o + 1], w = rects[o + 2], h = rects[o + 3];
                    int ax = rects[o + 4], ay = rects[o + 5], t = rects[o + 6] & 7;
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int sx = x, sy = y;
                            if (t != 0) Xf(t, w, x, y, out sx, out sy);
                            _map[(y0 + y) * workWidth + x0 + x] = (ay + sy) * atlasWidth + ax + sx;
                        }

                    if ((rects[o + 6] & ReuseFlag) != 0) continue; // 使い回し: アトラスの場所は元のブロックのもの
                    // のりしろも含めて、どの区間のものか
                    for (int y = -1; y <= h; y++)
                        for (int x = -1; x <= w; x++)
                        {
                            int px = ax + x, py = ay + y;
                            if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight) continue;
                            _back[py * atlasWidth + px] = r;
                        }
                }
            }

            /// <summary>作業用の画像の画素 → アトラスの画素 (-1 = 描かない)。</summary>
            public int WorkToAtlas(int x, int y) => _map[y * workWidth + x];

            /// <summary>アトラスの画素 → 作業用の画像の座標 (のりしろはとなりの画素。使わない場所は遠くの座標)。</summary>
            public void AtlasToWork(int ax, int ay, out int x, out int y)
            {
                int r = _back[ay * atlasWidth + ax];
                if (r < 0)
                {
                    x = y = -1000000;
                    return;
                }

                // のりしろが作業用の画像の外に出るときは端の画素にする (詰めないときのテクスチャの Clamp と同じ。
                // 線対称の対称線の側では、これがちょうど反転側の画素になる)
                int o = r * Stride;
                x = Math.Min(Math.Max(rects[o] + ax - rects[o + 4], 0), workWidth - 1);
                y = Math.Min(Math.Max(rects[o + 1] + ay - rects[o + 5], 0), workHeight - 1);
            }

            public Color32[][] ToAtlas(Color32[][] work, int w, int h)
            {
                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    res[k] = new Color32[atlasWidth * atlasHeight];
                    for (int ay = 0; ay < atlasHeight; ay++)
                        for (int ax = 0; ax < atlasWidth; ax++)
                        {
                            AtlasToWork(ax, ay, out int x, out int y);
                            if (x < 0 || y < 0 || x >= w || y >= h) continue;
                            res[k][ay * atlasWidth + ax] = work[k][y * w + x];
                        }
                }

                return res;
            }

            public void WriteTo(SvcSetData data)
            {
                data.diceBlock = block;
                data.diceRects = rects;
                data.indexSplit = splitY;
            }
        }
    }
}
