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
        public const string BuilderVersion = "0.11.0";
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

            /// <summary>インデックス画像 (Sprite) のパス。</summary>
            public string indexPath;

            internal List<Vector2[]> newIndexOutline;
            internal bool newIndex;
            internal (SpriteVariantBuildSettings settings, float ppu, Vector2 pivot) newIndexInfo;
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
                s_pendingIndex.Clear();
                if (s_showProgress) EditorUtility.ClearProgressBar();
                s_showProgress = false;
            }

            // 新しく作ったインデックスに、元画像の本当の形 (アルファ) から作った輪郭と Physics Shape を設定する
            // (インデックスの A にはアルファではなくパレット Y が入っているため、Unity の自動生成では正しい形にならない)
            var created = results.Where(r => r.error == null && r.newIndex).ToList();
            if (created.Count > 0)
            {
                AssetDatabase.StartAssetEditing();
                try
                {
                    foreach (var r in created)
                    {
                        if (!(AssetImporter.GetAtPath(r.indexPath) is TextureImporter ti)) continue;
                        ConfigureIndexImporter(ti, r.newIndexInfo.settings, r.newIndexInfo.ppu, r.newIndexInfo.pivot, true);
                        IndexSpriteUtil.ApplyOutline(ti, r.newIndexOutline);
                        ti.SaveAndReimport();
                    }
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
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

            string indexPath = IndexPathFor(path);

            // ---- 更新不要なら飛ばす
            var inputHash = ComputeInputHash(sourcePaths, settings, variantNames);
            if (settings.HasBase)
            {
                // ベースが作り直されたら、こちらも作り直す
                string basePath = AssetDatabase.GUIDToAssetPath(settings.baseSetGuid);
                if (!string.IsNullOrEmpty(basePath) && SvcSetFile.TryReadInputHash(basePath, out var baseHash))
                    HashUtilities.AppendHash(ref baseHash, ref inputHash);
            }

            bool indexReady = settings.HasBase || File.Exists(indexPath);
            if (options.skipIfUpToDate && indexReady && SvcSetFile.TryReadInputHash(path, out var oldHash) && oldHash == inputHash)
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

            if (data.IsAddOn)
            {
                // 追加の色違い: インデックスはベースのものを参照するだけ
                res.indexPath = SpriteVariantSetImporter.ResolveIndexPath(AssetDatabase.GUIDToAssetPath(data.baseSetGuid), data);
                SvcSetFile.Write(path, data);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                res.data = data;
                res.log = log + Describe(data);
                if (options.logResult)
                    Debug.Log($"[SpriteVariantCompressor] {Path.GetFileName(path)} ({sw.Elapsed.TotalSeconds:F1}s)\n{res.log}");
                return;
            }

            // ---- インデックスは普通の画像 (<名前>_Index.png) として書き出す。
            // インポート設定 (Physics Shape、Skinning、Pivot など) は利用者が自由に変えられ、作り直しても保たれる
            var ti = AssetImporter.GetAtPath(indexPath) as TextureImporter;
            File.WriteAllBytes(indexPath, TextureUtil.EncodePng(data.indexPixels, data.indexWidth, data.indexHeight));
            if (ti != null)
            {
                ConfigureIndexImporter(ti, settings, data.pixelsPerUnit, data.pivot, false);
                ti.SaveAndReimport();
            }
            else
            {
                // 初回は .meta が無いので、インポート直前 (SpriteVariantIndexPostprocessor) で設定する
                s_pendingIndex[indexPath] = (settings, data.pixelsPerUnit, data.pivot);
                res.newIndex = true;
                res.newIndexInfo = (settings, data.pixelsPerUnit, data.pivot);
                res.newIndexOutline = data.indexOutline;
            }

            AssetDatabase.ImportAsset(indexPath, ImportAssetOptions.ForceUpdate);
            res.indexPath = indexPath;
            data.indexFile = Path.GetFileName(indexPath);
            data.indexGuid = ti != null ? AssetDatabase.AssetPathToGUID(indexPath) : "";

            SvcSetFile.Write(path, data);
            // 0.9 で別ファイルにしていた画像本体 (.svcdata) が残っていれば消す
            string oldData = Path.ChangeExtension(path, "svcdata");
            if (File.Exists(oldData)) AssetDatabase.DeleteAsset(oldData);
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
                int G = bi != null ? bi.data.gridSize : Mathf.Clamp(settings.gridSize, 4, 128);

                // ---------------------------------------------------------- 線対称
                // 色違い k を「そのまま側 (2k)」と「反転側 (2k+1)」の 2 枚にする。どちらも広い側だけを残した画像で、
                // 反転側は対称線で折り返した画像。以後は 2K 枚の色違いとして普通に作る (インデックスは広い側だけ)。
                int K0 = K;
                var orig = src;
                var mir = new MirrorDetector.Result();
                RectInt keepRect = new RectInt(0, 0, W, H);
                int mirrorLo = 0, mirrorHi = -1; // 反転側で描く範囲 (元画像の座標。縦の対称線なら x、横なら y)
                string mirrorNote = null;
                if (bi != null)
                {
                    if (bi.data.IsMirrored)
                    {
                        mir = new MirrorDetector.Result { axis = (MirrorDetector.Axis)bi.data.mirrorAxis, sum = bi.data.mirrorSum, score = bi.data.mirrorScore };
                    }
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

                if (mir.axis != MirrorDetector.Axis.None)
                {
                    bool vert = mir.axis == MirrorDetector.Axis.Vertical;
                    int n = vert ? W : H, A = mir.sum;
                    int e = Math.Min(n - 1, A / 2), st = Math.Max(0, (A + 1) / 2); // 左 (下) 側 0..e / 右 (上) 側 st..n-1
                    bool keepLow = e + 1 >= n - st;
                    // そのまま側は広い側に加えて、対称線の向こうへ 1 画素はみ出して残す (バイリニアで継ぎ目が透けないように)
                    int o0 = keepLow ? 0 : Math.Max(0, st - 1), o1 = keepLow ? Math.Min(n - 1, e + 1) : n - 1;
                    // 反転側で描く範囲: 広い側のうち、相手 (A − c) が画像の中にあり、対称線上ではない画素。
                    // 範囲外はシェーダーで透明にする (反転すると画像の外にはみ出す / 対称線上を二重に描くため)
                    mirrorLo = keepLow ? Math.Max(0, A - n + 1) : (A % 2 == 0 ? A / 2 + 1 : st);
                    mirrorHi = keepLow ? (A % 2 == 0 ? A / 2 - 1 : e) : Math.Min(n - 1, A);
                    keepRect = vert ? new RectInt(o0, 0, o1 - o0 + 1, H) : new RectInt(0, o0, W, o1 - o0 + 1);
                    var views = new Color32[2 * K0][];
                    for (int k = 0; k < K0; k++)
                    {
                        var a = new Color32[W * H];
                        var b = new Color32[W * H];
                        var o = orig[k];
                        for (int y = 0; y < H; y++)
                            for (int x = 0; x < W; x++)
                            {
                                int i = y * W + x, c = vert ? x : y;
                                if (c < o0 || c > o1) continue;
                                a[i] = o[i];
                                if (c >= mirrorLo && c <= mirrorHi)
                                {
                                    int m = A - c;
                                    b[i] = o[vert ? y * W + m : m * W + x];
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


                // ---------------------------------------------------------- crop
                RectInt crop = keepRect;
                if (bi != null) crop = bi.data.report.indexRect;
                else if (settings.cropToContent)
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

                // 幅・高さを 4 の倍数に広げる (PC 向けの BC7 などブロック圧縮のため)。インデックスは普通の画像として書き出す
                if (bi == null) crop = AlignTo4(crop, W, H);

                int cw = crop.width, ch = crop.height, N = cw * ch;

                // 線対称: 反転側 (奇数の段) の、シェーダーで透明にされる画素は描かれないので気にしなくてよい
                float[] care = null;
                if (mir.axis != MirrorDetector.Axis.None)
                {
                    care = new float[N * K];
                    bool vertAxis = mir.axis == MirrorDetector.Axis.Vertical;
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                        {
                            int p = y * cw + x, c = vertAxis ? x + crop.x : y + crop.y;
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
                if (settings.detectDifferences && K >= 2 && bi == null)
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
                    string pkey = BuildCache.Key("proj", BuildCache.Hash(e.Nodes), BuildCache.Hash(X), BuildCache.Hash(gw), cw, ch,
                        settings.smoothness, settings.smoothIterations, settings.useGpu);
                    if (BuildCache.TryGet(pkey, out float[] cachedUv)) return (float[])cachedUv.Clone();
                    var r = ProjectUnique(e, X, N, D, src, crop, W, gw, settings.useGpu);
                    e.Smooth(X, cw, ch, r, settings.smoothness, settings.smoothIterations,
                        t => Progress(SVCLoc.T("地図をなめらかに中", "Smoothing index"), 0.45f + 0.2f * t), gw);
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
                var fmt = TextureUtil.ToTextureFormat(settings.indexBlock);
                int BS = (int)settings.indexBlock;
                float toByte = 255f / (G - 1);
                float toGrid = (G - 1) / 255f;
                int nbx = (cw + BS - 1) / BS, nby = (ch + BS - 1) / BS;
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
                    var be = new double[nbx * nby];
                    System.Threading.Tasks.Parallel.For(0, nby, by =>
                    {
                        for (int y = by * BS; y < Math.Min(ch, by * BS + BS); y++)
                            for (int x = 0; x < cw; x++)
                            {
                                int p = y * cw + x;
                                be[by * nbx + x / BS] += evalSom.Error(dec[p].r * toGrid, dec[p].a * toGrid, X, p * D, gw, p);
                            }
                    });
                    return be;
                }

                // 入力を 1 つ試し、良くなったブロックだけ採用する
                int TryInput(float[] inF)
                {
                    for (int i = 0; i < N * 2; i++) inF[i] = Mathf.Clamp(inF[i], 0, G - 1);
                    var idx = Quantize(inF);
                    var dec = TextureUtil.CompressAndDecode(idx, cw, ch, fmt, settings.compressionQuality, out _, out _);
                    if (dec == null) return 0;
                    var be = BlockErrors(dec);
                    int won = 0;
                    for (int b = 0; b < be.Length; b++)
                    {
                        if (be[b] >= bestE[b] * 0.999) continue;
                        bestE[b] = be[b];
                        won++;
                        int bx = b % nbx, by = b / nbx;
                        for (int y = by * BS; y < Math.Min(ch, by * BS + BS); y++)
                            for (int x = bx * BS; x < Math.Min(cw, bx * BS + BS); x++)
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
                    System.Threading.Tasks.Parallel.For(0, nbx * nby, b =>
                    {
                        int bx = b % nbx, by = b / nbx;
                        var cand = new List<(float u, float v)>();
                        var seen = new HashSet<int>();
                        for (int y = by * BS; y < Math.Min(ch, by * BS + BS); y++)
                            for (int x = bx * BS; x < Math.Min(cw, bx * BS + BS); x++)
                            {
                                var c = dec[y * cw + x];
                                if (seen.Add(c.r | (c.a << 8))) cand.Add((c.r * toGrid, c.a * toGrid));
                            }

                        for (int y = by * BS; y < Math.Min(ch, by * BS + BS); y++)
                            for (int x = bx * BS; x < Math.Min(cw, bx * BS + BS); x++)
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
                        decoded = TextureUtil.CompressAndDecode(index, cw, ch, fmt, settings.compressionQuality, out err, out _);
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
                    var check = TextureUtil.CompressAndDecode(index, cw, ch, fmt, settings.compressionQuality, out _, out _);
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
                bool sharePal = bi == null && mir.axis != MirrorDetector.Axis.None && settings.mirrorSharePalette;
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
                float errThr = settings.errorTileThreshold;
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
                if (slots.Count > 0)
                {
                    atlasCols = Mathf.CeilToInt(Mathf.Sqrt(slots.Count));
                    atlasRows = (slots.Count + atlasCols - 1) / atlasCols;
                    int aw = atlasCols * T, ah = atlasRows * T;
                    atlasPx = new Color32[aw * ah];
                    for (int si = 0; si < slots.Count; si++)
                    {
                        var (k, tx, ty) = slots[si];
                        int cx = si % atlasCols, cy = si / atlasCols;
                        for (int y = 0; y < T; y++)
                            for (int x = 0; x < T; x++)
                            {
                                int sx = Math.Min(crop.x + tx * T + x, W - 1);
                                int sy = Math.Min(crop.y + ty * T + y, H - 1);
                                atlasPx[(cy * T + y) * aw + cx * T + x] = src[k][sy * W + sx];
                            }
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
                    sourceWidth = W,
                    sourceHeight = H,
                    indexRect = crop,
                    indexFormat = bi != null ? SVCLoc.T("ベースと共通 ", "shared with base ") + bi.data.indexBlock : settings.indexBlock.ToString(),
                    indexBytes = bi != null ? 0 : TextureUtil.AstcBytes(cw, ch, settings.BlockSize),
                    paletteBytes = (long)G * G * (sharePal ? K0 : K) * 4,
                    overlayFormat = settings.overlayBlock.ToString(),
                    overlayTiles = slots.Count,
                    overlayBytes = slots.Count > 0
                        ? TextureUtil.AstcBytes(atlasCols * T, atlasRows * T, (int)settings.overlayBlock) + (long)tilesX * tilesY * K
                        : 0,
                    decodedIndexUsed = usedDecodedF,
                    baselineFormat = settings.baselineBlock.ToString(),
                    baselineBytesTotal = K0 * TextureUtil.AstcBytes(W, H, (int)settings.baselineBlock),
                    mirror = mirrorNote != null && shareNote != null ? mirrorNote + SVCLoc.T("、", ", ") + shareNote : mirrorNote ?? (mir.axis != MirrorDetector.Axis.None ? SVCLoc.T("線対称 (ベースと共通)", "Mirrored (shared with base)") : ""),
                };

                if (settings.measureQuality)
                {
                    Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.8f);
                    report.measured = true;
                    report.psnr = new float[K0];
                    if (mir.axis != MirrorDetector.Axis.None)
                        System.Threading.Tasks.Parallel.For(0, K0, k =>
                            report.psnr[k] = Quality.PsnrReconstructionMirror(orig[k], W, H, crop, decodedF, paletteF, G, k, overlay, (int)mir.axis, mir.sum, mirrorLo, mirrorHi));
                    else
                        System.Threading.Tasks.Parallel.For(0, K, k =>
                            report.psnr[k] = Quality.PsnrReconstruction(src[k], W, H, crop, decodedF, paletteF, G, k, overlay));
                }

                Lap("quality");
                if (settings.measureBaseline)
                {
                    report.baselineMeasured = true;
                    report.baselinePsnr = new float[K0];
                    var baseFmt = TextureUtil.ToTextureFormat(settings.baselineBlock);
                    for (int k = 0; k < K0; k++)
                    {
                        report.baselinePsnr[k] = BaselinePsnr(sourcePaths[k], orig[k], W, H, baseFmt, settings.compressionQuality);
                        Progress(SVCLoc.T("比較用の圧縮を計測中", "Measuring baseline"), 0.82f + 0.12f * (k + 1) / K0);
                    }
                }

                Lap("baseline");
                report.notes = usedDecodedF ? "" : SVCLoc.T("ASTC の展開結果を取得できず、圧縮前の座標で推定しました。",
                    "Could not decode ASTC; palettes were solved against uncompressed coordinates.");

                // ---------------------------------------------------------- 書き出す内容
                GetSpriteInfo(sources[0], W, H, out Vector2 pivotPx, out float ppu);
                if (bi != null)
                {
                    ppu = bi.data.pixelsPerUnit;
                    pivotPx = new Vector2(bi.data.pivot.x * cw + crop.x, bi.data.pivot.y * ch + crop.y);
                }

                var data = new SvcSetData
                {
                    baseSetGuid = bi?.guid,
                    baseInputHash = bi?.data.inputHash,
                    indexGuid = bi?.data.indexGuid,
                    indexFile = bi?.data.indexFile,
                    gridSize = G,
                    variantNames = variantNames.ToArray(),
                    indexWidth = cw,
                    indexHeight = ch,
                    pixelsPerUnit = ppu,
                    pivot = new Vector2((pivotPx.x - crop.x) / cw, (pivotPx.y - crop.y) / ch),
                    overlayTileSize = T,
                    overlayTilesX = tilesX,
                    overlayTilesY = tilesY,
                    overlayColumns = atlasCols,
                    overlayTiles = slots.Count,
                    atlasWidth = atlasCols * T,
                    atlasHeight = atlasRows * T,
                    indexBlock = bi != null ? bi.data.indexBlock : settings.indexBlock,
                    overlayBlock = settings.overlayBlock,
                    compressionQuality = settings.compressionQuality,
                    standaloneUseBC7 = settings.standaloneUseBC7,
                    sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                    sourcePaths = sourcePaths.ToArray(),
                    settings = settings,
                    report = report,
                    builderVersion = BuilderVersion,
                    indexPixels = indexF,
                    indexOutline = bi != null ? null : TextureUtil.GenerateOutline(UnionAlpha(src, crop, W), cw, ch),
                    palettePng = sharePal ? TextureUtil.EncodePng(EvenRows(paletteF, G, K0), G, G * K0) : TextureUtil.EncodePng(paletteF, G, G * K),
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

                if (d.report.sourceWidth != W || d.report.sourceHeight != H)
                    throw new InvalidOperationException(SVCLoc.T(
                        $"画像サイズがベースのセットと違います (ベース {d.report.sourceWidth}x{d.report.sourceHeight} / 追加 {W}x{H})",
                        $"Image size differs from the base set (base {d.report.sourceWidth}x{d.report.sourceHeight} / add-on {W}x{H})"));
                string indexPath = SpriteVariantSetImporter.ResolveIndexPath(path, d);
                var tex = indexPath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(indexPath) : null;
                if (tex == null)
                    throw new InvalidOperationException(SVCLoc.T("ベースのインデックス画像が見つかりません: ", "Base index image not found: ") + indexPath);
                var px = TextureUtil.ReadSourcePixels(tex, out int iw, out int ih);
                if (iw != d.indexWidth || ih != d.indexHeight)
                    throw new InvalidOperationException(SVCLoc.T("ベースのインデックス画像の大きさが記録と違います。ベースを作り直してください: ",
                        "The base index image size does not match. Rebuild the base: ") + indexPath);
                var dec = TextureUtil.CompressAndDecode(px, iw, ih, TextureUtil.ToTextureFormat(d.indexBlock), d.compressionQuality, out string err);
                if (dec == null) throw new InvalidOperationException("ASTC: " + err);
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
                    Quality.Lookup(palette, G, k, decoded[p].r * toGrid, decoded[p].a * toGrid, out float r, out float g, out float b, out float a);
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
                    Quality.Lookup(palette, G, k, decoded[p].r * toGrid, decoded[p].a * toGrid, out float r, out float g, out float b, out float a);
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
            sb.Append(SVCLoc.T("容量: ", "Size: ")).Append($"{r.TotalBytes:N0} B (index {r.indexBytes:N0} + palette {r.paletteBytes:N0} + overlay {r.overlayTiles} tiles {r.overlayBytes:N0})");
            if (r.baselineBytesTotal > 0) sb.Append($" / {r.baselineFormat}×{d.VariantCount} {r.baselineBytesTotal:N0} B = {r.SizeRatio * 100:F1}%");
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
        static readonly Dictionary<string, float> s_baselineCache = new Dictionary<string, float>();

        static float BaselinePsnr(string sourcePath, Color32[] px, int w, int h, TextureFormat fmt, int quality)
        {
            string key = $"{AssetDatabase.GetAssetDependencyHash(sourcePath)}|{fmt}|{quality}";
            if (s_baselineCache.TryGetValue(key, out float v)) return v;
            var b = TextureUtil.CompressAndDecode(px, w, h, fmt, quality, out string err);
            if (b == null)
            {
                Debug.LogWarning("[SpriteVariantCompressor] baseline: " + err);
                return float.NaN;
            }

            v = Quality.PsnrStraight(px, b);
            if (s_baselineCache.Count > 4096) s_baselineCache.Clear();
            s_baselineCache[key] = v;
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

        // ------------------------------------------------------------------ インデックス画像
        static readonly Dictionary<string, (SpriteVariantBuildSettings settings, float ppu, Vector2 pivot)> s_pendingIndex =
            new Dictionary<string, (SpriteVariantBuildSettings, float, Vector2)>();

        /// <summary>.svcset に対応するインデックス画像のパス (<名前>_Index.png)。</summary>
        public static string IndexPathFor(string svcsetPath) =>
            $"{Path.GetDirectoryName(svcsetPath)?.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(svcsetPath)}_Index.png";

        internal static bool TryTakePendingIndex(string path, out (SpriteVariantBuildSettings settings, float ppu, Vector2 pivot) info)
        {
            if (!s_pendingIndex.TryGetValue(path, out info)) return false;
            s_pendingIndex.Remove(path);
            return true;
        }

        /// <summary>
        /// インデックス画像のインポート設定。first = true なら Sprite の形 (Pivot・PPU・メッシュ) も初期化する。
        /// それ以外は表示に必要な項目 (色空間・フィルタ・圧縮形式など) だけを設定し、利用者の設定は残す。
        /// </summary>
        public static void ConfigureIndexImporter(TextureImporter ti, SpriteVariantBuildSettings settings, float ppu, Vector2 pivot, bool first)
        {
            ti.textureType = TextureImporterType.Sprite;
            if (first)
            {
                ti.spriteImportMode = SpriteImportMode.Single;
                ti.spritePixelsPerUnit = ppu;
                var ts = new TextureImporterSettings();
                ti.ReadTextureSettings(ts);
                ts.spriteMeshType = SpriteMeshType.FullRect; // A はアルファではないので Tight の自動生成は使えない
                ts.spriteAlignment = (int)SpriteAlignment.Custom;
                ts.spritePivot = pivot;
                ts.spriteExtrude = 0;
                ts.spriteGenerateFallbackPhysicsShape = true;
                ti.SetTextureSettings(ts);
            }

            // ここから下はシェーダーが正しく読むために必須
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false; // true だと透明部分の RGB (= パレット X) が書き換えられる
            ti.mipmapEnabled = false;
            ti.filterMode = FilterMode.Point;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.isReadable = false;

            var size = ti.GetDefaultPlatformTextureSettings();
            int maxSize = 32;
            ti.GetSourceTextureWidthAndHeight(out int w, out int h);
            while (maxSize < Math.Max(w, h) && maxSize < 16384) maxSize *= 2;
            size.maxTextureSize = Math.Max(size.maxTextureSize, maxSize);
            size.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SetPlatformTextureSettings(size);

            var astc = TextureUtil.ToImporterFormat(settings.indexBlock);
            foreach (var platform in new[] { "Android", "iPhone", "tvOS", "VisionOS" })
            {
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform, overridden = true, format = astc, maxTextureSize = size.maxTextureSize,
                    compressionQuality = settings.compressionQuality, textureCompression = TextureImporterCompression.Compressed,
                });
            }

            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = "Standalone", overridden = settings.standaloneUseBC7, format = TextureImporterFormat.BC7,
                maxTextureSize = size.maxTextureSize, compressionQuality = settings.compressionQuality,
                textureCompression = TextureImporterCompression.CompressedHQ,
            });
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

        /// <summary>範囲の幅・高さを 4 の倍数に広げる (画像の中に収まる範囲で)。</summary>
        static RectInt AlignTo4(RectInt r, int W, int H)
        {
            (int start, int size) Axis(int start, int size, int limit)
            {
                int need = (size + 3) / 4 * 4 - size;
                int grow = Math.Min(need, limit - (start + size));
                size += grow;
                need -= grow;
                grow = Math.Min(need, start);
                start -= grow;
                size += grow;
                return (start, size);
            }

            var (x, w) = Axis(r.x, r.width, W);
            var (y, h) = Axis(r.y, r.height, H);
            return new RectInt(x, y, w, h);
        }
    }
}
