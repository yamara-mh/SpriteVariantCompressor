using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 似た背景 (朝・昼・夜、季節違い) を 1 枚の絵で共有するセットのビルド (settings.sharedBackground)。
    /// 基準の 1 枚だけを丸ごと入れ、ほかの絵は「基準の色 × 倍率 + ずれ」の粗い地図 (色の変化の地図) で描く。
    /// 地図で表せない所 (小さな文字・細い線など) だけ、その絵の専用のブロックを足し、境目が見えないように縁の色をまわりへ合わせる。
    /// 描く側の計算は SpriteVariantCompressor.hlsl の SVC_SharedColor。
    /// </summary>
    public static partial class SpriteVariantBuilder
    {
        /// <summary>色変化の地図の読み書きと計算 (ビルドと描き戻しで共通)。</summary>
        internal static class SharedMap
        {
            /// <summary>色違い k の地図が、縦に並べた地図の何段目か。地図は RGB = ずれ、A = 倍率 (3 色共通) で、基準以外の絵の数だけ並ぶ。</summary>
            public static int Row(int variant, int baseVariant) => variant > baseVariant ? variant - 1 : variant;

            /// <summary>基準の絵の画素 rgb (0〜255) に、色違い k の地図を当てる。x, y = 基準の絵の連続座標 (画素の中心 = 整数 + 0.5)。</summary>
            public static void Apply(Color32[] map, int mw, int nx, int ny, int row, float x, float y, int W, int H, ref float r, ref float g, ref float b)
            {
                float fx = Mathf.Clamp(x / W * (nx - 1), 0, nx - 1), fy = Mathf.Clamp(y / H * (ny - 1), 0, ny - 1);
                int x0 = Math.Min((int)fx, nx - 2), y0 = Math.Min((int)fy, ny - 2);
                fx -= x0;
                fy -= y0;
                int o = (row * ny + y0) * mw + x0;
                float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
                Color32 a = map[o], c = map[o + 1], d = map[o + mw], e = map[o + mw + 1];
                float gain = a.a * w00 + c.a * w10 + d.a * w01 + e.a * w11;
                r = One(r, a.r * w00 + c.r * w10 + d.r * w01 + e.r * w11, gain);
                g = One(g, a.g * w00 + c.g * w10 + d.g * w01 + e.g * w11, gain);
                b = One(b, a.b * w00 + c.b * w10 + d.b * w01 + e.b * w11, gain);
            }

            // ずれ = (値 − 128) / 127 (±1)、倍率 − 1 = (値 − 128) / 127 × 2 (±2)。0 がちょうど表せるので、変わらない所の色は変わらない
            static float One(float v, float off, float gain)
            {
                v /= 255f;
                return Mathf.Clamp01(v + (off - 128f) / 127f + (gain - 128f) / 127f * 2f * (v - 0.5f)) * 255f;
            }

            /// <summary>描いた絵 (色違い k、元画像の scale 倍) のうち、基準の絵を読んだ画素に地図を当てる。</summary>
            public static void ApplyTo(SvcSetData d, int k, Color32[] px, float[] pos, int W)
            {
                if (k == d.sharedBase) return;
                var png = d.mapPng ?? (string.IsNullOrEmpty(d.mapPngBase64) ? null : Convert.FromBase64String(d.mapPngBase64));
                if (png == null) return;
                var map = TextureUtil.DecodePng(png, out int mw, out _);
                int row = Row(k, d.sharedBase), bw = d.report.indexRect.width, bh = d.report.indexRect.height;
                Parallel.For(0, px.Length / W, y =>
                {
                    for (int i = y * W; i < (y + 1) * W; i++)
                    {
                        float x = pos[i * 2], v = pos[i * 2 + 1];
                        if (x < 0 || v > bh) continue; // 描かない所・専用のブロック (基準の絵より上にある)
                        float r = px[i].r, g = px[i].g, b = px[i].b;
                        Apply(map, mw, d.mapNodesX, d.mapNodesY, row, x, v, bw, bh, ref r, ref g, ref b);
                        px[i] = new Color32((byte)(r + 0.5f), (byte)(g + 0.5f), (byte)(b + 0.5f), px[i].a);
                    }
                });
            }
        }

        const float SharedSeamLength = 5f;   // 専用のブロックの縁の色をまわりへ合わせる補正が消えるまでの長さ (画素)
        const int SharedRounds = 4;
        const int SharedBlockTexels = 24;    // 専用のブロックの一辺の目安 (のりしろ込みのテクセル)
        internal const int SharedMaxVariants = 20; // 頂点に入る色違いのビットの数

        /// <summary>このビルドで背景の共有を使うか (色違いが 1 枚だけなら使わない)。</summary>
        internal static bool UsesShared(SpriteVariantBuildSettings s, int variants) => s.sharedBackground && variants > 1;

        static SvcSetData BuildShared(IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double last = 0;
            void Lap(string s)
            {
                log.AppendLine($"  {s}: {sw.Elapsed.TotalSeconds - last:F2}s");
                last = sw.Elapsed.TotalSeconds;
            }

            // ---------------------------------------------------------- 読み込みと確認
            Progress(SVCLoc.T("元画像を読み込み中", "Reading sources"), 0.01f);
            int K = sources.Count, W = 0, H = 0;
            if (settings.HasBase) throw new InvalidOperationException(SVCLoc.T("「似た背景を共有する」は追加の色違いでは使えません", "\"Share similar backgrounds\" cannot be used for add-on sets"));
            if (!string.IsNullOrEmpty(settings.subAssetPattern)) throw new InvalidOperationException(SVCLoc.T("「似た背景を共有する」は複数の Sprite を入れるセットでは使えません", "\"Share similar backgrounds\" cannot be used with sub-assets"));
            if (K > SharedMaxVariants) throw new InvalidOperationException(SVCLoc.T($"「似た背景を共有する」は {SharedMaxVariants} 枚までです", $"\"Share similar backgrounds\" supports up to {SharedMaxVariants} images"));
            var src = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                if (k == 0) (W, H) = (w, h);
                else if (w != W || h != H) throw new InvalidOperationException(SVCLoc.T($"画像サイズが違います: {sources[k].name} は {w}x{h} (1 枚目は {W}x{H})", $"Image size differs: {sources[k].name} is {w}x{h} (first is {W}x{H})"));
                src[k] = Retouch.Apply(src[k], W, H, settings.retouch, k);
                if (src[k].Any(c => c.a < 255))
                    throw new InvalidOperationException(SVCLoc.T($"「似た背景を共有する」は不透明な画像だけで使えます: {sources[k].name} に透明な所があります", $"\"Share similar backgrounds\" needs opaque images: {sources[k].name} has transparent pixels"));
            }

            int N = W * H, f = SVCFormats.Block(settings.indexBlock), quality = settings.compressionQuality;
            // 地図は縦に並べるので、枚数が多くてもテクスチャの高さが 4096 に収まる間隔にする
            float cell = Mathf.Max(Mathf.Clamp(settings.sharedMapCell, 4, 64), H / (4096f / Math.Max(1, K - 1) - 2)), tol = Mathf.Clamp(settings.sharedTolerance, 1, 50) / 100f;
            int B = Math.Max(16, (SharedBlockTexels + f - 1) / f * f) - 2;
            var rgb = src.Select(ToRgb).ToArray();
            Lap("read");

            // ---------------------------------------------------------- 基準の絵を選ぶ: 小さくした絵で、ほかの絵を一番よく表せるもの
            int baseK = 0;
            {
                Progress(SVCLoc.T("基準の絵を選んでいます", "Choosing the base image"), 0.05f);
                int q = K > 6 ? 4 : 2, hw = Math.Max(8, W / q), hh = Math.Max(8, H / q);
                var small = rgb.Select(p => Shrink(p, W, H, hw, hh)).ToArray();
                var one = Enumerable.Repeat(1f, hw * hh).ToArray();
                var err = new double[K];
                Parallel.For(0, K * K, i =>
                {
                    int b = i / K, t = i % K;
                    if (b == t) return;
                    var p = Predict(FitMap(small[b], small[t], one, hw, hh, cell / q, out int nx0, out int ny0), nx0, ny0, small[b], hw, hh);
                    double e = 0;
                    for (int j = 0; j < p.Length; j++) e += Math.Abs(p[j] - small[t][j]);
                    lock (err) err[b] += e / p.Length;
                });
                for (int k = 1; k < K; k++) if (err[k] < err[baseK]) baseK = k;
                log.AppendLine($"  base image: {variantNames[baseK]} (mean error {string.Join(" / ", err.Select(e => (e / (K - 1) * 255).ToString("F1")))})");
                Lap("choose base");
            }

            // ---------------------------------------------------------- 基準の絵を圧縮
            int aw = (W + f - 1) / f * f, bh = (H + f - 1) / f * f;
            var baseIn = PadEdge(src[baseK], W, H, aw, bh);
            var baseDec = SVCFormats.CompressIndex(baseIn, aw, bh, settings.indexBlock, quality, out string cerr, out byte[] baseRaw);
            if (baseDec == null || baseRaw == null) throw new InvalidOperationException(settings.indexBlock + ": " + cerr);
            long lz4Before = TextureUtil.Lz4Size(baseRaw);
            float rdo = settings.rdoLz4 / 100f * 0.03f * 255f;
            int rdoN = 0;
            if (settings.rdoLz4 > 0) baseRaw = RdoAstc(baseRaw, baseDec, baseIn, null, aw, bh, f, rdo, out rdoN);
            var A = new float[N * 3];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    var c = baseDec[y * aw + x];
                    int o = (y * W + x) * 3;
                    (A[o], A[o + 1], A[o + 2]) = (c.r / 255f, c.g / 255f, c.b / 255f);
                }

            Lap("compress base");

            // ---------------------------------------------------------- 絵ごとに、地図と専用のブロックを決める
            int gx = (W + B - 1) / B, gy = (H + B - 1) / B, nx = 0, ny = 0;
            var own = new bool[K][];
            var maps = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                if (k == baseK) continue;
                var T = rgb[k];
                var truth = ToRgba(T);
                bool[] sel = new bool[gx * gy];
                for (int round = 0; round < SharedRounds; round++)
                {
                    Progress(SVCLoc.T($"色の変化の地図を作成中 ({variantNames[k]})", $"Fitting the color map ({variantNames[k]})"), 0.1f + 0.6f * (k + round / (float)SharedRounds) / K);
                    var m = MaskOf(sel, gx, B, W, H);
                    maps[k] = FitMap(A, T, m.Select(v => v ? 0f : 1f).ToArray(), W, H, cell, out nx, out ny);
                    if (round == SharedRounds - 1) break;
                    var P = Predict(maps[k], nx, ny, A, W, H);
                    // 1・2 回目は地図だけで描いた絵の差から選び直し、そのあとは縁を合わせた絵で足りない所を足す
                    if (round >= 2) P = Membrane(P, T, m, W, H);
                    var score = BlockScore(Flip.Map(truth, ToRgba(P), W, H), W, H, B, gx, gy);
                    for (int i = 0; i < sel.Length; i++) sel[i] = score[i] > tol || round >= 2 && sel[i];
                }

                own[k] = sel;
                log.AppendLine($"  {variantNames[k]}: own blocks {sel.Count(v => v)} / {sel.Length} ({sel.Count(v => v) / (float)sel.Length:P1})");
            }

            Lap("maps and own blocks");

            // ---------------------------------------------------------- 地図を 1 枚に並べる。圧縮はしない (ASTC にすると、粗い点の誤差が広い面のむらになって FLIP が 1.3〜2 dB 下がる)
            int mw = nx, mh = ny * (K - 1);
            var map = new Color32[mw * mh];
            for (int k = 0; k < K; k++)
                if (k != baseK) Array.Copy(maps[k], 0, map, SharedMap.Row(k, baseK) * nx * ny, nx * ny);

            // ---------------------------------------------------------- 専用のブロック: 横につながったものを 1 つの四角形にして、基準の絵の上に詰める
            var runs = new List<(int k, int x, int y, int w, int h)>();
            int maxRun = Math.Max(1, (aw - 2) / B);
            for (int k = 0; k < K; k++)
                if (own[k] != null)
                    for (int by = 0; by < gy; by++)
                        for (int bx = 0; bx < gx; bx++)
                        {
                            if (!own[k][by * gx + bx]) continue;
                            int e = bx;
                            while (e < gx && e - bx < maxRun && own[k][by * gx + e]) e++;
                            runs.Add((k, bx * B, by * B, Math.Min(W, e * B) - bx * B, Math.Min(H, (by + 1) * B) - by * B));
                            bx = e - 1;
                        }

            var shelves = new List<int>(); // 段ごとの、使った幅
            int cellH = B + 2;
            var rects = new List<int> { 0, 0, W, H, 0, 0, 0 };
            var masks = new List<int> { 0 };
            var slots = new List<(int k, int x, int y, int sx, int sy, int sw)>();
            foreach (var r in runs.OrderByDescending(r => r.w).ThenBy(r => r.k).ThenBy(r => r.y).ThenBy(r => r.x))
            {
                int need = (r.w + 2 + f - 1) / f * f, s = shelves.FindIndex(u => u + need <= aw);
                if (s < 0)
                {
                    s = shelves.Count;
                    shelves.Add(0);
                }

                int sx = shelves[s], sy = bh + s * cellH;
                shelves[s] += need;
                rects.AddRange(new[] { r.x, r.y, r.w, r.h, sx + 1, sy + 1, 0 });
                masks.Add(1 << r.k);
                slots.Add((r.k, r.x, r.y, sx, sy, need));
            }

            int ah = bh + shelves.Count * cellH;
            var atlas = new Color32[aw * ah];
            Array.Copy(baseIn, atlas, aw * bh);
            for (int i = aw * bh; i < atlas.Length; i++) atlas[i] = atlas[i - aw]; // 使わない所は下の色を伸ばす (LZ4 で縮む)
            for (int k = 0; k < K; k++)
            {
                if (k == baseK) continue;
                var P = new float[N * 3];
                int row = SharedMap.Row(k, baseK);
                Parallel.For(0, H, y =>
                {
                    for (int x = 0; x < W; x++)
                    {
                        int o = (y * W + x) * 3;
                        float r = A[o] * 255f, g = A[o + 1] * 255f, b = A[o + 2] * 255f;
                        SharedMap.Apply(map, mw, nx, ny, row, x + 0.5f, y + 0.5f, W, H, ref r, ref g, ref b);
                        (P[o], P[o + 1], P[o + 2]) = (r / 255f, g / 255f, b / 255f);
                    }
                });
                var R = Membrane(P, rgb[k], MaskOf(own[k], gx, B, W, H), W, H);
                foreach (var s in slots)
                {
                    if (s.k != k) continue;
                    for (int y = 0; y < cellH; y++)
                        for (int x = 0; x < s.sw; x++)
                        {
                            int o = (Mathf.Clamp(s.y + y - 1, 0, H - 1) * W + Mathf.Clamp(s.x + x - 1, 0, W - 1)) * 3;
                            atlas[(s.sy + y) * aw + s.sx + x] = new Color32((byte)(R[o] * 255 + 0.5f), (byte)(R[o + 1] * 255 + 0.5f), (byte)(R[o + 2] * 255 + 0.5f), 255);
                        }
                }
            }

            Progress(SVCLoc.T("圧縮中", "Compressing"), 0.75f);
            byte[] raw = baseRaw;
            if (ah > bh)
            {
                // 基準の部分は、地図を合わせたときと同じブロックを使う (ブロックの境目で分けてあるので、そのままつなげられる)
                var part = new Color32[aw * (ah - bh)];
                Array.Copy(atlas, aw * bh, part, 0, part.Length);
                var ownDec = SVCFormats.CompressIndex(part, aw, ah - bh, settings.indexBlock, quality, out cerr, out byte[] ownRaw);
                if (ownDec == null || ownRaw == null) throw new InvalidOperationException(settings.indexBlock + ": " + cerr);
                lz4Before += TextureUtil.Lz4Size(ownRaw);
                raw = baseRaw.Concat(ownRaw).ToArray();
                if (settings.rdoLz4 > 0)
                {
                    var hold = new byte[raw.Length / 16];
                    for (int i = 0; i < baseRaw.Length / 16; i++) hold[i] = 1;
                    raw = RdoAstc(raw, baseDec.Concat(ownDec).ToArray(), atlas, null, aw, ah, f, rdo, out int n2, hold);
                    rdoN += n2;
                }
            }

            Lap("pack and compress");

            // ---------------------------------------------------------- 書き出す内容
            GetSpriteInfo(sources[0], W, H, out Vector2 pivotPx, out float ppu);
            if (settings.pixelsPerUnit > 0) ppu = settings.pixelsPerUnit;
            var pivot = settings.pivot != SVCPivot.Source ? PivotFraction(settings.pivot, settings.customPivot) : new Vector2(pivotPx.x / W, pivotPx.y / H);
            var report = new SpriteVariantReport
            {
                sourceWidth = W, sourceHeight = H, indexRect = new RectInt(0, 0, W, H), downscale = 1f,
                indexFormat = settings.indexBlock.ToString(), indexBytes = SVCFormats.Bytes(settings.indexBlock, aw, ah),
                paletteBytes = mw * mh * 4,
                baselineFormat = settings.baselineBlock.ToString(), baselineBytesTotal = K * SVCFormats.Bytes(settings.baselineBlock, W, H),
                mirror = "", alignment = "", metric = (int)settings.qualityMetric,
                indexQuads = runs.Count + 1, variantBlocks = runs.Count,
                variantBlockAreaRatio = (float)(runs.Sum(r => (double)r.w * r.h) / N),
                rdoBlocks = rdoN, lz4BeforeRdo = lz4Before, lz4AfterRdo = TextureUtil.Lz4Size(raw),
                notes = SVCLoc.T($"似た背景を共有: 基準の絵は「{variantNames[baseK]}」。ほかの絵は色の変化の地図 ({nx} x {ny}) と専用のブロックで描きます。",
                    $"Sharing similar backgrounds: the base image is \"{variantNames[baseK]}\"; the others are drawn with a color map ({nx} x {ny}) plus their own blocks."),
            };
            if (settings.downscale < 0.999f)
                report.notes += "\n" + SVCLoc.T("「縮小率」は、背景の共有では使いません。", "\"Downscale\" is not used when sharing backgrounds.");
            var data = new SvcSetData
            {
                gridSize = settings.gridSize, variantNames = variantNames.ToArray(), indexWidth = aw, indexHeight = ah,
                pixelsPerUnit = ppu, heightScale = 1f, pivot = pivot, plain = true,
                edgeInset = settings.filterMode == SVCFilter.Point ? EdgeInset : 0f,
                indexBlock = settings.indexBlock, compressionQuality = quality, paletteFormat = SVCPaletteFormat.Uncompressed,
                sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(), sourcePaths = sourcePaths.ToArray(),
                settings = settings, report = report, builderVersion = BuilderVersion,
                diceBlock = B, diceRects = rects.ToArray(), diceMasks = masks.ToArray(),
                indexPng = TextureUtil.EncodePng(atlas, aw, ah), indexAstc = raw,
                sharedBase = baseK, mapNodesX = nx, mapNodesY = ny, mapWidth = mw, mapHeight = mh,
                mapPng = TextureUtil.EncodePng(map, mw, mh),
            };
            if (settings.generatePhysicsShape)
            {
                var shape = GetSourcePhysicsShape(sources[0], W, H);
                if (shape != null && shape.Count > 0) SetPhysicsShape(data, shape, "source");
            }

            // ---------------------------------------------------------- 画質 (シェーダーと同じ計算で描いて元画像と比べる)
            Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.85f);
            MeasureShared(data, src, W, H, settings);
            Lap("quality");

            report.drawPixels = N + runs.Sum(r => (long)r.w * r.h) / Math.Max(1, K); // 専用のブロックは基準の絵に重ねて描く (1 枚の平均)
            report.opaquePixels = report.baselineDrawPixels = N;
            report.distTextureBytes = TextureUtil.Lz4HcSize(raw) + TextureUtil.Lz4HcSize(map.SelectMany(c => new[] { c.r, c.g, c.b, c.a }).ToArray());
            EstimateOtherBytes(data);
            log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
            logText = log.ToString();
            return data;
        }

        static void MeasureShared(SvcSetData data, Color32[][] src, int W, int H, SpriteVariantBuildSettings settings)
        {
            var r = data.report;
            int K = src.Length, NC = Quality.Grid.N * Quality.Grid.N;
            var grid = new Quality.Grid(0, 0, W, H);
            var cells = new float[K][];
            if (settings.measureQuality)
            {
                r.measured = true;
                r.metric = (int)Quality.UsedMetric;
                (r.psnr, r.spotRatio, r.bandRatio) = (new float[K], new float[K], new float[K]);
                for (int k = 0; k < K; k++)
                {
                    var img = SVCRender.RenderVariant(data, k, 1, out _, out _);
                    r.psnr[k] = Quality.PsnrStraight(src[k], img, grid, out cells[k], out r.spotRatio[k], out r.bandRatio[k]);
                }

                r.psnrCellMedian = cells.Select(Quality.Median).ToArray();
            }

            if (!settings.measureBaseline)
            {
                r.baselineDistTextureBytes = r.baselineBytesTotal;
                return;
            }

            r.baselineMeasured = true;
            (r.baselinePsnr, r.baselineSpotRatio, r.baselineBandRatio) = (new float[K], new float[K], new float[K]);
            (r.diffCellMedian, r.cellsBelowBaseline) = (new float[K], new float[K]);
            r.cellDiff = Enumerable.Repeat(float.NaN, K * NC).ToArray();
            var fmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            for (int k = 0; k < K; k++)
            {
                r.baselinePsnr[k] = BaselinePsnr(src[k], W, H, fmt, settings.compressionQuality, out long dist, out var bc);
                (r.baselineSpotRatio[k], r.baselineBandRatio[k]) = BaselineSpots(src[k], W, H, fmt, settings.compressionQuality);
                r.baselineDistTextureBytes += dist;
                r.diffCellMedian[k] = r.cellsBelowBaseline[k] = float.NaN;
                if (cells[k] == null || bc == null) continue;
                var d = cells[k].Select((v, i) => v - bc[i]).ToArray();
                Array.Copy(d, 0, r.cellDiff, k * NC, NC);
                r.diffCellMedian[k] = Quality.Median(d);
                var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                if (valid.Length > 0) r.cellsBelowBaseline[k] = valid.Count(v => v < 0) / (float)valid.Length;
            }
        }

        // ------------------------------------------------------------------ 画素の下ごしらえ
        static float[] ToRgb(Color32[] px)
        {
            var o = new float[px.Length * 3];
            for (int i = 0; i < px.Length; i++) (o[i * 3], o[i * 3 + 1], o[i * 3 + 2]) = (px[i].r / 255f, px[i].g / 255f, px[i].b / 255f);
            return o;
        }

        static float[] ToRgba(float[] rgb)
        {
            int n = rgb.Length / 3;
            var o = new float[n * 4];
            for (int i = 0; i < n; i++) (o[i * 4], o[i * 4 + 1], o[i * 4 + 2], o[i * 4 + 3]) = (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2], 1f);
            return o;
        }

        static float[] Shrink(float[] p, int W, int H, int w, int h)
        {
            var o = new float[w * h * 3];
            Parallel.For(0, h, y =>
            {
                int y0 = y * H / h, y1 = Math.Max(y0 + 1, (y + 1) * H / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * W / w, x1 = Math.Max(x0 + 1, (x + 1) * W / w);
                    float r = 0, g = 0, b = 0;
                    for (int yy = y0; yy < y1; yy++)
                        for (int xx = x0; xx < x1; xx++)
                        {
                            int i = (yy * W + xx) * 3;
                            r += p[i];
                            g += p[i + 1];
                            b += p[i + 2];
                        }

                    float n = 1f / ((y1 - y0) * (x1 - x0));
                    int q = (y * w + x) * 3;
                    (o[q], o[q + 1], o[q + 2]) = (r * n, g * n, b * n);
                }
            });
            return o;
        }

        static Color32[] PadEdge(Color32[] px, int w, int h, int nw, int nh)
        {
            var o = new Color32[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++) o[y * nw + x] = px[Math.Min(y, h - 1) * w + Math.Min(x, w - 1)];
            return o;
        }

        static bool[] MaskOf(bool[] sel, int gx, int B, int W, int H)
        {
            var m = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++) m[y * W + x] = sel[y / B * gx + x / B];
            return m;
        }

        /// <summary>
        /// ブロックごとの目立ち度: 差 (FLIP) の 2 乗平均の平方根と、5 × 5 画素の平均の最大の半分の、大きい方
        /// (広く薄い差だけでなく、星・小さな文字のような小さくはっきりした差も拾う)。
        /// </summary>
        static float[] BlockScore(float[] map, int W, int H, int B, int gx, int gy)
        {
            var sum = new double[(W + 1) * (H + 1)];
            for (int y = 0; y < H; y++)
            {
                double row = 0;
                for (int x = 0; x < W; x++)
                {
                    row += map[y * W + x];
                    sum[(y + 1) * (W + 1) + x + 1] = sum[y * (W + 1) + x + 1] + row;
                }
            }

            var score = new float[gx * gy];
            Parallel.For(0, gx * gy, b =>
            {
                int x0 = b % gx * B, y0 = b / gx * B, x1 = Math.Min(W, x0 + B), y1 = Math.Min(H, y0 + B);
                double sq = 0, peak = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        double v = map[y * W + x];
                        sq += v * v;
                        int l = Math.Max(0, x - 2), r = Math.Min(W, x + 3), d = Math.Max(0, y - 2), u = Math.Min(H, y + 3);
                        peak = Math.Max(peak, (sum[u * (W + 1) + r] - sum[d * (W + 1) + r] - sum[u * (W + 1) + l] + sum[d * (W + 1) + l]) / ((r - l) * (u - d)));
                    }

                score[b] = (float)Math.Max(Math.Sqrt(sq / ((x1 - x0) * (y1 - y0))), 0.5 * peak);
            });
            return score;
        }

        // ------------------------------------------------------------------ 色の変化の地図
        /// <summary>
        /// 地図を最小二乗で解く: T ≈ A + ずれ (色ごと) + (倍率 − 1) (3 色共通) × (A − 0.5)。ずれ・倍率は格子の点の値のバイリニア。
        /// 描いた絵そのものの誤差を最小にする (点ごとに別々に合わせると、点の間を混ぜたときの分だけずれる)。
        /// となりの点との差に弱い重みを付け、使う画素の無い所 (専用のブロック) はまわりとなめらかにつなぐ。
        /// 倍率を色ごとに持つより、その分だけ点を細かくした方が、同じ大きさで元画像に近い (描くときの読み込みも 1 回で済む)。
        /// 戻り値は 8 ビットにした地図 (nx × ny、RGB = ずれ、A = 倍率)。
        /// </summary>
        static Color32[] FitMap(float[] A, float[] T, float[] weight, int W, int H, float cell, out int nxOut, out int nyOut)
        {
            int nx = Math.Max(2, Mathf.RoundToInt(W / cell) + 1), ny = Math.Max(2, Mathf.RoundToInt(H / cell) + 1), n = nx * ny;
            nxOut = nx;
            nyOut = ny;
            const float Smooth = 0.3f, Ridge = 1e-3f;
            // 画素ごとの、地図の上の位置
            var xi = new int[W];
            var xf = new float[W];
            for (int x = 0; x < W; x++)
            {
                float p = (x + 0.5f) / W * (nx - 1);
                xi[x] = Math.Min((int)p, nx - 2);
                xf[x] = p - xi[x];
            }

            // 段ごとの画素の行
            var rows = new List<int>[ny - 1];
            for (int i = 0; i < rows.Length; i++) rows[i] = new List<int>();
            for (int y = 0; y < H; y++) rows[Math.Min((int)((y + 0.5f) / H * (ny - 1)), ny - 2)].Add(y);

            // 正規方程式: 点 p と、まわり 9 点 (dy + 1) * 3 + dx + 1 ごとに 5 つの係数 (Σw、Σw a'r、Σw a'g、Σw a'b、Σw |a'|²。a' = A − 0.5)
            const int S = 5;
            var m = new float[n * 9 * S];
            var rhs = new float[n * 4]; // 点ごとに (ずれ r, g, b, 倍率)
            for (int odd = 0; odd < 2; odd++) // 1 段おきに並列 (となりの段と同じ点に書くため)
            {
                int parity = odd;
                Parallel.For(0, ny / 2, half =>
                {
                    int cy = half * 2 + parity;
                    if (cy >= ny - 1) return;
                    var ww = new float[4];
                    foreach (int y in rows[cy])
                    {
                        float fy = (y + 0.5f) / H * (ny - 1) - cy;
                        for (int x = 0; x < W; x++)
                        {
                            float w = weight[y * W + x];
                            if (w <= 0) continue;
                            int i = (y * W + x) * 3, p = cy * nx + xi[x];
                            float ar = A[i] - 0.5f, ag = A[i + 1] - 0.5f, ab = A[i + 2] - 0.5f, sq = ar * ar + ag * ag + ab * ab, fx = xf[x];
                            float tr = T[i] - A[i], tg = T[i + 1] - A[i + 1], tb = T[i + 2] - A[i + 2], tw = tr * ar + tg * ag + tb * ab;
                            (ww[0], ww[1], ww[2], ww[3]) = ((1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy);
                            for (int j = 0; j < 4; j++)
                            {
                                float wj = w * ww[j];
                                int jx = j & 1, jy = j >> 1, nj = p + jy * nx + jx;
                                rhs[nj * 4] += wj * tr;
                                rhs[nj * 4 + 1] += wj * tg;
                                rhs[nj * 4 + 2] += wj * tb;
                                rhs[nj * 4 + 3] += wj * tw;
                                for (int q = 0; q < 4; q++)
                                {
                                    float v = wj * ww[q];
                                    int e = (nj * 9 + ((q >> 1) - jy + 1) * 3 + (q & 1) - jx + 1) * S;
                                    m[e] += v;
                                    m[e + 1] += v * ar;
                                    m[e + 2] += v * ag;
                                    m[e + 3] += v * ab;
                                    m[e + 4] += v * sq;
                                }
                            }
                        }
                    }
                });
            }

            // 4n 個の未知数を、前処理つき共役勾配法で解く
            void Mul(float[] u, float[] o) => Parallel.For(0, ny, y =>
            {
                for (int x = 0; x < nx; x++)
                {
                    int p = y * nx + x, p4 = p * 4;
                    float r = Ridge * u[p4], g = Ridge * u[p4 + 1], b = Ridge * u[p4 + 2], k = Ridge * u[p4 + 3];
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if ((uint)(x + dx) >= (uint)nx || (uint)(y + dy) >= (uint)ny) continue;
                            int q = (p + dy * nx + dx) * 4, e = (p * 9 + (dy + 1) * 3 + dx + 1) * S;
                            float ur = u[q], ug = u[q + 1], ub = u[q + 2], uk = u[q + 3];
                            r += m[e] * ur + m[e + 1] * uk;
                            g += m[e] * ug + m[e + 2] * uk;
                            b += m[e] * ub + m[e + 3] * uk;
                            k += m[e + 1] * ur + m[e + 2] * ug + m[e + 3] * ub + m[e + 4] * uk;
                            if (dx * dx + dy * dy != 1) continue;
                            r += Smooth * (u[p4] - ur);
                            g += Smooth * (u[p4 + 1] - ug);
                            b += Smooth * (u[p4 + 2] - ub);
                            k += Smooth * (u[p4 + 3] - uk);
                        }

                    (o[p4], o[p4 + 1], o[p4 + 2], o[p4 + 3]) = (r, g, b, k);
                }
            });

            float[] X = new float[n * 4], R = rhs, Z = new float[n * 4], P = new float[n * 4], Q = new float[n * 4];
            double rz = 0, first = 0;
            for (int it = 0; it < 500; it++)
            {
                // 前処理: 点ごとの 4 × 4 (ずれどうしは独立) を解く
                double nz = 0;
                for (int p = 0; p < n; p++)
                {
                    int x = p % nx, y = p / nx, e = (p * 9 + 4) * S, o = p * 4;
                    float reg = Ridge + Smooth * ((x > 0 ? 1 : 0) + (x < nx - 1 ? 1 : 0) + (y > 0 ? 1 : 0) + (y < ny - 1 ? 1 : 0));
                    float u = 1f / (m[e] + reg), a = m[e + 1], b = m[e + 2], c = m[e + 3];
                    float k = (R[o + 3] - (a * R[o] + b * R[o + 1] + c * R[o + 2]) * u) / Math.Max(1e-9f, m[e + 4] + reg - (a * a + b * b + c * c) * u);
                    Z[o] = (R[o] - a * k) * u;
                    Z[o + 1] = (R[o + 1] - b * k) * u;
                    Z[o + 2] = (R[o + 2] - c * k) * u;
                    Z[o + 3] = k;
                    nz += (double)R[o] * Z[o] + (double)R[o + 1] * Z[o + 1] + (double)R[o + 2] * Z[o + 2] + (double)R[o + 3] * k;
                }

                if (it == 0) first = nz;
                if (nz <= first * 1e-8 || nz <= 1e-20) break;
                float beta = it == 0 ? 0 : (float)(nz / rz);
                rz = nz;
                for (int i = 0; i < P.Length; i++) P[i] = Z[i] + beta * P[i];
                Mul(P, Q);
                double pq = 0;
                for (int i = 0; i < P.Length; i++) pq += (double)P[i] * Q[i];
                if (pq <= 0) break;
                float al = (float)(rz / pq);
                for (int i = 0; i < P.Length; i++)
                {
                    X[i] += al * P[i];
                    R[i] -= al * Q[i];
                }
            }

            byte B8(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(128f + v * 127f), 1, 255);
            var map = new Color32[n];
            for (int p = 0; p < n; p++) map[p] = new Color32(B8(X[p * 4]), B8(X[p * 4 + 1]), B8(X[p * 4 + 2]), B8(X[p * 4 + 3] / 2));
            return map;
        }

        /// <summary>地図 1 枚 (FitMap の結果) を基準の絵に当てる。</summary>
        static float[] Predict(Color32[] map, int nx, int ny, float[] A, int W, int H)
        {
            var P = new float[A.Length];
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 3;
                    float r = A[o] * 255f, g = A[o + 1] * 255f, b = A[o + 2] * 255f;
                    SharedMap.Apply(map, nx, nx, ny, 0, x + 0.5f, y + 0.5f, W, H, ref r, ref g, ref b);
                    (P[o], P[o + 1], P[o + 2]) = (r / 255f, g / 255f, b / 255f);
                }
            });
            return P;
        }

        /// <summary>
        /// 専用のブロック (M) の中を元画像 T にし、縁の色が外側 (地図で描いた絵 P) へなめらかにつながるように補正する。
        /// 補正は、縁のすぐ外での差 P − T を内側へ広げたもの (∇²u = u / L²) で、縁から L 画素ほどで消える。細かい絵柄は変わらない。
        /// </summary>
        static float[] Membrane(float[] P, float[] T, bool[] M, int W, int H)
        {
            var R = (float[])P.Clone();
            var list = new[] { new List<int>(), new List<int>() }; // 市松の 2 組 (同じ組の画素は並列に更新できる)
            for (int i = 0; i < M.Length; i++) if (M[i]) list[(i % W + i / W) & 1].Add(i);
            if (list[0].Count + list[1].Count == 0) return R;
            // 外側は P − T のまま動かさず、内側だけを解く
            var u = new float[P.Length];
            for (int i = 0; i < M.Length; i++)
                if (!M[i])
                    for (int c = 0; c < 3; c++) u[i * 3 + c] = P[i * 3 + c] - T[i * 3 + c];
            const float K0 = 1f / (SharedSeamLength * SharedSeamLength), Over = 1.4f;
            for (int it = 0; it < 40; it++)
                foreach (var part in list)
                    Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, Math.Max(1, part.Count)), range =>
                    {
                        for (int j = range.Item1; j < range.Item2 && j < part.Count; j++)
                        {
                            int i = part[j], x = i % W, y = i / W, o = i * 3;
                            float n = (x > 0 ? 1 : 0) + (x < W - 1 ? 1 : 0) + (y > 0 ? 1 : 0) + (y < H - 1 ? 1 : 0), inv = 1f / (n + K0);
                            for (int c = 0; c < 3; c++)
                            {
                                float s = 0;
                                if (x > 0) s += u[o - 3 + c];
                                if (x < W - 1) s += u[o + 3 + c];
                                if (y > 0) s += u[o - W * 3 + c];
                                if (y < H - 1) s += u[o + W * 3 + c];
                                u[o + c] += Over * (s * inv - u[o + c]);
                            }
                        }
                    });
            foreach (var part in list)
                foreach (int i in part)
                    for (int c = 0; c < 3; c++) R[i * 3 + c] = Mathf.Clamp01(T[i * 3 + c] + u[i * 3 + c]);
            return R;
        }
    }
}
