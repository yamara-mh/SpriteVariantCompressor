using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // カラーシフトのセットに、あとから色違いを足す (追加の色違い)。基準の絵はベースのセットのもの (Sprite・インデックス) を使い、
    // このセットはカラーシフト区画だけを持つ。インデックスには何も足せないので、専用のブロックは作れない。
    public static partial class SpriteVariantBuilder
    {
        const float AddOnLooseWeight = 0.1f; // 地図で表せない所の画素の重み (そこに引きずられて、まわりの色がずれないように)
        const int AddOnRounds = 3;
        const float AddOnBadShare = 0.05f;   // 地図で表せない所がこれより多ければ、ベースに入れて作り直すことを勧める

        /// <summary>縮小したあとの元画像 (カラーシフト)。ds = 縮小率 (1 = 縮小しない)。</summary>
        static Color32[][] ShrinkForShift(Color32[][] full, int fullW, int fullH, SpriteVariantBuildSettings scale, List<SVCRetouch> retouch, bool alpha, out float ds, out int W, out int H)
        {
            (W, H) = (fullW, fullH);
            ds = Mathf.Clamp(scale.downscale, 0.1f, 1f);
            if (ds >= 0.999f)
            {
                ds = 1f;
                return full;
            }

            int K = full.Length;
            Downscaler.easu = scale.filterMode == SVCFilter.Easu;
            Downscaler.shape = true;
            Downscaler.linearBlend = UnityEditor.PlayerSettings.colorSpace == ColorSpace.Linear;
            var pm = full.Select(Downscaler.Premul).ToArray();
            float[][] weight = null;
            if (EdgeSmooth.Enabled && Downscaler.easu && scale.downscaleMethod != SVCDownscale.Nearest)
            {
                weight = new float[K][];
                for (int k = 0; k < K; k++) pm[k] = EdgeSmooth.Apply(pm[k], fullW, fullH, out _, out weight[k], keep: Retouch.Keep(fullW, fullH, retouch, k));
            }

            var src = Downscaler.Apply(pm, weight, fullW, fullH, ds, scale.downscaleMethod, out W, out H);
            if (!alpha)
                foreach (var p in src)
                    for (int i = 0; i < p.Length; i++) p[i].a = 255;
            return src;
        }

        /// <summary>追加の色違いのベース (をたどった一番元) のセット。</summary>
        static SvcSetData RootSet(string guid, out string rootGuid)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットが見つかりません (GUID ", "Base set not found (GUID ") + guid + ")");
                var d = SvcSetFile.Read(path);
                rootGuid = guid;
                if (!d.IsAddOn) return d;
                guid = d.baseSetGuid;
            }

            throw new InvalidOperationException(SVCLoc.T("ベースのセットのたどりが深すぎます", "Base set chain is too deep"));
        }

        /// <summary>
        /// カラーシフトの追加の色違い。返すデータには、画質を測るためにベースのインデックスを借りて入れてある。書き出す前に ReturnBorrowedIndex で外す。
        /// </summary>
        static SvcSetData BuildSharedAddOn(IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Progress(SVCLoc.T("元画像を読み込み中", "Reading sources"), 0.01f);
            var root = RootSet(settings.baseSetGuid, out string rootGuid);
            if (!root.IsShared) throw new InvalidOperationException(SVCLoc.T("ベースのセットがカラーシフトではありません", "The base set does not use Color Shift"));
            if (!string.IsNullOrEmpty(settings.subAssetPattern)) throw new InvalidOperationException(SVCLoc.T("「カラーシフト」は複数の Sprite を入れるセットでは使えません", "\"Color Shift\" cannot be used with sub-assets"));
            var bs = root.settings;
            int K = sources.Count, fullW = 0, fullH = 0;
            var full = new Color32[K][];
            bool alpha = root.sharedAlpha;
            for (int k = 0; k < K; k++)
            {
                full[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                if (k == 0) (fullW, fullH) = (w, h);
                else if (w != fullW || h != fullH) throw new InvalidOperationException(SVCLoc.T($"画像サイズが違います: {sources[k].name} は {w}x{h} (1 枚目は {fullW}x{fullH})", $"Image size differs: {sources[k].name} is {w}x{h} (first is {fullW}x{fullH})"));
                full[k] = AntiAlias.Source(Retouch.Apply(full[k], w, h, settings.retouch, k), w, h, sources[k], settings, k);
            }

            bool seeThrough = full.Any(p => p.Any(c => c.a < 255));
            var src = ShrinkForShift(full, fullW, fullH, bs, settings.retouch, seeThrough, out float ds, out int W, out int H);
            int bw = root.report.sourceWidth, bh = root.report.sourceHeight;
            if (W != bw || H != bh)
                throw new InvalidOperationException(SVCLoc.T(
                    $"画像サイズがベースのセットと違います (ベース {bw / ds:0}x{bh / ds:0} / 追加 {fullW}x{fullH})",
                    $"Image size differs from the base set (base {bw / ds:0}x{bh / ds:0} / add-on {fullW}x{fullH})"));

            // ---------------------------------------------------------- 実際に描かれる基準の絵 (ベースのセットを描き戻したもの)
            var drawn = SVCRender.RenderVariant(root, root.sharedBase, 1, out int dw, out int dh, workScale: true);
            if (drawn == null || dw < W || dh < H)
                throw new InvalidOperationException(SVCLoc.T("ベースのセットを描き戻せません。ベースを作り直してください。", "Could not draw the base set. Rebuild the base."));
            if (dw != W || dh != H) drawn = CropCorner(drawn, dw, W, H);
            var A = ToRgb(drawn);
            bool useAlpha = alpha || seeThrough;
            var aA = useAlpha ? alpha ? ToAlpha(drawn) : Enumerable.Repeat(1f, W * H).ToArray() : null;
            var rgb = src.Select(ToRgb).ToArray();
            var al = src.Select(p => useAlpha ? ToAlpha(p) : null).ToArray();
            log.AppendLine($"  read and draw the base: {sw.Elapsed.TotalSeconds:F2}s");

            // ---------------------------------------------------------- 地図。1 枚 / 白さの係数を足した 2 枚を試し、2 枚の方がよいときだけ 2 枚にする
            int f = SVCFormats.Block(root.indexBlock), B = Math.Max(16, (SharedBlockTexels + f - 1) / f * f);
            int gx = (W + B - 1) / B, gy = (H + B - 1) / B;
            var truth = rgb.Select((p, k) => ToRgba(p, al[k])).ToArray();
            // 許容誤差: ベースで専用のブロックにする基準 + 圧縮だけで出る誤差 (ここでは圧縮したあとの基準の絵に当てるので、必ず出る)
            var allow = new float[K][];
            int aw = (W + f - 1) / f * f, ah = (H + f - 1) / f * f;
            for (int k = 0; k < K; k++)
            {
                var dec = SVCFormats.CompressIndex(PadEdge(src[k], W, H, aw, ah), aw, ah, root.indexBlock, Math.Min(settings.compressionQuality, 50), out string cerr, out _);
                if (dec == null) throw new InvalidOperationException(root.indexBlock + ": " + cerr);
                dec = CropCorner(dec, aw, W, H);
                float tol = Mathf.Clamp(bs.sharedTolerance, 1, 50) / 100f, noise = 2f * Mathf.Clamp01(bs.noiseTolerance);
                allow[k] = BlockScore(Flip.Map(truth[k], ToRgba(ToRgb(dec), useAlpha ? ToAlpha(dec) : null), W, H), W, H, B, gx, gy).Select(v => tol + v * noise).ToArray();
            }

            (Color32[][] maps, float[][] weights, int nx, int ny, double error, float bad, float cell) Solve(bool white, float from, float to)
            {
                float limit = H / (4096f / (K * (white ? 2 : 1)) - 2);
                if (limit <= 0) throw new InvalidOperationException(SVCLoc.T("色違いが多すぎます", "Too many variants"));
                float cell = Mathf.Max(settings.MapCell * (white ? 1.4142f : 1f), limit);
                var maps = new Color32[K][];
                var weights = new float[K][];
                int nx = 0, ny = 0, badBlocks = 0, used = 0;
                double error = 0;
                var none = new bool[W * H];
                for (int k = 0; k < K; k++)
                {
                    var weight = FitWeight(none, aA, al[k]);
                    float[] score = null;
                    double best = double.MaxValue;
                    for (int round = 0; round < AddOnRounds; round++)
                    {
                        Progress(SVCLoc.T($"カラーシフト区画を作成中 ({variantNames[k]})", $"Fitting the color shift grid ({variantNames[k]})"), Mathf.Lerp(from, to, (k + round / (float)AddOnRounds) / K));
                        var w = weight;
                        if (round > 0)
                        {
                            var last = score;
                            w = weight.Select((v, i) => last[i / W / B * gx + i % W / B] > allow[k][i / W / B * gx + i % W / B] ? v * AddOnLooseWeight : v).ToArray();
                        }

                        var map = FitMap(A, rgb[k], w, W, H, cell, white, out nx, out ny);
                        score = BlockScore(Flip.Map(truth[k], ToRgba(Predict(map, nx, ny, A, W, H), alpha ? aA : null), W, H), W, H, B, gx, gy);
                        double e = score.Select((v, i) => (double)Math.Max(0, v - allow[k][i]) + v * 0.1).Sum();
                        if (e >= best) break;
                        best = e;
                        (maps[k], weights[k]) = (map, w);
                        if (!score.Where((v, i) => v > allow[k][i]).Any()) break;
                    }

                    maps[k] = KeepContrast(maps[k], A, rgb[k], weights[k], W, H, nx, ny, white);
                    var final = BlockScore(Flip.Map(truth[k], ToRgba(Predict(maps[k], nx, ny, A, W, H), alpha ? aA : null), W, H), W, H, B, gx, gy);
                    error += best;
                    badBlocks += final.Where((v, i) => v > allow[k][i]).Count();
                    used += gx * gy;
                }

                log.AppendLine($"  {(white ? "2 maps" : "1 map")}, {cell:F1} px: {badBlocks / (float)used:P1} of blocks beyond the grid");
                return (maps, weights, nx, ny, error, badBlocks / (float)used, cell);
            }

            var plan = Solve(false, 0.05f, 0.4f);
            bool two = false;
            if (plan.bad > 0.02f || plan.error > ShiftTwoMapsMinError * gx * gy * K)
            {
                var p2 = Solve(true, 0.4f, 0.75f);
                if (p2.error < plan.error * ShiftTwoMapsGain) (plan, two) = (p2, true);
            }

            int layers = two ? 2 : 1;
            Color32[] SolveMaps(float smooth, int nxF, int nyF)
            {
                var all = new Color32[nxF * nyF * K * layers];
                for (int k = 0; k < K; k++)
                {
                    var m = smooth == MapSmooth && nxF == plan.nx && nyF == plan.ny ? plan.maps[k]
                        : KeepContrast(FitMap(A, rgb[k], plan.weights[k], W, H, nxF, nyF, two, smooth), A, rgb[k], plan.weights[k], W, H, nxF, nyF, two, smooth);
                    for (int l = 0; l < layers; l++) Array.Copy(m, l * nxF * nyF, all, (l * K + k) * nxF * nyF, nxF * nyF);
                }

                return all;
            }


            // ---------------------------------------------------------- 並べ方: ベースのうち、基準の絵を描くときに使う区間だけ (専用のブロックは描かない)
            const int S7 = DiceLayout.Stride;
            int rectsN = root.diceRects == null ? 0 : root.diceRects.Length / S7;
            bool Has(int[] a, int n) => a != null && a.Length >= n;
            var keep = Enumerable.Range(0, rectsN).Where(r => !root.IsOwnBlock(r)).ToArray();
            int[] Pick(int[] a, int n) => Has(a, rectsN * n) && rectsN > 0 ? keep.SelectMany(r => a.Skip(r * n).Take(n)).ToArray() : null;

            var br = root.report;
            var report = new SpriteVariantReport
            {
                sourceWidth = W, sourceHeight = H, indexRect = br.indexRect, downscale = ds,
                indexFormat = SVCLoc.T("ベースと共通 ", "shared with base ") + root.indexBlock, indexBytes = 0,
                baselineFormat = settings.baselineBlock.ToString(), baselineBytesTotal = K * SVCFormats.Bytes(settings.baselineBlock, fullW, fullH),
                mirror = "", alignment = "", metric = (int)settings.qualityMetric, indexQuads = keep.Length,
                shrunkAreaRatio = br.shrunkAreaRatio, magnifiedAreaRatio = br.magnifiedAreaRatio, reusedAreaRatio = br.reusedAreaRatio,
                notes = SVCLoc.T($"カラーシフトの追加の色違い: ベースのセットの基準の絵「{BaseName(root)}」を、カラーシフト区画で描きます。カラーシフト区画で表しきれない箇所: 面積の {plan.bad * 100:0.#} %。",
                    $"Color Shift add-on: the base set's base image \"{BaseName(root)}\" is drawn with a color shift grid. Not expressible by the grid: {plan.bad * 100:0.#} % of the area."),
            };
            if (plan.bad > AddOnBadShare)
                report.notes += "\n" + SVCLoc.T("追加の色違いは専用のブロックを持てないので、基準の絵と模様や形の違う箇所は崩れます。きれいにするには、この画像をベースのセットに加えて作り直してください。",
                    "Add-on variants can't have their own blocks, so places whose pattern or shape differs from the base image break. For a clean result, add this image to the base set and rebuild it.");
            var data = new SvcSetData
            {
                baseSetGuid = rootGuid, baseInputHash = root.inputHash,
                gridSize = settings.gridSize, variantNames = variantNames.ToArray(), indexWidth = root.indexWidth, indexHeight = root.indexHeight,
                pixelsPerUnit = root.pixelsPerUnit, heightScale = root.heightScale, pivot = root.pivot, plain = true, edgeInset = root.edgeInset,
                indexBlock = root.indexBlock, compressionQuality = settings.compressionQuality, paletteFormat = SVCPaletteFormat.Uncompressed,
                sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(), sourcePaths = sourcePaths.ToArray(),
                settings = ColorMethod.AsAsked(settings), report = report, builderVersion = BuilderVersion,
                diceBlock = root.diceBlock, diceRects = Pick(root.diceRects, S7), diceClips = Pick(root.diceClips, 4), diceBilinear = Pick(root.diceBilinear, 1),
                indexPng = root.indexPng, indexAstc = root.indexAstc, // 画質を測る間だけ (ReturnBorrowedIndex)
                sharedBase = root.sharedBase, sharedAlpha = alpha,
            };
            PackMap(data, SolveMaps, plan.nx, plan.ny, layers, settings, A, rgb, alpha ? aA : null, al, null, W, H, log);

            Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.85f);
            var measure = settings.Clone();
            measure.downscaleMethod = bs.downscaleMethod;
            MeasureShared(data, full, fullW, fullH, measure);

            int N = W * H;
            report.opaquePixels = useAlpha ? Enumerable.Range(0, N).Count(i => src.Any(p => p[i].a > 0)) : N;
            report.drawPixels = Enumerable.Range(0, keep.Length).Sum(i => (long)data.VisibleRect(i).width * data.VisibleRect(i).height);
            report.translucentRatio = alpha ? drawn.Count(c => c.a > 0 && c.a < 255) / (float)Math.Max(1, report.drawPixels) : 0;
            var mesh = sources.Select(SpriteMeshPixels).Where(a => a > 0).ToArray();
            report.baselineDrawPixels = !useAlpha ? N : (long)(mesh.Length > 0 ? mesh.Average() * N / ((double)fullW * fullH) : report.opaquePixels * 1.15);
            report.distTextureBytes = MapDistBytes(data);
            EstimateOtherBytes(data);
            log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
            logText = log.ToString();
            return data;
        }

        /// <summary>カラーシフトの追加の色違いが、画質を測るために借りたベースのインデックスを外す。</summary>
        static void ReturnBorrowedIndex(SvcSetData data)
        {
            if (data.IsShared && data.IsAddOn) data.indexPng = data.indexAstc = null;
        }
    }
}
