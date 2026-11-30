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
        public const string BuilderVersion = "0.22.0";

        /// <summary>線対称の自動利用で、一致度がこれ未満の向きは対称とみなさない。</summary>
        public const float MinMirrorScore = 0.5f;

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
                        foreach (bool vert in new[] { true, false })
                        {
                            var m = MirrorDetector.DetectAxis(src, cwW, chW, vert);
                            string where = vert ? SVCLoc.T($"縦 x = {m.Line + crop.x:0.#}", $"vertical x = {m.Line + crop.x:0.#}")
                                : SVCLoc.T($"横 y = {m.Line + crop.y:0.#}", $"horizontal y = {m.Line + crop.y:0.#}");
                            if (m.score < MinMirrorScore)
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
                    }

                    // 色違いごとのブロック: 作業用の画像で「その色違いだけ絵が違う」画素を探す
                    bool[][] variantDiff = null;
                    if (!plain && K >= 2 && K <= DiceLayout.MaxVariantBlocks &&
                        settings.meshType != SVCMeshType.FullRect && settings.diceBlockSize >= 0)
                    {
                        Progress(SVCLoc.T("色違いごとに違う所を検出中", "Detecting per-variant blocks"), 0.03f);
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
                        if (!BuildCache.TryGet(vkey, out variantDiff))
                        {
                            variantDiff = DifferenceDetector.Detect(wxf, cwW, chW, K, wop, settings.differenceThreshold,
                                settings.differenceMinPixels, settings.differenceDilate, settings.seed, settings.useGpu);
                            BuildCache.Put(vkey, variantDiff, (long)K * wn);
                        }
                    }

                    ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, fixX, fixY, variantDiff, out gridNote);
                    if (mirrorNote != null && gridNote != null) mirrorNote += SVCLoc.T("。", ". ") + gridNote;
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
                        for (int oy = 0; oy < H0; oy++)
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

                float[] care = null;
                if (dice != null && dice.HasMasks)
                {
                    // 色違いごとのブロック: その区間を描かない色違いの画素は気にしなくてよい
                    care = new float[N * K];
                    for (int p = 0; p < N; p++)
                    {
                        int m = dice.MaskOf(piece[p]);
                        for (int k = 0; k < K; k++) care[p * K + k] = DiceLayout.InMask(m, k) ? 1f : 0f;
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
                float[] gw = null;
                // 色違いごとのブロック: 描かない色違いは学習から除く
                if (dice != null && dice.HasMasks)
                {
                    gw ??= Enumerable.Repeat(1f, N * K).ToArray();
                    for (int p = 0; p < N; p++)
                    {
                        float sum = 0;
                        for (int k = 0; k < K; k++)
                        {
                            gw[p * K + k] *= care[p * K + k];
                            sum += gw[p * K + k];
                        }

                        if (sum == 0)
                            for (int k = 0; k < K; k++) gw[p * K + k] = 1e-3f;
                    }
                }

                var ifmt = bi != null ? bi.data.indexBlock : settings.indexBlock;
                Color32[] CompressIdx(Color32[] px, out string e) => SVCFormats.CompressIndex(px, cw, ch, ifmt, settings.compressionQuality, out e, out _);

                Color32[] indexF, decodedF, paletteF;
                bool usedDecodedF;
                if (bi != null)
                {
                    // 追加の色違い: インデックスはベースのものをそのまま使い、パレットだけ作る
                    indexF = null;
                    decodedF = bi.decoded;
                    usedDecodedF = true;
                    paletteF = AddOnPalettes(bi, X, D, K, cw, ch, settings);
                    Lap("add-on palettes");
                }
                else if (plain)
                {
                    // パレットを使わない: 元画像の色をそのままインデックスとして圧縮する
                    indexF = (Color32[])src[0].Clone();
                    decodedF = CompressIdx(indexF, out _);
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
                        decoded = CompressIdx(index, out err);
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
                    indexF = index;
                    decodedF = decoded;
                    paletteF = palettePx;
                    usedDecodedF = usedDecoded;
                }

                // ---------------------------------------------------------- report (CPU で再構成して PSNR)
                var report = new SpriteVariantReport
                {
                    sourceWidth = W0,
                    sourceHeight = H0,
                    indexRect = indexRect,
                    indexFormat = bi != null ? SVCLoc.T("ベースと共通 ", "shared with base ") + bi.data.indexBlock : settings.indexBlock.ToString(),
                    indexBytes = bi != null ? 0 : SVCFormats.Bytes(settings.indexBlock, cw, ch),
                    paletteBytes = plain ? 0 : (long)G * G * K * 4,
                    decodedIndexUsed = usedDecodedF,
                    baselineFormat = settings.baselineBlock.ToString(),
                    baselineBytesTotal = K0 * SVCFormats.Bytes(settings.baselineBlock, Ws, Hs),
                    alignSourceWidth = alignOx != null ? Ws : 0,
                    alignSourceHeight = alignOx != null ? Hs : 0,
                    alignOffsets = alignOx?.SelectMany((x, i) => new[] { x, alignOy[i] }).ToArray(),
                    mirror = mirrorNote ?? gridNote ?? "",
                    alignment = alignNote ?? "",
                };

                float[][] ourCells = null;
                if (settings.measureQuality)
                {
                    Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.8f);
                    report.measured = true;
                    report.psnr = new float[K0];
                    ourCells = new float[K0][];
                    var cellsOut = ourCells;
                    // 区画は色違いごとの元画像 (位置ズレを補正する前) の範囲を 6 × 6 に分ける (目安と同じ区画で比べる)
                    Quality.Grid GridOf(int k) => new Quality.Grid(alignOx != null ? alignOx[k] : 0, alignOy != null ? alignOy[k] : 0, Ws, Hs);
                    var ctx = new Quality.ReconSource(o2a, cw, ch, decodedF, paletteF, G) { posByVariant = o2aV };
                    System.Threading.Tasks.Parallel.For(0, K0, k =>
                        report.psnr[k] = Quality.PsnrReconstruction(orig[k], W0, H0, ctx, k, GridOf(k), out cellsOut[k]));
                    report.psnrCellMedian = cellsOut.Select(Quality.Median).ToArray();
                }

                Lap("quality");
                if (settings.measureBaseline)
                {
                    report.baselineMeasured = true;
                    report.baselinePsnr = new float[K0];
                    report.diffCellMedian = new float[K0];
                    report.cellsBelowBaseline = new float[K0];
                    var baseFmt = TextureUtil.ToTextureFormat(settings.baselineBlock);
                    for (int k = 0; k < K0; k++)
                    {
                        report.baselinePsnr[k] = BaselinePsnr(sourcePaths[k], rawSrc[k], Ws, Hs, baseFmt, settings.compressionQuality, out long bd, out var baseCells);
                        report.baselineDistTextureBytes += bd;
                        // 区画ごとの差 (このセット − 目安) の中央値・最低
                        if (ourCells != null && ourCells[k] != null && baseCells != null)
                        {
                            var d = ourCells[k].Select((v, i) => i < baseCells.Length ? v - baseCells[i] : float.NaN).ToArray();
                            report.diffCellMedian[k] = Quality.Median(d);
                            var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                            report.cellsBelowBaseline[k] = valid.Length > 0 ? valid.Count(v => v < 0) / (float)valid.Length : float.NaN;
                        }
                        else report.diffCellMedian[k] = report.cellsBelowBaseline[k] = float.NaN;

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
                    indexBlock = ifmt,
                    compressionQuality = settings.compressionQuality,
                    sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                    sourcePaths = sourcePaths.ToArray(),
                    settings = settings,
                    report = report,
                    builderVersion = BuilderVersion,
                    indexOutline = outlineAlpha != null ? TextureUtil.GenerateOutline(outlineAlpha, cwW, chW) : null,
                    palettePng = plain ? null : TextureUtil.EncodePng(paletteF, G, G * K),
                    plain = plain,
                };

                dice?.WriteTo(data);
                data.meshRects = meshRects;
                if (bi == null)
                {
                    // インデックスは .svcset の中に入れる: 圧縮前の画像と、品質を測ったのと同じ圧縮済みデータ
                    var indexTex = indexF;
                    data.indexPng = TextureUtil.EncodePng(indexTex, cw, ch);
                    SVCFormats.CompressIndex(indexTex, cw, ch, ifmt, settings.compressionQuality, out _, out data.indexAstc);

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
                        int m = data.diceMasks != null && r < data.diceMasks.Length ? data.diceMasks[r] : 0;
                        if ((t & DiceLayout.MagFlag) != 0) magnified += a;
                        if (m != 0 && (m & (m - 1)) == 0)
                        {
                            alt += a;
                            report.variantBlocks++;
                            continue;
                        }

                        baseArea += a;
                        if ((t & DiceLayout.ScaleMask) != 0) shrunk += a;
                        if ((t & DiceLayout.ReuseFlag) != 0) reused += a;
                    }

                    report.shrunkAreaRatio = baseArea > 0 ? (float)(shrunk / baseArea) : 0;
                    report.magnifiedAreaRatio = baseArea > 0 ? (float)(magnified / baseArea) : 0;
                    report.reusedAreaRatio = baseArea > 0 ? (float)(reused / baseArea) : 0;
                    report.variantBlockAreaRatio = baseArea > 0 ? (float)(alt / baseArea) : 0;
                }

                // 配布時の大きさ (画像): 実際にゲームに入る生データを Deflate で圧縮した大きさ
                report.distTextureBytes = TextureUtil.DeflatedSize(data.indexAstc)
                                          + (plain ? 0 : TextureUtil.DeflatedSize(paletteF));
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
                if (d.diceMasks != null)
                    throw new InvalidOperationException(SVCLoc.T("「色違いごとのブロックを持つ」で作ったセットはベースにできません", "A set built with \"Per-variant blocks\" can't be used as a base"));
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
                var dec = SVCFormats.CompressIndex(px, iw, ih, d.indexBlock, d.compressionQuality, out string err, out _);
                if (dec == null) throw new InvalidOperationException(d.indexBlock + ": " + err);
                var pal = d.palettePng != null ? TextureUtil.DecodePng(d.palettePng, out _, out _) : null;
                return new BaseIndex { guid = guid, path = path, data = d, decoded = dec, palette = pal, baseVariants = pal != null ? pal.Length / Math.Max(1, d.gridSize * d.gridSize) : 0 };
            }

            throw new InvalidOperationException(SVCLoc.T("ベースのセットのたどりが深すぎます", "Base set chain is too deep"));
        }

        /// <summary>
        /// 追加の色違いのパレットを作る。インデックスは固定なので、色違いごとに最小二乗でパレットを解くだけ。
        /// </summary>
        static Color32[] AddOnPalettes(BaseIndex bi, float[] X, int D, int K, int cw, int ch, SpriteVariantBuildSettings settings)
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

            return Solve(null);
        }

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
                r.spriteBytes = SpriteBaseBytes + (long)SpriteVertexBytes * DicedSprite.VertexCount(d)
                                + (bonesN > 0 ? (long)32 * DicedSprite.VertexCount(d) + 120L * bonesN : 0);
                r.physicsShapeBytes = PhysicsShapeSize(d.physicsShapeCounts);
            }

            int textures = (d.IsAddOn ? 0 : 1) + (d.plain ? 0 : 1);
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
            sb.Append(SVCLoc.T("容量: ", "Size: ")).Append($"{r.TotalBytes:N0} B (index {r.indexBytes:N0} + palette {r.paletteBytes:N0} + other {r.otherBytes:N0} [materials {r.materialBytes:N0}, set {r.setBytes:N0}, sprites {r.spriteBytes:N0}, physics {r.physicsShapeBytes:N0}, texture headers {r.textureHeaderBytes:N0}])");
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
        static readonly Dictionary<string, (float psnr, long deflated, float[] cells)> s_baselineCache = new Dictionary<string, (float psnr, long deflated, float[] cells)>();

        /// <param name="deflated">圧縮後の生データを Deflate で圧縮した大きさ (配布時の目安)。</param>
        static float BaselinePsnr(string sourcePath, Color32[] px, int w, int h, TextureFormat fmt, int quality, out long deflated, out float[] cells)
        {
            string key = $"{AssetDatabase.GetAssetDependencyHash(sourcePath)}|{fmt}|{quality}";
            if (s_baselineCache.TryGetValue(key, out var hit))
            {
                deflated = hit.deflated;
                cells = hit.cells;
                return hit.psnr;
            }

            var b = TextureUtil.CompressAndDecode(px, w, h, fmt, quality, out string err, out byte[] raw);
            if (b == null)
            {
                Debug.LogWarning("[SpriteVariantCompressor] baseline: " + err);
                deflated = 0;
                cells = null;
                return float.NaN;
            }

            float v = Quality.PsnrStraight(px, b, new Quality.Grid(0, 0, w, h), out cells);
            deflated = TextureUtil.DeflatedSize(raw);
            if (s_baselineCache.Count > 4096) s_baselineCache.Clear();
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

        /// <summary>タイルの優先度: 違う画素の割合を 5% 刻みで比べる (同じ刻みなら明るさの差で比べる)</summary>
        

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

        /// <summary>
        /// インデックスの並べ方を決める: 詰めない (画像はそのまま、メッシュだけ区間ごと) か、帯の高さいくつで詰めるか。
        /// 自動なら「インデックスの容量 + Sprite の容量 + 描く画素数 × 0.5 B」が一番小さいもの。
        /// </summary>
        /// <param name="fixX">縦の対称線 (画素 x の相手 = fixX − x。-1 = なし)。対称線の手前の格子と、それを反転した向こう側の格子でブロックを並べる候補を作る。</param>
        /// <param name="fixY">横の対称線。</param>
        /// <summary>線対称で象限ごとに反転して共有する並びを、ほかの並びより優先する容量の幅 (割合)。</summary>
        const double StrictMirrorBias = 0.01;

        static void ChooseLayout(Color32[][] work, int w, int h, SpriteVariantBuildSettings settings, System.Text.StringBuilder log,
            out DiceLayout dice, out int[] meshRects, int fixX, int fixY, bool[][] variantDiff, out string gridNote)
        {
            dice = null;
            meshRects = null;
            gridNote = null;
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

            // 単純な所を縮小して記録する (描くときにバイリニアで引き伸ばす)。補間しない (Point) ときは使わない
            bool shrink = settings.shrinkSimpleAreas && settings.filterMode != FilterMode.Point;
            bool mirror = fixX >= 0 || fixY >= 0;

            double best = double.MaxValue;
            var notes = new List<string>();
            // 色違いごとのブロックを持つなら、詰める (詰めないと色違いごとのブロックを作れない)
            bool needDice = (variantDiff != null && variantDiff.Any(m => m.Any(v => v))) ||
                            (settings.magnifyComplexAreas && settings.filterMode != FilterMode.Point);
            if (settings.diceBlockSize < 0 || (settings.diceBlockSize == 0 && !needDice))
            {
                var m = DiceLayout.MeshRects(work, w, h);
                best = Cost(SVCFormats.Bytes(fmt, w, h), m.Length / DiceLayout.Stride, Area(m));
                meshRects = m;
                notes.Add($"none {best:F0}");
            }

            var blocks = settings.diceBlockSize > 0 ? new[] { settings.diceBlockSize }
                : settings.diceBlockSize == 0 ? SpriteVariantBuildSettings.DiceBlockChoices : Array.Empty<int>();
            if (blocks.Length == 0)
            {
                log.AppendLine($"  layout: not packed (cost {string.Join(", ", notes)})");
                return;
            }

            var pm = DiceLayout.Premultiplied(work, w, h);
            var any = DiceLayout.Occupancy(work, w, h);
            int fb = SVCFormats.Block(fmt);
            bool usedMirror = false, usedStrict = false;
            foreach (int b in blocks)
            {
                if (b >= h && settings.diceBlockSize == 0) continue;
                int B = DiceLayout.CellSize(b, fb) - 2;
                // ブロックの境目の位置: だいたいの容量で総当たりし、一番良いもの (線対称なら対称線に合わせたものと、合わせないもの) を実際に作って比べる
                var offs = new List<(int gx, int gy, bool mir)>();
                int Bc = DiceLayout.CellSize(b, fb) - 2;
                // 見積もりは大まかなので、上位いくつか (探索品質に応じて 1〜3) と、探さないときの位置も実際に作って比べる
                int real = settings.gridSearch > 0 ? 1 + (int)Math.Round(settings.gridSearch * 2) : 1;
                void AddTop(List<(int gx, int gy, double cost)> rank, bool mir)
                {
                    foreach (var r in rank.Take(real))
                        if (!offs.Any(o => o.gx == r.gx && o.gy == r.gy && o.mir == mir))
                            offs.Add((r.gx, r.gy, mir));
                }

                if (mirror && settings.reuseBlocks)
                {
                    AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, true, settings.reuseTolerance, fixX, fixY, settings.gridSearch, shrink), true);
                    if (settings.gridSearch > 0) AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, true, settings.reuseTolerance, fixX, fixY, 0f, shrink), true);
                }

                AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, settings.reuseBlocks, settings.reuseTolerance, -1, -1, settings.gridSearch, shrink), false);
                if (settings.gridSearch > 0 && !offs.Any(o => o.gx == 0 && o.gy == 0 && !o.mir)) offs.Add((0, 0, false));
                DiceLayout bestHere = null;
                double bestHereCost = double.MaxValue;
                bool bestHereMir = false, bestHereStrict = false;
                var p = new DiceLayout.Params
                {
                    requestedBlock = b, formatBlock = fb, bitsPerPixel = bpp, share = settings.reuseBlocks, tolerance = settings.reuseTolerance,
                    shareSevere = settings.reuseSevereRatio, shrinkSevere = settings.shrinkSevereRatio, shrinkMaxStep = settings.shrinkMaxStep,
                    magnifyThreshold = settings.magnifyComplexAreas && settings.filterMode != FilterMode.Point ? settings.magnifyThreshold : -1f,
                    variantDiff = variantDiff, pm = pm,
                };
                foreach (var (gx, gy, mir, strict) in offs.SelectMany(o => o.mir ? new[] { (o.gx, o.gy, true, true), (o.gx, o.gy, true, false) } : new[] { (o.gx, o.gy, false, false) }))
                {
                    p.gridX = gx;
                    p.gridY = gy;
                    p.mirrorStrict = strict;
                    // 対称線に合わせた並びでは、対称な位置のブロックを先に共有の候補にする
                    p.mirrorX = mir ? fixX : -1;
                    p.mirrorY = mir ? fixY : -1;
                    p.shrinkTolerance = shrink ? settings.shrinkTolerance : -1f;
                    var d = DiceLayout.Create(work, w, h, p);
                    double c = Cost(SVCFormats.Bytes(fmt, d.atlasWidth, d.atlasHeight), d.Count, Area(d.rects));
                    notes.Add($"{d.block}@{gx},{gy}{(mir ? strict ? "M" : "m" : "")}{(d.Shrunk > 0 ? $"+{d.Shrunk}s" : "")}{(d.Magnified > 0 ? $"+{d.Magnified}x" : "")}{(d.Reused > 0 ? $"+{d.Reused}r" : "")} {c:F0}");
                    // 象限ごとに反転して共有する並び (線対称) は、容量が 1 % 以内なら優先する (構造が単純で、色違いを足しても崩れにくい)
                    double cmp = strict ? c * (1 - StrictMirrorBias) : c;
                    if (cmp < bestHereCost)
                    {
                        bestHereCost = cmp;
                        bestHere = d;
                        bestHereMir = mir;
                        bestHereStrict = strict;
                    }
                }

                // 縮小したものと、しないもの (棚の余りで得にならないことがある) を比べる
                if (shrink && bestHere.Shrunk > 0)
                {
                    p.gridX = bestHere.gridX;
                    p.gridY = bestHere.gridY;
                    p.mirrorX = bestHereMir ? fixX : -1;
                    p.mirrorY = bestHereMir ? fixY : -1;
                    p.mirrorStrict = bestHereStrict;
                    p.shrinkTolerance = -1f;
                    var d = DiceLayout.Create(work, w, h, p);
                    double c = Cost(SVCFormats.Bytes(fmt, d.atlasWidth, d.atlasHeight), d.Count, Area(d.rects));
                    notes.Add($"{d.block}@{d.gridX},{d.gridY} noshrink {c:F0}");
                    if (c < bestHereCost)
                    {
                        bestHereCost = c;
                        bestHere = d;
                    }
                }

                if (bestHereCost < best || (settings.diceBlockSize > 0 && dice == null))
                {
                    best = bestHereCost;
                    dice = bestHere;
                    meshRects = null;
                    usedMirror = bestHereMir;
                    usedStrict = bestHereStrict;
                }
            }

            if (dice != null)
            {
                gridNote = SVCLoc.T($"ブロックの境目 x ≡ {dice.gridX}, y ≡ {dice.gridY} (一辺 {dice.block} px)", $"block grid x ≡ {dice.gridX}, y ≡ {dice.gridY} ({dice.block} px)");
                if (mirror)
                    gridNote += usedMirror ? usedStrict ? SVCLoc.T("、対称線に合わせ、ほかの側は最初の側を反転して共有", ", aligned to the mirror line; the other sides share flipped blocks of the first side")
                        : SVCLoc.T("、対称線に合わせた", ", aligned to the mirror line")
                        : SVCLoc.T("、対称線に合わせても得にならないため総当たりの位置", ", the searched position (aligning to the mirror line didn't pay off)");
            }

            log.AppendLine($"  layout: {(dice != null ? $"diced {dice.block}px grid {dice.gridX},{dice.gridY}, {dice.Count} quads ({dice.Reused} shared, {dice.Shrunk} shrunk, {dice.VariantBlockCount} variant blocks) -> {dice.atlasWidth}x{dice.atlasHeight}" : "not packed")} (cost {string.Join(", ", notes)})");
        }

        /// <summary>
        /// インデックスのダイシング: 作業用の画像を高さ block の帯に分け、帯ごとに不透明な列の範囲 (区間) を画素単位で取り出す
        /// (block 未満のすき間はつなげる)。区間を上下左右 1px ののりしろ付きで 1 枚のアトラスに棚詰めする。
        /// 描くときは区間ごとに 1 つの四角形で元の位置に置く (頂点は区間 1 つに 4 つ)。
        /// 帯の高さ + のりしろ 2 は圧縮のブロックの倍数にそろえる。
        /// 「同じブロックを共有する」なら、区間の中の block × block のブロック (境目は全体で共通の格子) のうち、周り 1px も含めて
        /// 全色違いで同じ絵 (反転・90° 回転を含む) が前にあれば、アトラスに入れずにそのブロックを指す四角形にする
        /// (横に続く共有は、元も横に続いていれば 1 つの四角形にまとめる)。
        /// 区間の組は (x0, y0, w, h, ax, ay, t): 作業用の画像での位置と大きさ、アトラスでの位置 (区間の左下にあたる所)、
        /// 向き t (0 = そのまま。bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数。bit 3 = 共有、bit 4-9 = 縮小率)。
        /// </summary>
        internal sealed class DiceLayout
        {
            public const int Stride = 7;
            /// <summary>向き t に立てる「共有 (アトラスの場所を持たない)」の印。向きは t &amp; 7。</summary>
            public const int ReuseFlag = 8;
            public int block, atlasWidth, atlasHeight, workWidth, workHeight;
            public int[] rects;
            /// <summary>
            /// 区間ごとの描く色違い (ビット。0 = 全部)。null なら全部の区間が全部の色違い。色違いごとのブロックを作ったときだけ。
            /// </summary>
            public int[] masks;
            public int variantCount;
            public const int MaxVariantBlocks = 20; // UV の整数部に色違いのビットを入れる (u・v に 10 ビットずつ)
            public bool HasMasks => masks != null;
            /// <summary>色違いごとのブロックの数。</summary>
            public int VariantBlockCount => masks == null ? 0 : masks.Count(m => m != 0 && (m & (m - 1)) == 0);
            public int MaskOf(int r) => masks == null || r < 0 || r >= masks.Length ? 0 : masks[r];
            public static bool InMask(int mask, int k) => mask == 0 || ((mask >> k) & 1) != 0;

            /// <summary>縮小して記録した区間の数。</summary>
            public int Shrunk { get; private set; }
            public int Magnified { get; private set; }

            /// <summary>
            /// 区間 r の縮小率 (横, 縦。1, 2, 4, 8, 16)。向き t の bit 4-6 / 7-9 に log2 で入れる。
            /// t の bit 0-2 = 向き、bit 3 = 共有 (ReuseFlag)。
            /// </summary>
            public static int ScaleX(int t) => 1 << ((t >> 4) & 7);
            public static int ScaleY(int t) => 1 << ((t >> 7) & 7);
            public const int ScaleMask = 0x3F0;
            /// <summary>拡大記録 (縦横 2 倍。画素 1 つを 2 × 2 テクセルにする)。</summary>
            public const int MagFlag = 0x400;
            static int Mag(int t) => (t & MagFlag) != 0 ? 2 : 1;
            static int Log2(int v)
            {
                int r = 0;
                while ((1 << (r + 1)) <= v) r++;
                return r;
            }

            public static int ScaleBits(int sx, int sy) => (Log2(sx) << 4) | (Log2(sy) << 7);
            /// <summary>縮小率の候補 (横・縦とも)。</summary>
            public static readonly int[] ScaleChoices = { 1, 2, 4, 8, 16 };

            public int Count => rects.Length / Stride;
            public int Reused { get; private set; }
            /// <summary>ブロックの境目の位置 (境目 ≡ gridX, gridY (mod block))。</summary>
            public int gridX, gridY;
            int[] _map; // 作業用の画像の画素 → アトラスの画素 (-1 = なし)
            int[] _rectOf; // 作業用の画像の画素 → 区間の番号 (-1 = なし)
            int[] _back; // アトラスの画素 → 区間番号 (-1 = なし)

            /// <summary>
            /// 向き t の四角形 (幅 W, 高さ H) の画素 (i, j) が、元の四角形のどの画素か。周り 1px (−1, W) も同じ式で扱える。
            /// 向き: bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数。90° 回転 (t が奇数) は正方形 (W = H) のときだけ。
            /// </summary>
            public static void Xf(int t, int W, int H, int i, int j, out int si, out int sj)
            {
                switch (t & 7)
                {
                    case 0: si = i; sj = j; return;
                    case 2: si = W - 1 - i; sj = H - 1 - j; return;          // 180°
                    case 4: si = W - 1 - i; sj = j; return;                  // 左右反転
                    case 6: si = i; sj = H - 1 - j; return;                  // 上下反転
                }

                if ((t & 4) != 0) i = W - 1 - i;
                for (int r = 0; r < (t & 3); r++)
                {
                    int ni = W - 1 - j;
                    j = i;
                    i = ni;
                }

                si = i;
                sj = j;
            }

            public static void Xf(int t, int B, int i, int j, out int si, out int sj) => Xf(t, B, B, i, j, out si, out sj);

            /// <summary>Xf の連続座標版 (四角形の角の UV 用)。</summary>
            public static Vector2 XfC(int t, float W, float H, float u, float v)
            {
                switch (t & 7)
                {
                    case 0: return new Vector2(u, v);
                    case 2: return new Vector2(W - u, H - v);
                    case 4: return new Vector2(W - u, v);
                    case 6: return new Vector2(u, H - v);
                }

                if ((t & 4) != 0) u = W - u;
                for (int r = 0; r < (t & 3); r++)
                {
                    float nu = W - v;
                    v = u;
                    u = nu;
                }

                return new Vector2(u, v);
            }

            /// <summary>向きの合成: 画素を向き first で写し、さらに向き then で写したものと同じ向き (Xf(t) = Xf(then) ∘ Xf(first))。</summary>
            public static int Compose(int first, int then)
            {
                for (int t = 0; t < 8; t++)
                {
                    bool same = true;
                    for (int j = 0; j < 3 && same; j++)
                        for (int i = 0; i < 3 && same; i++)
                        {
                            Xf(first, 3, i, j, out int a, out int b);
                            Xf(then, 3, a, b, out int c, out int d);
                            Xf(t, 3, i, j, out int e, out int f);
                            same = c == e && d == f;
                        }

                    if (same) return t;
                }

                return 0;
            }

            /// <summary>区間 r の中の点 (作業用の画像の連続座標) のアトラスでの位置。</summary>
            public static Vector2 AtlasPoint(int[] rects, int r, float x, float y)
            {
                int o = r * Stride;
                float u = x - rects[o], v = y - rects[o + 1];
                int tt = rects[o + 6];
                int t = tt & 7;
                if ((tt & ScaleMask) != 0) return new Vector2(rects[o + 4] + u / ScaleX(tt), rects[o + 5] + v / ScaleY(tt)); // 縮小 (向きは 0)
                if ((tt & MagFlag) != 0) return new Vector2(rects[o + 4] + u * 2, rects[o + 5] + v * 2); // 拡大 (向きは 0)
                var p = t == 0 ? new Vector2(u, v) : XfC(t, rects[o + 2], rects[o + 3], u, v);
                return p + new Vector2(rects[o + 4], rects[o + 5]);
            }

            /// <summary>どれかの色違いで不透明な画素。</summary>
            public static bool[] Occupancy(Color32[][] work, int w, int h)
            {
                var any = new bool[w * h];
                for (int i = 0; i < w * h; i++)
                    foreach (var s in work)
                        if (s[i].a > 0)
                        {
                            any[i] = true;
                            break;
                        }

                return any;
            }

            /// <summary>列ごとの、不透明な画素の数の累積 (列 x の行 0..y-1 = pre[x * (h + 1) + y])。</summary>
            public static int[] ColumnPrefix(bool[] any, int w, int h)
            {
                var pre = new int[w * (h + 1)];
                for (int x = 0; x < w; x++)
                {
                    int o = x * (h + 1);
                    for (int y = 0; y < h; y++) pre[o + y + 1] = pre[o + y] + (any[y * w + x] ? 1 : 0);
                }

                return pre;
            }

            /// <summary>対称線 (画素 i の相手 = A − i) の手前の終わりと、向こう側の始まり (画素の中央を通るなら、その 1 画素が間に残る)。</summary>
            public static void MirrorSides(int A, out int lowEnd, out int highStart)
            {
                lowEnd = (A + 1) >> 1;
                highStart = A + 1 - lowEnd;
            }

            /// <summary>
            /// 帯の境目 (y ≡ offset (mod band)) で分けた帯 (y0, 高さ) の一覧。mirrorSum が 0 以上なら、対称線の向こう側は
            /// 手前の格子を反転した格子にする (向こう側の帯が手前の帯をちょうど反転したものになる)。
            /// </summary>
            public static List<(int y0, int bh)> Bands(int h, int band, int offset, int mirrorSum = -1)
            {
                if (mirrorSum >= 0)
                {
                    MirrorSides(mirrorSum, out int lowEnd, out int highStart);
                    var bounds = new SortedSet<int> { 0, h };
                    int off = Mod(offset, band), offR = Mod(mirrorSum + 1 - offset, band);
                    for (int y = off; y < h; y += band)
                        if (y > 0 && y <= lowEnd) bounds.Add(y);
                    for (int y = offR; y < h; y += band)
                        if (y > 0 && y >= highStart) bounds.Add(y);
                    if (lowEnd > 0 && lowEnd < h) bounds.Add(lowEnd);
                    if (highStart > 0 && highStart < h) bounds.Add(highStart);
                    var list = new List<(int y0, int bh)>();
                    int prev = -1;
                    foreach (int y in bounds)
                    {
                        if (prev >= 0)
                            for (int y0 = prev; y0 < y; y0 += band)
                                list.Add((y0, Math.Min(band, y - y0)));
                        prev = y;
                    }

                    return list;
                }

                var bands = new List<(int y0, int bh)>();
                int start = ((offset % band) + band) % band;
                if (start > 0) bands.Add((0, Math.Min(start, h)));
                for (int y0 = start; y0 < h; y0 += band) bands.Add((y0, Math.Min(band, h - y0)));
                return bands;
            }

            /// <summary>帯 (y0, 高さ bh) の区間 (不透明な列の範囲を 1px 広げ、すき間が joinGap 未満ならつなげたもの)。</summary>
            public static void BandSpans(int[] colPre, int w, int h, int y0, int bh, int joinGap, List<(int x0, int y0, int w, int h)> pieces)
            {
                int ya = Math.Max(0, y0 - 1), yb = Math.Min(h, y0 + bh + 1);
                var occ = new bool[w];
                for (int x = 0; x < w; x++)
                {
                    if (colPre[x * (h + 1) + yb] - colPre[x * (h + 1) + ya] <= 0) continue;
                    occ[x] = true;
                    if (x > 0) occ[x - 1] = true;
                    if (x + 1 < w) occ[x + 1] = true;
                }

                int start = -1, lastEnd = -1;
                int first = pieces.Count;
                for (int x = 0; x <= w; x++)
                {
                    bool o = x < w && occ[x];
                    if (o && start < 0)
                    {
                        if (lastEnd >= 0 && x - lastEnd < joinGap && pieces.Count > first)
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

            /// <summary>
            /// 区間 (x0, 幅 sw) の中の、共有を調べるブロックの左端 (格子 x ≡ gx)。mirrorSum が 0 以上なら、対称線の手前は格子 gx、
            /// 向こう側は手前の格子を反転した格子 (対称線をまたぐブロックは作らない)。
            /// </summary>
            public static IEnumerable<int> BlockXs(int x0, int sw, int B, int gx, int mirrorSum = -1)
            {
                int end = x0 + sw;
                if (mirrorSum < 0)
                {
                    for (int bx = x0 + Mod(gx - x0, B); bx + B <= end; bx += B) yield return bx;
                    yield break;
                }

                MirrorSides(mirrorSum, out int lowEnd, out int highStart);
                for (int bx = x0 + Mod(gx - x0, B); bx + B <= Math.Min(end, lowEnd); bx += B) yield return bx;
                int s0 = Math.Max(x0, highStart);
                for (int bx = s0 + Mod(mirrorSum + 1 - gx - s0, B); bx + B <= end; bx += B) yield return bx;
            }

            /// <summary>
            /// 帯 (高さ band、境目 y ≡ bandOffset) ごとに、どれかの色違いで不透明な画素がある横の区間を求める。区間は上下左右 1px 広げる
            /// (バイリニアで透明な外側へ溶けていく半画素ぶんを描くため。ぴったりで切ると縁がギザギザになる)。
            /// すき間が joinGap 未満なら前の区間につなげる (四角形を増やさない)。
            /// </summary>
            public static List<(int x0, int y0, int w, int h)> Spans(Color32[][] work, int w, int h, int band, int joinGap, int bandOffset = 0, int mirrorSumY = -1)
            {
                var pre = ColumnPrefix(Occupancy(work, w, h), w, h);
                var pieces = new List<(int x0, int y0, int w, int h)>();
                foreach (var (y0, bh) in Bands(h, band, bandOffset, mirrorSumY)) BandSpans(pre, w, h, y0, bh, joinGap, pieces);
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

            /// <summary>レイアウトを作る設定。</summary>
            public sealed class Params
            {
                public int requestedBlock, formatBlock;
                /// <summary>インデックスの形式の 1 画素あたりのビット数 (共有・縮小が得かの判断に使う)。</summary>
                public float bitsPerPixel = 8;
                /// <summary>同じブロックを共有する。</summary>
                public bool share;
                /// <summary>共有の許容誤差 (0〜0.1。全色違い・周り 1px も含めた乗算済み RGBA の RMS)。</summary>
                public float tolerance;
                /// <summary>共有: 色の差が激しい画素の許容割合。</summary>
                public float shareSevere = 1f;
                /// <summary>単純な所を縮小して記録するときの許容誤差 (引き伸ばしたときの RMS)。負なら縮小しない。</summary>
                public float shrinkTolerance = -1f;
                /// <summary>縮小: 色の差が激しい画素の許容割合。</summary>
                public float shrinkSevere = 1f;
                /// <summary>縮小: となりの画素との色の差がこれを超える所は縮小しない (単色・なめらかなグラデーションだけ)。</summary>
                public float shrinkMaxStep = 1f;
                /// <summary>拡大記録: 情報量 (となりとの色の差の平均) がこれ以上の所を 2 倍に拡大する。負なら拡大しない。</summary>
                public float magnifyThreshold = -1f;
                /// <summary>ブロックの境目の位置 (境目 ≡ gridX, gridY (mod ブロックの一辺))。</summary>
                public int gridX, gridY;
                /// <summary>
                /// 対称線 (縦・横。画素 i の相手 = A − i。-1 = なし)。帯・ブロックの格子は、向こう側では手前を反転したものにする。あれば、対称な位置のブロックを
                /// 反転したもの (左右・上下・180°) を最初に共有の候補にする (4 つの象限で同じブロックを使える)。
                /// </summary>
                public int mirrorX = -1, mirrorY = -1;
                /// <summary>
                /// 対称線があるとき、最初の象限 (対称線の手前) のブロックどうしは共有しない。最初の象限がそのままアトラスに入るので、
                /// ほかの象限は象限ごと反転した続きの共有 (帯ごとに 1 つの四角形) になる。
                /// </summary>
                public bool mirrorStrict;
                /// <summary>色違いごとの「絵が違う」画素 (作業用の画像の大きさ)。null なら色違いごとのブロックを作らない。</summary>
                public bool[][] variantDiff;
                /// <summary>Premultiplied(work) (無ければ作る)。</summary>
                public float[][] pm;
            }

            static int Mod(int a, int m) => ((a % m) + m) % m;

            /// <summary>
            /// ブロックの境目の位置 (gridX, gridY) の候補を、だいたいの容量 (インデックス + 四角形) で順位付けする。
            /// 帯ごとの区間と、共有できそうなブロック (全色違いをまとめた明るさ・アルファ・色みの縮小した絵が同じもの) から見積もる。
            /// fixX / fixY が 0 以上なら、その向きは線対称 (画素 i の相手 = fix − i): 境目は対称線に合わせ、向こう側は反転した格子。
            /// </summary>
            /// <param name="searchFraction">探索品質 (0 = 探さない、1 = 丁寧に)。</param>
            /// <param name="shrink">縮小記録する (ベタ塗りのブロックは共有の見積もりから外す)。</param>
            public static List<(int gx, int gy, double cost)> RankOffsets(float[][] pm, bool[] any, int w, int h, int requestedBlock, int formatBlock,
                float bitsPerPixel, bool share, float tolerance, int fixX, int fixY, float searchFraction = 1f, bool shrink = false)
            {
                int fb = Math.Max(1, formatBlock);
                int cell = CellSize(requestedBlock, fb), B = cell - 2, E = B + 2;
                double bytesPx = bitsPerPixel / 8.0;
                var colPre = ColumnPrefix(any, w, h);
                int K = pm.Length;
                // 全色違いをまとめた特徴 3 つ (明るさ・アルファ・赤 − 青) の累積和
                int sw = w + 1;
                var sat = new double[3][];
                for (int c = 0; c < 3; c++) sat[c] = new double[sw * (h + 1)];
                for (int y = 0; y < h; y++)
                {
                    double r0 = 0, r1 = 0, r2 = 0;
                    for (int x = 0; x < w; x++)
                    {
                        double f0 = 0, f1 = 0, f2 = 0;
                        int q = (y * w + x) * 4;
                        for (int k = 0; k < K; k++)
                        {
                            var f = pm[k];
                            f0 += 0.2126 * f[q] + 0.7152 * f[q + 1] + 0.0722 * f[q + 2];
                            f1 += f[q + 3];
                            f2 += f[q] - f[q + 2];
                        }

                        r0 += f0 / K;
                        r1 += f1 / K;
                        r2 += f2 / K;
                        int o = (y + 1) * sw + x + 1;
                        sat[0][o] = sat[0][o - sw] + r0;
                        sat[1][o] = sat[1][o - sw] + r1;
                        sat[2][o] = sat[2][o - sw] + r2;
                    }
                }

                double RectSum(int c, int x0, int y0, int x1, int y1)
                {
                    x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w, x1); y1 = Math.Min(h, y1);
                    if (x1 <= x0 || y1 <= y0) return 0;
                    var s = sat[c];
                    return s[y1 * sw + x1] - s[y0 * sw + x1] - s[y1 * sw + x0] + s[y0 * sw + x0];
                }

                int NT = B % 2 == 0 ? 4 : 3;
                var cuts = NT == 4 ? new[] { -1, B / 4, B / 2, B - B / 4, B + 1 } : new[] { -1, (B + 1) / 3, B - (B + 1) / 3, B + 1 };
                double q8 = Math.Max(2 * tolerance, 2 / 255.0);
                // ブロック (x0, y0) の縮小した絵を量子化したもの (区画 × 3)
                int[] Thumb(int x0, int y0)
                {
                    var t = new int[NT * NT * 3];
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                        {
                            int ax = x0 + cuts[cx], bx = x0 + cuts[cx + 1], ay = y0 + cuts[cy], by = y0 + cuts[cy + 1];
                            double area = (double)(bx - ax) * (by - ay);
                            for (int c = 0; c < 3; c++) t[(cy * NT + cx) * 3 + c] = (int)Math.Round(RectSum(c, ax, ay, bx, by) / area / q8);
                        }

                    return t;
                }

                bool IsFlat(int[] th)
                {
                    for (int i = 3; i < th.Length; i++)
                        if (th[i] != th[i % 3])
                            return false;
                    return true;
                }

                ulong Key(int[] th, int t)
                {
                    // 向き t で共有するとき: こちらの区画 c = 元の区画 Xf(t, c)。元の向きでの並びに直してからハッシュする
                    var a = new int[th.Length];
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                        {
                            Xf(t, NT, cx, cy, out int scx, out int scy);
                            for (int c = 0; c < 3; c++) a[(scy * NT + scx) * 3 + c] = th[(cy * NT + cx) * 3 + c];
                        }

                    ulong hsh = 1469598103934665603UL;
                    foreach (int v in a) hsh = (hsh ^ (uint)v) * 1099511628211UL;
                    return hsh;
                }

                // 帯の境目 (y) ごとの区間と、区間だけの容量 (速い)
                int FixOff(int A) { MirrorSides(A, out int le, out _); return Mod(le, B); }
                var allOy = fixY >= 0 ? new[] { FixOff(fixY) } : Enumerable.Range(0, B).ToArray();
                var spansOf = new List<(int x0, int y0, int w, int h)>[allOy.Length];
                var baseOf = new double[allOy.Length];
                System.Threading.Tasks.Parallel.For(0, allOy.Length, i =>
                {
                    var spans = new List<(int x0, int y0, int w, int h)>();
                    foreach (var (y0, bh) in Bands(h, B, allOy[i], fixY)) BandSpans(colPre, w, h, y0, bh, B, spans);
                    double c = 0;
                    foreach (var sp in spans) c += (sp.w + 2) * CellSize(sp.h, fb) * bytesPx + SpriteQuadBytes;
                    spansOf[i] = spans;
                    baseOf[i] = c;
                });

                // 1 つの位置 (ox, 帯の並び yi) のだいたいの容量: 区間の容量 − 共有できそうなブロックの得 − 縮小できそうなブロックの得。
                // ブロックの縮小した絵 (累積和で 1 ブロックあたり定数時間) を量子化してハッシュで同じものを探す
                var thumbCache = new System.Collections.Concurrent.ConcurrentDictionary<(int x, int y), int[]>();
                bool useThumbs = share || shrink;
                bool IsSmooth(int[] th)
                {
                    // となりの区画との差が量子化の 1 段以内 (なめらかなグラデーション)
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                            for (int c = 0; c < 3; c++)
                            {
                                int v = th[(cy * NT + cx) * 3 + c];
                                if (cx + 1 < NT && Math.Abs(v - th[(cy * NT + cx + 1) * 3 + c]) > 1) return false;
                                if (cy + 1 < NT && Math.Abs(v - th[((cy + 1) * NT + cx) * 3 + c]) > 1) return false;
                            }

                    return true;
                }

                double blockBytes = B * cell * bytesPx;
                double Evaluate(int ox, int yi)
                {
                    var spans = spansOf[yi];
                    double save = 0;
                    if (!useThumbs) return baseOf[yi];
                    var uniqKey = new Dictionary<ulong, (int x, int y)>();
                    var keyAt = new Dictionary<(int x, int y), ulong>();
                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        var blocks = new List<(int x, bool dup, int sx, int sy, int t)>();
                        var flats = new List<(int x0, int x1)>();
                        (int sx, int sy, int t)? prev = null;
                        foreach (int bx in BlockXs(sp.x0, sp.w, B, ox, fixX))
                        {
                            var th = thumbCache.GetOrAdd((bx, sp.y0), k => Thumb(k.x, k.y));
                            // 縮小記録するなら、ベタ塗り・なめらかなブロックは縮小に任せる (共有しない・元にもしない)
                            if (shrink && (IsFlat(th) || IsSmooth(th)))
                            {
                                save += blockBytes * (IsFlat(th) ? 0.9 : 0.6);
                                blocks.Add((bx, false, 0, 0, 0));
                                flats.Add((bx, bx + B));
                                prev = null;
                                continue;
                            }

                            if (!share) continue;
                            bool found = false;
                            int fsx = 0, fsy = 0, ft = 0;
                            // 続けて共有できるか (元も横に続いている)
                            if (prev.HasValue && blocks.Count > 0 && blocks[blocks.Count - 1].dup && blocks[blocks.Count - 1].x == bx - B && (prev.Value.t & 1) == 0)
                            {
                                var (px, py, pt) = prev.Value;
                                int nx = px + (pt == 0 || pt == 6 ? B : -B);
                                if (keyAt.TryGetValue((nx, py), out ulong k0) && Key(th, pt) == k0)
                                {
                                    found = true;
                                    fsx = nx; fsy = py; ft = pt;
                                }
                            }

                            for (int t = 0; t < 8 && !found; t++)
                                if (uniqKey.TryGetValue(Key(th, t), out var u))
                                {
                                    found = true;
                                    fsx = u.x; fsy = u.y; ft = t;
                                }

                            if (found)
                            {
                                blocks.Add((bx, true, fsx, fsy, ft));
                                prev = (fsx, fsy, ft);
                            }
                            else
                            {
                                ulong k0 = Key(th, 0);
                                if (!uniqKey.ContainsKey(k0)) uniqKey[k0] = (bx, sp.y0);
                                keyAt[(bx, sp.y0)] = k0;
                                blocks.Add((bx, false, 0, 0, 0));
                                prev = null;
                            }
                        }

                        if (!share) continue;
                        // 続いた共有をまとめ、得なものだけ数える
                        var runs = new List<(int x0, int m)>();
                        for (int i = 0; i < blocks.Count; i++)
                        {
                            if (!blocks[i].dup) continue;
                            bool cont = runs.Count > 0 && i > 0 && blocks[i - 1].dup && blocks[i - 1].x == blocks[i].x - B && blocks[i - 1].t == blocks[i].t &&
                                        (blocks[i].t & 1) == 0 && blocks[i].sy == blocks[i - 1].sy &&
                                        blocks[i].sx == blocks[i - 1].sx + (blocks[i].t == 0 || blocks[i].t == 6 ? B : -B);
                            if (cont) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].m + 1);
                            else runs.Add((blocks[i].x, 1));
                        }

                        save += AcceptRuns(runs, sp.x0, sp.w, B, cell, bytesPx, null, flats);
                    }

                    return baseOf[yi] - save;
                }

                // 横の位置の見込み: 帯の高さちょうどの区間に、ブロックがたくさん収まる順
                int[] OxOrder(int yi)
                {
                    if (fixX >= 0) return new[] { FixOff(fixX) };
                    if (!useThumbs) return new[] { 0 };
                    var fit = new int[B];
                    foreach (var sp in spansOf[yi])
                    {
                        if (sp.h != B) continue;
                        for (int ox = 0; ox < B; ox++)
                        {
                            int first = sp.x0 + Mod(ox - sp.x0, B);
                            if (first + B <= sp.x0 + sp.w) fit[ox] += (sp.x0 + sp.w - first) / B;
                        }
                    }

                    return Enumerable.Range(0, B).OrderByDescending(ox => fit[ox]).ThenBy(ox => ox).ToArray();
                }

                // 探索品質 q: 0 = 探さない (境目 0、対称線があればそこ)。それ以外は、見込みの高い位置から縦・横を交互に詰める
                // (全部は調べない)。q が大きいほど出発点・1 回に比べる候補・調べる数の上限が増える
                float quality = Mathf.Clamp01(searchFraction);
                var memo = new System.Collections.Concurrent.ConcurrentDictionary<(int ox, int yi), double>();
                double Eval(int ox, int yi) => memo.GetOrAdd((ox, yi), k => Evaluate(k.ox, k.yi));
                var yOrder = Enumerable.Range(0, allOy.Length).OrderBy(i => baseOf[i]).ThenBy(i => allOy[i]).ToArray();
                if (quality <= 0)
                {
                    int yi0 = Array.IndexOf(allOy, fixY >= 0 ? FixOff(fixY) : 0);
                    int ox0 = fixX >= 0 ? FixOff(fixX) : 0;
                    return new List<(int gx, int gy, double cost)> { (ox0, allOy[yi0], Eval(ox0, yi0)) };
                }

                if (!useThumbs)
                    // 区間の容量だけ: 縦の位置は全部調べても速い
                    return yOrder.Select(i => (0, allOy[i], baseOf[i])).OrderBy(r => r.Item3).ToList();
                int budget = Math.Max(4, (int)Math.Ceiling(quality * 4 * B));
                int kx = fixX >= 0 ? 1 : Math.Max(2, (int)Math.Ceiling(quality * B));
                int ky = Math.Max(1, Math.Min(allOy.Length, (int)Math.Ceiling(quality * allOy.Length)));
                int starts = Math.Min(yOrder.Length, 1 + (int)Math.Floor(quality * 3));
                for (int st = 0; st < starts && memo.Count < budget; st++)
                {
                    int yi = yOrder[st];
                    int ox = OxOrder(yi)[0];
                    double cur = Eval(ox, yi);
                    for (int round = 0; round < 4 && memo.Count < budget; round++)
                    {
                        bool moved = false;
                        // 横: この帯の並びで見込みの高い横の位置を比べる
                        var xs = OxOrder(yi).Take(kx).Where(x => !memo.ContainsKey((x, yi))).Take(Math.Max(1, budget - memo.Count)).ToArray();
                        System.Threading.Tasks.Parallel.ForEach(xs, x => Eval(x, yi));
                        foreach (int x in OxOrder(yi).Take(kx))
                            if (memo.TryGetValue((x, yi), out double c) && c < cur - 1e-9)
                            {
                                cur = c;
                                ox = x;
                                moved = true;
                            }

                        // 縦: この横の位置で、区間の容量が小さい順に比べる
                        if (fixY < 0 && memo.Count < budget)
                        {
                            var ys = yOrder.Take(ky).Where(y => !memo.ContainsKey((ox, y))).Take(Math.Max(1, budget - memo.Count)).ToArray();
                            System.Threading.Tasks.Parallel.ForEach(ys, y => Eval(ox, y));
                            foreach (int y in yOrder.Take(ky))
                                if (memo.TryGetValue((ox, y), out double c) && c < cur - 1e-9)
                                {
                                    cur = c;
                                    yi = y;
                                    moved = true;
                                }
                        }

                        if (!moved) break;
                    }
                }

                return memo.Select(kv => (kv.Key.ox, allOy[kv.Key.yi], kv.Value)).OrderBy(r => r.Item3).ToList();
            }

            /// <summary>
            /// 区間 (x0, 幅 spanW) の中の共有の列 runs (x0, ブロック数) のうち、どれを共有にすると区間全体が一番小さくなるかを決める
            /// (accepted に印)。共有の列 1 つ = 四角形 1 つ。共有しない所は、間の区間 (四角形 1 つ + 画素 + のりしろ 2 列) になる。
            /// 動的計画法で全体の一番良い組み合わせを選ぶ (となり合う共有どうしが互いを得に見せ合うことがない)。得の合計を返す。
            /// </summary>
            /// <param name="flats">縮小に任せるブロックの範囲 (x0, x1)。そこは共有しなくても別の区間になるので、間の区間の容量から除く。</param>
            static double AcceptRuns(List<(int x0, int m)> runs, int spanX0, int spanW, int B, int cell, double bytesPx, bool[] accepted,
                List<(int x0, int x1)> flats = null)
            {
                double Part(int width) => width <= 0 ? 0 : (width + 2.0) * cell * bytesPx + SpriteQuadBytes;
                // 間の区間 [l, r) の容量: 縮小に任せる所で分かれた残りの区間の合計
                double Piece(int l, int r)
                {
                    if (flats == null || flats.Count == 0) return Part(r - l);
                    double c = 0;
                    int x = l;
                    foreach (var (f0, f1) in flats)
                    {
                        if (f1 <= x || f0 >= r) continue;
                        c += Part(Math.Max(0, f0 - x));
                        x = Math.Max(x, f1);
                    }

                    return c + Part(r - x);
                }
                int n = runs.Count;
                var f = new double[n];
                var from = new int[n];
                for (int i = 0; i < n; i++)
                {
                    f[i] = Piece(spanX0, runs[i].x0) + SpriteQuadBytes;
                    from[i] = -1;
                    for (int j = 0; j < i; j++)
                    {
                        double c = f[j] + Piece(runs[j].x0 + runs[j].m * B, runs[i].x0) + SpriteQuadBytes;
                        if (c < f[i])
                        {
                            f[i] = c;
                            from[i] = j;
                        }
                    }
                }

                double none = Piece(spanX0, spanX0 + spanW), best = none;
                int last = -1;
                for (int i = 0; i < n; i++)
                {
                    double c = f[i] + Piece(runs[i].x0 + runs[i].m * B, spanX0 + spanW);
                    if (c < best - 1e-9)
                    {
                        best = c;
                        last = i;
                    }
                }

                if (accepted != null)
                {
                    Array.Clear(accepted, 0, accepted.Length);
                    for (int i = last; i >= 0; i = from[i]) accepted[i] = true;
                }

                return none - best;
            }

            /// <summary>
            /// レイアウトを作る。帯 (境目 y ≡ gridY) ごとの区間を求め、共有・縮小・色違いごとのブロックを決めてアトラスに棚詰めする。
            /// </summary>
            public static DiceLayout Create(Color32[][] work, int w, int h, Params p)
            {
                int fb = Math.Max(1, p.formatBlock);
                int cell = CellSize(p.requestedBlock, fb);
                int block = cell - 2;
                int B = block, E = B + 2;
                int gx = Mod(p.gridX, B), gy = Mod(p.gridY, B);
                var spans = Spans(work, w, h, block, block, gy, p.mirrorY);
                if (spans.Count == 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));
                var pm = p.pm ?? Premultiplied(work, w, h);
                double bytesPx = p.bitsPerPixel / 8.0;
                int KK = work.Length;

                // となりの画素 (右・上) との色の差 (全色違い・乗算済み RGBA のどれかのチャンネルの最大) と、その累積和
                // (縮小は差が「許容色変化量」以下の所だけ、拡大は差の平均 = 情報量が多い所)
                int pw = w + 1;
                int[] steepPre = null, opaquePre = null;
                double[] stepPre = null;
                if (p.shrinkTolerance >= 0 || p.magnifyThreshold >= 0)
                {
                    var step = new float[w * h];
                    System.Threading.Tasks.Parallel.For(0, h, y =>
                    {
                        for (int x = 0; x < w; x++)
                        {
                            float m = 0;
                            int q = (y * w + x) * 4;
                            foreach (var f in pm)
                                for (int c = 0; c < 4; c++)
                                {
                                    if (x + 1 < w) m = Math.Max(m, Math.Abs(f[q + c] - f[q + 4 + c]));
                                    if (y + 1 < h) m = Math.Max(m, Math.Abs(f[q + c] - f[q + w * 4 + c]));
                                }

                            step[y * w + x] = m;
                        }
                    });
                    steepPre = new int[pw * (h + 1)];
                    opaquePre = new int[pw * (h + 1)];
                    stepPre = new double[pw * (h + 1)];
                    for (int y = 0; y < h; y++)
                    {
                        int rs = 0, ro = 0;
                        double rv = 0;
                        for (int x = 0; x < w; x++)
                        {
                            int i = y * w + x;
                            bool op = false;
                            foreach (var f in pm) op |= f[i * 4 + 3] > 0;
                            if (step[i] > p.shrinkMaxStep) rs++;
                            if (op)
                            {
                                ro++;
                                rv += step[i];
                            }

                            int o = (y + 1) * pw + x + 1;
                            steepPre[o] = steepPre[o - pw] + rs;
                            opaquePre[o] = opaquePre[o - pw] + ro;
                            stepPre[o] = stepPre[o - pw] + rv;
                        }
                    }
                }

                (int x0, int y0, int x1, int y1) Clip(int x, int y, int cw, int ch) =>
                    (Math.Max(0, x), Math.Max(0, y), Math.Min(w, x + cw), Math.Min(h, y + ch));
                // 範囲に急な色の変わり目が無い (単色・なめらかなグラデーション)
                bool Smooth(int x, int y, int cw, int ch)
                {
                    if (steepPre == null) return true;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    if (a1 <= a0 || b1 <= b0) return true;
                    return steepPre[b1 * pw + a1] - steepPre[b0 * pw + a1] - steepPre[b1 * pw + a0] + steepPre[b0 * pw + a0] == 0;
                }

                // 範囲の情報量: 不透明な画素の、となりとの色の差の平均
                double Info(int x, int y, int cw, int ch)
                {
                    if (stepPre == null) return 0;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    if (a1 <= a0 || b1 <= b0) return 0;
                    int n = opaquePre[b1 * pw + a1] - opaquePre[b0 * pw + a1] - opaquePre[b1 * pw + a0] + opaquePre[b0 * pw + a0];
                    if (n == 0) return 0;
                    return (stepPre[b1 * pw + a1] - stepPre[b0 * pw + a1] - stepPre[b1 * pw + a0] + stepPre[b0 * pw + a0]) / n;
                }

                // ---- 共有するブロックを探す
                // 共有の列 (x0, y0, ブロック数, 元の列の左端 (sx, sy), 向き)。元はアトラスに入るブロックが横に続いたもの
                var shares = new List<(int x0, int y0, int m, int sx, int sy, int t)>();
                var isDup = new HashSet<(int, int)>();
                var guard = new List<(int y0, int x0)>(); // 共有の元のブロック (縮小・色違いごとのブロックで分けない)
                if (p.share)
                {
                    // 似ているかを粗い順に調べる (許容誤差 = 全色違い・周り 1px も含めた乗算済み RGBA の 2 乗平均の平方根):
                    //  1) ブロックの平均の差、2) 縮小した絵の差 (向きごと。ここで反転・回転の候補が決まる)、
                    //  3) 全画素の差を、ブロックの平均から遠い画素から足していき、許容誤差を超えたら打ち切る。
                    //  1) 2) は 3) の下限 (平均の差の 2 乗 ≤ 2 乗の平均) なので、そこで外れたものは 3) でも必ず外れる。
                    // 候補が複数あれば、周り 1px がこちらの周りと一番つながる (地続きになる) ものを選ぶ。
                    // 1 つ前のブロックを共有していて、その元の続き (横のとなり) も合うなら、それを選ぶ (1 つの四角形にまとまる)
                    float tol = Mathf.Clamp(p.tolerance, 0f, 0.1f);
                    double limit = (double)tol * tol * E * E * 4 * KK + 1e-9;
                    int NT = B % 2 == 0 ? 4 : 3;
                    var cuts = NT == 4 ? new[] { -1, B / 4, B / 2, B - B / 4, B + 1 } : new[] { -1, (B + 1) / 3, B - (B + 1) / 3, B + 1 };
                    int CutOf(int v)
                    {
                        int c = 0;
                        while (c < NT - 1 && v >= cuts[c + 1]) c++;
                        return c;
                    }

                    float Pm(int k, int x, int y, int c) => x < 0 || y < 0 || x >= w || y >= h ? 0f : pm[k][(y * w + x) * 4 + c];

                    (float[] mean, float[] thumb) Describe(int x0, int y0)
                    {
                        var mean = new float[KK * 4];
                        var thumb = new float[NT * NT * KK * 4];
                        for (int k = 0; k < KK; k++)
                            for (int j = -1; j <= B; j++)
                            {
                                int cy = CutOf(j);
                                for (int i = -1; i <= B; i++)
                                {
                                    int cx = CutOf(i);
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, x0 + i, y0 + j, c);
                                        mean[k * 4 + c] += v;
                                        thumb[((cy * NT + cx) * KK + k) * 4 + c] += v;
                                    }
                                }
                            }

                        for (int q = 0; q < mean.Length; q++) mean[q] /= E * E;
                        for (int cy = 0; cy < NT; cy++)
                            for (int cx = 0; cx < NT; cx++)
                            {
                                float area = (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);
                                for (int q = 0; q < KK * 4; q++) thumb[(cy * NT + cx) * KK * 4 + q] /= area;
                            }

                        return (mean, thumb);
                    }

                    float CellArea(int cx, int cy) => (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);

                    List<(int i, int j)> FarFirst(int dx, int dy, float[] mean)
                    {
                        var list = new List<(int i, int j, float d)>(E * E);
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                            {
                                float d = 0;
                                for (int k = 0; k < KK; k++)
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, dx + i, dy + j, c) - mean[k * 4 + c];
                                        d += v * v;
                                    }

                                list.Add((i, j, d));
                            }

                        return list.OrderByDescending(q => q.d).Select(q => (q.i, q.j)).ToList();
                    }

                    int severeLimit = (int)Math.Floor(Mathf.Clamp(p.shareSevere, 0f, 1f) * E * E);
                    bool Close(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t)
                    {
                        double sum = 0;
                        int severe = 0;
                        foreach (var (i, j) in order)
                        {
                            Xf(t, B, i, j, out int si, out int sj);
                            bool sev = false;
                            for (int k = 0; k < KK; k++)
                                for (int c = 0; c < 4; c++)
                                {
                                    float v = Pm(k, dx + i, dy + j, c) - Pm(k, sx + si, sy + sj, c);
                                    sum += v * v;
                                    if (v > SevereDiff || v < -SevereDiff) sev = true;
                                }

                            if (sev && ++severe > severeLimit) return false;
                            if (sum > limit) return false;
                        }

                        return true;
                    }

                    // 周り 1px のつながり: こちらの周り 1px と、元の周り 1px (向き t) の差の 2 乗和
                    double Ring(int dx, int dy, int sx, int sy, int t)
                    {
                        double sum = 0;
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                            {
                                if (i >= 0 && i < B && j >= 0 && j < B) continue;
                                Xf(t, B, i, j, out int si, out int sj);
                                for (int k = 0; k < KK; k++)
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, dx + i, dy + j, c) - Pm(k, sx + si, sy + sj, c);
                                        sum += v * v;
                                    }
                            }

                        return sum;
                    }

                    var uniq = new List<(int x0, int y0)>();
                    var uniqDesc = new List<(float[] mean, float[] thumb)>();
                    var uniqAt = new Dictionary<(int, int), int>();
                    var placed = new Dictionary<(int, int), (int ci, int t)>(); // ブロックの位置 → 元 (アトラスに入るものは自分、向き 0)
                    // 縮小記録するなら、一番強い縮小でも許容誤差に収まるブロック (ベタ塗りなど) は縮小に任せる
                    // (共有すると四角形がブロックの数だけ要るが、縮小なら帯をまたいで 1 つにまとまる)。共有の元にもしない
                    int chunkW0 = (B + 3) / 4 * 4, maxSx0 = 1;
                    while (maxSx0 < 16 && chunkW0 % (maxSx0 * 2) == 0) maxSx0 *= 2;
                    float shrinkTol2 = p.shrinkTolerance * p.shrinkTolerance;
                    bool LeaveToShrink(int x, int y) => p.shrinkTolerance >= 0 &&
                                                        Smooth(x, y, B, B) && ShrinkError(pm, w, h, x, y, B, B, maxSx0, 16, out float sev) <= shrinkTol2 && sev <= p.shrinkSevere;
                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        // 区間ごとに: 共有の候補を探す → 得な共有だけ残す。得にならなかったブロックはアトラスに入るので、
                        // 共有の元にできる。そうして探し直すと、続いた共有 (1 つの四角形) になりやすい (数回まで)
                        var forced = new HashSet<int>();
                        int u0 = uniq.Count;
                        List<(int x, int src, int t)> blocks;
                        List<(int x0, int m)> runs;
                        List<(int first, int last, int t)> runSrc;
                        bool[] ok;
                        for (int iter = 0; ; iter++)
                        {
                        // 前回の結果を戻す
                        if (uniq.Count > u0)
                        {
                            uniq.RemoveRange(u0, uniq.Count - u0);
                            uniqDesc.RemoveRange(u0, uniqDesc.Count - u0);
                        }

                        foreach (var key in placed.Keys.Where(k => k.Item2 == sp.y0 && k.Item1 >= sp.x0 && k.Item1 < sp.x0 + sp.w).ToList())
                        {
                            placed.Remove(key);
                            uniqAt.Remove(key);
                        }

                        blocks = new List<(int x, int src, int t)>(); // src = -1: アトラスに入る (元になれる)、-2: 縮小に任せる
                        foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                        {
                            if (LeaveToShrink(bx, sp.y0))
                            {
                                blocks.Add((bx, -2, 0)); // 共有しない・元にもしない
                                continue;
                            }

                            var desc = Describe(bx, sp.y0);
                            List<(int i, int j)> order = null;
                            int found = -1, ft = 0;
                            bool force = forced.Contains(bx); // アトラスに入れる (共有しない)
                            if (p.mirrorStrict && (p.mirrorX >= 0 || p.mirrorY >= 0) &&
                                (p.mirrorX < 0 || bx + B <= (p.mirrorX + 1) / 2) && (p.mirrorY < 0 || sp.y0 + B <= (p.mirrorY + 1) / 2))
                                force = true; // 最初の象限
                            // 1 つ前の続き
                            if (!force && blocks.Count > 0 && blocks[blocks.Count - 1].src >= 0 && blocks[blocks.Count - 1].x == bx - B && (blocks[blocks.Count - 1].t & 1) == 0)
                            {
                                var pv = blocks[blocks.Count - 1];
                                var u = uniq[pv.src];
                                int nx = u.x0 + (pv.t == 0 || pv.t == 6 ? B : -B);
                                if (uniqAt.TryGetValue((nx, u.y0), out int ci))
                                {
                                    order = FarFirst(bx, sp.y0, desc.mean);
                                    if (Close(bx, sp.y0, order, nx, u.y0, pv.t))
                                    {
                                        found = ci;
                                        ft = pv.t;
                                    }
                                }
                            }

                            // 対称線に合わせた並びなら、対称な位置のブロック (左右反転・上下反転・180° 回転) を先に試す
                            if (!force && found < 0 && (p.mirrorX >= 0 || p.mirrorY >= 0))
                            {
                                var partners = new List<(int x, int y, int t)>();
                                // 画素 i の相手は A − i なので、ブロック [b, b + B) の相手は [A − b − B + 1, A − b + 1)
                                int mx = p.mirrorX >= 0 ? p.mirrorX - bx - B + 1 : int.MinValue, my = p.mirrorY >= 0 ? p.mirrorY - sp.y0 - B + 1 : int.MinValue;
                                if (p.mirrorX >= 0) partners.Add((mx, sp.y0, 4));
                                if (p.mirrorY >= 0) partners.Add((bx, my, 6));
                                if (p.mirrorX >= 0 && p.mirrorY >= 0) partners.Add((mx, my, 2));
                                foreach (var (px, py, pt) in partners)
                                {
                                    // 対称な位置のブロックが共有なら、その元を向きを重ねて指す
                                    if (!placed.TryGetValue((px, py), out var pl)) continue;
                                    int tc = Compose(pt, pl.t);
                                    var u = uniq[pl.ci];
                                    order ??= FarFirst(bx, sp.y0, desc.mean);
                                    if (!Close(bx, sp.y0, order, u.x0, u.y0, tc)) continue;
                                    found = pl.ci;
                                    ft = tc;
                                    break;
                                }
                            }

                            if (!force && found < 0)
                            {
                                var cands = new List<(int ci, int t, double ring)>();
                                for (int ci = 0; ci < uniq.Count; ci++)
                                {
                                    var ud = uniqDesc[ci];
                                    double lb = 0;
                                    for (int q = 0; q < ud.mean.Length; q++)
                                    {
                                        double v = desc.mean[q] - ud.mean[q];
                                        lb += v * v;
                                    }

                                    if (lb * E * E > limit) continue;
                                    for (int t = 0; t < 8; t++)
                                    {
                                        double lt = 0;
                                        for (int cy = 0; cy < NT && lt <= limit; cy++)
                                            for (int cx = 0; cx < NT; cx++)
                                            {
                                                Xf(t, NT, cx, cy, out int scx, out int scy);
                                                int a0 = (cy * NT + cx) * KK * 4, s0 = (scy * NT + scx) * KK * 4;
                                                double e = 0;
                                                for (int q = 0; q < KK * 4; q++)
                                                {
                                                    double v = desc.thumb[a0 + q] - ud.thumb[s0 + q];
                                                    e += v * v;
                                                }

                                                lt += e * CellArea(cx, cy);
                                            }

                                        if (lt <= limit) cands.Add((ci, t, Ring(bx, sp.y0, uniq[ci].x0, uniq[ci].y0, t)));
                                    }
                                }

                                foreach (var c in cands.OrderBy(c => c.ring))
                                {
                                    order ??= FarFirst(bx, sp.y0, desc.mean);
                                    if (!Close(bx, sp.y0, order, uniq[c.ci].x0, uniq[c.ci].y0, c.t)) continue;
                                    found = c.ci;
                                    ft = c.t;
                                    break;
                                }
                            }

                            if (found >= 0)
                            {
                                blocks.Add((bx, found, ft));
                                placed[(bx, sp.y0)] = (found, ft);
                            }
                            else
                            {
                                placed[(bx, sp.y0)] = (uniq.Count, 0);
                                uniqAt[(bx, sp.y0)] = uniq.Count;
                                uniq.Add((bx, sp.y0));
                                uniqDesc.Add(desc);
                                blocks.Add((bx, -1, 0));
                            }
                        }

                        // 続いた共有をまとめる (向きが同じで、元が横に続いているもの。90° 回転はまとめない)
                        runs = new List<(int x0, int m)>();
                        runSrc = new List<(int first, int last, int t)>();
                        for (int i = 0; i < blocks.Count; i++)
                        {
                            var b = blocks[i];
                            if (b.src < 0) continue;
                            bool cont = false;
                            if (runs.Count > 0 && i > 0 && blocks[i - 1].src >= 0 && blocks[i - 1].x == b.x - B && blocks[i - 1].t == b.t && (b.t & 1) == 0)
                            {
                                var a = uniq[blocks[i - 1].src];
                                var c = uniq[b.src];
                                cont = c.y0 == a.y0 && c.x0 == a.x0 + (b.t == 0 || b.t == 6 ? B : -B) && runs[runs.Count - 1].x0 + runs[runs.Count - 1].m * B == b.x;
                            }

                            if (cont)
                            {
                                runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].m + 1);
                                runSrc[runSrc.Count - 1] = (runSrc[runSrc.Count - 1].first, b.src, b.t);
                            }
                            else
                            {
                                runs.Add((b.x, 1));
                                runSrc.Add((b.src, b.src, b.t));
                            }
                        }

                        ok = new bool[runs.Count];
                        var flats = blocks.Where(q => q.src == -2).Select(q => (q.x, q.x + B)).ToList();
                        AcceptRuns(runs, sp.x0, sp.w, B, cell, bytesPx, ok, flats);
                        int added = 0;
                        for (int r = 0; r < runs.Count; r++)
                            if (!ok[r])
                                for (int k = 0; k < runs[r].m; k++)
                                    if (forced.Add(runs[r].x0 + k * B))
                                        added++;
                        if (added == 0 || iter >= 3) break;
                        }

                        for (int r = 0; r < runs.Count; r++)
                        {
                            if (!ok[r]) continue;
                            var (first, last, t) = runSrc[r];
                            // 元の列の左端: そのままの並び (0, 6) なら最初のブロックの元、逆の並び (4, 2) なら最後のブロックの元
                            var o = t == 0 || t == 6 || (t & 1) != 0 ? uniq[first] : uniq[last];
                            shares.Add((runs[r].x0, sp.y0, runs[r].m, o.x0, o.y0, t));
                            for (int k = 0; k < runs[r].m; k++)
                            {
                                isDup.Add((runs[r].x0 + k * B, sp.y0));
                                guard.Add((o.y0, o.x0 + k * B));
                            }
                        }
                    }
                }

                // ---- アトラスに入れる区間 (共有するブロックで区間を分ける)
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

                // ---- 単純な所を縮小して記録 (描くときにバイリニアで引き伸ばす)。区間を幅 4 の倍数ごとに、縮小して引き伸ばしても
                // 誤差 (全色違いの乗算済み RGBA の RMS) が許容誤差以内かを調べ、一番小さくなる縮小率を選ぶ。
                // 区間が分かれると四角形とのりしろが増えるので、それより得な所だけ縮小する。共有の元のブロックは縮小しない。
                // 縦に並んだ帯で範囲と縮小率が同じ所は、1 つの区間にまとめる (まとめても許容誤差以内なら)
                var scale = new List<(int sx, int sy)>();
                int CellFor(int ph, int sy) => CellSize((ph + sy - 1) / sy, fb);
                if (p.shrinkTolerance >= 0)
                {
                    float tol2 = p.shrinkTolerance * p.shrinkTolerance;
                    int chunkW = (B + 3) / 4 * 4;
                    int maxSx = 1;
                    while (maxSx < 16 && chunkW % (maxSx * 2) == 0) maxSx *= 2;
                    // 縮小率の候補 (小さい順)。横は区間の中で格子がそろうよう、幅の約数だけ
                    var cand = new List<(int sx, int sy)>();
                    foreach (int sx in ScaleChoices)
                        foreach (int sy in ScaleChoices)
                            if ((sx > 1 || sy > 1) && sx <= maxSx)
                                cand.Add((sx, sy));
                    cand = cand.OrderBy(c => c.sx * c.sy).ThenBy(c => c.sy).ToList();
                    bool Fits(int x, int y, int cwid, int ch, int sx, int sy)
                    {
                        if (!Smooth(x, y, cwid, ch)) return false;
                        float err = ShrinkError(pm, w, h, x, y, cwid, ch, sx, sy, out float severe);
                        return err <= tol2 && severe <= p.shrinkSevere;
                    }

                    var outPieces = new List<(int x0, int y0, int w, int h)>();
                    foreach (var pc in pieces)
                    {
                        // 幅 chunkW ごと (区切りは全体で共通の格子) に一番得な縮小率 (並列)
                        var chunks = new List<(int x, int w)>();
                        for (int x = pc.x0; x < pc.x0 + pc.w;)
                        {
                            int next = x + chunkW - Mod(x - gx, chunkW);
                            int cw2 = Math.Min(next, pc.x0 + pc.w) - x;
                            chunks.Add((x, cw2));
                            x += cw2;
                        }

                        var pick = new (int sx, int sy)[chunks.Count];
                        System.Threading.Tasks.Parallel.For(0, chunks.Count, ci =>
                        {
                            var (x, cwid) = chunks[ci];
                            pick[ci] = (1, 1);
                            foreach (var g in guard)
                                if (g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x) return;
                            double bestSave = 0;
                            var failed = new List<(int sx, int sy)>();
                            foreach (var (sx, sy) in cand)
                            {
                                if (failed.Any(f => f.sx <= sx && f.sy <= sy)) continue;
                                if (!Fits(x, pc.y0, cwid, pc.h, sx, sy))
                                {
                                    failed.Add((sx, sy));
                                    continue;
                                }

                                double save = (double)cwid * CellFor(pc.h, 1) - Math.Ceiling(cwid / (double)sx) * CellFor(pc.h, sy);
                                // 同じだけ得なら強い縮小 (縦にまとめやすい。候補は弱い順)
                                if (save > bestSave || (save > 0 && save == bestSave))
                                {
                                    pick[ci] = (sx, sy);
                                    bestSave = save;
                                }
                            }
                        });

                        var runs = new List<(int x0, int w, int sx, int sy)>();
                        for (int ci = 0; ci < chunks.Count; ci++) runs.Add((chunks[ci].x, chunks[ci].w, pick[ci].sx, pick[ci].sy));

                        void Merge()
                        {
                            for (int i = runs.Count - 1; i > 0; i--)
                                if (runs[i].sx == runs[i - 1].sx && runs[i].sy == runs[i - 1].sy)
                                {
                                    runs[i - 1] = (runs[i - 1].x0, runs[i - 1].w + runs[i].w, runs[i].sx, runs[i].sy);
                                    runs.RemoveAt(i);
                                }
                        }

                        Merge();
                        // まとめた所は、テクセルの格子が区間の左端からになるので、まとめたまま許容誤差以内かを確かめる
                        for (int i = 0; i < runs.Count; i++)
                        {
                            var r = runs[i];
                            if ((r.sx == 1 && r.sy == 1) || Fits(r.x0, pc.y0, r.w, pc.h, r.sx, r.sy)) continue;
                            // 合わなければ、まとめたまま合う縮小率 (得な順) を探す。無ければ縮小しない
                            var alt = cand.Where(c => c.sx <= r.sx && c.sy <= r.sy && (c.sx < r.sx || c.sy < r.sy))
                                .OrderByDescending(c => (double)r.w * CellFor(pc.h, 1) - Math.Ceiling(r.w / (double)c.sx) * CellFor(pc.h, c.sy))
                                .FirstOrDefault(c => Fits(r.x0, pc.y0, r.w, pc.h, c.sx, c.sy));
                            runs[i] = alt.sx > 0 ? (r.x0, r.w, alt.sx, alt.sy) : (r.x0, r.w, 1, 1);
                        }

                        Merge();
                        bool changed = true;
                        while (changed)
                        {
                            changed = false;
                            for (int i = 0; i < runs.Count; i++)
                            {
                                var r = runs[i];
                                if (r.sx == 1 && r.sy == 1) continue;
                                int splits = (i > 0 ? 1 : 0) + (i < runs.Count - 1 ? 1 : 0);
                                double gain = ((r.w + 2.0) * CellFor(pc.h, 1) - (Math.Ceiling(r.w / (double)r.sx) + 2) * CellFor(pc.h, r.sy)) * bytesPx
                                              - splits * (SpriteQuadBytes + 2.0 * CellFor(pc.h, 1) * bytesPx);
                                if (gain <= 0)
                                {
                                    runs[i] = (r.x0, r.w, 1, 1);
                                    changed = true;
                                }
                            }

                            Merge();
                        }

                        foreach (var r in runs)
                        {
                            outPieces.Add((r.x0, pc.y0, r.w, pc.h));
                            scale.Add((r.sx, r.sy));
                        }
                    }

                    pieces = outPieces;

                    // 縦にまとめる: すぐ上の帯に同じ範囲の縮小した区間があれば 1 つにする。縮小率が違っても (線対称の対称線の
                    // 細い帯など)、まとめた範囲で許容誤差に収まる縮小率のうち一番小さくなるもので 1 つにする
                    double Cost1(int wd, int ht, int sx, int sy) => (Math.Ceiling(wd / (double)sx) + 2) * CellFor(ht, sy) * bytesPx + SpriteQuadBytes;
                    bool merged = true;
                    while (merged)
                    {
                        merged = false;
                        var at = new Dictionary<(int x0, int w, int y0), int>();
                        for (int i = 0; i < pieces.Count; i++)
                            if (scale[i].sx > 1 || scale[i].sy > 1)
                                at[(pieces[i].x0, pieces[i].w, pieces[i].y0)] = i;
                        var drop = new HashSet<int>();
                        foreach (var i in at.Values.OrderBy(i => pieces[i].y0).ToList())
                        {
                            if (drop.Contains(i)) continue;
                            var a = pieces[i];
                            if (!at.TryGetValue((a.x0, a.w, a.y0 + a.h), out int j) || drop.Contains(j) || j == i) continue;
                            var b = pieces[j];
                            double before = Cost1(a.w, a.h, scale[i].sx, scale[i].sy) + Cost1(b.w, b.h, scale[j].sx, scale[j].sy);
                            // まとめたときの縮小率の候補: 両方の縮小率と、横・縦それぞれ小さい方
                            // 縮小率が違うものは、どちらかが帯の高さより低いとき (対称線の所の細い帯・画像の端) だけまとめる
                            if (scale[i] != scale[j] && a.h >= B && b.h >= B) continue;
                            var tries = new[] { scale[i], scale[j], (Math.Min(scale[i].sx, scale[j].sx), Math.Min(scale[i].sy, scale[j].sy)) }
                                .Distinct().Where(c => c.Item1 > 1 || c.Item2 > 1).OrderBy(c => Cost1(a.w, a.h + b.h, c.Item1, c.Item2));
                            foreach (var c in tries)
                            {
                                if (Cost1(a.w, a.h + b.h, c.Item1, c.Item2) >= before || !Fits(a.x0, a.y0, a.w, a.h + b.h, c.Item1, c.Item2)) continue;
                                pieces[i] = (a.x0, a.y0, a.w, a.h + b.h);
                                scale[i] = c;
                                drop.Add(j);
                                merged = true;
                                break;
                            }
                        }

                        if (drop.Count > 0)
                        {
                            var keep = Enumerable.Range(0, pieces.Count).Where(i => !drop.Contains(i)).ToList();
                            pieces = keep.Select(i => pieces[i]).ToList();
                            scale = keep.Select(i => scale[i]).ToList();
                        }
                    }
                }
                else scale.AddRange(Enumerable.Repeat((1, 1), pieces.Count));

                // ---- 色違いごとのブロック: ある色違いだけ絵が大きく違うブロック (表情差分など) は、その色違い専用のブロックを足す。
                // 共通のブロックはその色違いを除いた色違いで使う (mask = 描く色違いのビット。0 = 全部)
                var masks = new List<int>();
                for (int i = 0; i < pieces.Count; i++) masks.Add(0);
                var variantDiff = p.variantDiff;
                if (variantDiff != null && variantDiff.Length >= 2 && variantDiff.Length <= MaxVariantBlocks)
                {
                    int KV = variantDiff.Length;
                    int all = (1 << KV) - 1;
                    var outP = new List<(int x0, int y0, int w, int h)>();
                    var outS = new List<(int sx, int sy)>();
                    var outM = new List<int>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (scale[pi].sx != 1 || scale[pi].sy != 1)
                        {
                            outP.Add(pc);
                            outS.Add(scale[pi]);
                            outM.Add(0);
                            continue;
                        }

                        // 幅 B ごとに、絵が大きく違う色違い (違う画素が不透明な画素の 15 % 以上かつ 16 画素以上)
                        var runs = new List<(int x0, int w, int alt)>();
                        for (int x = pc.x0; x < pc.x0 + pc.w; x += B)
                        {
                            int cwid = Math.Min(B, pc.x0 + pc.w - x);
                            int alt = 0;
                            bool guarded = false;
                            foreach (var g in guard)
                                if (g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x) guarded = true;
                            if (!guarded)
                            {
                                int opaque = 0;
                                var cnt = new int[KV];
                                for (int y = pc.y0; y < pc.y0 + pc.h; y++)
                                    for (int xx = x; xx < x + cwid; xx++)
                                    {
                                        int q = y * w + xx;
                                        bool any = false;
                                        for (int k = 0; k < work.Length && !any; k++) any = work[k][q].a > 0;
                                        if (!any) continue;
                                        opaque++;
                                        for (int k = 0; k < KV; k++)
                                            if (variantDiff[k][q]) cnt[k]++;
                                    }

                                for (int k = 0; k < KV; k++)
                                    if (cnt[k] >= 16 && cnt[k] >= opaque * 0.15f) alt |= 1 << k;
                            }

                            if (runs.Count > 0 && runs[runs.Count - 1].alt == alt) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].w + cwid, alt);
                            else runs.Add((x, cwid, alt));
                        }

                        foreach (var r in runs)
                        {
                            if (r.alt != all)
                            {
                                outP.Add((r.x0, pc.y0, r.w, pc.h));
                                outS.Add((1, 1));
                                outM.Add(r.alt == 0 ? 0 : all & ~r.alt);
                            }

                            for (int k = 0; k < KV; k++)
                                if ((r.alt >> k & 1) != 0)
                                {
                                    outP.Add((r.x0, pc.y0, r.w, pc.h));
                                    outS.Add((1, 1));
                                    outM.Add(1 << k);
                                }
                        }
                    }

                    pieces = outP;
                    scale = outS;
                    masks = outM;
                }

                // ---- 複雑な箇所を拡大記録: 情報量が多い所を縦横 2 倍に拡大して入れる (描くときは 2 × 2 テクセルの平均になり、
                // インデックスの圧縮のノイズが目立たなくなる)。幅 chunkW ごとに調べ、続いた所をまとめる。共有の元は拡大しない
                var mags = new List<bool>();
                for (int i = 0; i < pieces.Count; i++) mags.Add(false);
                if (p.magnifyThreshold >= 0)
                {
                    int chunkW = (B + 3) / 4 * 4;
                    var outP = new List<(int x0, int y0, int w, int h)>();
                    var outS = new List<(int sx, int sy)>();
                    var outM = new List<int>();
                    var outG = new List<bool>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (scale[pi].sx != 1 || scale[pi].sy != 1)
                        {
                            outP.Add(pc);
                            outS.Add(scale[pi]);
                            outM.Add(masks[pi]);
                            outG.Add(false);
                            continue;
                        }

                        var runs = new List<(int x0, int w, bool mag)>();
                        for (int x = pc.x0; x < pc.x0 + pc.w;)
                        {
                            int next = x + chunkW - Mod(x - gx, chunkW);
                            int cwid = Math.Min(next, pc.x0 + pc.w) - x;
                            bool mag = Info(x, pc.y0, cwid, pc.h) >= p.magnifyThreshold;
                            if (mag)
                                foreach (var g in guard)
                                    if (g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x) mag = false;
                            if (runs.Count > 0 && runs[runs.Count - 1].mag == mag) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].w + cwid, mag);
                            else runs.Add((x, cwid, mag));
                            x += cwid;
                        }

                        foreach (var r in runs)
                        {
                            outP.Add((r.x0, pc.y0, r.w, pc.h));
                            outS.Add((1, 1));
                            outM.Add(masks[pi]);
                            outG.Add(r.mag);
                        }
                    }

                    pieces = outP;
                    scale = outS;
                    masks = outM;
                    mags = outG;
                }

                // ---- 共有の列を、元がアトラスで 1 つの区間に収まる単位に分ける (ふつうは列のまま)
                var dupRects = new List<(int x0, int y0, int w, int pi, int ox, int t)>(); // ox = 区間の中での元の左端
                int FindPiece(int sx, int sy, int width) => pieces.FindIndex(q => q.y0 == sy && sx >= q.x0 && sx + width <= q.x0 + q.w) is int i && i >= 0 &&
                                                            scale[i].sx == 1 && scale[i].sy == 1 && masks[i] == 0 && !mags[i] ? i : -1;
                foreach (var sh in shares)
                {
                    int pi = FindPiece(sh.sx, sh.sy, sh.m * B);
                    if (pi >= 0)
                    {
                        dupRects.Add((sh.x0, sh.y0, sh.m * B, pi, sh.sx - pieces[pi].x0, sh.t));
                        continue;
                    }

                    // 元が分かれてしまった (ふつうは起きない): ブロックごとにする
                    bool forward = sh.t == 0 || sh.t == 6 || (sh.t & 1) != 0;
                    for (int k = 0; k < sh.m; k++)
                    {
                        int sx = forward ? sh.sx + k * B : sh.sx + (sh.m - 1 - k) * B;
                        int pk = FindPiece(sx, sh.sy, B);
                        if (pk < 0) throw new InvalidOperationException("shared block source is missing from the atlas");
                        dupRects.Add((sh.x0 + k * B, sh.y0, B, pk, sx - pieces[pk].x0, sh.t));
                    }
                }

                // ---- 棚詰め: 棚の高さ (区間のアトラスでの高さ + のりしろ 2 を圧縮のブロックの倍数に) ごとに分ける。
                // 幅は全体の面積から正方形に近くなるように決める
                int AtlasW(int i) => mags[i] ? pieces[i].w * 2 : (pieces[i].w + scale[i].sx - 1) / scale[i].sx;
                int CellH(int i) => mags[i] ? CellSize(pieces[i].h * 2, fb) : CellFor(pieces[i].h, scale[i].sy);
                long area = pieces.Select((q, i) => (long)(AtlasW(i) + 2) * CellH(i)).Sum();
                int maxW = pieces.Count > 0 ? Enumerable.Range(0, pieces.Count).Max(i => AtlasW(i) + 2) : fb;
                int aw = Math.Max(maxW, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, area)) * 1.05));
                aw = (aw + fb - 1) / fb * fb;
                var rects = new int[(pieces.Count + dupRects.Count) * Stride];
                var rectMasks = new int[pieces.Count + dupRects.Count];
                int Pack(int cellH, int baseY)
                {
                    var order = Enumerable.Range(0, pieces.Count).Where(i => CellH(i) == cellH).OrderByDescending(AtlasW).ToList();
                    var shelfX = new List<int>();
                    foreach (int i in order)
                    {
                        var pc = pieces[i];
                        int pw = AtlasW(i) + 2;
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
                        shelfX[shelf] = Math.Min(aw, (ax + pw + fb - 1) / fb * fb);
                        int o = i * Stride;
                        rects[o] = pc.x0;
                        rects[o + 1] = pc.y0;
                        rects[o + 2] = pc.w;
                        rects[o + 3] = pc.h;
                        rects[o + 4] = ax + 1;
                        rects[o + 5] = baseY + shelf * cellH + 1;
                        rects[o + 6] = ScaleBits(scale[i].sx, scale[i].sy) | (mags[i] ? MagFlag : 0);
                        rectMasks[i] = masks[i];
                    }

                    return shelfX.Count * cellH;
                }

                int atlasH = 0;
                foreach (int ch in Enumerable.Range(0, pieces.Count).Select(CellH).Distinct().OrderByDescending(c => c)) atlasH += Pack(ch, atlasH);

                // 共有するブロック: 元のアトラスでの位置を指す
                for (int d = 0; d < dupRects.Count; d++)
                {
                    var dr = dupRects[d];
                    int o = (pieces.Count + d) * Stride;
                    rects[o] = dr.x0;
                    rects[o + 1] = dr.y0;
                    rects[o + 2] = dr.w;
                    rects[o + 3] = B;
                    rects[o + 4] = rects[dr.pi * Stride + 4] + dr.ox;
                    rects[o + 5] = rects[dr.pi * Stride + 5];
                    rects[o + 6] = dr.t | ReuseFlag;
                }

                var lay = new DiceLayout
                {
                    block = block, atlasWidth = aw, atlasHeight = Math.Max(1, atlasH), workWidth = w, workHeight = h, rects = rects, Reused = dupRects.Count,
                    Shrunk = scale.Count(c => c.sx > 1 || c.sy > 1),
                    Magnified = mags.Count(m => m),
                    masks = masks.Any(m => m != 0) ? rectMasks : null,
                    variantCount = work.Length,
                    gridX = gx, gridY = gy,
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
                    masks = data.diceMasks, variantCount = data.VariantCount,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Shrunk = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ScaleMask) != 0);
                d.Magnified = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & MagFlag) != 0);
                d.Init();
                return d;
            }

            void Init()
            {
                _map = new int[workWidth * workHeight];
                _rectOf = new int[workWidth * workHeight];
                for (int i = 0; i < _rectOf.Length; i++) _rectOf[i] = -1;
                _back = new int[atlasWidth * atlasHeight];
                for (int i = 0; i < _map.Length; i++) _map[i] = -1;
                for (int i = 0; i < _back.Length; i++) _back[i] = -1;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    int x0 = rects[o], y0 = rects[o + 1], w = rects[o + 2], h = rects[o + 3];
                    int ax = rects[o + 4], ay = rects[o + 5], t = rects[o + 6] & 7;
                    int scx = ScaleX(rects[o + 6]), scy = ScaleY(rects[o + 6]), mg = Mag(rects[o + 6]);
                    int mask = MaskOf(r);
                    // 1 つの色違い専用のブロックは、その色違いの表に入れる (共通の表はその色違い以外が使う)
                    int only = mask != 0 && (mask & (mask - 1)) == 0 ? (int)Math.Round(Math.Log(mask, 2)) : -1;
                    int[] map = _map, rof = _rectOf;
                    if (only >= 0)
                    {
                        _altMap ??= new int[Math.Max(variantCount, only + 1)][];
                        _altRect ??= new int[_altMap.Length][];
                        if (_altMap[only] == null)
                        {
                            _altMap[only] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
                            _altRect[only] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
                        }

                        map = _altMap[only];
                        rof = _altRect[only];
                    }

                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int sx = x / scx * mg, sy = y / scy * mg;
                            if (t != 0) Xf(t, w, h, x, y, out sx, out sy);
                            map[(y0 + y) * workWidth + x0 + x] = (ay + sy) * atlasWidth + ax + sx;
                            rof[(y0 + y) * workWidth + x0 + x] = r;
                        }

                    if ((rects[o + 6] & ReuseFlag) != 0) continue; // 共有: アトラスの場所は元のブロックのもの
                    // のりしろも含めて、どの区間のものか
                    int aw2 = (w + scx - 1) / scx * mg, ah2 = (h + scy - 1) / scy * mg;
                    for (int y = -1; y <= ah2; y++)
                        for (int x = -1; x <= aw2; x++)
                        {
                            int px = ax + x, py = ay + y;
                            if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight) continue;
                            _back[py * atlasWidth + px] = r;
                        }
                }
            }

            int[][] _altMap, _altRect; // 色違いごとのブロック: 色違い k 専用の表 (null = なし)

            /// <summary>作業用の画像の画素 → アトラスの画素 (-1 = 描かない)。variant を指定すると、その色違い専用のブロックがあればそちら。</summary>
            public int WorkToAtlas(int x, int y, int variant = 0)
            {
                int i = y * workWidth + x;
                if (_altMap != null && variant >= 0 && variant < _altMap.Length && _altMap[variant] != null && _altMap[variant][i] >= 0) return _altMap[variant][i];
                return _map[i];
            }

            /// <summary>作業用の画像の画素の中心が、色違い variant ではアトラスのどこ (連続座標) に来るか。描かないなら false。</summary>
            public bool WorkToAtlasPos(int x, int y, out Vector2 pos, int variant = 0)
            {
                int i = y * workWidth + x;
                int r = _altRect != null && variant >= 0 && variant < _altRect.Length && _altRect[variant] != null && _altRect[variant][i] >= 0
                    ? _altRect[variant][i] : _rectOf[i];
                pos = r < 0 ? default : AtlasPoint(rects, r, x + 0.5f, y + 0.5f);
                return r >= 0;
            }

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
                int scx = ScaleX(rects[o + 6]), scy = ScaleY(rects[o + 6]);
                int dx = ax - rects[o + 4], dy = ay - rects[o + 5];
                if ((rects[o + 6] & MagFlag) != 0)
                {
                    // 拡大した区間: テクセル 2 × 2 が画素 1 つ (のりしろ −1 はとなりの画素)
                    dx = dx < 0 ? -1 : dx / 2;
                    dy = dy < 0 ? -1 : dy / 2;
                }
                else
                {
                    // 縮小した区間は、テクセルが受け持つ範囲の左下の画素
                    dx *= scx;
                    dy *= scy;
                }

                x = Math.Min(Math.Max(rects[o] + dx, 0), workWidth - 1);
                y = Math.Min(Math.Max(rects[o + 1] + dy, 0), workHeight - 1);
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

                // 縮小した区間: テクセルが受け持つ範囲 (のりしろは外側の範囲。画像の外は端の画素) の平均 (乗算済み。ShrinkError と同じ計算)
                float[][] pm = null;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    int tt = rects[o + 6];
                    if ((tt & ScaleMask) == 0 || (tt & ReuseFlag) != 0) continue;
                    pm ??= Premultiplied(work, w, h);
                    int scx = ScaleX(tt), scy = ScaleY(tt);
                    int aw2 = (rects[o + 2] + scx - 1) / scx, ah2 = (rects[o + 3] + scy - 1) / scy;
                    int tw = aw2 + 2;
                    for (int k = 0; k < work.Length; k++)
                    {
                        var tex = ShrunkTexels(pm[k], w, h, rects[o], rects[o + 1], aw2, ah2, scx, scy);
                        for (int j = -1; j <= ah2; j++)
                            for (int i = -1; i <= aw2; i++)
                            {
                                int px = rects[o + 4] + i, py = rects[o + 5] + j;
                                if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight || _back[py * atlasWidth + px] != r) continue;
                                int q = ((j + 1) * tw + i + 1) * 4;
                                float a = tex[q + 3];
                                res[k][py * atlasWidth + px] = a <= 0 ? default
                                    : new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(tex[q] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(tex[q + 1] / a * 255f), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(tex[q + 2] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
                            }
                    }
                }

                return res;
            }

            /// <summary>「色の差が激しい」とみなす、乗算済み RGBA のどれかのチャンネルの差 (0〜1)。</summary>
            public const float SevereDiff = 0.1f;

            /// <summary>色違いごとの乗算済み RGBA (0〜1、画素 × 4)。</summary>
            public static float[][] Premultiplied(Color32[][] work, int w, int h)
            {
                var res = new float[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var f = res[k] = new float[w * h * 4];
                    var px = work[k];
                    for (int i = 0; i < w * h; i++)
                    {
                        float a = px[i].a / 255f;
                        f[i * 4] = px[i].r / 255f * a;
                        f[i * 4 + 1] = px[i].g / 255f * a;
                        f[i * 4 + 2] = px[i].b / 255f * a;
                        f[i * 4 + 3] = a;
                    }
                }

                return res;
            }

            /// <summary>
            /// 範囲 (x0, y0) から (sx, sy) 分の 1 に縮小 (平均) したテクセル nx × ny と周り 1 つ (画像の外は端の画素) を、乗算済み RGBA で返す
            /// (テクセル (i, j) = [((j + 1) * (nx + 2) + i + 1) * 4])。
            /// </summary>
            static float[] ShrunkTexels(float[] f, int w, int h, int x0, int y0, int nx, int ny, int sx, int sy)
            {
                int tw = nx + 2, th = ny + 2;
                var tex = new float[tw * th * 4];
                for (int j = -1; j <= ny; j++)
                    for (int i = -1; i <= nx; i++)
                    {
                        int o = ((j + 1) * tw + i + 1) * 4;
                        for (int yy = 0; yy < sy; yy++)
                            for (int xx = 0; xx < sx; xx++)
                            {
                                int wx = Math.Min(Math.Max(x0 + i * sx + xx, 0), w - 1), wy = Math.Min(Math.Max(y0 + j * sy + yy, 0), h - 1);
                                int q = (wy * w + wx) * 4;
                                for (int c = 0; c < 4; c++) tex[o + c] += f[q + c];
                            }

                        for (int c = 0; c < 4; c++) tex[o + c] /= sx * sy;
                    }

                return tex;
            }

            /// <summary>
            /// 範囲 (x0, y0, cw, ch) を (sx, sy) 分の 1 に縮小 (平均) し、シェーダーと同じバイリニアで引き伸ばしたときの誤差
            /// (乗算済み RGBA の 2 乗誤差の平均。どちらかが不透明な画素で数え、色違いのうち一番悪いもの)。テクセルの格子は (x0, y0) から。
            /// </summary>
            static float ShrinkError(float[][] pm, int w, int h, int x0, int y0, int cw, int ch, int sx, int sy, out float severeShare)
            {
                int nx = (cw + sx - 1) / sx, ny = (ch + sy - 1) / sy;
                int tw = nx + 2;
                float worst = 0;
                var severe = new bool[cw * ch];
                var counted = new bool[cw * ch];
                foreach (var f in pm)
                {
                    var tex = ShrunkTexels(f, w, h, x0, y0, nx, ny, sx, sy);
                    double err = 0;
                    int n = 0;
                    for (int y = 0; y < ch; y++)
                    {
                        float v = (y + 0.5f) / sy - 0.5f;
                        int j0 = (int)Math.Floor(v);
                        float fy = v - j0;
                        for (int x = 0; x < cw; x++)
                        {
                            float u = (x + 0.5f) / sx - 0.5f;
                            int i0 = (int)Math.Floor(u);
                            float fx = u - i0;
                            int q = ((y0 + y) * w + x0 + x) * 4;
                            int a00 = ((j0 + 1) * tw + i0 + 1) * 4, a10 = a00 + 4, a01 = a00 + tw * 4, a11 = a01 + 4;
                            float e = 0, ra = 0, dmax = 0;
                            for (int c = 0; c < 4; c++)
                            {
                                float r = (tex[a00 + c] * (1 - fx) + tex[a10 + c] * fx) * (1 - fy) + (tex[a01 + c] * (1 - fx) + tex[a11 + c] * fx) * fy;
                                if (c == 3) ra = r;
                                float d = r - f[q + c];
                                e += d * d;
                                dmax = Math.Max(dmax, Math.Abs(d));
                            }

                            if (f[q + 3] <= 0 && ra < 0.75f / 255f) continue;
                            err += e;
                            n++;
                            counted[y * cw + x] = true;
                            if (dmax > SevereDiff) severe[y * cw + x] = true;
                        }
                    }

                    if (n > 0) worst = Math.Max(worst, (float)(err / (n * 4.0)));
                }

                int nc = 0, ns = 0;
                for (int i = 0; i < counted.Length; i++)
                {
                    if (!counted[i]) continue;
                    nc++;
                    if (severe[i]) ns++;
                }

                severeShare = nc > 0 ? ns / (float)nc : 0f;
                return worst;
            }

            public void WriteTo(SvcSetData data)
            {
                data.diceBlock = block;
                data.diceRects = rects;
                data.diceMasks = masks;
                if (data.report != null)
                {
                    data.report.gridOffsetX = gridX;
                    data.report.gridOffsetY = gridY;
                }
            }
        }
    }
}
